using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record AirPlayClockStatus(string Protocol,string State,string? Timeline=null,long Samples=0,
    double? DelayMs=null,double? JitterMs=null,double? AgeMs=null);
internal sealed record AirPlayPtpAnchor(ulong Timeline,uint Rtp,long Nanoseconds);

// A private PTPv2 follower for one selected AirPlay sender. All timestamps
// are mapped to Stopwatch ticks inside MultiTunnelDL; Windows time and
// the system PTP service are never disciplined by this clock.
internal sealed class AirPlayPtpClock:IDisposable
{
    private sealed record Header(byte Type,byte Domain,ushort Flags,long Correction,ulong Clock,ushort Port,ushort Sequence);
    private sealed record Sync(Header Header,long Arrival);
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly Socket events,general;
    private readonly ulong ownId;
    private readonly Dictionary<(ulong Clock,ushort Port,byte Domain,ushort Sequence),Sync> pending=[];
    private readonly Dictionary<ulong,ulong> grandmasters=[];
    private readonly Queue<long> offsets=new();
    private ulong expected,sourceClock;
    private byte domain;
    private long? offset,delay;
    private long samples,last,spread,lastDelayRequest,t1MinusT2;
    private ushort delaySequence;
    private (ushort Sequence,long Sent,ulong Clock,byte Domain)? request;
    private bool disposed;
    internal AirPlayPtpClock(LocalLink link,IPAddress peer)
    {
        OfflineTestGuard.RequireLive("AirPlay-PTP-Zeitkanal");
        this.link=link;this.peer=link.Peer(peer.ToString());
        ownId=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8))|0x0200000000000000UL;
        events=Bind(319);
        try{general=Bind(320);}catch{events.Dispose();throw;}
    }
    private Socket Bind(int port)
    {
        var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        try{socket.ExclusiveAddressUse=true;socket.Bind(new IPEndPoint(link.Address,port));return socket;}
        catch{socket.Dispose();throw;}
    }
    internal static long Now=>(long)((Int128)Stopwatch.GetTimestamp()*1000000000/Stopwatch.Frequency);
    private static Header? Parse(ReadOnlySpan<byte> data)
    {
        if(data.Length<34||(data[1]&15)!=2||BinaryPrimitives.ReadUInt16BigEndian(data[2..])!=data.Length)return null;
        long correction=BinaryPrimitives.ReadInt64BigEndian(data[8..])/65536;
        if(Math.Abs(correction)>1000000000)return null;
        return new((byte)(data[0]&15),data[4],BinaryPrimitives.ReadUInt16BigEndian(data[6..]),correction,
            BinaryPrimitives.ReadUInt64BigEndian(data[20..]),BinaryPrimitives.ReadUInt16BigEndian(data[28..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[30..]));
    }
    private static long? Timestamp(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<10)return null;
        ulong seconds=((ulong)BinaryPrimitives.ReadUInt16BigEndian(bytes)<<32)|BinaryPrimitives.ReadUInt32BigEndian(bytes[2..]);
        uint nanos=BinaryPrimitives.ReadUInt32BigEndian(bytes[6..]);
        if(nanos>=1000000000||seconds>(ulong)long.MaxValue/1000000000)return null;
        ulong value=seconds*1000000000+nanos;return value<=long.MaxValue?(long)value:null;
    }
    private bool Matches(Header header)=>
        header.Clock!=0&&header.Clock!=ownId&&(expected==0||header.Clock==expected||grandmasters.GetValueOrDefault(header.Clock)==expected);
    internal void Expect(ulong timeline)
    {
        if(timeline==0)throw new FormatException(I18n.Diagnostic("AirPlay PTP timeline identifier missing.", "abf1b471136f"));
        lock(gate)
        {
            if(expected==timeline)return;
            expected=timeline;
            if(sourceClock!=timeline&&grandmasters.GetValueOrDefault(sourceClock)!=timeline)Reset();
        }
    }
    private void Reset()
    {offset=null;delay=null;offsets.Clear();pending.Clear();request=null;samples=0;last=0;spread=0;sourceClock=0;}
    private void Observe(Header header,long remote,long arrival,long correction)
    {
        if(!Matches(header))return;
        if(sourceClock!=0&&(sourceClock!=header.Clock||domain!=header.Domain))
        {
            if(last!=0&&arrival-last<5000000000)return;
            Reset();
        }
        sourceClock=header.Clock;domain=header.Domain;
        long estimate=checked(remote+correction-arrival);
        if(offset is long old&&Int128.Abs((Int128)estimate-old)>500000000)
        {
            // A grandmaster discontinuity requires fresh samples.
            Reset();sourceClock=header.Clock;domain=header.Domain;
        }
        offsets.Enqueue(estimate);while(offsets.Count>32)offsets.Dequeue();
        var ranked=offsets.OrderDescending().ToArray();
        long best=ranked[Math.Min(2,ranked.Length-1)]+(delay??0);
        offset=offset==null?best:offset.Value+(best-offset.Value)/4;
        t1MinusT2=estimate;
        spread=ranked[0]-ranked[^1];samples++;last=arrival;
    }
    private void Receive(ReadOnlySpan<byte> data,int port,long now)
    {
        var header=Parse(data);if(header==null)return;
        lock(gate)
        {
            if(header.Type==11&&port==320&&data.Length>=64)
            {
                ulong grandmaster=BinaryPrimitives.ReadUInt64BigEndian(data[53..]);
                if(header.Clock!=0&&grandmaster!=0)
                {
                    if(grandmasters.Count>=16&&!grandmasters.ContainsKey(header.Clock))return;
                    grandmasters[header.Clock]=grandmaster;
                }
                return;
            }
            if(!Matches(header))return;
            var key=(header.Clock,header.Port,header.Domain,header.Sequence);
            if(header.Type==0&&port==319)
            {
                if((header.Flags&0x0200)!=0)
                {
                    foreach(var old in pending.Where(item=>now-item.Value.Arrival>3000000000).Select(item=>item.Key).ToArray())pending.Remove(old);
                    if(pending.Count<64)pending[key]=new(header,now);
                }
                else if(Timestamp(data[34..]) is long remote)Observe(header,remote,now,header.Correction);
            }
            else if(header.Type==8&&port==320&&pending.Remove(key,out var sync)&&Timestamp(data[34..]) is long remote)
                Observe(header,remote,sync.Arrival,header.Correction+sync.Header.Correction);
            else if(header.Type==9&&port==320&&data.Length>=54&&request is {} sent&&sent.Sequence==header.Sequence&&
                header.Clock==sent.Clock&&header.Domain==sent.Domain&&BinaryPrimitives.ReadUInt64BigEndian(data[44..])==ownId&&
                BinaryPrimitives.ReadUInt16BigEndian(data[52..])==1&&Timestamp(data[34..]) is long received)
            {
                request=null;
                if(now-sent.Sent>5000000000)return;
                Int128 t4MinusT3=(Int128)received-header.Correction-sent.Sent;
                Int128 path=(t4MinusT3-t1MinusT2)/2;
                if(path<0||path>100000000)return;
                delay=(long)path;
                long refined=(long)((t4MinusT3+t1MinusT2)/2);
                offset=offset==null?refined:offset.Value+(refined-offset.Value)/4;
            }
        }
    }
    private async Task ReceiveLoop(Socket socket,int port,CancellationToken token)
    {
        byte[] buffer=new byte[2048];
        IPEndPoint any=new(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        while(!token.IsCancellationRequested)
        {
            var incoming=await socket.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
            long now=Now;
            if(incoming.RemoteEndPoint is not IPEndPoint remote||remote.Port!=port||!link.IsPeer(remote.Address,peer))continue;
            try{Receive(buffer.AsSpan(0,incoming.ReceivedBytes),port,now);}catch(OverflowException){}
        }
    }
    private async Task DelayProbe(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            await Task.Delay(2000,token).ConfigureAwait(false);link.RequireAvailable();
            byte[]? packet=null;
            lock(gate)
            {
                long now=Now;
                if(sourceClock==0||samples<2||now-last>5000000000||now-lastDelayRequest<2000000000)continue;
                packet=new byte[44];packet[0]=1;packet[1]=2;BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),44);
                packet[4]=domain;BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6),0x0400);
                BinaryPrimitives.WriteUInt64BigEndian(packet.AsSpan(20),ownId);BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(28),1);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(30),++delaySequence);packet[32]=1;packet[33]=0x7f;
                lastDelayRequest=now;request=(delaySequence,now,sourceClock,domain);
            }
            await events.SendToAsync(packet,SocketFlags.None,new IPEndPoint(peer,319),token).ConfigureAwait(false);
        }
    }
    internal async Task Run(CancellationToken token)
    {
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task eventTask=ReceiveLoop(events,319,owner.Token),generalTask=ReceiveLoop(general,320,owner.Token),probe=DelayProbe(owner.Token);
        try{await (await Task.WhenAny(eventTask,generalTask,probe).ConfigureAwait(false)).ConfigureAwait(false);}
        catch(Exception error)when(error is OperationCanceledException or ObjectDisposedException or SocketException or IOException){}
        finally{await owner.CancelAsync().ConfigureAwait(false);await Task.WhenAll(eventTask,generalTask,probe).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
    }
    internal bool LocalTime(ulong timeline,long network,out long local)
    {
        lock(gate)
        {
            if(offset==null||samples<3||Now-last>10000000000||timeline==0||
                sourceClock!=timeline&&grandmasters.GetValueOrDefault(sourceClock)!=timeline){local=0;return false;}
            local=checked(network-offset.Value);return true;
        }
    }
    internal AirPlayClockStatus Status()
    {
        lock(gate)
        {
            double? age=last==0?null:(Now-last)/1000000d;
            return new("PTP",samples>=3&&age<10000?"synchronized":"waiting",
                expected==0?null:expected.ToString("X16"),samples,delay/1000000d,offsets.Count>1?spread/1000000d:null,age);
        }
    }
    public void Dispose(){if(disposed)return;disposed=true;events.Dispose();general.Dispose();}
}

internal sealed class AirPlayPtpPacer(AirPlayPtpClock clock,int rate)
{
    private readonly object gate=new();
    private AirPlayPtpAnchor? anchor;
    internal void Anchor(AirPlayPtpAnchor value){clock.Expect(value.Timeline);lock(gate)anchor=value;}
    internal void Reset(){lock(gate)anchor=null;}
    internal bool Delay(uint timestamp,out double milliseconds)
    {
        AirPlayPtpAnchor? current;lock(gate)current=anchor;
        if(current==null){milliseconds=0;return false;}
        long network=checked(current.Nanoseconds+(long)((Int128)unchecked((int)(timestamp-current.Rtp))*1000000000/rate));
        if(!clock.LocalTime(current.Timeline,network,out long local)){milliseconds=0;return false;}
        // Lead time for the internal decoder and the local audio device.
        milliseconds=(local-AirPlayPtpClock.Now)/1000000d-150;return true;
    }
}
