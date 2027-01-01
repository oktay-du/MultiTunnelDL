using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AirPlayReceiveRequest(string Adapter,string Sender,int Port=7000,string? AdapterId=null,
    string Name="MultiTunnelDL",int Minutes=30,bool Discovery=true,bool Pairing=true,bool Transient=false,
    string? Revision=null,bool Confirm=false,bool DirectMirror=false,bool CompatibilityMirror=false,bool Ptp=true,bool PreferHevc=false,string? FairPlayHelper=null);
public sealed record AirPlayReceiveReview(string Revision,string Adapter,string AdapterId,string Sender,int Port,
    string Name,int Minutes,bool Discovery,bool Pairing,bool Transient,bool DirectMirror=false,bool CompatibilityMirror=false,bool Ptp=true,bool PreferHevc=false,
    AirPlaySapBinding? FairPlay=null);
public sealed record AirPlayReceiveOffer(string Id,string Revision,string Kind,string Sender,string Title,
    string Format,long? Bytes,DateTimeOffset Deadline,string State="offered");
public sealed record AirPlayReceiveApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false,
    string? RecordingPath=null,long MaximumRecordingBytes=4294967296);
public sealed record AirPlayReceiveStatus(string? Id=null,string State="idle",string? Sender=null,string? Adapter=null,
    int Port=0,DateTimeOffset? Until=null,string Discovery="off",bool Pairing=false,AirPlayReceiveOffer? Offer=null,
    long Packets=0,long Lost=0,long Invalid=0,long Bytes=0,string? Title=null,string? Artist=null,string? Album=null,
    long PositionMs=0,long DurationMs=0,bool Paused=false,int Volume=100,string? Issue=null,
    long VideoPackets=0,long AudioPackets=0,string? Backend=null,AirPlayClockStatus? Clock=null,string? VideoCodec=null,MirrorRecordingStatus? Recording=null,string? ArtworkMime=null,int ArtworkBytes=0,long? SourcePositionMs=null,long? SourceDurationMs=null,string? ArtworkSha256=null,
    bool FairPlayAuthenticated=false);
public sealed record AirPlayReceiveStop(string Id,bool Confirm=false);
public sealed record AirPlayArtworkExport(string Id,string Offer,string Sha256,string Path,bool Confirm=false);
public sealed record AirPlayArtworkExported(string Path,int Bytes,string Sha256,string Mime);
public sealed record AirPlayReceiverPair(string Id,string Fingerprint,DateTimeOffset Paired);
public sealed record AirPlayReceiverForget(string Id,string Fingerprint,bool Confirm=false);
internal sealed record MediaReceiverCommand(string Action,long Value=0);
internal sealed record MediaReceiverFeedback(long PositionMs,long DurationMs,bool Paused,int Volume,bool Muted=false,bool Seekable=false);

internal interface IAirPlayReceiveSession:IAsyncDisposable
{
    string Id{get;}
    bool Active{get;}
    string? Pin{get;}
    void Start();
    AirPlayReceiveStatus View();
    bool Approve(AirPlayReceiveApproval request);
    Task Attach(string offerId,BroadcastSink sink,CancellationToken token);
    MediaReceiverCommand[] TakeCommands(string offerId);
    void Feedback(string offerId,MediaReceiverFeedback feedback);
    byte[]? TakePhoto(string offerId);
    EmbeddedArtwork? CurrentArtwork(string offerId)=>null;
    bool CloseOffer(string offerId);
}

