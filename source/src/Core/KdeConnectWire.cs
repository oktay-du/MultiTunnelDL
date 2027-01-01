using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record KdeConnectIdentity(string DeviceId,string Certificate)
{
    public override string ToString()=>"KDE Connect device identity";
    internal static KdeConnectIdentity Create()
    {
        string id=Guid.NewGuid().ToString("N");
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN="+id,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(5));
        byte[] pfx=certificate.Export(X509ContentType.Pkcs12);
        try{return new(id,Convert.ToBase64String(pfx));}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    internal X509Certificate2 Open()
    {
        byte[] pfx=Convert.FromBase64String(Certificate);
        // Schannel needs an accessible private-key container for mutual TLS.
        // The imported key is temporary and the certificate is never added to a trust store.
        try{return X509CertificateLoader.LoadPkcs12(pfx,null,OperatingSystem.IsWindows()?X509KeyStorageFlags.UserKeySet:X509KeyStorageFlags.EphemeralKeySet);}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
}

internal sealed record KdePacket(string Type,JsonElement Body,long? Size=null,int? Port=null)
{
    internal string Text(string key)=>Body.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()??"":"";
    internal long Number(string key,long fallback=0)=>Body.TryGetProperty(key,out var value) &&
        value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out var number)?number:fallback;
    internal bool Flag(string key)=>Body.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.True;
    internal bool Has(string key)=>Body.TryGetProperty(key,out _);
}

internal static class KdeConnectWire
{
    internal const string Identity="kdeconnect.identity",Pair="kdeconnect.pair",Share="kdeconnect.share.request",
        ShareUpdate="kdeconnect.share.request.update",Ping="kdeconnect.ping",Battery="kdeconnect.battery",
        BatteryRequest="kdeconnect.battery.request",Clipboard="kdeconnect.clipboard",ClipboardConnect="kdeconnect.clipboard.connect",
        ClipboardFile="kdeconnect.clipboard.file",Mpris="kdeconnect.mpris",MprisRequest="kdeconnect.mpris.request",
        FindPhone="kdeconnect.findmyphone.request",Notification="kdeconnect.notification",
        NotificationRequest="kdeconnect.notification.request",NotificationAction="kdeconnect.notification.action",
        NotificationReply="kdeconnect.notification.reply",MousepadRequest="kdeconnect.mousepad.request",
        MousepadEcho="kdeconnect.mousepad.echo",MousepadKeyboardState="kdeconnect.mousepad.keyboardstate",
        RunCommand="kdeconnect.runcommand",RunCommandRequest="kdeconnect.runcommand.request",RunCommandOutput="kdeconnect.runcommand.output",
        SystemVolume="kdeconnect.systemvolume",SystemVolumeRequest="kdeconnect.systemvolume.request",
        Telephony="kdeconnect.telephony",TelephonyMute="kdeconnect.telephony.request_mute",
        Connectivity="kdeconnect.connectivity_report",ConnectivityRequest="kdeconnect.connectivity_report.request",Sftp="kdeconnect.sftp",SftpRequest="kdeconnect.sftp.request",Presenter="kdeconnect.presenter";
    internal const int Protocol=8,MinPort=1716,MaxPort=1764,PacketMaximum=65536;
    internal static readonly string[] Incoming=[Share,ShareUpdate,Ping,Battery];
    internal static readonly string[] Outgoing=[Share,ShareUpdate,Ping,BatteryRequest];
    internal static bool DeviceId(string id)=>id.Length is >=32 and <=38 && id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
    internal static bool ValidPort(int port)=>port is >=MinPort and <=MaxPort;
    internal static byte[] Packet(string kind,object body,long? size=null,int? port=null)
    {
        var packet=new Dictionary<string,object?>{{"id",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()},{"type",kind},{"body",body}};
        if(size.HasValue)
        {
            packet["payloadSize"]=size.Value;
            packet["payloadTransferInfo"]=new{port};
        }
        byte[] encoded=JsonSerializer.SerializeToUtf8Bytes(packet,Storage.Json);
        if(encoded.Length>PacketMaximum)throw new IOException(I18n.Diagnostic("KDE Connect message is too big.", "0c270d83d730"));
        return [..encoded,10];
    }
    internal static byte[] Identification(string id,string name,int? port=null,string? target=null,bool secure=false,
        string[]? incoming=null,string[]? outgoing=null,int protocol=Protocol)
    {
        var body=new Dictionary<string,object>{{"deviceId",id},{"deviceName",name},{"protocolVersion",protocol}};
        if(port.HasValue)body["tcpPort"]=port.Value;
        if(target!=null&&protocol==Protocol){body["targetDeviceId"]=target;body["targetProtocolVersion"]=Protocol;}
        if(secure||protocol==7){body["deviceType"]="desktop";body["incomingCapabilities"]=incoming??Incoming;body["outgoingCapabilities"]=outgoing??Outgoing;}
        return Packet(Identity,body);
    }
    internal static KdePacket Parse(byte[] bytes)
    {
        if(bytes.Length>PacketMaximum)throw new IOException(I18n.Diagnostic("KDE Connect message is too big.", "0c270d83d730"));
        using var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=16});
        var root=json.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("type",out var type) ||
            type.ValueKind!=JsonValueKind.String || !root.TryGetProperty("body",out var body) || body.ValueKind!=JsonValueKind.Object)
            throw new IOException(I18n.Diagnostic("Invalid KDE Connect message.", "c3b4963548ce"));
        long? size=null;int? port=null;
        if(root.TryGetProperty("payloadSize",out var length))
        {
            if(!length.TryGetInt64(out long count) || count<0 ||
                !root.TryGetProperty("payloadTransferInfo",out var transfer) || transfer.ValueKind!=JsonValueKind.Object ||
                !transfer.TryGetProperty("port",out var p) || !p.TryGetInt32(out int number) || !ValidPort(number))
                throw new IOException(I18n.Diagnostic("Invalid KDE Connect user data description.", "8f3fc0ff53bc"));
            size=count;port=number;
        }
        return new(type.GetString()!,body.Clone(),size,port);
    }
    internal static async Task<KdePacket> ReadPlain(Stream stream,CancellationToken token)
    {
        // Do not read beyond the terminating newline: the next byte may be TLS.
        using var result=new MemoryStream();
        byte[] one=new byte[1];
        while(result.Length<8192)
        {
            await stream.ReadExactlyAsync(one,token).ConfigureAwait(false);
            if(one[0]==10)return Parse(result.ToArray());
            result.WriteByte(one[0]);
        }
        throw new IOException(I18n.Diagnostic("KDE Connect identity message is too big.", "13861a1b5ad5"));
    }
    internal static string ValidateIdentity(KdePacket packet,string? expected=null,int protocol=Protocol)
    {
        string id=packet.Text("deviceId");
        if(packet.Type!=Identity || !DeviceId(id) || packet.Number("protocolVersion")!=protocol ||
            (expected!=null && !string.Equals(expected,id,StringComparison.Ordinal)))
            throw new IOException(I18n.Diagnostic("The KDE Connect identity or protocol version does not match.", "630cb57c1694"));
        return id;
    }
    internal static string CertificateId(X509Certificate certificate)
    {
        using var x509=new X509Certificate2(certificate);
        var now=DateTime.UtcNow;
        if(now<x509.NotBefore.ToUniversalTime() || now>x509.NotAfter.ToUniversalTime())return "";
        return x509.GetNameInfo(X509NameType.SimpleName,false);
    }
    internal static string Fingerprint(X509Certificate certificate)=>Convert.ToHexStringLower(SHA256.HashData(certificate.GetRawCertData()));
    internal static string Verification(X509Certificate2 local,X509Certificate2 remote,long timestamp)
    {
        byte[] a=local.PublicKey.ExportSubjectPublicKeyInfo(),b=remote.PublicKey.ExportSubjectPublicKeyInfo();
        if(a.AsSpan().SequenceCompareTo(b)<0)(a,b)=(b,a);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(a);hash.AppendData(b);hash.AppendData(Encoding.ASCII.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexString(hash.GetHashAndReset())[..8];
    }
    internal static async Task<SslStream> Secure(Stream stream,bool server,X509Certificate2 own,string peerId,string? pin,CancellationToken token)
    {
        // A new certificate is only usable for pairing, later data channels must match the confirmed TLS certificate.
        var tls=new SslStream(stream,false,(_,certificate,_,_)=>
            certificate!=null && CertificateId(certificate)==peerId &&
            (pin==null || Fingerprint(certificate)==pin));
        try
        {
            if(server)
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate=own,ClientCertificateRequired=true,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                    CertificateRevocationCheckMode=X509RevocationMode.NoCheck,AllowTlsResume=false,
                    CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck}
                },token).ConfigureAwait(false);
            else
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost=peerId,ClientCertificates=new X509CertificateCollection{own},EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                    CertificateRevocationCheckMode=X509RevocationMode.NoCheck,AllowTlsResume=false,
                    CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck}
                },token).ConfigureAwait(false);
            if(tls.RemoteCertificate==null || !tls.IsEncrypted || !tls.IsMutuallyAuthenticated)
                throw new AuthenticationException(I18n.Diagnostic("KDE Connect requires double-sided TLS authentication.", "1fa67562f5f5"));
            return tls;
        }
        catch{await tls.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal static async Task Announce(LocalLink link,IPAddress peer,byte[] packet,CancellationToken token)
    {
        link.RequireAvailable();
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        socket.Bind(new IPEndPoint(link.Address,0));
        await socket.SendToAsync(packet,SocketFlags.None,new IPEndPoint(peer,MinPort),token).ConfigureAwait(false);
    }
    internal static PrivateTcpPeerListener Listen(LocalLink link,IPAddress peer)
    {
        for(int port=MinPort;port<=MaxPort;port++)
            try{return new(link,peer,port);}
            catch(SocketException error)when(error.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied){}
        throw new IOException(I18n.Diagnostic("No KDE Connect port available between 1716 and 1764.", "095efe27833f"));
    }
}

internal sealed class KdePacketReader(Stream stream)
{
    private readonly byte[] buffer=new byte[8192];
    private int start,end;
    internal async Task<KdePacket> Read(CancellationToken token)
    {
        using var data=new MemoryStream();
        while(true)
        {
            if(start==end)
            {
                end=await stream.ReadAsync(buffer,token).ConfigureAwait(false);start=0;
                if(end==0)throw new EndOfStreamException(I18n.Diagnostic("KDE Connect connection terminated.", "9543de968879"));
            }
            int newline=Array.IndexOf(buffer,(byte)10,start,end-start);
            int length=(newline<0?end:newline)-start;
            if(data.Length+length>KdeConnectWire.PacketMaximum)throw new IOException(I18n.Diagnostic("KDE Connect message is too big.", "0c270d83d730"));
            data.Write(buffer,start,length);start+=length;
            if(newline>=0){start++;return KdeConnectWire.Parse(data.ToArray());}
        }
    }
}
