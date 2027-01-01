using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal static class MulticastTuner
{
    internal static async Task Receive(TunerTarget target,Func<ReadOnlyMemory<byte>,ValueTask> write,Action ready,
        Action<int> gaps,Action ensureAllowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Home network multicast");
        if(!target.Multicast || target.LocalInterface==null || target.Sender==null)
            throw new FormatException(I18n.Diagnostic("An explicitly selected multicast connection is required.", "e67f48a0fd6e"));
        ensureAllowed();
        int interfaceIndex=InterfaceIndex(target.LocalInterface);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp)
        {
            ExclusiveAddressUse=true,ReceiveBufferSize=1024*1024
        };
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(new IPEndPoint(IPAddress.Any,target.Endpoint.Port));
        var membership=new MulticastOption(target.Endpoint.Address,target.LocalInterface);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,membership);
        using var active=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=active.Token;
        byte[] buffer=new byte[65536];
        EndPoint any=new IPEndPoint(IPAddress.Any,0);
        Task<SocketReceiveMessageFromResult> Read()=>socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,ct).AsTask();
        var received=Read();
        var tick=Task.Delay(100,ct);
        var pending=new Dictionary<ushort,ReadOnlyMemory<byte>>();
        ushort? expected=null;
        uint? ssrc=null;
        int? senderPort=null;
        bool started=false;
        var continuity=new TsContinuity();
        long lastSignal=Environment.TickCount64,firstGap=0,nextCheck=lastSignal+2000;
        async ValueTask Publish(ReadOnlyMemory<byte> data)
        {
            if(!started){started=true;ready();}
            await write(data).ConfigureAwait(false);
        }
        async Task Drain(bool force)
        {
            if(expected==null || pending.Count==0)return;
            if(!pending.ContainsKey(expected.Value))
            {
                if(!force)return;
                ushort nearest=pending.Keys.MinBy(key=>(ushort)(key-expected.Value));
                gaps((ushort)(nearest-expected.Value));
                expected=nearest;
            }
            while(pending.Remove(expected.Value,out var data))
            {
                await Publish(data).ConfigureAwait(false);
                expected=(ushort)(expected.Value+1);
            }
            firstGap=pending.Count==0?0:Environment.TickCount64;
        }
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                long now=Environment.TickCount64;
                if(now-lastSignal>15000)throw new IOException(I18n.Diagnostic("No valid signal from the selected multicast transmitter.", "88fbdcfa8366"));
                if(now>=nextCheck)
                {
                    ensureAllowed();
                    if(InterfaceIndex(target.LocalInterface)!=interfaceIndex)
                        throw new IOException(I18n.Diagnostic("The explicitly selected home network adapter has been changed.", "86fda3e1d68f"));
                    nextCheck=now+2000;
                }
                await Task.WhenAny(received,tick).ConfigureAwait(false);
                if(received.IsCompleted)
                {
                    var packet=await received.ConfigureAwait(false);
                    if(packet.RemoteEndPoint is IPEndPoint remote && remote.Address.Equals(target.Sender) &&
                        packet.PacketInformation.Interface==interfaceIndex &&
                        Equals(packet.PacketInformation.Address,target.Endpoint.Address) &&
                        (packet.SocketFlags&SocketFlags.Truncated)==0 && (senderPort==null || senderPort==remote.Port))
                    {
                        var data=buffer.AsMemory(0,packet.ReceivedBytes);
                        if(target.Address.Scheme=="rtp")
                        {
                            if(TryRtp(data,out var payload,out var sequence,out var stream) && (ssrc==null || ssrc==stream))
                            {
                                senderPort=remote.Port;ssrc=stream;expected??=sequence;
                                lastSignal=Environment.TickCount64;
                                if((ushort)(sequence-expected.Value)<32768)
                                {
                                    pending.TryAdd(sequence,payload);
                                    if(firstGap==0)firstGap=lastSignal;
                                    if(pending.ContainsKey(expected.Value))await Drain(false).ConfigureAwait(false);
                                }
                            }
                        }
                        else if(continuity.TryRead(data.Span,out int lost))
                        {
                            senderPort=remote.Port;lastSignal=Environment.TickCount64;
                            if(lost>0)gaps(lost);
                            await Publish(data).ConfigureAwait(false);
                        }
                    }
                    received=Read();
                }
                if(tick.IsCompleted)tick=Task.Delay(100,ct);
                if(pending.Count>=32 || firstGap!=0 && Environment.TickCount64-firstGap>=100)
                    await Drain(true).ConfigureAwait(false);
            }
        }
        finally
        {
            active.Cancel();
            try{await Task.WhenAll(received,tick).ConfigureAwait(false);}
            catch(Exception e) when(e is OperationCanceledException or SocketException or ObjectDisposedException){}
            try{socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.DropMembership,membership);}
            catch(SocketException){}
        }
    }
    private static bool TryRtp(ReadOnlyMemory<byte> data,out ReadOnlyMemory<byte> payload,out ushort sequence,out uint ssrc)
    {
        try{payload=RtspTuner.Payload(data.ToArray(),out sequence,out ssrc);return true;}
        catch(IOException){payload=default;sequence=0;ssrc=0;return false;}
    }
    internal static int InterfaceIndex(IPAddress address)
    {
        var indices=new List<int>();
        OfflineTestGuard.RequireLive();
        foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(adapter.OperationalStatus!=OperationalStatus.Up || !adapter.SupportsMulticast)continue;
            var properties=adapter.GetIPProperties();
            if(properties.UnicastAddresses.Any(u=>u.Address.Equals(address)) && properties.GetIPv4Properties() is {} ipv4)
                indices.Add(ipv4.Index);
        }
        if(indices.Count!=1 || indices[0]<=0)
            throw new IOException(I18n.Diagnostic("The stored local IPv4 address does not belong to a unique active multicast adapter.", "79e8d911eaa5"));
        return indices[0];
    }
    internal sealed class TsContinuity
    {
        private readonly int[] last=Enumerable.Repeat(-1,8192).ToArray();
        internal bool TryRead(ReadOnlySpan<byte> data,out int lost)
        {
            lost=0;
            if(data.Length==0 || data.Length%188!=0)return false;
            for(int i=0;i<data.Length;i+=188)if(data[i]!=0x47)return false;
            for(int i=0;i<data.Length;i+=188)
            {
                var packet=data.Slice(i,188);
                int pid=((packet[1]&31)<<8)|packet[2],mode=(packet[3]>>4)&3,counter=packet[3]&15;
                if(pid==8191)continue;
                if((packet[1]&128)!=0){lost++;last[pid]=-1;continue;}
                if(mode==0){lost++;last[pid]=-1;continue;}
                bool discontinuity=(mode is 2 or 3) && packet[4]>0 && (packet[5]&128)!=0;
                if(discontinuity)last[pid]=-1;
                if(mode==2)continue;
                if(last[pid]>=0 && counter!=last[pid])
                    lost+=(counter-last[pid]-1+16)%16;
                last[pid]=counter;
            }
            return true;
        }
    }
}
