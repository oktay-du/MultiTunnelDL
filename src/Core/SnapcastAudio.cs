using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record SnapcastListenRequest(string Profile,int Port=1704,string Name="MultiTunnelDL",int Minutes=60,int OutputLatencyMs=40,
    int AudioDevice=-1,string? User=null,string? Password=null,bool AutoReconnect=true,bool Confirm=false,string? AudioDeviceName=null);
public sealed record SnapcastListenStatus(string? Id=null,string State="idle",string? Profile=null,string? Peer=null,
    string? Codec=null,int Rate=0,int Channels=0,int Volume=100,bool Muted=false,int BufferMs=0,int LatencyMs=0,
    double? RttMs=null,double? EstimatedTimingMs=null,long Chunks=0,long Dropped=0,long Resyncs=0,string? Issue=null,string? AudioDevice=null,
    long AdjustedFrames=0,int RateCorrectionPpm=0,double? OutputQueuedMs=null);
public sealed record SnapcastListenStop(string Id,bool Confirm=false);

internal static class SnapcastWire
{
    internal sealed record Message(ushort Type,ushort Id,ushort RefersTo,long Sent,byte[] Body);
    internal static long Now()=>checked((long)(Stopwatch.GetTimestamp()*(1000000d/Stopwatch.Frequency)));
    internal static long Time(ReadOnlySpan<byte> data)
    {
        if(data.Length<8)throw new IOException(I18n.Diagnostic("Snapcast time field is missing.", "ae0b8237ad5e"));
        int seconds=BinaryPrimitives.ReadInt32LittleEndian(data),micros=BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if(micros is <=-1000000 or >=1000000)throw new IOException(I18n.Diagnostic("Snapcast time field is invalid.", "ff75d1999725"));
        return seconds*1000000L+micros;
    }
    internal static void SetTime(Span<byte> data,long micros)
    {
        BinaryPrimitives.WriteInt32LittleEndian(data,checked((int)(micros/1000000)));
        BinaryPrimitives.WriteInt32LittleEndian(data[4..],(int)(micros%1000000));
    }
    internal static async Task<Message> Read(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[26];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22));
        if(length>1048576)throw new IOException(I18n.Diagnostic("Snapcast packet exceeds the reception limit.", "89db813089b7"));
        byte[] body=new byte[(int)length];await stream.ReadExactlyAsync(body,token).ConfigureAwait(false);
        return new(BinaryPrimitives.ReadUInt16LittleEndian(header),BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)),
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4)),Time(header.AsSpan(6,8)),body);
    }
    internal static async Task Send(Stream stream,ushort type,ushort id,long sent,byte[] body,CancellationToken token,ushort refersTo=0)
    {
        if(body.Length>65536)throw new IOException(I18n.Diagnostic("Snapcast tax package is too big.", "42f7cd42c2e7"));
        var frame=new byte[26+body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame,type);BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2),id);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4),refersTo);
        SetTime(frame.AsSpan(6),sent);BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(22),(uint)body.Length);body.CopyTo(frame,26);
        await stream.WriteAsync(frame,token).ConfigureAwait(false);
    }
    internal static byte[] Json(object value)
    {
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(value);var body=new byte[4+json.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)json.Length);json.CopyTo(body,4);return body;
    }
    internal static JsonDocument JsonRead(byte[] body)
    {
        if(body.Length is <4 or >65540||BinaryPrimitives.ReadUInt32LittleEndian(body)!=(uint)(body.Length-4))
            throw new IOException(I18n.Diagnostic("Snapcast JSON package is invalid.", "7e0e480917bb"));
        return JsonDocument.Parse(body.AsMemory(4),new JsonDocumentOptions{MaxDepth=12});
    }
    internal static (string Codec,byte[] Header) Codec(byte[] body)
    {
        if(body.Length<8)throw new IOException(I18n.Diagnostic("Snapcast codec identifier missing.", "3efb007b6dcf"));
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(length is <1 or >32||length>body.Length-8)throw new IOException(I18n.Diagnostic("Snapcast codec identifier is invalid.", "71918c7da87a"));
        string codec=Encoding.ASCII.GetString(body,4,(int)length);
        int position=4+(int)length;uint payload=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(position,4));
        if(payload!=body.Length-position-4)throw new IOException(I18n.Diagnostic("Snapcast codec header is incomplete.", "8741eabf2d8a"));
        return (codec,body[(position+4)..]);
    }
}

