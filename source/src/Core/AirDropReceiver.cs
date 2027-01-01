using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record AirDropReceiveRequest(string Adapter,string Directory,string Name="MultiTunnelDL",string? Sender=null,
    string? AdapterId=null,int Port=8770,int Minutes=10,long MaximumBytes=1073741824,bool Discovery=true,bool AllowLan=false,
    string? SenderFingerprint=null,string? Revision=null,bool Confirm=false,bool ContactsOnly=false,bool UseAppleIdentity=false);
public sealed record AirDropReceiveReview(string Revision,string Adapter,string AdapterId,string? Sender,string Name,int Port,int Minutes,
    long MaximumBytes,bool Discovery,bool AllowLan,bool PinnedSender,bool ContactsOnly=false,bool UseAppleIdentity=false);
public sealed record AirDropReceiveStatus(string? Id=null,string State="idle",string? Adapter=null,int Port=0,DateTimeOffset? Until=null,
    string? Fingerprint=null,string? Discovery=null,AirDropIncoming? Offer=null,long Bytes=0,int Completed=0,string[]? LastLinks=null,
    string? Issue=null,DateTimeOffset? DecisionUntil=null,long? TotalBytes=null,bool ContactsOnly=false,bool UseAppleIdentity=false);
public sealed record AirDropReceiveApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm);
public sealed record AirDropStop(string Id,bool Confirm);

