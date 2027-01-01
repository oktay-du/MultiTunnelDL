using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record DeviceShareDiagnostic(string Protocol,string Operation,string? Session,string State,string Stage,bool Active,
    string? Transport=null,string? Adapter=null,string? LocalAddress=null,string? Peer=null,int? Port=null,
    long Bytes=0,long? TotalBytes=null,int Completed=0,int? TotalFiles=null,int Reconnects=0,string? Security=null,string? Issue=null,
    string? NextAction=null,string? Evidence=null);
public sealed record DeviceShareTransition(DateTimeOffset Observed,string Protocol,string Operation,string? Session,string State,string Stage,
    string? Transport,string? Adapter,string? Peer,string? Issue);
public sealed record DeviceShareDiagnosticSnapshot(DateTimeOffset Observed,DeviceShareDiagnostic[] Sessions,DeviceShareTransition[] Changes);

public sealed partial class Engine
{
    private static int SharePort(string? address) => Uri.TryCreate(address,UriKind.Absolute,out var uri) && uri.Port > 0 ? uri.Port : 0;
    private readonly object deviceDiagnosticGate=new();
    private readonly Dictionary<string,DeviceShareDiagnostic> deviceDiagnosticPrevious=new(StringComparer.Ordinal);
    private readonly List<DeviceShareTransition> deviceDiagnosticChanges=[];
    private string? deviceDiagnosticProfile;

