using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed class SlimProtoOperation(string id,SlimProtoPlayer player,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly SlimProtoPlayer Player=player;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private SlimProtoOperation? slimProtoOperation;
    private SlimProtoPlayerStatus slimProtoLast=new();
    public SlimProtoPlayerStatus SlimProtoCurrent(){TvLibrary.Require();lock(gate)return slimProtoOperation?.Player.View()??slimProtoLast;}
    public SlimProtoPlayerStatus StartSlimProto(SlimProtoPlayerRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.ControlPort is <1 or >65535||request.Minutes is <1 or >240||
            request.AudioDevice is < -1 or >255||request.BufferMs is <50 or >2000||request.Volume is <0 or >100)
            throw new FormatException(I18n.Diagnostic("Confirm the selected LMS player share, audio output and session duration.", "9a312669fb3f"));
        string name=AirDropProtocol.DisplayName(request.Name,64);
        var device=SnapcastWaveOutput.Devices().FirstOrDefault(item=>item.Id==request.AudioDevice);
        if(device==null||request.AudioDeviceName!=null&&device.Name!=request.AudioDeviceName)
            throw new FormatException(I18n.Diagnostic("Re-select the desired Windows audio device.", "7f980f24f1a3"));
        lock(gate)
        {
            string root=Storage.Root;
            var service=PrivateMediaService(request.Profile);
            if(service.Kind!="lms"||!PrivateMediaAllowed(root,service,true))throw new FormatException(I18n.Diagnostic("Select a shared LMS profile.", "5f9e456a0229"));
            if(slimProtoOperation!=null)throw new IOException(I18n.Diagnostic("An LMS player is already open.", "498e736e2b7c"));
            var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
            if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("The native SlimProto variant requires a private IPv4 endpoint.", "c5adbe13b2e5"));
            string ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
            if(ffmpeg.Length==0)throw new FormatException(I18n.Diagnostic("FFmpeg for the LMS audio player.", "dc952ba27bfc"));
            byte[] identity=SHA256.HashData(Encoding.UTF8.GetBytes("MultiTunnelDL SlimProto\n"+root+"\n"+service.Id))[..6];
            identity[0]=(byte)((identity[0]|2)&0xfe);
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromMinutes(request.Minutes));
            string id=Guid.NewGuid().ToString("N");
            var player=new SlimProtoPlayer(id,service,request with{Name=name,AudioDeviceName=device.Name},link,peer,identity,ffmpeg,
                ()=>PrivateMediaAllowed(root,service,true));
            var operation=new SlimProtoOperation(id,player,stop);slimProtoOperation=operation;
            operation.Work=Task.Run(async()=>
            {
                try{await player.Run(stop.Token).ConfigureAwait(false);}
                finally
                {
                    lock(gate)if(slimProtoOperation==operation){slimProtoLast=player.View();slimProtoOperation=null;}
                    stop.Dispose();
                }
            });
            return player.View();
        }
    }
    public bool ControlSlimProto(SlimProtoPlayerAction request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific LMS player action.", "2267b84f9dfe"));
        SlimProtoOperation? operation;lock(gate)operation=slimProtoOperation?.Id==request.Id?slimProtoOperation:null;
        if(operation==null)return false;
        if(request.Action!="stop")return operation.Player.LocalAction(request);
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishSlimProto()
    {
        SlimProtoOperation? operation;lock(gate)operation=slimProtoOperation;
        if(operation==null)return;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
        if(operation.Work!=null)await operation.Work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