internal sealed class SnapcastClock
{
    private readonly object gate=new();
    private readonly Queue<(long Offset,long RoundTrip)> samples=[];
    private long last;
    internal void Observe(long clientSent,long clientReceived,long serverSent,long forward)
    {
        long reverse=clientReceived-serverSent,rtt=forward+reverse,offset=(forward-reverse)/2;
        if(clientReceived-clientSent>3000000||rtt is <0 or >1000000)return;
        lock(gate)
        {
            samples.Enqueue((offset,rtt));while(samples.Count>24)samples.Dequeue();last=clientReceived;
        }
    }
    internal (long Offset,long Rtt)? Current()
    {
        lock(gate)
        {
            if(samples.Count==0||SnapcastWire.Now()-last>5000000)return null;
            var best=samples.OrderBy(item=>item.RoundTrip).Take(Math.Min(5,samples.Count)).ToArray();
            return (best.OrderBy(item=>item.Offset).ElementAt(best.Length/2).Offset,best[0].RoundTrip);
        }
    }
}

internal sealed class SnapcastRateCorrection
{
    private double remainder;
    private double filteredError;
    internal int PartsPerMillion{get;private set;}
    internal void Reset(){remainder=filteredError=0;PartsPerMillion=0;}
    internal byte[] Apply(byte[] input,SnapAudioFormat format,long errorMicros,out int adjustment)
    {
        int frames=input.Length/format.FrameBytes;
        adjustment=0;
        if(frames<3)return input;
        filteredError=filteredError*0.85+errorMicros*0.15;
        // Correct device-clock drift gradually. Large discontinuities are handled by
        // the playback timeline instead of changing the pitch of an entire block.
        double ratio=Math.Abs(filteredError)<750?0:Math.Clamp(-filteredError/2000000d,-0.005,0.005);
        PartsPerMillion=(int)Math.Round(ratio*1000000);
        double ideal=frames*ratio+remainder;
        adjustment=(int)Math.Round(ideal);remainder=ideal-adjustment;
        if(adjustment==0)return input;
        int outputFrames=frames+adjustment;
        var output=new byte[checked(outputFrames*format.FrameBytes)];
        double scale=(frames-1d)/(outputFrames-1);
        for(int index=0;index<outputFrames;index++)
        {
            double position=index*scale;
            int left=Math.Min(frames-1,(int)position),right=Math.Min(frames-1,left+1);
            double mix=position-left;
            for(int channel=0;channel<format.Channels;channel++)
            {
                short a=BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan((left*format.Channels+channel)*2));
                short b=BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan((right*format.Channels+channel)*2));
                BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan((index*format.Channels+channel)*2),(short)Math.Clamp(Math.Round(a+(b-a)*mix),short.MinValue,short.MaxValue));
            }
        }
        return output;
    }
}

