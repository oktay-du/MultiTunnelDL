using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AirPlayRelayTarget(string Service,LocalTheaterBinding? Binding=null,int DelayMs=0,int BufferMs=500);
public sealed record AirPlayRelayRequest(string Session,string Offer,string OfferRevision,AirPlayRelayTarget[] Targets,
    int Minutes=30,string? Revision=null,bool Confirm=false);
public sealed record AirPlayRelayTargetView(string Service,string Kind,string Adapter,string AdapterId,string Peer,int DelayMs,int BufferMs);
public sealed record AirPlayRelayReview(string Revision,string Session,string Offer,string Title,int Minutes,AirPlayRelayTargetView[] Targets);
public sealed record AirPlayRelayTargetStatus(string Service,string State,long Bytes=0,string? Issue=null);
public sealed record AirPlayRelayStatus(string? Id=null,string State="idle",string? Session=null,string? Offer=null,
    AirPlayRelayTargetStatus[]? Targets=null,long Frames=0,string? Issue=null,string? Title=null);

// MPEG-1/2 Layer III frames are kept whole, allowing a newly attached renderer
// to start at a frame boundary. Slow readers never hold the shared producer.
internal sealed class LiveAudioBuffer
{
    private sealed record Frame(long Number,long Arrival,byte[] Data);
    private readonly object gate=new();
    private readonly Queue<Frame> frames=new();
    private TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long next;
    private bool complete;
    internal long Frames{get{lock(gate)return next;}}
    private void Signal()
    {
        var old=changed;changed=new(TaskCreationOptions.RunContinuationsAsynchronously);old.TrySetResult();
    }
    internal void Add(byte[] data)
    {
        lock(gate)
        {
            if(complete)return;
            frames.Enqueue(new(next++,Environment.TickCount64,data));
            while(frames.Count>640)frames.Dequeue();
            Signal();
        }
    }
    internal void Complete(){lock(gate){complete=true;Signal();}}
    internal async Task<long?> Start(int delay,int buffer,CancellationToken token)
    {
        while(true)
        {
            Task wait;
            lock(gate)
            {
                if(frames.Count>0)
                {
                    long desired=Environment.TickCount64-delay-buffer;
                    return (frames.FirstOrDefault(x=>x.Arrival>=desired)??frames.Last()).Number;
                }
                if(complete)return null;
                wait=changed.Task;
            }
            await wait.WaitAsync(token).ConfigureAwait(false);
        }
    }
    internal async Task<byte[]?> Read(long sequence,int delay,CancellationToken token)
    {
        while(true)
        {
            Task? wait=null;long sleep=0;
            lock(gate)
            {
                if(frames.TryPeek(out var first)&&sequence<first.Number)throw new IOException(I18n.Diagnostic("The reproduction receiver has fallen too far behind.", "48642467ab29"));
                if(sequence<next)
                {
                    var frame=frames.FirstOrDefault(x=>x.Number==sequence)??throw new IOException(I18n.Diagnostic("Audio frame has expired.", "79c69389cffa"));
                    sleep=frame.Arrival+delay-Environment.TickCount64;
                    if(sleep<=0)return frame.Data;
                }
                else
                {
                    if(complete)return null;
                    wait=changed.Task;
                }
            }
            if(wait!=null)await wait.WaitAsync(token).ConfigureAwait(false);
            else await Task.Delay(TimeSpan.FromMilliseconds(sleep),token).ConfigureAwait(false);
        }
    }
}

