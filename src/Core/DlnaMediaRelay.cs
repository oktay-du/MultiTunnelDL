using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// A short-lived, single-file receiver session. The selected device is the
// only peer allowed to read the file, and the listener never binds all interfaces.
internal interface ITheaterRelay : IAsyncDisposable
{
    Uri Address{get;}
    string Revision{get;}
    DateTimeOffset Until{get;}
    bool Active{get;}
}

internal sealed class DlnaMediaRelay : ITheaterRelay
{
    private readonly TcpListener listener=null!;
    private readonly FileStream file;
    private readonly IPAddress receiver;
    private readonly string path,host,mime,tag;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource lifetime;
    private readonly Task serving;
    private readonly object closeGate=new();
    private Task? closing;
    public Uri Address{get;}
    public string Revision{get;}=Guid.NewGuid().ToString("N");
    public DateTimeOffset Until{get;}
    public bool Active=>!serving.IsCompleted && !lifetime.IsCancellationRequested;
    internal DlnaMediaRelay(string input,long bytes,long modified,IPAddress adapter,IPAddress target,string mime,
        Func<bool> allowed,CancellationToken token,bool deleteOnClose=false)
    {
        OfflineTestGuard.RequireLive("DLNA media transfer");
        if(!TunerConfig.PrivateAddress(adapter) || !TunerConfig.PrivateAddress(target) || adapter.Equals(target))
            throw new FormatException(I18n.Diagnostic("Choose a private adapter IP and your own private DLNA destination.", "c7f49a0635dd"));
        this.allowed=allowed;receiver=target;this.mime=mime;
        string verified=LocalShareFiles.ValidatePath(input);
        if(File.GetLastWriteTimeUtc(verified).Ticks!=modified)
            throw new IOException(I18n.Diagnostic("The media file has been changed.", "8b14f8c4c6a4"));
        file=deleteOnClose?
            new FileStream(verified,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,
                FileOptions.Asynchronous|FileOptions.RandomAccess|FileOptions.DeleteOnClose):
            LocalShareFiles.Open(verified,true);
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            if(file.Length!=bytes || bytes<=0 || !deleteOnClose && File.GetLastWriteTimeUtc(file.Name).Ticks!=modified || !allowed())
                throw new IOException(I18n.Diagnostic("The local media file or device sharing has been changed.", "74e53f34da0e"));
            OfflineTestGuard.RequireLive();
            listener=new TcpListener(adapter,0);
            listener.Server.ExclusiveAddressUse=true;
            listener.Start(4);
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            host=adapter+":"+port;
            path="/media/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+Path.GetExtension(file.Name).ToLowerInvariant();
            tag="\""+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))+"\"";
            Address=new Uri("http://"+host+path);
            Until=DateTimeOffset.UtcNow.AddHours(4);
            lifetime.CancelAfter(TimeSpan.FromHours(4));
            serving=Serve(lifetime.Token);
        }
        catch
        {
            listener?.Stop();file.Dispose();lifetime.Dispose();throw;
        }
    }

    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException){return false;}
    }
    private async Task Serve(CancellationToken token)
    {
        var clients=new List<Task>();
        Task<TcpClient>? accept=null;
        var tick=Task.Delay(1000,token);
        try
        {
            while(Permitted())
            {
                foreach(var finished in clients.Where(c=>c.IsCompleted).ToArray())
                {
                    clients.Remove(finished);
                    await finished.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
                if(clients.Count<4)accept??=listener.AcceptTcpClientAsync(token).AsTask();
                var pending=clients.Append(tick);
                if(accept!=null)pending=pending.Append(accept);
                await Task.WhenAny(pending).ConfigureAwait(false);
                if(tick.IsCompleted)tick=Task.Delay(1000,token);
                if(accept?.IsCompleted==true)
                {
                    var client=await accept.ConfigureAwait(false);
                    accept=null;
                    if(Permitted() && client.Client.RemoteEndPoint is IPEndPoint endpoint && endpoint.Address.Equals(receiver))
                        clients.Add(Send(client,token));
                    else client.Dispose();
                }
            }
        }
        catch(Exception e) when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            listener.Stop();
            if(accept!=null)
            {
                try{(await accept.ConfigureAwait(false)).Dispose();}
                catch(Exception e) when(e is SocketException or OperationCanceledException or ObjectDisposedException){}
            }
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            file.Dispose();
        }
    }
    private async Task Send(TcpClient client,CancellationToken token)
    {
        using(client)
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                using var stream=client.GetStream();
                byte[] first=new byte[1];
                await stream.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                string header=await AppGateway.ReadHeader(stream,first[0],idle.Token).ConfigureAwait(false);
                bool get=TorShareSession.AllowsRequest(header,host,path,out bool head);
                if((!get && !head) || !Permitted())return;
                var bytes=TorShareSession.SelectBytes(header,file.Length,tag,head);
                string status=bytes.Unsatisfiable?"416 Range Not Satisfiable":bytes.Partial?"206 Partial Content":"200 OK";
                string range=bytes.Unsatisfiable?FormattableString.Invariant($"Content-Range: bytes */{file.Length}\r\n"):
                    bytes.Partial?FormattableString.Invariant($"Content-Range: bytes {bytes.Offset}-{bytes.Offset+bytes.Length-1}/{file.Length}\r\n"):"";
                string response=FormattableString.Invariant($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Type: {mime}\r\nContent-Length: {bytes.Length}\r\nAccept-Ranges: bytes\r\nETag: {tag}\r\n{range}Cache-Control: no-store\r\ntransferMode.dlna.org: Streaming\r\n\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response),idle.Token).ConfigureAwait(false);
                if(!get || bytes.Unsatisfiable)return;
                byte[] buffer=new byte[65536];
                long sent=0;
                while(sent<bytes.Length && Permitted())
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(25));
                    int count=await RandomAccess.ReadAsync(file.SafeFileHandle,buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes.Length-sent)),
                        bytes.Offset+sent,idle.Token).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException();
                    if(!Permitted())return;
                    await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
                    sent+=count;
                }
            }
            catch(Exception e) when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException){}
        }
    }
    public ValueTask DisposeAsync()
    {
        lock(closeGate)return new(closing??=Close());
    }
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        listener.Stop();
        await serving.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
