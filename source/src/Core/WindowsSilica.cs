using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// The Windows app execution alias gives the narrow worker an identity. No
// model path, endpoint, script or prompt is accepted on its command line.
public sealed class WindowsSilica : ILocalSummarizer
{
    const string Family="MultiTunnelDL.Silica_6hrq2mvp1nh1w";
    const string Worker="MultiTunnelDL.Silica.exe";
    internal const string ExpectedWorker="0C3EC9EDDA7B0F910938AB287F82060CFEF1986E796532F07BBB527FFFF325F4";
    internal const string ExpectedManifest="4311D51374F1E7AFDC2B7F578713261984F0E990FAB5AE8D37A6D33487EA2BE1";
    static readonly UTF8Encoding Utf8=new(false,true);
    static string Folder=>Path.Combine(AppContext.BaseDirectory,"Models","Silica");
    static string Alias=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft","WindowsApps",Family,"MultiTunnelDL-Silica.exe");
    public static bool Installed=>OperatingSystem.IsWindows() && File.Exists(Path.Combine(Folder,Worker));
    public bool IsReady()=>Installed && !LocalUsers.Locked && !OfflineTestGuard.IsSealed && !AiPreferences.Load().LocalDisabled;
    // Only an explicit platform limitation can offer an alternate model.
    // Never reinterpret denied consent, a failed integrity check or a timeout.
    public static bool AllowsLocalAlternative(int state)=>state is 11 or 14 or 15;
    public static string Readiness(int state)=>state switch{
        0=>"Ready",10=>"NotReady",11=>"NotSupportedOnCurrentSystem",12=>"DisabledByUser",
        13=>"CapabilityMissing",14=>"NotCompatibleWithSystemHardware",15=>"OSUpdateNeeded",
        50=>"DeniedBySystem",51=>"NotDeclaredByApp",52=>"DeniedByUser",53=>"UserPromptRequired",54=>"Allowed",
        _=>"Unavailable"
    };
    public static string Describe(int code)=>code switch{
        0=>"Windows model is ready.",
        10=>"Windows model is not yet set up.",
        11=>"Windows does not currently support the voice model on this system. Check Windows version, developer mode and graphics driver. Windows does not offer a model download.",
        54=>"Windows allows this app to access the model.",
        24=>"The selected model is no longer active. Check the model selection in the settings.",
        12 or 50 or 52=>"Windows blocks model access. Under Privacy and Security → Check text and image generation.",
        13 or 51=>"This app does not have Windows permission for local language models, and you can use the short version of original lines.",
        14=>"Windows does not report compatible AI hardware.",
        15=>"The model needs a Windows update.",
        20=>"Select a shorter text without control signs.",
        21=>"Windows did not provide a complete short version.",
        40=>"The Windows package identity or the AI helper alias is missing.",
        41=>"Windows App Runtime 2.7.2 or the Windows AI component is missing.",
        42=>"Windows has refused access.",
        53=>"Windows is waiting for release for MultiTunnelDL.",
        44=>"Local Windows helper is missing or does not match the output.",
        _=>"Windows could not confirm the model readiness."
    };
    static void CheckAccess(bool setup)
    {
        AiPreferences.RequireLocal();
        if(OfflineTestGuard.IsSealed || LocalUsers.Locked)throw new NotSupportedException(I18n.Diagnostic("Windows AI is locked for this process.", "4334c0243439"));
        if(setup && AiPreferences.Load().OnlineDisabled)
            throw new FormatException(I18n.Diagnostic("Setup via Windows Update requires online sharing.", "a2d9ff9cff5d"));
    }
    static FileStream Verified(string name,string digest)
    {
        var stream=LocalShareFiles.Open(Path.Combine(Folder,name));
        try{
            if(stream.Length>1024*1024 || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream),Convert.FromHexString(digest)))
                throw new InvalidDataException();
            return stream;
        }catch{stream.Dispose();throw;}
    }
    static async Task<(int Code,string Output)> Call(string option,string? text,CancellationToken token)
    {
        bool setup=option=="--prepare";
        CheckAccess(setup);
        token.ThrowIfCancellationRequested();
        try{
            using var file=Verified(Worker,ExpectedWorker);
            using var manifest=Verified("AppxManifest.xml",ExpectedManifest);
            var info=new ProcessStartInfo(Alias,option){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Folder,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=Utf8,StandardOutputEncoding=Utf8
            };
            info.Environment.Clear();
            foreach(string k in new[]{"SystemRoot","TEMP","TMP","LOCALAPPDATA","USERPROFILE","APPDATA"})
                if(Environment.GetEnvironmentVariable(k) is string value)info.Environment[k]=value;
            info.Environment["PATH"]=Environment.SystemDirectory;
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(setup?TimeSpan.FromMinutes(45):TimeSpan.FromSeconds(option=="--status"?25:150));
            var ct=limit.Token;
            OfflineTestGuard.RequireLive();
            using var proc=Process.Start(info)??throw new IOException();
            try{
                var error=proc.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
                var answer=proc.StandardOutput.ReadToEndAsync(ct);
                if(text!=null){
                    if(!string.Equals(proc.MainModule?.FileName,Path.Combine(Folder,Worker),StringComparison.OrdinalIgnoreCase))
                        return (44,"");
                    ct.ThrowIfCancellationRequested();
                    CheckAccess(false);
                    await proc.StandardInput.WriteAsync(text.AsMemory(),ct).ConfigureAwait(false);
                }
                proc.StandardInput.Close();
                var done=proc.WaitForExitAsync(ct);
                while(!done.IsCompleted){
                    await Task.WhenAny(done,Task.Delay(200,ct)).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();CheckAccess(setup);
                }
                await Task.WhenAll(done,error,answer).ConfigureAwait(false);
                CheckAccess(setup);
                ct.ThrowIfCancellationRequested();
                return (proc.ExitCode,proc.ExitCode==0 && (text!=null || option=="--identity")?await answer.ConfigureAwait(false):"");
            }finally{
                if(!proc.HasExited){
                    try{proc.Kill();proc.WaitForExit(4000);}catch(InvalidOperationException){}
                }
            }
        }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException){return (40,"");}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException){return (44,"");}
    }
    public static async Task<int> StatusAsync(CancellationToken token)
    {
        var result=await Call("--status",null,token).ConfigureAwait(false);
        if(result.Code is 12 or 13 or 42){
            var permission=await Call("--access",null,token).ConfigureAwait(false);
            if(permission.Code is >=50 and <=53)return permission.Code;
        }
        return result.Code;
    }
    public static async Task<(int Model,string Access)> DiagnosticsAsync(CancellationToken token)
    {
        var state=await Call("--status",null,token).ConfigureAwait(false);
        if(state.Code>=40)return (state.Code,"Unavailable");
        var permission=await Call("--access",null,token).ConfigureAwait(false);
        return (state.Code,Readiness(permission.Code));
    }
    public static string PermissionDescription(string access)=>access switch
    {
        "Allowed"=>"Access allowed",
        "UserPromptRequired"=>"Release required",
        "DeniedByUser"=>"Access blocked in the data protection settings",
        "DeniedBySystem"=>"Access blocked by Windows",
        "NotDeclaredByApp"=>"Model Eligibility Missing in Package",
        _=>"Access status unknown"
    };
    public static async Task<int> RequestAsync(CancellationToken token)
    {
        int state=await StatusAsync(token).ConfigureAwait(false);
        if(state==53){
            await Call("--request",null,token).ConfigureAwait(false);
            return await StatusAsync(token).ConfigureAwait(false);
        }
        return state;
    }
    public static async Task<int> PrepareAsync(CancellationToken token)
    {
        CheckAccess(true);
        int before=await StatusAsync(token).ConfigureAwait(false);
        if(before!=10)return before;
        var setup=await Call("--prepare",null,token).ConfigureAwait(false);
        if(setup.Code!=0)return setup.Code;
        return await StatusAsync(token).ConfigureAwait(false);
    }
    public static async Task<(int Code,string Name,string Version)> IdentifyAsync(CancellationToken token)
    {
        var result=await Call("--identity",null,token).ConfigureAwait(false);
        string[] parts=result.Output.Split('\n');
        return (result.Code,parts[0].Trim(),parts.Length>1?parts[1].Trim():"");
    }
    public Task<string?> Summarize(string text,CancellationToken token)=>RunText(text,"windows",false,token);

    public static Task<string?> RunText(string text,string selected,bool generate,CancellationToken token)=>
        PlaybackPriority.Run(token,ct=>RunSelected(text,selected,generate,ct));

    private static async Task<string?> RunSelected(string text,string selected,bool generate,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(text) || text.Length>LocalSummary.Limit || text.Contains('\0'))throw new FormatException(Describe(20));
        int state=await StatusAsync(token).ConfigureAwait(false);
        if(state!=0)throw new NotSupportedException(Describe(state));
        var suffix=selected switch{"windows"=>"","phi-silica"=>"-phi","aion"=>"-aion",_=>throw new FormatException(I18n.Diagnostic("Unknown Windows model.", "c7900ad37052"))};
        var result=await Call((generate?"--generate":"--summary")+suffix,text,token).ConfigureAwait(false);
        if(result.Code!=0)throw new NotSupportedException(Describe(result.Code));
        var answer=result.Output.Trim();
        if(answer.Length is 0 or >16000 || answer.Contains('\0'))throw new NotSupportedException(Describe(21));
        return answer;
    }
}