internal sealed class LiveAudioPeer:IAsyncDisposable
{
    private readonly Socket listener;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly LiveAudioBuffer audio;
    private readonly Func<bool> allowed;
    private readonly int delay,buffer;
    private readonly CancellationTokenSource stop;
    private readonly Task task;
    private readonly string host,path;
    private int serving;
    private long bytes;
    private string state="waiting",issue="";
    internal Uri Address{get;}
    internal string Service{get;}
    internal LiveAudioPeer(string service,LocalLink link,IPAddress peer,LiveAudioBuffer audio,int delay,int buffer,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Local audio sharing");
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("For DLNA/Cast audio, select a private IPv4 adapter.", "8f1477d5429d"));
        Service=service;this.link=link;this.peer=link.Peer(peer.ToString());this.audio=audio;this.allowed=allowed;this.delay=delay;this.buffer=buffer;
        stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
        try
        {
            listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(link.Address,0));listener.Listen(4);
            host=link.Address+":"+((IPEndPoint)listener.LocalEndPoint!).Port;
            path="/media/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+".mp3";
            Address=new("http://"+host+path);task=Serve(stop.Token);
        }
        catch{listener.Dispose();stop.Dispose();throw;}
    }
    internal AirPlayRelayTargetStatus Status()=>new(Service,Volatile.Read(ref state),Interlocked.Read(ref bytes),
        Volatile.Read(ref issue) is {Length:>0} message?message:null);
    internal void CommandResult(bool applied,string? error=null)
    {
        if(error!=null){Volatile.Write(ref issue,error);Volatile.Write(ref state,"failed");stop.Cancel();}
        else if(applied&&Volatile.Read(ref state)=="waiting")Volatile.Write(ref state,"ready");
    }
    private async Task Serve(CancellationToken token)
    {
        var clients=new List<Task>();Task<Socket>? accept=null;
        try
        {
            while(!token.IsCancellationRequested&&allowed())
            {
                foreach(var completed in clients.Where(x=>x.IsCompleted).ToArray())
                {clients.Remove(completed);await completed.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                if(clients.Count<4)accept??=listener.AcceptAsync(token).AsTask();
                var tick=Task.Delay(500,token);
                var waiting=clients.Append(tick);
                if(accept!=null)waiting=waiting.Append(accept);
                await Task.WhenAny(waiting).ConfigureAwait(false);
                if(accept?.IsCompleted==true)
                {
                    var client=await accept.ConfigureAwait(false);accept=null;
                    if(allowed()&&client.RemoteEndPoint is IPEndPoint remote&&link.IsPeer(remote.Address,peer)&&
                        client.LocalEndPoint is IPEndPoint local&&local.Address.Equals(link.Address))
                        clients.Add(Send(client,token));
                    else client.Dispose();
                }
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            stop.Cancel();listener.Dispose();
            if(accept!=null)try{(await accept.ConfigureAwait(false)).Dispose();}catch(Exception error)when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(Volatile.Read(ref state)!="failed")Volatile.Write(ref state,"ended");
        }
    }
    private async Task Send(Socket socket,CancellationToken token)
    {
        using(socket)
        using(var stream=new NetworkStream(socket,false))
        {
            bool acquired=false;
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                byte[] first=new byte[1];await stream.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                string header=await AppGateway.ReadHeader(stream,first[0],idle.Token).ConfigureAwait(false);
                bool get=TorShareSession.AllowsRequest(header,host,path,out bool head);
                if(!allowed()||!get&&!head)return;
                if(get)
                {
                    acquired=Interlocked.CompareExchange(ref serving,1,0)==0;
                    if(!acquired)return;
                }
                const string response="HTTP/1.1 200 OK\r\nContent-Type: audio/mpeg\r\nConnection: close\r\nCache-Control: no-store\r\nAccept-Ranges: none\r\ntransferMode.dlna.org: Streaming\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response),idle.Token).ConfigureAwait(false);
                if(head)return;
                Volatile.Write(ref state,"playing");
                Volatile.Write(ref issue,"");
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                long? cursor=await audio.Start(delay,buffer,idle.Token).ConfigureAwait(false);
                if(cursor==null)return;
                long sequence=cursor.Value;
                while(allowed())
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                    var data=await audio.Read(sequence,delay,idle.Token).ConfigureAwait(false);
                    if(data==null)break;
                    if(!allowed())break;
                    await stream.WriteAsync(data,idle.Token).ConfigureAwait(false);
                    Interlocked.Add(ref bytes,data.Length);sequence++;
                }
            }
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException)
            {if(!token.IsCancellationRequested)Volatile.Write(ref issue,TvLibrary.Title(error.Message,120));}
            finally
            {
                if(acquired)
                {
                    Interlocked.Exchange(ref serving,0);
                    if(!token.IsCancellationRequested&&Volatile.Read(ref state)!="failed")Volatile.Write(ref state,"waiting");
                }
            }
        }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();listener.Dispose();await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);stop.Dispose();
    }
}

