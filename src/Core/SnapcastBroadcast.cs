using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record SnapcastBroadcastTarget(string Peer,string? ClientId=null,int LatencyMs=0,int Volume=100,bool Muted=false);
public sealed record SnapcastBroadcastRequest(string? File,string Adapter,SnapcastBroadcastTarget[] Targets,string? AdapterId=null,
    int Port=1704,int BufferMs=1000,int Minutes=30,int WaitForClientsSeconds=120,bool Plain=false,string? Revision=null,bool Confirm=false,
    string? Session=null,string? Offer=null,string? OfferRevision=null,string Codec="pcm",int OpusBitrate=192000,int OpusComplexity=8,double VorbisQuality=.6,int FlacPredictor=2,int MinimumReady=1,bool PauseFileOnDisconnect=true);
public sealed record SnapcastBroadcastReview(string Revision,string File,long Bytes,string Adapter,string AdapterId,
    SnapcastBroadcastTarget[] Targets,int Port,int BufferMs,int Minutes,int WaitForClientsSeconds,string SourceKind="file",
    string? Session=null,string? Offer=null,string Codec="pcm",int OpusBitrate=192000,int OpusComplexity=8,double VorbisQuality=.6,int FlacPredictor=2,int MinimumReady=1,bool PauseFileOnDisconnect=true);
public sealed record SnapcastBroadcastPeerStatus(string Peer,string State,string? ClientId=null,string? Name=null,
    int LatencyMs=0,int Volume=100,bool Muted=false,long Chunks=0,long Bytes=0,string? Issue=null,long TimeSamples=0,DateTimeOffset? LastTimeSample=null,int QueuedChunks=0,int Reconnects=0);
public sealed record SnapcastBroadcastStatus(string? Id=null,string State="idle",string? File=null,string? Address=null,int Port=0,
    int BufferMs=0,long Frames=0,SnapcastBroadcastPeerStatus[]? Targets=null,string? Issue=null,string SourceKind="file",
    string? Session=null,string? Offer=null,int SourceVolume=100,bool SourcePaused=false,string Codec="pcm",long EncodedBytes=0,long EncodedFrames=0,long EncodedChunks=0,int MinimumReady=1,bool PauseFileOnDisconnect=true);
public sealed record SnapcastBroadcastUpdate(string Id,string Peer,int? LatencyMs=null,int? Volume=null,bool? Muted=null,bool Confirm=false);

