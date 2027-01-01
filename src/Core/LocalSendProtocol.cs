using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record LocalSendPeerRequest(string Adapter,string Receiver,int Port=53317,string? AdapterId=null);
public sealed record LocalSendPeerReview(string Adapter,string Receiver,int Port,string Fingerprint,string Name,string Version,bool ResumeCapable=false);
public sealed record LocalSendRoute(string Adapter,string Receiver,int Port=53317,string? AdapterId=null);
public sealed record LocalSendRequest(string Adapter,string Receiver,string Fingerprint,string[]? Items=null,string[]? Paths=null,
    int Port=53317,string? Revision=null,bool Confirm=false,string? PinFile=null,string? Text=null,string[]? Folders=null,
    string? AdapterId=null,LocalSendRoute[]? Alternatives=null,bool Resume=true);
public sealed record LocalSendFile(string Id,string Name,long Bytes);
public sealed record LocalSendReview(string Revision,string Receiver,int Port,string Fingerprint,LocalSendFile[] Files,long TotalBytes,
    LocalSendRoute[]? Routes=null,bool Resume=true);
public sealed record LocalSendFileResult(string Id,string Name,long Bytes,long SentBytes,string State,string? Sha256=null,
    string? JobId=null,bool? HashVerified=null);
public sealed record LocalSendReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,string? Issue=null,LocalSendRoute? Route=null,LocalSendRoute[]? RoutesUsed=null);
public sealed record LocalSendStatus(string? Id=null,string State="idle",string? Name=null,long Bytes=0,long TotalBytes=0,
    int Finished=0,int Total=0,LocalSendRoute? Route=null,int RouteChanges=0);
public sealed record LocalSendStop(string Id,bool Confirm);
public sealed record LocalSendReceiveRoute(string Adapter,string Sender,int Port=53317,string? AdapterId=null);
public sealed record LocalSendReceiveRequest(string Adapter,string Sender,string Directory,int Port=53317,int Minutes=10,
    long MaximumBytes=1073741824,bool RequirePin=true,string? SenderFingerprint=null,string? Revision=null,bool Confirm=false,
    string? AdapterId=null,LocalSendReceiveRoute[]? Alternatives=null,bool Resume=true);
public sealed record LocalSendReceiveReview(string Revision,string Adapter,string Sender,int Port,int Minutes,long MaximumBytes,
    bool RequirePin,bool PinnedSender,LocalSendReceiveRoute[]? Routes=null,bool Resume=true);
public sealed record LocalSendReceiveStart(string Id,string Address,int Port,string Fingerprint,DateTimeOffset Until,string? PairingCode,
    LocalSendReceiveRoute[]? Routes=null,bool Resume=true);
public sealed record LocalSendIncomingFile(string Id,string Name,long Bytes,string Type,string? ExpectedSha256,string? Message=null);
public sealed record LocalSendIncoming(string Id,string Revision,string Sender,string Name,LocalSendIncomingFile[] Files,long Bytes);
public sealed record LocalSendReceiveStatus(string? Id=null,string State="idle",DateTimeOffset? Until=null,LocalSendIncoming? Pending=null,
    long ReceivedBytes=0,long MaximumBytes=0,int CompletedFiles=0,string? LastMessage=null,LocalSendReceiveRoute? Route=null,
    bool Resumable=false);
public sealed record LocalSendReceiveApproval(string Id,string Offer,string Revision,string[] FileIds,bool Confirm);

