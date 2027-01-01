using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class AirPlayAudioSession
{
    internal static async Task<AirPlayAudioSession> OpenLegacy(Service service,IPAddress adapter,IPAddress receiver,
        string source,string ffmpeg,TheaterMediaInspection inspection,TheaterMediaPlan plan,string sample,long modified,
        Func<bool> allowed,CancellationToken owner,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("AirPlay-1 Music Playback");
        if(service.Kind!="raop"||service.TheaterBinding==null||!allowed()||!RaopLegacyCodec.Supported(plan.Mode)||
            !plan.CanPlay||!inspection.Probed||!inspection.Streams.Any(item=>item.Kind=="audio"&&item.Index==plan.AudioStream))
            throw new FormatException(I18n.Diagnostic("Select a private older RAOP device and a tested soundtrack.", "af8a312ceb5c"));
        var address=AirPlayRenderer.Address(service.Url);
        var link=LocalTheaterTransport.Link(address,service.TheaterBinding)!;
        if(link.IsIpv6||!link.Address.Equals(adapter)||!link.Peer(address.IdnHost).Equals(receiver))
            throw new FormatException(I18n.Diagnostic("The confirmed RAOP compound has been changed.", "d22851d7dd48"));
        string executable=MediaMuxer.LocalExecutable(ffmpeg);
        if(executable.Length==0)throw new FormatException(I18n.Diagnostic("FFmpeg for the RAOP audio output.", "460ccfc4928b"));
        var lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        lifetime.CancelAfter(TimeSpan.FromHours(4));
        FileStream? original=null;
        RaopLegacyControl? control=null;
        RaopLegacyCodec? codec=null;
        AirPlayTiming? timing=null;
        Socket? audio=null,feedback=null;
        Task? timerTask=null,eventTask=null;
        Process? decoder=null;
        AirPlayAudioSession? result=null;
        bool success=false;
        try
        {
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,token);
            setup.CancelAfter(TimeSpan.FromSeconds(35));var ct=setup.Token;
            original=LocalShareFiles.Open(source,true);
            if(original.Length!=inspection.Bytes||File.GetLastWriteTimeUtc(original.SafeFileHandle).Ticks!=modified||
                LocalShareFiles.SampleSha256(original)!=sample||!allowed())
                throw new IOException(I18n.Diagnostic("The checked music file has been changed.", "2e28b636207f"));
            control=await RaopLegacyControl.Open(service,link,ct).ConfigureAwait(false);
            codec=new(plan.Mode);
            timing=new(link,receiver);timerTask=timing.Run(lifetime.Token);
            audio=Bind(link);feedback=Bind(link);
            ushort sequence=BinaryPrimitives.ReadUInt16BigEndian(RandomNumberGenerator.GetBytes(2));
            uint timestamp=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
            var ports=await control.Setup(codec,((IPEndPoint)feedback.LocalEndPoint!).Port,timing.Port,sequence,timestamp,ct).ConfigureAwait(false);
            if(!allowed()||timerTask.IsCompleted)throw new IOException(I18n.Diagnostic("The RAOP meeting was revoked.", "4201897612af"));
            await audio.ConnectAsync(new IPEndPoint(receiver,ports.AudioPort),ct).ConfigureAwait(false);
            await feedback.ConnectAsync(new IPEndPoint(receiver,ports.ControlPort),ct).ConfigureAwait(false);
            decoder=StartDecoder(executable,original.Name,plan.AudioStream!.Value);
            eventTask=Task.Delay(Timeout.Infinite,lifetime.Token);
            result=new(address,Guid.NewGuid().ToString("D"),null,null,timing,null,audio,feedback,decoder,original,null,
                allowed,lifetime,timerTask,eventTask,sequence,timestamp,executable,plan.AudioStream.Value,inspection.Seconds,
                control,codec,ports.LatencyFrames,metadata:TrackInformation(inspection,original.Name,ct));
            await result.firstPacket.Task.WaitAsync(ct).ConfigureAwait(false);
            if(!result.Active||!allowed())throw new IOException(I18n.Diagnostic("The RAOP meeting was concluded.", "cd40e0fea0dd"));
            success=true;return result;
        }
        finally
        {
            if(!success)
            {
                if(result!=null)await result.DisposeAsync().ConfigureAwait(false);
                else
                {
                    await lifetime.CancelAsync().ConfigureAwait(false);
                    StopDecoder(decoder);decoder?.Dispose();original?.Dispose();audio?.Dispose();feedback?.Dispose();timing?.Dispose();
                    if(control!=null)
                    {
                        try
                        {
                            using var teardown=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                            await control.Request("TEARDOWN",teardown.Token).ConfigureAwait(false);
                        }
                        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException or SocketException){}
                        finally{control.Dispose();}
                    }
                    codec?.Dispose();
                    if(timerTask!=null)await timerTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if(eventTask!=null)await eventTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    lifetime.Dispose();
                }
            }
        }
    }
}
