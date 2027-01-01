using System.Net;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

// HTTP video receiver mode, with an authenticated HAP control channel for paired devices.
internal static class AirPlayRenderer
{
    internal static Uri Address(string value)
    {
        if(LocalTheaterTransport.Address(value,out var uri)&&uri.Scheme=="http"&&!uri.IsDefaultPort&&uri.AbsolutePath=="/")return uri;
        if(value!=null&&value.Length<=2048&&!value.Any(c=>char.IsControl(c)||c=='\\'||c=='%')&&
            Uri.TryCreate(value,UriKind.Absolute,out var parsed)&&parsed.Scheme=="http"&&!parsed.IsDefaultPort&&
            parsed.AbsolutePath=="/"&&parsed.Query==""&&parsed.Fragment==""&&parsed.UserInfo==""&&
            IPAddress.TryParse(parsed.IdnHost,out var peer)&&peer.IsIPv6LinkLocal&&peer.ScopeId==0)
            return parsed;
        throw new FormatException(I18n.Diagnostic("Enter a private AirPlay control address such as http://192.168.x.x:7000/ or http://[fe80::…]:7000/.", "889c131a5111"));
    }
    internal static bool Scoped(Uri address)=>IPAddress.Parse(address.IdnHost).IsIPv6LinkLocal;
    internal static HttpClient Open(Uri address,LocalTheaterBinding? binding)
    {
        if(!Scoped(address))return LocalTheaterTransport.Open(address,binding);
        var link=LocalTheaterTransport.Link(address,binding)??throw new FormatException(I18n.Diagnostic("For AirPlay via IPv6 select the specific local adapter.", "280fa0926580"));
        var peer=link.Peer(address.IdnHost);
        OfflineTestGuard.RequireLive("Selected private IPv6 AirPlay receiver");
        return new HttpClient(new SocketsHttpHandler
        {
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(5),
            ConnectCallback=async(context,token)=>
            {
                if(context.DnsEndPoint.Port!=address.Port||!IPAddress.TryParse(context.DnsEndPoint.Host.Trim('[',']'),out var host)||
                    !link.IsPeer(host,peer))throw new IOException(I18n.Diagnostic("The selected AirPlay address has been changed.", "54003cd7f757"));
                return await link.Connect(peer,address.Port,token).ConfigureAwait(false);
            }
        }){Timeout=TimeSpan.FromSeconds(25)};
    }
    private static async Task<byte[]> Request(HttpClient client,Uri root,string path,string session,CancellationToken token,
        bool post=false,string? body=null,bool allowUnavailable=false)
    {
        var address=new Uri(root,path);
        if(address.Authority!=root.Authority || address.Scheme!=root.Scheme)
            throw new FormatException(I18n.Diagnostic("Invalid AirPlay tax target.", "7d8515819a92"));
        using var request=new HttpRequestMessage(post?HttpMethod.Post:HttpMethod.Get,address);
        request.Headers.TryAddWithoutValidation("X-Apple-Session-ID",session);
        request.Headers.UserAgent.ParseAdd("MediaControl/1.0");
        if(post)request.Content=new StringContent(body??"",Encoding.UTF8,"text/parameters");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new IOException(I18n.Diagnostic("This AirPlay device requires a login. Select AirPlay Pair in the Device View.", "68757a515211"));
        if(allowUnavailable && response.StatusCode is (HttpStatusCode.NotFound or HttpStatusCode.NotImplemented))return [];
        if(!response.IsSuccessStatusCode)throw new IOException($"{I18n.Diagnostic("AirPlay device reports HTTP", "deb3de747bb8")} {(int)response.StatusCode}.");
        if(response.Content.Headers.ContentLength==0)return [];
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await Torrent.ReadBounded(input,256*1024,token).ConfigureAwait(false);
    }
    private static Dictionary<string,string> Plist(byte[] bytes)
    {
        if(bytes.Length==0)return [];
        if(bytes.AsSpan().StartsWith("bplist00"u8))return AirPlayPlist.Binary(bytes);
        using var body=new MemoryStream(bytes,false);
        using var xml=XmlReader.Create(body,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,
            MaxCharactersInDocument=256*1024,MaxCharactersFromEntities=0});
        var root=XElement.Load(xml);
        if(root.Name.LocalName!="plist" || root.Element("dict") is not {} dict)
            throw new IOException(I18n.Diagnostic("The recipient does not report a supported AirPlay status format.", "d0d08ce303e4"));
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        var fields=dict.Elements().Take(400).ToArray();
        for(int i=0;i+1<fields.Length;i+=2)
        {
            if(fields[i].Name.LocalName!="key")continue;
            var value=fields[i+1];
            if(value.Name.LocalName is "true" or "false")result[fields[i].Value]=value.Name.LocalName;
            else if(value.Name.LocalName is "string" or "integer" or "real")
                result[fields[i].Value]=TvLibrary.Title(value.Value,180);
        }
        return result;
    }
    internal static long? AudioFormats(byte[] bytes,int streamType=96)
    {
        if(bytes.Length==0)return null;
        try
        {
            long mask=0;bool reported=false;
            if(bytes.AsSpan().StartsWith("bplist00"u8))
            {
                var info=AirPlayPlist.ReadObject(bytes);
                if(info.GetValueOrDefault("audioFormats") is object?[] items)
                    foreach(var format in items.OfType<Dictionary<string,object?>>())
                    {
                        if(AirPlayReceiveProtocol.Integer(format,"type")!=streamType||!format.ContainsKey("audioOutputFormats"))continue;
                        mask|=AirPlayReceiveProtocol.Integer(format,"audioOutputFormats");reported=true;
                    }
                if(!reported&&info.GetValueOrDefault("supportedFormats") is Dictionary<string,object?> supported)
                {
                    string key=streamType==103?"bufferStream":"audioStream";
                    if(supported.ContainsKey(key)){mask=AirPlayReceiveProtocol.Integer(supported,key);reported=true;}
                }
            }
            else
            {
                using var body=new MemoryStream(bytes,false);
                using var reader=XmlReader.Create(body,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,
                    MaxCharactersInDocument=256*1024,MaxCharactersFromEntities=0});
                var root=XDocument.Load(reader).Root?.Element("dict");
                if(root==null)return null;
                XElement? Value(XElement dict,string key)=>dict.Elements("key").FirstOrDefault(element=>element.Value==key)?.ElementsAfterSelf().FirstOrDefault();
                if(Value(root,"audioFormats") is {} formats&&formats.Name.LocalName=="array")
                    foreach(var item in formats.Elements("dict").Take(64))
                    {
                        if(Value(item,"type")?.Value!=streamType.ToString(CultureInfo.InvariantCulture)||!long.TryParse(Value(item,"audioOutputFormats")?.Value,
                            NumberStyles.Integer,CultureInfo.InvariantCulture,out long value))continue;
                        mask|=value;reported=true;
                    }
                if(!reported&&Value(root,"supportedFormats") is {} supported&&supported.Name.LocalName=="dict"&&
                    long.TryParse(Value(supported,streamType==103?"bufferStream":"audioStream")?.Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out long fallback))
                {mask=fallback;reported=true;}
            }
            return reported?mask:null;
        }
        catch(Exception error) when(error is FormatException or IOException or XmlException or OverflowException){return null;}
    }
    private static double? PlaybackTime(Dictionary<string,string> values,string key)=>
        double.TryParse(values.GetValueOrDefault(key),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)&&
        double.IsFinite(value)&&value is >=0 and <=604800?value:null;
    internal static string ReportedModel(byte[] bytes)
    {
        var fields=Plist(bytes);return fields.GetValueOrDefault("model")??fields.GetValueOrDefault("am")??"";
    }
    internal static double? PlaybackDuration(byte[] bytes)=>PlaybackTime(Plist(bytes),"duration");
    private static async Task<byte[]> Request(Service service,string path,string session,CancellationToken token,
        bool post=false,string? body=null,bool allowUnavailable=false)
    {
        var address=Address(service.Url);
        if(service.AirPlayPairing==null)
        {
            using var client=Open(address,service.TheaterBinding);
            return await Request(client,address,path,session,token,post,body,allowUnavailable).ConfigureAwait(false);
        }
        using var connection=await AirPlayHap.Verify(service,session,token).ConfigureAwait(false);
        return await connection.Request(post?"POST":"GET","/"+path,session,token,
            post?Encoding.UTF8.GetBytes(body??""):null,"text/parameters",allowUnavailable:allowUnavailable).ConfigureAwait(false);
    }
    internal static async Task<TheaterPage> List(Service service,string session,CancellationToken token,AirPlayVideoSession? active=null)
    {
        byte[] server,playing;long? audioFormats=null,bufferedFormats=null;
        if(active is {Active:true})
        {
            server=await active.ReadInfo("server-info",token).ConfigureAwait(false);
            playing=await active.ReadInfo("playback-info",token).ConfigureAwait(false);
        }
        else if(service.AirPlayPairing!=null)
        {
            using var connection=await AirPlayHap.Verify(service,session,token).ConfigureAwait(false);
            server=await connection.Request("GET","/server-info",session,token,allowUnavailable:true).ConfigureAwait(false);
            bool usedInfo=server.Length==0;
            if(usedInfo)server=await connection.Rtsp("GET","/info",session,token,allowUnavailable:true).ConfigureAwait(false);
            playing=await connection.Request("GET","/playback-info",session,token,allowUnavailable:true).ConfigureAwait(false);
            audioFormats=AudioFormats(server);bufferedFormats=AudioFormats(server,103);
            if((audioFormats==null||bufferedFormats==null)&&!usedInfo)
            {
                try
                {
                    byte[] detail=await connection.Rtsp("GET","/info",session,token,allowUnavailable:true).ConfigureAwait(false);
                    audioFormats??=AudioFormats(detail);bufferedFormats??=AudioFormats(detail,103);
                }
                catch(AirPlayResponseException){}
            }
        }
        else
        {
            server=await Request(service,"server-info",session,token).ConfigureAwait(false);
            playing=await Request(service,"playback-info",session,token,allowUnavailable:true).ConfigureAwait(false);
        }
        var info=Plist(server);audioFormats??=AudioFormats(server);bufferedFormats??=AudioFormats(server,103);
        if(!info.ContainsKey("deviceid") && !info.ContainsKey("model") && !info.ContainsKey("features"))
            throw new IOException(I18n.Diagnostic("The home power device does not report AirPlay server information.", "40e145d95532"));
        var playback=Plist(playing);
        bool ready=playback.GetValueOrDefault("readyToPlay")=="true";
        bool paused=double.TryParse(playback.GetValueOrDefault("rate"),NumberStyles.Float,CultureInfo.InvariantCulture,out double rate) && rate==0;
        string state=ready?paused?"Paused":"Playback":"Ready";
        string model=info.GetValueOrDefault("model")??"AirPlay";
        var features=new List<string>();
        foreach(var (key,label) in new[]{("features","Equipment characteristics"),("srcvers","AirPlay-Version"),("protovers","Protokollversion")})
            if(info.GetValueOrDefault(key) is {Length:>0} value)features.Add(label+": "+TvLibrary.Title(value,100));
        if(service.AirPlayPairing!=null)features.Add("Device coupling verified · encrypted control channel");
        ulong flags=Features(info.GetValueOrDefault("features"));
        if((flags&(1UL<<14))!=0)features.Add("FairPlay Transmitter Registration Reported by Recipient");
        if(service.AirPlaySap!=null)features.Add(active?.FairPlayAuthenticated==true?"FairPlay Transmitter Registration Confirmed":"FairPlay transmitter component set up");
        bool v2=service.AirPlayPairing!=null && (flags&((1UL<<49)|(1UL<<48)|(1UL<<38)))!=0;
        if(v2)features.Add("AirPlay 2 RTSP controls reported");
        bool audio=v2&&((flags&(1UL<<9))!=0||bufferedFormats.HasValue);
        bool ptp=audio&&(flags&(1UL<<41))!=0;
        if(audio)
        {
            var formats=AirPlaySendAudioFormat.Modes.Where(format=>format.Available(audioFormats,bufferedFormats,ptp)).Select(format=>format.Label).ToArray();
            features.Add(formats.Length==0?"AirPlay audio reported · no suitable real-time format":
                "AirPlay-Audio · "+string.Join(", ",formats));
        }
        if(ptp)features.Add("AirPlay PTP time matching reported");
        // MediaRemote status belongs to the active audio page.
        double? duration=PlaybackTime(playback,"duration"),position=PlaybackTime(playback,"position");
        var actions=new List<string>{"play"};
        if(ready||active is {Active:true})actions.AddRange(["pause","resume","stop"]);
        if(active is {Active:true}&&duration is >0)actions.Add("seek");
        return new([new("airplay",service.Name,state,actions.ToArray(),
            AcceptsStation:true,PlaybackMode:"AirPlay · "+model,ActionsReported:false,AcceptsLocal:true,
            Capabilities:TheaterCapabilities.Unknown("AirPlay Server-Info",model,"The device does not report a complete codec list.",
                features:features.ToArray()),AirPlay2Control:v2,AirPlay2Audio:audio,AirPlayPtp:ptp,
                ControlRevision:active is {Active:true}?active.Revision:null,PositionSeconds:position,DurationSeconds:duration,AirPlayAudioFormats:audioFormats,AirPlayBufferedFormats:bufferedFormats)],[],"airplay");
    }
    private static ulong Features(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return 0;
        if(ulong.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out ulong bits))return bits;
        if(long.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long signed))return unchecked((ulong)signed);
        var parts=value.Split(',',StringSplitOptions.TrimEntries);
        if(parts.Length is <1 or >2 || !parts[0].StartsWith("0x",StringComparison.OrdinalIgnoreCase) ||
            !ulong.TryParse(parts[0][2..],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out ulong low))return 0;
        if(parts.Length==1)return low;
        return low<=uint.MaxValue && parts[1].StartsWith("0x",StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(parts[1][2..],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint high)?low|((ulong)high<<32):0;
    }
    internal static ulong ReportedFeatures(byte[] data)=>Features(Plist(data).GetValueOrDefault("features"));
    private static async Task<bool> Play(Service service,string session,Uri media,CancellationToken token)
    {
        string location=media.AbsoluteUri;
        if(location.Length>8192 || location.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid AirPlay media address.", "ed13ee45ede3"));
        await Request(service,"play",session,token,true,"Content-Location: "+location+"\r\nStart-Position: 0.0\r\n")
            .ConfigureAwait(false);
        return true;
    }
    internal static Task<bool> LocalMedia(Service service,string session,Uri media,CancellationToken token)
    {
        if(!LocalTheaterTransport.Address(media.AbsoluteUri,out _) || media.Scheme!="http" ||
            !media.AbsolutePath.StartsWith("/media/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Invalid local AirPlay media address.", "25daa1ebcb21"));
        return Play(service,session,media,token);
    }
    internal static async Task StopLocalMedia(Service service,string session,CancellationToken token)
    {await Request(service,"stop",session,token,true).ConfigureAwait(false);}
    internal static async Task<bool> Photo(Service service,string session,byte[] image,CancellationToken token)
    {
        if(image.Length is <4 or >16*1024*1024 || !image.AsSpan().StartsWith(new byte[]{255,216,255}))
            throw new FormatException(I18n.Diagnostic("Select a valid JPEG file up to 16 MiB.", "d0c5b88de0c5"));
        using var connection=service.AirPlayPairing!=null?await AirPlayHap.Verify(service,session,token).ConfigureAwait(false):
            await AirPlayHapTransport.Connect(Address(service.Url),token,binding:service.TheaterBinding).ConfigureAwait(false);
        await connection.Request("PUT","/photo",session,token,image,"image/jpeg",transition:"None").ConfigureAwait(false);
        return true;
    }
    internal static async Task<bool> Send(Service service,string session,TheaterAction action,TvLine? station,CancellationToken token)
    {
        if(!action.Confirm || action.Device!="airplay" || action.Command is not ("play" or "pause" or "resume" or "stop"))
            throw new FormatException(I18n.Diagnostic("Select the AirPlay device and playback action explicitly.", "1560a978883c"));
        if(action.Command=="play")
        {
            if(station==null || !TvLibrary.Public(station.Url,out var media) || media.Query!="")
                throw new FormatException(I18n.Diagnostic("Select a public HTTPS media address without parameters.", "6f7ddd0373be"));
            return await Play(service,session,media,token).ConfigureAwait(false);
        }
        string path=action.Command switch{"pause"=>"rate?value=0","resume"=>"rate?value=1","stop"=>"stop",
            _=>throw new FormatException(I18n.Diagnostic("Unknown AirPlay playback action.", "dae198e37a83"))};
        await Request(service,path,session,token,true).ConfigureAwait(false);
        return true;
    }
}
