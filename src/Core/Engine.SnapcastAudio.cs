namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed class SnapcastOperation(string id,SnapcastAudio receiver,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly SnapcastAudio Receiver=receiver;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private SnapcastOperation? snapcastOperation;
    private SnapcastListenStatus snapcastLast=new();
    public SnapcastAudioCapabilities SnapcastCapabilities()=>SavedSnapcastCapabilities();
    public static SnapcastAudioCapabilities SavedSnapcastCapabilities()
    {
        TvLibrary.Require();
        bool compressed=SnapcastCodec.Available();
        return new(SnapcastWaveOutput.Devices(),compressed?["pcm","flac","opus","ogg-vorbis"]:["pcm","flac"],compressed,
            SnapcastCodec.EncoderAvailable()?["pcm","flac","opus","ogg"]:["pcm","flac"]);
    }
    public SnapcastListenStatus SnapcastListenCurrent()
    {TvLibrary.Require();lock(gate)return snapcastOperation?.Receiver.View()??snapcastLast;}
    public SnapcastListenStatus StartSnapcastListen(SnapcastListenRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Port is <1 or >65535||request.Minutes is <1 or >120||
            request.OutputLatencyMs is < -1000 or >2000||request.AudioDevice is < -1 or >255||
            (request.User==null)!=(request.Password==null))
            throw new FormatException(I18n.Diagnostic("Confirm the selected Snapcast device, audio port and playback time.", "079e5a09dd5b"));
        string name=AirDropProtocol.DisplayName(request.Name,80);
        if(request.User!=null&&(request.User.Contains(':')||request.User.Length==0))throw new FormatException("Invalid Snapcast username.");
        _=PrivateMediaControl.Text(request.User,128);_=PrivateMediaControl.Text(request.Password,256);
        var output=SnapcastWaveOutput.Devices().FirstOrDefault(item=>item.Id==request.AudioDevice);
        if(output==null||request.AudioDeviceName!=null&&request.AudioDeviceName!=output.Name)
            throw new FormatException(I18n.Diagnostic("Re-select the desired Windows audio device.", "7f980f24f1a3"));
        lock(gate)
        {
            var service=PrivateMediaService(request.Profile);string root=Storage.Root;
            if(service.Kind!="snapcast"||!PrivateMediaAllowed(root,service,false))throw new FormatException(I18n.Diagnostic("Select a shared Snapcast profile.", "928654d404d0"));
            if(snapcastOperation!=null)throw new IOException(I18n.Diagnostic("A snapcast output is already running.", "8e4a9b415814"));
            var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromMinutes(request.Minutes));
            var id=Guid.NewGuid().ToString("N");
            var receiver=new SnapcastAudio(id,link,peer,request with{Name=name,AudioDeviceName=output.Name},()=>PrivateMediaAllowed(root,service,false));
            var operation=new SnapcastOperation(id,receiver,stop);snapcastOperation=operation;
            operation.Work=Task.Run(async()=>
            {
                try{await receiver.Run(stop.Token).ConfigureAwait(false);}
                catch(OperationCanceledException){}
                finally
                {
                    lock(gate)if(snapcastOperation==operation)
                    {
                        snapcastLast=receiver.View();
                        if(snapcastLast.State!="failed")snapcastLast=snapcastLast with{State="stopped"};
                        snapcastOperation=null;
                    }
                    stop.Dispose();
                }
            });
            return receiver.View();
        }
    }
    public bool StopSnapcastListen(SnapcastListenStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Snapcast output.", "32b4385835a1"));
        SnapcastOperation? operation;lock(gate)operation=snapcastOperation?.Id==request.Id?snapcastOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishSnapcastListen()
    {
        Task? work;lock(gate)work=snapcastOperation?.Work;
        if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
