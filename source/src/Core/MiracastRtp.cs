using System.Diagnostics;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class MiracastRtp : IDisposable
{
    private readonly LocalLink link;
    private readonly IPAddress source;
    private readonly Socket socket;
    private readonly Socket? rtcp;
    private readonly bool compatiblePayload;
    private readonly Func<ReadOnlyMemory<byte>,CancellationToken,Task>? payloadConsumer;
    private readonly BroadcastSink output;
    private readonly Dictionary<ushort,byte[]> pending=new();
    private ushort next;
    private uint? ssrc;
    private int senderPort;
    private long packets,bytes,gaps,duplicates,invalid;
    private long gapSince;
    internal int Port=>((IPEndPoint)socket.LocalEndPoint!).Port;
    internal int RtcpPort=>rtcp==null?0:((IPEndPoint)rtcp.LocalEndPoint!).Port;
    internal long Packets=>Interlocked.Read(ref packets);
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal long Gaps=>Interlocked.Read(ref gaps);
    internal long Duplicates=>Interlocked.Read(ref duplicates);
    internal long Invalid=>Interlocked.Read(ref invalid);

    internal MiracastRtp(LocalLink link,IPAddress source,BroadcastSink output,bool adjacentRtcp=false,bool compatiblePayload=false,
        Func<ReadOnlyMemory<byte>,CancellationToken,Task>? payloadConsumer=null)
    {
        this.link=link;this.source=source;this.output=output;
        this.compatiblePayload=compatiblePayload;this.payloadConsumer=payloadConsumer;
        for(int attempt=0;;attempt++)
        {
            var video=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
            Socket? control=null;
            try
            {
                video.ReceiveBufferSize=2*1024*1024;
                video.Bind(new IPEndPoint(link.Address,0));
                if(adjacentRtcp)
                {
                    int videoPort=((IPEndPoint)video.LocalEndPoint!).Port;
                    if(videoPort==65535)throw new SocketException((int)SocketError.AddressAlreadyInUse);
                    control=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
                    control.Bind(new IPEndPoint(link.Address,videoPort+1));
                }
                socket=video;rtcp=control;break;
            }
            catch(SocketException)when(adjacentRtcp&&attempt<15){video.Dispose();control?.Dispose();}
            catch{video.Dispose();control?.Dispose();throw;}
        }
    }
    internal void SetSenderPort(int port)=>senderPort=port;
    internal async Task ReceiveControl(Func<bool> allowed,CancellationToken token)
    {
        if(rtcp==null)return;
        byte[] buffer=new byte[2048],reply=[0x80,201,0,1,0,0,0,0];
        RandomNumberGenerator.Fill(reply.AsSpan(4));
        EndPoint any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        long lastReply=0;
        while(!token.IsCancellationRequested)
        {
            var received=await rtcp.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
            if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Screen sharing has ended.", "905ebc88dbc4"));
            if(received.RemoteEndPoint is not IPEndPoint endpoint||!link.IsPeer(endpoint.Address,source))continue;
            int port=Volatile.Read(ref senderPort);
            if(port is >0 and <65535&&endpoint.Port!=port+1)continue;
            bool report=false;
            for(int offset=0;offset+4<=received.ReceivedBytes;)
            {
                if(buffer[offset]>>6!=2)break;
                int length=(1+BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(offset+2,2)))*4;
                if(length>received.ReceivedBytes-offset)break;
                if(buffer[offset+1]==200&&length>=28)report=true;
                offset+=length;
            }
            if(!report||Stopwatch.GetElapsedTime(lastReply)<TimeSpan.FromMilliseconds(250))continue;
            lastReply=Stopwatch.GetTimestamp();
            await rtcp.SendToAsync(reply.AsMemory(),SocketFlags.None,endpoint,token).ConfigureAwait(false);
        }
    }
    private void Gap(int count)
    {
        if(count<=0)return;
        Interlocked.Add(ref gaps,count);
        output.AddPacketGaps(count);
    }
    private static int Distance(ushort from,ushort to)=>(ushort)(to-from);
    private async Task Drain(CancellationToken token)
    {
        while(pending.Remove(next,out var data))
        {
            if(payloadConsumer==null){await output.Video.WriteAsync(data,token).ConfigureAwait(false);output.Ready(false);}
            else await payloadConsumer(data,token).ConfigureAwait(false);
            Interlocked.Increment(ref packets);Interlocked.Add(ref bytes,data.Length);
            next=unchecked((ushort)(next+1));
        }
        if(pending.Count==0)gapSince=0;
        else if(gapSince==0)gapSince=Stopwatch.GetTimestamp();
    }
    private async Task ReleaseGap(CancellationToken token)
    {
        if(pending.Count==0)return;
        var closest=pending.Keys.MinBy(sequence=>Distance(next,sequence));
        Gap(Distance(next,closest));next=closest;gapSince=0;
        await Drain(token).ConfigureAwait(false);
    }
    internal async Task Receive(Func<bool> allowed,CancellationToken token,Func<byte[],byte[]?>? decrypt=null)
    {
        long lastSignal=Stopwatch.GetTimestamp(),lastCheck=0;
        byte[] buffer=new byte[65536];EndPoint any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        while(!token.IsCancellationRequested)
        {
            if(Stopwatch.GetElapsedTime(lastCheck)>=TimeSpan.FromSeconds(1))
            {
                if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("Miracast device connection has been terminated.", "c47b4a056a7f"));
                lastCheck=Stopwatch.GetTimestamp();
            }
            if(Stopwatch.GetElapsedTime(lastSignal)>TimeSpan.FromSeconds(15))
                throw new IOException(I18n.Diagnostic("Miracast does not receive a video signal.", "c907e09be8cf"));
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);wait.CancelAfter(TimeSpan.FromMilliseconds(80));
            SocketReceiveFromResult received;
            try{received=await socket.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,any,wait.Token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(!token.IsCancellationRequested)
            {await ReleaseGap(token).ConfigureAwait(false);continue;}
            if(received.RemoteEndPoint is not IPEndPoint peer || !link.IsPeer(peer.Address,source) ||
                senderPort!=0 && peer.Port!=senderPort)continue;
            byte[]? packet=buffer.AsSpan(0,received.ReceivedBytes).ToArray();
            if(decrypt!=null)packet=decrypt(packet);
            if(packet==null || packet.Length<12 || !compatiblePayload&&(packet[1]&127)!=33)
            {Interlocked.Increment(ref invalid);continue;}
            ReadOnlyMemory<byte> payload;ushort sequence;uint identity;
            try{payload=RtspTuner.Payload(packet,out sequence,out identity);}
            catch(IOException){Interlocked.Increment(ref invalid);continue;}
            if(ssrc!=null && ssrc!=identity){Interlocked.Increment(ref invalid);continue;}
            if(ssrc==null){ssrc=identity;next=sequence;if(senderPort==0)senderPort=peer.Port;}
            lastSignal=Stopwatch.GetTimestamp();
            int distance=Distance(next,sequence);
            if(distance>=32768 || pending.ContainsKey(sequence))
            {Interlocked.Increment(ref duplicates);continue;}
            if(distance>64)
            {
                await ReleaseGap(token).ConfigureAwait(false);
                distance=Distance(next,sequence);
                if(distance>=32768){Interlocked.Increment(ref duplicates);continue;}
                if(distance>64){Gap(distance);pending.Clear();next=sequence;gapSince=0;}
            }
            pending.Add(sequence,payload.ToArray());
            await Drain(token).ConfigureAwait(false);
            if(gapSince!=0 && (pending.Count>=32 || Stopwatch.GetElapsedTime(gapSince)>=TimeSpan.FromMilliseconds(80)))
                await ReleaseGap(token).ConfigureAwait(false);
        }
    }
    public void Dispose(){socket.Dispose();rtcp?.Dispose();}
}
