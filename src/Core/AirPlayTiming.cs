using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

// RAOP/AirPlay NTP exchange on one selected local interface and one peer.
internal sealed class AirPlayTiming:IDisposable
{
    private readonly Socket socket;
    private readonly IPAddress peer;
    private readonly LocalLink? link;
    internal int Port=>((IPEndPoint)socket.LocalEndPoint!).Port;
    internal AirPlayTiming(IPAddress local,IPAddress peer)
    {
        OfflineTestGuard.RequireLive("AirPlay-Zeitkanal");
        if(!TunerConfig.PrivateAddress(local) || !TunerConfig.PrivateAddress(peer) || local.Equals(peer))
            throw new IOException(I18n.Diagnostic("No private AirPlay time channel available.", "499402d7d584"));
        this.peer=peer;
        socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
        try{socket.Bind(new IPEndPoint(local,0));}
        catch{socket.Dispose();throw;}
    }
    internal AirPlayTiming(LocalLink link,IPAddress peer)
    {
        OfflineTestGuard.RequireLive("AirPlay-Zeitkanal");
        this.link=link;this.peer=link.Peer(peer.ToString());
        socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        try{socket.Bind(new IPEndPoint(link.Address,0));}
        catch{socket.Dispose();throw;}
    }
    internal static void WriteTimestamp(Span<byte> destination,DateTimeOffset now)
    {
        long ticks=now.UtcTicks-new DateTimeOffset(1900,1,1,0,0,0,TimeSpan.Zero).Ticks;
        ulong seconds=(ulong)(ticks/TimeSpan.TicksPerSecond);
        ulong fraction=((ulong)(ticks%TimeSpan.TicksPerSecond)<<32)/(ulong)TimeSpan.TicksPerSecond;
        BinaryPrimitives.WriteUInt32BigEndian(destination,(uint)seconds);
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..],(uint)fraction);
    }
    internal async Task Run(CancellationToken token)
    {
        var buffer=new byte[64];var reply=new byte[32];
        long second=0;int count=0;
        try
        {
            while(!token.IsCancellationRequested)
            {
                var packet=await socket.ReceiveFromAsync(buffer,SocketFlags.None,new IPEndPoint(link?.IsIpv6==true?IPAddress.IPv6Any:IPAddress.Any,0),token).ConfigureAwait(false);
                var now=DateTimeOffset.UtcNow;
                if(packet.ReceivedBytes!=32 || packet.RemoteEndPoint is not IPEndPoint remote || !(link?.IsPeer(remote.Address,peer)??remote.Address.Equals(peer)) ||
                    (buffer[0]&0xC0)!=0x80 || (buffer[1]&0x7F)!=0x52)continue;
                long current=Environment.TickCount64/1000;
                if(second!=current){second=current;count=0;}
                if(++count>32)continue;
                Array.Clear(reply);reply[0]=buffer[0];reply[1]=0xD3;
                buffer.AsSpan(2,2).CopyTo(reply.AsSpan(2));buffer.AsSpan(24,8).CopyTo(reply.AsSpan(8));
                WriteTimestamp(reply.AsSpan(16),now);WriteTimestamp(reply.AsSpan(24),DateTimeOffset.UtcNow);
                await socket.SendToAsync(reply,SocketFlags.None,remote,token).ConfigureAwait(false);
            }
        }
        catch(Exception e)when(e is OperationCanceledException or ObjectDisposedException or SocketException){}
    }
    public void Dispose()=>socket.Dispose();
}