    private static (string Stage,bool Active,string? Next) SharePhase(string state)
    {
        return state switch
        {
            "idle" or "off" => ("ready",false,"Opening the device function"),
            "stopped" or "closed" or "cancelled" or "expired" => ("ended",false,null),
            "failed" or "error" or "rejected" or "partial" or "not-confirmed" => ("incomplete",false,"Show connection details"),
            "finished" or "received" or "acknowledged" or "completed" or "served" or "complete" => ("finished",false,null),
            "checking" or "preparing" or "indexing" or "preparing-offer" or "checking-route" => ("preparing",true,null),
            "advertising" or "discovering" or "listening" or "waiting-receivers" or "awaiting-address" or "joining-group" or "starting-group" or "waiting-peer" or "opening-window" => ("discovery",true,null),
            "pairing" or "awaiting-pair-confirmation" or "awaiting-code" or "awaiting-key" or "awaiting-fingerprint" =>
                ("authentication",true,"Checking device code or fingerprint in the connection window"),
            "approval" or "requested" or "awaiting-receiver" or "awaiting-recipient" or "awaiting-answer" or "awaiting-offer" or "awaiting-receipt" =>
                ("approval",true,"Examination of pending offer"),
            "switching-transport" or "reconnecting" or "resuming" => ("recovery",true,null),
            "connecting" or "negotiating" or "negotiating-video" or "binding" => ("connection",true,null),
            "awaiting-acknowledgement" or "verifying" or "publishing" => ("verification",true,null),
            "sending" or "receiving" or "playing" or "presenting" or "rendering" or "streaming" or "syncing" =>
                ("transfer",true,null),
            "connected" or "active" or "serving" or "ready" or "paused" or "waiting-video" or "awaiting-player" =>
                ("available",true,null),
            _=>("status",true,null)
        };
    }
    private static string? ShareIssue(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        // Status fields may contain exception text from an optional client.
        // Project only the diagnostic and remove accidental credentials.
        string text=Regex.Replace(value.Length>8192?value[..8192]:value,@"(?i)\b(?:https?|ftp|sftp|rtsp|wss?)://[^\s]+","[Address]",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        text=Regex.Replace(text,@"(?i)\b(?:authorization|bearer|password|passphrase|token|apikey|api_key|secret|pin)\s*[:=]\s*[^\s;,]+",
            "[Access data]",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50));
        return TvLibrary.Title(text,240);
    }
    public DeviceShareDiagnosticSnapshot DeviceShareDiagnostics()
    {
        TvLibrary.Require();
        string profile=Storage.Root;var observed=DateTimeOffset.UtcNow;var result=new List<DeviceShareDiagnostic>();
        void Add(string protocol,string operation,string? session,string state,string? transport=null,string? adapter=null,
            string? address=null,string? peer=null,int port=0,long bytes=0,long? total=null,int completed=0,int? count=null,
            int reconnects=0,string? security=null,string? issue=null,bool? approval=null,string? evidence=null)
        {
            var phase=SharePhase(state);
            if(approval==true&&phase.Active)phase=("approval",true,"Examination of pending offer");
            result.Add(new(protocol,operation,session,state,phase.Stage,phase.Active,transport,adapter,address,peer,port>0?port:null,
                Math.Max(bytes,0),total is >=0?total:null,Math.Max(completed,0),count,reconnects,security,ShareIssue(issue),phase.Next,evidence));
        }
        void Read(string protocol,string operation,Action action)
        {
            try{action();}
            catch(Exception error)when(error is IOException or InvalidOperationException or UnauthorizedAccessException or
                System.Net.NetworkInformation.NetworkInformationException  )
            {Add(protocol,operation,null,"failed",issue:"The current session status is not available.");}
        }
        Read("localsend","send",()=>{
            var s=NearbyStatus();Add("localsend","send",s.Id,s.State,"HTTPS",s.Route?.AdapterId,s.Route?.Adapter,s.Route?.Receiver,
                s.Route?.Port??0,s.Bytes,s.TotalBytes,s.Finished,s.Total,s.RouteChanges);
        });
        Read("localsend","receive",()=>{
            var s=NearbyReceiveStatus();Add("localsend","receive",s.Id,s.State,"HTTPS",s.Route?.AdapterId,s.Route?.Adapter,s.Route?.Sender??s.Pending?.Sender,
                s.Route?.Port??0,s.ReceivedBytes,s.Pending?.Bytes,s.CompletedFiles,s.Pending?.Files.Length,approval:s.Pending!=null);
        });
        Read("quick-share","send",()=>{
            var s=QuickShareCurrent();Add("quick-share","send",s.Id,s.State,s.Transport,s.Route?.AdapterId,s.Route?.Adapter,s.Route?.Peer??s.Peer,
                s.Route?.Port??0,s.Bytes,s.TotalBytes,s.Completed,s.Total,s.Reconnects,issue:s.Issue);
        });
        Read("quick-share","receive",()=>{
            var s=QuickReceiveCurrent();Add("quick-share","receive",s.Id,s.State,s.Transport,s.Route?.AdapterId,s.Route?.Adapter??s.Adapter,s.Route?.Peer,
                s.Route?.Port??s.Port,s.Received,s.Offer?.Bytes,s.Completed,s.Offer?.Files.Length,s.Reconnects,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("nearby-sharing","send",()=>{
            var s=CdpCurrent();Add("nearby-sharing","send",s.Id,s.State,s.Transport,s.Route?.AdapterId,s.Route?.Adapter,s.Route?.Peer??s.Peer,
                s.Route?.Port??0,s.Bytes,s.TotalBytes,s.Completed,s.Total,s.Reconnects,issue:s.Issue);
        });
        Read("nearby-sharing","receive",()=>{
            var s=CdpReceiveCurrent();Add("nearby-sharing","receive",s.Id,s.State,s.Transport,s.Route?.AdapterId,s.Route?.Adapter??s.Adapter,
                s.Route?.Peer??s.Offer?.Sender,s.Route?.Port??s.Port,s.Bytes,s.TotalBytes,s.Completed,s.Total,s.Reconnects,issue:s.Issue,
                approval:s.Offer!=null&&s.State=="approval");
        });
        Read("airdrop","send",()=>{
            var s=AirDropCurrent();Add("airdrop","send",s.Id,s.State,"HTTPS",peer:s.Receiver,bytes:s.Bytes,total:s.TotalBytes,completed:s.Completed,count:s.Total,issue:s.Issue);
        });
        Read("airdrop","receive",()=>{
            var s=AirDropReceiveCurrent();Add("airdrop","receive",s.Id,s.State,"HTTPS",address:s.Adapter,peer:s.Offer?.Address,port:s.Port,
                bytes:s.Bytes,total:s.TotalBytes??s.Offer?.Bytes,completed:s.Completed,count:s.Offer?.Files.Length,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("awdl","link",()=>{
            var s=NativeAwdlCurrent();Add("awdl","link",s.Id,s.State,"AWDL",s.Adapter,s.Address,s.Master,issue:s.Issue,evidence:$"Channel {s.Channel} · Synchronization {s.Sync} · {s.Received} Received · {s.Sent} sent to you · {s.Dropped} rejected by jitter {s.JitterMicroseconds} µs");
        });
        Read("wifi-direct","link",()=>{
            var s=WindowsDirectCurrent();var endpoint=s.Endpoints?.FirstOrDefault();
            Add("wifi-direct","link",s.Id,s.State,"Wi-Fi Direct",endpoint?.AdapterId,endpoint?.Adapter,endpoint?.Peer??s.Name,
                issue:s.Issue,approval:s.Offer!=0||s.PairPrompt!=0,evidence:$"Publication {s.Publication} · Coupling {s.PairResult} · Error {s.Failure}");
        });
        Read("bluetooth-obex","send",()=>{
            var s=ObexCurrent();Add("bluetooth-obex","send",s.Id,s.State,"RFCOMM",peer:s.Receiver,bytes:s.Bytes,total:s.TotalBytes,completed:s.Completed,count:s.Total,
                security:s.Authenticated?"Bluetooth authentication selected":null,issue:s.Issue);
        });
        Read("bluetooth-obex","receive",()=>{
            var s=ObexReceiveCurrent();Add("bluetooth-obex","receive",s.Id,s.State,"RFCOMM",peer:s.Sender,bytes:s.Received,total:s.Total,
                completed:s.Completed,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("bluetooth-obex-ftp","client",()=>{
            var s=ObexFtpCurrent();Add("bluetooth-obex-ftp","client",s.Id,s.State,"RFCOMM",bytes:s.Bytes,total:s.Total,completed:s.FilesCompleted,count:s.TotalFiles,issue:s.Issue);
        });
        Read("bluetooth-obex-ftp","share",()=>{
            var s=ObexFtpShareCurrent();Add("bluetooth-obex-ftp","share",s.Id,s.State,"RFCOMM",peer:s.Peer,bytes:s.Bytes,completed:s.Sent+s.Received,issue:s.Issue,approval:s.Offer!=null);
        });
        Read("kde-connect","session",()=>{
            var s=KdeCurrent();Add("kde-connect","session",s.Id,s.State,"TCP/TLS",peer:s.Peer,port:s.Port,bytes:s.Bytes,total:s.TotalBytes,
                security:s.Paired?"Coupled device identity":null,issue:s.Issue,approval:s.Offer!=null||s.PairCode!=null);
            if(s.RemoteSftp&&s.Sftp is {} client)Add("kde-connect","sftp-client",s.Id,client.State,"SFTP",peer:s.Peer,
                issue:client.Issue);
            if(s.ShareSftp&&s.SftpShare is {} server)Add("kde-connect","sftp-share",s.Id,server.State,"SFTP",peer:s.Peer,port:server.Port,
                bytes:server.SentBytes,count:server.Files,issue:server.Issue);
        });
        Read("huawei-share","send",()=>{
            var s=HuaweiShareCurrent();Add("huawei-share","send",s.Id,s.State,"DSoftBus / DFile",peer:s.Peer,bytes:s.Bytes,total:s.TotalBytes,
                completed:s.Completed,count:s.Total,issue:s.Issue);
        });
        Read("huawei-share","receive",()=>{
            var s=HuaweiReceiveCurrent();Add("huawei-share","receive",s.Id,s.State,"DSoftBus / DFile",address:s.Adapter,peer:s.Sender,port:s.Port,
                bytes:s.Bytes,total:s.Offer?.Bytes,completed:s.Completed,count:s.Offer?.Count,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("mta","pairing",()=>{
            var s=MtaPairingCurrent();Add("mta","pairing",s.Id,s.State,"BLE/GATT",peer:s.Device,port:s.Port,
                security:s.Encrypted?"Encrypted group offer":null,issue:s.Issue);
        });
        Read("mta","transfer",()=>{
            var s=MtaShareCurrent();Add("mta",s.Direction??"transfer",s.Id,s.State,s.Transport??"WSS / HTTPS",s.Adapter,s.LocalAddress,s.Peer,s.Port,
                s.Bytes,s.TotalBytes,s.Completed,s.Total,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("xiaomi-shareme","send",()=>{
            var s=XiaomiQrSendCurrent();Add("xiaomi-shareme","send",s.Id,s.State,"DH/DES · HTTP",s.Adapter,s.LocalAddress,s.Peer,s.Port,
                s.Bytes,s.TotalBytes,s.Completed,s.Total,issue:s.Issue);
        });
        Read("xiaomi-shareme","receive",()=>{
            var s=XiaomiQrCurrent();Add("xiaomi-shareme","receive",s.Id,s.State,"DH/DES · HTTP",address:s.Adapter,peer:s.Sender,port:s.Port,
                bytes:s.Bytes,total:s.Offer?.Bytes,completed:s.Completed,count:s.Offer?.Files.Length,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("xiaomi-hyperconnect","files",()=>{
            var s=XiaomiLyraCurrent();Add("xiaomi-hyperconnect",s.Direction??"files",s.Id,s.State,"Lyra / KCP / TCP",peer:s.Peer,bytes:s.Bytes,total:s.TotalBytes,
                completed:s.Completed,count:s.Total,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("xiaomi-hyperconnect","clipboard",()=>{
            var s=XiaomiClipboardCurrent();Add("xiaomi-hyperconnect","clipboard",s.Id,s.State,"Lyra",peer:s.Peer,bytes:s.Bytes,total:s.TotalBytes,
                completed:s.Completed,count:s.Total,issue:s.Issue,approval:s.Offer!=null&&s.State=="approval");
        });
        Read("xiaomi-hyperconnect","mirror",()=>{
            var s=XiaomiMirrorCurrent();Add("xiaomi-hyperconnect","mirror",s.Id,s.State,"Lyra / RTSP",peer:s.Peer,port:s.Port,bytes:s.Bytes,
                reconnects:s.Restarts,issue:s.Issue);
        });
        Read("xiaomi-hyperconnect","camera",()=>{
            var s=XiaomiCameraCurrent();Add("xiaomi-hyperconnect","camera",s.Id,s.State,"Lyra",peer:s.Peer,port:s.Port,bytes:s.Bytes,issue:s.Issue);
        });
        Read("webdav","client",()=>{
            var s=WebDavFileCurrent();Add("webdav",s.Upload?"upload":"download",s.Id,s.State,"WebDAV",bytes:s.Bytes,total:s.Total,
                completed:s.FilesCompleted,count:s.TotalFiles,issue:s.Issue);
        });
        Read("webdav","share",()=>{
            var s=WebDavCurrent();Add("webdav","share",s.Id,s.State,"WebDAV",address:s.Address,peer:s.Peer,port:SharePort(s.Address),
                bytes:s.SentBytes+s.ReceivedBytes,completed:s.CompletedUploads,count:s.Files,issue:s.Issue,approval:s.Offer!=null);
        });
        Read("smb","client",()=>{
            var s=SmbCurrent();Add("smb",s.Upload?"upload":"download",s.Id,s.State,s.Dialect,peer:s.Target?.Peer,bytes:s.Bytes,total:s.Total,
                completed:s.FilesCompleted,count:s.TotalFiles,security:s.Security,issue:s.Issue);
        });
        Read("smb","share",()=>{
            var s=SmbShareCurrent();Add("smb","share",s.Id,s.State,s.Dialect,address:s.Address,peer:s.Peer,port:s.Port,bytes:s.SentBytes+s.ReceivedBytes,
                count:s.Files,security:s.Security,issue:s.Issue,approval:s.Offer!=null);
        });
        Read("sftp","client",()=>{
            var s=SshFileCurrent();Add("sftp",s.Upload?"upload":"download",s.Id,s.State,s.Protocol,bytes:s.Bytes,total:s.Total,
                completed:s.FilesCompleted,count:s.TotalFiles,issue:s.Issue);
        });
        Read("sftp","share",()=>{
            var s=SshShareCurrent();Add("sftp","share",s.Id,s.State,s.Protocol,address:s.Address,peer:s.Peer,port:s.Port,
                bytes:s.SentBytes+s.ReceivedBytes,count:s.Files,issue:s.Issue,approval:s.Offer!=null);
        });
        Read("ftp","client",()=>{
            var s=PrivateFtpCurrent();Add("ftp",s.Upload?"upload":"download",s.Id,s.State,s.DataMode,bytes:s.Bytes,total:s.Total,
                completed:s.FilesCompleted,count:s.TotalFiles,issue:s.Issue);
        });
        Read("ftp","share",()=>{
            var s=FtpShareCurrent();Add("ftp","share",s.Id,s.State,s.DataMode,address:s.Address,peer:s.Peer,port:SharePort(s.Address),
                bytes:s.SentBytes+s.ReceivedBytes,completed:s.Uploads,count:s.Files,issue:s.Issue,approval:s.Offer!=null);
        });
        Read("nfs","client",()=>{
            var s=NfsCurrent();Add("nfs",s.Upload?"upload":"download",s.Id,s.State,"NFS",bytes:s.Bytes,total:s.Total,
                completed:s.FilesCompleted,count:s.TotalFiles,security:s.Security,issue:s.Issue);
        });
        Read("nfs","share",()=>{
            var s=NfsShareCurrent();Add("nfs","share",s.Id,s.State,"NFS "+s.Version,address:s.Address,peer:s.Peer,port:s.Port,
                bytes:s.SentBytes+s.ReceivedBytes,count:s.Files,security:s.Tls?"TLS":s.KerberosSecurity,issue:s.Issue,approval:s.Offer!=null);
        });
        Read("syncthing","sync",()=>{
            var sessions=SyncthingSessions();
            if(sessions.Length==0){Add("syncthing","sync",null,"idle");return;}
            foreach(var s in sessions)Add("syncthing","sync",s.Id,s.State,"BEP / TLS",peer:s.Peer,port:s.Port,bytes:s.SentBytes+s.ReceivedBytes,
                completed:s.ReceivedFiles,count:s.RemoteFiles,reconnects:s.Reconnects,issue:s.Issue);
        });
        Read("webrtc","files",()=>{
            var s=WebRtcCurrent();Add("webrtc","files",s.Id,s.State,"RTC-Datenkanal",peer:s.Peer,bytes:s.Bytes,total:s.Total,completed:s.Completed,
                issue:s.Issue,approval:s.Pending!=null);
        });
        Read("webrtc","media",()=>{
            var s=WebRtcMediaCurrent();Add("webrtc",s.Send?"media-send":"media-receive",s.Id,s.State,"SRTP",peer:s.Peer,bytes:s.Media?.Bytes??0,issue:s.Issue,evidence:s.Media==null?null:$"{s.Media.VideoFrames} Images · {s.Media.AudioPackets} Audiopakete · {s.Media.Gaps} Gaps · {s.Media.Synchronization}");
        });
        Read("airplay","receive",()=>{
            var s=AirPlayReceiveCurrent();Add("airplay","receive",s.Id,s.State,s.Backend,address:s.Adapter,peer:s.Sender,port:s.Port,bytes:s.Bytes,issue:s.Issue,
                approval:s.Offer!=null&&s.State=="approval");
        });
        Read("airplay","mirror",()=>{
            var s=AirPlayMirrorSendCurrent();Add("airplay","mirror",s.Id,s.State,s.Transport,peer:s.Receiver,bytes:s.Bytes,
                security:s.FairPlayAuthenticated?"FairPlay Transmitter Registration":s.Encrypted?"Encrypted media path":null,issue:s.Issue,evidence:$"{s.VideoFrames} Images · {s.AudioPackets} Audiopakete · {s.Retransmissions} Repetitions");
        });
        Read("miracast","receive",()=>{
            var s=MiracastCurrent();Add("miracast","receive",s.Id,s.State,"WFD / RTP",peer:s.Source,port:s.RtpPort,bytes:s.Bytes,security:s.Security,issue:s.Issue,evidence:$"{s.Packets} Packages · {s.Lost} Lost · {s.DecoderGaps} Decoder gaps");
        });
        Read("miracast","send",()=>{
            var s=MiracastSendCurrent();Add("miracast","send",s.Id,s.State,s.Connection,peer:s.Receiver,bytes:s.Bytes,security:s.Security,issue:s.Issue);
        });
        Read("windows-cast","media",()=>{
            var s=WindowsCastCurrent();Add("windows-cast","media",s.Id,s.State,peer:s.Device,issue:s.Issue);
        });
        Read("dlna","library",()=>{
            var s=DlnaLibraryState();Add("dlna","library",s.Id,s.State,"HTTP",peer:s.Receiver,bytes:s.Transferred,count:s.Files,issue:s.Streaming?.Issue);
        });
        Read("dlna","receive",()=>{
            var s=DlnaReceiveCurrent();Add("dlna","receive",s.Id,s.State,"UPnP / AV",peer:s.Controller,issue:s.Issue);
        });
        Read("carlink","projection",()=>{
            var s=CarlinkCurrent();Add("carlink","projection",s.Id,s.State,"USB",peer:s.Device,bytes:s.Bytes,issue:s.Issue);
        });
        Read("snapcast","listen",()=>{
            var s=SnapcastListenCurrent();Add("snapcast","listen",s.Id,s.State,s.Codec,peer:s.Peer,issue:s.Issue,
                evidence:$"{s.Chunks} Audio blocks · {s.Dropped} rejected · {s.Resyncs} Neuabgleiche · Puffer {s.OutputQueuedMs:F1} ms");
        });
        Read("snapcast","broadcast",()=>{
            var s=SnapcastBroadcastCurrent();Add("snapcast","broadcast",s.Id,s.State,s.Codec,address:s.Address,port:s.Port,
                bytes:s.EncodedBytes,count:s.Targets?.Length,issue:s.Issue,evidence:$"{s.EncodedChunks} Coded audio blocks · {s.MinimumReady} Ready recipients required");
        });
        Read("android-auto","projection",()=>{
            var s=AndroidAutoCurrent();Add("android-auto","projection",s.Id,s.State,s.Transport,peer:s.Peer,bytes:s.Bytes,
                security:s.Encrypted?"TLS":null,issue:s.Issue);
        });
        TvLibrary.Require(profile);
        lock(deviceDiagnosticGate)
        {
            if(deviceDiagnosticProfile!=profile)
            {deviceDiagnosticPrevious.Clear();deviceDiagnosticChanges.Clear();deviceDiagnosticProfile=profile;}
            var keys=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in result)
            {
                string key=item.Protocol+"/"+item.Operation+"/"+(item.Session??"");
                keys.Add(key);
                if(item.State=="idle")continue;
                if(!deviceDiagnosticPrevious.TryGetValue(key,out var prior)||prior.State!=item.State||prior.Stage!=item.Stage||
                    prior.Transport!=item.Transport||prior.Adapter!=item.Adapter||prior.Peer!=item.Peer||prior.Issue!=item.Issue)
                    deviceDiagnosticChanges.Add(new(observed,item.Protocol,item.Operation,item.Session,item.State,item.Stage,item.Transport,item.Adapter,item.Peer,item.Issue));
                deviceDiagnosticPrevious[key]=item;
            }
            foreach(string key in deviceDiagnosticPrevious.Keys.Where(key=>!keys.Contains(key)).ToArray())deviceDiagnosticPrevious.Remove(key);
            if(deviceDiagnosticChanges.Count>256)deviceDiagnosticChanges.RemoveRange(0,deviceDiagnosticChanges.Count-256);
            return new(observed,result.OrderByDescending(item=>item.Active).ThenBy(item=>item.Protocol).ThenBy(item=>item.Operation).ToArray(),
                deviceDiagnosticChanges.TakeLast(128).Reverse().ToArray());
        }
    }
}
