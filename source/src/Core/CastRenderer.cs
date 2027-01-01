using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record CastCertificateReview(string Address,string Fingerprint,string Subject);

// One explicitly saved local Cast endpoint; no discovery, DNS or trust-store changes.
internal static class CastRenderer
{
    private const string Receiver="receiver-0",Sender="sender-0",DefaultApp="CC1AD845";
    private const string Connection="urn:x-cast:com.google.cast.tp.connection";
    private const string Heartbeat="urn:x-cast:com.google.cast.tp.heartbeat";
    private const string ReceiverNs="urn:x-cast:com.google.cast.receiver";
    private const string MediaNs="urn:x-cast:com.google.cast.media";
    private const int MaximumMessage=256*1024;
    private sealed record Message(string Source,string Destination,string Namespace,string Payload);
    private sealed record Application(string Session,string Transport);
    private sealed record MediaState(int Session,string State,ulong? Commands=null,string? CurrentMime=null,
        double? Position=null,double? Duration=null,bool Live=false);

    internal static Uri Address(string value)
    {
        if(!LocalTheaterTransport.Address(value,out var uri) || uri.Scheme!="https" || uri.AbsolutePath!="/" || uri.IsDefaultPort)
            throw new FormatException(I18n.Diagnostic("Enter a private Cast control address such as https://192.168.x.x:8009/.", "190b0195bf8c"));
        return uri;
    }
    internal static string Pin(string value)
    {
        string pin=value.Replace(":","").Replace(" ","").Trim().ToUpperInvariant();
        if(pin.Length!=64 || !pin.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Deposit the SHA-256 fingerprint of the selected cast device.", "3274fcdddd0c"));
        return pin;
    }
    private static SslClientAuthenticationOptions Tls(Uri uri)=>new()
    {
        TargetHost=uri.IdnHost,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
        CertificateRevocationCheckMode=X509RevocationMode.NoCheck
    };
    internal static async Task<CastCertificateReview> Certificate(Uri address,CancellationToken token,LocalTheaterBinding? binding=null)
    {
        OfflineTestGuard.RequireLive("Manual Cast Device Certificate");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var network=await LocalTheaterTransport.Connect(address,binding,limit.Token).ConfigureAwait(false);
        string? fingerprint=null,subject=null;
        using var tls=new SslStream(network,false,(_,certificate,_,_)=>
        {
            if(certificate==null)return false;
            fingerprint=Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
            subject=TvLibrary.Title(certificate.Subject,180);
            // Inspection only: no Cast command or credential is sent here.
            return true;
        });
        await tls.AuthenticateAsClientAsync(Tls(address),limit.Token).ConfigureAwait(false);
        return new(address.Authority,fingerprint??throw new IOException(I18n.Diagnostic("The device does not report a certificate.", "c610c5233a60")),subject??"");
    }
    private static async Task<Session> Open(Service service,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Manually selected cast device");
        var address=Address(service.Url);
        byte[] expected=Convert.FromHexString(Pin(service.Secret));
        NetworkStream? network=null;
        SslStream? tls=null;
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            network=await LocalTheaterTransport.Connect(address,service.TheaterBinding,limit.Token).ConfigureAwait(false);
            tls=new SslStream(network,false,(_,certificate,_,_)=>
                certificate!=null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.GetRawCertData()),expected));
            await tls.AuthenticateAsClientAsync(Tls(address),limit.Token).ConfigureAwait(false);
            var session=new Session(network,tls,token);
            await session.Connect(Receiver).ConfigureAwait(false);
            return session;
        }
        catch{tls?.Dispose();network?.Dispose();throw;}
    }
    private static JsonElement Field(JsonElement item,string name)=>
        item.ValueKind==JsonValueKind.Object && item.TryGetProperty(name,out var field)?field:default;
    private static string Text(JsonElement item,string name)=>Field(item,name).ValueKind==JsonValueKind.String?Field(item,name).GetString()??"":"";
    private static IEnumerable<JsonElement> Rows(JsonElement item)=>item.ValueKind==JsonValueKind.Array?item.EnumerateArray().Take(32):[];
    private static bool Identifier(string value)=>value.Length is >0 and <=192 && value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static double? Number(JsonElement item,string name,double maximum)
    {
        var field=Field(item,name);
        return field.ValueKind==JsonValueKind.Number&&field.TryGetDouble(out double value)&&double.IsFinite(value)&&value>=0&&value<=maximum?
            value:null;
    }
    private static string MediaRevision(Application app,MediaState media)=>TvLibrary.Hash(app.Session+"\n"+app.Transport+"\n"+media.Session);

    private sealed class Session(NetworkStream network,SslStream stream,CancellationToken token):IAsyncDisposable
    {
        private int sequence;
        internal int? VolumePercent{get;private set;}
        internal bool? Muted{get;private set;}
        internal Task Connect(string peer)=>Send(peer,Connection,new{type="CONNECT",origin=new{}});
        private async Task Send(string peer,string ns,object value)
        {
            if(!Identifier(peer))throw new IOException(I18n.Diagnostic("Invalid Cast Receiver Identifier.", "40aff80ef712"));
            string json=JsonSerializer.Serialize(value,Storage.Json);
            var message=Encode(new(Sender,peer,ns,json));
            byte[] prefix=new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix,message.Length);
            await stream.WriteAsync(prefix,token).ConfigureAwait(false);
            await stream.WriteAsync(message,token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        private async Task<JsonElement> Request(string peer,string ns,Func<int,object> payload,params string[] replies)
        {
            int id=++sequence;
            await Send(peer,ns,payload(id)).ConfigureAwait(false);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(15));
            for(int index=0;index<80;index++)
            {
                byte[] prefix=new byte[4];
                await stream.ReadExactlyAsync(prefix,limit.Token).ConfigureAwait(false);
                int length=BinaryPrimitives.ReadInt32BigEndian(prefix);
                if(length is <1 or >MaximumMessage)throw new IOException(I18n.Diagnostic("Invalid Cast message length.", "09a0d95fce17"));
                byte[] bytes=new byte[length];await stream.ReadExactlyAsync(bytes,limit.Token).ConfigureAwait(false);
                var message=Decode(bytes);
                if(message.Destination is not (Sender or "*"))continue;
                using var json=JsonDocument.Parse(message.Payload,new JsonDocumentOptions{MaxDepth=32});
                var root=json.RootElement;
                string type=Text(root,"type");
                if(message.Namespace==Heartbeat && type=="PING")
                {await Send(message.Source,Heartbeat,new{type="PONG"}).ConfigureAwait(false);continue;}
                if(message.Namespace!=ns || message.Source!=peer)continue;
                var request=Field(root,"requestId");
                if(request.ValueKind!=JsonValueKind.Number || !request.TryGetInt32(out int returned) || returned!=id)continue;
                if(type is "INVALID_REQUEST" or "INVALID_PLAYER_STATE" or "LAUNCH_ERROR" or "LOAD_FAILED" or "LOAD_CANCELLED")
                    throw new IOException(I18n.Diagnostic("The cast receiver rejected the media action.", "622523223dc1"));
                if(replies.Contains(type,StringComparer.Ordinal))return root.Clone();
            }
            throw new IOException(I18n.Diagnostic("The cast recipient did not confirm the media action.", "f78eb4f5d7eb"));
        }
        internal async Task<Application?> App(bool launch)
        {
            var response=await Request(Receiver,ReceiverNs,id=>new{type="GET_STATUS",requestId=id},"RECEIVER_STATUS").ConfigureAwait(false);
            ReadVolume(response);
            var app=FindApp(response);
            if(app!=null || !launch)return app;
            response=await Request(Receiver,ReceiverNs,id=>new{type="LAUNCH",appId=DefaultApp,requestId=id},"RECEIVER_STATUS").ConfigureAwait(false);
            ReadVolume(response);
            return FindApp(response)??throw new IOException(I18n.Diagnostic("The standard media receiver could not be started.", "ca7eef943d68"));
        }
        private void ReadVolume(JsonElement response)
        {
            var volume=Field(Field(response,"status"),"volume");
            VolumePercent=Number(volume,"level",1) is double level?(int)Math.Round(level*100):null;
            Muted=Field(volume,"muted").ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null};
        }
        private static Application? FindApp(JsonElement response)
        {
            var app=Rows(Field(Field(response,"status"),"applications")).FirstOrDefault(x=>Text(x,"appId")==DefaultApp);
            string session=Text(app,"sessionId"),transport=Text(app,"transportId");
            return Identifier(session) && Identifier(transport)?new(session,transport):null;
        }
        internal async Task<MediaState?> Status(Application app)
        {
            await Connect(app.Transport).ConfigureAwait(false);
            var response=await Request(app.Transport,MediaNs,id=>new{type="GET_STATUS",requestId=id},"MEDIA_STATUS").ConfigureAwait(false);
            var status=Rows(Field(response,"status")).FirstOrDefault();
            var commands=Field(status,"supportedMediaCommands");
            var information=Field(status,"media");
            ulong? supported=commands.ValueKind==JsonValueKind.Number && commands.TryGetUInt64(out ulong mask)?mask:null;
            return Field(status,"mediaSessionId").ValueKind==JsonValueKind.Number &&
                Field(status,"mediaSessionId").TryGetInt32(out int mediaId) && mediaId>=0?
                new(mediaId,TvLibrary.Title(Text(status,"playerState"),40),supported,
                    TvLibrary.Title(Text(information,"contentType"),100),Number(status,"currentTime",604800),
                    Number(information,"duration",604800),Text(information,"streamType")=="LIVE"):null;
        }
        internal async Task Load(Application app,Uri address,string title,string mime,bool live)
        {
            await Connect(app.Transport).ConfigureAwait(false);
            await Request(app.Transport,MediaNs,id=>new
            {
                type="LOAD",requestId=id,sessionId=app.Session,autoplay=true,currentTime=0,
                media=new{contentId=address.AbsoluteUri,contentType=mime,streamType=live?"LIVE":"BUFFERED",
                    metadata=new{metadataType=0,title}}
            },"MEDIA_STATUS").ConfigureAwait(false);
        }
        internal async Task Control(Application app,MediaState media,string command)
        {
            await Request(app.Transport,MediaNs,id=>new{type=command,requestId=id,mediaSessionId=media.Session},
                "MEDIA_STATUS").ConfigureAwait(false);
        }
        internal async Task Seek(Application app,MediaState media,double seconds)
        {
            await Request(app.Transport,MediaNs,id=>new{type="SEEK",requestId=id,mediaSessionId=media.Session,
                currentTime=seconds,resumeState=media.State=="PAUSED"?"PLAYBACK_PAUSE":"PLAYBACK_START"},"MEDIA_STATUS").ConfigureAwait(false);
        }
        internal async Task Volume(int percent)
        {
            var response=await Request(Receiver,ReceiverNs,id=>new{type="SET_VOLUME",requestId=id,
                volume=new{level=percent/100d}},"RECEIVER_STATUS").ConfigureAwait(false);
            ReadVolume(response);
        }
        public async ValueTask DisposeAsync()
        {
            try{await stream.DisposeAsync().ConfigureAwait(false);}
            finally{network.Dispose();}
        }
    }
    internal static async Task<TheaterPage> List(Service service,CancellationToken token)
    {
        await using var session=await Open(service,token).ConfigureAwait(false);
        var app=await session.App(false).ConfigureAwait(false);
        var media=app==null?null:await session.Status(app).ConfigureAwait(false);
        string state=media?.State??"Ready";
        var actions=new List<string>{"play"};
        var features=new List<string>();
        if(media!=null&&media.State!="IDLE")
        {
            actions.Add("stop");
            if(!media.Commands.HasValue || (media.Commands.Value&1)!=0){actions.Add("pause");actions.Add("resume");}
            if(media.Commands is ulong flags)
            {
                if((flags&1)!=0)features.Add("Pause");
                if((flags&2)!=0)features.Add("Zeitposition");
                if((flags&4)!=0)features.Add("Volume");
                if((flags&8)!=0)features.Add("Silent");
            }
            if(media.Commands.HasValue&&(media.Commands.Value&2)!=0&&!media.Live&&media.Duration is >0)actions.Add("seek");
            if(session.VolumePercent.HasValue)actions.Add("volume");
            if(session.Muted==true)features.Add("Sound mute");
            if(media.CurrentMime is {Length:>0} mime)features.Add("Current Media Type: "+mime);
        }
        return new([new("cast",service.Name,state,actions.ToArray(),
            AcceptsStation:true,PlaybackMode:"Native Cast receiver",ActionsReported:media?.Commands.HasValue==true,AcceptsLocal:true,
            Capabilities:TheaterCapabilities.Unknown("Cast Media Status",status:"The standard receiver does not report a complete codec list.",
                features:features.ToArray()),
            ControlRevision:app!=null&&media!=null&&media.State!="IDLE"?MediaRevision(app,media):null,
            PositionSeconds:media?.Position,DurationSeconds:media?.Duration,VolumePercent:session.VolumePercent)],[],"cast");
    }
    internal static async Task<bool> LocalMedia(Service service,Uri media,string title,string mime,CancellationToken token,bool live=false)
    {
        if(!LocalTheaterTransport.Address(media.AbsoluteUri,out _) || media.Scheme!="http" ||
            !media.AbsolutePath.StartsWith("/media/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Invalid local cast media address.", "44355b02400c"));
        await using var session=await Open(service,token).ConfigureAwait(false);
        var app=await session.App(true).ConfigureAwait(false)??throw new IOException(I18n.Diagnostic("No cast media receiver.", "898abae9fa1a"));
        await session.Load(app,media,title,mime,live).ConfigureAwait(false);
        return true;
    }
    internal static async Task<bool> Send(Service service,TheaterAction action,TvLine? station,CancellationToken token)
    {
        if(!action.Confirm || action.Device!="cast" || action.Command is not ("play" or "pause" or "resume" or "stop" or "seek" or "volume"))
            throw new FormatException(I18n.Diagnostic("Select the Cast target and playback action explicitly.", "bed5cfad75b3"));
        await using var session=await Open(service,token).ConfigureAwait(false);
        if(action.Command=="play")
        {
            if(station==null || !TvLibrary.Public(station.Url,out var address) || address.Query!="")
                throw new FormatException(I18n.Diagnostic("Select a public HTTPS media address without access data.", "2b6c24276fc4"));
            var app=await session.App(true).ConfigureAwait(false)??throw new IOException(I18n.Diagnostic("No cast media receiver.", "898abae9fa1a"));
            string mime=address.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)?"application/x-mpegURL":
                address.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase)?"application/dash+xml":
                station.Radio?"audio/mpeg":"video/mp4";
            await session.Load(app,address,station.Name,mime,true).ConfigureAwait(false);
        }
        else
        {
            var app=await session.App(false).ConfigureAwait(false)??throw new FormatException(I18n.Diagnostic("No active cast playback.", "aabd7cecf620"));
            var media=await session.Status(app).ConfigureAwait(false)??throw new FormatException(I18n.Diagnostic("No active cast media session.", "f0291e900a5d"));
            if(media.State=="IDLE"&&action.Command is "seek" or "volume")
                throw new FormatException(I18n.Diagnostic("The cast media session is over.", "17f1f639b4cc"));
            if(action.ControlRevision!=null&&action.ControlRevision!=MediaRevision(app,media))
                throw new FormatException(I18n.Diagnostic("The cast media session has been changed.", "7a784cb8fc19"));
            if(action.Command=="seek")
            {
                if(action.ControlRevision==null||media.Live||media.Commands is not ulong flags||(flags&2)==0||
                    media.Duration is not double duration||action.SeekSeconds is not double seconds||!double.IsFinite(seconds)||seconds<0||seconds>=duration)
                    throw new FormatException(I18n.Diagnostic("The selected cast media session does not allow this time position.", "87b01b82fb4a"));
                await session.Seek(app,media,seconds).ConfigureAwait(false);
                return true;
            }
            if(action.Command=="volume")
            {
                if(action.ControlRevision==null||!session.VolumePercent.HasValue||action.VolumePercent is not (>=0 and <=100))
                    throw new FormatException(I18n.Diagnostic("The volume of this cast device was not confirmed.", "96b5c3401506"));
                await session.Volume(action.VolumePercent.Value).ConfigureAwait(false);
                return true;
            }
            string command=action.Command switch{"pause"=>"PAUSE","resume"=>"PLAY","stop"=>"STOP",
                _=>throw new FormatException(I18n.Diagnostic("Unknown Cast Playback Action.", "b7967e9837a3"))};
            await session.Control(app,media,command).ConfigureAwait(false);
        }
        return true;
    }
    private static void Varint(Stream stream,uint value)
    {
        while(value>=128){stream.WriteByte((byte)(value|128));value>>=7;}
        stream.WriteByte((byte)value);
    }
    private static byte[] Encode(Message message)
    {
        using var stream=new MemoryStream();
        void StringField(int field,string value)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(value);
            Varint(stream,(uint)(field<<3|2));Varint(stream,(uint)bytes.Length);stream.Write(bytes);
        }
        Varint(stream,8);Varint(stream,0);
        StringField(2,message.Source);StringField(3,message.Destination);StringField(4,message.Namespace);
        Varint(stream,40);Varint(stream,0);StringField(6,message.Payload);
        if(stream.Length>MaximumMessage)throw new IOException(I18n.Diagnostic("Cast message too big.", "88ecc1102192"));
        return stream.ToArray();
    }
    private static Message Decode(byte[] bytes)
    {
        int offset=0;
        uint ReadVarint()
        {
            uint value=0;
            for(int shift=0;shift<=28;shift+=7)
            {
                if(offset>=bytes.Length)throw new IOException(I18n.Diagnostic("Incomplete cast message.", "e215fc1ba9ef"));
                byte next=bytes[offset++];
                if(shift==28 && (next&0xf0)!=0)throw new IOException(I18n.Diagnostic("Invalid Cast message value.", "eb1269626b69"));
                value|=(uint)(next&127)<<shift;
                if((next&128)==0)return value;
            }
            throw new IOException(I18n.Diagnostic("Invalid Cast message value.", "eb1269626b69"));
        }
        string source="",destination="",ns="",payload="";
        uint? protocol=null,kind=null;
        var encoding=new UTF8Encoding(false,true);
        while(offset<bytes.Length)
        {
            uint field=ReadVarint();
            int wire=(int)(field&7),number=(int)(field>>3);
            if(wire==0){uint value=ReadVarint();if(number==1)protocol=value;else if(number==5)kind=value;continue;}
            long length=wire switch{2=>ReadVarint(),1=>8,5=>4,_=>throw new IOException(I18n.Diagnostic("Invalid Cast message format.", "273b249ad741"))};
            if(length>bytes.Length-offset)throw new IOException(I18n.Diagnostic("Incomplete cast message.", "e215fc1ba9ef"));
            if(wire==2 && number is 2 or 3 or 4 or 6)
            {
                string value=encoding.GetString(bytes,offset,(int)length);
                switch(number){case 2:source=value;break;case 3:destination=value;break;case 4:ns=value;break;case 6:payload=value;break;}
            }
            offset+=(int)length;
        }
        if(protocol!=0 || kind!=0 || !Identifier(source) || (!Identifier(destination) && destination!="*") ||
            ns.Length is <1 or >160 || payload.Length==0)
            throw new IOException(I18n.Diagnostic("Invalid Cast control message.", "bbb7fd766d99"));
        return new(source,destination,ns,payload);
    }
}
