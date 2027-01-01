using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed record WebDavProfile(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Root,string User,
    string Secret,string Fingerprint)
{
    public override string ToString()=>Name;
    internal WebDavProfileView View=>new(Id,Name,Adapter,AdapterId,Peer,Port,Root,User,Fingerprint,Secret.Length>0);
}
public sealed record WebDavProfileView(string Id,string Name,string Adapter,string AdapterId,string Peer,int Port,string Root,string User,
    string Fingerprint,bool HasPassword);
public sealed record WebDavPeerRequest(string Adapter,string Peer,int Port=443,string? AdapterId=null,bool Confirm=false);
public sealed record WebDavPeerCertificate(string Fingerprint,string Subject,DateTimeOffset Expires);
public sealed record WebDavProfileRequest(string Name,string Adapter,string Peer,string Fingerprint,string Root="/",int Port=443,
    string User="",string? Password=null,string? Id=null,string? AdapterId=null,bool Confirm=false);
public sealed record WebDavForget(string Id,bool Confirm=false);
public sealed record WebDavListRequest(string Profile,string? Path=null,bool Confirm=false);
public sealed record WebDavFileRequest(string Profile,string Path,string? Directory=null,string? Item=null,string? LocalPath=null,
    long? Bytes=null,string? ETag=null,long MaximumBytes=1073741824,string? Revision=null,bool Confirm=false);
public sealed record WebDavFileReview(string Revision,string Profile,string Peer,string RemotePath,bool Upload,string Name,long? Bytes,
    string? ETag,long MaximumBytes);
public sealed record WebDavFileStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,bool Upload=false,
    long Bytes=0,long? Total=null,string? Issue=null,bool Tree=false,int FilesCompleted=0,int TotalFiles=0,
    string? CurrentFile=null,string? Staging=null);

