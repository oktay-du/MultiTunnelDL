using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class MtaSender
{
    internal sealed record Source(string Id,string Name,long Bytes,string Hash,Stream Input);
    private sealed record Request(string Target,Dictionary<string,string> Headers);
    private const string WebSocketGuid="258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private static async Task<Request> ReadRequest(Stream input,CancellationToken token)
    {
        byte[] first=new byte[1];await input.ReadExactlyAsync(first,token).ConfigureAwait(false);
        string header=await AppGateway.ReadHeader(input,first[0],token).ConfigureAwait(false);
        string[] lines=header.Split("\r\n");
        string[] request=lines[0].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(request.Length!=3||request[0]!="GET"||request[2]!="HTTP/1.1"||request[1].Length>2048||
            !request[1].StartsWith('/')||request[1].Any(char.IsControl))
            throw new IOException(I18n.Diagnostic("Invalid MTA HTTPS request.", "2c4e3951a4e6"));
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in lines.Skip(1).Where(line=>line.Length!=0))
        {
            int colon=line.IndexOf(':');
            if(colon<1||!fields.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim()))
                throw new IOException(I18n.Diagnostic("Invalid MTA HTTPS header.", "c98499d67b9b"));
        }
        if(fields.ContainsKey("Transfer-Encoding")||fields.GetValueOrDefault("Content-Length","0")!="0")
            throw new IOException(I18n.Diagnostic("MTA expects GET without payload data.", "395ed2331014"));
        return new(request[1],fields);
    }
    private static async Task Reject(Stream stream,int code,CancellationToken token)
    {
        string reason=code==404?"Not Found":"Forbidden";
        await HuaweiShareWire.Write(stream,Encoding.ASCII.GetBytes("HTTP/1.1 "+code+" "+reason+"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"),token).ConfigureAwait(false);
    }
    private static async Task<WebSocket> Upgrade(Stream stream,Request request,CancellationToken token)
    {
        string key=request.Headers.GetValueOrDefault("Sec-WebSocket-Key","");
        if(!request.Headers.GetValueOrDefault("Upgrade","").Equals("websocket",StringComparison.OrdinalIgnoreCase)||
            !request.Headers.GetValueOrDefault("Connection","").Split(',').Any(value=>value.Trim().Equals("Upgrade",StringComparison.OrdinalIgnoreCase))||
            request.Headers.GetValueOrDefault("Sec-WebSocket-Version")!="13"||key.Length>64||Convert.FromBase64String(key).Length!=16)
            throw new IOException(I18n.Diagnostic("MTA counterpart does not open a valid WebSocket.", "e49993d84178"));
        string accept=Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key+WebSocketGuid)));
        await HuaweiShareWire.Write(stream,Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"+
            "Sec-WebSocket-Accept: "+accept+"\r\n\r\n"),token).ConfigureAwait(false);
        return WebSocket.CreateFromStream(stream,isServer:true,subProtocol:null,keepAliveInterval:TimeSpan.FromSeconds(15));
    }
    private static async Task Archive(Stream stream,IReadOnlyList<Source> files,Action<int,long> progress,CancellationToken token)
    {
        await HuaweiShareWire.Write(stream,"HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nConnection: close\r\n\r\n"u8.ToArray(),token).ConfigureAwait(false);
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,leaveOpen:true))
        {
            byte[] buffer=new byte[65536];
            for(int index=0;index<files.Count;index++)
            {
                var file=files[index];
                token.ThrowIfCancellationRequested();
                file.Input.Position=0;
                using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var entry=zip.CreateEntry(index.ToString(System.Globalization.CultureInfo.InvariantCulture)+"/"+file.Name,CompressionLevel.NoCompression);
                await using var destination=entry.Open();
                long written=0;
                while(written<file.Bytes)
                {
                    int length=(int)Math.Min(buffer.Length,file.Bytes-written);
                    await file.Input.ReadExactlyAsync(buffer.AsMemory(0,length),token).ConfigureAwait(false);
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(60));
                    await destination.WriteAsync(buffer.AsMemory(0,length),idle.Token).ConfigureAwait(false);
                    digest.AppendData(buffer,0,length);written+=length;progress(index,written);
                }
                if(file.Input.Length!=file.Bytes||!Convert.ToHexStringLower(digest.GetHashAndReset()).Equals(file.Hash,StringComparison.OrdinalIgnoreCase))
                    throw new IOException(I18n.Diagnostic("An MTA source file was changed during the send.", "aed5739a3bae"));
            }
        }
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static async Task Send(LocalLink link,IPAddress? peer,Socket listener,string name,IReadOnlyList<Source> files,string? text,
        Func<int,string,CancellationToken,Task> ready,Action<string> status,Action<int,long,bool> progress,CancellationToken owner,
        Func<CancellationToken,Task<IPAddress>>? selectPeer=null)
    {
        if(files.Count is <1 or >32)throw new FormatException(I18n.Diagnostic("Select MTA files.", "75b226e6d013"));
        using var certificate=MtaProtocol.Certificate(link.Address);
        string fingerprint=Convert.ToHexString(SHA256.HashData(certificate.RawData));
        int port=((IPEndPoint)listener.LocalEndPoint!).Port;
        string task=RandomNumberGenerator.GetInt32(100000,1000000).ToString();
        var announced=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var archiveDone=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int controlClaim=0,downloadClaim=0;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;
        var clients=new List<Task>();
        async Task Control(SslStream stream,Request request)
        {
            bool claimed=false;
            try
            {
                if(Interlocked.Exchange(ref controlClaim,1)!=0){await Reject(stream,403,token).ConfigureAwait(false);return;}
                claimed=true;
                using var ws=await Upgrade(stream,request,token).ConfigureAwait(false);
                await MtaProtocol.Send(ws,"action",0,MtaProtocol.Version,new{version=1,versions=new[]{1}},token).ConfigureAwait(false);
                var version=await MtaProtocol.Read(ws,token,30).ConfigureAwait(false);
                if(!version.Is("ack",MtaProtocol.Version)||version.Id!=0)throw new IOException(I18n.Diagnostic("MTA counterpart did not confirm the protocol.", "ab3b27654534"));
                string mime=files.Count==1?LocalSendProtocol.FileType(files[0].Name):"*/*";
                await MtaProtocol.Send(ws,"action",1,MtaProtocol.Request,MtaProtocol.TransferOffer(task,name,files[0].Name,files.Count,
                    files.Sum(file=>file.Bytes),mime,text),token).ConfigureAwait(false);
                announced.TrySetResult(true);
                status("awaiting-recipient");
                while(true)
                {
                    // File transfers may take much longer than the initial
                    // negotiation. The owning session still has a hard deadline.
                    var response=await MtaProtocol.Read(ws,token,14400).ConfigureAwait(false);
                    if(response.Is("ack",MtaProtocol.Request))continue;
                    if(!response.Is("action",MtaProtocol.Status)||MtaProtocol.TaskId(response.Payload)!=task)
                        throw new IOException(I18n.Diagnostic("The MTA counterpart has reported another transfer.", "3067f4836ab3"));
                    int result=HuaweiDiscovery.Number(response.Payload,"type");
                    await MtaProtocol.Ack(ws,response,null,token).ConfigureAwait(false);
                    if(result==1)
                    {
                        if(text==null)await archiveDone.Task.WaitAsync(TimeSpan.FromSeconds(30),token).ConfigureAwait(false);
                        for(int index=0;index<files.Count;index++)progress(index,files[index].Bytes,true);
                        completed.TrySetResult(true);
                        return;
                    }
                    if(result is 2 or 3)throw new IOException(result==3?I18n.Diagnostic("MTA recipients have refused.", "dde89d187b60"):I18n.Diagnostic("MTA receiver reports a transmission error.", "54ca2b9fd2cd"));
                }
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                if(claimed)completed.TrySetException(error);
            }
        }
        async Task Client(NetworkStream network)
        {
            using(network)
            using(var stream=new SslStream(network,false))
            {
                try
                {
                    using var opening=CancellationTokenSource.CreateLinkedTokenSource(token);opening.CancelAfter(TimeSpan.FromSeconds(20));
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate=certificate,ClientCertificateRequired=false,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                        CertificateRevocationCheckMode=X509RevocationMode.NoCheck,AllowTlsResume=false
                    },opening.Token).ConfigureAwait(false);
                    var request=await ReadRequest(stream,opening.Token).ConfigureAwait(false);
                    if(request.Target=="/websocket"){await Control(stream,request).ConfigureAwait(false);return;}
                    if(request.Target!="/download?taskId="+Uri.EscapeDataString(task)||text!=null)
                    {await Reject(stream,404,token).ConfigureAwait(false);return;}
                    await announced.Task.WaitAsync(TimeSpan.FromSeconds(5),token).ConfigureAwait(false);
                    if(Interlocked.Exchange(ref downloadClaim,1)!=0){await Reject(stream,403,token).ConfigureAwait(false);return;}
                    try
                    {
                        status("sending");
                        await Archive(stream,files,(index,bytes)=>progress(index,bytes,false),token).ConfigureAwait(false);
                        archiveDone.TrySetResult(true);
                    }
                    catch(Exception error)when(error is not OutOfMemoryException)
                    {archiveDone.TrySetException(error);completed.TrySetException(error);}
                }
                catch(Exception error)when(error is IOException or AuthenticationException or SocketException or FormatException or OperationCanceledException){}
            }
        }
        try
        {
            await ready(port,fingerprint,token).ConfigureAwait(false);
            IPAddress selected=peer??(selectPeer==null?throw new IOException(I18n.Diagnostic("The MTA receiver was not assigned.", "a15cba09f467")):await selectPeer(token).ConfigureAwait(false));
            selected=link.Peer(selected.ToString());status("listening");
            Task<NetworkStream>? pending=null;
            try
            {
                while(!completed.Task.IsCompleted)
                {
                    clients.RemoveAll(client=>client.IsCompleted);
                    pending=link.AcceptTcp(listener,selected,token);
                    Task next=await Task.WhenAny(pending,completed.Task).ConfigureAwait(false);
                    if(next==completed.Task)break;
                    var stream=await pending.ConfigureAwait(false);pending=null;
                    if(clients.Count>=4)stream.Dispose();else clients.Add(Client(stream));
                }
                await completed.Task.ConfigureAwait(false);
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                if(pending!=null)
                {
                    await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if(pending.IsCompletedSuccessfully)pending.Result.Dispose();
                }
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(archiveDone.Task.IsFaulted)_=archiveDone.Task.Exception;
        }
    }
}
