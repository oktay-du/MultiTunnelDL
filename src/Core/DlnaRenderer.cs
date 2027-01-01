using System.Net;
using System.Net.Sockets;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static class DlnaRenderer
{
    private static readonly XNamespace Soap="http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Transport="urn:schemas-upnp-org:service:AVTransport:1";
    private const string ManagerType="urn:schemas-upnp-org:service:ConnectionManager:";
    private sealed record PositionInfo(string Track,string Uri,double? Position,double? Duration);
    private sealed record RenderingInfo(Uri Endpoint,string ServiceType,int Volume);

    internal static Uri ControlUrl(string value)
    {
        if(value.Length>2048 || value.Any(char.IsControl) || !Uri.TryCreate(value,UriKind.Absolute,out var uri) ||
            uri.Scheme!="http" || uri.UserInfo!="" || uri.Query!="" || uri.Fragment!="" || uri.Port is <1 or >65535 ||
            !IPAddress.TryParse(uri.IdnHost,out var ip) || !TunerConfig.PrivateAddress(ip) || uri.AbsolutePath=="/" ||
            uri.AbsoluteUri.Contains("%0d",StringComparison.OrdinalIgnoreCase) || uri.AbsoluteUri.Contains("%0a",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Specify the AVTransport control address of an explicitly selected DLNA device with a private IPv4 address.", "62016f510e05"));
        return uri;
    }

    private static HttpClient Client(Uri address,LocalTheaterBinding? binding)=>LocalTheaterTransport.Open(address,binding);

    internal static DlnaCapabilitySource CapabilitySource(Uri control,DlnaCapabilitySource source)
    {
        if(source.Kind is not ("description" or "connection-manager") ||
            !LocalTheaterTransport.Address(source.Url,out var address) || address.Scheme!="http" ||
            !IPAddress.Parse(address.IdnHost).Equals(IPAddress.Parse(control.IdnHost)))
            throw new FormatException(I18n.Diagnostic("Provide a private device description or ConnectionManager address of the same DLNA IP.", "30d2e10ed650"));
        return new(source.Kind,address.AbsoluteUri);
    }

    private static Task<XElement> Call(HttpClient client,Uri address,string action,CancellationToken token,
        params (string Key,string Value)[] arguments)=>ServiceCall(client,address,Transport,action,token,true,arguments);

    internal static async Task<XElement> ServiceCall(HttpClient client,Uri address,XNamespace service,string action,
        CancellationToken token,bool instance,params (string Key,string Value)[] arguments)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        token=timeout.Token;
        var body=new XElement(Soap+"Envelope",new XElement(Soap+"Body",new XElement(service+action,
            instance?new XElement("InstanceID","0"):null,arguments.Select(x=>new XElement(x.Key,x.Value)))));
        using var request=new HttpRequestMessage(HttpMethod.Post,address);
        request.Headers.TryAddWithoutValidation("SOAPACTION","\""+service+"#"+action+"\"");
        request.Content=new StringContent(body.ToString(SaveOptions.DisableFormatting),Encoding.UTF8,"text/xml");
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(reply.StatusCode!=HttpStatusCode.OK)
            throw new IOException($"{I18n.Diagnostic("DLNA device reports HTTP", "bf7ec6a3bbaa")} {(int)reply.StatusCode}.");
        await using var stream=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] bytes=await Torrent.ReadBounded(stream,256*1024,token).ConfigureAwait(false);
        using var memory=new MemoryStream(bytes,false);
        using var reader=XmlReader.Create(memory,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=256*1024});
        var response=XDocument.Load(reader).Root?.Element(Soap+"Body")?.Element(service+(action+"Response"));
        return response??throw new IOException(I18n.Diagnostic("The DLNA device did not confirm the control command.", "b6a0d6960f4d"));
    }

    internal static async Task<TheaterPage> List(Service service,CancellationToken token)
    {
        var address=ControlUrl(service.Url);
        using var client=Client(address,service.TheaterBinding);
        var state=await Call(client,address,"GetTransportInfo",token).ConfigureAwait(false);
        string status=TvLibrary.Title(state.Elements().FirstOrDefault(x=>x.Name.LocalName=="CurrentTransportState")?.Value,80);
        string[] actions=["play","pause","resume","stop"];
        bool reported=false;
        bool seekReported=false;
        try
        {
            using var actionsLimit=CancellationTokenSource.CreateLinkedTokenSource(token);
            actionsLimit.CancelAfter(TimeSpan.FromSeconds(7));
            var available=await Call(client,address,"GetCurrentTransportActions",actionsLimit.Token).ConfigureAwait(false);
            string raw=available.Elements().FirstOrDefault(x=>x.Name.LocalName=="Actions")?.Value??"";
            var supported=raw.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var list=new List<string>{"play"};
            if(supported.Contains("Play"))list.Add("resume");
            if(supported.Contains("Pause"))list.Add("pause");
            if(supported.Contains("Stop"))list.Add("stop");
            seekReported=supported.Contains("Seek");
            actions=list.ToArray();reported=true;
        }
        catch(Exception e) when(!token.IsCancellationRequested && (e is IOException or HttpRequestException or OperationCanceledException)){}
        var position=await ReadPosition(client,address,token).ConfigureAwait(false);
        var rendering=await ReadRendering(service,address,token).ConfigureAwait(false);
        var availableActions=actions.ToList();
        if(seekReported&&position?.Duration is >0&&position.Uri.Length>0)availableActions.Add("seek");
        if(rendering!=null)availableActions.Add("volume");
        string? revision=position?.Uri.Length>0||rendering!=null?ControlRevision(position,rendering):null;
        var capabilities=await ReadCapabilities(service,address,token).ConfigureAwait(false);
        return new([new("dlna",service.Name,status==""?"Ready":status,availableActions.ToArray(),
            AcceptsStation:true,PlaybackMode:"Public streams and local media",ActionsReported:reported,AcceptsLocal:true,
            Capabilities:capabilities,ControlRevision:revision,PositionSeconds:position?.Position,DurationSeconds:position?.Duration,
            VolumePercent:rendering?.Volume)],[],"dlna");
    }

    private static double? ParseTime(string value)
    {
        var parts=value.Split(':');
        if(parts.Length!=3||!int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out int hours)||
            !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int minutes)||minutes>59||
            !double.TryParse(parts[2],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double seconds)||seconds is <0 or >=60)
            return null;
        double total=hours*3600d+minutes*60d+seconds;
        return double.IsFinite(total)&&total<=604800?total:null;
    }
    private static async Task<PositionInfo?> ReadPosition(HttpClient client,Uri address,CancellationToken token)
    {
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            var position=await Call(client,address,"GetPositionInfo",limit.Token).ConfigureAwait(false);
            string uri=Field(position,"TrackURI");
            if(uri.Length>8192||uri=="NOT_IMPLEMENTED")uri="";
            return new(Field(position,"Track"),uri,ParseTime(Field(position,"RelTime")),ParseTime(Field(position,"TrackDuration")));
        }
        catch(Exception error)when(!token.IsCancellationRequested&&error is (IOException or HttpRequestException or OperationCanceledException or XmlException)){return null;}
    }
    private static async Task<RenderingInfo?> ReadRendering(Service service,Uri control,CancellationToken token)
    {
        if(service.DlnaInfo is not {Kind:"description"} source)return null;
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(7));
            var descriptor=CapabilitySource(control,source);
            var description=new Uri(descriptor.Url);
            var root=await ReadDescription(description,service.TheaterBinding,limit.Token).ConfigureAwait(false);
            Uri basis=DeviceBase(root,description);
            foreach(var device in root.Descendants().Where(value=>value.Name.LocalName=="device").Take(64))
            {
                var services=device.Elements().FirstOrDefault(value=>value.Name.LocalName=="serviceList")?.Elements()
                    .Where(value=>value.Name.LocalName=="service").Take(64).ToArray()??[];
                if(!services.Any(item=>(Field(item,"serviceType") is "urn:schemas-upnp-org:service:AVTransport:1" or
                    "urn:schemas-upnp-org:service:AVTransport:2" or "urn:schemas-upnp-org:service:AVTransport:3")&&
                    ServiceEndpoint(basis,item)==control))continue;
                var candidates=services.Where(item=>Field(item,"serviceType") is "urn:schemas-upnp-org:service:RenderingControl:1" or
                    "urn:schemas-upnp-org:service:RenderingControl:2" or "urn:schemas-upnp-org:service:RenderingControl:3").ToArray();
                if(candidates.Length!=1||ServiceEndpoint(basis,candidates[0]) is not {} endpoint)return null;
                string type=Field(candidates[0],"serviceType");
                using var client=Client(endpoint,service.TheaterBinding);
                var result=await ServiceCall(client,endpoint,XNamespace.Get(type),"GetVolume",limit.Token,true,("Channel","Master"))
                    .ConfigureAwait(false);
                return int.TryParse(Field(result,"CurrentVolume"),NumberStyles.None,CultureInfo.InvariantCulture,out int volume)&&volume is >=0 and <=100?
                    new(endpoint,type,volume):null;
            }
        }
        catch(Exception error)when(!token.IsCancellationRequested&&error is (IOException or FormatException or HttpRequestException or OperationCanceledException or XmlException)){}
        return null;
    }
    private static string ControlRevision(PositionInfo? position,RenderingInfo? rendering)=>TvLibrary.Hash(
        (position?.Track??"")+"\n"+(position?.Uri??"")+"\n"+(position?.Duration?.ToString(CultureInfo.InvariantCulture)??"")+"\n"+
        (rendering?.Endpoint.AbsoluteUri??"")+"\n"+(rendering?.ServiceType??""));

    private static async Task<TheaterReceiverCapabilities> ReadCapabilities(Service service,Uri control,CancellationToken token)
    {
        if(service.DlnaInfo==null)return TheaterCapabilities.Unknown("DLNA",status:"No format address set up.");
        try
        {
            var source=CapabilitySource(control,service.DlnaInfo);
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            Uri endpoint=new(source.Url);
            string serviceType=ManagerType+"1";
            string? model=null;
            if(source.Kind=="description")
            {
                var descriptor=await DescribeDevice(endpoint,control,limit.Token,service.TheaterBinding).ConfigureAwait(false);
                endpoint=descriptor.Endpoint;serviceType=descriptor.ServiceType;model=descriptor.Model;
            }
            using var client=Client(endpoint,service.TheaterBinding);
            var result=await ServiceCall(client,endpoint,XNamespace.Get(serviceType),"GetProtocolInfo",limit.Token,false)
                .ConfigureAwait(false);
            string? sink=result.Elements().FirstOrDefault(x=>x.Name.LocalName=="Sink")?.Value;
            if(sink==null)throw new IOException(I18n.Diagnostic("DLNA does not report sink formats.", "b4722c6f8af8"));
            var formats=ParseFormats(sink);
            if(!string.IsNullOrWhiteSpace(sink) && formats.Length==0)
                throw new IOException(I18n.Diagnostic("The reported reception formats are not understandable.", "4ae5fb463017"));
            return new("DLNA ConnectionManager",true,formats,TheaterCapabilities.MediaTypes(formats),[],model,
                formats.Length==0?"No supported reception formats reported.":null);
        }
        catch(Exception error) when(!token.IsCancellationRequested &&
            error is FormatException or IOException or HttpRequestException or XmlException or OperationCanceledException)
        {return TheaterCapabilities.Unknown("DLNA ConnectionManager",status:"Receiving formats could not be read.");}
    }
    private sealed record DeviceDescriptor(Uri Endpoint,string ServiceType,string? Model);
    internal static async Task<XElement> ReadDescription(Uri description,LocalTheaterBinding? binding,CancellationToken token)
    {
        using var client=Client(description,binding);
        using var request=new HttpRequestMessage(HttpMethod.Get,description);
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        await using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] bytes=await Torrent.ReadBounded(input,256*1024,token).ConfigureAwait(false);
        using var memory=new MemoryStream(bytes,false);
        using var reader=XmlReader.Create(memory,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=256*1024});
        return XDocument.Load(reader).Root??throw new IOException(I18n.Diagnostic("No DLNA device description.", "41408bbc334d"));
    }
    internal static string Field(XElement parent,string key)=>parent.Elements().FirstOrDefault(child=>child.Name.LocalName==key)?.Value.Trim()??"";
    internal static Uri DeviceBase(XElement root,Uri description)
    {
        Uri basis=description;
        string urlBase=Field(root,"URLBase");
        if(urlBase.Length!=0)
        {
            if(!LocalTheaterTransport.Address(urlBase,out basis) || basis.Scheme!="http" || basis.IdnHost!=description.IdnHost)
                throw new IOException(I18n.Diagnostic("The device description refers to another computer.", "0513c7633d2d"));
        }
        return basis;
    }
    internal static Uri? ServiceEndpoint(Uri basis,XElement element)
    {
        string location=Field(element,"controlURL");
        if(location.Length==0 || !Uri.TryCreate(basis,location,out var resolved) ||
            !LocalTheaterTransport.Address(resolved.AbsoluteUri,out var valid) || valid.Scheme!="http" || valid.IdnHost!=basis.IdnHost)
            return null;
        return valid;
    }
    internal static async Task<DiscoveredTheaterEndpoint[]> DescribeRenderers(Uri description,LocalTheaterBinding binding,CancellationToken token)
    {
        var root=await ReadDescription(description,binding,token).ConfigureAwait(false);
        Uri basis=DeviceBase(root,description);
        var result=new List<DiscoveredTheaterEndpoint>();
        foreach(var device in root.Descendants().Where(x=>x.Name.LocalName=="device").Take(64))
        {
            var services=device.Elements().FirstOrDefault(x=>x.Name.LocalName=="serviceList")?.Elements()
                .Where(x=>x.Name.LocalName=="service").Take(64).ToArray()??[];
            foreach(var service in services.Where(s=>Field(s,"serviceType") is "urn:schemas-upnp-org:service:AVTransport:1" or
                "urn:schemas-upnp-org:service:AVTransport:2"))
            {
                var endpoint=ServiceEndpoint(basis,service);
                if(endpoint==null||endpoint.AbsolutePath=="/")continue;
                string name=TvLibrary.Title(Field(device,"friendlyName"),80);
                result.Add(new(name.Length>0?name:"DLNA apparatus","dlna",endpoint.AbsoluteUri,binding,
                    new("description",description.AbsoluteUri)));
            }
        }
        return result.DistinctBy(item=>item.Url).Take(32).ToArray();
    }
    private static async Task<DeviceDescriptor> DescribeDevice(Uri description,Uri control,CancellationToken token,LocalTheaterBinding? binding)
    {
        var root=await ReadDescription(description,binding,token).ConfigureAwait(false);
        Uri basis=DeviceBase(root,description);
        Uri? Endpoint(XElement element)=>ServiceEndpoint(basis,element);
        foreach(var device in root.Descendants().Where(x=>x.Name.LocalName=="device").Take(64))
        {
            var services=device.Elements().FirstOrDefault(x=>x.Name.LocalName=="serviceList")?.Elements()
                .Where(x=>x.Name.LocalName=="service").Take(64).ToArray()??[];
            if(!services.Any(s=>(Field(s,"serviceType") is "urn:schemas-upnp-org:service:AVTransport:1" or
                "urn:schemas-upnp-org:service:AVTransport:2") && Endpoint(s)==control))continue;
            var candidates=services.Where(s=>Field(s,"serviceType")==ManagerType+"1" || Field(s,"serviceType")==ManagerType+"2").ToArray();
            if(candidates.Length!=1 || Endpoint(candidates[0]) is not {} manager)
                throw new IOException(I18n.Diagnostic("The device description does not contain a unique ConnectionManager.", "f365d5df41e0"));
            string model=TvLibrary.Title(Field(device,"modelName"),120);
            return new(manager,Field(candidates[0],"serviceType"),model==""?null:model);
        }
        throw new IOException(I18n.Diagnostic("The device description does not belong to the stored AVTransport address.", "2ea757f1ac57"));
    }

    internal static TheaterReceiverFormat[] ParseFormats(string value)
    {
        if(value.Length>200000)throw new IOException(I18n.Diagnostic("The DLNA format list is too large.", "ba993ba9e4b8"));
        var formats=new HashSet<TheaterReceiverFormat>();
        foreach(string row in value.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Take(1024))
        {
            var parts=row.Split(':',4);
            if(parts.Length!=4)continue;
            string protocol=parts[0].Trim().ToLowerInvariant(),mime=parts[2].Trim().ToLowerInvariant();
            if(protocol.Length is <1 or >32 || !protocol.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                mime.Length is <1 or >120 || !mime.All(c=>char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '+' or '.' or '*' or '_') ||
                mime!="*" && !mime.Contains('/'))continue;
            string? profile=null;bool? bytes=null,time=null;
            foreach(string field in parts[3].Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
            {
                if(field.StartsWith("DLNA.ORG_PN=",StringComparison.OrdinalIgnoreCase))
                {
                    string name=field["DLNA.ORG_PN=".Length..];
                    if(name.Length is >0 and <=80 && name.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))profile=name;
                }
                if(field.StartsWith("DLNA.ORG_OP=",StringComparison.OrdinalIgnoreCase) && field.Length=="DLNA.ORG_OP=".Length+2 &&
                    field[^2] is '0' or '1' && field[^1] is '0' or '1')
                {time=field[^2]=='1';bytes=field[^1]=='1';}
            }
            formats.Add(new(protocol,mime,profile,bytes,time));
            if(formats.Count>=512)break;
        }
        return formats.OrderBy(x=>x.Protocol,StringComparer.Ordinal).ThenBy(x=>x.Mime,StringComparer.Ordinal)
            .ThenBy(x=>x.Profile,StringComparer.Ordinal).ToArray();
    }
    internal static async Task<bool> SendLocalMedia(Service service,Uri media,string title,string mime,CancellationToken token)
    {
        var address=ControlUrl(service.Url);
        if(media.Scheme!="http" || !IPAddress.TryParse(media.IdnHost,out var local) || !TunerConfig.PrivateAddress(local) ||
            local.Equals(IPAddress.Parse(address.IdnHost)) || !media.AbsolutePath.StartsWith("/media/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Invalid local media delivery.", "e8f400677871"));
        using var client=Client(address,service.TheaterBinding);
        XNamespace didl="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/";
        XNamespace dc="http://purl.org/dc/elements/1.1/";
        XNamespace upnp="urn:schemas-upnp-org:metadata-1-0/upnp/";
        var description=new XElement(didl+"DIDL-Lite",new XAttribute(XNamespace.Xmlns+"dc",dc),new XAttribute(XNamespace.Xmlns+"upnp",upnp),
            new XElement(didl+"item",new XAttribute("id","1"),new XAttribute("parentID","0"),new XAttribute("restricted","1"),
                new XElement(dc+"title",title),new XElement(upnp+"class",mime.StartsWith("audio/",StringComparison.Ordinal)?
                    "object.item.audioItem.musicTrack":mime.StartsWith("image/",StringComparison.Ordinal)?
                    "object.item.imageItem.photo":"object.item.videoItem"),
                new XElement(didl+"res",new XAttribute("protocolInfo","http-get:*:"+mime+":*"),media.AbsoluteUri)));
        await Call(client,address,"SetAVTransportURI",token,("CurrentURI",media.AbsoluteUri),
            ("CurrentURIMetaData",description.ToString(SaveOptions.DisableFormatting))).ConfigureAwait(false);
        await Call(client,address,"Play",token,("Speed","1")).ConfigureAwait(false);
        return true;
    }
    internal static async Task<bool> Send(Service service,TheaterAction input,TvLine? station,CancellationToken token)
    {
        if(input.Device!="dlna" || !input.Confirm || input.Command is not ("play" or "pause" or "resume" or "stop" or "seek" or "volume"))
            throw new FormatException(I18n.Diagnostic("Select the DLNA device and playback action explicitly.", "0f66c2c4e574"));
        var address=ControlUrl(service.Url);
        using var client=Client(address,service.TheaterBinding);
        if(input.Command is "seek" or "volume")
        {
            var position=await ReadPosition(client,address,token).ConfigureAwait(false);
            var rendering=await ReadRendering(service,address,token).ConfigureAwait(false);
            if(input.ControlRevision==null||input.ControlRevision!=ControlRevision(position,rendering))
                throw new FormatException(I18n.Diagnostic("The DLNA media session has been changed.", "f053f748dc2b"));
            if(input.Command=="seek")
            {
                if(position?.Duration is not double duration||position.Uri==""||input.SeekSeconds is not double seconds||
                    !double.IsFinite(seconds)||seconds<0||seconds>=duration)
                    throw new FormatException(I18n.Diagnostic("Select a valid playback position.", "ec2fb4be3413"));
                var current=await Call(client,address,"GetCurrentTransportActions",token).ConfigureAwait(false);
                if(!Field(current,"Actions").Split(',',StringSplitOptions.TrimEntries).Contains("Seek",StringComparer.OrdinalIgnoreCase))
                    throw new FormatException(I18n.Diagnostic("The DLNA receiver does not report time position control.", "7940f7bdca2b"));
                TimeSpan span=TimeSpan.FromSeconds(seconds);
                string target=FormattableString.Invariant($"{(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}");
                await Call(client,address,"Seek",token,("Unit","REL_TIME"),("Target",target)).ConfigureAwait(false);
            }
            else
            {
                if(rendering==null||input.VolumePercent is not (>=0 and <=100))
                    throw new FormatException(I18n.Diagnostic("The DLNA receiver does not report a suitable volume control.", "d239131146ca"));
                using var renderingClient=Client(rendering.Endpoint,service.TheaterBinding);
                await ServiceCall(renderingClient,rendering.Endpoint,XNamespace.Get(rendering.ServiceType),"SetVolume",token,true,
                    ("Channel","Master"),("DesiredVolume",input.VolumePercent.Value.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);
            }
            return true;
        }
        if(input.Command=="play")
        {
            if(station==null || !TvLibrary.Public(station.Url,out var media) || media.Query!="" || media.Fragment!="")
                throw new FormatException(I18n.Diagnostic("DLNA requires a public HTTPS stream address without access parameters.", "05f2a49b474f"));
            await Call(client,address,"SetAVTransportURI",token,("CurrentURI",media.AbsoluteUri),("CurrentURIMetaData",""))
                .ConfigureAwait(false);
        }
        if(input.Command is "play" or "resume")
            await Call(client,address,"Play",token,("Speed","1")).ConfigureAwait(false);
        else
            await Call(client,address,input.Command=="pause"?"Pause":"Stop",token).ConfigureAwait(false);
        return true;
    }
}
