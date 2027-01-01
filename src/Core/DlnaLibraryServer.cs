using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record DlnaLibraryMetadata(string? Artist=null,string? Album=null,string? Genre=null,string? Date=null,
    string? Description=null,string? Director=null,string? Cast=null,int? DurationMs=null);
public sealed record DlnaLibraryFile(string Id,string Name,string Mime,long Bytes,string? StreamingMime=null,
    DlnaLibraryMetadata? Metadata=null,bool HasArtwork=false);
public sealed record DlnaLibraryRequest(string Name,string Adapter,string Receiver,string[]? Items=null,string[]? Paths=null,
    int Minutes=30,bool Discovery=false,string? Revision=null,bool Confirm=false,DlnaStreamingOptions? Streaming=null,string? AdapterId=null,
    bool GroupByType=false,bool IncludeMetadata=false,bool IncludeArtwork=false);
public sealed record DlnaLibraryReview(string Revision,string Name,string Adapter,string Receiver,DlnaLibraryFile[] Files,int Minutes,bool Discovery,
    DlnaStreamingOptions? Streaming=null,string? AdapterId=null,bool GroupByType=false,bool IncludeMetadata=false,bool IncludeArtwork=false);
public sealed record DlnaLibraryStatus(string? Id=null,string State="idle",string? Name=null,string? Receiver=null,string? Description=null,
    DateTimeOffset? Until=null,int Files=0,long Transferred=0,int Requests=0,string? Discovery=null,DlnaStreamingStatus? Streaming=null,uint UpdateId=0);
public sealed record DlnaLibraryStop(string Id,bool Confirm);