internal static class LocalSendProtocol
{
    internal const string Api="/api/localsend/v2/";
    internal const int JsonLimit=256*1024;
    internal const int MessageLimit=16*1024;
    internal const int ChunkLimit=4*1024*1024;
    internal const string ResumeVersion="chunks-v1";
    internal sealed record Endpoint(IPAddress Adapter,IPAddress Receiver,int Port,string? AdapterId=null,LocalLink? Link=null)
    {
        internal Uri Base=>new UriBuilder("https",new IPAddress(Receiver.GetAddressBytes()).ToString(),Port).Uri;
        internal LocalSendRoute View=>new(Adapter.ToString(),Receiver.ToString(),Port,Link?.View.Id??AdapterId);
        internal LocalSendReceiveRoute ReceiveView=>new(Adapter.ToString(),Receiver.ToString(),Port,Link?.View.Id??AdapterId);
        internal Endpoint Bind()
        {
            var link=LocalLink.Select(Adapter.ToString(),AdapterId);
            return this with{Adapter=link.Address,Receiver=link.Peer(Receiver.ToString()),AdapterId=link.View.Id,Link=link};
        }
    }
    internal sealed record DeviceInfo(string Alias,string Version,string DeviceModel,string DeviceType,string Fingerprint,int Port,
        string Protocol="https",bool Download=false,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? MtdlResume=null);
    internal sealed record FileInfo(string Id,string FileName,long Size,string FileType,string? Sha256,string? Preview=null);
    internal sealed record Prepare(DeviceInfo Info,Dictionary<string,FileInfo> Files);
    internal sealed record Accepted(string SessionId,Dictionary<string,string> Files,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? MtdlResume=null);
    internal sealed record ChunkState(long Bytes,string State,string? Sha256=null);
    internal static Endpoint ReviewEndpoint(LocalSendPeerRequest input)
    {
        if(!IPAddress.TryParse(input.Adapter,out var adapter) || !IPAddress.TryParse(input.Receiver,out var receiver) ||
            !LocalLink.Private(adapter) || !LocalLink.Private(receiver) || adapter.AddressFamily!=receiver.AddressFamily ||
            adapter.GetAddressBytes().AsSpan().SequenceEqual(receiver.GetAddressBytes()) ||
            input.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Private IPv4 or local connection addresses and specify the LocalSend port.", "1a441795ee78"));
        return new(adapter,receiver,input.Port,input.AdapterId);
    }
    internal static string Pin(string? fingerprint)
    {
        var value=(fingerprint??"").Replace(":","").Replace(" ","").ToLowerInvariant();
        if(value.Length!=64 || !value.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Indicate the confirmed SHA-256 certificate fingerprint.", "3792ceaae56e"));
        return value;
    }
    internal static string Fingerprint(X509Certificate certificate)=>Convert.ToHexStringLower(SHA256.HashData(certificate.GetRawCertData()));
    internal static X509Certificate2 Certificate(IPAddress address)=>Certificate(new[]{address});
    internal static X509Certificate2 Certificate(IEnumerable<IPAddress> addresses)
    {
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=MultiTunnelDL LocalSend",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        var san=new SubjectAlternativeNameBuilder();
        foreach(var address in addresses.Select(value=>new IPAddress(value.GetAddressBytes())).Distinct())san.AddIpAddress(address);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey,false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(7));
    }
    internal static DeviceInfo Identity(X509Certificate certificate,int port,bool resume=false)=>new("MultiTunnelDL","2.2","Windows","desktop",
        Fingerprint(certificate),port,MtdlResume:resume?ResumeVersion:null);
    internal static void BindPrivateSocket(Socket socket,IPAddress address)
    {
        if(!TunerConfig.PrivateAddress(address))throw new FormatException(I18n.Diagnostic("Select the IPv4 private adapter.", "9758ea71e4ef"));
        OfflineTestGuard.RequireLive();
        var indices=NetworkInterface.GetAllNetworkInterfaces().Where(item=>item.OperationalStatus==OperationalStatus.Up)
            .Select(item=>item.GetIPProperties()).Where(properties=>properties.UnicastAddresses.Any(item=>item.Address.Equals(address)))
            .Select(properties=>properties.GetIPv4Properties()?.Index??0).Where(index=>index>0).Distinct().ToArray();
        if(indices.Length!=1)throw new IOException(I18n.Diagnostic("The chosen private home network adapter is not clearly available.", "4d98fdabb340"));
        socket.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(indices[0]));
        socket.Bind(new IPEndPoint(address,0));
    }
    private static async Task<NetworkStream> Connect(Endpoint target,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("LocalSend home network connection");
        var bound=target.Link==null?target.Bind():target;
        return await bound.Link!.Connect(bound.Receiver,bound.Port,token).ConfigureAwait(false);
    }
    internal static HttpClient Client(Endpoint target,string fingerprint,X509Certificate2 own)
    {
        var expected=Convert.FromHexString(Pin(fingerprint));
        var handler=new SocketsHttpHandler
        {
            UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(8),
            PooledConnectionLifetime=TimeSpan.FromMinutes(10),
            SslOptions=new SslClientAuthenticationOptions
            {
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                AllowTlsResume=false,CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                ClientCertificates=new X509CertificateCollection{own},
                LocalCertificateSelectionCallback=(_,_,_,_,_)=>own,
                RemoteCertificateValidationCallback=(_,remote,_,_)=>remote!=null &&
                    CryptographicOperations.FixedTimeEquals(expected,SHA256.HashData(remote.GetRawCertData()))
            },
            ConnectCallback=async (context,ct)=>
            {
                if(context.DnsEndPoint.Port!=target.Port || !IPAddress.TryParse(context.DnsEndPoint.Host,out var ip) ||
                    !ip.GetAddressBytes().AsSpan().SequenceEqual(target.Receiver.GetAddressBytes()))
                    throw new IOException(I18n.Diagnostic("The selected LocalSend counterpart has been changed.", "ae2bb90f6c65"));
                return await Connect(target,ct).ConfigureAwait(false);
            }
        };
        return new HttpClient(handler){BaseAddress=target.Base,Timeout=Timeout.InfiniteTimeSpan};
    }
    internal static async Task<LocalSendPeerReview> ReviewPeer(Endpoint target,CancellationToken token)
    {
        target=target.Bind();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        string? fingerprint=null;
        using var own=Certificate(target.Adapter);
        // This connection reads the peer certificate only, without sending
        // application data. A later transfer must match the reviewed pin.
        using(var stream=await Connect(target,timeout.Token).ConfigureAwait(false))
        using(var tls=new SslStream(stream,false,(_,remote,_,_)=>
        {
            if(remote==null)return false;fingerprint=Fingerprint(remote);return true;
        }))
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost=target.Receiver.ToString(),EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                AllowTlsResume=false,CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                ClientCertificates=new X509CertificateCollection{own}
            },timeout.Token).ConfigureAwait(false);
        }
        if(fingerprint==null)throw new IOException(I18n.Diagnostic("The counterpart does not report a TLS certificate.", "bed530939514"));
        using var client=Client(target,fingerprint,own);
        using var response=await client.GetAsync(Api+"info",HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new IOException(I18n.Diagnostic("The counterpart does not report any LocalSend information.", "ae372e5a4390"));
        using var json=await ReadJson(response.Content,timeout.Token).ConfigureAwait(false);
        string name=TvLibrary.Title(String(json.RootElement,"alias")??"",100);
        string version=String(json.RootElement,"version")??"";
        if(name=="" || !Version2(version))throw new IOException(I18n.Diagnostic("The counterpart does not report a valid LocalSend v2 protocol.", "eb69e00bcb90"));
        return new(target.Adapter.ToString(),target.Receiver.ToString(),target.Port,fingerprint,name,version,SupportsResume(json.RootElement));
    }
    internal static async Task<bool> CheckPeer(HttpClient client,CancellationToken token)
    {
        using var response=await client.GetAsync(Api+"info",HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new IOException(I18n.Diagnostic("The counterpart does not report any LocalSend information.", "ae372e5a4390"));
        using var json=await ReadJson(response.Content,token).ConfigureAwait(false);
        if(!Version2(String(json.RootElement,"version")))throw new IOException(I18n.Diagnostic("The counterpart does not use a LocalSend v2 protocol.", "f55fccb3d0ca"));
        return SupportsResume(json.RootElement);
    }
    internal static bool SupportsResume(JsonElement root)=>String(root,"mtdlResume")==ResumeVersion;
    internal static bool Version2(string? version)=>version!=null && Version.TryParse(version,out var parsed) && parsed.Major==2;
    internal static string? String(JsonElement root,string name)=>root.ValueKind==JsonValueKind.Object &&
        root.TryGetProperty(name,out var property) && property.ValueKind==JsonValueKind.String?property.GetString():null;
    internal static async Task<JsonDocument> ReadJson(HttpContent content,CancellationToken token)
    {
        if(content.Headers.ContentLength>JsonLimit)throw new IOException(I18n.Diagnostic("LocalSend response too big.", "dc46ecb9083b"));
        await using var input=await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var bytes=new MemoryStream();
        var buffer=new byte[8192];
        while(true)
        {
            int count=await input.ReadAsync(buffer,token).ConfigureAwait(false);
            if(count==0)break;
            if(bytes.Length+count>JsonLimit)throw new IOException(I18n.Diagnostic("LocalSend response too big.", "dc46ecb9083b"));
            bytes.Write(buffer,0,count);
        }
        return JsonDocument.Parse(bytes.ToArray(),new JsonDocumentOptions{MaxDepth=12});
    }
    internal static HttpContent Json<T>(T value)=>new StringContent(JsonSerializer.Serialize(value,Storage.Json),
        Encoding.UTF8,"application/json");
    internal static bool Token(string? value)=>value is {Length:>0 and <=256} &&
        value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~');
    internal static string Query(string route,params (string Name,string Value)[] values)=>
        Api+route+"?"+string.Join("&",values.Select(value=>value.Name+"="+Uri.EscapeDataString(value.Value)));
    internal static Accepted ParseAccepted(JsonElement root,IReadOnlySet<string> offered)
    {
        string? session=String(root,"sessionId");
        if(!Token(session) || !root.TryGetProperty("files",out var files) || files.ValueKind!=JsonValueKind.Object)
            throw new IOException(I18n.Diagnostic("Invalid LocalSend Acceptance Confirmation.", "894b09594df0"));
        var accepted=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var field in files.EnumerateObject())
        {
            if(!offered.Contains(field.Name) || field.Value.ValueKind!=JsonValueKind.String ||
                !Token(field.Value.GetString()) || !accepted.TryAdd(field.Name,field.Value.GetString()!))
                throw new IOException(I18n.Diagnostic("LocalSend has confirmed an unknown file or session identifier.", "cecc15634f33"));
        }
        return new(session!,accepted,SupportsResume(root)?ResumeVersion:null);
    }
    internal static string FileType(string name)=>TheaterMediaFiles.Supported(name)?TheaterMediaFiles.Mime(name):
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf"=>"application/pdf",".txt"=>"text/plain",".zip"=>"application/zip",_=>"application/octet-stream"
        };
    internal static string FileName(string? value)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length>240 || value!=Path.GetFileName(value) || value.EndsWith('.') ||
            value.EndsWith(' ') || value.Any(c=>char.IsControl(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|') ||
            value is "." or "..")throw new FormatException(I18n.Diagnostic("Invalid LocalSend filename.", "0a1463b8d185"));
        string prefix=value.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if(prefix is ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") ||
            prefix.Length==4 && (prefix.StartsWith("COM",StringComparison.Ordinal) || prefix.StartsWith("LPT",StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(prefix[3]))
            throw new FormatException(I18n.Diagnostic("Reserved LocalSend filename.", "a58e77bd9378"));
        return value;
    }
    internal static string RelativeName(string? value)
    {
        if(value is not {Length:>0 and <=1024} || value.Contains('\\'))throw new FormatException("Invalid LocalSend relative path.");
        var segments=value.Split('/');
        if(segments.Length>16)throw new FormatException(I18n.Diagnostic("The folder depth is too large.", "53f966786b3f"));
        foreach(string segment in segments)_=FileName(segment);
        return string.Join("/",segments);
    }
    internal static IEnumerable<(string Path,string Name)> FolderFiles(string input)=>
        FolderMembers(input).Where(member=>!member.Directory).Select(member=>(member.Path,member.Name));
    internal static IEnumerable<(string Path,string Name,bool Directory)> FolderMembers(string input)
    {
        string folder=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(input));
        if(folder.Length<=3 || !Directory.Exists(folder))throw new FormatException(I18n.Diagnostic("Select a specific local folder.", "1947003bda30"));
        string root=FileName(Path.GetFileName(folder));int entries=0;
        yield return(folder,root,true);
        var pending=new Stack<string>();pending.Push(folder);
        while(pending.TryPop(out var directory))
        {
            foreach(string file in Directory.EnumerateFileSystemEntries(LocalShareFiles.ValidatePath(directory)))
            {
                if(++entries>1024)throw new FormatException(I18n.Diagnostic("The selected folder contains too many entries.", "83559fd890d3"));
                string full=LocalShareFiles.ValidatePath(file);
                string name=RelativeName(root+"/"+Path.GetRelativePath(folder,full).Replace('\\','/'));
                bool directoryEntry=(File.GetAttributes(full)&FileAttributes.Directory)!=0;
                if(directoryEntry)pending.Push(full);
                yield return(full,name,directoryEntry);
            }
        }
    }
}
