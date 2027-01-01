using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using static MultiTunnelDL.Core.DlnaReceiverDocuments;

namespace MultiTunnelDL.Core;

public sealed record DlnaReceiveRequest(string Adapter,string Controller,string? MediaServer=null,string? AdapterId=null,
    string Name="MultiTunnelDL",int Port=0,int MediaPort=0,int Minutes=30,bool Discovery=true,string? Revision=null,bool Confirm=false);
public sealed record DlnaReceiveReview(string Revision,string Adapter,string AdapterId,string Controller,string MediaServer,
    string Name,int Port,int MediaPort,int Minutes,bool Discovery);
public sealed record DlnaMediaOffer(string Id,string Revision,string Title,string Address,string Mime,long DurationMs,DateTimeOffset Deadline,
    bool Photo=false,bool Approved=false);
public sealed record DlnaReceiveApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record DlnaReceiveControl(string Id,string Action,long? Value=null,bool Confirm=false);
public sealed record DlnaReceiveStop(string Id,bool Confirm=false);
public sealed record DlnaReceiveStatus(string? Id=null,string State="idle",string? Description=null,string? Controller=null,
    string? MediaServer=null,DateTimeOffset? Until=null,string Discovery="off",DlnaMediaOffer? Current=null,DlnaMediaOffer? Next=null,
    string? Playback=null,long PositionMs=0,long DurationMs=0,int Volume=100,bool Muted=false,bool Seekable=false,
    bool PlayRequested=false,string? Issue=null,int Requests=0,bool PreviousAvailable=false);

