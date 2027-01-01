using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

// Optional stock-device mirroring uses a separately built protocol helper.
// The app still owns discovery, offer approval, player, telemetry and stop.
internal sealed class AirPlayCompatibilityReceiver:IAirPlayReceiveSession
{
    private sealed class Pending(AirPlayReceiveOffer view)
    {
        internal AirPlayReceiveOffer View=view;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<BroadcastSink> Consumer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly AirPlayReceiveReview review;
    private readonly LocalLink link;
    private readonly IPAddress sender;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource stop;
    private readonly object gate=new();
    private readonly Queue<MediaReceiverCommand> commands=new();
    private Task? work;
    private Pending? pending;
    private AirPlayReceiveStatus status;
    private string? pin;
    private bool disposed;
    internal static string Executable=>Path.Combine(AppContext.BaseDirectory,"Protocols","AirPlayBridge","MultiTunnelDL.AirPlayBridge.exe");
    internal static bool Available()=>OperatingSystem.IsWindows() && File.Exists(Executable);
    public string Id{get;}=Guid.NewGuid().ToString("N");
    public bool Active=>!disposed && !stop.IsCancellationRequested && work?.IsCompleted!=true;
    public string? Pin{get{lock(gate)return Active?pin:null;}}
    internal AirPlayCompatibilityReceiver(AirPlayReceiveReview review,LocalLink link,IPAddress sender,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Apple screen mirroring");
        if(link.IsIpv6 || !Available())throw new IOException(I18n.Diagnostic("Apple screen mirroring requires the set up IPv4 compatibility receiver.", "3dc600539a70"));
        this.review=review;this.link=link;this.sender=sender;this.allowed=allowed;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,"connecting",sender.ToString(),link.View.Address,review.Port,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),
            review.Discovery?"starting":"off",true,Backend:"apple-mirror");
    }
    public void Start()=>work=Task.Run(Run);
    public AirPlayReceiveStatus View(){lock(gate)return status with{Offer=pending?.View};}
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    private void Update(Func<AirPlayReceiveStatus,AirPlayReceiveStatus> change){lock(gate)status=change(status);}
    private async Task Guard()
    {
        try
        {
            while(Allowed() && link.Available())await Task.Delay(750,stop.Token).ConfigureAwait(false);
            if(!stop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
    }
    public bool Approve(AirPlayReceiveApproval request)
    {
        if(!request.Confirm || request.Id!=Id || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm the specific AirPlay offer.", "19ff44162663"));
        lock(gate)
        {
            if(pending is not {} found || found.View.Id!=request.Offer || found.View.Revision!=request.Revision ||
                found.View.State!="offered" || found.View.Deadline<DateTimeOffset.UtcNow)return false;
            found.View=found.View with{State=request.Accept?"accepted":"rejected"};
            status=status with{State=request.Accept?"preparing":"listening"};
            return found.Decision.TrySetResult(request.Accept);
        }
    }
    public async Task Attach(string offerId,BroadcastSink sink,CancellationToken token)
    {
        Pending selected;
        if(!Allowed())throw new IOException(I18n.Diagnostic("AirPlay reception has been revoked.", "2ba7176511d7"));
        lock(gate)
        {
            if(pending is not {} entry || entry.View.Id!=offerId || entry.View.State!="accepted" ||
                !entry.Consumer.TrySetResult(sink))throw new IOException(I18n.Diagnostic("AirPlay is no longer available.", "53bcbe4d66be"));
            selected=entry;
        }
        using var registration=token.Register(()=>{try{stop.Cancel();}catch(ObjectDisposedException){}});
        await selected.Finished.Task.WaitAsync(token).ConfigureAwait(false);
    }
    public bool CloseOffer(string offerId)
    {
        lock(gate)if(pending?.View.Id!=offerId)return false;
        try{stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    public MediaReceiverCommand[] TakeCommands(string offerId)
    {
        lock(gate)
        {
            if(pending?.View.Id!=offerId)return [];
            var result=commands.ToArray();commands.Clear();return result;
        }
    }
    public void Feedback(string offerId,MediaReceiverFeedback feedback)
    {
        lock(gate)if(pending?.View.Id==offerId)status=status with{PositionMs=feedback.PositionMs,DurationMs=feedback.DurationMs,
            Paused=feedback.Paused,Volume=feedback.Muted?0:feedback.Volume};
    }
    public byte[]? TakePhoto(string offerId)=>null;

    private async Task<Pending?> AwaitOffer(string title,CancellationToken token)
    {
        if(!Allowed())return null;
        Pending selected;
        lock(gate)
        {
            if(pending!=null)return null;
            selected=new(new(Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),"mirror",sender.ToString(),
                title.Length==0?"AirPlay screen":title,"H.264 · Image and sound",null,DateTimeOffset.UtcNow.AddSeconds(45)));
            pending=selected;pin=null;commands.Clear();
            status=status with{State="approval",VideoPackets=0,AudioPackets=0,Packets=0,Bytes=0,Lost=0,Invalid=0,Title=selected.View.Title};
        }
        try
        {
            if(await selected.Decision.Task.WaitAsync(TimeSpan.FromSeconds(45),token).ConfigureAwait(false))
                return selected;
        }
        catch(TimeoutException){}
        lock(gate)if(pending==selected){pending=null;status=status with{State="listening"};}
        selected.Finished.TrySetResult();return null;
    }
    private static async Task Send(Stream stream,byte command,CancellationToken token)
    {await stream.WriteAsync(new[]{command},token).ConfigureAwait(false);await stream.FlushAsync(token).ConfigureAwait(false);}
    private static async Task Discard(Stream stream,CancellationToken token)
    {
        byte[] buffer=new byte[4096];
        try{while(await stream.ReadAsync(buffer,token).ConfigureAwait(false)>0){}}
        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException){}
    }
    private ProcessStartInfo ProcessInfo(string mac)
    {
        var path=Executable;
        var info=new ProcessStartInfo(path)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(path)!
        };
        foreach(string argument in new[]{link.Address.ToString(),sender.ToString(),link.Index.ToString(CultureInfo.InvariantCulture),
            review.Port.ToString(CultureInfo.InvariantCulture),review.Name,mac})info.ArgumentList.Add(argument);
        if(review.PreferHevc)info.ArgumentList.Add("hevc");
        // The isolated helper has no need for the user's shell variables,
        // API credentials, home directory or global proxy configuration.
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        info.Environment.Clear();
        info.Environment["SystemRoot"]=windows;info.Environment["WINDIR"]=windows;
        info.Environment["PATH"]=info.WorkingDirectory+Path.PathSeparator+Environment.SystemDirectory;
        return info;
    }
    private async Task Run()
    {
        var token=stop.Token;Process? child=null;AirPlayBridgeMedia? media=null;BroadcastSink? sink=null;
        Task advertisement=Task.CompletedTask,stderr=Task.CompletedTask,guard=Guard();
        bool finished=false;
        SafeFileHandle? job=null;
        try
        {
            if(!Allowed())throw new OperationCanceledException(token);
            link.RequireAvailable();
            job=ManagedHelperProcess.CreateJob();
            byte[] mac=RandomNumberGenerator.GetBytes(6);mac[0]=(byte)((mac[0]&0xfc)|2);
            child=ManagedHelperProcess.Start(ProcessInfo(Convert.ToHexString(mac)),"AirPlay compatibility receiver could not be started.",job);
            stderr=Discard(child.StandardError.BaseStream,token);
            var input=child.StandardOutput.BaseStream;var output=child.StandardInput.BaseStream;
            using(var startup=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                startup.CancelAfter(TimeSpan.FromSeconds(15));
                var frame=await AirPlayBridgeWire.Read(input,startup.Token).ConfigureAwait(false);
                if(frame.Kind!=AirPlayBridgeWire.Ready)throw new IOException(I18n.Diagnostic("Apple screen mirroring could not be prepared.", "f21dc2610513"));
                var ready=AirPlayBridgeWire.ParseAdvertisement(frame.Payload);
                if(ready.DeviceId.Replace(":","",StringComparison.Ordinal)!=Convert.ToHexString(mac) || review.Port!=0 && ready.Port!=review.Port)
                    throw new IOException(I18n.Diagnostic("AirPlay compatibility receiver reports a different interface.", "1fe3f197e75c"));
                Update(old=>old with{State="listening",Port=ready.Port});
                if(review.Discovery)
                {
                    string host="mtdl-"+Convert.ToHexStringLower(mac)+".local";
                    advertisement=LocalServiceMdns.Advertise(link,
                        [new(AirPlayReceiveProtocol.AirPlayService,review.Name+"."+AirPlayReceiveProtocol.AirPlayService,ready.Port,ready.AirPlay),
                         new(AirPlayReceiveProtocol.RaopService,Convert.ToHexString(mac)+"@"+review.Name+"."+AirPlayReceiveProtocol.RaopService,
                            ready.Port,ready.Raop)],host,sender,Allowed,value=>Update(old=>old with{Discovery=value}),token);
                }
            }
            while(Allowed())
            {
                var frame=await AirPlayBridgeWire.Read(input,token).ConfigureAwait(false);
                if(frame.Kind==AirPlayBridgeWire.End)
                {
                    if(media!=null)
                    {
                        using var endingMedia=CancellationTokenSource.CreateLinkedTokenSource(token);endingMedia.CancelAfter(TimeSpan.FromSeconds(2));
                        await media.Complete(endingMedia.Token).ConfigureAwait(false);
                    }
                    finished=true;break;
                }
                if(frame.Kind==AirPlayBridgeWire.Error)throw new IOException(I18n.Diagnostic("The Apple compatibility recipient has interrupted the session.", "b6c7cd197f68"));
                if(frame.Kind==AirPlayBridgeWire.Pin)
                {
                    string value=System.Text.Encoding.ASCII.GetString(frame.Payload);
                    if(!value.All(char.IsAsciiDigit))throw new IOException(I18n.Diagnostic("Invalid AirPlay Coupling PIN.", "cc928e475be0"));
                    lock(gate)pin=value;
                    continue;
                }
                if(frame.Kind==AirPlayBridgeWire.Offer)
                {
                    var offer=await AwaitOffer(AirPlayBridgeWire.Text(frame.Payload),token).ConfigureAwait(false);
                    if(offer==null){await Send(output,(byte)'R',token).ConfigureAwait(false);continue;}
                    try
                    {
                        sink=await offer.Consumer.Task.WaitAsync(TimeSpan.FromSeconds(15),token).ConfigureAwait(false);
                        media=new(sink);
                        await Send(output,(byte)'A',token).ConfigureAwait(false);
                    }
                    catch(TimeoutException)
                    {
                        lock(gate){pending=null;offer.View=offer.View with{State="rejected"};status=status with{State="listening"};}
                        offer.Finished.TrySetResult();
                        await Send(output,(byte)'R',token).ConfigureAwait(false);
                    }
                    continue;
                }
                if(media==null)throw new IOException(I18n.Diagnostic("Apple media data was received before release.", "7ea0dae33515"));
                if(frame.Kind is AirPlayBridgeWire.Pause or AirPlayBridgeWire.Resume)
                {
                    lock(gate)if(commands.Count<32)commands.Enqueue(new(frame.Kind==AirPlayBridgeWire.Pause?"pause":"play"));
                    continue;
                }
                if(frame.Kind is not (AirPlayBridgeWire.AudioFormat or AirPlayBridgeWire.VideoFormat or AirPlayBridgeWire.Audio or AirPlayBridgeWire.Video))
                    throw new IOException(I18n.Diagnostic("Unknown Apple media data type.", "1e66d0004080"));
                await media.Process(frame,token).ConfigureAwait(false);
                Update(old=>old with{State=media.VideoPackets>0?"playing":"preparing",VideoPackets=media.VideoPackets,
                    AudioPackets=media.AudioPackets,Packets=media.VideoPackets+media.AudioPackets,Bytes=media.Bytes,Lost=sink!.PacketGaps,
                    VideoCodec=media.VideoCodec});
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception failure)when(failure is IOException or FormatException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or CryptographicException or OperationCanceledException)
        {
            if(!token.IsCancellationRequested)
                Update(old=>old with{State="failed",Issue=failure is IOException or FormatException?TvLibrary.Title(failure.Message,200):
                    "Apple screen mirroring could not continue."});
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(child!=null)
            {
                using var ending=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    if(!child.HasExited)
                    {
                        await Send(child.StandardInput.BaseStream,(byte)'S',ending.Token).ConfigureAwait(false);
                        child.StandardInput.Close();await child.WaitForExitAsync(ending.Token).ConfigureAwait(false);
                    }
                }
                catch(Exception failure)when(failure is IOException or InvalidOperationException or OperationCanceledException or
                    System.ComponentModel.Win32Exception)
                {
                    try{if(!child.HasExited)child.Kill(entireProcessTree:true);}catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception){}
                }
                finally{child.Dispose();}
            }
            job?.Dispose();
            await Task.WhenAll(advertisement,stderr,guard).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            media?.Dispose();
            if(media==null)sink?.Complete();
            lock(gate)
            {
                bool failed=status.State=="failed";
                if(pending is {} offer)
                {
                    if(failed && offer.Consumer.Task.IsCompletedSuccessfully)
                        offer.Finished.TrySetException(new IOException(I18n.Diagnostic("Apple screen mirroring has been interrupted.", "8f1d945708da")));
                    else offer.Finished.TrySetResult();
                }
                pending=null;pin=null;commands.Clear();
                status=status with{State=failed?"failed":finished?"finished":"stopped",Pairing=false,Discovery="off"};
            }
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        await stop.CancelAsync().ConfigureAwait(false);
        if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }
}
