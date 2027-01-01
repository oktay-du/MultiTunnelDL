using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record WebRtcSignalRequest(string Id,bool Media=false,int Port=0,int Minutes=3,bool Confirm=false,bool Discovery=false);
public sealed record WebRtcSignalDiscoverRequest(string Id,bool Media=false,int Seconds=6,bool Confirm=false);
public sealed record WebRtcSignalConnect(string Id,int Port,string Fingerprint,string Code,bool Media=false,bool Confirm=false);
public sealed record WebRtcSignalAccess(string Id,bool Confirm=false);
public sealed record WebRtcSignalStop(string Id,bool Confirm=false);
public sealed record WebRtcSignalStatus(string? Id=null,string State="idle",string? Session=null,bool Media=false,string? Address=null,
    int Port=0,string? Fingerprint=null,DateTimeOffset? Until=null,string? Issue=null,string? Discovery=null);
public sealed record WebRtcSignalCredentials(string Id,string Address,int Port,string Fingerprint,string Code,DateTimeOffset Until)
{
    public override string ToString()=>"WebRTC-Verbindungsfreigabe";
}
internal sealed record WebRtcSignalTarget(string Id,bool Media,LocalLink Link,IPAddress Peer,bool Offer,Func<bool> Active,
    Func<WebRtcDescription> Description,Func<WebRtcRemoteRequest,CancellationToken,Task> Apply);

