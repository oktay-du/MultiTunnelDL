using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

// For D3D12VA the worker receives a read-only local file handle, never a media URL.
// GPU runtime libraries are selected independently of media input.
internal sealed class VideoRtx : IDisposable
{
    internal sealed record Capabilities(bool Sr,bool Fg,string Detail,bool Nr=false,bool Fsr=false,bool Xess=false)
    {
        internal PlaybackAdapters.Device? Device {get;init;}
        internal bool AmdFg {get;init;}
        internal bool IntelFg {get;init;}
        internal bool StreamChecked {get;init;}
        internal bool Stream3 {get;init;}
        internal bool Stream4 {get;init;}
        internal bool Mfg3 {get;init;}
        internal bool Mfg4 {get;init;}
        internal bool Fsr4 {get;init;}
        internal bool Package4 {get;init;}
    }
    internal static bool NeuralInstalled {
        get {try{return File.Exists(NeuralPath());}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return false;}}
    }
    internal static bool HasMfgMeasurement(PlaybackAdapters.Device gpu)=>StreamlineResult(gpu)!=0;
    internal enum ComponentState { Missing, Verified, Mismatch }
    internal sealed record PackageState(ComponentState Player, ComponentState Dlss,
        ComponentState Streamline, ComponentState Neural, ComponentState Helper);

    internal static PackageState InspectPackages()
    {
        static ComponentState Inspect(IEnumerable<(string File,string Sha)> pins)
        {
            bool missing = false;
            foreach (var (name, sha) in pins)
            {
                string path = Path.Combine(AppContext.BaseDirectory, name);
                if (!File.Exists(path)) { missing = true; continue; }
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length > 80000000 || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                    Convert.ToHexString(SHA256.HashData(input)) != sha)
                    return ComponentState.Mismatch;
            }
            return missing ? ComponentState.Missing : ComponentState.Verified;
        }
        var neural = ComponentState.Missing;
        if (NeuralInstalled)
        {
            string path = NeuralPath();
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            neural = input.Length == 276162560 && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) &&
                Convert.ToHexString(SHA256.HashData(input)) is
                "CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED" or
                "A8A237A967469C455A84654932B513AB656FBAA1E0C44504B1E1BF0890F902B8"
                ? ComponentState.Verified : ComponentState.Mismatch;
        }
        return new(Inspect(Required.Take(1)), Inspect(Required.Skip(1)), Inspect(Streamline), neural,
            Inspect([("gitc-uplift-helper64.exe","95709062C8D34477C66C54018117D79291E2629FFFDB6482A094A4BAF14F1847")]));
    }
    internal static async Task InstallPackage(bool streamline, bool runtimeOnly = false)
    {
        if(!LocalSessionGuard.SettingsAvailable || AiPreferences.Load().LocalDisabled)throw new UnauthorizedAccessException();
        string path=Path.Combine(AppContext.BaseDirectory,streamline?"Install-PlayerMFG.ps1":"Install-PlayerRTX.ps1");
        using var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 || locked.Length>65536 ||
            Convert.ToHexString(SHA256.HashData(locked))!=(streamline?"185712E4AA88E096E9F788EE56DE14B4BBCAA3A540CAF7D935CC8CAD3818870F":"23A10E932C73B5CBDC088C204FE47419AD74F85D7D4E221D4E59C8983C2EB307"))
            throw new InvalidDataException();
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory,RedirectStandardError=true};
        foreach(var value in new[]{"-NoProfile","-NonInteractive","-File",path})info.ArgumentList.Add(value);
        info.ArgumentList.Add("-PrepareOnly");
        if (streamline && runtimeOnly) info.ArgumentList.Add("-RuntimeOnly");
        using var setup=Process.Start(info)??throw new IOException();
        var errors=setup.StandardError.ReadToEndAsync();
        await setup.WaitForExitAsync();
        string detail=await errors;
        if(setup.ExitCode==0)return;
        if(detail.Contains("free space"))throw new IOException("space");
        if(detail.Contains("Unexpected file") || detail.Contains("hash mismatch") || detail.Contains("Unexpected DLL"))throw new InvalidDataException();
        throw new IOException("setup");
    }
    private static string NeuralPath()
    {
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MultiTunnelDL");
        string file=Path.Combine(folder,"VideoRTX.nr.path");
        var item=new FileInfo(file);
        if(!item.Exists || item.Length>4096 || item.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new FileNotFoundException();
        var path=File.ReadAllText(file).Trim();
        if(path.Length is <22 or >1023 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
           path.IndexOf(':',2)>=0 || !path.EndsWith(@"\nvngx_dlssnr.dll",StringComparison.Ordinal) ||
           !string.Equals(Path.GetFullPath(path),path,StringComparison.OrdinalIgnoreCase) ||
           new DriveInfo(path[..3]).DriveType!=DriveType.Fixed)throw new InvalidDataException();
        return path;
    }
    private static readonly (string File,string Sha)[] Required=[
        ("MultiTunnelDL.VideoRTX.exe","A8F9BBFB1C617E9E9F74C7C11DB400BD6FFCDF92DCBFA03C9E07294FBEA85D45"),
        ("nvngx_dlss.dll","D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E"),
        ("nvngx_dlssg.dll","8D59D49B36410DD6B62FEF2503A5871D347415BD85D943FA0848563A95DD50C7")
    ];
    private static readonly (string File,string Sha)[] Alternatives=[
        ("amd_fidelityfx_dx12.dll","12A5081257EC95B0B53AD51B4A87FB3C03F97FE0BBB59F9496968F8D50EF93A6"),
        ("libxess.dll","251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7"),
        ("amd_fidelityfx_upscaler_dx12.dll","AAD4FCCCCB29084A655F9A4F9F613BD22C8C03FB4A0F8840148CC6543B4CCACE")
    ];
    private static readonly (string File,string Sha)[] Presenters=[
        ("amd_fidelityfx_framegeneration_dx12.dll","E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6"),
        ("amd_fidelityfx_loader_dx12.dll","E2191D3C0828BE45EB8AFFD4E3EC0378F2293ADC345B772A7170EDCF3B021ECB"),
        ("libxell.dll","D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7"),
        ("libxess_fg.dll","EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27")
    ];
    private static readonly (string File,string Sha)[] Streamline=[
        ("sl.common.dll","38EEA3B4209AFC455636EA372B5933D65FCC13BECEC6C84D101DCFC4D8648F75"),
        ("sl.dlss_g.dll","3ED9538DF724993BEA8A050195A6A78B9C8C8A566D5B05ADE477AAB3C390E90F"),
        ("sl.dlss.dll","18871EEA87C90345DA97D8109FAA81EA7D5840E8D99B51B55B0E46CFA177F84E"),
        ("sl.interposer.dll","B1D7395AEBD7B9722841D64DCF7433680020B6A8E421F851C16D5BA0C2182EDF"),
        ("sl.pcl.dll","5698C38E722318681F215C9FE68E45B9BEDD51378ACC699D8EEE26E961E57770"),
        ("sl.reflex.dll","443577E869352436FF7EC8F4D9C90418D3E95368436CE219261E0F4F07A38122"),
        ("MFGUnlocker.dll","A9B1C01727FA72763BEF8F604E44EC165CE1C98272DE00719572B766A11CF28F")
    ];
    internal static bool StreamlineInstalled=>Required.Concat(Streamline).All(x=>File.Exists(Path.Combine(AppContext.BaseDirectory,x.File)));
    private static readonly (string Name,string Hash)[] DecoderLibraries=[
        ("avutil-61.dll","9F1310551040599FF02FFAC0BFB8DFD64C39A418BF88FB4A023605169DA9A36A"),
        ("avcodec-63.dll","681867C13355A458BFED0CD0308811947DBF7C0966980DA8BF6FC1D8E3BB3C12"),
        ("avformat-63.dll","CB0B375E21AC951F459AB6A537E9650C8F564C6CA2800604B954A8D33A3092A8"),
        ("swresample-7.dll","CB84FAA87156CB6BED9EAF808057F26BFA075728488AF498876ECC1D6A861847"),
        ("swscale-10.dll","65FDC78731A5F1CC3EEAAC2AA16623CA4BC922731C0ADD73B95AEE23A57D2B5C")
    ];
    private string? OpenDecoderLibraries(){
        var packages=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft","WinGet","Packages","Gyan.FFmpeg.Shared_Microsoft.Winget.Source_8wekyb3d8bbwe");
        var candidates=new List<string>{AppContext.BaseDirectory};
        var installed=Path.Combine(packages,"ffmpeg-9.1-full_build-shared","bin");
        if(Directory.Exists(installed))candidates.Add(installed);
        foreach(string folder in candidates){
            var files=new List<FileStream>();
            try{
                foreach(var (name,hash) in DecoderLibraries){
                    cancel.ThrowIfCancellationRequested();
                    var path=LocalShareFiles.ValidatePath(Path.Combine(folder,name));
                    var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    files.Add(stream);
                    if(stream.Length is <=0 or >150000000 || Convert.ToHexString(SHA256.HashData(stream))!=hash)
                        throw new InvalidDataException();
                }
                pins.AddRange(files);
                return folder;
            }catch(Exception error) when(error is IOException or UnauthorizedAccessException or FormatException){
                foreach(var file in files)file.Dispose();
            }catch{
                foreach(var file in files)file.Dispose();
                throw;
            }
        }
        return null;
    }
    private readonly List<FileStream> pins=[];
    private FileStream? decoderFile;
    internal bool HardwareDecode=>decoderFile!=null;
    private readonly Process process=new();
    private readonly System.Threading.Timer watchdog;
    private long deadline;
    private readonly CancellationToken cancel;
    private void Kill()
    {
        try{if(!process.HasExited)process.Kill();}catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
    }
    internal VideoRtx(CancellationToken cancel,string mode="",bool withNr=false,int scaler=0,PlaybackAdapters.Device? gpu=null,bool ngx=true,int backend=0,string? decoderSource=null)
    {
        this.cancel=cancel;
        AiPreferences.RequireLocal();
        if(mode is not ("" or "stack" or "check-nr" or "check-scale" or "check-fg") || (mode=="check-nr" && !withNr) || (mode=="" && withNr))throw new ArgumentException(nameof(mode));
        watchdog=new(_=>{if(cancel.IsCancellationRequested || Environment.TickCount64>Interlocked.Read(ref deadline))Kill();});
        try
        {
            string root=AppContext.BaseDirectory;
            if(backend is <0 or >7 || (mode=="check-fg" && backend==0) || (backend is 3 or 4 && !ngx) ||
               scaler is not (0 or 5 or 6 or 7) || (!ngx && ((withNr && backend<5) || (scaler==0 && backend==0))))throw new ArgumentOutOfRangeException(nameof(scaler));
            if((ngx || backend>=5) && gpu is {Nvidia:false})throw new InvalidOperationException();
            IEnumerable<(string File,string Sha)> files=ngx?Required:Required.Take(1);
            if(backend is 5 or 6)files=Required.Concat(Streamline);
            if(backend==1)files=files.Concat(Presenters.Take(2));
            if(backend==2)files=files.Concat(Presenters.Skip(2));
            if(scaler!=0)files=files.Append(Alternatives[scaler-5]);
            foreach(var (name,hash) in files)
            {
                cancel.ThrowIfCancellationRequested();
                string path=Path.Combine(root,name);
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
                var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                pins.Add(file);
                if(file.Length>80000000 || Convert.ToHexString(SHA256.HashData(file))!=hash)throw new InvalidDataException();
            }
            var info=new ProcessStartInfo(Path.Combine(root,Required[0].File)){
                UseShellExecute=false,WorkingDirectory=root,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true
            };
            if(mode!="")info.ArgumentList.Add(mode switch{
                "stack"=>backend is 5 or 6?(ngx?"sl-stack":"sl-scale"):ngx?"map-stack":"map-scale","check-scale"=>"check-scale-"+scaler,"check-fg"=>"check-fg-"+backend,_=>mode});
            if(withNr)info.ArgumentList.Add(NeuralPath());
            if(decoderSource!=null && backend==7 && OpenDecoderLibraries() is {} decoderBin){
                string path=LocalShareFiles.ValidatePath(decoderSource);
                decoderFile=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.RandomAccess);
                info.ArgumentList.Add("--decoder-bin="+decoderBin);
            }
            if(gpu!=null)info.ArgumentList.Add("--gpu="+gpu.Key);
            process.StartInfo=info;
            cancel.ThrowIfCancellationRequested();
            if(!process.Start())throw new IOException();
            if(mode=="stack"){
                process.ErrorDataReceived+=(_,e)=>{
                    if(e.Data is {Length:4} model && model[2]==' '){
                        if(model.StartsWith("SR ",StringComparison.Ordinal) && model[3] is >= 'J' and <= 'M')
                            SrOverride=(" " + I18n.Get("· Driver selects DLSS", "5bf4776f3161") + " ")+model[3];
                        if(model.StartsWith("FG ",StringComparison.Ordinal) && model[3] is >= 'A' and <= 'C')
                            FgOverride=(" " + I18n.Get("· Driver selects FG", "2b2adbafcf84") + " ")+model[3];
                    }
                    if(e.Data?.StartsWith("dxtrace ",StringComparison.Ordinal)==true &&
                        Environment.GetEnvironmentVariable("MTDL_XESS_TRACE")=="1")Console.Error.WriteLine(e.Data);
                    if(e.Data=="nr-shared-texture 00000001")NrShared=true;
                    if(e.Data=="decode-d3d12va 00000001")DecoderConfirmed=true;
                    if(e.Data is string line && System.Text.RegularExpressions.Regex.IsMatch(line,@"^[a-zA-Z0-9-]{1,45} [a-fA-F0-9]{8}$"))Diagnostic=line;
                };
                process.BeginErrorReadLine();
            }
            Arm(backend>=5?60000:30000);
            watchdog.Change(100,100);
        }
        catch{Dispose();throw;}
    }
    // No named memory, shared files or sockets. Send only a handle valid
    // in the exact child just started. The pipe serializes ownership transfers.
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DuplicateHandle(nint source,nint handle,nint destination,out nint duplicate,
        uint access,bool inherit,uint options);
    internal MemoryMappedViewAccessor Share(int size,BinaryWriter sink)
    {
        using var mapping=MemoryMappedFile.CreateNew(null,size,MemoryMappedFileAccess.ReadWrite);
        if(!DuplicateHandle(-1,mapping.SafeMemoryMappedFileHandle.DangerousGetHandle(),process.Handle,
            out var other,0,false,2))throw new IOException(I18n.Get("Graphics memory not available.", "e6717df98df0"));
        sink.Write((long)other);
        return mapping.CreateViewAccessor(0,size,MemoryMappedFileAccess.ReadWrite);
    }
    internal volatile string SrOverride="", FgOverride="";
    internal volatile string Diagnostic="";
    internal volatile bool NrShared,DecoderConfirmed;
    internal void SendMediaHandle(BinaryWriter writer)
    {
        if(decoderFile==null || !DuplicateHandle(-1,decoderFile.SafeFileHandle.DangerousGetHandle(),process.Handle,
            out var copy,0,false,2))throw new IOException(I18n.Get("The decoder could not open the video file.", "de98fba2decc"));
        writer.Write((long)copy);
    }
    internal void Arm(int ms=3000)=>Interlocked.Exchange(ref deadline,Environment.TickCount64+ms);
    internal Stream Writer=>process.StandardInput.BaseStream;
    internal Stream Reader=>process.StandardOutput.BaseStream;
    internal static Task<Capabilities> Probe(CancellationToken cancel)=>
        ProbeDevice(cancel,PlaybackAdapters.Select(DesktopAppearance.Current.PlaybackAdapter));
    // The foreground-only probe must never steal focus during automatic playback.
    // Cache successful presentation counts locally. File pins are still checked on
    // every worker launch, including when a previous measurement is reused.
    private static int StreamlineResult(PlaybackAdapters.Device gpu,int? save=null)
    {
        try{
            string folder=Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MultiTunnelDL");
            var file=Path.Combine(folder,"video-mfg-v1.txt");
            long driver=File.GetLastWriteTimeUtc(Path.Combine(Environment.SystemDirectory,"nvapi64.dll")).Ticks;
            string key=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                $"{gpu.Name}|{gpu.Memory}|{driver}|{Environment.OSVersion.Version}|{Required[0].Sha}|{Streamline[^1].Sha}")));
            var info=new FileInfo(file);
            if(info.Exists && ((info.Attributes&FileAttributes.ReparsePoint)!=0 || info.Length>80))return 0;
            if(save is int result){
                var tmp=Path.Combine(folder,Path.GetRandomFileName());
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(stream))writer.Write(key+result);
                try{File.Move(tmp,file,true);}finally{if(File.Exists(tmp))File.Delete(tmp);}
                return result;
            }
            if(!info.Exists)return 0;
            string token=File.ReadAllText(file);
            return token.Length==65 && token.StartsWith(key,StringComparison.Ordinal) && token[64] is >= '1' and <= '3'?token[64]-'0':0;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return 0;}
    }
    internal static Task<Capabilities> ProbeDevice(CancellationToken cancel,PlaybackAdapters.Device? gpu)=>ProbeCore(cancel,gpu,true);
    internal static Task<Capabilities> AutoProbe(CancellationToken cancel,PlaybackAdapters.Device? gpu)=>ProbeCore(cancel,gpu,false);
    // Targeted diagnostics still run the actual NGX and NR checks and require
    // the same GPU-specific MFG measurement as automatic playback.
    internal static Task<Capabilities> ProbeDlss(CancellationToken cancel,PlaybackAdapters.Device? gpu)=>ProbeCore(cancel,gpu,false,true);
    internal static Task<Capabilities> ProbeTwoScalers(CancellationToken cancel,PlaybackAdapters.Device? gpu)=>ProbeCore(cancel,gpu,false,false,true);
    private static Task<Capabilities> ProbeCore(CancellationToken cancel,PlaybackAdapters.Device? gpu,bool interactive,bool dlssOnly=false,bool twoScalers=false)=>Task.Run(()=>{
        if(gpu==null)return new Capabilities(false,false,I18n.Get("No hardware GPU available", "ef54af59bf92"));
        string Run(string mode,int scaler=0,int backend=0){
            cancel.ThrowIfCancellationRequested();
            try{
                using var w=new VideoRtx(cancel,mode,mode=="check-nr",scaler,gpu,scaler==0 && backend is not (1 or 2),backend);
                var errors=w.process.StandardError.ReadToEndAsync();
                var result=w.process.StandardOutput.ReadToEnd().Trim();
                errors.GetAwaiter().GetResult();
                w.process.WaitForExit();
                cancel.ThrowIfCancellationRequested();
                return w.process.ExitCode==0?result:"";
            }catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException){return "";}
        }
        bool Test(int index)=>Run("check-scale",index)==$"SCALE {index} {gpu.Vendor:x4} OK";
        bool package4=File.Exists(Path.Combine(AppContext.BaseDirectory,Alternatives[2].File));
        bool fsr=!dlssOnly && !twoScalers && Test(5),xess=!dlssOnly && Test(6),fsr4=!dlssOnly && !twoScalers && package4 && Test(7);
        string result=gpu.Nvidia?Run(""):"";
        bool sr=result.StartsWith("NGX SR=1 "),fg=result.EndsWith("FG=1");
        bool TestNeural()=>Run("check-nr").StartsWith("NR 960x540 applied=1 ",StringComparison.Ordinal);
        bool nr=sr && NeuralInstalled && TestNeural();
        if(sr && !nr && NeuralInstalled && !cancel.WaitHandle.WaitOne(400))nr=TestNeural();
        bool Generation(int id)=>Run("check-fg",0,id)==$"FG {id} {gpu.Vendor:x4} OK";
        bool amd=!dlssOnly && !twoScalers && Generation(1),intel=!dlssOnly && !twoScalers && Generation(2);
        bool addon=!twoScalers && fg && gpu.RtxSeries==40 && StreamlineInstalled;
        int cached=addon && !interactive?StreamlineResult(gpu):0;
        bool triple=!twoScalers && fg && (cached&1)==0 && Generation(3);
        bool quad=!twoScalers && fg && (cached&2)==0 && Generation(4);
        bool stream3=addon && !triple && (interactive?Generation(5):(cached&1)!=0);
        bool stream4=addon && !quad && (interactive?Generation(6):(cached&2)!=0);
        if(addon && interactive){
            cancel.ThrowIfCancellationRequested();
            StreamlineResult(gpu,(stream3?1:0)|(stream4?2:0));
        }
        var names=new List<string>();
        if(stream3)names.Add("Streamline MFG 3×");
        if(stream4)names.Add("Streamline MFG 4×");
        if(amd)names.Add("FSR FG");
        if(intel)names.Add("XeFG");
        if(triple)names.Add("MFG 3×");
        if(quad)names.Add("MFG 4×");
        if(sr)names.Add("DLSS");
        if(fg)names.Add("NVIDIA FG");
        if(nr)names.Add(I18n.Get("NR", "fbcebae39bd7"));
        if(fsr4)names.Add("FSR 4");
        if(fsr)names.Add("FSR 3.1");
        if(xess)names.Add("XeSS");
        return new Capabilities(sr,fg,gpu.Name+" · "+(names.Count==0?I18n.Get("Local filters", "8ab4b4a85c9e"):string.Join(", ",names)),nr,fsr,xess)
            {Device=gpu,Fsr4=fsr4,Package4=package4,AmdFg=amd,IntelFg=intel,Mfg3=triple || stream3,Mfg4=quad || stream4,StreamChecked=addon && (interactive || cached!=0),Stream3=stream3,Stream4=stream4};
    },cancel);
    public void Dispose()
    {
        watchdog.Dispose();
        try
        {
            if(!process.HasExited){
                process.StandardInput.Close();
                if(!process.WaitForExit(cancel.IsCancellationRequested?400:1200))Kill();
            }
        }
        catch(InvalidOperationException){}
        catch(IOException){Kill();}
        finally{process.Dispose();decoderFile?.Dispose();foreach(var file in pins)file.Dispose();}
    }
}
