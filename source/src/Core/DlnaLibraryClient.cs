using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record DlnaClientEndpoint(string Name,string Description,string Control,string Service,LocalTheaterBinding Binding,string? DeviceId=null);
public sealed record DlnaClientReview(string Description,LocalTheaterBinding Binding,bool Confirm=false);
public sealed record DlnaClientSelect(string Library,bool Confirm=false);
public sealed record DlnaClientBrowse(string Library,string ObjectId="0",int Start=0,int Count=32,string? Query=null,bool Confirm=false,
    string? ExpectedUpdateId=null);
public sealed record DlnaClientResource(string Url,string Mime,long? Bytes,string? Resolution,string? Duration,string Protocol);
public sealed record DlnaClientItem(string Id,string Name,bool Container,string Kind,string? Artist,string? Album,string? Description,
    DlnaClientResource[] Resources,string? Genre=null,string? Date=null,string? ArtworkUrl=null,string? Director=null);
public sealed record DlnaClientPage(string Library,string Revision,string ObjectId,int Start,int Returned,int Total,string UpdateId,
    DlnaClientItem[] Items,bool More,string? Query=null,bool CatalogChanged=false);
public sealed record DlnaClientLibrary(string Id,DlnaClientEndpoint Endpoint,string[] SearchFields,string[] SortFields);
public sealed record DlnaClientDownload(string Library,string Revision,string Item,int Resource,string Directory,string FileName,
    long MaximumBytes,bool Confirm=false);
public sealed record DlnaClientPlay(string Library,string Revision,string Item,int Resource,long MaximumBytes=1099511627776,bool Confirm=false);
public sealed record DlnaClientArtworkRequest(string Library,string Revision,string Item,bool Confirm=false,string? Output=null);
public sealed record DlnaClientArtworkResult(string Library,string Item,string Mime,long Bytes,string Sha256,string? File=null);
public sealed record DlnaClientVersionRequest(string Library,string? Expected=null,bool Confirm=false);
public sealed record DlnaClientVersionStatus(string Library,string UpdateId,bool Changed);
public sealed record DlnaSavedLibrary(string Id,string Name,DlnaClientEndpoint Endpoint,DateTimeOffset Updated);
public sealed record DlnaSaveLibrary(string Library,string Name,string? Id=null,bool Confirm=false);
public sealed record DlnaOpenLibrary(string Id,bool Confirm=false);
public sealed record DlnaSearchRequest(string[] Libraries,string Query,int Count=32,bool Confirm=false);
public sealed record DlnaSearchPage(DlnaClientPage Page,string[] Matches);
public sealed record DlnaSearchResult(string Id,string Name,DlnaClientLibrary? Library,DlnaSearchPage[] Pages,bool More=false,string? Issue=null);
internal sealed record DlnaClientPlayLaunch(string Root,DlnaClientPlay Request,string Title,string Mime)
{
    internal bool Image=>DlnaLibraryClient.ImageMime(Mime);
}