// One source, one approved offer and one player at a time. The listener
// owns all sockets, including the negotiated event, clock and audio paths.
internal sealed class AirPlayReceiver: IAirPlayReceiveSession
{
    private sealed class Offer(AirPlayReceiveOffer view,CancellationToken owner)
    {
        internal AirPlayReceiveOffer View=view;
        internal readonly CancellationTokenSource Stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<BroadcastSink> Consumer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[]? Photo;
        internal EmbeddedArtwork? Artwork;
        internal int SampleRate;
        internal AirPlayReceiveAudio? Audio;
        internal AirPlayBufferedAudio? BufferedAudio;
        internal AirPlayMirrorStream? Mirror;
        internal AirPlayMirrorMux? MirrorMux;
        internal Task? Transfer;
        internal bool FairPlay;
    }
    private readonly object gate=new();
    private readonly AirPlayReceiveReview review;
    private readonly LocalLink link;
    private readonly IPAddress sender;
    private readonly AirPlayReceiverIdentity identity;
    private readonly Func<string,AirPlayReceiverController?> lookup;
    private readonly Func<AirPlayReceiverController,bool> remember;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource stop;
    private readonly Socket listener;
    private readonly string pin=RandomNumberGenerator.GetInt32(10000).ToString("D4");
    private readonly Queue<MediaReceiverCommand> commands=new();
    private AirPlayReceiveStatus status;
    private Offer? active;
    private AirPlayPtpClock? ptpClock;
    private Task? work;
    private int rejectedPins;
    private bool disposed;
    public string Id{get;}
    public string? Pin=>review.Pairing && Volatile.Read(ref rejectedPins)<3 && Active?pin:null;
    public bool Active=>!disposed && !stop.IsCancellationRequested && work?.IsCompleted!=true;
    internal AirPlayReceiver(AirPlayReceiveReview review,LocalLink link,IPAddress sender,AirPlayReceiverIdentity identity,
        Func<string,AirPlayReceiverController?> lookup,Func<AirPlayReceiverController,bool> remember,
        Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("AirPlay receiver");
        this.review=review;this.link=link;this.sender=sender;this.identity=identity;this.lookup=lookup;this.remember=remember;this.allowed=allowed;
        Id=Guid.NewGuid().ToString("N");stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        try{listener=Listen(review.Port);}
        catch{stop.Dispose();throw;}
        status=new(Id,"listening",sender.ToString(),link.View.Address,Port(listener),DateTimeOffset.UtcNow.AddMinutes(review.Minutes),
            review.Discovery?"starting":"off",review.Pairing,Backend:"native");
    }
    public void Start()=>work=Task.Run(Run);
    private Socket Listen(int port)
    {
        var socket=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
        try{socket.ExclusiveAddressUse=true;socket.Bind(new IPEndPoint(link.Address,port));socket.Listen(4);return socket;}
        catch{socket.Dispose();throw;}
    }
    private static int Port(Socket socket)=>((IPEndPoint)socket.LocalEndPoint!).Port;
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    private string? PairPin(bool transient)
    {
        if(!Allowed() || Volatile.Read(ref rejectedPins)>=3 || !review.Pairing)return null;
        return transient?(review.Transient?"3939":null):pin;
    }
    public AirPlayReceiveStatus View()
    {
        lock(gate)
        {
            var audio=active?.Audio;
            if(active?.MirrorMux!=null)
            {
                long video=active.Mirror?.Packets??0, sound=audio?.Packets??0;
                return status with{Offer=active.View,Pairing=status.Pairing && rejectedPins<3,
                    Packets=video+sound,VideoPackets=video,AudioPackets=sound,Lost=(audio?.Lost??0)+active.MirrorMux.AudioGaps,
                    Invalid=(audio?.Invalid??0)+(active.Mirror?.Invalid??0),Bytes=(audio?.Bytes??0)+(active.Mirror?.Bytes??0),Clock=ptpClock?.Status()??status.Clock,FairPlayAuthenticated=active.FairPlay};
            }
            return status with{Offer=active?.View,Pairing=status.Pairing && rejectedPins<3,
                Packets=audio?.Packets??active?.BufferedAudio?.Packets??status.Packets,Lost=audio?.Lost??active?.BufferedAudio?.Lost??status.Lost,
                Invalid=audio?.Invalid??active?.BufferedAudio?.Invalid??status.Invalid,
                Bytes=audio?.Bytes??active?.BufferedAudio?.Bytes??status.Bytes,Clock=ptpClock?.Status()??status.Clock,FairPlayAuthenticated=active?.FairPlay==true};
        }
    }
    private void Update(Func<AirPlayReceiveStatus,AirPlayReceiveStatus> update)
    {lock(gate)status=update(status);}
    private async Task Guard()
    {
        try
        {
            while(Allowed() && link.Available())await Task.Delay(900,stop.Token).ConfigureAwait(false);
            if(!stop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
    }
    private async Task Run()
    {
        var token=stop.Token;var tasks=new List<Task>();var guard=Guard();
        string host="mtdl-"+identity.DeviceId.Replace(":","",StringComparison.Ordinal).ToLowerInvariant()+".local";
        Task mdns=Task.CompletedTask;
        try
        {
            if(review.Discovery)
            {
                void Discovery(string value)=>Update(old=>old with{Discovery=old.Discovery=="unavailable"?"unavailable":value});
                mdns=LocalServiceMdns.Advertise(link,
                    [new(AirPlayReceiveProtocol.AirPlayService,review.Name+"."+AirPlayReceiveProtocol.AirPlayService,
                        Port(listener),AirPlayReceiveProtocol.AirPlayTxt(identity,review.Transient,mirror:review.DirectMirror,ptp:review.Ptp,fairPlay:review.FairPlay!=null)),
                     new(AirPlayReceiveProtocol.RaopService,identity.DeviceId.Replace(":","",StringComparison.Ordinal)+"@"+review.Name+"."+AirPlayReceiveProtocol.RaopService,
                        Port(listener),AirPlayReceiveProtocol.RaopTxt(identity,review.Transient,mirror:review.DirectMirror,ptp:review.Ptp,fairPlay:review.FairPlay!=null))],
                    host,sender,Allowed,Discovery,token);
            }
            while(Allowed())
            {
                var socket=await listener.AcceptAsync(token).ConfigureAwait(false);
                tasks.RemoveAll(task=>task.IsCompleted);
                if(tasks.Count>=4 || socket.RemoteEndPoint is not IPEndPoint peer || !link.IsPeer(peer.Address,sender))
                {socket.Dispose();continue;}
                tasks.Add(Serve(socket));
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is SocketException or IOException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{State="failed",Issue="Local AirPlay reception was interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);listener.Dispose();
            await Task.WhenAll(tasks.Append(guard).Append(mdns)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Update(old=>old with{State=old.State=="failed"?"failed":"stopped",Pairing=false,Discovery="off"});
        }
    }
    private async Task<Offer?> RequestOffer(string kind,string title,string format,long? bytes,CancellationToken token)
    {
        if(!Allowed())return null;
        Offer offer;
        lock(gate)
        {
            if(active!=null)return null;
            var view=new AirPlayReceiveOffer(Guid.NewGuid().ToString("N"),Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
                kind,sender.ToString(),TvLibrary.Title(title,160),format,bytes,DateTimeOffset.UtcNow.AddSeconds(45));
            offer=new(view,token);active=offer;commands.Clear();
            status=status with{State="approval",Issue=null,Title=null,Artist=null,Album=null,PositionMs=0,DurationMs=0,
                Paused=false,Volume=100,Packets=0,Lost=0,Invalid=0,Bytes=0,VideoPackets=0,AudioPackets=0,ArtworkMime=null,ArtworkBytes=0,ArtworkSha256=null,SourcePositionMs=null,SourceDurationMs=null};
        }
        try
        {
            if(await offer.Decision.Task.WaitAsync(TimeSpan.FromSeconds(45),offer.Stop.Token).ConfigureAwait(false))
                return offer;
        }
        catch(Exception error)when(error is TimeoutException or OperationCanceledException){}
        await Finish(offer,"rejected").ConfigureAwait(false);return null;
    }
    public bool Approve(AirPlayReceiveApproval request)
    {
        if(!request.Confirm || request.Id!=Id || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm the specific AirPlay offer.", "19ff44162663"));
        lock(gate)
        {
            if(active is not {} offer || offer.View.Id!=request.Offer || offer.View.Revision!=request.Revision ||
                offer.View.State!="offered" || offer.View.Deadline<DateTimeOffset.UtcNow)return false;
            offer.View=offer.View with{State=request.Accept?"accepted":"rejected"};
            status=status with{State=request.Accept?"preparing":"listening"};offer.Decision.TrySetResult(request.Accept);return true;
        }
    }
    public async Task Attach(string offerId,BroadcastSink sink,CancellationToken token)
    {
        Offer offer;
        if(!Allowed())throw new IOException(I18n.Diagnostic("AirPlay reception has been revoked.", "2ba7176511d7"));
        lock(gate)
        {
            if(active is not {} found || found.View.Id!=offerId || found.View.State!="accepted" || found.View.Kind=="photo" ||
                !found.Consumer.TrySetResult(sink))throw new IOException(I18n.Diagnostic("AirPlay is no longer available.", "53bcbe4d66be"));
            offer=found;
        }
        using var registration=token.Register(()=>{try{offer.Stop.Cancel();}catch(ObjectDisposedException){}});
        await offer.Finished.Task.WaitAsync(token).ConfigureAwait(false);
    }
    public MediaReceiverCommand[] TakeCommands(string offerId)
    {
        lock(gate)
        {
            if(active?.View.Id!=offerId)return [];
            var selected=commands.ToArray();commands.Clear();return selected;
        }
    }
    public void Feedback(string offerId,MediaReceiverFeedback feedback)
    {
        lock(gate)if(active?.View.Id==offerId)
            status=status with{PositionMs=feedback.PositionMs,DurationMs=feedback.DurationMs,Paused=feedback.Paused,Volume=feedback.Muted?0:feedback.Volume};
    }
    public byte[]? TakePhoto(string offerId)
    {
        lock(gate)
        {
            if(active?.View.Id!=offerId || active.Photo==null)return null;
            var result=active.Photo;active.Photo=null;return result;
        }
    }
    public EmbeddedArtwork? CurrentArtwork(string offerId)
    {
        if(!Allowed())return null;
        lock(gate)
            return active?.View.Id==offerId&&active.Artwork is {} image?image with{Bytes=image.Bytes.ToArray()}:null;
    }
    public bool CloseOffer(string offerId)
    {
        Offer? offer;
        lock(gate)offer=active?.View.Id==offerId?active:null;
        if(offer==null)return false;
        try{offer.Stop.Cancel();return true;}
        catch(ObjectDisposedException){return false;}
    }
    private void Command(Offer? offer,string action,long value=0)
    {
        lock(gate)
        {
            if(offer==null || active!=offer || commands.Count>=32)return;
            commands.Enqueue(new(action,value));
        }
    }
    private async Task Finish(Offer offer,string outcome)
    {
        try{await offer.Stop.CancelAsync().ConfigureAwait(false);}
        catch(ObjectDisposedException){return;}
        if(offer.Transfer!=null)await offer.Transfer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock(gate)
        {
            if(active==offer)
            {
                var final=View();
                status=final with{State="listening",Offer=null,ArtworkMime=null,ArtworkBytes=0,ArtworkSha256=null,Issue=outcome=="failed"?"The AirPlay media transmission could not be continued.":null};
                active=null;commands.Clear();
            }
        }
        offer.Audio?.Dispose();offer.BufferedAudio?.Dispose();offer.Mirror?.Dispose();offer.MirrorMux?.Dispose();offer.Stop.Dispose();
        if(outcome=="failed" && offer.Consumer.Task.IsCompletedSuccessfully)
            offer.Finished.TrySetException(new IOException(I18n.Diagnostic("AirPlay media transmission interrupted.", "a904540b649d")));
        else offer.Finished.TrySetResult();
    }
    private static void CancelAtEnd(Offer offer)
    {
        if(offer.Transfer==null)return;
        _=offer.Transfer.ContinueWith(completed=>
        {
            _=completed.Exception;
            if(completed.IsFaulted || completed.IsCanceled)
                try{offer.Stop.Cancel();}catch(ObjectDisposedException){}
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private static void AddMirrorTransfer(Offer offer,Task task)
    {
        offer.Transfer=offer.Transfer==null?task:Task.WhenAll(offer.Transfer,task);
        _=task.ContinueWith(completed=>
        {
            _=completed.Exception;
            if(completed.IsFaulted || completed.IsCanceled)
                try{offer.Stop.Cancel();}catch(ObjectDisposedException){}
        },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private static bool MirrorAudio(Dictionary<string,object?> stream)=>
        AirPlayReceiveProtocol.Integer(stream,"type")==96 && stream.GetValueOrDefault("usingScreen") is true;

    private async Task<Dictionary<string,object>[]?> ConfigureMirror(Offer offer,Dictionary<string,object?>[] streams,
        BroadcastSink sink,CancellationToken token,byte[]? fairPlayKey=null,byte[]? fairPlayIv=null)
    {
        var mux=offer.MirrorMux??=new(sink);
        if(streams.Any(item=>AirPlayReceiveProtocol.Integer(item,"type") is not (96 or 110)) ||
            streams.Select(item=>AirPlayReceiveProtocol.Integer(item,"type")).Distinct().Count()!=streams.Length)return null;
        var descriptors=new Dictionary<string,object>[streams.Length];
        var audio=streams.FirstOrDefault(item=>AirPlayReceiveProtocol.Integer(item,"type")==96);
        var video=streams.FirstOrDefault(item=>AirPlayReceiveProtocol.Integer(item,"type")==110);
        if(audio!=null && offer.Audio!=null || video!=null && offer.Mirror!=null)return null;
        if(video!=null && (video.GetValueOrDefault("shk") is not byte[]{Length:16} && (fairPlayKey==null||video.ContainsKey("shk")) ||
            AirPlayReceiveProtocol.Integer(video,"streamConnectionID")==0))return null;
        if(video!=null&&fairPlayKey!=null&&video.GetValueOrDefault("shk") is byte[]{Length:16} explicitKey&&
            !CryptographicOperations.FixedTimeEquals(explicitKey,fairPlayKey))
            throw new CryptographicException(I18n.Diagnostic("The FairPlay mirroring keys do not match.", "33e621189f32"));
        if(audio!=null)
        {
            bool direct=audio.GetValueOrDefault("shk") is byte[]{Length:32};
            byte[] key=direct?(byte[])audio["shk"]!:!audio.ContainsKey("shk")&&fairPlayKey!=null&&fairPlayIv!=null?
                fairPlayKey.ToArray():throw new FormatException(I18n.Diagnostic("AirPlay audio keys are missing.", "bd918db29b3b"));
            try
            {
                var format=AirPlayReceiveFormat.Parse(audio);
                int control=checked((int)AirPlayReceiveProtocol.Integer(audio,"controlPort"));
                if(!await mux.RegisterAudio(format,token).ConfigureAwait(false))return null;
                var receiver=new AirPlayReceiveAudio(link,sender,control,format,key,sink,Allowed,mux,iv:direct?null:fairPlayIv);
                offer.Audio=receiver;offer.SampleRate=format.Rate;
                AddMirrorTransfer(offer,receiver.Receive(offer.Stop.Token));
                descriptors[Array.IndexOf(streams,audio)]=new()
                {["type"]=96,["dataPort"]=receiver.DataPort,["controlPort"]=receiver.ControlPort,["streamID"]=2};
            }
            finally{CryptographicOperations.ZeroMemory(key);}
        }
        if(video!=null)
        {
            var key=video.GetValueOrDefault("shk") as byte[]??fairPlayKey!.ToArray();
            ulong connection=unchecked((ulong)AirPlayReceiveProtocol.Integer(video,"streamConnectionID"));
            try
            {
                var receiver=new AirPlayMirrorStream(link,sender,key,connection,mux,Allowed);
                offer.Mirror=receiver;
                AddMirrorTransfer(offer,receiver.Receive(offer.Stop.Token));
                descriptors[Array.IndexOf(streams,video)]=new()
                {["type"]=110,["dataPort"]=receiver.Port,["streamID"]=1};
            }
            finally{CryptographicOperations.ZeroMemory(key);}
        }
        return descriptors;
    }
    private async Task EventChannel(Socket channel,AirPlayHapServer authentication,CancellationToken token)
    {
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while(!timeout.IsCancellationRequested)
            {
                var socket=await channel.AcceptAsync(timeout.Token).ConfigureAwait(false);
                if(socket.RemoteEndPoint is not IPEndPoint peer || !link.IsPeer(peer.Address,sender))
                {socket.Dispose();continue;}
                using var stream=new NetworkStream(socket,true);
                using var transport=AirPlayHapTransport.Accept(stream,link,sender,peer.Port);
                authentication.SecureEvent(transport);
                await transport.ReadEvents(token).ConfigureAwait(false);return;
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or CryptographicException or ObjectDisposedException){}
    }
    private static string PathOf(AirPlayHapTransport.Incoming request)=>
        request.Target.StartsWith('/')?request.Target.Split('?',2)[0]:request.Target;
    private static double Argument(string target,string key)
    {
        int question=target.IndexOf('?');
        if(question<0)throw new FormatException(I18n.Diagnostic("AirPlay control parameters are missing.", "302b4e6fc1cd"));
        foreach(string field in target[(question+1)..].Split('&'))
            if(field.StartsWith(key+"=",StringComparison.Ordinal) &&
                double.TryParse(field[(key.Length+1)..],NumberStyles.Float,CultureInfo.InvariantCulture,out double value) &&
                double.IsFinite(value))return value;
        throw new FormatException(I18n.Diagnostic("Invalid AirPlay control parameters.", "17136dd96447"));
    }
    private static byte[] Plist(Dictionary<string,object> fields)=>AirPlayPlist.WriteBinary(fields,extended:true);
    private static Task Reply(AirPlayHapTransport transport,AirPlayHapTransport.Incoming request,CancellationToken token,
        Dictionary<string,object> fields,Dictionary<string,string>? headers=null)=>
        transport.Respond(request,200,token,Plist(fields),"application/x-apple-binary-plist",headers);
    private async Task Serve(Socket socket)
    {
        using var sessionStop=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var token=sessionStop.Token;
        using var stream=new NetworkStream(socket,true);
        using var transport=AirPlayHapTransport.Accept(stream,link,sender,((IPEndPoint)socket.RemoteEndPoint!).Port);
        using var authentication=new AirPlayHapServer(identity,PairPin,lookup,remember,()=>Interlocked.Increment(ref rejectedPins),review.FairPlay!=null);
        AirPlayFairPlayReceiver? fairPlay=null;byte[]? fairPlayKey=null,fairPlayIv=null;
        AirPlayTiming? clock=null;AirPlayPtpClock? ptp=null;Socket? events=null;Task? clockTask=null,eventTask=null;Offer? offer=null;
        string session=Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        long lastCheck=0;
        try
        {
            while(Allowed())
            {
                if(offer?.Transfer?.IsFaulted==true || offer?.Transfer?.IsCanceled==true || offer?.Stop.IsCancellationRequested==true)
                {
                    string outcome=offer.Transfer?.IsFaulted==true?"failed":"finished";
                    await Finish(offer,outcome).ConfigureAwait(false);offer=null;
                }
                using var readTimeout=offer==null?CancellationTokenSource.CreateLinkedTokenSource(token):
                    CancellationTokenSource.CreateLinkedTokenSource(token,offer.Stop.Token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(authentication.Authenticated?90:25));
                var request=await transport.ReadRequest(readTimeout.Token).ConfigureAwait(false);
                if(Environment.TickCount64-lastCheck>=1000){link.RequireAvailable();lastCheck=Environment.TickCount64;}
                if(!Allowed())return;
                string path=PathOf(request);
                try
                {
                    if(request.Method=="OPTIONS")
                    {
                        await transport.Respond(request,200,token,extra:new()
                        {["Public"]="OPTIONS, GET, POST, PUT, SETUP, RECORD, PAUSE, FLUSH, FLUSHBUFFERED, SETRATEANCHORTIME, SETRATEANCHORTI, SETPEERS, SETPEERSX, TEARDOWN, SET_PARAMETER, GET_PARAMETER"}).ConfigureAwait(false);continue;
                    }
                    if((request.Method is "GET" or "POST") && (path is "/info" or "/server-info"))
                    {
                        await transport.Respond(request,200,token,AirPlayReceiveProtocol.Info(identity,review.Name,review.Transient,View().Offer!=null,mirror:review.DirectMirror,ptp:review.Ptp,fairPlay:review.FairPlay!=null),
                            "application/x-apple-binary-plist").ConfigureAwait(false);continue;
                    }
                    if(path=="/pair-pin-start" && request.Method=="POST")
                    {await transport.Respond(request,PairPin(false)==null?403:200,token).ConfigureAwait(false);continue;}
                    if(path=="/pair-setup" && request.Method=="POST")
                    {await authentication.Setup(transport,request,token).ConfigureAwait(false);continue;}
                    if(path=="/pair-verify" && request.Method=="POST")
                    {await authentication.Verify(transport,request,token).ConfigureAwait(false);continue;}
                    if(!authentication.Authenticated)
                    {await transport.Respond(request,470,token).ConfigureAwait(false);continue;}
                    if(path=="/command"&&request.Method=="POST")
                    {
                        if(request.Header("Content-Type").Split(';')[0].Trim()!="application/x-apple-binary-plist")
                        {await transport.Respond(request,415,token).ConfigureAwait(false);continue;}
                        var metadata=AirPlayMediaRemote.ReadReceiverMetadata(request.Body);
                        if(metadata!=null&&offer!=null)
                        {
                            lock(gate)
                            {
                                if(active==offer)
                                {
                                    if(metadata.Replace||metadata.Artwork!=null)offer.Artwork=metadata.Artwork;
                                    status=status with
                                    {
                                        Title=metadata.Title??(metadata.Replace?offer.View.Title:status.Title),
                                        Artist=metadata.Artist??(metadata.Replace?null:status.Artist),
                                        Album=metadata.Album??(metadata.Replace?null:status.Album),
                                        SourcePositionMs=metadata.PositionMs??(metadata.Replace?null:status.SourcePositionMs),
                                        SourceDurationMs=metadata.DurationMs??(metadata.Replace?null:status.SourceDurationMs),
                                        ArtworkMime=offer.Artwork?.Mime,ArtworkBytes=offer.Artwork?.Bytes.Length??0,
                                        ArtworkSha256=offer.Artwork==null?null:Convert.ToHexStringLower(SHA256.HashData(offer.Artwork.Bytes))
                                    };
                                }
                            }
                        }
                        await transport.Respond(request,200,token).ConfigureAwait(false);continue;
                    }
                    if(path=="/fp-setup"&&request.Method=="POST")
                    {
                        if(review.FairPlay==null||authentication.Temporary||clock!=null||ptp!=null||offer!=null||
                            authentication.Controller==null||lookup(authentication.Controller)==null)
                        {await transport.Respond(request,403,token).ConfigureAwait(false);continue;}
                        if(fairPlay==null)
                        {
                            AirPlayFairPlaySender.ValidateRecord(request.Body,1,16);
                            fairPlay=new(review.FairPlay,token);
                        }
                        byte[] response=await fairPlay.Exchange(request.Body,token).ConfigureAwait(false);
                        try{await transport.Respond(request,200,token,response,"application/octet-stream").ConfigureAwait(false);}
                        finally{CryptographicOperations.ZeroMemory(response);}
                        continue;
                    }
                    if(request.Method=="SETUP")
                    {
                        var root=AirPlayPlist.ReadObject(request.Body);
                        var streams=AirPlayReceiveProtocol.Streams(root);
                        if(streams.Length==0)
                        {
                            string timing=AirPlayReceiveProtocol.Text(root,"timingProtocol");
                            if(clock!=null||ptp!=null||timing is not ("" or "NTP" or "PTP")||timing=="PTP"&&!review.Ptp)
                            {await transport.Respond(request,461,token).ConfigureAwait(false);continue;}
                            if(root.ContainsKey("ekey")||root.ContainsKey("eiv"))
                            {
                                if(fairPlay?.Ready!=true||root.GetValueOrDefault("ekey") is not byte[]{Length:72} wrapped||
                                    root.GetValueOrDefault("eiv") is not byte[]{Length:16} iv||fairPlayKey!=null)
                                {await transport.Respond(request,461,token).ConfigureAwait(false);continue;}
                                byte[] raw=await fairPlay.Unwrap(wrapped,token).ConfigureAwait(false);
                                try{fairPlayKey=authentication.MixFairPlayKey(raw);fairPlayIv=iv.ToArray();}
                                finally{CryptographicOperations.ZeroMemory(raw);CryptographicOperations.ZeroMemory(wrapped);CryptographicOperations.ZeroMemory(iv);}
                                await fairPlay.DisposeAsync().ConfigureAwait(false);fairPlay=null;
                            }
                            var fields=new Dictionary<string,object>();
                            if(timing=="PTP")
                            {
                                try{ptp=new(link,sender);}
                                catch(SocketException)
                                {
                                    Update(old=>old with{Issue="PTP time port 319 or 320 is not available on this adapter."});
                                    await transport.Respond(request,461,token).ConfigureAwait(false);continue;
                                }
                                lock(gate)ptpClock=ptp;clockTask=ptp.Run(token);
                                string address=new IPAddress(link.Address.GetAddressBytes()).ToString();
                                fields["timingPort"]=0;fields["timingPeerInfo"]=new Dictionary<string,object>
                                {["Addresses"]=new object[]{address},["ID"]=address};
                            }
                            else
                            {
                                clock=new(link,sender);clockTask=clock.Run(token);fields["timingPort"]=clock.Port;
                                Update(old=>old with{Clock=new("NTP","active")});
                            }
                            events=Listen(0);eventTask=EventChannel(events,authentication,token);fields["eventPort"]=Port(events);
                            await Reply(transport,request,token,fields,
                                new(){["Session"]=session}).ConfigureAwait(false);continue;
                        }
                        if((clock!=null||ptp!=null) && (offer?.MirrorMux!=null ||
                            offer==null && streams.Any(item=>AirPlayReceiveProtocol.Integer(item,"type")==110 || MirrorAudio(item))))
                        {
                            if(!review.DirectMirror || streams.Any(item=>AirPlayReceiveProtocol.Integer(item,"type")==110 &&
                                item.GetValueOrDefault("shk") is not byte[]{Length:16} && (fairPlayKey==null||item.ContainsKey("shk"))))
                            {
                                Update(old=>old with{Issue="The transmitter does not offer a directly negotiated H.264 mirror key."});
                                await transport.Respond(request,461,token).ConfigureAwait(false);continue;
                            }
                            bool newOffer=offer==null;
                            try
                            {
                                if(newOffer)
                                    offer=await RequestOffer("mirror","AirPlay screen","H.264 · Image and sound",null,token).ConfigureAwait(false);
                                if(offer==null){await transport.Respond(request,403,token).ConfigureAwait(false);continue;}
                                lock(gate)if(active==offer)offer.FairPlay=fairPlayKey!=null;
                                var sink=await offer.Consumer.Task.WaitAsync(TimeSpan.FromSeconds(15),offer.Stop.Token).ConfigureAwait(false);
                                var descriptors=await ConfigureMirror(offer,streams,sink,offer.Stop.Token,fairPlayKey,fairPlayIv).ConfigureAwait(false);
                                if(descriptors==null)
                                {
                                    if(newOffer){await Finish(offer,"failed").ConfigureAwait(false);offer=null;}
                                    await transport.Respond(request,461,token).ConfigureAwait(false);continue;
                                }
                                await Reply(transport,request,token,new(){["streams"]=descriptors},new(){["Session"]=session}).ConfigureAwait(false);
                                Update(old=>old with{State=offer.Mirror!=null?"playing":"preparing"});
                            }
                            finally
                            {
                                foreach(var item in streams)
                                    if(item.GetValueOrDefault("shk") is byte[] streamKey)CryptographicOperations.ZeroMemory(streamKey);
                            }
                            continue;
                        }
                        if(offer!=null || clock==null&&ptp==null || streams.Length!=1 || AirPlayReceiveProtocol.Integer(streams[0],"type") is not (96 or 103))
                        {await transport.Respond(request,461,token).ConfigureAwait(false);continue;}
                        var setup=streams[0];var format=AirPlayReceiveFormat.Parse(setup);
                        bool buffered=AirPlayReceiveProtocol.Integer(setup,"type")==103;
                        bool directAudio=setup.GetValueOrDefault("shk") is byte[]{Length:32};
                        byte[] key=directAudio?(byte[])setup["shk"]!:!buffered&&!setup.ContainsKey("shk")&&fairPlayKey!=null&&fairPlayIv!=null?
                            fairPlayKey.ToArray():throw new FormatException(I18n.Diagnostic("AirPlay audio keys are missing.", "bd918db29b3b"));
                        int control=checked((int)AirPlayReceiveProtocol.Integer(setup,"controlPort"));
                        try
                        {
                            offer=await RequestOffer("audio",buffered?"Gepuffertes AirPlay-Audio":"AirPlay-Audio",format.Name+" · "+format.Rate.ToString(CultureInfo.InvariantCulture)+" Hz",null,token).ConfigureAwait(false);
                            if(offer==null){await transport.Respond(request,403,token).ConfigureAwait(false);continue;}
                            lock(gate)if(active==offer)offer.FairPlay=!directAudio&&fairPlayKey!=null;
                            var sink=await offer.Consumer.Task.WaitAsync(TimeSpan.FromSeconds(15),offer.Stop.Token).ConfigureAwait(false);
                            offer.SampleRate=format.Rate;Dictionary<string,object> descriptor;
                            if(buffered)
                            {
                                var audio=new AirPlayBufferedAudio(link,sender,format,key,sink,Allowed,ptp);offer.BufferedAudio=audio;
                                offer.Transfer=audio.Receive(offer.Stop.Token);
                                descriptor=new(){["type"]=103,["dataPort"]=audio.DataPort,["controlPort"]=audio.ControlPort,
                                    ["streamID"]=1,["audioBufferSize"]=AirPlayBufferedAudio.BufferBytes};
                            }
                            else
                            {
                                var audio=new AirPlayReceiveAudio(link,sender,control,format,key,sink,Allowed,ptp:ptp,iv:directAudio?null:fairPlayIv);offer.Audio=audio;
                                offer.Transfer=audio.Receive(offer.Stop.Token);
                                descriptor=new(){["type"]=96,["dataPort"]=audio.DataPort,["controlPort"]=audio.ControlPort,["streamID"]=1};
                            }
                            CancelAtEnd(offer);
                            await Reply(transport,request,token,new(){["streams"]=new object[]{descriptor}},
                                new(){["Session"]=session}).ConfigureAwait(false);
                        }
                        finally{CryptographicOperations.ZeroMemory(key);}
                        continue;
                    }
                    if(request.Method=="RECORD"&&offer==null&&(clock!=null||ptp!=null))
                    {
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session,["Audio-Latency"]="6615"}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="RECORD" && offer?.Audio is {} audioStream)
                    {
                        var stamp=AirPlayReceiveProtocol.RtpInfo(request.Header("RTP-Info"));audioStream.Flush(stamp.Sequence,stamp.Timestamp);
                        audioStream.Record();Update(old=>old with{State="playing"});
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session,["Audio-Latency"]="6615"}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="RECORD" && (offer?.BufferedAudio!=null||offer?.Mirror!=null))
                    {
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session,["Audio-Latency"]="6615"}).ConfigureAwait(false);continue;
                    }
                    if(request.Method is "SETPEERS" or "SETPEERSX" && ptp!=null)
                    {
                        if(request.Body.Length>0&&AirPlayPlist.ReadValue(request.Body) is not (object?[] or Dictionary<string,object?>))
                            throw new FormatException(I18n.Diagnostic("Invalid AirPlay timer locations.", "1d352622d763"));
                        // The peer list is informative; this session already
                        // selected one private sender and clock source.
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session}).ConfigureAwait(false);continue;
                    }
                    if(request.Method is "SETRATEANCHORTIME" or "SETRATEANCHORTI" && offer?.BufferedAudio is {} bufferPlayer)
                    {
                        var anchor=AirPlayPlist.ReadObject(request.Body);double rate=AirPlayReceiveProtocol.Number(anchor,"rate");
                        long stamp=AirPlayReceiveProtocol.Integer(anchor,"rtpTime",-1);
                        if(rate is not (0 or 1)||rate==1&&(stamp is <0 or >uint.MaxValue))throw new FormatException(I18n.Diagnostic("Invalid AirPlay time anchor.", "eea4eea7f69f"));
                        AirPlayPtpAnchor? precise=null;
                        if(ptp!=null&&rate==1)
                        {
                            ulong clockId=AirPlayReceiveProtocol.Unsigned(anchor,"networkTimeTimelineID"),
                                seconds=AirPlayReceiveProtocol.Unsigned(anchor,"networkTimeSecs"),fraction=AirPlayReceiveProtocol.Unsigned(anchor,"networkTimeFrac");
                            UInt128 nanos=(UInt128)seconds*1000000000+(((UInt128)fraction*1000000000)>>64);
                            if(nanos>(UInt128)long.MaxValue||clockId==0)throw new FormatException(I18n.Diagnostic("Invalid AirPlay PTP anchor.", "1dc7d336aff4"));
                            precise=new(clockId,(uint)stamp,(long)nanos);
                        }
                        bufferPlayer.Anchor(rate==1,stamp is >=0 and <=uint.MaxValue?(uint)stamp:null,precise);
                        Command(offer,rate==1?"play":"pause");Update(old=>old with{State=rate==1?"playing":"paused",Paused=rate==0});
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="PAUSE" && offer?.BufferedAudio is {} pausing)
                    {
                        pausing.Anchor(false,null);Command(offer,"pause");Update(old=>old with{State="paused",Paused=true});
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="FLUSHBUFFERED" && offer?.BufferedAudio is {} bufferFlush)
                    {
                        var info=AirPlayPlist.ReadObject(request.Body);long until=AirPlayReceiveProtocol.Integer(info,"flushUntilSeq",-1);
                        long time=AirPlayReceiveProtocol.Integer(info,"flushUntilTS",-1);
                        if(until is <0 or >0xffffff||time>uint.MaxValue)throw new FormatException(I18n.Diagnostic("Invalid AirPlay buffer area.", "6b12de63907d"));
                        bufferFlush.Flush((uint)until,time>=0?(uint)time:null);
                        Command(offer,"pause");Update(old=>old with{State="preparing",Paused=true});
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="RECORD" && (clock!=null||ptp!=null) && offer==null)
                    {
                        // The URL/video sender establishes its control and
                        // clock session before submitting the media offer.
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="FLUSH" && offer?.Audio is {} flushed)
                    {
                        var stamp=AirPlayReceiveProtocol.RtpInfo(request.Header("RTP-Info"));flushed.Flush(stamp.Sequence,stamp.Timestamp);
                        await transport.Respond(request,200,token,extra:new(){["Session"]=session}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="POST" && path=="/play")
                    {
                        if(offer!=null){await transport.Respond(request,455,token).ConfigureAwait(false);continue;}
                        var play=AirPlayReceiveProtocol.Play(request,link,sender);
                        string display=Uri.UnescapeDataString(play.Uri.AbsolutePath.Split('/').Last());
                        offer=await RequestOffer("media",display.Length==0?"AirPlay-Medium":display,play.Uri.Scheme.ToUpperInvariant(),null,token).ConfigureAwait(false);
                        if(offer==null){await transport.Respond(request,403,token).ConfigureAwait(false);continue;}
                        var consumer=await offer.Consumer.Task.WaitAsync(TimeSpan.FromSeconds(15),offer.Stop.Token).ConfigureAwait(false);
                        if(play.Start>0)Command(offer,"seek",(long)(play.Start*1000));
                        offer.Transfer=LocalPeerMedia.Play(link,sender,play.Uri,consumer,Allowed,offer.Stop.Token);
                        CancelAtEnd(offer);
                        Update(old=>old with{State="playing"});
                        await transport.Respond(request,200,token).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="PUT" && path=="/photo")
                    {
                        bool jpeg=request.Body.AsSpan().StartsWith(new byte[]{0xff,0xd8,0xff});
                        bool png=request.Body.AsSpan().StartsWith(new byte[]{0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a});
                        if(offer!=null || !jpeg && !png){await transport.Respond(request,415,token).ConfigureAwait(false);continue;}
                        offer=await RequestOffer("photo","AirPlay photo",jpeg?"JPEG":"PNG",request.Body.LongLength,token).ConfigureAwait(false);
                        if(offer==null){await transport.Respond(request,403,token).ConfigureAwait(false);continue;}
                        lock(gate){offer.Photo=request.Body;offer.View=offer.View with{State="photo"};status=status with{State="photo",Bytes=request.Body.LongLength};}
                        await transport.Respond(request,200,token).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="POST" && path=="/rate" && offer!=null)
                    {
                        double rate=Argument(request.Target,"value");
                        if(rate is not (0 or 1))throw new FormatException(I18n.Diagnostic("Only pause and normal playback are available.", "b0596c034a6f"));
                        Command(offer,rate==0?"pause":"play");await transport.Respond(request,200,token).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="POST" && path=="/scrub" && offer?.View.Kind=="media")
                    {
                        double at=Argument(request.Target,"position");if(at<0 || at>604800)throw new FormatException(I18n.Diagnostic("Invalid reproduction position.", "8a6aa1c29374"));
                        Command(offer,"seek",(long)(at*1000));await transport.Respond(request,200,token).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="GET" && path=="/scrub")
                    {
                        var view=View();byte[] body=Encoding.ASCII.GetBytes(FormattableString.Invariant(
                            $"duration: {view.DurationMs/1000d:F6}\r\nposition: {view.PositionMs/1000d:F6}\r\n"));
                        await transport.Respond(request,200,token,body,"text/parameters").ConfigureAwait(false);continue;
                    }
                    if(request.Method=="GET" && path=="/playback-info")
                    {
                        var view=View();bool ready=view.State=="playing";
                        await Reply(transport,request,token,new(){["duration"]=view.DurationMs/1000d,["position"]=view.PositionMs/1000d,
                            ["rate"]=ready && !view.Paused?1d:0d,["readyToPlay"]=ready,["playbackBufferEmpty"]=!ready,
                            ["playbackBufferFull"]=false,["playbackLikelyToKeepUp"]=ready}).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="SET_PARAMETER" && offer!=null)
                    {
                        string type=request.Header("Content-Type").Split(';')[0].Trim();
                        if(type=="text/parameters")
                        {
                            var fields=AirPlayReceiveProtocol.Parameters(request.Body);
                            if(fields.TryGetValue("volume",out string? volume) && double.TryParse(volume,NumberStyles.Float,CultureInfo.InvariantCulture,out double db) &&
                                double.IsFinite(db) && db is >=-144 and <=0)
                                Command(offer,"volume",(long)Math.Round(100*Math.Pow(10,db/20)));
                            if(fields.TryGetValue("progress",out string? progress)&&AirPlayReceiveProtocol.Progress(progress,offer.SampleRate) is {} sourceProgress)
                                lock(gate)if(active==offer)status=status with{SourcePositionMs=sourceProgress.Position,SourceDurationMs=sourceProgress.Duration};
                        }
                        else if(type=="application/x-dmap-tagged")
                        {
                            var metadata=AirPlayReceiveProtocol.Metadata(request.Body);
                            lock(gate)if(active==offer)status=status with{Title=metadata.Title,Artist=metadata.Artist,Album=metadata.Album};
                        }
                        else if(type.StartsWith("image/",StringComparison.Ordinal))
                        {
                            var artwork=AirPlayReceiveProtocol.Artwork(request.Body,type);
                            if(artwork==null){await transport.Respond(request,415,token).ConfigureAwait(false);continue;}
                            lock(gate)if(active==offer)
                            {
                                offer.Artwork=artwork;status=status with{ArtworkMime=artwork.Mime,ArtworkBytes=artwork.Bytes.Length,ArtworkSha256=Convert.ToHexStringLower(SHA256.HashData(artwork.Bytes))};
                            }
                        }
                        await transport.Respond(request,200,token).ConfigureAwait(false);continue;
                    }
                    if(request.Method=="GET_PARAMETER")
                    {
                        var view=View();double db=view.Volume<=0?-144:Math.Max(-144,20*Math.Log10(view.Volume/100d));
                        byte[] body=Encoding.ASCII.GetBytes(FormattableString.Invariant($"volume: {db:F3}\r\n"));
                        await transport.Respond(request,200,token,body,"text/parameters").ConfigureAwait(false);continue;
                    }
                    if(request.Method=="TEARDOWN" || request.Method=="POST" && path=="/stop")
                    {
                        if(offer!=null){await Finish(offer,"finished").ConfigureAwait(false);offer=null;}
                        await transport.Respond(request,200,token).ConfigureAwait(false);
                        if(request.Method=="TEARDOWN")return;continue;
                    }
                    if(request.Method=="POST" && path=="/feedback")
                    {
                        if(offer?.Audio!=null||offer?.BufferedAudio!=null||offer?.Mirror!=null)
                        {
                            var activeStreams=new List<Dictionary<string,object>>();
                            if(offer.Mirror!=null)activeStreams.Add(new(){["type"]=110,["streamID"]=1});
                            if(offer.Audio!=null)activeStreams.Add(new(){["type"]=96,["streamID"]=offer.MirrorMux==null?1:2});
                            if(offer.BufferedAudio!=null)activeStreams.Add(new(){["type"]=103,["streamID"]=1});
                            await Reply(transport,request,token,new(){["streams"]=activeStreams.ToArray()}).ConfigureAwait(false);
                        }
                        else await transport.Respond(request,200,token).ConfigureAwait(false);
                        continue;
                    }
                    await transport.Respond(request,501,token).ConfigureAwait(false);
                }
                catch(Exception error)when(error is FormatException or OverflowException)
                {await transport.Respond(request,400,token).ConfigureAwait(false);}
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or TimeoutException or CryptographicException or ObjectDisposedException)
        {
            if(offer!=null && !offer.Stop.IsCancellationRequested && Allowed())
                Update(old=>old with{Issue="The AirPlay channel has suspended the session."});
        }
        finally
        {
            await sessionStop.CancelAsync().ConfigureAwait(false);
            if(fairPlay!=null)
                try{await fairPlay.DisposeAsync().ConfigureAwait(false);}catch(Exception error)when(error is not OutOfMemoryException){}
            if(fairPlayKey!=null)CryptographicOperations.ZeroMemory(fairPlayKey);
            if(fairPlayIv!=null)CryptographicOperations.ZeroMemory(fairPlayIv);
            if(offer!=null)await Finish(offer,offer.Transfer?.IsFaulted==true?"failed":"finished").ConfigureAwait(false);
            events?.Dispose();clock?.Dispose();ptp?.Dispose();
            lock(gate){if(ReferenceEquals(ptpClock,ptp)){status=status with{Clock=ptp?.Status()??status.Clock};ptpClock=null;}}
            await Task.WhenAll(eventTask??Task.CompletedTask,clockTask??Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        await stop.CancelAsync().ConfigureAwait(false);listener.Dispose();
        if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }
}
