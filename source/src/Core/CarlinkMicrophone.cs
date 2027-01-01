using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed record CarlinkMicSource(string Ffmpeg,WebRtcCaptureInput Device);
public sealed record CarlinkMicStatus(bool Available=false,bool Enabled=false,bool Requested=false,bool Capturing=false,
    int SampleRate=0,long Packets=0,string? Issue=null);

internal sealed class CarlinkMicrophone(CarlinkMicSource source,Func<bool> permitted,
    Func<byte[],CancellationToken,Task> send,CancellationToken owner):IAsyncDisposable
{
    private readonly SemaphoreSlim actions=new(1,1);
    private readonly object gate=new();
    private CarlinkMicStatus status=new(Available:true,Enabled:true);
    private CancellationTokenSource? captureStop;
    private Task? work;
    private bool voiceCall,assistant,explicitStart,configured,disposed;
    private bool explicitStop;
    private int rate=16000;
    internal CarlinkMicStatus View(){lock(gate)return status;}
    private void Update(Func<CarlinkMicStatus,CarlinkMicStatus> change){lock(gate)status=change(status);}

    internal async Task SetEnabled(bool enabled,CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed)return;
            Update(current=>current with{Enabled=enabled,Issue=null});
            await Reconcile(token).ConfigureAwait(false);
        }
        finally{actions.Release();}
    }
    internal async Task Signal(uint type,byte[] body,CancellationToken token)
    {
        if(type==8&&body.Length!=4||type==7&&body.Length!=13||type is not (7 or 8))return;
        if(type==8&&CarlinkWire.Number(body) is not (1 or 2))return;
        if(type==7&&body[12] is not (3 or 4 or 5 or 8 or 9))return;
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed)return;
            if(type==8)
            {
                uint command=CarlinkWire.Number(body);
                explicitStart=command==1;explicitStop=command==2;
                if(explicitStop)configured=false;
            }
            else
            {
                byte command=body[12];uint decode=CarlinkWire.Number(body);
                if(command==3)
                {
                    configured=decode is 3 or 5;
                    if(configured){rate=decode==3?8000:16000;explicitStop=false;}
                }
                if(command==4){voiceCall=true;explicitStop=false;}
                if(command==5)voiceCall=false;
                if(command==8){assistant=true;explicitStop=false;}
                if(command==9)assistant=false;
                if(command is 5 or 9&&!voiceCall&&!assistant)
                {explicitStart=false;configured=false;explicitStop=true;}
            }
            await Reconcile(token).ConfigureAwait(false);
        }
        finally{actions.Release();}
    }
    internal async Task Disconnect(CancellationToken token)
    {
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            voiceCall=assistant=explicitStart=configured=false;explicitStop=true;
            await Reconcile(token).ConfigureAwait(false);
        }
        finally{actions.Release();}
    }
    private async Task Reconcile(CancellationToken token)
    {
        bool requested=configured&&!explicitStop&&(explicitStart||voiceCall||assistant);
        var current=View();
        bool run=requested&&current.Enabled&&permitted();
        Update(value=>value with{Requested=requested,SampleRate=requested?rate:0});
        if(work!=null&&(!run||current.SampleRate!=rate||work.IsCompleted))
            await StopCapture().ConfigureAwait(false);
        if(!run||work!=null)return;
        token.ThrowIfCancellationRequested();
        captureStop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        int captureRate=rate;var cancellation=captureStop.Token;
        Update(value=>value with{Issue=null});
        work=Task.Run(()=>Capture(captureRate,cancellation),CancellationToken.None);
    }
    internal static ProcessStartInfo CaptureCommand(CarlinkMicSource source,int sampleRate)
    {
        var info=new ProcessStartInfo(source.Ffmpeg){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(source.Ffmpeg)!};
        foreach(string option in new[]{"-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe",
            "-format_whitelist","dshow","-f","dshow","-audio_buffer_size","40","-thread_queue_size","8",
            "-i","audio="+source.Device.Selector,"-vn","-ac","1","-ar",sampleRate.ToString(CultureInfo.InvariantCulture),
            "-c:a","pcm_s16le","-flush_packets","1","-f","s16le","pipe:1"})info.ArgumentList.Add(option);
        return info;
    }
    private async Task Capture(int sampleRate,CancellationToken token)
    {
        try
        {
            OfflineTestGuard.RequireLive("Carlinkit microphone");
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            using var job=ManagedHelperProcess.CreateJob();
            using var process=ManagedHelperProcess.Start(CaptureCommand(source,sampleRate),"The microphone could not be opened.",job);
            using var kill=stop.Token.Register(()=>{try{job.Dispose();}catch(ObjectDisposedException){}});
            var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null,stop.Token);
            var chunks=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4)
                {FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true,SingleWriter=true});
            int bytesPerChunk=sampleRate/25*2; // 40 ms of little-endian mono PCM.
            async Task Read()
            {
                try
                {
                    while(permitted()&&!stop.IsCancellationRequested)
                    {
                        byte[] pcm=new byte[bytesPerChunk];
                        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        deadline.CancelAfter(TimeSpan.FromSeconds(3));
                        await process.StandardOutput.BaseStream.ReadExactlyAsync(pcm,deadline.Token).ConfigureAwait(false);
                        if(!permitted()||stop.IsCancellationRequested)break;
                        chunks.Writer.TryWrite(pcm);
                    }
                    chunks.Writer.TryComplete();
                }
                catch(Exception error)when(error is IOException or OperationCanceledException or InvalidOperationException)
                {chunks.Writer.TryComplete(error);}
            }
            var reader=Read();
            try
            {
                await foreach(byte[] pcm in chunks.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    if(!permitted()||stop.IsCancellationRequested)break;
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    deadline.CancelAfter(TimeSpan.FromMilliseconds(250));
                    byte[] data=[..CarlinkWire.Words(sampleRate==8000?3u:5u,0x3f800000,3),..pcm];
                    await send(data,deadline.Token).ConfigureAwait(false);
                    Update(current=>current with{Capturing=true,Packets=current.Packets+1});
                }
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(reader,errors).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {Update(current=>current with{Issue="Microphone: "+TvLibrary.Title(error.Message,140)});}
        finally{Update(current=>current with{Capturing=false});}
    }
    private async Task StopCapture()
    {
        var cancellation=captureStop;var active=work;captureStop=null;work=null;
        if(cancellation==null)return;
        await cancellation.CancelAsync().ConfigureAwait(false);
        if(active!=null)await active.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancellation.Dispose();
    }
    public async ValueTask DisposeAsync()
    {
        await actions.WaitAsync().ConfigureAwait(false);
        try
        {
            if(disposed)return;
            disposed=true;await StopCapture().ConfigureAwait(false);
            Update(current=>current with{Requested=false,Capturing=false,Enabled=false,SampleRate=0});
        }
        finally{actions.Release();}
    }
}