internal static class DlnaLibraryClient
{
    private const string ContentType="urn:schemas-upnp-org:service:ContentDirectory:";
    private static readonly XNamespace Didl="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/";
    private static readonly XNamespace Dc="http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Upnp="urn:schemas-upnp-org:metadata-1-0/upnp/";
    internal static Uri Description(string value)
    {
        if(!LocalTheaterTransport.Address(value,out var uri)||uri.Scheme!="http"||uri.AbsolutePath=="/"||
            !IPAddress.TryParse(uri.IdnHost,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
            throw new FormatException(I18n.Diagnostic("Enter the local HTTP device description of a DLNA library.", "a0424fb73dc0"));
        return uri;
    }
    internal static async Task<DlnaClientEndpoint[]> Describe(DlnaClientReview request,Func<bool> allowed,CancellationToken token)
    {
        var address=Description(request.Description);
        var link=LocalTheaterTransport.Link(address,request.Binding)??throw new FormatException(I18n.Diagnostic("Select a local adapter.", "acd80439d2b0"));
        link.RequireAvailable();
        if(!allowed())throw new IOException(I18n.Diagnostic("Access to the DLNA library has been revoked.", "b30e36c53860"));
        var root=await DlnaRenderer.ReadDescription(address,request.Binding,token).ConfigureAwait(false);
        var basis=DlnaRenderer.DeviceBase(root,address);
        var result=new List<DlnaClientEndpoint>();
        foreach(var device in root.Descendants().Where(x=>x.Name.LocalName=="device").Take(64))
        {
            string name=TvLibrary.Title(DlnaRenderer.Field(device,"friendlyName"),100);
            string udn=DlnaRenderer.Field(device,"UDN");
            string? deviceId=udn.Length is >0 and <=256&&!udn.Any(char.IsControl)?udn:null;
            foreach(var service in device.Elements().FirstOrDefault(x=>x.Name.LocalName=="serviceList")?.Elements().Take(64)??[])
            {
                string type=DlnaRenderer.Field(service,"serviceType");
                if(!type.StartsWith(ContentType,StringComparison.Ordinal)||type[ContentType.Length..] is not ("1" or "2" or "3" or "4"))continue;
                var endpoint=DlnaRenderer.ServiceEndpoint(basis,service);
                if(endpoint==null)continue;
                result.Add(new(name.Length==0?"DLNA library":name,address.AbsoluteUri,endpoint.AbsoluteUri,type,request.Binding,deviceId));
            }
        }
        return result.DistinctBy(x=>(x.Control,x.Service)).Take(32).ToArray();
    }
    private static async Task<XElement> Call(DlnaClientEndpoint endpoint,string action,Func<bool> allowed,CancellationToken token,
        params (string Key,string Value)[] arguments)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Access to the DLNA library has been revoked.", "b30e36c53860"));
        var address=new Uri(endpoint.Control);
        using var client=LocalTheaterTransport.Open(address,endpoint.Binding);
        var result=await DlnaRenderer.ServiceCall(client,address,XNamespace.Get(endpoint.Service),action,token,false,arguments).ConfigureAwait(false);
        if(!allowed())throw new IOException(I18n.Diagnostic("Access to the DLNA library has been revoked.", "b30e36c53860"));
        return result;
    }
    internal static async Task<string[]> Capabilities(DlnaClientEndpoint endpoint,string action,string element,Func<bool> allowed,CancellationToken token)
    {
        try
        {
            var result=await Call(endpoint,action,allowed,token).ConfigureAwait(false);
            return DlnaRenderer.Field(result,element).Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                .Where(x=>x.Length<=128&&!x.Any(char.IsControl)).Take(128).Distinct(StringComparer.Ordinal).ToArray();
        }
        catch(Exception error)when(!token.IsCancellationRequested&&allowed()&&(error is IOException or HttpRequestException)){return [];}
    }
    internal static async Task<string> SystemUpdateId(DlnaClientEndpoint endpoint,Func<bool> allowed,CancellationToken token)
    {
        var result=await Call(endpoint,"GetSystemUpdateID",allowed,token).ConfigureAwait(false);
        if(!uint.TryParse(DlnaRenderer.Field(result,"Id"),NumberStyles.None,CultureInfo.InvariantCulture,out uint value))
            throw new IOException(I18n.Diagnostic("The media library does not report a valid catalogue version.", "4fd62f6b5ccc"));
        return value.ToString(CultureInfo.InvariantCulture);
    }
    private static string ObjectId(string value)=>value.Length is >0 and <=512&&!value.Any(char.IsControl)?value:
        throw new FormatException(I18n.Diagnostic("Invalid DLNA object identifier.", "b35b48a109e5"));
    private static readonly string[] SearchTerms=["dc:title","upnp:artist","upnp:album","upnp:genre","dc:creator","upnp:director"];
    internal static bool CanSearch(string[] fields)=>fields.Contains("*")||SearchTerms.Any(term=>fields.Contains(term,StringComparer.OrdinalIgnoreCase));
    private static string SearchCriteria(string query,string[] fields)
    {
        if(query.Length>192||query.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid search text.", "272ffc6c6f15"));
        string quoted="\""+query.Replace("\\","\\\\").Replace("\"","\\\"")+"\"";
        var enabled=SearchTerms.Where(x=>fields.Contains("*")||fields.Contains(x,StringComparer.OrdinalIgnoreCase)).ToArray();
        if(enabled.Length==0)throw new FormatException(I18n.Diagnostic("This library does not provide a search for title or media metadata.", "a71ef99f4c27"));
        return string.Join(" or ",enabled.Select(x=>x+" contains "+quoted));
    }
    private static int Count(XElement response,string field)
        =>int.TryParse(DlnaRenderer.Field(response,field),NumberStyles.None,CultureInfo.InvariantCulture,out int value)&&value>=0?value:
            throw new IOException(I18n.Diagnostic("Invalid page count of the DLNA library.", "006694bc1ada"));
    private static string UpdateId(XElement response)=>uint.TryParse(DlnaRenderer.Field(response,"UpdateID"),NumberStyles.None,
        CultureInfo.InvariantCulture,out uint value)?value.ToString(CultureInfo.InvariantCulture):"";
    private static Uri? ResourceAddress(DlnaClientEndpoint endpoint,string value)
    {
        if(value.Length is <1 or >4096||value.Any(c=>char.IsControl(c)||c=='\\')||
            !Uri.TryCreate(new Uri(endpoint.Description),value, out var uri)||uri.Scheme!="http"||
            uri.UserInfo!=""||uri.Fragment!=""||uri.Port is <1 or >65535||
            !IPAddress.TryParse(uri.IdnHost,out var ip)||!ip.Equals(IPAddress.Parse(new Uri(endpoint.Description).IdnHost)))return null;
        return uri;
    }
    private static DlnaClientResource? ParseResource(DlnaClientEndpoint endpoint,XElement element)
    {
        var address=ResourceAddress(endpoint,element.Value.Trim());
        string protocol=(string?)element.Attribute("protocolInfo")??"";
        var parts=protocol.Split(':',4);
        if(address==null||parts.Length!=4||parts[0]!="http-get"||protocol.Length>1024||protocol.Any(char.IsControl)||
            !(parts[2].StartsWith("video/",StringComparison.OrdinalIgnoreCase)||parts[2].StartsWith("audio/",StringComparison.OrdinalIgnoreCase)||
              parts[2].StartsWith("image/",StringComparison.OrdinalIgnoreCase)||parts[2]=="application/octet-stream"))return null;
        long? size=long.TryParse((string?)element.Attribute("size"),NumberStyles.None,CultureInfo.InvariantCulture,out long bytes)&&bytes>=0?bytes:null;
        return new(address.AbsoluteUri,parts[2],size,TvLibrary.Title((string?)element.Attribute("resolution"),32),
            TvLibrary.Title((string?)element.Attribute("duration"),32),protocol);
    }
    internal static async Task<DlnaClientPage> Browse(DlnaClientLibrary library,DlnaClientBrowse request,Func<bool> allowed,CancellationToken token)
    {
        string objectId=ObjectId(request.ObjectId);
        if(request.Start<0||request.Start>10_000_000||request.Count is <1 or >64)throw new FormatException(I18n.Diagnostic("Invalid side area.", "4727d1f09c50"));
        string query=request.Query?.Trim()??"";
        string Format(int n)=>n.ToString(CultureInfo.InvariantCulture);
        var endpoint=library.Endpoint;
        var response=query.Length==0?
            await Call(endpoint,"Browse",allowed,token,("ObjectID",objectId),("BrowseFlag","BrowseDirectChildren"),
                ("Filter","*"),("StartingIndex",Format(request.Start)),("RequestedCount",Format(request.Count)),("SortCriteria","")).ConfigureAwait(false):
            await Call(endpoint,"Search",allowed,token,("ContainerID",objectId),("SearchCriteria",SearchCriteria(query,library.SearchFields)),
                ("Filter","*"),("StartingIndex",Format(request.Start)),("RequestedCount",Format(request.Count)),("SortCriteria","")).ConfigureAwait(false);
        int returned=Count(response,"NumberReturned"),total=Count(response,"TotalMatches");
        if(returned>request.Count||total!=0&&returned>0&&(long)request.Start+returned>total)
            throw new IOException(I18n.Diagnostic("Inconsistent page counting of the DLNA library.", "ce5d7286d68c"));
        string raw=DlnaRenderer.Field(response,"Result");
        if(raw.Length==0&&returned==0)
            return new(library.Id,"",objectId,request.Start,0,total,UpdateId(response),[],false,query.Length==0?null:query);
        using var reader=XmlReader.Create(new StringReader(raw),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=256*1024});
        var root=XDocument.Load(reader).Root;
        if(root?.Name!=Didl+"DIDL-Lite")throw new IOException(I18n.Diagnostic("Invalid DLNA media catalogue.", "c3eb443c74c4"));
        var items=new List<DlnaClientItem>();var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var child in root.Elements())
        {
            if(child.Name!=Didl+"container"&&child.Name!=Didl+"item")continue;
            string id=ObjectId((string?)child.Attribute("id")??"");
            if(!ids.Add(id))throw new IOException(I18n.Diagnostic("Duplicate DLNA object identifier.", "ce462d0eead4"));
            string name=TvLibrary.Title(child.Element(Dc+"title")?.Value,220);
            bool container=child.Name==Didl+"container";
            DlnaClientResource[] resources=container?[]:child.Elements(Didl+"res").Take(32).Select(r=>ParseResource(endpoint,r))
                .OfType<DlnaClientResource>().Distinct().ToArray();
            string? artwork=child.Elements(Upnp+"albumArtURI").Take(8).Select(element=>ResourceAddress(endpoint,element.Value.Trim()))
                .OfType<Uri>().FirstOrDefault()?.AbsoluteUri;
            items.Add(new(id,name.Length==0?id:name,container,TvLibrary.Title(child.Element(Upnp+"class")?.Value,96),
                TvLibrary.Title(child.Element(Upnp+"artist")?.Value??child.Element(Dc+"creator")?.Value,160),TvLibrary.Title(child.Element(Upnp+"album")?.Value,160),
                TvLibrary.Title(child.Element(Dc+"description")?.Value,1024),resources,TvLibrary.Title(child.Element(Upnp+"genre")?.Value,160),
                TvLibrary.Title(child.Element(Dc+"date")?.Value,32),artwork,TvLibrary.Title(child.Element(Upnp+"director")?.Value,160)));
        }
        if(items.Count!=returned)throw new IOException(I18n.Diagnostic("The media list does not match the specified page length.", "5a0c7c694a74"));
        return new(library.Id,"",objectId,request.Start,returned,total,UpdateId(response),items.ToArray(),
            returned>0&&(total==0?returned==request.Count:request.Start+returned<total),query.Length==0?null:query);
    }
    internal static async Task<(long Bytes,string Hash)> Download(DlnaClientEndpoint endpoint,DlnaClientResource resource,string staging,
        long maximum,Func<bool> allowed,Action<long,long?> progress,CancellationToken token)
    {
        var address=ResourceAddress(endpoint,resource.Url)??throw new FormatException(I18n.Diagnostic("The media address is no longer allowed.", "06ed0d499a1b"));
        if(!allowed())throw new IOException(I18n.Diagnostic("The media call was revoked.", "f45f30484c07"));
        var authority=new Uri(address.GetLeftPart(UriPartial.Authority));
        using var client=LocalTheaterTransport.Open(authority,endpoint.Binding);
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(reply.StatusCode!=HttpStatusCode.OK)throw new IOException("DLNA-Dateiabruf: HTTP "+(int)reply.StatusCode);
        long? length=reply.Content.Headers.ContentLength;
        if(length>maximum||resource.Bytes>maximum||length.HasValue&&resource.Bytes.HasValue&&length!=resource.Bytes)
            throw new IOException(I18n.Diagnostic("The media size has been changed or exceeds the set limit.", "0eaebabcf092"));
        if(reply.Content.Headers.ContentEncoding.Count!=0)throw new IOException(I18n.Diagnostic("Unexpected HTTP content encoding.", "dc8f33674871"));
        await using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[65536];long total=0;
        while(true)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("The media call was revoked.", "f45f30484c07"));
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            int n=await input.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
            if(n==0)break;
            if(total+n>maximum||length.HasValue&&total+n>length||resource.Bytes.HasValue&&total+n>resource.Bytes)
                throw new IOException(I18n.Diagnostic("DLNA media size exceeds the confirmed limit.", "eca2ee7b66c0"));
            await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);hash.AppendData(buffer,0,n);
            total+=n;progress(total,length??resource.Bytes);
        }
        if(!allowed()||length.HasValue&&total!=length||resource.Bytes.HasValue&&total!=resource.Bytes)
            throw new IOException(I18n.Diagnostic("The DLNA download is incomplete or has been revoked.", "93e08005667d"));
        await output.FlushAsync(token).ConfigureAwait(false);
        return (total,Convert.ToHexStringLower(hash.GetHashAndReset()));
    }
    internal static bool Playable(DlnaClientResource resource)=>resource.Mime.StartsWith("audio/",StringComparison.OrdinalIgnoreCase)||
        resource.Mime.StartsWith("video/",StringComparison.OrdinalIgnoreCase)||resource.Mime=="application/octet-stream";
    internal static bool ImageMime(string mime)=>mime.ToLowerInvariant() is "image/jpeg" or "image/jpg" or "image/png" or "image/bmp" or "image/x-ms-bmp";
    internal static bool Viewable(DlnaClientResource resource)=>Playable(resource)||ImageMime(resource.Mime);

    internal static async Task<byte[]> ReadImage(DlnaClientEndpoint endpoint,DlnaClientResource resource,long maximum,Func<bool> allowed,CancellationToken token)
    {
        var result=await ReadImageCore(endpoint,resource.Url,resource.Mime,resource.Bytes,maximum,allowed,token).ConfigureAwait(false);
        return result.Bytes;
    }
    internal static Task<(byte[] Bytes,string Mime)> ReadArtwork(DlnaClientEndpoint endpoint,string url,Func<bool> allowed,CancellationToken token)
        =>ReadImageCore(endpoint,url,null,null,8*1024*1024,allowed,token);
    private static async Task<(byte[] Bytes,string Mime)> ReadImageCore(DlnaClientEndpoint endpoint,string url,string? expectedMime,long? expectedBytes,
        long maximum,Func<bool> allowed,CancellationToken token)
    {
        var address=ResourceAddress(endpoint,url)??throw new FormatException(I18n.Diagnostic("The media address is no longer allowed.", "06ed0d499a1b"));
        maximum=Math.Min(maximum,32*1024*1024L);
        if(expectedMime!=null&&!ImageMime(expectedMime)||expectedBytes>maximum||!allowed())throw new IOException(I18n.Diagnostic("The confirmed image is not available.", "fe95646d2884"));
        using var client=LocalTheaterTransport.Open(new Uri(address.GetLeftPart(UriPartial.Authority)),endpoint.Binding);
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        long? length=reply.Content.Headers.ContentLength;
        string mime=reply.Content.Headers.ContentType?.MediaType??"";
        if(reply.StatusCode!=HttpStatusCode.OK||length>maximum||length.HasValue&&expectedBytes.HasValue&&length!=expectedBytes||
            !ImageMime(mime)&&mime!="application/octet-stream"&&!(expectedMime==null&&mime.Length==0)||
            reply.Content.Headers.ContentEncoding.Any(value=>!value.Equals("identity",StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("The DLNA image server provided a deviant resource.", "d7e925c70a7c"));
        await using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output=new MemoryStream();
        byte[] buffer=new byte[65536];
        while(true)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("The DLNA image retrieval was revoked.", "998b7c85d178"));
            int count=await input.ReadAsync(buffer,token).ConfigureAwait(false);
            if(count==0)break;
            if(output.Length+count>maximum||length.HasValue&&output.Length+count>length||expectedBytes.HasValue&&output.Length+count>expectedBytes)
                throw new IOException(I18n.Diagnostic("The DLNA image exceeds the confirmed size.", "2813370e57fc"));
            output.Write(buffer,0,count);
        }
        if(!allowed()||length.HasValue&&output.Length!=length||expectedBytes.HasValue&&output.Length!=expectedBytes)
            throw new IOException(I18n.Diagnostic("The DLNA image retrieval remained incomplete.", "f520716d16fd"));
        byte[] image=output.ToArray();
        string actual=expectedMime??(ImageMime(mime)?mime:
            image.AsSpan().StartsWith(new byte[]{255,216,255})?"image/jpeg":
            image.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})?"image/png":
            image.AsSpan().StartsWith("BM"u8)?"image/bmp":"");
        DlnaImageHeader.Validate(image,actual);
        return(image,actual);
    }

    internal static async Task Play(DlnaClientEndpoint endpoint,DlnaClientResource resource,BroadcastSink sink,long maximum,
        Func<bool> allowed,CancellationToken token)
    {
        var address=ResourceAddress(endpoint,resource.Url)??throw new FormatException(I18n.Diagnostic("The media address is no longer allowed.", "06ed0d499a1b"));
        if(!Playable(resource)||resource.Bytes>maximum)throw new FormatException(I18n.Diagnostic("The source is not available for reproduction.", "088d4b3d9de7"));
        void Validate(){if(!allowed())throw new IOException(I18n.Diagnostic("The DLNA reproduction was revoked.", "944806f40da0"));}
        Validate();
        using var client=LocalTheaterTransport.Open(new Uri(address.GetLeftPart(UriPartial.Authority)),endpoint.Binding);
        using var direct=await ProtectedMediaStream.Open(client,address,Validate,token,resource.Bytes,maximum).ConfigureAwait(false);
        if(direct!=null)
        {
            sink.Ready(direct);
            await direct.Completion.WaitAsync(token).ConfigureAwait(false);
            return;
        }
        Validate();
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(token);opening.CancelAfter(TimeSpan.FromSeconds(25));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,opening.Token).ConfigureAwait(false);
        string mime=response.Content.Headers.ContentType?.MediaType??"";
        long? length=response.Content.Headers.ContentLength;
        if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentEncoding.Any(x=>!x.Equals("identity",StringComparison.OrdinalIgnoreCase))||
            length>maximum||length.HasValue&&resource.Bytes.HasValue&&length!=resource.Bytes||
            !(mime.StartsWith("audio/",StringComparison.OrdinalIgnoreCase)||mime.StartsWith("video/",StringComparison.OrdinalIgnoreCase)||
            mime=="application/octet-stream"))
            throw new IOException(I18n.Diagnostic("DLNA server provided a divergent media source.", "0e46d86084c1"));
        Validate();sink.Ready(false);
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer=new byte[65536];long total=0;
        while(true)
        {
            Validate();
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(30));
            int read=await input.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
            if(read==0)break;
            if(total+read>maximum||length.HasValue&&total+read>length||resource.Bytes.HasValue&&total+read>resource.Bytes)
                throw new IOException(I18n.Diagnostic("DLNA playback exceeds the confirmed media size.", "9daf622a0cf5"));
            total+=read;
            await sink.Video.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);
        }
        Validate();
        if(length.HasValue&&total!=length||resource.Bytes.HasValue&&total!=resource.Bytes)
            throw new IOException(I18n.Diagnostic("DLNA media transmission was incomplete.", "a123c2c71a07"));
    }
}