internal sealed class AirDropReceiver:IAsyncDisposable
{
    private sealed class Pending(AirDropIncoming offer,DateTimeOffset until)
    {
        internal readonly AirDropIncoming Offer=offer;
        internal readonly DateTimeOffset Until=until;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly object gate=new(),closeGate=new();
    private readonly LocalLink link;
    private readonly IPAddress? expected;
    private readonly string? expectedFingerprint;
    private readonly string directory,name;
    private readonly long maximum;
    private readonly Func<bool> allowed;
    private readonly Func<AirDropArchive.Staged,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<string,CancellationToken> publishDirectory;
    private readonly Action<AirDropReceipt> history;
    private readonly CancellationTokenSource lifetime;
    private readonly X509Certificate2 certificate;
    private readonly AirDropAppleCredentials? appleCredentials;
    private readonly AirDropAppleIdentity? apple;
    private readonly IReadOnlyList<AirDropContact> contacts;
    private readonly bool contactsOnly;
    private readonly TcpListener listener;
    private readonly Task serve,guard,advertise;
    private readonly string fingerprint;
    private string state="listening",discovery="off";
    private Pending? pending;
    private string? issue;
    private long bytes;
    private long? totalBytes;
    private int completed;
    private string[] lastLinks=[];
    private Task? closing;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal string ServiceId{get;}=AirDropMdns.ServiceId();
    internal DateTimeOffset Until{get;}
    internal int Port{get;}
    internal bool Active=>!lifetime.IsCancellationRequested && !serve.IsCompleted;
    internal AirDropReceiver(AirDropReceiveReview reviewed,LocalLink link,IPAddress? expected,string? expectedFingerprint,string directory,
        Func<bool> allowed,Func<AirDropArchive.Staged,CancellationToken,LocalSendFileResult> publish,
        Action<string,CancellationToken> publishDirectory,Action<AirDropReceipt> history,CancellationToken owner,
        AirDropAppleIdentity? apple=null,IReadOnlyList<AirDropContact>? contacts=null)
    {
        OfflineTestGuard.RequireLive("AirDrop reception");
        this.link=link;this.expected=expected;this.expectedFingerprint=expectedFingerprint;this.directory=directory;
        name=reviewed.Name;maximum=reviewed.MaximumBytes;this.allowed=allowed;this.publish=publish;
        this.publishDirectory=publishDirectory;this.history=history;
        this.apple=apple;this.contacts=contacts??[];contactsOnly=reviewed.ContactsOnly;
        if(contactsOnly&&apple==null)throw new FormatException(I18n.Diagnostic("Select Apple identity for contact sharing.", "5660cb14aaac"));
        appleCredentials=apple?.Open();
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        Until=DateTimeOffset.UtcNow.AddMinutes(reviewed.Minutes);lifetime.CancelAfter(TimeSpan.FromMinutes(reviewed.Minutes));
        certificate=appleCredentials?.Certificate??AirDropTransport.Certificate(link);fingerprint=LocalSendProtocol.Fingerprint(certificate);
        OfflineTestGuard.RequireLive();
        listener=new TcpListener(link.Address,reviewed.Port);
        try
        {
            link.RequireAvailable();
            if(!allowed())throw new IOException(I18n.Diagnostic("AirDrop reception has been revoked.", "ffab8203db6c"));
            listener.Server.ExclusiveAddressUse=true;
            if(link.IsIpv6)listener.Server.DualMode=false;
            listener.Start(8);Port=((IPEndPoint)listener.LocalEndpoint).Port;
            serve=Serve();guard=Guard();
            advertise=reviewed.Discovery?AirDropMdns.Advertise(link,ServiceId,Port,expected,Permitted,
                value=>{lock(gate)discovery=value;},lifetime.Token):Task.CompletedTask;
        }
        catch{listener.Stop();lifetime.Dispose();if(appleCredentials==null)certificate.Dispose();else appleCredentials.Dispose();throw;}
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException){return false;}
    }
    internal AirDropReceiveStatus View()
    {
        lock(gate)
        {
            bool active=Active;
            return new(Id,active?state:"closed",link.Address.ToString(),Port,Until,fingerprint,discovery,
                active && state=="awaiting-approval"?pending?.Offer:null,bytes,completed,active?lastLinks.ToArray():null,
                issue,active && state=="awaiting-approval"?pending?.Until:null,totalBytes,contactsOnly,apple!=null);
        }
    }
    internal bool Approve(AirDropReceiveApproval approval)
    {
        lock(gate)
        {
            if(!approval.Confirm || approval.Id!=Id || state!="awaiting-approval" || pending==null ||
                pending.Offer.Id!=approval.Offer || pending.Offer.Revision!=approval.Revision ||
                pending.Until<=DateTimeOffset.UtcNow || !Permitted())
                throw new FormatException(I18n.Diagnostic("Re-examine and confirm the current AirDrop offer.", "efc5339d7ef3"));
            if(approval.Accept && pending.Offer.Bytes is {} size && size>0 &&
                new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<size)
                throw new IOException(I18n.Diagnostic("Not enough storage for the selected AirDrop offer.", "00d00b2674f5"));
            return pending.Decision.TrySetResult(approval.Accept);
        }
    }
    private async Task Guard()
    {
        var radio=NativeAwdlProvider.KeepActive(link,Permitted,lifetime.Token);
        try
        {
            while(Permitted() && link.Available())
                await Task.Delay(1000,lifetime.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
        finally
        {
            if(!lifetime.IsCancellationRequested)await lifetime.CancelAsync().ConfigureAwait(false);
            await radio.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private async Task Serve()
    {
        var token=lifetime.Token;var clients=new List<Task>();Task<TcpClient>? accepting=null;
        var tick=Task.Delay(250,token);
        try
        {
            while(Permitted())
            {
                foreach(var finished in clients.Where(task=>task.IsCompleted).ToArray())
                {clients.Remove(finished);await finished.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                if(clients.Count<6)accepting??=listener.AcceptTcpClientAsync(token).AsTask();
                IEnumerable<Task> waits=clients.Append(tick);
                if(accepting!=null)waits=waits.Append(accepting);
                await Task.WhenAny(waits).ConfigureAwait(false);
                if(tick.IsCompleted)tick=Task.Delay(250,token);
                if(accepting?.IsCompleted==true)
                {
                    var client=await accepting.ConfigureAwait(false);accepting=null;
                    if(Permitted() && client.Client.RemoteEndPoint is IPEndPoint remote && link.IsPeer(remote.Address,expected))
                        clients.Add(Client(client,link.Peer(remote.Address.ToString()),token));
                    else client.Dispose();
                }
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            if(!lifetime.IsCancellationRequested)await lifetime.CancelAsync().ConfigureAwait(false);
            listener.Stop();
            if(accepting!=null)
                try{(await accepting.ConfigureAwait(false)).Dispose();}
                catch(Exception error)when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate){state="closed";pending?.Decision.TrySetCanceled();pending=null;lastLinks=[];}
        }
    }
    private async Task Client(TcpClient client,IPAddress remote,CancellationToken token)
    {
        using(client)
        {
            string? senderCertificate=null;byte[][]? peerChain=null;
            using var ssl=new SslStream(client.GetStream(),leaveInnerStreamOpen:false,(_,cert,chain,_)=>
            {
                senderCertificate=cert==null?null:LocalSendProtocol.Fingerprint(cert);
                peerChain=chain?.ChainElements.Cast<X509ChainElement>().Take(8).Select(element=>element.Certificate.RawData).ToArray();
                // Public mode accepts self-signed peers. An optional exact
                // sender certificate is required on Ask, never installed.
                return true;
            });
            AirDropHttp? http=null;
            Pending? current=null;
            AirDropArchive.Received? archive=null;
            var results=new List<LocalSendFileResult>();
            string outcome="failed";string? failure=null;DateTimeOffset started=DateTimeOffset.UtcNow;
            try
            {
                if(!Permitted() || !link.Available())return;
                using(var authentication=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    authentication.CancelAfter(TimeSpan.FromSeconds(12));
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate=appleCredentials==null?certificate:null,ServerCertificateContext=appleCredentials?.Context,
                        ClientCertificateRequired=expectedFingerprint!=null||apple!=null,
                        EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                        CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                        AllowTlsResume=false
                    },authentication.Token).ConfigureAwait(false);
                }
                http=new(ssl,Permitted);
                bool discovered=false;
                while(Permitted())
                {
                    AirDropHttp.Head head;byte[] body;string route;
                    using(var request=CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        request.CancelAfter(TimeSpan.FromSeconds(16));
                        head=await http.ReadHead(request.Token).ConfigureAwait(false);
                        route=head.Route;
                        if(route=="/Upload" || discovered && route=="/Discover")
                            throw new FormatException(I18n.Diagnostic("AirDrop request is not allowed in this session.", "8a5373629378"));
                        if(head.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                            await http.Reply(100,null,request.Token).ConfigureAwait(false);
                        body=await http.ReadSmall(head,AirDropProtocol.MetadataLimit,request.Token).ConfigureAwait(false);
                    }
                    if(route=="/Discover")
                    {
                        var record=AirDropProtocol.IdentityRecord(body);discovered=true;
                        if(expectedFingerprint!=null&&!string.Equals(senderCertificate,expectedFingerprint,StringComparison.OrdinalIgnoreCase))
                        {await http.Reply(200,AirDropProtocol.DiscoverDenied(),token).ConfigureAwait(false);return;}
                        string? contact=apple?.Match(record,ssl.RemoteCertificate,peerChain,contacts);
                        if(contactsOnly&&contact==null)
                        {await http.Reply(200,AirDropProtocol.DiscoverDenied(),token).ConfigureAwait(false);return;}
                        await http.Reply(200,AirDropProtocol.DiscoverAnswer(name,contact!=null?apple?.RecordBytes():null,contact!=null),token,keep:true).ConfigureAwait(false);
                        continue;
                    }
                    if(expectedFingerprint!=null && !string.Equals(senderCertificate,expectedFingerprint,StringComparison.OrdinalIgnoreCase))
                    {await http.Reply(403,null,token).ConfigureAwait(false);return;}
                    string? verifiedContact=apple?.Match(AirDropProtocol.IdentityRecord(body),ssl.RemoteCertificate,peerChain,contacts);
                    if(contactsOnly&&verifiedContact==null){await http.Reply(403,null,token).ConfigureAwait(false);return;}
                    var offer=AirDropProtocol.ParseAsk(body,maximum);
                    string id=Guid.NewGuid().ToString("N");
                    string revision=TvLibrary.Hash(JsonSerializer.Serialize(new{Id,Offer=id,Sender=remote.ToString(),
                        Fingerprint=senderCertificate,Contact=verifiedContact,offer.Name,offer.Model,offer.Transfer,offer.Files,offer.Links},Storage.Json));
                    var view=new AirDropIncoming(id,revision,offer.Name,offer.Model,remote.ToString(),senderCertificate,offer.Files,offer.Links,offer.Bytes,verifiedContact);
                    var proposed=new Pending(view,DateTimeOffset.UtcNow.AddSeconds(30));
                    lock(gate)
                    {
                        if(pending==null && state=="listening" && Permitted())
                        {
                            current=pending=proposed;state="awaiting-approval";bytes=0;completed=0;issue=null;totalBytes=offer.Bytes;
                        }
                    }
                    if(current==null){await http.Reply(409,null,token).ConfigureAwait(false);return;}
                    bool accept;
                    using(var consent=CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        consent.CancelAfter(TimeSpan.FromSeconds(30));
                        try{accept=await current.Decision.Task.WaitAsync(consent.Token).ConfigureAwait(false);}
                        catch(OperationCanceledException)when(!token.IsCancellationRequested){accept=false;}
                    }
                    if(!accept || !Permitted())
                    {
                        outcome="rejected";
                        if(Permitted())await http.Reply(401,null,token).ConfigureAwait(false);
                        return;
                    }
                    if(offer.Links.Length>0)
                    {
                        lock(gate){lastLinks=offer.Links.ToArray();completed=offer.Links.Length;}
                        await http.Reply(200,AirDropProtocol.AskAnswer(name,verifiedContact!=null?apple?.RecordBytes():null),token).ConfigureAwait(false);outcome="received";return;
                    }
                    lock(gate)state="receiving";
                    await http.Reply(200,AirDropProtocol.AskAnswer(name,verifiedContact!=null?apple?.RecordBytes():null),token,keep:true).ConfigureAwait(false);
                    AirDropHttp.Head upload;
                    using(var request=CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        request.CancelAfter(TimeSpan.FromSeconds(30));
                        upload=await http.ReadHead(request.Token).ConfigureAwait(false);
                        if(upload.Route!="/Upload" || offer.Transfer!=null &&
                            !string.Equals(offer.Transfer,upload.Header("TransferID"),StringComparison.OrdinalIgnoreCase))
                            throw new FormatException(I18n.Diagnostic("The AirDrop file session has been changed.", "b1d033d2cf50"));
                        if(upload.Length==null && !upload.Chunked)throw new FormatException(I18n.Diagnostic("AirDrop archive has no content frame.", "3b8c45279367"));
                        string? type=upload.Header("Content-Type")?.Split(';',2)[0].Trim();
                        if(type is not ("application/x-dvzip" or "application/x-cpio"))
                        {await http.Reply(415,null,token).ConfigureAwait(false);return;}
                        if(upload.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                            await http.Reply(100,null,request.Token).ConfigureAwait(false);
                    }
                    string content=upload.Header("Content-Type")!.Split(';',2)[0].Trim();
                    long decodedLimit=AirDropArchive.MaximumArchive(maximum);
                    using var payload=http.ReadBody(upload,decodedLimit+decodedLimit/100+2*1024*1024);
                    void Progress(string file,long count){lock(gate){bytes=count;}}
                    if(content=="application/x-dvzip")
                    {
                        using var decoder=new AirDropDvZip.Reader(payload,decodedLimit);
                        archive=await AirDropArchive.Read(decoder,offer.Files,directory,maximum,Permitted,Progress,token).ConfigureAwait(false);
                    }
                    else
                    {
                        using var decoder=new GZipStream(payload,CompressionMode.Decompress,leaveOpen:true);
                        archive=await AirDropArchive.Read(decoder,offer.Files,directory,maximum,Permitted,Progress,token).ConfigureAwait(false);
                    }
                    lock(gate)totalBytes=archive.Bytes;
                    if(!Permitted())throw new OperationCanceledException();
                    foreach(string relative in archive.Directories)
                        publishDirectory(relative,token);
                    foreach(var file in archive.Files)
                    {
                        results.Add(publish(file,token));
                        lock(gate)completed++;
                    }
                    outcome=results.All(file=>file.State=="received")?"received":"partial";
                    await http.Reply(200,null,token).ConfigureAwait(false);return;
                }
            }
            catch(OperationCanceledException){outcome="cancelled";failure="AirDrop reception has ended.";}
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                failure=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"AirDrop connection or archive could not be processed.";
                if(http!=null && Permitted())
                    try
                    {
                        using var reply=CancellationTokenSource.CreateLinkedTokenSource(token);reply.CancelAfter(TimeSpan.FromSeconds(3));
                        await http.Reply(error is FormatException?400:500,null,reply.Token).ConfigureAwait(false);
                    }
                    catch(Exception ignored)when(ignored is not OutOfMemoryException){}
            }
            finally
            {
                if(archive!=null)foreach(var file in archive.Files)AirDropArchive.DeleteStage(file.Path);
                if(current!=null)
                {
                    if(results.Count>0 && outcome!="received")outcome="partial";
                    var received=results.Count==0 && current.Offer.Links.Length==0 && outcome!="received"?
                        current.Offer.Files.Select(file=>new LocalSendFileResult(TvLibrary.Hash(file.Path),file.Path,file.Bytes??0,0,"not-received")).ToArray():
                        results.ToArray();
                    try{history(new(current.Offer.Id,"receive",remote.ToString(),outcome,started,DateTimeOffset.UtcNow,
                        received,outcome=="received"?current.Offer.Links.Length:0,failure,outcome=="received"?archive?.Directories.Length??0:0));}
                    catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
                    lock(gate)
                    {
                        if(pending==current)
                        {pending=null;state="listening";issue=failure??(outcome=="received"?"AirDrop offer received.":null);}
                    }
                }
            }
        }
    }
    public ValueTask DisposeAsync(){lock(closeGate)return new(closing??=Close());}
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);listener.Stop();
        await Task.WhenAll(serve,guard,advertise).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if(appleCredentials==null)certificate.Dispose();else appleCredentials.Dispose();lifetime.Dispose();
    }
}
