using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed record PrivateMediaProfile(string Id,string Name,string Kind,string Adapter,string AdapterId,string Peer,int Port,string Password,
    bool Plain,string? PairingCode=null,string? Username=null)
{
    internal PrivateMediaProfileView View=>new(Id,Name,Kind,Adapter,AdapterId,Peer,Port,Password.Length>0,Plain,PairingCode!=null,Username);
}
public sealed record PrivateMediaProfileView(string Id,string Name,string Kind,string Adapter,string AdapterId,string Peer,int Port,
    bool HasPassword,bool Plain,bool Paired,string? Username=null);
public sealed record PrivateMediaProfileRequest(string Name,string Kind,string Adapter,string Peer,int Port=0,string? AdapterId=null,
    string? Password=null,bool Plain=false,string? PairingCode=null,string? Id=null,bool Confirm=false,string? Username=null);
public sealed record PrivateMediaForget(string Id,bool Confirm=false);
public sealed record PrivateMediaBrowseRequest(string Profile,string? Path=null,string? Query=null,bool Confirm=false)
{
    // Used for the shared media search; an ordinary device browse retains
    // its existing queue and navigation behavior.
    internal int? SearchLimit{get;init;}
}
public sealed record PrivateMediaRow(string Type,string Id,string Name,string? Detail=null,string? Parent=null,int? Volume=null,
    bool? Muted=null,string? State=null,long? DurationMs=null,string? Artist=null,string? Album=null,long? Bytes=null,
    string? AlbumArtist=null,string? Genre=null,long? Year=null,long? ArtworkCount=null,string? Composer=null);
public sealed record PrivateMediaView(string Profile,string Kind,string Revision,string State,PrivateMediaRow[] Rows,
    string? Path=null,string? Query=null,string? Version=null,string? Current=null,int? Volume=null,long? PositionMs=null);
public sealed record PrivateMediaAction(string Profile,string Revision,string Action,string? Target=null,string? Choice=null,int? Value=null,
    bool? Enabled=null,bool Confirm=false,string? ServerPassword=null);
public sealed record PrivateMediaResult(bool Applied,PrivateMediaView? View,string? Issue=null);

internal sealed class PrivateMediaLines(Stream stream):IDisposable
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly byte[] data=new byte[8192];
    private int from,to;
    internal async Task<string> Read(int limit,CancellationToken token)
    {
        using var bytes=new MemoryStream();
        while(true)
        {
            if(from==to){from=0;to=await stream.ReadAsync(data,token).ConfigureAwait(false);if(to==0)throw new EndOfStreamException(I18n.Diagnostic("Media device has closed the connection.", "497461bd6dae"));}
            int newline=Array.IndexOf(data,(byte)10,from,to-from),end=newline<0?to:newline;
            if(bytes.Length+end-from>limit)throw new IOException(I18n.Diagnostic("The media device's response is too large.", "57a686c41861"));
            bytes.Write(data,from,end-from);from=newline<0?end:end+1;
            if(newline>=0)return Utf8.GetString(bytes.ToArray()).TrimEnd('\r');
        }
    }
    internal async Task Write(string line,CancellationToken token,bool crlf=false)
    {
        if(line.Length>65536||line.Contains('\n')||line.Contains('\r')||line.Contains('\0'))throw new FormatException("Invalid media control order.");
        await stream.WriteAsync(Utf8.GetBytes(line+(crlf?"\r\n":"\n")),token).ConfigureAwait(false);
    }
    internal async Task WriteBinary(ReadOnlyMemory<byte> bytes,CancellationToken token)
    {
        if(bytes.Length>1048576)throw new FormatException(I18n.Diagnostic("Binary media response is too big.", "df6d4aba909e"));
        await stream.WriteAsync(bytes,token).ConfigureAwait(false);
        await stream.WriteAsync("\n"u8.ToArray(),token).ConfigureAwait(false);
    }
    public void Dispose()=>stream.Dispose();
}