internal static class LiveAudioEncoder
{
    private static readonly int[] SampleRates=[44100,48000,32000];
    private static readonly int[] Mpeg1Bitrates=[0,32,40,48,56,64,80,96,112,128,160,192,224,256,320];
    private static readonly int[] Mpeg2Bitrates=[0,8,16,24,32,40,48,56,64,80,96,112,128,144,160];
    private static int FrameLength(ReadOnlySpan<byte> data)
    {
        if(data.Length<4||data[0]!=0xFF||(data[1]&0xE0)!=0xE0)return 0;
        int version=(data[1]>>3)&3,layer=(data[1]>>1)&3,rateIndex=(data[2]>>2)&3,bitrateIndex=data[2]>>4,padding=(data[2]>>1)&1;
        if(version==1||layer!=1||rateIndex==3||bitrateIndex is 0 or 15)return 0;
        int rate=SampleRates[rateIndex]/(version==3?1:version==2?2:4);
        return (version==3?144000*Mpeg1Bitrates[bitrateIndex]:72000*Mpeg2Bitrates[bitrateIndex])/rate+padding;
    }
    internal static async Task Run(string ffmpeg,BroadcastSink source,LiveAudioBuffer output,Func<bool> allowed,CancellationToken token)
    {
        string executable=MediaMuxer.LocalExecutable(ffmpeg);
        if(executable.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for audio sharing.", "01bd343a78f3"));
        if(await source.Tracks.Task.WaitAsync(TimeSpan.FromSeconds(45),token).ConfigureAwait(false))
            throw new IOException(I18n.Diagnostic("The AirPlay audio format requires separate track processing.", "871563b7d378"));
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(executable)!};
        foreach(string arg in new[]{"-hide_banner","-loglevel","error","-nostdin","-protocol_whitelist","pipe","-format_whitelist","matroska,webm",
            "-f","matroska","-i","pipe:0","-map","0:a:0","-vn","-sn","-dn","-c:a","libmp3lame","-b:a","192k","-ar","44100",
            "-ac","2","-write_xing","0","-id3v2_version","0","-flush_packets","1","-f","mp3","pipe:1"})info.ArgumentList.Add(arg);
        using var job=ManagedHelperProcess.CreateJob();using var process=ManagedHelperProcess.Start(info,"FFmpeg audio encoder could not be opened.",job);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var drain=process.StandardError.BaseStream.CopyToAsync(Stream.Null,stop.Token);
        var feeding=Task.Run(async()=>
        {
            try{await source.Media.CopyToAsync(process.StandardInput.BaseStream,65536,stop.Token).ConfigureAwait(false);}
            finally{try{process.StandardInput.Close();}catch(IOException){}}
        });
        byte[] buffer=new byte[65536];int used=0,skipped=0;bool seen=false;
        try
        {
            while(allowed())
            {
                int count=await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(used),stop.Token).ConfigureAwait(false);
                if(count==0)break;used+=count;int offset=0;
                while(used-offset>=4)
                {
                    int length=FrameLength(buffer.AsSpan(offset,used-offset));
                    if(length==0)
                    {
                        if(seen||++skipped>4096)throw new IOException(I18n.Diagnostic("FFmpeg does not provide valid MP3 frames.", "46938c0b4e2f"));
                        offset++;continue;
                    }
                    if(length>used-offset)break;
                    output.Add(buffer.AsSpan(offset,length).ToArray());offset+=length;seen=true;
                }
                if(offset>0){Buffer.BlockCopy(buffer,offset,buffer,0,used-offset);used-=offset;}
                if(used==buffer.Length)throw new IOException(I18n.Diagnostic("The MP3 frame buffer has overflowed.", "a9976616b506"));
            }
            if(!allowed())throw new OperationCanceledException(token);
            await process.WaitForExitAsync(stop.Token).ConfigureAwait(false);await feeding.ConfigureAwait(false);
            if(process.ExitCode!=0||!seen||used!=0)throw new IOException(I18n.Diagnostic("FFmpeg audio sharing was interrupted.", "2772af89849e"));
        }
        finally
        {
            stop.Cancel();output.Complete();
            source.Video.Interrupt();source.Audio.Interrupt();
            try{if(!process.HasExited)process.Kill(entireProcessTree:true);}catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception){}
            job.Dispose();await Task.WhenAll(feeding,drain).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