internal sealed partial class DlnaLibraryServer:IAsyncDisposable
{
    internal sealed record FileInput(string Id,string Path,string Name,string Mime,long Bytes,long Modified,string Sample,
        string? StreamingMime=null,DlnaLibraryMetadata? Metadata=null,bool IncludeArtwork=false);
    private sealed record Request(string Method,string Path,Dictionary<string,string> Headers,long Length,string Raw);
    private static readonly IPAddress SsdpAddress=IPAddress.Parse("239.255.255.250");
    private readonly IPAddress adapter,receiver;
    private readonly TcpListener listener;
    private readonly CancellationTokenSource lifetime;
    private readonly Func<bool> allowed;
    private readonly Task loop,discoveryLoop,eventLoop;
    private readonly LocalUpnpEvents events;
    private readonly DlnaStreamingOptions streaming;
    private readonly bool grouped;
    private readonly bool includeMetadata,includeArtwork;
    private readonly string ffmpeg;
    private readonly SemaphoreSlim encoders=new(2,2);
    private long transcoded;
    private int activeTranscodes;
    private string? encoderName,transcodeIssue;
    private readonly string host,root,uuid,name;
    private readonly object closeGate=new();
    private Task? closing;
    private volatile string discoveryStatus="off";
    private long transferred;
    private int requests;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal DateTimeOffset Until{get;}
    internal string Description{get;}
    internal bool Active=>!lifetime.IsCancellationRequested && !loop.IsCompleted;
    internal DlnaLibraryStatus View()
    {
        var current=CatalogSnapshot();
        return new(Id,Active?"active":"closed",name,receiver.ToString(),Active?Description:null,
            Until,current.Assets.Length,Interlocked.Read(ref transferred),Volatile.Read(ref requests),discoveryStatus,
            streaming.Enabled?new(Volatile.Read(ref activeTranscodes),Interlocked.Read(ref transcoded),encoderName,transcodeIssue):null,current.UpdateId);
    }
    internal DlnaLibraryServer(string name,LocalLink link,IPAddress receiver,FileInput[] files,int minutes,bool discovery,
        Func<bool> allowed,CancellationToken owner,DlnaStreamingOptions? streaming=null,string ffmpeg="",bool grouped=false,
        bool includeMetadata=false,bool includeArtwork=false)
    {
        OfflineTestGuard.RequireLive("Private DLNA-Medienbibliothek");
        IPAddress adapter=link.Address;
        receiver=link.Peer(receiver.ToString());
        if(link.IsIpv6||!TunerConfig.PrivateAddress(adapter) || !TunerConfig.PrivateAddress(receiver) || receiver.Equals(adapter))
            throw new FormatException(I18n.Diagnostic("Select private IPv4 addresses of the home network adapter and receiver.", "9eddbf19132f"));
        this.name=name;this.adapter=adapter;this.receiver=receiver;this.allowed=allowed;
        this.streaming=DlnaLiveTranscode.Validate(streaming);this.ffmpeg=ffmpeg;this.grouped=grouped;
        this.includeMetadata=includeMetadata;this.includeArtwork=includeArtwork;
        uuid="uuid:"+Guid.NewGuid().ToString();root="/library/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+"/";
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        OfflineTestGuard.RequireLive();
        listener=new TcpListener(adapter,0);
        Until=DateTimeOffset.UtcNow.AddMinutes(minutes);lifetime.CancelAfter(TimeSpan.FromMinutes(minutes));
        var opened=new List<Asset>();
        try
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("The media server release has been revoked.", "70cf47543859"));
            foreach(var file in files)opened.Add(OpenAsset(file,lifetime.Token));
            listener.Server.ExclusiveAddressUse=true;listener.Start(8);
            host=adapter+":"+((IPEndPoint)listener.LocalEndpoint).Port;
            Description="http://"+host+root+"device.xml";
            catalog=BuildCatalog(opened.ToArray(),1);
            events=new(link,receiver,Permitted,service=>
            {
                var current=CatalogSnapshot();
                return (current.UpdateId,DlnaLibraryDocuments.EventDocument(service=="directory",current.Entries,current.UpdateId));
            },lifetime.Token);
            loop=Serve();
            discoveryLoop=discovery?Discover():Task.CompletedTask;
            eventLoop=events.Work();
        }
        catch
        {
            listener.Stop();lifetime.Dispose();
            foreach(var asset in opened)asset.Retire();
            throw;
        }
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }
    private async Task Serve()
    {
        var token=lifetime.Token;
        var clients=new List<Task>();Task<TcpClient>? accept=null;
        var tick=Task.Delay(1000,token);
        try
        {
            while(Permitted())
            {
                foreach(var completed in clients.Where(task=>task.IsCompleted).ToArray())
                {clients.Remove(completed);await completed.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                if(clients.Count<8)accept??=listener.AcceptTcpClientAsync(token).AsTask();
                var pending=clients.Append(tick);
                if(accept!=null)pending=pending.Append(accept);
                await Task.WhenAny(pending).ConfigureAwait(false);
                if(tick.IsCompleted)tick=Task.Delay(1000,token);
                if(accept?.IsCompleted==true)
                {
                    var client=await accept.ConfigureAwait(false);accept=null;
                    if(Permitted() && client.Client.RemoteEndPoint is IPEndPoint peer && peer.Address.Equals(receiver))
                        clients.Add(Handle(client,token));
                    else client.Dispose();
                }
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            listener.Stop();
            if(accept!=null)try{(await accept.ConfigureAwait(false)).Dispose();}
                catch(Exception error)when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            CloseCatalog();
        }
    }
    private Request Parse(string raw)
    {
        var lines=raw.Split("\r\n",StringSplitOptions.None);
        var request=lines[0].Split(' ',StringSplitOptions.None);
        if(request.Length!=3 || request[0] is not ("GET" or "HEAD" or "POST" or "SUBSCRIBE" or "UNSUBSCRIBE") || request[2] is not ("HTTP/1.1" or "HTTP/1.0") ||
            !request[1].StartsWith(root,StringComparison.Ordinal) || request[1].Length>1024 || request[1].Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Invalid media server request.", "01c9754b8d98"));
        var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in lines.Skip(1).TakeWhile(line=>line.Length!=0))
        {
            int colon=line.IndexOf(':');
            if(colon<=0 || !headers.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim()))
                throw new FormatException(I18n.Diagnostic("Invalid HTTP headers.", "76e2c1e8c550"));
        }
        if((headers.TryGetValue("Host",out var address)?!address.Equals(host,StringComparison.OrdinalIgnoreCase):request[2]=="HTTP/1.1") ||
            headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Content-Encoding"))
            throw new FormatException(I18n.Diagnostic("Invalid media server endpoint.", "9db446c197bb"));
        long length=0;
        if(headers.TryGetValue("Content-Length",out string? value) &&
            (!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out length) || length<0 || length>65536))
            throw new FormatException(I18n.Diagnostic("SOAP request too large.", "255b9f710cd5"));
        if(request[0]!="POST" && length!=0)throw new FormatException(I18n.Diagnostic("Invalid media server request.", "01c9754b8d98"));
        return new(request[0],request[1],headers,length,raw);
    }
    private async Task Handle(TcpClient client,CancellationToken token)
    {
        using(client)
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                using var network=client.GetStream();
                var first=new byte[1];await network.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                var request=Parse(await AppGateway.ReadHeader(network,first[0],idle.Token).ConfigureAwait(false));
                if(!Permitted())return;
                Interlocked.Increment(ref requests);
                string relative=request.Path[root.Length..];
                if(request.Method is "SUBSCRIBE" or "UNSUBSCRIBE")
                {
                    if(relative is not ("directory/event" or "connection/event"))
                    {await Reply(network,404,"",false,idle.Token).ConfigureAwait(false);return;}
                    await Subscribe(network,request,relative=="directory/event",idle.Token).ConfigureAwait(false);return;
                }
                if(request.Method=="POST")
                {
                    bool directory=relative=="directory/control";
                    if(!directory && relative!="connection/control")
                    {await Reply(network,404,"",false,idle.Token).ConfigureAwait(false);return;}
                    if(request.Length==0 || !request.Headers.TryGetValue("SOAPAction",out var action))
                    {await Reply(network,400,"",false,idle.Token).ConfigureAwait(false);return;}
                    if(request.Headers.GetValueOrDefault("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                        await network.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),idle.Token).ConfigureAwait(false);
                    var body=new byte[(int)request.Length];await network.ReadExactlyAsync(body,idle.Token).ConfigureAwait(false);
                    var snapshot=CatalogSnapshot();
                    var response=DlnaLibraryDocuments.Action(directory,action,body,snapshot.Entries,name,grouped,snapshot.UpdateId);
                    if(Permitted())await Reply(network,response.Status,response.Response,false,idle.Token).ConfigureAwait(false);
                    return;
                }
                bool head=request.Method=="HEAD";
                string? xml=relative switch
                {
                    "device.xml"=>DlnaLibraryDocuments.Description(uuid,name,root),
                    "directory.xml"=>DlnaLibraryDocuments.Scpd(true),
                    "connection.xml"=>DlnaLibraryDocuments.Scpd(false),_=>null
                };
                if(xml!=null){await Reply(network,200,xml,head,idle.Token).ConfigureAwait(false);return;}
                if(relative.StartsWith("artwork/",StringComparison.Ordinal))
                {
                    using var artwork=AcquireAsset(item=>item.Input.Id==relative[8..]&&item.Artwork!=null);
                    if(artwork?.Artwork is not {} image){await Reply(network,404,"",head,idle.Token).ConfigureAwait(false);return;}
                    using var artworkStop=CancellationTokenSource.CreateLinkedTokenSource(idle.Token,artwork.Token);
                    string artworkHeaders=FormattableString.Invariant($"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: {image.Mime}\r\nContent-Length: {image.Bytes.Length}\r\nCache-Control: no-store\r\nAccept-Ranges: none\r\n\r\n");
                    await network.WriteAsync(Encoding.ASCII.GetBytes(artworkHeaders),artworkStop.Token).ConfigureAwait(false);
                    if(!head&&Permitted())
                    {
                        await network.WriteAsync(image.Bytes,artworkStop.Token).ConfigureAwait(false);
                        Interlocked.Add(ref transferred,image.Bytes.Length);
                    }
                    return;
                }
                if(relative.StartsWith("stream/",StringComparison.Ordinal))
                {
                    using var source=AcquireAsset(item=>item.Input.Id==relative[7..]&&item.Input.StreamingMime!=null);
                    if(source==null){await Reply(network,404,"",head,idle.Token).ConfigureAwait(false);return;}
                    using var variantStop=CancellationTokenSource.CreateLinkedTokenSource(token,source.Token);
                    await StreamVariant(network,request,source.Input,head,variantStop.Token).ConfigureAwait(false);return;
                }
                using var asset=AcquireAsset(item=>item.Path==request.Path);
                if(asset==null){await Reply(network,404,"",head,idle.Token).ConfigureAwait(false);return;}
                using var assetStop=CancellationTokenSource.CreateLinkedTokenSource(idle.Token,asset.Token);
                var assetToken=assetStop.Token;
                var bytes=TorShareSession.SelectBytes(request.Raw,asset.Input.Bytes,asset.Tag,head);
                string status=bytes.Unsatisfiable?"416 Range Not Satisfiable":bytes.Partial?"206 Partial Content":"200 OK";
                string range=bytes.Unsatisfiable?FormattableString.Invariant($"Content-Range: bytes */{asset.Input.Bytes}\r\n"):
                    bytes.Partial?FormattableString.Invariant($"Content-Range: bytes {bytes.Offset}-{bytes.Offset+bytes.Length-1}/{asset.Input.Bytes}\r\n"):"";
                string headers=FormattableString.Invariant($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Type: {asset.Input.Mime}\r\nContent-Length: {bytes.Length}\r\nAccept-Ranges: bytes\r\nETag: {asset.Tag}\r\n{range}Cache-Control: no-store\r\ntransferMode.dlna.org: Streaming\r\n\r\n");
                await network.WriteAsync(Encoding.ASCII.GetBytes(headers),assetToken).ConfigureAwait(false);
                if(head || bytes.Unsatisfiable)return;
                var buffer=new byte[65536];long sent=0;
                while(sent<bytes.Length && Permitted()&&!assetToken.IsCancellationRequested)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(25));
                    int count=await RandomAccess.ReadAsync(asset.Stream.SafeFileHandle,buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes.Length-sent)),
                        bytes.Offset+sent,assetToken).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException();
                    if(!Permitted())return;
                    await network.WriteAsync(buffer.AsMemory(0,count),assetToken).ConfigureAwait(false);
                    sent+=count;Interlocked.Add(ref transferred,count);
                }
            }
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException){}
        }
    }
    private async Task StreamVariant(Stream network,Request request,FileInput file,bool head,CancellationToken token)
    {
        if(!streaming.Enabled||file.StreamingMime==null)return;
        async Task WriteHeader(string status,CancellationToken owner,bool stream=true)
        {
            string headers=$"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Type: {file.StreamingMime}\r\n"+
                "Accept-Ranges: none\r\nCache-Control: no-store\r\ntransferMode.dlna.org: Streaming\r\n"+
                "contentFeatures.dlna.org: DLNA.ORG_OP=00;DLNA.ORG_CI=1\r\n"+(stream?"":"Content-Length: 0\r\n")+"\r\n";
            await network.WriteAsync(Encoding.ASCII.GetBytes(headers),owner).ConfigureAwait(false);
        }
        if(request.Headers.ContainsKey("TimeSeekRange.dlna.org")||
            request.Headers.TryGetValue("Range",out string? range)&&!range.Equals("bytes=0-",StringComparison.OrdinalIgnoreCase))
        {await WriteHeader("416 Range Not Satisfiable",token,false).ConfigureAwait(false);return;}
        if(head){await WriteHeader("200 OK",token).ConfigureAwait(false);return;}
        if(!await encoders.WaitAsync(0,token).ConfigureAwait(false))
        {await WriteHeader("503 Service Unavailable",token,false).ConfigureAwait(false);return;}
        Interlocked.Increment(ref activeTranscodes);bool announced=false;
        try
        {
            transcodeIssue=null;
            await DlnaLiveTranscode.Run(ffmpeg,file,file.StreamingMime,streaming,Permitted,network,
                async owner=>{announced=true;await WriteHeader("200 OK",owner).ConfigureAwait(false);},
                name=>encoderName=name,count=>{Interlocked.Add(ref transcoded,count);Interlocked.Add(ref transferred,count);},token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if(Permitted()&&!token.IsCancellationRequested)transcodeIssue=error is IOException?TvLibrary.Title(error.Message,160):"DLNA conversion interrupted.";
            if(!announced&&!token.IsCancellationRequested)
                try{await WriteHeader("503 Service Unavailable",token,false).ConfigureAwait(false);}catch(IOException){}
        }
        finally{Interlocked.Decrement(ref activeTranscodes);encoders.Release();}
    }
    private static async Task Reply(Stream network,int code,string xml,bool head,CancellationToken token,string extra="")
    {
        byte[] body=Encoding.UTF8.GetBytes(xml);
        string status=code switch{200=>"200 OK",400=>"400 Bad Request",404=>"404 Not Found",412=>"412 Precondition Failed",_=>"500 Internal Server Error"};
        string header=FormattableString.Invariant($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Type: text/xml; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n{extra}\r\n");
        await network.WriteAsync(Encoding.ASCII.GetBytes(header),token).ConfigureAwait(false);
        if(!head && body.Length>0)await network.WriteAsync(body,token).ConfigureAwait(false);
    }
    private async Task Subscribe(Stream network,Request request,bool directory,CancellationToken token)
    {
        var subscription=events.Subscribe(request.Method,directory?"directory":"connection",request.Headers);
        string extra=subscription.Id==null?"":FormattableString.Invariant($"SID: {subscription.Id}\r\nTIMEOUT: Second-{subscription.Seconds}\r\n");
        await Reply(network,subscription.Code,"",false,token,extra).ConfigureAwait(false);
        if(subscription.Initial&&subscription.Id!=null&&Permitted())events.Activate(subscription.Id);
    }
    private async Task Discover()
    {
        var token=lifetime.Token;
        Socket? socket=null;
        try
        {
            int index=MulticastTuner.InterfaceIndex(adapter);
            OfflineTestGuard.RequireLive();
            socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
            socket.Bind(new IPEndPoint(IPAddress.Any,1900));
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(SsdpAddress,adapter));
            OfflineTestGuard.RequireLive();
            using var sender=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            LocalSendProtocol.BindPrivateSocket(sender,adapter);
            discoveryStatus="listening";
            var buffer=new byte[8192];long prior=0;
            string[] targets=["upnp:rootdevice",uuid,DlnaLibraryDocuments.DeviceType,DlnaLibraryDocuments.DirectoryType,DlnaLibraryDocuments.ConnectionType];
            while(Permitted())
            {
                var packet=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token).ConfigureAwait(false);
                if(packet.PacketInformation.Interface!=index || !packet.PacketInformation.Address.Equals(SsdpAddress) ||
                    packet.RemoteEndPoint is not IPEndPoint peer || !peer.Address.Equals(receiver) ||
                    (packet.SocketFlags&SocketFlags.Truncated)!=0)continue;
                long now=Environment.TickCount64;
                if(now-prior<700)continue;
                string text=Encoding.ASCII.GetString(buffer,0,packet.ReceivedBytes);
                var lines=text.Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
                if(lines.Length<3 || lines[0]!="M-SEARCH * HTTP/1.1" ||
                    !lines.Any(line=>line.Equals("MAN: \"ssdp:discover\"",StringComparison.OrdinalIgnoreCase)))continue;
                string? st=lines.FirstOrDefault(line=>line.StartsWith("ST:",StringComparison.OrdinalIgnoreCase))?[3..].Trim();
                if(st==null || st!="ssdp:all" && !targets.Contains(st,StringComparer.Ordinal))continue;
                prior=now;
                foreach(string target in st=="ssdp:all"?targets:[st])
                {
                    if(!Permitted())return;
                    string usn=target==uuid?uuid:uuid+"::"+target;
                    string reply=$"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=60\r\nEXT:\r\nLOCATION: {Description}\r\n"+
                        $"SERVER: Windows UPnP/1.0 MultiTunnelDL/1.0\r\nST: {target}\r\nUSN: {usn}\r\n\r\n";
                    await sender.SendToAsync(Encoding.ASCII.GetBytes(reply).AsMemory(),SocketFlags.None,peer,token).ConfigureAwait(false);
                }
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException)
        {if(!token.IsCancellationRequested)discoveryStatus="unavailable";}
        finally{socket?.Dispose();}
    }
    public ValueTask DisposeAsync(){lock(closeGate)return new(closing??=Close());}
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);listener.Stop();
        await Task.WhenAll(loop,discoveryLoop,eventLoop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        encoders.Dispose();lifetime.Dispose();
    }
}