internal static class WebRtcSignalWire
{
    internal sealed record Message(string Type,bool Media,string? Code=null,string? Sdp=null,string? Fingerprint=null);
    internal static async Task Write(Stream stream,Message message,CancellationToken token)
    {
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(message,Storage.Json);
        if(data.Length is <1 or >131072)throw new IOException(I18n.Diagnostic("WebRTC connection description is too large.", "bc451ec2366f"));
        byte[] header=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(header,(uint)data.Length);
        await stream.WriteAsync(header,token).ConfigureAwait(false);await stream.WriteAsync(data,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static async Task<Message> Read(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        uint length=BinaryPrimitives.ReadUInt32BigEndian(header);
        if(length is <1 or >131072)throw new IOException(I18n.Diagnostic("WebRTC connection description is too large.", "bc451ec2366f"));
        byte[] data=new byte[(int)length];await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        try{return JsonSerializer.Deserialize<Message>(data,Storage.Json)??throw new IOException(I18n.Diagnostic("WebRTC connection description is missing.", "61535b6f6072"));}
        catch(JsonException error){throw new IOException(I18n.Diagnostic("Invalid WebRTC connection description.", "fcfc6871bad4"),error);}
    }
    internal static string Code(string? value)
    {
        string result=(value??"").Replace("-","",StringComparison.Ordinal).Trim().ToLowerInvariant();
        if(result.Length!=32||!result.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Indicate the 32-digit WebRTC connection code.", "159992c90b7e"));
        return result;
    }
    internal static WebRtcRemoteRequest Description(string session,bool media,Message message,string type)
    {
        if(message.Type!=type||message.Media!=media||message.Sdp is not {Length:>0 and <=65536}||message.Fingerprint==null||
            WebRtcSdp.Fingerprint(message.Sdp)!=LocalSendProtocol.Pin(message.Fingerprint))
            throw new IOException(I18n.Diagnostic("WebRTC connection description does not match the secure handover.", "250852a19b2d"));
        return new(session,message.Sdp,message.Fingerprint,true);
    }
    internal static readonly SslApplicationProtocol Alpn=new("mtdl-webrtc-signal/1");
}
internal sealed class WebRtcPrivateSignal:IAsyncDisposable
{
    private readonly object gate=new();
    private readonly WebRtcSignalTarget target;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource stop;
    private readonly PrivateTcpPeerListener listener;
    private readonly X509Certificate2 certificate;
    private readonly byte[] code=RandomNumberGenerator.GetBytes(16);
    private readonly Task work,guard,discovery;
    private WebRtcSignalStatus status;
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0&&!stop.IsCancellationRequested&&!work.IsCompleted;
    internal WebRtcPrivateSignal(WebRtcSignalTarget target,int port,int minutes,Func<bool> allowed,CancellationToken owner,bool announce=false)
    {
        OfflineTestGuard.RequireLive("Private WebRTC signalling");
        this.target=target;this.allowed=allowed;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(minutes));
        certificate=AirDropTransport.Certificate(target.Link);
        try{listener=new(target.Link,target.Peer,port);}catch{certificate.Dispose();stop.Dispose();throw;}
        status=new(Id,"listening",target.Id,target.Media,target.Link.Address.ToString(),listener.Port,
            LocalSendProtocol.Fingerprint(certificate),DateTimeOffset.UtcNow.AddMinutes(minutes));
        work=Task.Run(Run);guard=Task.Run(Guard);
        // Only the chosen device receives a DNS-SD answer. Identity pins and
        // the secret code are still handed over independently by the user.
        discovery=announce?PrivateFileAdvertisement.Start(target.Link,target.Peer,"_mtdl-rtc",Id,listener.Port,
            ["v=1","kind="+(target.Media?"media":"files")],Allowed,value=>Update(old=>old with{Discovery=value}),stop.Token):Task.CompletedTask;
    }
    internal WebRtcSignalStatus View(){lock(gate)return status;}
    private void Update(Func<WebRtcSignalStatus,WebRtcSignalStatus> change){lock(gate)status=change(status);}
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed()&&target.Active()&&target.Link.Available();
    internal WebRtcSignalCredentials Access(WebRtcSignalAccess request)
    {
        if(request.Id!=Id||!request.Confirm||!Active||!Allowed())throw new FormatException(I18n.Diagnostic("confirm the connection code of the active signaling.", "6ec494b53fd9"));
        lock(gate)return new(Id,status.Address!,status.Port,status.Fingerprint!,Convert.ToHexStringLower(code),status.Until!.Value);
    }
    private async Task Guard()
    {
        try{while(Allowed())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private async Task Run()
    {
        bool complete=false;
        try
        {
            for(int attempt=0;attempt<4&&Allowed();attempt++)
            {
                await using var network=await listener.Accept(stop.Token).ConfigureAwait(false);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);deadline.CancelAfter(TimeSpan.FromSeconds(45));
                var token=deadline.Token;
                await using var tls=new SslStream(network,false);
                bool approved=false;
                try
                {
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate=certificate,EnabledSslProtocols=SslProtocols.Tls13,CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                        AllowTlsResume=false,ApplicationProtocols=[WebRtcSignalWire.Alpn]
                    },token).ConfigureAwait(false);
                    if(tls.NegotiatedApplicationProtocol!=WebRtcSignalWire.Alpn)throw new IOException(I18n.Diagnostic("WebRTC signaling protocol is missing.", "3801636c4296"));
                    var hello=await WebRtcSignalWire.Read(tls,token).ConfigureAwait(false);
                    if(hello.Type!="hello"||hello.Media!=target.Media||hello.Code==null||
                        !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(WebRtcSignalWire.Code(hello.Code)),code))
                        continue;
                    approved=true;
                    if(!Allowed())throw new OperationCanceledException(token);
                    Update(old=>old with{State="exchanging"});
                    var offer=target.Description();
                    await WebRtcSignalWire.Write(tls,new("offer",target.Media,Sdp:offer.Sdp,Fingerprint:offer.Fingerprint),token).ConfigureAwait(false);
                    var answer=await WebRtcSignalWire.Read(tls,token).ConfigureAwait(false);
                    var remote=WebRtcSignalWire.Description(target.Id,target.Media,answer,"answer");
                    if(!Allowed())throw new OperationCanceledException(token);
                    await target.Apply(remote,token).ConfigureAwait(false);
                    await WebRtcSignalWire.Write(tls,new("complete",target.Media),token).ConfigureAwait(false);
                    complete=true;break;
                }
                catch(OperationCanceledException)when(stop.IsCancellationRequested){break;}
                catch(Exception error)when(error is IOException or FormatException or AuthenticationException or OperationCanceledException)
                {if(approved)throw new IOException(I18n.Diagnostic("WebRTC descriptions could not be completely handed over.", "38050b9c4770"),error);}
            }
        }
        catch(OperationCanceledException){}
        catch(IOException error){Update(old=>old with{Issue=TvLibrary.Title(error.Message,140)});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            Update(old=>old with{State=complete?"completed":"closed"});
        }
    }
    internal static async Task<bool> Connect(WebRtcSignalTarget target,WebRtcSignalConnect request,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private WebRTC signalling");
        string code=WebRtcSignalWire.Code(request.Code);byte[] expected=Convert.FromHexString(LocalSendProtocol.Pin(request.Fingerprint));
        if(!allowed()||!target.Active()||target.Offer||request.Port is <1 or >65535)throw new IOException(I18n.Diagnostic("WebRTC response session is not available.", "0cf536ecbae5"));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(50));var ct=deadline.Token;
        await using var network=await target.Link.Connect(target.Peer,request.Port,ct).ConfigureAwait(false);
        await using var tls=new SslStream(network,false,(_,cert,_,_)=>cert!=null&&
            CryptographicOperations.FixedTimeEquals(expected,SHA256.HashData(cert.GetRawCertData())));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost=new IPAddress(target.Peer.GetAddressBytes()).ToString(),EnabledSslProtocols=SslProtocols.Tls13,
            CertificateRevocationCheckMode=X509RevocationMode.NoCheck,AllowTlsResume=false,ApplicationProtocols=[WebRtcSignalWire.Alpn]
        },ct).ConfigureAwait(false);
        if(tls.NegotiatedApplicationProtocol!=WebRtcSignalWire.Alpn)throw new IOException(I18n.Diagnostic("WebRTC signaling protocol is missing.", "3801636c4296"));
        await WebRtcSignalWire.Write(tls,new("hello",target.Media,Code:code),ct).ConfigureAwait(false);
        var offer=await WebRtcSignalWire.Read(tls,ct).ConfigureAwait(false);
        var remote=WebRtcSignalWire.Description(target.Id,target.Media,offer,"offer");
        if(!allowed()||!target.Active()||!target.Link.Available())throw new OperationCanceledException(ct);
        await target.Apply(remote,ct).ConfigureAwait(false);
        var answer=target.Description();
        await WebRtcSignalWire.Write(tls,new("answer",target.Media,Sdp:answer.Sdp,Fingerprint:answer.Fingerprint),ct).ConfigureAwait(false);
        var reply=await WebRtcSignalWire.Read(tls,ct).ConfigureAwait(false);
        if(reply.Type!="complete"||reply.Media!=target.Media)throw new IOException(I18n.Diagnostic("WebRTC counterpart did not confirm the response.", "a6228a68adf2"));
        return true;
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await discovery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        certificate.Dispose();CryptographicOperations.ZeroMemory(code);stop.Dispose();
    }
}
