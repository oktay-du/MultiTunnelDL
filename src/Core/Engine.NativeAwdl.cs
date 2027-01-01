using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record NativeAwdlRequest(string RadioPath,string WintunPath,string Name,string Country,int[] Channels,
    int Minutes=15,string? Card=null,string? Firmware=null,int? ProcessId=null,string? Revision=null,bool Confirm=false,
    string? MonitorInterface=null);
public sealed record NativeAwdlReview(string Revision,string RadioPath,string RadioSha256,string WintunPath,string WintunSha256,
    string Name,string Country,int[] Channels,int Minutes,string Mode,NativeAwdlCard? Card,int? ProcessId,
    string? Firmware,string? FirmwareSha256,AwdlMonitorCard? Monitor=null,string? PacketSha256=null);
public sealed record NativeAwdlStop(string Id,bool Confirm=false);

public sealed partial class Engine
{
    private sealed record AwdlDraft(NativeAwdlReview Review,string Root,long? ProcessStart);
    private sealed class AwdlOperation(string id,CancellationTokenSource stop)
    {
        internal string Id{get;}=id;
        internal CancellationTokenSource Stop{get;}=stop;
        internal Task? Work;
    }
    private readonly SemaphoreSlim nativeAwdlActions=new(1,1);
    private AwdlOperation? nativeAwdl;
    private NativeAwdlStatus nativeAwdlStatus=new();
    private static readonly string[] AwdlRadioNames=["nekodrop-radio.exe","nekodrop-radio-mt.exe","nekodrop-radio-mtk.exe",
        "nekodrop-radio-rtw89.exe","nekodrop-radio-rtl.exe","winawdl_radio.exe"];

    public static NativeAwdlCard[] NativeAwdlCards()
    {TvLibrary.Require();return WindowsRadioInventory.DedicatedAwdlCards();}
    public static AwdlMonitorCard[] NativeAwdlMonitorCards()
    {TvLibrary.Require();return AwdlMonitorInventory.Cards();}

