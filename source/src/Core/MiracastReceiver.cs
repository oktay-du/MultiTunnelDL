using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record MiracastReceiveStatus(string State="idle",string? Source=null,int RtpPort=0,int Height=0,
    long Packets=0,long Bytes=0,long Lost=0,long Duplicates=0,long Invalid=0,long DecoderGaps=0,string? Issue=null,string? Id=null,
    string? Security=null,string? Pin=null,MirrorRecordingStatus? Recording=null,MiracastInputStatus? Input=null);

internal sealed class MiracastReceiver(LocalLink link,IPAddress source,int port,int height,BroadcastSink output,Func<bool> allowed,
    bool infrastructure=false,bool discovery=false,string name="MultiTunnelDL",string security="auto",
    bool inputBackChannel=false,Func<bool>? inputAllowed=null,bool xiaomi=false,bool completeOutput=true,XiaomiCameraMedia? camera=null)
{
    private readonly object gate=new();
    private MiracastReceiveStatus status=new("connecting",source.ToString(),Height:height);
    private MiracastRtp? rtp;
    private string target="",session="";
    private int sequence;
    private bool configured,setup,playing,closed;
    private bool canRequestIdr;
    private MiracastUibc? input;
    internal MiracastReceiveStatus Status
    {
        get
        {
            lock(gate)return status with{Packets=rtp?.Packets??status.Packets,Bytes=rtp?.Bytes??status.Bytes,
                Lost=rtp?.Gaps??status.Lost,Duplicates=rtp?.Duplicates??status.Duplicates,Invalid=rtp?.Invalid??status.Invalid,
                DecoderGaps=output.PacketGaps,Input=input?.Status??status.Input};
        }
    }
    private void State(string value,string? issue=null)
    {
        lock(gate)status=Status with{State=value,Issue=issue,Pin=null};
    }
    private void Guard()
    {
        if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("The Miracast session was terminated.", "aaebf6817903"));
    }
    private async Task Handle(Stream stream,WfdMessage request,CancellationToken token)
    {
        Guard();
        if(request.Response)throw new IOException(I18n.Diagnostic("Unexpected Miracast RTSP response.", "6e0183279252"));
        if(request.Method!="OPTIONS" && request.Target!=WfdRtsp.Control && request.Target!=target)
        {
            await WfdRtsp.Reply(stream,request,400,token).ConfigureAwait(false);
            throw new IOException(I18n.Diagnostic("Miracast RTSP request has changed the agreed target.", "3cd31812d688"));
        }
        string requestedSession=WfdRtsp.Session(request);
        if(session.Length>0 && requestedSession.Length>0 && requestedSession!=session)
            throw new IOException(I18n.Diagnostic("Miracast session identifier has been changed.", "223f49f8fbca"));
        switch(request.Method)
        {
            case "OPTIONS":
                await WfdRtsp.Reply(stream,request,200,token,fields:new(){{"Public",WfdRtsp.Methods}}).ConfigureAwait(false);
                break;
            case "GET_PARAMETER":
                string body=request.Body.Length==0?"":WfdRtsp.Capabilities(request.Body,rtp!.Port,height,
                    inputBackChannel:input!=null&&inputAllowed?.Invoke()==true,xiaomi:xiaomi,camera:camera!=null);
                if(request.Body.Contains("wfd_idr_request_capability",StringComparison.OrdinalIgnoreCase))canRequestIdr=true;
                await WfdRtsp.Reply(stream,request,200,token,body).ConfigureAwait(false);
                break;
            case "SET_PARAMETER":
                var selected=WfdRtsp.Parameters(request.Body,true);
                try
                {
                    WfdRtsp.ValidateSelection(selected,rtp!.Port,height,camera!=null);
                    if(selected.TryGetValue("wfd_presentation_URL",out var presentation))
                    {
                        string offered=WfdRtsp.Presentation(presentation,link,source,port,xiaomi);
                        if(target.Length>0 && target!=offered)throw new IOException(I18n.Diagnostic("Miracast media target has been changed.", "718a9ed1d31b"));
                        target=offered;
                    }
                    if(selected.ContainsKey("wfd_video_formats") && target.Length>0)configured=true;
                }
                catch(IOException){await WfdRtsp.Reply(stream,request,451,token).ConfigureAwait(false);throw;}
                string trigger=selected.GetValueOrDefault("wfd_trigger_method","").ToUpperInvariant();
                bool valid=trigger switch
                {
                    ""=>true,"SETUP"=>configured && !playing,"TEARDOWN"=>true,
                    _=>false
                };
                if(!valid){await WfdRtsp.Reply(stream,request,455,token).ConfigureAwait(false);break;}
                await WfdRtsp.Reply(stream,request,200,token).ConfigureAwait(false);
                if(input!=null&&trigger!="TEARDOWN")
                    await input.Negotiate(selected,token).ConfigureAwait(false);
                if(trigger=="SETUP")setup=true;
                if(trigger=="TEARDOWN")closed=true;
                break;
            case "TEARDOWN":
                await WfdRtsp.Reply(stream,request,200,token).ConfigureAwait(false);closed=true;break;
            default:
                await WfdRtsp.Reply(stream,request,405,token).ConfigureAwait(false);break;
        }
    }
    private async Task<WfdMessage> Exchange(Stream stream,string method,string destination,CancellationToken token,
        Dictionary<string,string>? headers=null,string body="")
    {
        int current=++sequence;
        Guard();
        await WfdRtsp.Request(stream,method,destination,current,session,body,token,headers).ConfigureAwait(false);
        while(!closed)
        {
            var message=await WfdRtsp.Read(stream,token).ConfigureAwait(false);
            if(message.Response)
            {
                if(message.Sequence!=current || message.Status!=200)
                    throw new IOException($"Miracast {method} {I18n.Diagnostic("has not been confirmed (", "e608dd884883")}{message.Status}).");
                return message;
            }
            await Handle(stream,message,token).ConfigureAwait(false);
        }
        throw new IOException(I18n.Diagnostic("The Miracast source has ended the session.", "564dfe59bf4c"));
    }
    internal async Task Run(CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Miracast reception");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            Guard();
            using var udp=new MiracastRtp(link,source,output,adjacentRtcp:xiaomi,compatiblePayload:xiaomi,
                payloadConsumer:camera==null?null:camera.Feed);
            lock(gate){rtp=udp;status=status with{RtpPort=udp.Port};}
            if(infrastructure)State("waiting-source");
            void SecurityProgress(string stage,string? pin)
            {
                lock(gate)status=status with{State=stage=="ready"?status.State:stage,Pin=pin};
            }
            using var mice=infrastructure?await MiceSession.Listen(link,source,port,name,discovery,allowed,stop.Token,
                security,SecurityProgress).ConfigureAwait(false):null;
            lock(gate)status=status with{Security=mice?.Security??"none",Pin=null};
            using var backChannel=inputBackChannel&&inputAllowed!=null?
                new MiracastUibc(link,source,inputAllowed,mice==null?null:mice.EncodeUibc):null;
            lock(gate)input=backChannel;
            using var handshake=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(25));
            using var control=await link.Connect(source,port,handshake.Token).ConfigureAwait(false);
            State("negotiating");
            var m1=await WfdRtsp.Read(control,handshake.Token).ConfigureAwait(false);
            if(m1.Method!="OPTIONS" || m1.Response)throw new IOException(I18n.Diagnostic("The Miracast source does not start a Wi-Fi display session.", "0f9721eadd51"));
            await Handle(control,m1,handshake.Token).ConfigureAwait(false);
            var m2=await Exchange(control,"OPTIONS","*",handshake.Token,new(){{"Require",WfdRtsp.Feature}}).ConfigureAwait(false);
            if(!m2.Header("Public").Contains(WfdRtsp.Feature,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The opposite office does not confirm Wi-Fi Display.", "bce9eb299aac"));
            while(!setup && !closed)await Handle(control,await WfdRtsp.Read(control,handshake.Token).ConfigureAwait(false),handshake.Token).ConfigureAwait(false);
            if(closed || !configured)throw new IOException(I18n.Diagnostic("Miracast has not agreed on any media parameters.", "afce5b08d72d"));
            var m6=await Exchange(control,"SETUP",target,handshake.Token,new()
                {{"Transport",xiaomi?$"RTP/AVP/UDP;unicast;client_port={udp.Port}-{udp.RtcpPort}":$"RTP/AVP/UDP;unicast;client_port={udp.Port}"}}).ConfigureAwait(false);
            session=WfdRtsp.Session(m6);
            udp.SetSenderPort(WfdRtsp.ServerPort(m6,udp.Port));
            await Exchange(control,"PLAY",target,handshake.Token).ConfigureAwait(false);
            playing=true;if(xiaomi)canRequestIdr=true;State("receiving");
            Func<byte[],byte[]?>? decrypt=mice==null?null:mice.DecodeRtp;
            var data=udp.Receive(allowed,stop.Token,decrypt);
            var signaling=Monitor(control,stop.Token);
            var infrastructureControl=mice?.WatchStop(stop.Token);
            var tasks=new List<Task>{data,signaling};
            if(infrastructureControl!=null)tasks.Add(infrastructureControl);
            if(xiaomi)tasks.Add(udp.ReceiveControl(allowed,stop.Token));
            try
            {
                var done=await Task.WhenAny(tasks).ConfigureAwait(false);
                await done.ConfigureAwait(false);
            }
            finally
            {
                if(backChannel!=null)await backChannel.Close().ConfigureAwait(false);
                stop.Cancel();
                try{await Task.WhenAll(tasks).ConfigureAwait(false);}
                catch(Exception error) when(error is OperationCanceledException or IOException or System.Net.Sockets.SocketException or CryptographicException){}
                if(playing && !closed && allowed() && link.Available())
                {
                    using var ending=new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try{await WfdRtsp.Request(control,"TEARDOWN",target,++sequence,session,"",ending.Token).ConfigureAwait(false);}
                    catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException){}
                    if(mice!=null)
                    {
                        try{await mice.Stop(ending.Token).ConfigureAwait(false);}
                        catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException or CryptographicException){}
                    }
                }
            }
            State("finished");
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){State("stopped");}
        catch(Exception error)when(error is IOException or FormatException or System.Net.Sockets.SocketException or OperationCanceledException or CryptographicException)
        {
            State("failed",error is IOException or CryptographicException?error.Message:"Miracast connection could not be established or maintained.");
            throw;
        }
        finally
        {
            lock(gate){status=Status;rtp=null;input=null;}
            if(completeOutput)output.Complete();
        }
    }
    internal Task<bool> SendInput(MiracastInputRequest request,CancellationToken token)
    {
        MiracastUibc? channel;
        lock(gate)channel=status.State=="receiving"?input:null;
        return channel==null?Task.FromResult(false):channel.Input(request,token);
    }
    private async Task Monitor(Stream control,CancellationToken token)
    {
        long lastMessage=Stopwatch.GetTimestamp(),lastIdr=0,lastLost=xiaomi?-1:0;
        int pendingIdr=0;
        var reading=WfdRtsp.Read(control,token);
        try
        {
          while(!closed && !token.IsCancellationRequested)
          {
            var ready=await Task.WhenAny(reading,Task.Delay(400,token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();Guard();
            if(ready==reading)
            {
                var message=await reading.ConfigureAwait(false);
                lastMessage=Stopwatch.GetTimestamp();
                if(message.Response)
                {
                    if(message.Sequence!=pendingIdr)throw new IOException(I18n.Diagnostic("Unexpected Miracast RTSP sequence.", "4dbcf337fe1d"));
                    pendingIdr=0;
                    if(message.Status!=200)canRequestIdr=false;
                }
                else await Handle(control,message,token).ConfigureAwait(false);
                if(closed)break;
                reading=WfdRtsp.Read(control,token);
            }
            if(Stopwatch.GetElapsedTime(lastMessage)>TimeSpan.FromSeconds(90))
                throw new IOException(I18n.Diagnostic("Miracast control connection does not respond.", "ea87fed10c8f"));
            long lost=rtp!.Gaps+(camera?.Gaps??0);
            if(canRequestIdr && pendingIdr==0 && lost>lastLost && Stopwatch.GetElapsedTime(lastIdr)>TimeSpan.FromSeconds(2))
            {
                pendingIdr=++sequence;lastLost=lost;lastIdr=Stopwatch.GetTimestamp();
                await WfdRtsp.Request(control,"SET_PARAMETER",WfdRtsp.Control,pendingIdr,session,"wfd_idr_request\r\n",token).ConfigureAwait(false);
            }
          }
        }
        finally
        {
            _=reading.ContinueWith(task=>{_=task.Exception;},CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        }
    }
}