internal sealed class SnapcastBroadcast
{
    private const int Rate=48000,Channels=2,FrameBytes=4,ChunkFrames=960;
    private sealed record Chunk(long Time,byte[] Body);
    private sealed record Source(string File,long Bytes,long Modified,string Sample,string Ffmpeg);
    private sealed class Target(IPAddress address,SnapcastBroadcastTarget settings)
    {
        internal readonly IPAddress Address=address;
        internal SnapcastBroadcastTarget Settings=settings;
        internal Peer? Connection;
        internal bool ConnectedOnce;
        internal SnapcastBroadcastPeerStatus Status=new(address.ToString(),"waiting",settings.ClientId,
            LatencyMs:settings.LatencyMs,Volume:settings.Volume,Muted:settings.Muted);
    }
    private sealed class Peer:IDisposable
    {
        private readonly Socket socket;
        private readonly NetworkStream stream;
        private readonly SemaphoreSlim writer=new(1,1);
        private readonly CancellationTokenSource stop;
        private readonly CancellationToken token;
        private ushort id;
        private int ready;
        internal readonly Channel<Chunk> Chunks=Channel.CreateBounded<Chunk>(new BoundedChannelOptions(256)
        {
            SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false
        });
        internal bool Ready=>Volatile.Read(ref ready)!=0;
        internal CancellationToken Token=>token;
        internal Peer(Socket socket,CancellationToken token)
        {
            this.socket=socket;
            stream=new NetworkStream(socket,false);
            stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            this.token=stop.Token;
        }
        internal void Started()=>Volatile.Write(ref ready,1);
        internal Task<SnapcastWire.Message> Read(CancellationToken token)=>SnapcastWire.Read(stream,token);
        internal Task Send(ushort type,byte[] body,ushort refersTo=0)=>Send(type,()=>body,refersTo);
        internal async Task Send(ushort type,Func<byte[]> payload,ushort refersTo=0)
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            await writer.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                if(++id==0)id=1;
                await SnapcastWire.Send(stream,type,id,SnapcastWire.Now(),payload(),limit.Token,refersTo).ConfigureAwait(false);
            }
            finally{writer.Release();}
        }
        internal void Cancel()
        {
            Volatile.Write(ref ready,0);
            try{stop.Cancel();}catch(ObjectDisposedException){}
            Chunks.Writer.TryComplete();
        }
        public void Dispose()
        {
            Cancel();stream.Dispose();socket.Dispose();stop.Dispose();
            // An independently confirmed settings change may still be returning
            // from Send. The semaphore owns no native wait handle and is kept
            // valid until those callers release their references to this peer.
        }
    }

    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly Source source;
    private readonly SnapcastBroadcastRequest request;
    private readonly IAirPlayReceiveSession? receiver;
    private readonly AirPlayReceiveOffer? audioOffer;
    private readonly Target[] targets;
    private readonly Func<bool> allowed;
    private SnapcastBroadcastStatus status;
    private long frames,encodedBytes,encodedFrames,encodedChunks;
    private SnapcastStreamEncoder? encoder;
    private int sourceVolume=100,sourcePaused;

    internal SnapcastBroadcast(string id,LocalLink link,string file,long bytes,long modified,string sample,string ffmpeg,
        SnapcastBroadcastRequest request,Func<bool> allowed,IAirPlayReceiveSession? receiver=null,AirPlayReceiveOffer? audioOffer=null)
    {
        this.link=link;this.request=request;this.allowed=allowed;
        this.receiver=receiver;this.audioOffer=audioOffer;
        source=new(file,bytes,modified,sample,ffmpeg);
        targets=request.Targets.Select(item=>new Target(link.Peer(item.Peer),item)).ToArray();
        status=new(id,"opening",audioOffer?.Title??Path.GetFileName(file),link.View.Address,request.Port,request.BufferMs,
            SourceKind:receiver==null?"file":"airplay",Session:receiver?.Id,Offer:audioOffer?.Id,Codec:request.Codec,MinimumReady:request.MinimumReady,PauseFileOnDisconnect:request.PauseFileOnDisconnect);
    }
    internal SnapcastBroadcastStatus View()
    {
        lock(gate)return status with{Frames=Interlocked.Read(ref frames),Targets=targets.Select(item=>item.Status with{QueuedChunks=item.Connection?.Chunks.Reader.CanCount==true?item.Connection.Chunks.Reader.Count:0}).ToArray(),
            SourceVolume=Volatile.Read(ref sourceVolume),SourcePaused=Volatile.Read(ref sourcePaused)!=0,
            EncodedBytes=Interlocked.Read(ref encodedBytes),EncodedFrames=Interlocked.Read(ref encodedFrames),EncodedChunks=Interlocked.Read(ref encodedChunks)};
    }
    private void State(string state,string? issue=null){lock(gate)status=status with{State=state,Issue=issue};}
    private void Require(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The local audio release has been revoked.", "5b51a897b566"),token);
    }
    private byte[] Settings(Target target)
    {
        lock(gate)return SnapcastWire.Json(new{bufferMs=request.BufferMs,latency=target.Settings.LatencyMs,
            muted=target.Settings.Muted||Volatile.Read(ref sourcePaused)!=0,volume=target.Settings.Volume*Volatile.Read(ref sourceVolume)/100});
    }
    private static Chunk Packet(long time,byte[] pcm,int length)
    {
        var body=new byte[12+length];SnapcastWire.SetTime(body,time);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),(uint)length);pcm.AsSpan(0,length).CopyTo(body.AsSpan(12));
        return new(time,body);
    }
    private static (string Id,string Name) Hello(SnapcastWire.Message message)
    {
        if(message.Type!=5)throw new IOException(I18n.Diagnostic("Snapcast receiver did not send a login.", "af0c18393ceb"));
        using var doc=SnapcastWire.JsonRead(message.Body);var json=doc.RootElement;
        if(!json.TryGetProperty("SnapStreamProtocolVersion",out var version)||!version.TryGetInt32(out int protocol)||protocol!=2||
            !json.TryGetProperty("ID",out var id)||id.ValueKind!=JsonValueKind.String||id.GetString() is not {Length:>=1 and <=128} identity||
            identity.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Snapcast receiver identifier or protocol version is invalid.", "c0e9d94287f8"));
        string name=json.TryGetProperty("HostName",out var host)&&host.ValueKind==JsonValueKind.String?
            TvLibrary.Title(host.GetString()??"Snapclient",80):"Snapclient";
        return(identity,name);
    }
    private async Task Serve(Target target,Peer peer)
    {
        Task? reader=null,sender=null;string? issue=null;
        try
        {
            using(var opening=CancellationTokenSource.CreateLinkedTokenSource(peer.Token))
            {
                opening.CancelAfter(TimeSpan.FromSeconds(10));
                var hello=Hello(await peer.Read(opening.Token).ConfigureAwait(false));Require(peer.Token);
                lock(gate)
                {
                    string? expected=target.Settings.ClientId??target.Status.ClientId;
                    if(expected!=null&&!expected.Equals(hello.Id,StringComparison.OrdinalIgnoreCase))
                        throw new IOException(I18n.Diagnostic("The snapcast identifier does not correspond to the confirmed counterpart.", "eb7b5040c769"));
                    target.Status=target.Status with{ClientId=hello.Id,Name=hello.Name,State="synchronizing",Issue=null};
                }
                await peer.Send(3,()=>Settings(target)).ConfigureAwait(false);
                await peer.Send(1,encoder?.Header??throw new IOException(I18n.Diagnostic("Snapcast audio encoder is missing.", "f43fc82c9657"))).ConfigureAwait(false);
            }
            async Task Read()
            {
                while(!peer.Token.IsCancellationRequested)
                {
                    Require(peer.Token);
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(peer.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var message=await peer.Read(timeout.Token).ConfigureAwait(false);
                    long received=SnapcastWire.Now();
                    if(message.Type==4&&message.Body.Length==8)
                    {
                        byte[] time=new byte[8];SnapcastWire.SetTime(time,received-message.Sent);
                        await peer.Send(4,time,message.Id).ConfigureAwait(false);
                        lock(gate)target.Status=target.Status with{TimeSamples=target.Status.TimeSamples+1,LastTimeSample=DateTimeOffset.UtcNow};
                        if(!peer.Ready)
                        {
                            peer.Started();lock(gate)target.Status=target.Status with{State="ready"};
                            await peer.Send(3,()=>Settings(target)).ConfigureAwait(false);
                        }
                    }
                    else if(message.Type==7)
                    {
                        using var info=SnapcastWire.JsonRead(message.Body);
                        // Client-side volume is informational. The server's
                        // explicitly selected target settings remain authoritative.
                        if(info.RootElement.ValueKind!=JsonValueKind.Object)throw new IOException(I18n.Diagnostic("Invalid snapcast client information.", "d045eac59095"));
                    }
                }
            }
            async Task Send()
            {
                await foreach(var chunk in peer.Chunks.Reader.ReadAllAsync(peer.Token).ConfigureAwait(false))
                {
                    Require(peer.Token);
                    if(chunk.Time+request.BufferMs*1000L<SnapcastWire.Now()-500000L)
                        throw new IOException(I18n.Diagnostic("The Snapcast receiver has fallen too far behind.", "857018848b7b"));
                    await peer.Send(2,chunk.Body).ConfigureAwait(false);
                    lock(gate)target.Status=target.Status with{State="playing",Chunks=target.Status.Chunks+1,
                        Bytes=target.Status.Bytes+chunk.Body.Length-12};
                }
                // Stay connected so the receiver can play its last buffered samples.
                await Task.Delay(Timeout.Infinite,peer.Token).ConfigureAwait(false);
            }
            reader=Read();sender=Send();
            Task finished=await Task.WhenAny(reader,sender).ConfigureAwait(false);
            await finished.ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(peer.Token.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=TvLibrary.Title(error.Message,180);}
        finally
        {
            peer.Cancel();
            if(reader!=null)await reader.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(sender!=null)await sender.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate)if(target.Connection==peer)
            {
                target.Connection=null;
                target.Status=target.Status with{State=issue==null?"disconnected":"failed",Issue=issue??target.Status.Issue};
            }
            peer.Dispose();
        }
    }
    private async Task Accept(Socket listener,CancellationToken token)
    {
        var tasks=new List<Task>();
        try
        {
            while(!token.IsCancellationRequested)
            {
                Require(token);
                foreach(var completed in tasks.Where(task=>task.IsCompleted).ToArray())
                {tasks.Remove(completed);await completed.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(500);
                Socket socket;
                try{socket=await listener.AcceptAsync(timeout.Token).ConfigureAwait(false);}
                catch(OperationCanceledException)when(!token.IsCancellationRequested){continue;}
                try
                {
                    if(socket.RemoteEndPoint is not IPEndPoint remote||socket.LocalEndPoint is not IPEndPoint local||
                        !local.Address.Equals(link.Address))continue;
                    var target=targets.FirstOrDefault(item=>link.IsPeer(remote.Address,item.Address));
                    if(target==null)continue;
                    socket.NoDelay=true;
                    Peer? connection=null;
                    lock(gate)
                    {
                        if(target.Connection==null)
                        {
                            connection=new Peer(socket,token);target.Connection=connection;
                            target.Status=target.Status with{State="connecting",Issue=null,Reconnects=target.Status.Reconnects+(target.ConnectedOnce?1:0)};
                            target.ConnectedOnce=true;
                        }
                    }
                    if(connection==null)continue;
                    tasks.Add(Serve(target,connection));
                    socket=null!; // Peer owns the accepted socket.
                }
                finally{socket?.Dispose();}
            }
        }
        finally
        {
            Peer[] clients;
            lock(gate)clients=targets.Select(item=>item.Connection).OfType<Peer>().ToArray();
            foreach(var client in clients)client.Cancel();
            await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    internal async Task<bool> Update(SnapcastBroadcastUpdate change)
    {
        if(!allowed())return false;
        Target? target;Peer? peer;
        lock(gate)
        {
            target=targets.FirstOrDefault(item=>item.Address.ToString()==change.Peer);
            if(target==null)return false;
            target.Settings=target.Settings with{LatencyMs=change.LatencyMs??target.Settings.LatencyMs,
                Volume=change.Volume??target.Settings.Volume,Muted=change.Muted??target.Settings.Muted};
            target.Status=target.Status with{LatencyMs=target.Settings.LatencyMs,Volume=target.Settings.Volume,Muted=target.Settings.Muted};
            peer=target.Connection;
        }
        if(peer?.Ready==true)
        {
            try{await peer.Send(3,()=>Settings(target)).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {peer.Cancel();return false;}
        }
        return true;
    }
    private async Task ApplySourceCommands()
    {
        if(receiver==null||audioOffer==null)return;
        bool changed=false;
        foreach(var command in receiver.TakeCommands(audioOffer.Id))
        {
            switch(command.Action)
            {
                case "volume":
                    int volume=(int)Math.Clamp(command.Value,0L,100L);
                    changed|=Interlocked.Exchange(ref sourceVolume,volume)!=volume;break;
                case "pause":changed|=Interlocked.Exchange(ref sourcePaused,1)!=1;break;
                case "play":changed|=Interlocked.Exchange(ref sourcePaused,0)!=0;break;
            }
        }
        bool paused=Volatile.Read(ref sourcePaused)!=0;
        if(changed)
        {
            (Target Target,Peer Peer)[] peers;
            lock(gate)peers=targets.Where(target=>target.Connection?.Ready==true).Select(target=>(target,target.Connection!)).ToArray();
            await Task.WhenAll(peers.Select(async item=>
            {
                try{await item.Peer.Send(3,()=>Settings(item.Target)).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){item.Peer.Cancel();}
            })).ConfigureAwait(false);
            if(paused)State("paused");else if(Interlocked.Read(ref frames)>0)State("streaming");
        }
        receiver.Feedback(audioOffer.Id,new(Interlocked.Read(ref frames)*1000/Rate,0,paused,Volatile.Read(ref sourceVolume)));
    }
    private ProcessStartInfo Decoder()
    {
        string executable=MediaMuxer.LocalExecutable(source.Ffmpeg);
        if(executable.Length==0)throw new IOException(I18n.Diagnostic("Set up FFmpeg for local snapcast audio sharing.", "943bcfe99fcc"));
        bool live=receiver!=null;
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=live,
            RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(executable)!};
        void Add(params string[] values){foreach(string value in values)info.ArgumentList.Add(value);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist",live?"pipe":"file,pipe");
        if(live)Add("-format_whitelist","matroska,webm","-f","matroska","-i","pipe:0");
        else Add("-format_whitelist","mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav,avi,mpeg,asf,aiff,ac3,eac3","-i",source.File);
        Add("-map","0:a:0","-vn","-sn","-dn");
        if(live)Add("-af","aresample=async=1:first_pts=0");
        Add("-ar","48000","-ac","2","-c:a","pcm_s16le","-flush_packets","1","-f","s16le","pipe:1");
        return info;
    }
    private async Task Produce(CancellationToken token)
    {
        Require(token);
        if(receiver!=null&&audioOffer!=null)
        {
            using var sink=new BroadcastSink();
            using var inputStop=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task attached=receiver.Attach(audioOffer.Id,sink,inputStop.Token);
            try
            {
                Task<bool> tracks=sink.Tracks.Task.WaitAsync(TimeSpan.FromSeconds(45),inputStop.Token);
                Task first=await Task.WhenAny(attached,tracks).ConfigureAwait(false);
                if(first==attached)await attached.ConfigureAwait(false);
                if(await tracks.ConfigureAwait(false))throw new IOException(I18n.Diagnostic("The AirPlay audio offer requires separate tracks.", "7e6ce5e8ab15"));
                await DecodeAndSend(sink,attached,inputStop.Token).ConfigureAwait(false);
            }
            finally
            {
                await inputStop.CancelAsync().ConfigureAwait(false);
                sink.Video.Interrupt();sink.Audio.Interrupt();
                await attached.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        else await DecodeAndSend(null,null,token).ConfigureAwait(false);
        State("draining");
        int maximumDelay;
        lock(gate)maximumDelay=targets.Max(target=>Math.Max(0,-target.Settings.LatencyMs));
        await Task.Delay(request.BufferMs+maximumDelay+100,token).ConfigureAwait(false);
    }
    private async Task DecodeAndSend(BroadcastSink? sink,Task? attached,CancellationToken token)
    {
        using var decoding=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(Decoder(),"FFmpeg could not open the local audio source.",job);
        Task stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,decoding.Token);
        Task? feeder=sink==null?null:Task.Run(async()=>
        {
            try{await sink.Media.CopyToAsync(process.StandardInput.BaseStream,65536,decoding.Token).ConfigureAwait(false);}
            finally{try{process.StandardInput.Close();}catch(IOException){}}
        });
        byte[] buffer=new byte[ChunkFrames*FrameBytes];
        long origin=0,noReceiversSince=0;bool delivered=false;
        try
        {
            while(true)
            {
                Require(decoding.Token);
                if(attached?.IsFaulted==true)await attached.ConfigureAwait(false);
                if(feeder?.IsFaulted==true)await feeder.ConfigureAwait(false);
                if(sink==null&&request.PauseFileOnDisconnect)
                {
                    bool waited=false;long deadline=SnapcastWire.Now()+request.WaitForClientsSeconds*1000000L;
                    while(true)
                    {
                        bool ready;lock(gate)ready=targets.Count(target=>target.Connection?.Ready==true)>=request.MinimumReady;
                        if(ready)break;
                        if(SnapcastWire.Now()>=deadline)throw new IOException(I18n.Diagnostic("Not enough confirmed Snapcast receivers for the sequel.", "dbdd0e60e068"));
                        if(!waited){State("waiting-receivers");waited=true;}
                        Require(decoding.Token);await Task.Delay(100,decoding.Token).ConfigureAwait(false);
                    }
                    if(waited)origin=0;
                }
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(decoding.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(sink==null?15:120));
                int length=await process.StandardOutput.BaseStream.ReadAtLeastAsync(buffer,buffer.Length,false,limit.Token).ConfigureAwait(false);
                if(length==0)break;
                if(length%FrameBytes!=0)throw new IOException(I18n.Diagnostic("FFmpeg has provided an incomplete audio frame.", "02956392fdc6"));
                long position=Interlocked.Read(ref frames);
                if(Volatile.Read(ref sourcePaused)!=0){origin=0;continue;}
                if(origin==0)origin=SnapcastWire.Now()-position*1000000L/Rate;
                long due=origin+position*1000000L/Rate;
                while(due-SnapcastWire.Now()>1000)
                    await Task.Delay((int)Math.Clamp((due-SnapcastWire.Now())/1000,1,50),token).ConfigureAwait(false);
                long late=SnapcastWire.Now()-due;
                if(late>request.BufferMs*1000L)
                {
                    if(sink==null)throw new IOException(I18n.Diagnostic("The audio source could not hold the scheduled playback time.", "161de62896e9"));
                    // A live input can pause and then resume. Start a new
                    // shared output time anchor for all recipients.
                    origin+=late;due+=late;
                }
                var encoded=encoder!.Encode(buffer,length);
                Peer[] peers;
                lock(gate)peers=targets.Select(item=>item.Connection).OfType<Peer>().Where(item=>item.Ready).ToArray();
                if(peers.Length<request.MinimumReady)
                {
                    peers=[];
                    if(noReceiversSince==0)noReceiversSince=SnapcastWire.Now();
                    long timeout=(delivered?30:request.WaitForClientsSeconds)*1000000L;
                    if(SnapcastWire.Now()-noReceiversSince>timeout)throw new IOException(I18n.Diagnostic("No confirmed Snapcast receiver is reachable anymore.", "d72df593a8f7"));
                }
                else{noReceiversSince=0;delivered=true;}
                if(encoded!=null)SendEncoded(encoded,origin,peers);
                Interlocked.Add(ref frames,length/FrameBytes);
                State("streaming");
            }
            if(encoder!.Encode(buffer,0) is {} tail)
            {
                Peer[] peers;lock(gate)peers=targets.Select(item=>item.Connection).OfType<Peer>().Where(item=>item.Ready).ToArray();
                if(origin==0)origin=SnapcastWire.Now()-tail.StartFrame*1000000L/Rate;
                SendEncoded(tail,origin,peers);
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if(feeder!=null)await feeder.WaitAsync(TimeSpan.FromSeconds(3),token).ConfigureAwait(false);
            if(process.ExitCode!=0||Interlocked.Read(ref frames)==0||!delivered)
                throw new IOException(I18n.Diagnostic("FFmpeg could not transmit an audio track to a confirmed receiver.", "ca3ae87a3874"));
        }
        finally
        {
            await decoding.CancelAsync().ConfigureAwait(false);
            sink?.Video.Interrupt();sink?.Audio.Interrupt();
            if(!process.HasExited)job.Dispose();
            if(feeder!=null)await feeder.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await stderr.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private void SendEncoded(SnapcastEncodedChunk encoded,long origin,Peer[] peers)
    {
        var packet=Packet(origin+encoded.StartFrame*1000000L/Rate,encoded.Data,encoded.Data.Length);
        foreach(var peer in peers)
            if(!peer.Chunks.Writer.TryWrite(packet))peer.Cancel();
        Interlocked.Add(ref encodedBytes,encoded.Data.Length);
        Interlocked.Add(ref encodedFrames,encoded.Frames);
        Interlocked.Increment(ref encodedChunks);
    }
    internal async Task Run(CancellationToken token)
    {
        using var session=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? accept=null,produce=null,monitor=null;string end="failed";string? issue=null;
        FileStream? file=null;Socket? listener=null;
        try
        {
            OfflineTestGuard.RequireLive("Confirmed local snapcast audio sharing");
            Require(session.Token);
            if(receiver==null)
            {
                file=LocalShareFiles.Open(source.File,true);
                if(file.Length!=source.Bytes||File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks!=source.Modified||
                    LocalShareFiles.SampleSha256(file)!=source.Sample)throw new IOException(I18n.Diagnostic("The confirmed audio source has been changed.", "b121fb5926f2"));
            }
            encoder=new SnapcastStreamEncoder(request.Codec,request.OpusBitrate,request.OpusComplexity,request.VorbisQuality,request.FlacPredictor);
            link.RequireAvailable();
            listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
            listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(link.Address,request.Port));listener.Listen(16);
            accept=Accept(listener,session.Token);
            async Task Monitor()
            {
                while(!session.IsCancellationRequested)
                {
                    Require(session.Token);link.RequireAvailable();
                    await ApplySourceCommands().ConfigureAwait(false);
                    await Task.Delay(500,session.Token).ConfigureAwait(false);
                }
            }
            monitor=Monitor();State("waiting");
            if(receiver==null)
            using(var waiting=CancellationTokenSource.CreateLinkedTokenSource(session.Token))
            {
                waiting.CancelAfter(TimeSpan.FromSeconds(request.WaitForClientsSeconds));
                async Task Joined()
                {
                    // Require at least one synchronized receiver to remain
                    // attached through the initial time-sample interval.
                    while(true)
                    {
                        bool found;lock(gate)found=targets.Count(target=>target.Connection?.Ready==true)>=request.MinimumReady;
                        if(found)
                        {
                            await Task.Delay(750,waiting.Token).ConfigureAwait(false);
                            lock(gate)if(targets.Count(target=>target.Connection?.Ready==true)>=request.MinimumReady)return;
                        }
                        await Task.Delay(100,waiting.Token).ConfigureAwait(false);
                    }
                }
                var joined=Joined();
                Task opened=await Task.WhenAny(joined,accept,monitor).ConfigureAwait(false);
                try
                {
                    await opened.ConfigureAwait(false);
                    if(opened!=joined)throw new IOException(I18n.Diagnostic("The private Snapcast reception path has been terminated.", "970e6e3012be"));
                }
                catch(OperationCanceledException)when(waiting.IsCancellationRequested&&!session.IsCancellationRequested)
                {throw new IOException(I18n.Diagnostic("No confirmed Snapcast receiver has connected on time.", "ea47849e2cd8"));}
                finally{await waiting.CancelAsync().ConfigureAwait(false);await joined.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
            }
            produce=Produce(session.Token);
            Task completed=await Task.WhenAny(produce,accept,monitor).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
            if(completed!=produce)throw new IOException(I18n.Diagnostic("Private Snapcast sharing has ended.", "4adf901abcb4"));
            end="completed";
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested||!allowed()){end="stopped";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=TvLibrary.Title(error.Message,180);}
        finally
        {
            await session.CancelAsync().ConfigureAwait(false);
            listener?.Dispose();
            if(accept!=null)await accept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(produce!=null)await produce.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(monitor!=null)await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            file?.Dispose();
            if(receiver!=null&&audioOffer!=null)receiver.CloseOffer(audioOffer.Id);
            encoder?.Dispose();encoder=null;
            State(end,issue);
        }
    }
}