internal sealed class SnapcastAudio
{
    private sealed record Settings(int Buffer,int Latency,int Volume,bool Muted);
    private sealed record AudioChunk(long ServerTime,SnapAudioFormat Format,long Generation,byte[] Data,bool Decoded=false);
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly SnapcastListenRequest request;
    private readonly Func<bool> allowed;
    private readonly object statusGate=new();
    private SnapcastListenStatus status;
    private long chunks,dropped,resyncs,adjustedFrames;
    internal SnapcastAudio(string id,LocalLink link,IPAddress peer,SnapcastListenRequest request,Func<bool> allowed)
    {
        this.link=link;this.peer=peer;this.request=request;this.allowed=allowed;
        status=new(id,"connecting",request.Profile,peer.ToString(),AudioDevice:request.AudioDeviceName);
    }
    internal SnapcastListenStatus View(){lock(statusGate)return status with{Chunks=Interlocked.Read(ref chunks),Dropped=Interlocked.Read(ref dropped),
        Resyncs=Interlocked.Read(ref resyncs),AdjustedFrames=Interlocked.Read(ref adjustedFrames)};}
    private void Update(Func<SnapcastListenStatus,SnapcastListenStatus> update){lock(statusGate)status=update(status);}
    private bool Allowed()=>allowed()&&link.Available();
    private void Require(CancellationToken token){token.ThrowIfCancellationRequested();if(!Allowed())throw new OperationCanceledException(I18n.Diagnostic("Snapcast edition has been revoked.", "1ecd475358e8"),token);}
    private static Settings ServerSettings(byte[] payload)
    {
        using var json=SnapcastWire.JsonRead(payload);var root=json.RootElement;
        int Number(string key,int otherwise,int min,int max)
        {
            if(!root.TryGetProperty(key,out var value))return otherwise;
            if(!value.TryGetInt32(out int parsed)||parsed<min||parsed>max)throw new IOException(I18n.Diagnostic("Snapcast server setting is invalid.", "907f6060f073"));
            return parsed;
        }
        bool muted=root.TryGetProperty("muted",out var mute)&&mute.ValueKind==JsonValueKind.True;
        return new(Number("bufferMs",1000,0,10000),Number("latency",0,-2000,10000),Number("volume",100,0,100),muted);
    }
    private object Hello()
    {
        byte[] identity=SHA256.HashData(Encoding.UTF8.GetBytes("Snapcast/"+request.Profile));identity[0]=(byte)((identity[0]&0xfc)|2);
        string id=string.Join(":",identity.AsSpan(0,6).ToArray().Select(value=>value.ToString("x2")));
        var message=new Dictionary<string,object>
        {
            ["Arch"]=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            ["ClientName"]="MultiTunnelDL",["HostName"]=request.Name,["ID"]=id,["Instance"]=1,["MAC"]=id,["OS"]="Windows",
            ["SnapStreamProtocolVersion"]=2,["Version"]="1.0"
        };
        if(request.User!=null&&request.Password!=null)message["Auth"]=new{scheme="Basic",param=Convert.ToBase64String(Encoding.UTF8.GetBytes(request.User+":"+request.Password))};
        return message;
    }
    internal async Task Run(CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Selected local snapcast audio output");
        int attempts=0;
        while(Allowed()&&!token.IsCancellationRequested)
        {
            long started=SnapcastWire.Now();
            try
            {
                Update(old=>old with{State=attempts==0?"connecting":"reconnecting",Issue=null,EstimatedTimingMs=null,RttMs=null,
                    RateCorrectionPpm=0,OutputQueuedMs=null});
                await Connected(token).ConfigureAwait(false);
                if(!token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("Snapcast connection has ended.", "91a400de3161"));
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested||!Allowed()){break;}
            catch(Exception error)when(error is IOException or SocketException or TimeoutException or OperationCanceledException)
            {
                if(SnapcastWire.Now()-started>30000000)attempts=0;
                attempts++;
                if(!request.AutoReconnect||attempts>5){Update(old=>old with{State="failed",Issue=TvLibrary.Title(error.Message,180)});return;}
                Update(old=>old with{State="reconnecting",Issue=TvLibrary.Title(error.Message,180)});
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(20,1<<attempts)),token).ConfigureAwait(false);
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {Update(old=>old with{State="failed",Issue=TvLibrary.Title(error.Message,180)});return;}
        }
        Update(old=>old with{State="stopped"});
    }
    private async Task Connected(CancellationToken token)
    {
        using var session=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(session.Token);opening.CancelAfter(TimeSpan.FromSeconds(10));
        await using var stream=await link.Connect(peer,request.Port,opening.Token).ConfigureAwait(false);
        var clock=new SnapcastClock();Settings settings=new(1000,0,100,false);
        long bufferedBytes=0;
        var audio=Channel.CreateBounded<AudioChunk>(new BoundedChannelOptions(512)
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.DropOldest,AllowSynchronousContinuations=false},item=>
        {Interlocked.Add(ref bufferedBytes,-item.Data.Length);Interlocked.Increment(ref dropped);});
        var timeRequests=new System.Collections.Concurrent.ConcurrentDictionary<ushort,long>();
        long generation=0;
        await SnapcastWire.Send(stream,5,1,SnapcastWire.Now(),SnapcastWire.Json(Hello()),session.Token).ConfigureAwait(false);
        Update(old=>old with{State="synchronizing"});
        async Task Times()
        {
            ushort id=1;int sent=0;long initial=SnapcastWire.Now();
            while(!session.IsCancellationRequested)
            {
                Require(session.Token);long now=SnapcastWire.Now();
                foreach(var item in timeRequests.Where(item=>now-item.Value>3000000))timeRequests.TryRemove(item.Key,out _);
                if(++id==0)id=2;timeRequests[id]=now;
                await SnapcastWire.Send(stream,4,id,now,new byte[8],session.Token).ConfigureAwait(false);
                sent++;
                if(SnapcastWire.Now()-initial>5000000&&clock.Current()==null)throw new IOException(I18n.Diagnostic("Snapcast time synchronization has failed.", "462f259bf331"));
                await Task.Delay(sent<8?100:1000,session.Token).ConfigureAwait(false);
            }
        }
        async Task Accept()
        {
            SnapAudioFormat? format=null;
            SnapcastCodec? decoder=null;
            try
            {
              while(!session.IsCancellationRequested)
              {
                session.Token.ThrowIfCancellationRequested();
                if(!allowed())throw new OperationCanceledException(session.Token);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(session.Token);limit.CancelAfter(TimeSpan.FromSeconds(10));
                var message=await SnapcastWire.Read(stream,limit.Token).ConfigureAwait(false);long received=SnapcastWire.Now();
                switch(message.Type)
                {
                    case 1:
                        decoder?.Dispose();decoder=null;
                        var header=SnapcastWire.Codec(message.Body);
                        if(header.Codec is "opus" or "ogg" or "vorbis")
                        {
                            decoder=new SnapcastCodec(header.Codec,header.Header);
                            format=decoder.Format;
                        }
                        else format=SnapAudioFormat.Parse(header.Codec,header.Header);
                        Interlocked.Increment(ref generation);
                        Update(old=>old with{Codec=format.Codec,Rate=format.Rate,Channels=format.Channels,State="buffering"});break;
                    case 2:
                        if(format==null||message.Body.Length<12)break;
                        long timestamp=SnapcastWire.Time(message.Body);uint size=BinaryPrimitives.ReadUInt32LittleEndian(message.Body.AsSpan(8));
                        if(size==0||size!=message.Body.Length-12)throw new IOException(I18n.Diagnostic("Snapcast audio block is incomplete.", "f3a0fd95959d"));
                        byte[] data=message.Body[12..];
                        bool decoded=decoder!=null;
                        // Stateful compressed streams are decoded in receive order even while the playback queue is full.
                        // This keeps Opus and Vorbis decoder history independent of audio device timing.
                        if(decoder!=null)
                        {
                            var pcm=decoder.Decode(data);
                            data=pcm.Data;timestamp=checked(timestamp+pcm.OffsetFrames*1000000L/format.Rate);
                            if(data.Length==0)break;
                        }
                        if(clock.Current()==null||Interlocked.Read(ref bufferedBytes)+data.Length>24*1024*1024){Interlocked.Increment(ref dropped);break;}
                        Interlocked.Add(ref bufferedBytes,data.Length);
                        if(audio.Writer.TryWrite(new(timestamp,format,Interlocked.Read(ref generation),data,decoded)))Interlocked.Increment(ref chunks);
                        else Interlocked.Add(ref bufferedBytes,-data.Length);
                        break;
                    case 3:
                        var next=ServerSettings(message.Body);Volatile.Write(ref settings,next);
                        Update(old=>old with{Volume=next.Volume,Muted=next.Muted,BufferMs=next.Buffer,LatencyMs=next.Latency});break;
                    case 4:
                        if(message.Body.Length==8&&timeRequests.TryRemove(message.RefersTo,out long time))
                        {
                            clock.Observe(time,received,message.Sent,SnapcastWire.Time(message.Body));
                            var current=clock.Current();if(current!=null)Update(old=>old with{RttMs=current.Value.Rtt/1000d});
                        }
                        break;
                    case 8:throw new FormatException("Snapcast server has declined login or connection.");
                }
              }
            }
            finally{decoder?.Dispose();}
        }
        async Task Play()
        {
            SnapcastWaveOutput? output=null;long currentGeneration=-1;
            var correction=new SnapcastRateCorrection();
            try
            {
                await foreach(var block in audio.Reader.ReadAllAsync(session.Token).ConfigureAwait(false))
                {
                    Interlocked.Add(ref bufferedBytes,-block.Data.Length);
                    session.Token.ThrowIfCancellationRequested();
                    if(!allowed())throw new OperationCanceledException(session.Token);
                    if(block.Generation!=Interlocked.Read(ref generation)){Interlocked.Increment(ref dropped);continue;}
                    if(currentGeneration!=block.Generation)
                    {
                        output?.Dispose();output=new SnapcastWaveOutput(block.Format,request.AudioDevice,request.AudioDeviceName);currentGeneration=block.Generation;
                        correction.Reset();
                    }
                    var sync=clock.Current();
                    if(sync==null){Interlocked.Increment(ref dropped);output!.Reset();correction.Reset();continue;}
                    Settings configuration=Volatile.Read(ref settings);
                    long delay=Math.Clamp(configuration.Buffer-configuration.Latency-request.OutputLatencyMs,0,10000)*1000L;
                    long target=block.ServerTime-sync.Value.Offset+delay;
                    byte[] pcm;
                    try{pcm=block.Decoded?block.Data:block.Format.Decode(block.Data);}
                    catch(Exception error)when(error is IOException or OverflowException){Interlocked.Increment(ref dropped);continue;}
                    long frames=pcm.Length/block.Format.FrameBytes,span=frames*1000000L/block.Format.Rate;
                    if(frames==0||span>2000000)throw new IOException(I18n.Diagnostic("Snapcast audio block duration is invalid.", "1b02676dc03a"));
                    long now=SnapcastWire.Now();
                    if(target-now>12000000)throw new IOException(I18n.Diagnostic("Snapcast audio stamp is too far in the future.", "b16a5eadd1ce"));
                    if(now-target>span+40000){Interlocked.Increment(ref dropped);continue;}
                    long queued=output!.QueuedFrames()*1000000L/block.Format.Rate;
                    while(queued>120000)
                    {
                        await Task.Delay(8,session.Token).ConfigureAwait(false);queued=output.QueuedFrames()*1000000L/block.Format.Rate;
                    }
                    now=SnapcastWire.Now();long difference=now+queued-target;
                    if(queued>0&&Math.Abs(difference)>45000)
                    {
                        output.Reset();correction.Reset();queued=0;Interlocked.Increment(ref resyncs);
                    }
                    if(queued==0)
                    {
                        correction.Reset();
                        output.Pause();
                        long late=Math.Max(0,SnapcastWire.Now()-target);
                        int skip=(int)Math.Min(frames,late*block.Format.Rate/1000000);
                        if(skip>=frames){Interlocked.Increment(ref dropped);continue;}
                        if(skip>0)pcm=pcm[(skip*block.Format.FrameBytes)..];
                        // Queue while paused to avoid an early first sample.
                        output.Queue(pcm,configuration.Volume,configuration.Muted);
                        while(target-SnapcastWire.Now()>6000)
                            await Task.Delay((int)Math.Clamp((target-SnapcastWire.Now())/1000-3,1,60),session.Token).ConfigureAwait(false);
                        while(target>SnapcastWire.Now())
                            await Task.Delay(1,session.Token).ConfigureAwait(false);
                        output.Start();
                        difference=SnapcastWire.Now()-target-skip*1000000L/block.Format.Rate;
                    }
                    else
                    {
                        pcm=correction.Apply(pcm,block.Format,difference,out int adjustment);
                        Interlocked.Add(ref adjustedFrames,adjustment);
                        output.Queue(pcm,configuration.Volume,configuration.Muted);
                    }
                    double bufferedMs=output.QueuedFrames()*1000d/block.Format.Rate;
                    Update(old=>old with{State="playing",EstimatedTimingMs=difference/1000d,Issue=null,
                        RateCorrectionPpm=correction.PartsPerMillion,OutputQueuedMs=bufferedMs});
                }
            }
            finally{output?.Dispose();}
        }
        Task receive=Accept(),times=Times(),play=Play();
        try
        {
            Task completed=await Task.WhenAny(receive,times,play).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
        }
        finally
        {
            await session.CancelAsync().ConfigureAwait(false);audio.Writer.TryComplete();
            await Task.WhenAll(receive,times,play).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
