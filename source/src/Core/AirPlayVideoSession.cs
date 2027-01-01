using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// A verified AirPlay video session owns its control, timing and event channels.
// It stays alive while the receiver uses the media URL and is closed on revocation.
internal sealed class AirPlayVideoSession:IAsyncDisposable
{
    private readonly AirPlayHapTransport control;
    private readonly AirPlayTiming timing;
    private readonly AirPlayHapTransport events;
    private readonly string session;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource lifetime;
    private readonly SemaphoreSlim commands=new(1,1);
    private readonly object closeGate=new();
    private readonly Task timingWorker,eventWorker,maintenance;
    private Task? closing;
    private int stopped;
    internal bool Active=>Volatile.Read(ref stopped)==0 && !lifetime.IsCancellationRequested && !maintenance.IsCompleted;
    internal string Revision{get;}=Guid.NewGuid().ToString("N");
    internal Service Service{get;}
    internal bool FairPlayAuthenticated{get;private init;}
    private AirPlayVideoSession(Service service,AirPlayHapTransport control,AirPlayTiming timing,AirPlayHapTransport events,
        string session,Func<bool> allowed,CancellationTokenSource lifetime,Task timingWorker,Task eventWorker)
    {
        Service=service;this.control=control;this.timing=timing;this.events=events;this.session=session;this.allowed=allowed;
        this.lifetime=lifetime;this.timingWorker=timingWorker;this.eventWorker=eventWorker;
        maintenance=Maintain();
    }
    internal static async Task<AirPlayVideoSession> Open(Service service,string session,Uri media,Func<bool> allowed,
        CancellationToken owner,CancellationToken token,IPAddress? adapter=null,bool transient=false)
    {
        if((service.AirPlayPairing==null&&!transient)||transient&&adapter==null || !allowed() || media.AbsoluteUri.Length>8192 || media.AbsoluteUri.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Select a paired AirPlay device and a valid media address.", "f9c1a732c880"));
        var lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        lifetime.CancelAfter(TimeSpan.FromHours(4));
        AirPlayHapTransport? control=null,events=null;
        AirPlayTiming? timing=null;
        Task? timerTask=null,eventTask=null;
        bool success=false;
        try
        {
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            setup.CancelAfter(TimeSpan.FromSeconds(35));
            var ct=setup.Token;
            control=transient?await AirPlayHap.Transient(service,session,ct,adapter!).ConfigureAwait(false):
                await AirPlayHap.Verify(service,session,ct,adapter).ConfigureAwait(false);
            bool fairPlay=await AirPlayFairPlaySender.Authenticate(service,control,session,allowed,ct).ConfigureAwait(false);
            timing=control.LocalAddress.IsIPv6LinkLocal?
                new AirPlayTiming(LocalLink.Select(control.LocalAddress.ToString(),service.TheaterBinding?.AdapterId),control.PeerAddress):
                new AirPlayTiming(control.LocalAddress,control.PeerAddress);
            timerTask=timing.Run(lifetime.Token);
            var identity=SHA256.HashData(Encoding.UTF8.GetBytes(service.AirPlayPairing?.ControllerId??session));
            identity[0]=(byte)((identity[0]&0xFC)|2);
            string identifier=string.Join(':',identity.Take(6).Select(value=>value.ToString("X2",CultureInfo.InvariantCulture)));
            var setupBody=AirPlayPlist.WriteBinary(new Dictionary<string,object>
            {
                ["deviceID"]=identifier,["macAddress"]=identifier,["sessionUUID"]=Guid.NewGuid().ToString("D").ToUpperInvariant(),
                ["timingPort"]=timing.Port,["timingProtocol"]="NTP",["name"]="MultiTunnelDL",["model"]="Windows",
                ["osName"]="Windows",["osVersion"]=Environment.OSVersion.Version.ToString(),
                ["senderSupportsRelay"]=false,["statsCollectionEnabled"]=false
            });
            var setupReply=await control.Rtsp("SETUP",null,session,ct,setupBody).ConfigureAwait(false);
            var setupInfo=AirPlayPlist.Binary(setupReply);
            if(!int.TryParse(setupInfo.GetValueOrDefault("eventPort"),NumberStyles.None,CultureInfo.InvariantCulture,out int eventPort) ||
                eventPort is <1 or >65535)throw new IOException(I18n.Diagnostic("The AirPlay device does not report a valid event channel.", "68385882642a"));
            for(int attempt=0;attempt<5;attempt++)
            {
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("AirPlay playback has been revoked.", "e6f4a9ae9f98"));
                try{events=await control.EventChannel(eventPort,ct).ConfigureAwait(false);break;}
                catch(SocketException)when(attempt<4){await Task.Delay(350,ct).ConfigureAwait(false);}
            }
            if(events==null)throw new IOException(I18n.Diagnostic("The AirPlay device’s event channel is not accessible.", "e9402ff18c5d"));
            eventTask=events.ReadEvents(lifetime.Token);
            await control.Rtsp("RECORD",null,session,ct).ConfigureAwait(false);
            var play=AirPlayPlist.WriteBinary(new Dictionary<string,object>
            {
                ["Content-Location"]=media.AbsoluteUri,["Start-Position-Seconds"]=0d,["uuid"]=Guid.NewGuid().ToString("D"),
                ["streamType"]=1,["mediaType"]="file",["rate"]=1d,["SenderMACAddress"]=identifier,
                ["clientBundleID"]="MultiTunnelDL",["clientProcName"]="MultiTunnelDL"
            });
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("AirPlay playback has been revoked.", "e6f4a9ae9f98"));
            await control.Request("POST","/play",session,ct,play,"application/x-apple-binary-plist",videoV2:true).ConfigureAwait(false);
            await control.Rtsp("POST","/rate?value=1.000000",session,ct).ConfigureAwait(false);
            if(!allowed() || eventTask.IsCompleted || timerTask.IsCompleted)
                throw new IOException(I18n.Diagnostic("The AirPlay playback session has ended.", "eb19424371a0"));
            var result=new AirPlayVideoSession(service,control,timing,events,session,allowed,lifetime,timerTask,eventTask){FairPlayAuthenticated=fairPlay};
            success=true;return result;
        }
        finally
        {
            if(!success)
            {
                await lifetime.CancelAsync().ConfigureAwait(false);events?.Dispose();timing?.Dispose();control?.Dispose();
                if(timerTask!=null)await timerTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if(eventTask!=null)await eventTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                lifetime.Dispose();
            }
        }
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception e)when(e is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }
    private async Task Maintain()
    {
        int failures=0;
        try
        {
            while(Permitted() && !eventWorker.IsCompleted && !timingWorker.IsCompleted)
            {
                await Task.Delay(TimeSpan.FromSeconds(2),lifetime.Token).ConfigureAwait(false);
                if(!Permitted())break;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await commands.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    if(!Permitted())break;
                    await control.Rtsp("POST","/feedback",session,timeout.Token,allowUnavailable:true).ConfigureAwait(false);
                    failures=0;
                }
                catch(IOException)
                {
                    if(++failures>=3)break;
                }
                finally{commands.Release();}
            }
        }
        catch(Exception e)when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or CryptographicException){}
        finally
        {
            Interlocked.Exchange(ref stopped,1);
            await lifetime.CancelAsync().ConfigureAwait(false);
            events.Dispose();timing.Dispose();
            await commands.WaitAsync().ConfigureAwait(false);
            try{control.Dispose();}
            finally{commands.Release();}
            await Task.WhenAll(timingWorker,eventWorker).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    internal async Task<bool> Command(string command,CancellationToken token,double? seekSeconds=null)
    {
        if(command is not ("pause" or "resume" or "stop" or "seek")||
            (command=="seek"?(seekSeconds is not double seek||!double.IsFinite(seek)||seek<0||seek>604800):seekSeconds.HasValue))
            throw new FormatException(I18n.Diagnostic("Invalid AirPlay playback action.", "987f664841b5"));
        if(!Active || command!="stop" && !Permitted())throw new IOException(I18n.Diagnostic("The AirPlay playback session is over.", "7f60aa8a31c6"));
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await commands.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            if(command=="stop")
            {
                await control.Request("POST","/stop",session,timeout.Token,videoV2:true).ConfigureAwait(false);
                await control.Rtsp("TEARDOWN",null,session,timeout.Token,allowUnavailable:true).ConfigureAwait(false);
            }
            else if(command=="seek")
            {
                byte[] status=await control.Request("GET","/playback-info",session,timeout.Token,allowUnavailable:true,videoV2:true)
                    .ConfigureAwait(false);
                if(AirPlayRenderer.PlaybackDuration(status) is not double duration||seekSeconds!.Value>=duration)
                    throw new FormatException(I18n.Diagnostic("The selected position is outside the current AirPlay media session.", "69557b832b75"));
                await control.Rtsp("POST","/scrub?position="+seekSeconds.Value.ToString("0.000000",CultureInfo.InvariantCulture),
                    session,timeout.Token).ConfigureAwait(false);
            }
            else await control.Rtsp("POST",command=="pause"?"/rate?value=0.000000":"/rate?value=1.000000",
                session,timeout.Token).ConfigureAwait(false);
            return true;
        }
        finally
        {
            commands.Release();
            if(command=="stop")await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }
    internal async Task<byte[]> ReadInfo(string path,CancellationToken token)
    {
        if(path is not ("server-info" or "playback-info"))throw new FormatException(I18n.Diagnostic("Invalid AirPlay status query.", "6b9ca9dd9343"));
        if(!Active || !Permitted())throw new IOException(I18n.Diagnostic("The AirPlay playback session is over.", "7f60aa8a31c6"));
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await commands.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            var result=await control.Request("GET","/"+path,session,timeout.Token,allowUnavailable:true,videoV2:true).ConfigureAwait(false);
            if(result.Length==0 && path=="server-info")return await control.Rtsp("GET","/info",session,timeout.Token,
                allowUnavailable:true).ConfigureAwait(false);
            return result;
        }
        finally{commands.Release();}
    }
    public ValueTask DisposeAsync()
    {
        lock(closeGate)return new(closing??=Close());
    }
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await maintenance.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