    private static string NativeAwdlHash(string path)
    {
        using var file=LocalShareFiles.Open(path);
        if(file.Length is <=0 or >268435456)throw new IOException(I18n.Diagnostic("Invalid size of an AWDL component.", "501a58ea1a99"));
        return Convert.ToHexString(SHA256.HashData(file));
    }
    private static string NativeAwdlFirmwareHash(string directory)
    {
        if(!Directory.Exists(directory))throw new IOException(I18n.Diagnostic("Select the local firmware folder of the radio module.", "5397250ff4b1"));
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var entries=Directory.EnumerateFiles(directory,"*",new EnumerationOptions{RecurseSubdirectories=true,
            MaxRecursionDepth=8,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false})
            .Take(513).Order(StringComparer.Ordinal).ToArray();
        if(entries.Length is 0 or >512)throw new IOException(I18n.Diagnostic("The firmware folder must contain 1 to 512 local files.", "226a30d7d3b1"));
        long total=0;
        foreach(string file in entries)
        {
            using var input=LocalShareFiles.Open(file);
            total+=input.Length;
            if(total>536870912)throw new IOException(I18n.Diagnostic("The selected firmware folder is too large.", "7527b29a6d25"));
            byte[] name=Encoding.UTF8.GetBytes(Path.GetRelativePath(directory,file));
            hash.AppendData(BitConverter.GetBytes(name.Length));hash.AppendData(name);
            hash.AppendData(SHA256.HashData(input));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static bool AwdlAdmin()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity=WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    private AwdlDraft ReviewNativeAwdl(NativeAwdlRequest request)
    {
        TvLibrary.Require();
        if(!OperatingSystem.IsWindows()||!Environment.Is64BitProcess)throw new PlatformNotSupportedException("AWDL requires Windows x64.");
        lock(gate)
            if(!NetworkPermits(state.Settings,"https","fetch")||!NetworkPermits(state.Settings,"https","offer"))
                throw new IOException(I18n.Diagnostic("Local file sharing is blocked.", "770227703d6e"));
        if(request.Name==null||request.Name.Length==0||request.Name.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='-')||
            request.Name.Length>63||request.Name[0]=='-'||request.Name[^1]=='-')
            throw new FormatException(I18n.Diagnostic("Provide a local device name from 1–63 letters, numbers and hyphens.", "3e2bae185f4d"));
        string country=(request.Country??"").Trim().ToUpperInvariant();
        if(country.Length!=2||country.Any(c=>c is <'A' or >'Z')||country=="XX")
            throw new FormatException(I18n.Diagnostic("Indicate the actual two-digit country code of the radio site.", "a282a55eaf91"));
        int[] channels=request.Channels?.Distinct().Order().ToArray()??[];
        if(channels.Length is <1 or >3||channels.Any(channel=>channel is not (6 or 44 or 149))||
            channels.Contains(149)&&country is not ("US" or "CA")||request.Minutes is <1 or >120)
            throw new FormatException(I18n.Diagnostic("Select AWDL channels 6 and/or 44, in USA/Canada 149 optional, as well as runtime 1–120 minutes.", "fff9ae86a6ef"));
        string radio=LocalShareFiles.ValidatePath(request.RadioPath),wintun=LocalShareFiles.ValidatePath(request.WintunPath);
        if(!Path.GetFileName(wintun).Equals("wintun.dll",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select an existing AWDL radio backend and its local wintun.dll.", "6924447f68bb"));
        string mode;NativeAwdlCard? card=null;string? firmware=null,firmwareHash=null;long? start=null;
        AwdlMonitorCard? monitor=null;string? packetHash=null;
        if(request.MonitorInterface!=null)
        {
            if(request.ProcessId!=null||request.Card!=null||request.Firmware!=null||channels.Length!=1||
                !string.Equals(radio,AwdlMonitorInventory.LibraryPath,StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("For Npcap, select an already set up monitor radio card and exactly one channel.", "542c1126bbdb"));
            monitor=AwdlMonitorInventory.Require(request.MonitorInterface,channels[0]);
            packetHash=NativeAwdlHash(LocalShareFiles.ValidatePath(AwdlMonitorInventory.PacketPath));mode="npcap";
        }
        else if(!AwdlRadioNames.Contains(Path.GetFileName(radio),StringComparer.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select an existing dedicated AWDL radio backend.", "c3f5e4ccc87b"));
        else if(request.ProcessId is int pid)
        {
            if(pid<=0||request.Card!=null||request.Firmware!=null)throw new FormatException(I18n.Diagnostic("Select an existing dedicated radio process or a radio card.", "cfa83d418d8c"));
            using var process=Process.GetProcessById(pid);
            _=process.SafeHandle;
            if(process.HasExited||!string.Equals(process.MainModule?.FileName,radio,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The selected radio process does not fit the local program file.", "4126c8d2958c"));
            start=process.StartTime.ToUniversalTime().Ticks;mode="attach";
        }
        else
        {
            var cards=WindowsRadioInventory.DedicatedAwdlCards();
            if(cards.Length!=1||cards[0].InstanceId!=request.Card||cards[0].Problem!=null||cards[0].Helper.Length==0)
                throw new IOException(I18n.Diagnostic("Exactly one already set up for AWDL, functional dedicated radio card is needed.", "f67e375d1fae"));
            card=cards[0];
            if(!Path.GetFileName(radio).Equals(card.Helper,StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("Select the backend suitable for the dedicated radio card.", "60453b55ed99"));
            firmware=LocalShareFiles.ValidatePath(request.Firmware??throw new FormatException(I18n.Diagnostic("Select the firmware folder.", "18c70d9e344c")));
            firmwareHash=NativeAwdlFirmwareHash(firmware);mode="launch";
        }
        string radioHash=NativeAwdlHash(radio),wintunHash=NativeAwdlHash(wintun),root=Storage.Root;
        string revision=BroadcastRevision(new{root,radio,radioHash,wintun,wintunHash,request.Name,country,channels,request.Minutes,
            mode,card,request.ProcessId,start,firmware,firmwareHash,monitor,packetHash});
        return new(new(revision,radio,radioHash,wintun,wintunHash,request.Name,country,channels,request.Minutes,mode,card,
            request.ProcessId,firmware,firmwareHash,monitor,packetHash),root,start);
    }
    public NativeAwdlReview PreviewNativeAwdl(NativeAwdlRequest request)=>ReviewNativeAwdl(request).Review;
    public NativeAwdlStatus NativeAwdlCurrent()
    {TvLibrary.Require();lock(gate)return nativeAwdlStatus;}

    public async Task<NativeAwdlStatus> StartNativeAwdl(NativeAwdlRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Expressly confirm your own AWDL radio link.", "e8dc6a45cda0"));
        OfflineTestGuard.RequireLive("Native AWDL radio link");
        await nativeAwdlActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(!AwdlAdmin())throw new IOException(I18n.Diagnostic("The local AWDL adapter requires administrator rights.", "92c0555e600d"));
            lock(gate)if(nativeAwdl!=null)throw new IOException(I18n.Diagnostic("A separate AWDL radio link is already running.", "5ec4ad36b954"));
            var draft=ReviewNativeAwdl(request);
            if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Check the AWDL radio link again before launch.", "19468d14107d"));
            token.ThrowIfCancellationRequested();
            lock(gate)
            {
                TvLibrary.Require(draft.Root);
                if(nativeAwdl!=null)throw new IOException(I18n.Diagnostic("A separate AWDL radio link is already running.", "5ec4ad36b954"));
                var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                stop.CancelAfter(TimeSpan.FromMinutes(draft.Review.Minutes));
                var operation=new AwdlOperation(Guid.NewGuid().ToString("N"),stop);
                nativeAwdl=operation;nativeAwdlStatus=new("starting",operation.Id);
                operation.Work=Task.Run(()=>RunNativeAwdl(operation,draft));
                return nativeAwdlStatus;
            }
        }
        finally{nativeAwdlActions.Release();}
    }
    private async Task RunNativeAwdl(AwdlOperation operation,AwdlDraft draft)
    {
        string finish="stopped";string? issue=null;
        var token=operation.Stop.Token;var review=draft.Review;
        Process? process=null;SafeFileHandle? job=null;bool owned=false;
        FileStream? radioFile=null,wintunFile=null,packetFile=null;
        bool Allowed()
        {
            if(token.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=draft.Root)return false;
            lock(gate)return nativeAwdl==operation&&NetworkPermits(state.Settings,"https","offer")&&NetworkPermits(state.Settings,"https","fetch");
        }
        void Update(NativeAwdlStatus value)
        {lock(gate)if(nativeAwdl==operation)nativeAwdlStatus=value with{Id=operation.Id};}
        try
        {
            // An active provider may own both the hardware and the pipe.
            // Leave it to the existing AWDL adapter integration.
            if(LocalLink.Adapters().Any(NativeAwdlProvider.IsLink))throw new IOException(I18n.Diagnostic("An existing AWDL adapter is already active.", "4b0803a040ac"));
            var provider=await NativeAwdlProvider.ReadStatus(token).ConfigureAwait(false);
            if(provider.State is not ("unavailable" or "radio-off"))
                throw new IOException(I18n.Diagnostic("Another AWDL radio service is active or its state is not unique.", "25d6594c528e"));
            radioFile=LocalShareFiles.Open(review.RadioPath);wintunFile=LocalShareFiles.Open(review.WintunPath);
            if(Convert.ToHexString(await SHA256.HashDataAsync(radioFile,token))!=review.RadioSha256||
                Convert.ToHexString(await SHA256.HashDataAsync(wintunFile,token))!=review.WintunSha256)
                throw new IOException(I18n.Diagnostic("A selected AWDL component has been changed.", "7f4ea9b96b42"));
            if(!Allowed())return;
            if(review.Monitor is {} monitor)
            {
                if(AwdlMonitorInventory.Require(monitor.InterfaceId,monitor.Channel)!=monitor)
                    throw new IOException(I18n.Diagnostic("The dedicated monitor radio card has been changed.", "91745fa67b7c"));
                packetFile=LocalShareFiles.Open(AwdlMonitorInventory.PacketPath);
                if(Convert.ToHexString(await SHA256.HashDataAsync(packetFile,token).ConfigureAwait(false))!=review.PacketSha256)
                    throw new IOException(I18n.Diagnostic("The existing Npcap runtime has been changed.", "a92c199c9948"));
            }
            else if(review.ProcessId is int pid)
            {
                process=Process.GetProcessById(pid);_=process.SafeHandle;
                if(process.HasExited||process.StartTime.ToUniversalTime().Ticks!=draft.ProcessStart||
                    !string.Equals(process.MainModule?.FileName,review.RadioPath,StringComparison.OrdinalIgnoreCase))
                    throw new IOException(I18n.Diagnostic("The selected AWDL radio process has been changed.", "798c1052cbbe"));
            }
            else
            {
                var cards=WindowsRadioInventory.DedicatedAwdlCards();
                if(cards.Length!=1||cards[0]!=review.Card||NativeAwdlFirmwareHash(review.Firmware!)!=review.FirmwareSha256)
                    throw new IOException(I18n.Diagnostic("The dedicated radio card or firmware has been changed.", "0708cb0ac5b2"));
                foreach(string backend in AwdlRadioNames)
                {
                    var existing=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(backend));
                    try{if(existing.Length>0)throw new IOException(I18n.Diagnostic("An existing radio process must first be closed.", "08d16ed15b8b"));}
                    finally{foreach(var item in existing)item.Dispose();}
                }
                if(!Allowed())return;
                var start=new ProcessStartInfo(review.RadioPath){UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    WorkingDirectory=Path.GetDirectoryName(review.RadioPath)!};
                start.ArgumentList.Add(review.Channels[0].ToString(System.Globalization.CultureInfo.InvariantCulture));
                start.ArgumentList.Add("--width");start.ArgumentList.Add("20");
                start.ArgumentList.Add("--country");start.ArgumentList.Add(review.Country);
                start.ArgumentList.Add(review.Card!.FirmwareOption);start.ArgumentList.Add(review.Firmware!);
                if(review.Card.ChipOption!=null)start.ArgumentList.Add(review.Card.ChipOption);
                job=ManagedHelperProcess.CreateJob();
                process=ManagedHelperProcess.Start(start,"The selected AWDL radio service could not be started.",job);
                owned=true;
                process.OutputDataReceived+=(_,_)=>{};process.ErrorDataReceived+=(_,_)=>{};
                process.BeginOutputReadLine();process.BeginErrorReadLine();
            }
            byte[] identity=review.Monitor!=null?Convert.FromHexString(review.Monitor.Mac.Replace(":","",StringComparison.Ordinal)):
                RandomNumberGenerator.GetBytes(6);
            if(review.Monitor==null)identity[0]=(byte)((identity[0]&0xfc)|2);
            var mac=AwdlMac.Read(identity);var channels=review.Channels.Select(channel=>(byte)channel).ToArray();
            using IAwdlRadio radio=review.Monitor is {} fixedCard?new AwdlNpcapRadio(review.RadioPath,fixedCard):
                await AwdlRadioPipe.Connect(process!,mac,channels,token).ConfigureAwait(false);
            if(!Allowed())return;
            using var tun=new NativeAwdlTun(review.WintunPath,mac);
            if(!Allowed())return;
            Update(new("starting",Adapter:tun.Alias,Address:tun.ScopedAddress,Channel:radio.Channel));
            var session=new AwdlLinkSession(radio,tun,mac,review.Name,channels,Allowed,Update,review.Country);
            await session.Run(token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(Allowed()){finish="failed";issue=TvLibrary.Title(error.Message,240);}}
        finally
        {
            if(owned&&process!=null)
            {
                try
                {
                    if(!process.HasExited)
                    {
                        using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await process.StandardInput.WriteLineAsync("quit".AsMemory(),wait.Token).ConfigureAwait(false);
                        await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                    }
                }
                catch(Exception error)when(error is IOException or InvalidOperationException or OperationCanceledException){}
            }
            job?.Dispose();process?.Dispose();wintunFile?.Dispose();radioFile?.Dispose();packetFile?.Dispose();
            lock(gate)if(nativeAwdl==operation)
            {
                nativeAwdlStatus=nativeAwdlStatus with{State=finish,Issue=issue,Adapter=null,Address=null,Channel=0,Peers=[]};
                nativeAwdl=null;
            }
            operation.Stop.Dispose();
        }
    }
    public async Task<bool> StopNativeAwdl(NativeAwdlStop request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected AWDL radio link.", "fc1961a8583b"));
        AwdlOperation? operation;lock(gate)operation=nativeAwdl?.Id==request.Id?nativeAwdl:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){return false;}
        if(operation.Work!=null)await operation.Work.WaitAsync(token).ConfigureAwait(false);
        return true;
    }
    private async Task FinishNativeAwdl()
    {
        AwdlOperation? operation;lock(gate)operation=nativeAwdl;
        if(operation==null)return;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
        if(operation.Work!=null)await operation.Work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
