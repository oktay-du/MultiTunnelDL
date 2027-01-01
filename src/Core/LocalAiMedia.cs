using System.Diagnostics;

namespace MultiTunnelDL.Core;

public static partial class LocalAiBridge
{
    public static SharedSetupStatus SharedSetupV3Status => SharedSetupV3.Inspect();
    public static bool PythonPolicyConfigured => PythonConfiguration().Configured;

    // One registry snapshot per response. A rejected v3 policy never reaches the adapter.
    public static (SharedSetupStatus Status, bool Configured) PythonConfiguration()
    {
        var status = SharedSetupV3Status;
        if (status.Approval == "approved") return (status, true);
        if (OperatingSystem.IsWindows() && status.Approval == "missing")
        {
            try
            {
                var policy = PythonApproval.ReadLegacy();
                policy.Authorize("MEDIA", policy.AI);
                policy.Authorize("STUDIO", policy.Training);
                return (status, true);
            }
            catch { }
        }
        return (status, false);
    }

    // The desktop and local CLI share one implementation. No HTTP, browser or MCP route.
    public static Task<string> Media(string action,string source,string target,string? option,CancellationToken token)
        =>Media(action,source,target,option,token,null);

    public static Task<string> Media(string action,string source,string target,string? option,CancellationToken token,
        IProgress<string>? progress)
    {
        if(action is not ("speech" or "cutout" or "scale" or "erase"))throw new FormatException(I18n.Diagnostic("Unknown action.", "1449ad80a6b5"));
        return JarvisGpu.Run(new(action),progress,
            scheduled=>PlaybackPriority.Run(scheduled,ct=>Task.Run(()=>ProcessMedia(action,source,target,option,ct),ct)),token);
    }

    // A warm model must not cross a profile, package root, or approval transition.
    // The opaque key is process-local and never part of a status or a public log.
    internal static string MediaSessionKey(PythonApproval policy, string action, string? jit,
        string code, string cache, string profile)
    {
        var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { policy, policy.FromV3, action, jit, code, cache, profile });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
    }

    static async Task<string> ProcessMedia(string action,string source,string target,string? option,CancellationToken ct)
    {
        using var slot=await EnterGpu(ct).ConfigureAwait(false);
        Guard(ct);
        bool speech=action=="speech";
        if(action is not ("speech" or "cutout" or "scale" or "erase"))throw new FormatException(I18n.Diagnostic("Unknown action.", "1449ad80a6b5"));
        if(speech && option is not ("de" or "en" or "tr" or "fr" or "es" or "it"))throw new FormatException(I18n.Diagnostic("Select language.", "64b930b982f0"));
        if(action=="erase" && string.IsNullOrWhiteSpace(option))throw new FormatException(I18n.Diagnostic("The mask is missing.", "c25c2cc48301"));
        if(action is "cutout" or "scale" && option!=null)throw new FormatException(I18n.Diagnostic("Unexpected argument.", "c5c8942729ce"));
        target=LocalShareFiles.ValidateVolumePath(target);
        var parent=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);
        string ext=speech?".txt":".png";
        if(!target.EndsWith(ext,StringComparison.OrdinalIgnoreCase)||File.Exists(target)||!Directory.Exists(parent))
            throw new FormatException((I18n.Diagnostic("A new local file with the extension", "7cc127ce122f") + " ")+ext+(" " + I18n.Diagnostic("elect.", "a3ab7c3eccad")));
        using var input=LocalShareFiles.Open(source);
        using var mask=action=="erase"?LocalShareFiles.Open(option!):null;
        if(!speech && input.Length>64000000 || mask?.Length>64000000)throw new FormatException(I18n.Diagnostic("Image or mask over 64 MB.", "237ba11c0ec6"));
        var root=Root;
        var scripts=Path.Combine(root,"tools","media");
        string cache=Path.Combine(root,"package-cache","media");
        var location=cache+".path";
        if(File.Exists(location)){
            using var f=LocalShareFiles.Open(location);
            if(f.Length>4096)throw new InvalidDataException();
            cache=LocalShareFiles.ValidatePath(new StreamReader(f).ReadToEnd().Trim());
        }
        using var python=PythonWorker.OpenHost("MEDIA",Path.Combine(cache,"env","Scripts","python.exe"),"21BB438C0D4A6F1F164B9A646F6EE000340185E5871180AEC06DB8D3F07C0082");
        using var code=Pin(Path.Combine(scripts,"run.py"),"8BFBB789CC6AEBABC750408E5B807E5F876FAFB62D90EA63D864662A678DD5BD");
        using var manifest=Pin(Path.Combine(scripts,"models.json"),"C4D2F22B61DB05278DE8F994A778356FD87C8212BB5207BDC34271285D5FE151");
        using var devices=Pin(Path.Combine(scripts,"devices.py"),"13EFA05282055CC88AA5C34E74E4B4C31930FAC605021E823A7B58531B4F27CE");
        using var script=Pin(Path.Combine(scripts,speech?"speech.py":"vision.py"),speech?
            "BA531657DAB0E1559126DF3CD33C3FD6E551936349C9474842100B4033E584D1":
            "35752BBA082E8110A88A1A8B67F995C55AEDB88D85587EC2F269BE7C9CD42F8D");
        using var ffmpeg=speech?Pin(Path.Combine(Local,@"Microsoft\WinGet\Packages\Gyan.FFmpeg.Shared_Microsoft.Winget.Source_8wekyb3d8bbwe\ffmpeg-9.1-full_build-shared\bin\ffmpeg.exe"),
            "D412D9E0370B8555F4A706442108761C11D9C874AB2881F35B27E653FD1C607E"):null;
        string temp=Path.Combine(parent,".mtdl-"+Guid.NewGuid().ToString("N")+ext);
        await PythonWorker.CheckSelected(python,ct).ConfigureAwait(false);
        var info=StartInfo(python.Name,scripts);
        // Import the pinned entry point once per action. The ONNX session is
        // cached in vision.load. The speech task opens a fresh stream per file.
        const string server="""
import sys,json,contextlib
from pathlib import Path
sys.path.insert(0,str(Path(sys.argv[1]).parent))
import run
def request(line):
    args=json.loads(line)
    with contextlib.redirect_stdout(sys.stderr):
        run.main(sys.argv[2],sys.argv[3],*args)
for line in sys.stdin:
    request(line)
    print('"ok"',flush=True)
    del line
""";
        PythonWorker.Configure(info,server,python);
        foreach(var a in new[]{code.Name,cache,action})info.ArgumentList.Add(a);
        var request=new List<string>{input.Name,temp};
        if(speech){request.Add(option!);request.Add(ffmpeg!.Name);}
        if(mask!=null)request.Add(mask.Name);
        Guard(ct);
        try {
            string key = MediaSessionKey(python.Approval, action, info.Environment["PYTHON_JIT"],
                code.Name, cache, Storage.Root);
            if(await Exchange(key,info,System.Text.Json.JsonSerializer.Serialize(request),ct).ConfigureAwait(false)!="ok")
                throw new InvalidDataException();
            Guard(ct);
            using(var result=LocalShareFiles.Open(temp)){
                if(result.Length<1)throw new InvalidDataException();
                if(!speech){
                    byte[] png=new byte[8]; result.ReadExactly(png);
                    if(!png.SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new InvalidDataException();
                }
            }
            Guard(ct);
            File.Move(temp,target,false);
            return target;
        } finally {
            if(File.Exists(temp))File.Delete(temp);
        }
    }
}