internal sealed class WebDavClient:IDisposable
{
    private readonly WebDavProfile profile;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly Func<bool> allowed;
    private readonly HttpClient http;
    private readonly Uri origin;
    internal WebDavClient(WebDavProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed)
    {
        OfflineTestGuard.RequireLive("WebDAV-Client");
        this.profile=profile;this.link=link;this.peer=peer;this.allowed=allowed;
        origin=new UriBuilder("https",peer.ToString(),profile.Port,"/").Uri;
        var handler=new SocketsHttpHandler
        {
            AllowAutoRedirect=false,UseProxy=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
            ConnectTimeout=TimeSpan.FromSeconds(10),MaxResponseHeadersLength=32,MaxConnectionsPerServer=2,
            ConnectCallback=async(context,token)=>
            {
                if(!allowed() || context.DnsEndPoint.Port!=profile.Port ||
                    !IPAddress.TryParse(context.DnsEndPoint.Host.Replace("%25","%",StringComparison.Ordinal),out var address) ||
                    !link.IsPeer(address,peer))throw new IOException(I18n.Diagnostic("The WebDAV connection path has been changed.", "226995d54bcc"));
                return await link.Connect(peer,profile.Port,token).ConfigureAwait(false);
            },
            SslOptions=new SslClientAuthenticationOptions
            {
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback=(_,certificate,_,_)=>certificate!=null &&
                    LocalSendProtocol.Fingerprint(certificate)==profile.Fingerprint && ValidCertificate(certificate)
            }
        };
        http=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
    }
    private static bool ValidCertificate(X509Certificate certificate)
    {
        using var x509=new X509Certificate2(certificate);DateTime now=DateTime.UtcNow;
        return now>=x509.NotBefore.ToUniversalTime() && now<=x509.NotAfter.ToUniversalTime();
    }
    internal static async Task<WebDavPeerCertificate> Probe(LocalLink link,IPAddress peer,int port,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("WebDAV certificate");
        if(!allowed())throw new OperationCanceledException(token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(12));
        await using var transport=await link.Connect(peer,port,deadline.Token).ConfigureAwait(false);
        using var tls=new SslStream(transport,false,(_,certificate,_,_)=>certificate!=null && ValidCertificate(certificate));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost=peer.ToString(),EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
            CertificateRevocationCheckMode=X509RevocationMode.NoCheck
        },deadline.Token).ConfigureAwait(false);
        if(!allowed() || tls.RemoteCertificate==null)throw new IOException(I18n.Diagnostic("WebDAV certificate could not be determined.", "3669c0e3b8fa"));
        using var certificate=new X509Certificate2(tls.RemoteCertificate);
        return new(LocalSendProtocol.Fingerprint(certificate),TvLibrary.Title(certificate.Subject,180),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime()));
    }
    internal static string Resource(WebDavProfile profile,string raw)
    {
        string name=WebDavProtocol.PathName(raw),root=WebDavProtocol.PathName(profile.Root);
        if(root.Length>0 && !name.Equals(root,StringComparison.Ordinal) && !name.StartsWith(root+"/",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("The WebDAV resource is outside the stored root folder.", "7e14603659a2"));
        return WebDavProtocol.Href(name,raw.EndsWith('/'));
    }
    private Uri Address(string path)=>new(origin,Resource(profile,path));
    private string RelativeHref(string href,string basePath)
    {
        if(href.Length>4096 || href.Contains('\\') || href.Contains('#') || href.Contains('?'))throw new FormatException("Invalid WebDAV reference.");
        string path;
        if(href.StartsWith('/') && !href.StartsWith("//",StringComparison.Ordinal))path=href;
        else
        {
            Uri baseAddress=Address(basePath);
            if(!Uri.TryCreate(baseAddress,href,out var address) || address.Scheme!="https" || address.Port!=origin.Port ||
                address.UserInfo.Length>0 || !IPAddress.TryParse(address.DnsSafeHost.Replace("%25","%",StringComparison.Ordinal),out var ip) ||
                !link.IsPeer(ip,peer))throw new FormatException(I18n.Diagnostic("WebDAV reference changes the counterpart.", "25567600daf1"));
            path=address.AbsolutePath;
        }
        return Resource(profile,path);
    }
    private HttpRequestMessage Request(HttpMethod method,string path)
    {
        Require();
        var request=new HttpRequestMessage(method,Address(path));
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if(profile.User.Length>0 || profile.Secret.Length>0)
            request.Headers.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(profile.User+":"+profile.Secret)));
        return request;
    }
    private void Require(){if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("The selected WebDAV connection has been revoked.", "e67a2391aff3"));}
    private async Task<HttpResponseMessage> Send(HttpRequestMessage request,CancellationToken token)
    {
        Require();var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(!allowed() || (int)response.StatusCode is >=300 and <400 || response.Content.Headers.ContentEncoding.Any(value=>value!="identity"))
        {response.Dispose();throw new IOException(I18n.Diagnostic("WebDAV server redirected the call or changed the transfer type.", "89fd43688da0"));}
        if(!response.IsSuccessStatusCode)
        {
            int code=(int)response.StatusCode;response.Dispose();
            throw new IOException((I18n.Diagnostic("WebDAV responds with HTTP", "659c0a567d23") + " ")+code.ToString(CultureInfo.InvariantCulture)+".");
        }
        return response;
    }
    internal async Task<WebDavEntry[]> List(string path,CancellationToken token,bool strict=false)
    {
        path=Resource(profile,path);if(!path.EndsWith('/'))path+="/";
        using var request=Request(new HttpMethod("PROPFIND"),path);
        request.Headers.TryAddWithoutValidation("Depth","1");
        XNamespace d=WebDavProtocol.Dav;
        request.Content=new ByteArrayContent(WebDavProtocol.Encode(new XElement(d+"propfind",new XElement(d+"prop",
            new XElement(d+"displayname"),new XElement(d+"resourcetype"),new XElement(d+"getcontentlength"),new XElement(d+"getlastmodified"),
            new XElement(d+"getetag"),new XElement(d+"getcontenttype")))));
        request.Content.Headers.ContentType=new("application/xml"){CharSet="utf-8"};
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var reply=await Send(request,deadline.Token).ConfigureAwait(false);
        if((int)reply.StatusCode!=207)throw new IOException(I18n.Diagnostic("WebDAV does not support the property list.", "ed69aeb07001"));
        await using var input=await reply.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        var root=WebDavProtocol.Xml(await Torrent.ReadBounded(input,WebDavProtocol.MaximumXml,deadline.Token).ConfigureAwait(false)).Root;
        if(root?.Name!=d+"multistatus")throw new IOException(I18n.Diagnostic("Invalid WebDAV property list.", "3238865aa38f"));
        string folder=WebDavProtocol.PathName(path);var entries=new List<WebDavEntry>();int examined=0,folderResponses=0;
        foreach(var response in root.Elements(d+"response").Take(2049))
        {
            if(++examined>2049||entries.Count>=2048&&strict)throw new IOException(I18n.Diagnostic("Too many WebDAV resources in the folder.", "25498042436e"));
            try
            {
                string href=RelativeHref(response.Element(d+"href")?.Value??"",path),name=WebDavProtocol.PathName(href);
                var props=response.Elements(d+"propstat").Where(item=>item.Element(d+"status")?.Value.Split(' ',StringSplitOptions.RemoveEmptyEntries)
                    .ElementAtOrDefault(1)=="200").SelectMany(item=>item.Element(d+"prop")?.Elements()??[]).ToArray();
                XElement? Property(string key)=>props.FirstOrDefault(p=>p.Name==d+key);
                if(name==folder)
                {
                    if(strict&&(++folderResponses!=1||Property("resourcetype")?.Element(d+"collection")==null))
                        throw new FormatException(I18n.Diagnostic("WebDAV does not report a unique description of the requested folder.", "bf6765fe1733"));
                    continue;
                }
                if(WebDavProtocol.Parent(name)!=folder)
                {
                    if(strict)throw new FormatException(I18n.Diagnostic("WebDAV reports a resource outside of the requested folder.", "3922848c1d3b"));
                    continue;
                }
                if(entries.Count>=2048)throw new IOException(I18n.Diagnostic("Too many WebDAV resources in the folder.", "25498042436e"));
                if(strict&&Property("resourcetype")==null)throw new FormatException(I18n.Diagnostic("WebDAV reports an incomplete resource description.", "a221def4784b"));
                bool directory=Property("resourcetype")?.Element(d+"collection")!=null;
                long? bytes=long.TryParse(Property("getcontentlength")?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out long length) &&
                    length>=0?length:null;
                DateTimeOffset? modified=DateTimeOffset.TryParse(Property("getlastmodified")?.Value,CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,out var date)?date:null;
                string? etag=EntityTagHeaderValue.TryParse(Property("getetag")?.Value,out var tag)?tag.ToString():null;
                string? contentType=Property("getcontenttype")?.Value;
                entries.Add(new(WebDavProtocol.Href(name,directory),name.Split('/')[^1],directory,directory?null:bytes,modified,etag,
                    contentType==null?null:TvLibrary.Title(contentType,100)));
            }
            catch(FormatException)when(!strict){}
        }
        if(strict&&(root.Elements(d+"response").Skip(2049).Any()||folderResponses!=1||
            entries.Select(item=>WebDavProtocol.PathName(item.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Count))
            throw new IOException(I18n.Diagnostic("WebDAV reports incomplete or duplicate resources.", "ded6c4dc5a4f"));
        return entries.DistinctBy(item=>item.Path).OrderByDescending(item=>item.Directory).ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    internal async Task<string> Download(WebDavFileReview review,Stream output,Action<long> progress,CancellationToken token)
    {
        using var request=Request(HttpMethod.Get,review.RemotePath);
        if(EntityTagHeaderValue.TryParse(review.ETag,out var tag) && !tag.IsWeak)request.Headers.IfMatch.Add(tag);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var response=await Send(request,deadline.Token).ConfigureAwait(false);
        if(response.StatusCode!=HttpStatusCode.OK || review.ETag!=null && response.Headers.ETag?.ToString()!=review.ETag ||
            response.Content.Headers.ContentLength>review.MaximumBytes ||
            review.Bytes.HasValue && response.Content.Headers.ContentLength.HasValue && review.Bytes!=response.Content.Headers.ContentLength)
            throw new IOException(I18n.Diagnostic("WebDAV file has changed since the preview.", "0cef3ee194c4"));
        await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[65536];long received=0;
        while(true)
        {
            Require();deadline.CancelAfter(TimeSpan.FromSeconds(30));
            int count=await stream.ReadAsync(buffer,deadline.Token).ConfigureAwait(false);
            if(count==0)break;
            if(count>review.MaximumBytes-received || review.Bytes.HasValue && count>review.Bytes.Value-received)
                throw new IOException(I18n.Diagnostic("WebDAV file exceeds the tested size.", "7572349645af"));
            await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            digest.AppendData(buffer,0,count);received+=count;progress(received);
        }
        if(review.Bytes.HasValue && received!=review.Bytes.Value || response.Content.Headers.ContentLength.HasValue &&
            received!=response.Content.Headers.ContentLength.Value)throw new EndOfStreamException(I18n.Diagnostic("The WebDAV file is incomplete.", "9f3f6db634cd"));
        Require();return Convert.ToHexStringLower(digest.GetHashAndReset());
    }
    private sealed class UploadBody(Stream input,long size,Func<bool> allowed,Action<long> progress):HttpContent
    {
        internal string? Hash{get;private set;}
        protected override bool TryComputeLength(out long length){length=size;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>SerializeToStreamAsync(stream,context,CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream,TransportContext? context,CancellationToken token)
        {
            byte[] buffer=new byte[65536];long sent=0;
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            while(sent<size)
            {
                if(!allowed())throw new IOException(I18n.Diagnostic("WebDAV file sharing has been revoked.", "89ec7ed39d2b"));
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(30));
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,size-sent)),idle.Token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("The WebDAV source file has been changed.", "d6476910d315"));
                await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
                digest.AppendData(buffer,0,count);sent+=count;progress(sent);
            }
            Hash=Convert.ToHexStringLower(digest.GetHashAndReset());
        }
    }
    internal async Task<string> Upload(WebDavFileReview review,Stream input,Action<long> progress,CancellationToken token,
        WebDavClientLease[]? leases=null)
    {
        using var request=Request(HttpMethod.Put,review.RemotePath);
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Headers.ExpectContinue=true;
        if(leases is {Length:>0})
            request.Headers.TryAddWithoutValidation("If",string.Join(" ",leases.GroupBy(lease=>lease.View.Path,StringComparer.Ordinal)
                .Select(group=>"<"+Address(group.Key).AbsoluteUri+"> ("+string.Join(" ",group.Select(lease=>"<"+lease.Token+">").Distinct(StringComparer.Ordinal))+")")));
        using var body=new UploadBody(input,review.Bytes!.Value,allowed,progress);
        body.Headers.ContentLength=review.Bytes;body.Headers.ContentType=new("application/octet-stream");
        request.Content=body;
        using var response=await Send(request,token).ConfigureAwait(false);
        return body.Hash??throw new IOException(I18n.Diagnostic("WebDAV server did not fully accept the file contents.", "f15308cedef0"));
    }
    internal sealed record EditResponse(int Status,WebDavClientLease? Lease=null);
    internal async Task<EditResponse> Edit(WebDavEditReview review,WebDavClientLease? selected,WebDavClientLease[] leases,CancellationToken token)
    {
        string method=review.Operation switch
        {
            "create-folder"=>"MKCOL","copy"=>"COPY","move"=>"MOVE","delete"=>"DELETE","lock" or "refresh-lock"=>"LOCK",
            "unlock"=>"UNLOCK","set-property" or "remove-property"=>"PROPPATCH",_=>throw new FormatException(I18n.Diagnostic("Unknown WebDAV operation.", "eb156ef4ee3f"))
        };
        using var request=Request(new HttpMethod(method),review.Path);
        XNamespace d=WebDavProtocol.Dav;
        bool createLock=review.Operation=="lock",refreshLock=review.Operation=="refresh-lock";
        if(method=="UNLOCK")
        {
            request.Headers.TryAddWithoutValidation("Lock-Token","<"+(selected??throw new FormatException(I18n.Diagnostic("Select WebDAV lock.", "efc2ac0cba86"))).Token+">");
        }
        else
        {
            var conditions=new Dictionary<string,List<string>>(StringComparer.Ordinal);
            void Condition(string path,string value)
            {
                if(!conditions.TryGetValue(path,out var values))conditions[path]=values=[];
                values.Add(value);
            }
            foreach(var lease in leases)Condition(lease.View.Path,"<"+lease.Token+">");
            if(selected!=null)Condition(selected.View.Path,"<"+selected.Token+">");
            if(review.Destination!=null)
            {
                request.Headers.TryAddWithoutValidation("Destination",Address(review.Destination).AbsoluteUri);
                request.Headers.TryAddWithoutValidation("Overwrite",review.Overwrite?"T":"F");
                if(review.DestinationETag!=null)Condition(review.Destination,"["+review.DestinationETag+"]");
                request.Headers.TryAddWithoutValidation("Depth",review.Deep?"infinity":"0");
            }
            if(method=="MKCOL")request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            else if(EntityTagHeaderValue.TryParse(review.ETag,out var etag)&&!etag.IsWeak)request.Headers.IfMatch.Add(etag);
            if(conditions.Count>0)
                request.Headers.TryAddWithoutValidation("If",string.Join(" ",conditions.Select(item=>"<"+Address(item.Key).AbsoluteUri+"> ("+
                    string.Join(" ",item.Value.Distinct(StringComparer.Ordinal))+")")));
            if(createLock||refreshLock)
            {
                request.Headers.TryAddWithoutValidation("Timeout","Second-"+review.TimeoutSeconds.ToString(CultureInfo.InvariantCulture));
                if(createLock)
                {
                    request.Headers.TryAddWithoutValidation("Depth",review.Deep?"infinity":"0");
                    request.Content=new ByteArrayContent(WebDavProtocol.Encode(new XElement(d+"lockinfo",
                        new XElement(d+"lockscope",new XElement(d+"exclusive")),new XElement(d+"locktype",new XElement(d+"write")),
                        new XElement(d+"owner",new XElement(d+"href","MultiTunnelDL")))));
                }
            }
            else if(method=="PROPPATCH")
            {
                XName property=XName.Get(review.PropertyName!,review.PropertyNamespace!);
                request.Content=new ByteArrayContent(WebDavProtocol.Encode(new XElement(d+"propertyupdate",
                    new XElement(d+(review.Operation=="set-property"?"set":"remove"),new XElement(d+"prop",new XElement(property,review.PropertyValue))))));
            }
            if(request.Content!=null)request.Content.Headers.ContentType=new("application/xml"){CharSet="utf-8"};
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(90));
        using var response=await Send(request,deadline.Token).ConfigureAwait(false);
        int status=(int)response.StatusCode;
        if(status==207)
        {
            await using var stream=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var xml=WebDavProtocol.Xml(await Torrent.ReadBounded(stream,WebDavProtocol.MaximumXml,deadline.Token).ConfigureAwait(false));
            var statuses=xml.Descendants(d+"status").Select(value=>value.Value.Split(' ',StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1)).ToArray();
            if(xml.Root?.Name!=d+"multistatus"||statuses.Length==0||statuses.Any(value=>!int.TryParse(value,out int code)||code is <200 or >=300))
                throw new IOException(I18n.Diagnostic("WebDAV file operation was only partially executed or rejected.", "89f1651e74f1"));
        }
        if(!createLock&&!refreshLock)return new(status);
        string? lockToken=selected?.Token;
        if(response.Headers.TryGetValues("Lock-Token",out var values))
        {
            string raw=values.SingleOrDefault()??"";
            if(raw.Length is <3 or >258||raw[0]!='<'||raw[^1]!='>')throw new IOException(I18n.Diagnostic("Invalid WebDAV lock key.", "5b4b4b750104"));
            lockToken=raw[1..^1];
        }
        if(string.IsNullOrEmpty(lockToken)||lockToken.Length>256||lockToken.Any(value=>char.IsWhiteSpace(value)||char.IsControl(value)||value is '<' or '>' or '(' or ')')||
            !Uri.TryCreate(lockToken,UriKind.Absolute,out _))throw new IOException(I18n.Diagnostic("WebDAV lock key is missing.", "b354b1e9a4d4"));
        await using var body=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        byte[] bytes=await Torrent.ReadBounded(body,WebDavProtocol.MaximumXml,deadline.Token).ConfigureAwait(false);
        int seconds=review.TimeoutSeconds;bool deep=review.Deep;
        if(bytes.Length>0)
        {
            var xml=WebDavProtocol.Xml(bytes);
            var active=xml.Descendants(d+"activelock").FirstOrDefault(item=>item.Element(d+"locktoken")?.Element(d+"href")?.Value==lockToken);
            if(active!=null)
            {
                string? timeout=active.Element(d+"timeout")?.Value;
                if(timeout?.StartsWith("Second-",StringComparison.OrdinalIgnoreCase)==true&&int.TryParse(timeout[7..],out int actual)&&actual>0)
                    seconds=Math.Min(seconds,actual);
                deep=active.Element(d+"depth")?.Value=="infinity";
            }
        }
        return new(status,new(new(selected?.View.Id??Guid.NewGuid().ToString("N"),profile.Id,review.Path,deep,DateTimeOffset.UtcNow.AddSeconds(seconds)),lockToken));
    }
    public void Dispose()=>http.Dispose();
}