internal static partial class PrivateMediaControl
{
    internal static int DefaultPort(string kind)=>kind switch{"snapcast"=>1705,"mpd"=>6600,"roku"=>8060,"daap"=>3689,"dacp"=>3689,"soundbridge"=>5555,"sonos"=>1400,"lms"=>9000,
        _=>throw new FormatException(I18n.Diagnostic("Unknown home media protocol.", "0c04e46e7bf8"))};
    internal static string Text(string? value,int length=512)
    {
        string text=value??"";
        if(text.Length>length||text.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid text for the media device.", "415754ed6ecf"));
        return text;
    }
    private static string Display(string? value,int length=256)=>TvLibrary.Title(value??"",length);
    internal static string? PathName(string? path)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        path=Text(path,2048);
        if(path.StartsWith('/')||path.StartsWith('\\')||path.Contains('\\')||path.Contains("://",StringComparison.Ordinal)||
            path.Split('/').Any(part=>part is "." or ".." or ""))throw new FormatException("Use a relative path from the media library.");
        return path;
    }
    private static int? Int(string? value)=>int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int result)?result:null;
    private static long? Milliseconds(string? value)=>double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds)&&
        double.IsFinite(seconds)&&seconds>=0&&seconds<1e9?(long)(seconds*1000):null;
    private static JsonElement Get(JsonElement root,string name)=>root.ValueKind==JsonValueKind.Object&&root.TryGetProperty(name,out var value)?value:default;
    private static string? String(JsonElement root,string name)=>Get(root,name).ValueKind==JsonValueKind.String?Get(root,name).GetString():null;
    private static int? Number(JsonElement root,string name)=>Get(root,name).ValueKind==JsonValueKind.Number&&Get(root,name).TryGetInt32(out int value)?value:null;
    private static bool? Bool(JsonElement root,string name)=>Get(root,name).ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null};
    private static JsonElement[] ArrayOf(JsonElement root,string name)
    {
        var value=Get(root,name);
        if(value.ValueKind!=JsonValueKind.Array)return [];
        if(value.GetArrayLength()>4096)throw new IOException(I18n.Diagnostic("Too many media devices or library records.", "22b6e8f6d2af"));
        return value.EnumerateArray().ToArray();
    }
    private static string Identity(JsonElement row)=>Text(String(row,"id"),512);
    private static async Task<PrivateMediaLines> Open(LocalLink link,IPAddress peer,int port,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Selected local media control");
        if(!allowed())throw new IOException(I18n.Diagnostic("Local media control was revoked.", "ac3be600fa34"));
        return new(await link.Connect(peer,port,token).ConfigureAwait(false));
    }
    private static async Task<JsonElement> SnapCall(PrivateMediaLines wire,string method,object? parameters,CancellationToken token)
    {
        string id=Guid.NewGuid().ToString("N");
        var request=new Dictionary<string,object?>{{"jsonrpc","2.0"},{"id",id},{"method",method}};
        if(parameters!=null)request["params"]=parameters;
        await wire.Write(JsonSerializer.Serialize(request,Storage.Json),token).ConfigureAwait(false);
        for(int i=0;i<128;i++)
        {
            using var doc=JsonDocument.Parse(await wire.Read(2097152,token).ConfigureAwait(false),new JsonDocumentOptions{MaxDepth=40});
            var root=doc.RootElement;
            if(String(root,"id")!=id)continue;
            if(Get(root,"error").ValueKind!=JsonValueKind.Undefined)
                throw new IOException("Snapcast: "+Display(String(Get(root,"error"),"message"),160));
            var result=Get(root,"result");if(result.ValueKind==JsonValueKind.Undefined)throw new IOException(I18n.Diagnostic("Snapcast response does not contain a result.", "e4def8543cc1"));
            return result.Clone();
        }
        throw new IOException(I18n.Diagnostic("Snapcast control response failed.", "d73e278dd428"));
    }
    internal static async Task<PrivateMediaView> SnapRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
    {
        using var wire=await Open(link,peer,profile.Port,allowed,token).ConfigureAwait(false);
        var root=Get(await SnapCall(wire,"Server.GetStatus",null,token).ConfigureAwait(false),"server");
        if(root.ValueKind!=JsonValueKind.Object)throw new IOException(I18n.Diagnostic("Snapcast server status is invalid.", "0b175464b1a0"));
        var entries=new List<PrivateMediaRow>();
        foreach(var group in ArrayOf(root,"groups"))
        {
            string id=Identity(group);if(id.Length==0)continue;
            string stream=Text(String(group,"stream_id"),512);
            entries.Add(new("group",id,Display(String(group,"name") is {Length:>0} name?name:"Group "+id),stream,Muted:Bool(group,"muted")));
            foreach(var client in ArrayOf(group,"clients"))
            {
                string clientId=Identity(client);if(clientId.Length==0)continue;
                var config=Get(client,"config");var volume=Get(config,"volume");
                string label=String(config,"name") is {Length:>0} overrideName?overrideName:String(Get(client,"host"),"name")??clientId;
                entries.Add(new("client",clientId,Display(label),Number(config,"latency") is int latency?latency.ToString(CultureInfo.InvariantCulture)+" ms":null,
                    id,Number(volume,"percent"),Bool(volume,"muted"),Bool(client,"connected")==true?"connected":"disconnected"));
            }
        }
        foreach(var stream in ArrayOf(root,"streams"))
        {
            string id=Identity(stream);if(id.Length==0)continue;
            var properties=Get(stream,"properties");var metadata=Get(properties,"metadata");
            entries.Add(new("stream",id,Display(String(metadata,"title")??id),Display(String(metadata,"album")),State:Display(String(stream,"status"))));
        }
        if(entries.Count>4096||entries.GroupBy(row=>(row.Type,row.Id)).Any(group=>group.Count()>1))
            throw new IOException(I18n.Diagnostic("Snapcast device list contains ambiguous entries.", "c93235069fe8"));
        return new(profile.Id,profile.Kind,"","connected",entries.ToArray(),Version:Display(String(Get(Get(root,"server"),"snapserver"),"version")));
    }
    private static PrivateMediaRow Target(PrivateMediaView review,PrivateMediaView fresh,string type,string? id)
    {
        var previous=review.Rows.SingleOrDefault(row=>row.Type==type&&row.Id==id);
        var current=fresh.Rows.SingleOrDefault(row=>row.Type==type&&row.Id==id);
        if(previous==null||current==null||previous.Name!=current.Name||previous.Parent!=current.Parent)
            throw new IOException(I18n.Diagnostic("The confirmed media device or media element is no longer available.", "a6090e21af3e"));
        return current;
    }
    private static int Range(int? value,int minimum,int maximum)=>value>=minimum&&value<=maximum?value.Value:
        throw new FormatException(I18n.Diagnostic("Check the value for media control.", "db07fe481a7b"));
    private static bool Toggle(bool? value)=>value??throw new FormatException(I18n.Diagnostic("Specify the desired on- or off-mode.", "61f1971d64f3"));
    internal static async Task SnapApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        string method;object parameters;
        switch(request.Action)
        {
            case "volume":case "mute":
            {
                var client=Target(review,fresh,"client",request.Target);
                method="Client.SetVolume";
                parameters=new{id=client.Id,volume=new{percent=request.Action=="volume"?Range(request.Value,0,100):client.Volume??100,
                    muted=request.Action=="mute"?request.Enabled??throw new FormatException(I18n.Diagnostic("Select muting.", "6fdc82b05494")):client.Muted??false}};
                break;
            }
            case "latency":
            {
                var client=Target(review,fresh,"client",request.Target);method="Client.SetLatency";
                parameters=new{id=client.Id,latency=Range(request.Value,-1000,1000)};break;
            }
            case "client-name":case "group-name":
            {
                bool group=request.Action=="group-name";var target=Target(review,fresh,group?"group":"client",request.Target);
                method=group?"Group.SetName":"Client.SetName";parameters=new{id=target.Id,name=Text(request.Choice,100)};break;
            }
            case "group-mute":
            {
                var group=Target(review,fresh,"group",request.Target);method="Group.SetMute";
                parameters=new{id=group.Id,mute=request.Enabled??throw new FormatException(I18n.Diagnostic("Select muting.", "6fdc82b05494"))};break;
            }
            case "group-stream":
            {
                var group=Target(review,fresh,"group",request.Target);var stream=Target(review,fresh,"stream",request.Choice);
                method="Group.SetStream";parameters=new{id=group.Id,stream_id=stream.Id};break;
            }
            case "group-add-client":
            {
                var group=Target(review,fresh,"group",request.Target);var client=Target(review,fresh,"client",request.Choice);
                var members=fresh.Rows.Where(row=>row.Type=="client"&&row.Parent==group.Id).Select(row=>row.Id).Append(client.Id).Distinct().ToArray();
                method="Group.SetClients";parameters=new{id=group.Id,clients=members};break;
            }
            case "play":case "pause":case "stop":case "next":case "previous":case "seek":
            {
                var stream=Target(review,fresh,"stream",request.Target);method="Stream.Control";
                parameters=new{id=stream.Id,command=request.Action=="seek"?"setPosition":request.Action,
                    @params=request.Action=="seek"?(object)new{position=Range(request.Value,0,86400)}:new object()};break;
            }
            default:throw new FormatException(I18n.Diagnostic("This snapcast action is not available.", "f8e46668051c"));
        }
        if(!allowed())throw new IOException(I18n.Diagnostic("Snapcast control has been revoked.", "673e8b8c7cc1"));
        using var wire=await Open(link,peer,profile.Port,allowed,token).ConfigureAwait(false);
        _=await SnapCall(wire,method,parameters,token).ConfigureAwait(false);
    }
    private static string MpdQuote(string value)=>"\""+Text(value,2048).Replace("\\","\\\\").Replace("\"","\\\"")+"\"";
    private static async Task<PrivateMediaLines> MpdOpen(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
    {
        var wire=await Open(link,peer,profile.Port,allowed,token).ConfigureAwait(false);
        try
        {
            string first=await wire.Read(256,token).ConfigureAwait(false);if(!first.StartsWith("OK MPD ",StringComparison.Ordinal))throw new IOException("Invalid MPD protocol identifier.");
            if(profile.Password.Length>0)_=await MpdCall(wire,"password "+MpdQuote(profile.Password),token).ConfigureAwait(false);
            return wire;
        }
        catch{wire.Dispose();throw;}
    }
    private static async Task<List<(string Key,string Value)>> MpdCall(PrivateMediaLines wire,string command,CancellationToken token)
    {
        await wire.Write(command,token).ConfigureAwait(false);
        var rows=new List<(string,string)>();int bytes=0;
        for(int i=0;i<65536;i++)
        {
            string line=await wire.Read(16384,token).ConfigureAwait(false);bytes=checked(bytes+line.Length);
            if(bytes>4194304)throw new IOException(I18n.Diagnostic("MPD response is too big.", "7914b89f9f18"));
            if(line=="OK")return rows;
            if(line.StartsWith("ACK ",StringComparison.Ordinal))throw new IOException("MPD: "+Display(line,180));
            int separator=line.IndexOf(": ",StringComparison.Ordinal);
            if(separator<=0)throw new IOException(I18n.Diagnostic("Invalid MPD response.", "76efbbe1ee71"));
            rows.Add((line[..separator],line[(separator+2)..]));
        }
        throw new IOException(I18n.Diagnostic("MPD response has too many lines.", "4b2e0e08282f"));
    }
    private static string? Tag(IEnumerable<(string Key,string Value)> fields,string name)=>fields.FirstOrDefault(item=>item.Key.Equals(name,StringComparison.OrdinalIgnoreCase)).Value;
    private static PrivateMediaRow[] MpdRows(List<(string Key,string Value)> fields,bool queue)
    {
        var list=new List<PrivateMediaRow>();List<(string Key,string Value)> current=[];
        void Add()
        {
            if(current.Count==0)return;
            var first=current[0];string path=Text(first.Value,2048);if(path.Length==0)return;
            bool remote=Uri.TryCreate(path,UriKind.Absolute,out _)||path.StartsWith('/');
            if(!remote)path=PathName(path)??"";
            string type=queue?"queue":remote?"remote-track":first.Key;
            string id=queue?Text(Tag(current,"Id"),64):remote?"remote-"+TvLibrary.Hash(path):path;
            if(id.Length==0||queue&&!id.All(char.IsAsciiDigit))throw new IOException(I18n.Diagnostic("Invalid MPD queue ID.", "950ba4e4e100"));
            list.Add(new(type,id,Display(Tag(current,"Title")??(remote?"Removed stream":path.Split('/')[^1])),remote?"Removed stream":path,DurationMs:Milliseconds(Tag(current,"duration")??Tag(current,"Time")),
                Artist:Display(Tag(current,"Artist")),Album:Display(Tag(current,"Album"))));
        }
        foreach(var field in fields)
        {
            if(field.Key is "file" or "directory" or "playlist")
            {Add();current=[];}
            if(current.Count>0||field.Key is "file" or "directory" or "playlist")current.Add(field);
        }
        Add();if(list.Count>4096)throw new IOException(I18n.Diagnostic("MPD library contains too many hits. Choose a subfolder or search term.", "3102f9d3a94f"));
        return list.ToArray();
    }
    internal static async Task<PrivateMediaView> MpdRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,
        PrivateMediaBrowseRequest request,Func<bool> allowed,CancellationToken token)
    {
        using var wire=await MpdOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        var status=await MpdCall(wire,"status",token).ConfigureAwait(false);
        string? path=PathName(request.Path);string query=Text(request.Query,192);
        PrivateMediaRow[] queue=[],library;
        if(query.Length>0&&request.SearchLimit is int limit)
        {
            string command="search any "+MpdQuote(query);
            List<(string Key,string Value)> fields;
            try
            {
                string window="0:"+Math.Clamp(limit,2,65).ToString(CultureInfo.InvariantCulture);
                fields=await MpdCall(wire,command+" window "+MpdQuote(window),token).ConfigureAwait(false);
            }
            catch(IOException error)when(error.Message.StartsWith("MPD: ACK [2@0] {search}",StringComparison.Ordinal))
            {
                // Older daemons can reject the window parameter. Keep the
                // existing bounded response parser for their legacy search.
                fields=await MpdCall(wire,command,token).ConfigureAwait(false);
            }
            library=MpdRows(fields,false).Take(limit).ToArray();
        }
        else
        {
            queue=MpdRows(await MpdCall(wire,"playlistinfo",token).ConfigureAwait(false),true);
            library=MpdRows(await MpdCall(wire,query.Length>0?"search any "+MpdQuote(query):path!=null?"lsinfo "+MpdQuote(path):"lsinfo",token).ConfigureAwait(false),false);
        }
        string? current=Tag(status,"songid");
        int? volume=Int(Tag(status,"volume"));
        return new(profile.Id,profile.Kind,"",Tag(status,"state")??"unknown",queue.Concat(library).ToArray(),path,query,
            Current:current,Volume:volume is >=0 and <=100?volume:null,PositionMs:Milliseconds(Tag(status,"elapsed")));
    }
    internal static async Task MpdApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        string command=request.Action switch
        {
            "play"=>request.Target==null?"play":"playid "+Target(review,fresh,"queue",request.Target).Id,
            "pause"=>"pause 1","resume"=>"pause 0","stop"=>"stop","next"=>"next","previous"=>"previous",
            "volume"=>"setvol "+Range(request.Value,0,100).ToString(CultureInfo.InvariantCulture),
            "seek"=>"seekcur "+Range(request.Value,0,86400).ToString(CultureInfo.InvariantCulture),
            "add"=>"add "+MpdQuote(Target(review,fresh,"file",request.Target).Id),
            "load-playlist"=>"load "+MpdQuote(Target(review,fresh,"playlist",request.Target).Id),
            "remove"=>"deleteid "+Target(review,fresh,"queue",request.Target).Id,
            "repeat"=>"repeat "+(Toggle(request.Enabled)?"1":"0"),"random"=>"random "+(Toggle(request.Enabled)?"1":"0"),
            "single"=>"single "+(Toggle(request.Enabled)?"1":"0"),"consume"=>"consume "+(Toggle(request.Enabled)?"1":"0"),
            _=>throw new FormatException(I18n.Diagnostic("This MPD action is not available.", "fd1a2e5a4757"))
        };
        if(!allowed())throw new IOException(I18n.Diagnostic("MPD control has been revoked.", "1f4b714ad721"));
        using var wire=await MpdOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        _=await MpdCall(wire,command,token).ConfigureAwait(false);
    }
    private static HttpClient Http(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed)
    {
        OfflineTestGuard.RequireLive("Selected local HTTP media control");
        return new(new SocketsHttpHandler
        {
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(5),
            ConnectCallback=async(context,token)=>
            {
                if(!allowed()||context.DnsEndPoint.Port!=profile.Port||!IPAddress.TryParse(context.DnsEndPoint.Host.Replace("%25","%"),out var host)||!link.IsPeer(host,peer))
                    throw new IOException(I18n.Diagnostic("Local HTTP media counter has been changed.", "bc47ad4ddf40"));
                return await link.Connect(peer,profile.Port,token).ConfigureAwait(false);
            }
        }){Timeout=Timeout.InfiniteTimeSpan,BaseAddress=new UriBuilder("http",peer.ToString(),profile.Port).Uri};
    }
    private static async Task<byte[]> HttpRead(HttpClient client,string path,CancellationToken token,bool write=false,int maximum=2097152)
    {
        if(!path.StartsWith('/')||path.StartsWith("//",StringComparison.Ordinal)||path.Contains('\\'))throw new FormatException("Invalid local media path.");
        using var request=new HttpRequestMessage(write?HttpMethod.Post:HttpMethod.Get,path);
        if(write)request.Content=new ByteArrayContent([]);
        request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>maximum)throw new IOException(I18n.Diagnostic("The media response is too big.", "c4fd44a5a4ee"));
        await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await Torrent.ReadBounded(stream,maximum,token).ConfigureAwait(false);
    }
    private static XElement Xml(byte[] data)
    {
        using var input=new MemoryStream(data);using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2097152});
        return XDocument.Load(reader).Root??throw new IOException(I18n.Diagnostic("Blank XML response of the reproduction device.", "1852d228d19b"));
    }
    private static string? Element(XElement root,string name)=>root.Elements().FirstOrDefault(item=>item.Name.LocalName==name)?.Value;
    internal static async Task<PrivateMediaView> RokuRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
    {
        using var client=Http(profile,link,peer,allowed);
        var device=Xml(await HttpRead(client,"/query/device-info",token).ConfigureAwait(false));
        var apps=Xml(await HttpRead(client,"/query/apps",token).ConfigureAwait(false));
        var active=Xml(await HttpRead(client,"/query/active-app",token).ConfigureAwait(false));
        var rows=apps.Elements().Where(item=>item.Name.LocalName=="app").Take(1024).Select(item=>
            new PrivateMediaRow("app",Text(item.Attribute("id")?.Value,64),Display(item.Value),Display(item.Attribute("version")?.Value))).ToArray();
        if(rows.Any(row=>row.Id.Length==0)||rows.Select(item=>item.Id).Distinct().Count()!=rows.Length)throw new IOException(I18n.Diagnostic("Unclear Roku application list.", "8ef2646ed9bf"));
        string? current=active.Elements().FirstOrDefault(item=>item.Name.LocalName=="app")?.Attribute("id")?.Value;
        var identity=Text(Element(device,"serial-number")??Element(device,"device-id"),128);
        rows=[new("device",identity.Length>0?identity:profile.Peer,Display(Element(device,"user-device-name")??Element(device,"model-name")),
            Display(Element(device,"model-number"))),..rows];
        return new(profile.Id,profile.Kind,"",Display(Element(device,"power-mode")),rows,Version:Display(Element(device,"software-version")),Current:current);
    }
    private static readonly HashSet<string> RokuKeys=new(StringComparer.OrdinalIgnoreCase)
    {"Home","Rev","Fwd","Play","Select","Left","Right","Down","Up","Back","InstantReplay","Info","Backspace","Enter","VolumeDown","VolumeMute",
      "VolumeUp","PowerOff","PowerOn","ChannelUp","ChannelDown","InputTuner","InputHDMI1","InputHDMI2","InputHDMI3","InputHDMI4","InputAV1"};
    internal static async Task RokuApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        var device=review.Rows.Single(row=>row.Type=="device");_=Target(review,fresh,"device",device.Id);
        string path;
        if(request.Action=="key")
        {
            string key=Text(request.Choice,32);
            if(!RokuKeys.TryGetValue(key,out string? canonical))throw new FormatException(I18n.Diagnostic("Unsupported Roku button.", "323ea5a095f4"));
            path="/keypress/"+canonical;
        }
        else if(request.Action=="launch")
        {
            var app=Target(review,fresh,"app",request.Target);
            if(!app.Id.All(character=>char.IsAsciiLetterOrDigit(character)||character is '-' or '_'))throw new FormatException(I18n.Diagnostic("Invalid Roku App ID.", "7d5abd5c1ceb"));
            path="/launch/"+Uri.EscapeDataString(app.Id);
        }
        else throw new FormatException(I18n.Diagnostic("This Roku action is not available.", "d25bb47e74e6"));
        if(!allowed())throw new IOException(I18n.Diagnostic("Roku control was revoked.", "df841ac62ebf"));
        using var client=Http(profile,link,peer,allowed);_=await HttpRead(client,path,token,true,65536).ConfigureAwait(false);
    }
}
