using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

// KCP message mode over one selected local UDP path. Implements ordered
// retransmission, selective acknowledgements, receive windows and fragmentation.
// Header format follows the MIT-licensed KCP protocol (ikcp).
internal sealed class KcpLocalLink:IAsyncDisposable
{
    private const int Header=24,Payload=1376,Window=256,MaximumMessage=256*1024;
    private const byte Push=81,Ack=82,AskWindow=83,TellWindow=84;
    private sealed record Segment(uint Sequence,byte Fragment,byte[] Data)
    {
        internal uint Timestamp;
        internal long Due;
        internal int Attempts,EarliestAck;
    }
    private readonly Socket socket;
    private readonly LocalLink link;
    private readonly uint conversation;
    private readonly CancellationTokenSource stop;
    private readonly Channel<byte[]> outgoing=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
    {SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
    private readonly Channel<byte[]> incoming=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64)
    {SingleReader=false,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
    private readonly Dictionary<uint,Segment> sent=[];
    private readonly Dictionary<uint,Segment> waiting=[];
    private readonly Queue<Segment> queued=new();
    private readonly List<byte[]> assembling=[];
    private readonly Task worker;
    private readonly SemaphoreSlim closeGate=new(1,1);
    private uint sendNext,receiveNext;
    private int pendingBytes,remoteWindow=Window,expectedFragments=-1;
    private long outstandingBytes;
    private long probeDue;
    private double rtt=200,variation=50;
    private bool disposed;
    private byte[]? completedMessage;

    private KcpLocalLink(LocalLink link,Socket socket,uint conversation,byte[]? first,CancellationToken token)
    {
        this.link=link;this.socket=socket;this.conversation=conversation;
        stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        worker=Task.Run(()=>Pump(first),CancellationToken.None);
    }
    internal int Port=>((IPEndPoint)socket.LocalEndPoint!).Port;

    internal static KcpLocalLink Connect(LocalLink link,IPAddress address,int port,uint conversation,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Local KCP connection");
        if(port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid KCP equipment port.", "efcffa99ff6d"));
        link.RequireAvailable();
        IPAddress peer=link.Peer(address.ToString());
        var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(link.Address,0));
            socket.Connect(new IPEndPoint(peer,port));
            return new(link,socket,conversation,null,token);
        }
        catch{socket.Dispose();throw;}
    }
    internal static Socket ListeningSocket(LocalLink link,int port=0)
    {
        OfflineTestGuard.RequireLive("Local reception of KCP");
        link.RequireAvailable();
        var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse=true;
            socket.Bind(new IPEndPoint(link.Address,port));
            return socket;
        }
        catch{socket.Dispose();throw;}
    }
    internal static async Task<KcpLocalLink> Accept(LocalLink link,Socket socket,IPAddress peer,uint conversation,CancellationToken owner,
        CancellationToken token)
    {
        byte[] buffer=new byte[65536];
        EndPoint any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        while(true)
        {
            var packet=await socket.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
            if(packet.RemoteEndPoint is not IPEndPoint endpoint||!link.IsPeer(endpoint.Address,peer)||
                packet.ReceivedBytes<Header||BinaryPrimitives.ReadUInt32LittleEndian(buffer)!=conversation)continue;
            link.RequireAvailable();
            socket.Connect(endpoint);
            return new(link,socket,conversation,buffer.AsSpan(0,packet.ReceivedBytes).ToArray(),owner);
        }
    }

    internal async Task Send(byte[] message,CancellationToken token)
    {
        if(message.Length is <1 or >MaximumMessage)throw new IOException(I18n.Diagnostic("KCP message is outside of the supported size.", "74da92755c45"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        Interlocked.Add(ref outstandingBytes,message.Length);
        try{await outgoing.Writer.WriteAsync(message.ToArray(),linked.Token).ConfigureAwait(false);}
        catch{Interlocked.Add(ref outstandingBytes,-message.Length);throw;}
    }
    internal async Task Flush(CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        while(Interlocked.Read(ref outstandingBytes)>0)
            await Task.Delay(20,deadline.Token).ConfigureAwait(false);
    }
    internal async Task<byte[]> Read(CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        return await incoming.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
    }
    private static int Difference(uint left,uint right)=>unchecked((int)(left-right));
    private static uint Now()=>unchecked((uint)Environment.TickCount64);
    private int AvailableWindow()=>Math.Max(0,Window-waiting.Count-(completedMessage!=null?Window:0));
    private int Timeout=>Math.Clamp((int)(rtt+4*variation),100,5000);

    private async Task Transmit(byte command,byte fragment,uint timestamp,uint sequence,byte[] body,CancellationToken token)
    {
        byte[] packet=new byte[Header+body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet,conversation);
        packet[4]=command;packet[5]=fragment;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6),(ushort)AvailableWindow());
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8),timestamp);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12),sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16),receiveNext);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(20),body.Length);
        body.CopyTo(packet,Header);
        if(await socket.SendAsync(packet.AsMemory(),SocketFlags.None,token).ConfigureAwait(false)!=packet.Length)
            throw new IOException(I18n.Diagnostic("KCP-UDP datagram was not fully handed over.", "e96d85bc2243"));
    }
    private void Queue(byte[] message)
    {
        int count=(message.Length+Payload-1)/Payload;
        if(count is <1 or >255)throw new IOException(I18n.Diagnostic("KCP message has too many fragments.", "6e1b9a66de3c"));
        for(int index=0;index<count;index++)
        {
            int offset=index*Payload;
            byte[] part=message.AsSpan(offset,Math.Min(Payload,message.Length-offset)).ToArray();
            queued.Enqueue(new(sendNext++,(byte)(count-index-1),part));
        }
        pendingBytes+=message.Length;
    }
    private async Task Input(byte[] packet,CancellationToken token)
    {
        int position=0;
        while(packet.Length-position>=Header)
        {
            uint conv=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(position));
            byte command=packet[position+4],fragment=packet[position+5];
            int window=BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(position+6));
            uint timestamp=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(position+8));
            uint sequence=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(position+12));
            uint una=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(position+16));
            int length=BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(position+20));
            position+=Header;
            if(conv!=conversation||length<0||length>packet.Length-position||command is not (Push or Ack or AskWindow or TellWindow))
                throw new IOException(I18n.Diagnostic("KCP datagram contains an invalid segment header.", "e5588fa8e7c4"));
            if(command!=Push&&length!=0)throw new IOException(I18n.Diagnostic("KCP control segment has useful data.", "7f773751eae3"));
            remoteWindow=window;
            if(Difference(una,sendNext)>0)throw new IOException(I18n.Diagnostic("KCP confirmation is outside the send window.", "9af0e4c94657"));
            foreach(var item in sent.Values.Where(item=>Difference(item.Sequence,una)<0).ToArray())
            {sent.Remove(item.Sequence);pendingBytes-=item.Data.Length;Interlocked.Add(ref outstandingBytes,-item.Data.Length);}
            if(command==Ack)
            {
                if(sent.Remove(sequence,out var acknowledged))
                {
                    pendingBytes-=acknowledged.Data.Length;
                    Interlocked.Add(ref outstandingBytes,-acknowledged.Data.Length);
                    int sample=Difference(Now(),timestamp);
                    if(sample is >0 and <60000)
                    {
                        variation=0.75*variation+0.25*Math.Abs(rtt-sample);
                        rtt=0.875*rtt+0.125*sample;
                    }
                    foreach(var earlier in sent.Values.Where(item=>Difference(item.Sequence,sequence)<0))earlier.EarliestAck++;
                }
            }
            else if(command==Push)
            {
                int ahead=Difference(sequence,receiveNext);
                if(length>Payload||length==0||fragment>=255)throw new IOException(I18n.Diagnostic("Invalid KCP data fragment.", "2c16ad4c2c2f"));
                if(ahead<Window)
                {
                    if(ahead<0||waiting.ContainsKey(sequence)||AvailableWindow()>0)
                    {
                        if(ahead>=0&&!waiting.ContainsKey(sequence))
                            waiting.Add(sequence,new(sequence,fragment,packet.AsSpan(position,length).ToArray()));
                        await Transmit(Ack,0,timestamp,sequence,[],token).ConfigureAwait(false);
                    }
                }
            }
            else if(command==AskWindow)await Transmit(TellWindow,0,0,0,[],token).ConfigureAwait(false);
            position+=length;
        }
        if(position!=packet.Length)throw new IOException(I18n.Diagnostic("KCP datagram ends with an incomplete segment.", "afa58e1546eb"));
    }
    private void Deliver()
    {
        if(completedMessage!=null)
        {
            if(!incoming.Writer.TryWrite(completedMessage))return;
            completedMessage=null;
        }
        while(waiting.Remove(receiveNext,out var segment))
        {
            receiveNext++;
            if(expectedFragments>=0&&segment.Fragment!=expectedFragments)
                throw new IOException(I18n.Diagnostic("KCP fragments have an unexpected order.", "93e6f326102c"));
            assembling.Add(segment.Data);
            if(assembling.Sum(item=>item.Length)>MaximumMessage)throw new IOException(I18n.Diagnostic("KCP message is too big.", "5758a2b47ae3"));
            expectedFragments=segment.Fragment-1;
            if(segment.Fragment!=0)continue;
            byte[] complete=new byte[assembling.Sum(item=>item.Length)];
            int offset=0;
            foreach(byte[] part in assembling){part.CopyTo(complete,offset);offset+=part.Length;}
            assembling.Clear();expectedFragments=-1;
            if(!incoming.Writer.TryWrite(complete)){completedMessage=complete;return;}
        }
    }

    private async Task Pump(byte[]? first)
    {
        var token=stop.Token;
        Task<int>? receive=null;
        Task? tick=null;
        byte[] buffer=new byte[65536];
        try
        {
            if(first!=null)await Input(first,token).ConfigureAwait(false);
            receive=socket.ReceiveAsync(buffer.AsMemory(),SocketFlags.None,token).AsTask();
            tick=Task.Delay(10,token);
            long lastCheck=Environment.TickCount64;
            while(!token.IsCancellationRequested)
            {
                long now=Environment.TickCount64;
                if(now-lastCheck>=1000){link.RequireAvailable();lastCheck=now;}
                bool wasBlocked=completedMessage!=null;
                Deliver();
                if(wasBlocked&&completedMessage==null)
                    await Transmit(TellWindow,0,0,0,[],token).ConfigureAwait(false);
                while(pendingBytes<MaximumMessage&&outgoing.Reader.TryRead(out var message))Queue(message);
                int permitted=Math.Min(Window,remoteWindow);
                while(sent.Count<permitted&&queued.TryDequeue(out var segment))sent.Add(segment.Sequence,segment);
                foreach(var item in sent.Values.ToArray())
                {
                    if(item.Attempts>0&&item.Due>now&&item.EarliestAck<2)continue;
                    if(item.Attempts>=20)throw new IOException(I18n.Diagnostic("KCP counterpart no longer confirms data.", "f5498ae6953d"));
                    item.Timestamp=Now();
                    item.Attempts++;
                    item.EarliestAck=0;
                    item.Due=now+Math.Min(5000,Timeout*Math.Max(1,item.Attempts/2));
                    await Transmit(Push,item.Fragment,item.Timestamp,item.Sequence,item.Data,token).ConfigureAwait(false);
                }
                if(remoteWindow==0&&now>=probeDue)
                {
                    probeDue=now+1000;
                    await Transmit(AskWindow,0,0,0,[],token).ConfigureAwait(false);
                }
                await Task.WhenAny(receive,tick).ConfigureAwait(false);
                if(receive.IsCompleted)
                {
                    int count=await receive.ConfigureAwait(false);
                    if(count>0)await Input(buffer.AsSpan(0,count).ToArray(),token).ConfigureAwait(false);
                    receive=socket.ReceiveAsync(buffer.AsMemory(),SocketFlags.None,token).AsTask();
                }
                if(tick.IsCompleted)tick=Task.Delay(10,token);
            }
            incoming.Writer.TryComplete();
        }
        catch(Exception error)when(error is not OutOfMemoryException){incoming.Writer.TryComplete(error);outgoing.Writer.TryComplete(error);}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(receive!=null)await ((Task)receive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(tick!=null)await tick.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            outgoing.Writer.TryComplete();
            socket.Dispose();
        }
    }
    public async ValueTask DisposeAsync()
    {
        await closeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if(disposed)return;
            disposed=true;
            await stop.CancelAsync().ConfigureAwait(false);
            await worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            stop.Dispose();
        }
        finally{closeGate.Release();}
    }
}
