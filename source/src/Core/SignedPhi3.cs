using System.Diagnostics;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record ModelCheck(string Id,string State,string Signature,int Files);
public sealed class SignedPhi3:ILocalSummarizer
{
    private static readonly SemaphoreSlim Slot=new(1,1);
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static bool Installed=>ModelTrust.Present;
    public bool IsReady()=>OperatingSystem.IsWindows() && !OfflineTestGuard.IsSealed && Installed && !LocalUsers.Locked;

    public static async Task<ModelCheck[]> Check(CancellationToken token)
    {
        AiPreferences.RequireLocal();
        token.ThrowIfCancellationRequested();
        return await Task.Run(()=>{
            bool image=ModelTrust.Verified(LocalVisionModel.Onnx(144,96),true);
            string state="missing";
            try{
                if(ModelTrust.HasPackageDirectory()){
                    using var lease=ModelTrust.Lease.Verify(token);
                    state="verified";
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or System.Security.Cryptography.CryptographicException){
                state="rejected";
            }
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            return new ModelCheck[]{
                new("local2x",image?"verified":"rejected","MultiTunnelDL ECDSA P-256",0),
                new("phi3-mini-4k-int4",state,"MultiTunnelDL ECDSA P-256",state=="verified"?23:0)
            };
        },token).ConfigureAwait(false);
    }

    internal static string FirstParagraph(string answer)
    {
        string normal=answer.ReplaceLineEndings("\n").Trim();
        int separator=normal.IndexOf("\n\n",StringComparison.Ordinal);
        if(separator>=0)normal=normal[..separator].Trim();
        return normal.Contains("<|",StringComparison.Ordinal) ||
            normal.Contains("**Instruction",StringComparison.OrdinalIgnoreCase) ? "" : normal;
    }

    public async Task<string?> Summarize(string text,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        var prompt=LocalDecoding.Prompt(text);
        if(!IsReady() || !Slot.Wait(0))throw new NotSupportedException();
        try{
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(4));
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,deadline.Token);
            var ct=linked.Token;
            using var lease=await Task.Run(()=>ModelTrust.Lease.Verify(ct),ct).ConfigureAwait(false);
            var folder=ModelTrust.Folder;
            var info=new ProcessStartInfo(Path.Combine(folder,ModelTrust.Worker)){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=folder,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=Utf8,StandardOutputEncoding=Utf8
            };
            info.Environment.Clear();
            info.Environment["SystemRoot"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            info.Environment["PATH"]=Environment.SystemDirectory;
            info.Environment["ORT_DISABLE_TELEMETRY"]="1";
            ct.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            OfflineTestGuard.RequireLive();
            using var process=Process.Start(info)??throw new NotSupportedException();
            try{
                // Never display or persist native diagnostics, which can contain document fragments.
                var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
                var answer=process.StandardOutput.ReadToEndAsync(ct);
                await process.StandardInput.WriteAsync(prompt.AsMemory(),ct).ConfigureAwait(false);
                process.StandardInput.Close();
                var wait=process.WaitForExitAsync(ct);
                while(!wait.IsCompleted){
                    await Task.WhenAny(wait,Task.Delay(250,ct)).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    AiPreferences.RequireLocal();
                    if(LocalUsers.Locked)throw new OperationCanceledException();
                }
                await Task.WhenAll(wait,errors,answer).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                AiPreferences.RequireLocal();
                if(process.ExitCode!=0 || LocalUsers.Locked)return null;
                // Some models append a second invented task after a blank line.
                // Only a finished first paragraph is eligible for display.
                string reply=FirstParagraph(await answer.ConfigureAwait(false));
                return reply.Length is >0 and <=16000 && !reply.Contains('\0') ? reply : null;
            }finally{
                if(!process.HasExited){
                    try{process.Kill();}catch(InvalidOperationException){}
                    process.WaitForExit(5000);
                }
            }
        }finally{Slot.Release();}
    }
}
