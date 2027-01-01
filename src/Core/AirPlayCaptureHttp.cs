using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// A single selected receiver gets an opaque HLS URL. The live capture is
// served only from memory, on the confirmed IPv4 interface.
internal sealed class AirPlayCaptureHttp:IAsyncDisposable
{
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly AirPlayCapturePlaylist playlist;
    private readonly Func<bool> allowed;
    private readonly Socket listener;
    private readonly CancellationTokenSource stop;
    private readonly Task worker;
    private readonly string host,prefix;
    private long bytes,requests;
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal long Requests=>Interlocked.Read(ref requests);
    internal bool Active=>!stop.IsCancellationRequested&&!worker.IsCompleted;
    internal Uri Address{get;}
    internal AirPlayCaptureHttp(LocalLink link,IPAddress peer,AirPlayCapturePlaylist playlist,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Local AirPlay Screen Sharing");
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("The compatible HLS transmitter requires a private IPv4 connection.", "f811dbcc4486"));
        this.link=link;this.peer=link.Peer(peer.ToString());this.playlist=playlist;this.allowed=allowed;
        stop=CancellationTokenSource.CreateLinkedTokenSource(token);listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
        try
        {
            listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(link.Address,0));listener.Listen(6);
            host=link.Address+":"+((IPEndPoint)listener.LocalEndPoint!).Port.ToString(CultureInfo.InvariantCulture);
            prefix="/media/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+"/";
            Address=new("http://"+host+prefix+"live.m3u8");
            worker=Serve(stop.Token);
        }
        catch{listener.Dispose();stop.Dispose();throw;}
    }
    private async Task Serve(CancellationToken token)
    {
        var clients=new List<Task>();Task<Socket>? pending=null;
        try
        {
            while(!token.IsCancellationRequested&&allowed())
            {
                clients.RemoveAll(task=>task.IsCompletedSuccessfully);
                foreach(var task in clients.Where(task=>task.IsCompleted).ToArray())
                {clients.Remove(task);await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                if(clients.Count<6)pending??=listener.AcceptAsync(token).AsTask();
                var tick=Task.Delay(300,token);
                await Task.WhenAny(pending==null?clients.Append(tick):clients.Append(tick).Append(pending)).ConfigureAwait(false);
                if(pending?.IsCompleted==true)
                {
                    var socket=await pending.ConfigureAwait(false);pending=null;
                    if(allowed()&&socket.RemoteEndPoint is IPEndPoint remote&&link.IsPeer(remote.Address,peer)&&
                        socket.LocalEndPoint is IPEndPoint local&&local.Address.Equals(link.Address))
                        clients.Add(Send(socket,token));
                    else socket.Dispose();
                }
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            stop.Cancel();listener.Dispose();
            if(pending!=null)try{(await pending.ConfigureAwait(false)).Dispose();}
                catch(Exception error)when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private async Task Send(Socket socket,CancellationToken token)
    {
        using(socket)
        using(var stream=new NetworkStream(socket,false))
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(12));var ct=deadline.Token;
            try
            {
                byte[] first=new byte[1];await stream.ReadExactlyAsync(first,ct).ConfigureAwait(false);
                string header=await AppGateway.ReadHeader(stream,first[0],ct).ConfigureAwait(false);
                string[] lines=header.Split("\r\n",StringSplitOptions.None);
                string[] line=lines[0].Split(' ',StringSplitOptions.None);
                if(line.Length!=3||!line[1].StartsWith(prefix,StringComparison.Ordinal)||!allowed())return;
                string filename=line[1][prefix.Length..];
                string mime;byte[] data;bool segment=false;
                if(filename=="live.m3u8")
                {
                    mime="application/vnd.apple.mpegurl";data=playlist.Manifest();
                }
                else if(filename.StartsWith("seg-",StringComparison.Ordinal)&&filename.EndsWith(".ts",StringComparison.Ordinal)&&
                    long.TryParse(filename.AsSpan(4,filename.Length-7),NumberStyles.None,CultureInfo.InvariantCulture,out long number)&&
                    filename=="seg-"+number.ToString(CultureInfo.InvariantCulture)+".ts")
                {
                    mime="video/mp2t";data=playlist.Find(number)?.Data??[];segment=true;
                }
                else return;
                bool get=TorShareSession.AllowsRequest(header,host,prefix+filename,out bool head);
                if(!get&&!head||!allowed())return;
                if(data.Length==0)
                {
                    await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),ct).ConfigureAwait(false);
                    return;
                }
                int start=0,end=data.Length-1;string code="200 OK",range="";
                var rangeHeaders=lines.Skip(1).Where(value=>value.StartsWith("Range:",StringComparison.OrdinalIgnoreCase)).ToArray();
                if(segment&&rangeHeaders.Length!=0)
                {
                    if(rangeHeaders.Length!=1||!TryRange(rangeHeaders[0][6..].Trim(),data.Length,out start,out end))
                    {
                        string failure="HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */"+data.Length+
                            "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(failure),ct).ConfigureAwait(false);return;
                    }
                    code="206 Partial Content";range=$"Content-Range: bytes {start}-{end}/{data.Length}\r\n";
                }
                int length=end-start+1;
                string response="HTTP/1.1 "+code+"\r\nContent-Type: "+mime+"\r\nContent-Length: "+length+
                    "\r\nCache-Control: no-store\r\nConnection: close\r\nAccept-Ranges: "+(segment?"bytes":"none")+"\r\n"+range+"\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response),ct).ConfigureAwait(false);
                if(head)return;
                for(int offset=start;offset<=end&&allowed();)
                {
                    int count=Math.Min(65536,end-offset+1);
                    await stream.WriteAsync(data.AsMemory(offset,count),ct).ConfigureAwait(false);
                    offset+=count;Interlocked.Add(ref bytes,count);
                }
                if(segment&&allowed())Interlocked.Increment(ref requests);
            }
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException){}
        }
    }
    private static bool TryRange(string value,int length,out int start,out int end)
    {
        start=0;end=length-1;
        if(!RangeHeaderValue.TryParse(value,out var parsed)||parsed.Unit!="bytes"||parsed.Ranges.Count!=1)return false;
        var range=parsed.Ranges.Single();
        if(range.From is long from)
        {
            if(from<0||from>=length)return false;
            start=(int)from;
            if(range.To is long to){if(to<from)return false;end=(int)Math.Min(to,length-1);}
        }
        else if(range.To is long suffix&&suffix>0)start=(int)Math.Max(length-suffix,0);
        else return false;
        return start<=end;
    }
    public async ValueTask DisposeAsync()
    {stop.Cancel();listener.Dispose();await worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);stop.Dispose();}
}