internal sealed class DlnaReceive:IAsyncDisposable
{
    private sealed record Media(Uri Address,string Metadata,DlnaMediaOffer Offer);
    private sealed class Playback(Media media,CancellationToken owner)
    {
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal readonly Media Media=media;
        internal readonly CancellationTokenSource Stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        internal bool Attached,Closed,WorkFinished;
    }
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly IPAddress controller,mediaServer;
    private readonly DlnaReceiveReview review;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource stop;
    private readonly Socket listener;
    private readonly LocalUpnpEvents events;
    private readonly Task service,discovery,notify,guard;
    private readonly string uuid="uuid:"+Guid.NewGuid().ToString("D"),root="/renderer/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12))+"/";
    private readonly string authority,description;
    private readonly DateTimeOffset until;
    private readonly Queue<MediaReceiverCommand> commands=new();
    private Media? current,next,previous;
    private Playback? playback;
    private bool requested,paused,muted,seekable,disposed;
    private int volume=100,requests;
    private long position,duration,transportRevision,renderRevision;
    private string discoveryState="off";
    private string? issue;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!disposed && !stop.IsCancellationRequested && !service.IsCompleted;
    internal DlnaReceive(DlnaReceiveReview review,LocalLink link,IPAddress controller,IPAddress mediaServer,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Private DLNA media receiver");
        this.review=review;this.link=link;this.controller=controller;this.mediaServer=mediaServer;this.allowed=allowed;
        until=DateTimeOffset.UtcNow.AddMinutes(review.Minutes);stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        try{listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);}
        catch{stop.Dispose();throw;}
        try
        {
            listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(link.Address,review.Port));listener.Listen(8);
            authority=new UriBuilder("http",link.Address.ToString(),((IPEndPoint)listener.LocalEndPoint!).Port).Uri.Authority;
            description="http://"+authority+root+"device.xml";
            events=new(link,controller,Allowed,EventSnapshot,stop.Token);
            service=Serve();guard=Guard();notify=events.Work();
            discovery=review.Discovery?LocalUpnpDiscovery.Respond(link,controller,uuid,description,[DeviceType,..DeviceServices],Allowed,
                value=>{lock(gate)discoveryState=value;},stop.Token):Task.CompletedTask;
        }
        catch{listener.Dispose();stop.Dispose();throw;}
    }
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    private string StateLocked()
    {
        if(disposed || stop.IsCancellationRequested)return "closed";
        if(current==null)return "idle";
        if(!current.Offer.Approved)return "approval";
        if(playback==null)return "stopped";
        if(!playback.Attached)return "ready";
        return paused?"paused":"playing";
    }
    internal DlnaReceiveStatus View()
    {
        lock(gate)
        {
            ExpireLocked();
            return new(Id,StateLocked(),description,controller.ToString(),mediaServer.ToString(),until,discoveryState,current?.Offer,next?.Offer,
                playback?.Id,position,duration,volume,muted,seekable,requested,issue,requests,previous!=null);
        }
    }
    private void ExpireLocked()
    {
        var now=DateTimeOffset.UtcNow;
        if(current is {Offer.Approved:false} media && media.Offer.Deadline<=now)
        {current=null;requested=false;duration=0;position=0;issue="The DLNA offer has expired.";transportRevision++;}
        if(next is {Offer.Approved:false} pending && pending.Offer.Deadline<=now){next=null;transportRevision++;}
    }
    private async Task Guard()
    {
        try
        {
            while(Allowed() && link.Available())
            {
                lock(gate)ExpireLocked();
                await Task.Delay(700,stop.Token).ConfigureAwait(false);
            }
            if(!stop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
    }
    private static (string Title,string Mime,long Duration) ReadMetadata(string metadata,Uri address)
    {
        string title=TvLibrary.Title(Uri.UnescapeDataString(address.AbsolutePath.Split('/').Last()),160);
        string mime="";long duration=0;
        try
        {
            if(metadata.Length>0 && metadata.Length<=32768)
            {
                using var input=new StringReader(metadata);using var reader=XmlReader.Create(input,
                    new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32768});
                var xml=XDocument.Load(reader);var item=xml.Descendants().FirstOrDefault(element=>element.Name.LocalName=="item");
                if(item!=null)
                {
                    string label=TvLibrary.Title(item.Elements().FirstOrDefault(element=>element.Name==XName.Get("title","http://purl.org/dc/elements/1.1/"))?.Value,160);
                    if(label.Length>0)title=label;
                    var resource=item.Elements().FirstOrDefault(element=>element.Name.LocalName=="res" && element.Value==address.AbsoluteUri);
                    if(resource!=null)
                    {
                        string[] protocol=((string?)resource.Attribute("protocolInfo")??"").Split(':',4);
                        if(protocol.Length==4 && protocol[0]=="http-get" && protocol[2].Length<100 && !protocol[2].Any(char.IsControl))mime=protocol[2];
                        try{if((string?)resource.Attribute("duration") is {} time)duration=ParseTime(time);}
                        catch(FaultException){}
                    }
                }
            }
        }
        catch(XmlException){}
        if(mime.Length==0)
        {
            string extension=Path.GetExtension(address.AbsolutePath).ToLowerInvariant();
            mime=extension switch{".jpg" or ".jpeg"=>"image/jpeg",".png"=>"image/png",".m3u8"=>"application/vnd.apple.mpegurl",
                ".mpd"=>"application/dash+xml",_=>LocalSendProtocol.FileType(address.AbsolutePath)};
        }
        return (title.Length==0?"DLNA-Medium":title,mime,duration);
    }
    private Media NewMedia(string value,string metadata)
    {
        if(metadata.Length>32768)throw new FaultException(402,"Invalid Args");
        Uri address;
        try{address=LocalPeerMedia.Address(link,mediaServer,value);}
        catch(FormatException){throw new FaultException(716,"Resource not found");}
        if(review.MediaPort!=0 && address.Port!=review.MediaPort)throw new FaultException(716,"Resource not found");
        var info=ReadMetadata(metadata,address);
        if(info.Mime.StartsWith("image/",StringComparison.OrdinalIgnoreCase) && info.Mime is not ("image/jpeg" or "image/png"))
            throw new FaultException(714,"Illegal MIME-type");
        var offer=new DlnaMediaOffer(Guid.NewGuid().ToString("N"),Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            info.Title,address.GetLeftPart(UriPartial.Path),info.Mime,info.Duration,DateTimeOffset.UtcNow.AddSeconds(90),
            info.Mime is "image/jpeg" or "image/png");
        return new(address,metadata,offer);
    }
    private void ClosePlaybackLocked()
    {
        if(playback is {} old)
        {
            playback=null;old.Closed=true;
            try{old.Stop.Cancel();}catch(ObjectDisposedException){}
            if(!old.Attached || old.WorkFinished)old.Stop.Dispose();
        }
        commands.Clear();paused=false;seekable=false;
    }
    private void SetCurrentLocked(Media? media)
    {
        if(current is {Offer.Approved:true})previous=current;
        ClosePlaybackLocked();current=media;requested=false;position=0;duration=media?.Offer.DurationMs??0;issue=null;transportRevision++;
    }
    private void StartLocked()
    {
        if(current==null)throw new FaultException(702,"No contents");
        requested=true;
        if(!current.Offer.Approved){transportRevision++;return;}
        if(playback!=null)
        {
            if(paused){AddCommandLocked("play");paused=false;transportRevision++;}
            return;
        }
        playback=new(current,stop.Token);position=0;duration=current.Offer.DurationMs;paused=false;issue=null;transportRevision++;
        AddCommandLocked("volume",volume);AddCommandLocked("mute",muted?1:0);
    }
    private void MoveLocked(bool following)
    {
        var target=following?next:previous;
        if(target==null)throw new FaultException(711,"Illegal seek target");
        if(following)next=null;else{next=current;previous=null;}
        SetCurrentLocked(target);StartLocked();
    }
    private void AddCommandLocked(string action,long value=0)
    {
        if(playback==null || playback.Media.Offer.Photo)return;
        // Keep the latest instruction of each type when a remote controller
        // sends rapid slider updates before the desktop next pumps the player.
        if(action is "seek" or "volume" or "mute")
        {
            var retained=commands.Where(command=>command.Action!=action).ToArray();commands.Clear();
            foreach(var command in retained)commands.Enqueue(command);
        }
        if(commands.Count>=32)throw new FaultException(501,"Action Failed");
        commands.Enqueue(new(action,value));
    }
    internal bool Approve(DlnaReceiveApproval approval)
    {
        if(!approval.Confirm || approval.Id!=Id || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm the exact DLNA media offer.", "375eb39a33dd"));
        lock(gate)
        {
            ExpireLocked();bool isNext=next?.Offer.Id==approval.Offer;
            var media=isNext?next:current;
            if(media?.Offer.Id!=approval.Offer || media.Offer.Revision!=approval.Revision || media.Offer.Approved)return false;
            if(!approval.Accept)
            {
                if(isNext)next=null;else{SetCurrentLocked(null);issue="The media offer was rejected.";}
                transportRevision++;return true;
            }
            var confirmed=media with{Offer=media.Offer with{Approved=true}};
            if(isNext)next=confirmed;
            else{current=confirmed;if(requested)StartLocked();}
            transportRevision++;return true;
        }
    }
    private Playback TakePlayback(string id,bool photo)
    {
        if(!Allowed())throw new IOException(I18n.Diagnostic("DLNA reception was revoked.", "2b783f867de3"));
        lock(gate)
        {
            if(playback is not {} selected || selected.Id!=id || selected.Attached || selected.Media.Offer.Photo!=photo)
                throw new IOException(I18n.Diagnostic("The confirmed DLNA medium is no longer available.", "7f957f7cca80"));
            selected.Attached=true;transportRevision++;return selected;
        }
    }
    private void ReleasePlayback(Playback selected,string? error)
    {
        lock(gate)
        {
            selected.WorkFinished=true;
            if(selected.Closed)selected.Stop.Dispose();
            else if(error!=null && playback==selected)
            {
                selected.Closed=true;playback=null;selected.Stop.Dispose();requested=false;paused=false;seekable=false;issue=error;transportRevision++;
            }
            // Otherwise the decoder may still be draining buffered data.
            // The desktop reports its EOF/close after rendering is complete.
        }
    }
    internal async Task Attach(string id,BroadcastSink sink,CancellationToken owner)
    {
        var selected=TakePlayback(id,false);string? error=null;
        try
        {
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(owner,selected.Stop.Token);
            await LocalPeerMedia.Play(link,mediaServer,selected.Media.Address,sink,Allowed,operation.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(owner.IsCancellationRequested || selected.Stop.IsCancellationRequested){}
        catch(Exception e)when(e is not OutOfMemoryException){error="The confirmed DLNA medium could not be played.";throw;}
        finally{ReleasePlayback(selected,error);}
    }
    internal async Task<byte[]> Photo(string id,CancellationToken owner)
    {
        var selected=TakePlayback(id,true);string? error=null;
        try
        {
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(owner,selected.Stop.Token);
            return await LocalPeerMedia.ReadPhoto(link,mediaServer,selected.Media.Address,Allowed,operation.Token).ConfigureAwait(false);
        }
        catch(Exception e)when(e is not OutOfMemoryException){error="The confirmed DLNA photo could not be displayed.";throw;}
        finally{ReleasePlayback(selected,error);}
    }
    internal MediaReceiverCommand[] Commands(string id)
    {
        lock(gate)
        {
            if(playback?.Id!=id)return [];
            var result=commands.ToArray();commands.Clear();return result;
        }
    }
    internal void Report(string id,MediaReceiverFeedback report)
    {
        lock(gate)
        {
            if(playback?.Id!=id)return;
            position=Math.Max(0,report.PositionMs);duration=Math.Max(duration,report.DurationMs);seekable=report.Seekable;
            if(paused!=report.Paused){paused=report.Paused;transportRevision++;}
            if(volume!=report.Volume || muted!=report.Muted){volume=report.Volume;muted=report.Muted;renderRevision++;}
        }
    }
    internal bool Close(string id,bool ended)
    {
        lock(gate)
        {
            if(playback?.Id!=id)return false;
            ClosePlaybackLocked();requested=false;position=0;transportRevision++;
            if(ended && next is {Offer.Approved:true})MoveLocked(true);
            return true;
        }
    }
    internal string? LocalApprovedUrl(string offer)
    {
        lock(gate)return current is {Offer.Approved:true} selected && selected.Offer.Id==offer?selected.Address.AbsoluteUri:null;
    }
    private static int Decibels(int value)=>value==0?-32768:Math.Clamp((int)Math.Round(20*Math.Log10(value/100d)*256),-32768,0);
    private void VolumeLocked(int value)
    {
        if(value is <0 or >100)throw new FaultException(402,"Invalid Args");
        volume=value;renderRevision++;AddCommandLocked("volume",value);
    }
    private void MuteLocked(bool value){muted=value;renderRevision++;AddCommandLocked("mute",value?1:0);}
    private string TransportStateLocked()=>current==null?"NO_MEDIA_PRESENT":
        playback==null?requested?"TRANSITIONING":"STOPPED":!playback.Attached?"TRANSITIONING":paused?"PAUSED_PLAYBACK":"PLAYING";
    private string TransportActionsLocked()
    {
        if(current==null)return "";
        var actions=new List<string>{"Play","Stop"};
        if(playback?.Attached==true && !current.Offer.Photo)actions.Add("Pause");
        if(seekable)actions.Add("Seek");if(next!=null)actions.Add("Next");if(previous!=null)actions.Add("Previous");
        return string.Join(',',actions);
    }
    private (long Revision,string Body) EventSnapshot(string type)
    {
        lock(gate)
        {
            if(type==ConnectionType)return (0,Event(type,new()));
            if(type==RenderingType)return (renderRevision,Event(type,new()
            {
                ["Volume"]=volume.ToString(CultureInfo.InvariantCulture),["Mute"]=muted?"1":"0",["VolumeDB"]=Decibels(volume).ToString(CultureInfo.InvariantCulture)
            }));
            return (transportRevision,Event(type,new()
            {
                ["TransportState"]=TransportStateLocked(),["TransportStatus"]=issue==null?"OK":"ERROR_OCCURRED",
                ["TransportPlaySpeed"]="1",["CurrentTransportActions"]=TransportActionsLocked(),
                ["CurrentTrack"]=current==null?"0":"1",["NumberOfTracks"]=current==null?"0":"1",
                ["AVTransportURI"]=current?.Address.AbsoluteUri??"",["CurrentTrackURI"]=current?.Address.AbsoluteUri??"",
                ["NextAVTransportURI"]=next?.Address.AbsoluteUri??"",["CurrentTrackDuration"]=Time(duration)
            }));
        }
    }
    internal bool Control(DlnaReceiveControl request)
    {
        if(!request.Confirm || request.Id!=Id || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm the exact DLNA reception action.", "b42bbff2aee2"));
        lock(gate)
        {
            ExpireLocked();
            switch(request.Action)
            {
                case "play":StartLocked();break;
                case "pause":if(playback==null)throw new FaultException(701,"Transition not available");AddCommandLocked("pause");paused=true;transportRevision++;break;
                case "stop":ClosePlaybackLocked();requested=false;position=0;transportRevision++;break;
                case "seek":
                    if(!seekable || request.Value is not long at || at<0 || at>duration)throw new FaultException(711,"Illegal seek target");
                    AddCommandLocked("seek",at);position=at;transportRevision++;break;
                case "next":MoveLocked(true);break;
                case "previous":MoveLocked(false);break;
                case "volume":if(request.Value is not long level || level is <0 or >100)throw new FaultException(402,"Invalid Args");VolumeLocked((int)level);break;
                case "mute":if(request.Value is not (0 or 1))throw new FaultException(402,"Invalid Args");MuteLocked(request.Value==1);break;
                default:throw new FormatException(I18n.Diagnostic("Unknown DLNA reception action.", "b7a426296837"));
            }
            return true;
        }
    }
    private string Perform(Call call)
    {
        var args=call.Arguments;
        string Arg(string name)=>args.GetValueOrDefault(name)??"";
        string Result(params (string Name,string Value)[] fields)=>Reply(call,fields);
        lock(gate)
        {
            ExpireLocked();
            if(call.Service==ConnectionType)
            {
                if(call.Action=="GetProtocolInfo")return Result(("Source",""),("Sink",SinkProtocols));
                if(call.Action=="GetCurrentConnectionIDs")return Result(("ConnectionIDs","0"));
                if(Arg("ConnectionID")!="0")throw new FaultException(706,"Invalid Connection Reference");
                return Result(("RcsID","0"),("AVTransportID","0"),("ProtocolInfo",current==null?"":DlnaLibraryDocuments.ProtocolInfo(current.Offer.Mime)),
                    ("PeerConnectionManager",""),("PeerConnectionID","-1"),("Direction","Input"),("Status","OK"));
            }
            if(call.Service==RenderingType)
            {
                switch(call.Action)
                {
                    case "GetVolume":return Result(("CurrentVolume",volume.ToString(CultureInfo.InvariantCulture)));
                    case "GetMute":return Result(("CurrentMute",muted?"1":"0"));
                    case "GetVolumeDB":return Result(("CurrentVolume",Decibels(volume).ToString(CultureInfo.InvariantCulture)));
                    case "GetVolumeDBRange":return Result(("MinValue","-32768"),("MaxValue","0"));
                    case "SetMute":
                        if(Arg("DesiredMute") is not ("0" or "1" or "true" or "false"))throw new FaultException(402,"Invalid Args");
                        MuteLocked(Arg("DesiredMute") is "1" or "true");return Result();
                    case "SetVolume":
                        if(!int.TryParse(Arg("DesiredVolume"),NumberStyles.None,CultureInfo.InvariantCulture,out int level))throw new FaultException(402,"Invalid Args");
                        VolumeLocked(level);return Result();
                    case "SetVolumeDB":
                        if(!int.TryParse(Arg("DesiredVolume"),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int db) || db is <-32768 or >0)
                            throw new FaultException(402,"Invalid Args");
                        VolumeLocked(db==-32768?0:(int)Math.Round(100*Math.Pow(10,db/(20d*256))));return Result();
                }
            }
            switch(call.Action)
            {
                case "SetAVTransportURI":
                case "SetNextAVTransportURI":
                    bool following=call.Action=="SetNextAVTransportURI";
                    string uri=Arg(following?"NextURI":"CurrentURI"),metadata=Arg(following?"NextURIMetaData":"CurrentURIMetaData");
                    var media=uri.Length==0?null:NewMedia(uri,metadata);
                    var old=following?next:current;
                    if(media!=null && old?.Address==media.Address && old.Metadata==media.Metadata && old.Offer.Approved)media=old;
                    if(following){next=media;transportRevision++;}
                    else SetCurrentLocked(media);
                    return Result();
                case "GetMediaInfo":
                    return Result(("NrTracks",current==null?"0":"1"),("MediaDuration",Time(duration)),
                        ("CurrentURI",current?.Address.AbsoluteUri??""),("CurrentURIMetaData",current?.Metadata??""),
                        ("NextURI",next?.Address.AbsoluteUri??""),("NextURIMetaData",next?.Metadata??""),
                        ("PlayMedium",current==null?"NONE":"NETWORK"),("RecordMedium","NOT_IMPLEMENTED"),("WriteStatus","NOT_IMPLEMENTED"));
                case "GetTransportInfo":return Result(("CurrentTransportState",TransportStateLocked()),
                    ("CurrentTransportStatus",issue==null?"OK":"ERROR_OCCURRED"),("CurrentSpeed","1"));
                case "GetPositionInfo":return Result(("Track",current==null?"0":"1"),("TrackDuration",Time(duration)),
                    ("TrackMetaData",current?.Metadata??""),("TrackURI",current?.Address.AbsoluteUri??""),("RelTime",Time(position)),
                    ("AbsTime",Time(position)),("RelCount","2147483647"),("AbsCount","2147483647"));
                case "GetDeviceCapabilities":return Result(("PlayMedia","NETWORK"),("RecMedia","NOT_IMPLEMENTED"),("RecQualityModes","NOT_IMPLEMENTED"));
                case "GetTransportSettings":return Result(("PlayMode","NORMAL"),("RecQualityMode","NOT_IMPLEMENTED"));
                case "GetCurrentTransportActions":return Result(("Actions",TransportActionsLocked()));
                case "Play":if(Arg("Speed")!="1")throw new FaultException(717,"Play speed not supported");StartLocked();return Result();
                case "Pause":
                    if(playback==null || current?.Offer.Photo==true)throw new FaultException(701,"Transition not available");
                    AddCommandLocked("pause");paused=true;transportRevision++;return Result();
                case "Stop":ClosePlaybackLocked();requested=false;position=0;transportRevision++;return Result();
                case "Seek":
                    if(Arg("Unit")=="TRACK_NR" && Arg("Target")=="1"){StartLocked();return Result();}
                    if(Arg("Unit") is not ("REL_TIME" or "ABS_TIME") || !seekable)throw new FaultException(710,"Seek mode not supported");
                    long at=ParseTime(Arg("Target"));if(at>duration)throw new FaultException(711,"Illegal seek target");
                    AddCommandLocked("seek",at);position=at;transportRevision++;return Result();
                case "Next":MoveLocked(true);return Result();
                case "Previous":MoveLocked(false);return Result();
                case "SetPlayMode":if(Arg("NewPlayMode")!="NORMAL")throw new FaultException(712,"Play mode not supported");return Result();
                default:throw new FaultException(401,"Invalid Action");
            }
        }
    }
    private async Task Serve()
    {
        var token=stop.Token;var clients=new List<Task>();
        try
        {
            while(Allowed())
            {
                var socket=await listener.AcceptAsync(token).ConfigureAwait(false);
                clients.RemoveAll(task=>task.IsCompleted);
                if(clients.Count>=8 || socket.RemoteEndPoint is not IPEndPoint peer || !link.IsPeer(peer.Address,controller))
                {socket.Dispose();continue;}
                clients.Add(Handle(socket,token));
            }
        }
        catch(Exception error)when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);listener.Dispose();
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate){ClosePlaybackLocked();discoveryState="off";}
        }
    }
    private async Task Handle(Socket socket,CancellationToken owner)
    {
        using var stream=new NetworkStream(socket,true);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(owner);deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token=deadline.Token;var http=new AirDropHttp(stream,Allowed);
        try
        {
            var head=await http.ReadHead(token).ConfigureAwait(false);var start=head.Start.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(start.Length!=3 || start[0] is not ("GET" or "HEAD" or "POST" or "SUBSCRIBE" or "UNSUBSCRIBE") ||
                start[2] is not ("HTTP/1.0" or "HTTP/1.1") || !start[1].StartsWith(root,StringComparison.Ordinal) ||
                (head.Header("Host") is {} host?!host.Equals(authority,StringComparison.OrdinalIgnoreCase):start[2]=="HTTP/1.1") ||
                start[0]!="POST" && (head.Chunked || head.Length>0))
            {await Respond(http,stream,400,"",false,token).ConfigureAwait(false);return;}
            Interlocked.Increment(ref requests);string path=start[1][root.Length..];bool isHead=start[0]=="HEAD";
            if(start[0] is "GET" or "HEAD")
            {
                string? xml=path=="device.xml"?Description(uuid,review.Name,root):
                    path.EndsWith(".xml",StringComparison.Ordinal) && FromShort(path[..^4]) is {} type?Scpd(type):null;
                await Respond(http,stream,xml==null?404:200,xml??"",isHead,token).ConfigureAwait(false);return;
            }
            var parts=path.Split('/');string? serviceType=parts.Length==2?FromShort(parts[0]):null;
            if(serviceType==null){await Respond(http,stream,404,"",false,token).ConfigureAwait(false);return;}
            if((start[0] is "SUBSCRIBE" or "UNSUBSCRIBE") && parts[1]=="event")
            {
                var subscription=events.Subscribe(start[0],serviceType,head.Fields);
                Dictionary<string,string>? extra=subscription.Id==null?null:new(){["SID"]=subscription.Id,["TIMEOUT"]="Second-"+subscription.Seconds};
                await Respond(http,stream,subscription.Code,"",false,token,extra).ConfigureAwait(false);
                if(subscription.Initial)events.Activate(subscription.Id!);return;
            }
            if(start[0]!="POST" || parts[1]!="control"){await Respond(http,stream,404,"",false,token).ConfigureAwait(false);return;}
            if(head.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                await http.WriteHead("HTTP/1.1 100 Continue",new Dictionary<string,string>(),token).ConfigureAwait(false);
            byte[] body=await http.ReadSmall(head,65536,token).ConfigureAwait(false);
            try
            {
                var call=Parse(serviceType,head.Header("SOAPACTION"),body);
                if(!Allowed())return;
                await Respond(http,stream,200,Perform(call),false,token).ConfigureAwait(false);
            }
            catch(FaultException error)
            {await Respond(http,stream,500,DlnaLibraryDocuments.Fault(error.Code,error.Message),false,token).ConfigureAwait(false);}
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException){}
    }
    private static async Task Respond(AirDropHttp http,Stream stream,int code,string xml,bool head,CancellationToken token,Dictionary<string,string>? extra=null)
    {
        byte[] body=Encoding.UTF8.GetBytes(xml);
        string reason=code switch{200=>"OK",400=>"Bad Request",404=>"Not Found",412=>"Precondition Failed",_=>"Internal Server Error"};
        var headers=new Dictionary<string,string>{["Connection"]="close",["Content-Type"]="text/xml; charset=utf-8",
            ["Content-Length"]=body.Length.ToString(CultureInfo.InvariantCulture),["Cache-Control"]="no-store",
            ["Server"]="Windows UPnP/1.0 MultiTunnelDL/1.0",["EXT"]=""};
        if(extra!=null)foreach(var field in extra)headers[field.Key]=field.Value;
        await http.WriteHead($"HTTP/1.1 {code} {reason}",headers,token).ConfigureAwait(false);
        if(!head && body.Length>0)await stream.WriteAsync(body,token).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;await stop.CancelAsync().ConfigureAwait(false);listener.Dispose();
        await Task.WhenAll(service,notify,discovery,guard).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);stop.Dispose();
    }
}
