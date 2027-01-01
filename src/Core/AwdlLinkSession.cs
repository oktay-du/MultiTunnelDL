using System.Net;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record NativeAwdlPeer(string Name,string Address,string Mac,int Channel,int Version,
    bool Synchronized=false,long JitterMicroseconds=0);
public sealed record NativeAwdlStatus(string State="stopped",string? Id=null,string? Adapter=null,string? Address=null,
    int Channel=0,NativeAwdlPeer[]? Peers=null,long Received=0,long Sent=0,long Dropped=0,string? Issue=null,
    string? Master=null,string? Sync=null,int Window=0,long JitterMicroseconds=0,long ActionFrames=0,long ChannelChanges=0,
    long Aggregates=0,int WaitingConnections=0,long RecoveredConnections=0,long ExpiredConnections=0);

// One scheduler owns election, channel changes and frame transmission.
// The radio and IP reader never modify the network clock or transmit queues.
internal sealed class AwdlLinkSession(IAwdlRadio radio,NativeAwdlTun tun,AwdlMac self,string name,byte[] socialChannels,
    Func<bool> allowed,Action<NativeAwdlStatus> update,string country="XX")
{
    private const long PeerLifetime=6_000_000,PacketLifetime=2_000_000;
    private const uint LocalMetric=60;
    private const long TuneGuard=4_000,SendGuard=4_000;
    private sealed class Peer(AwdlAdvertisement ad,long received)
    {
        internal AwdlAdvertisement Advertisement=ad;
        internal long LastSeen=received,LastTiming=received;
        internal long LastSend;
        internal bool Identified;
        internal readonly AwdlPeerClock Clock=new();
        internal readonly Dictionary<ushort,long> Recent=new(),Actions=new();
        internal bool Duplicate(Dictionary<ushort,long> recent,ushort sequence,long now)
        {
            if(recent.TryGetValue(sequence,out long previous)&&now-previous<500_000)return true;
            if(recent.Count>=64)recent.Remove(recent.MinBy(item=>item.Value).Key);
            recent[sequence]=now;return false;
        }
        internal int Channel(long now)=>Advertisement.Timing.Channels[Clock.At(now).Slot];
        internal bool Ready(long now)=>Identified&&Clock.Ready&&now-LastTiming<PeerLifetime;
    }
    private sealed record Outgoing(AwdlMac Target,byte[] Data,long Created);
    private sealed record IncomingSyn(AwdlData Data,long Captured);
    private readonly Dictionary<AwdlMac,Peer> peers=new();
    private readonly List<Outgoing> pending=new();
    private readonly List<IncomingSyn> waitingSyn=[];
    private readonly Channel<AwdlRadioSample> radioFrames=Channel.CreateBounded<AwdlRadioSample>(
        new BoundedChannelOptions(512){SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
    private readonly Channel<byte[]> ipPackets=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256)
        {FullMode=BoundedChannelFullMode.Wait,SingleReader=true,SingleWriter=true,AllowSynchronousContinuations=false});
    private readonly AwdlWindowClock clock=new(AwdlTime.Now());
    private long lastElection,lastAction,lastStatus,nextSend,lastTune,lastAlignment,lastMulticast;
    private ushort sequence;
    private int actionCount;
    private long sent,received,dropped,actions,tunes,aggregates,recoveredConnections,expiredConnections;
    private byte[] schedule=(byte[])socialChannels.Clone();
    private AwdlElection election=new(self,self,0,0,LocalMetric,LocalMetric,0);
    private static long Now()=>AwdlTime.Now();

    internal async Task Run(CancellationToken cancellation)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        using var timer=AwdlSchedulerTimer.Create();
        var receive=RadioInput(stop.Token);var ip=Task.Run(()=>IpInput(stop.Token),CancellationToken.None);
        try
        {
            long started=Now();clock.Reset(started,0);schedule=DefaultSchedule();
            long readyDeadline=started+8_000_000;
            bool ready=false;long nextReadyCheck=0;
            while(!stop.IsCancellationRequested&&allowed())
            {
                if(receive.IsCompleted){await receive.ConfigureAwait(false);throw new IOException(I18n.Diagnostic("The AWDL radio service was separated.", "1fdac07e9888"));}
                if(ip.IsCompleted){await ip.ConfigureAwait(false);throw new IOException(I18n.Diagnostic("The AWDL-IP adapter has been disconnected.", "cd74b5910c91"));}
                long now=Now();
                for(int i=0;i<128&&radioFrames.Reader.TryRead(out var sample);i++)Receive(sample,Now());
                int expired=waitingSyn.RemoveAll(item=>now-item.Captured>PacketLifetime);
                expiredConnections+=expired;Interlocked.Add(ref dropped,expired);
                for(int i=0;i<128&&ipPackets.Reader.TryRead(out var packet);i++)Enqueue(packet,now);
                if(!ready&&now>=nextReadyCheck)
                {
                    var link=tun.Link();
                    if(link!=null&&link.Multicast)ready=true;
                    else if(now>=readyDeadline)throw new IOException(I18n.Diagnostic("The AWDL adapter does not provide an IPv6 multicast interface.", "318cde8425a2"));
                    nextReadyCheck=now+125_000;
                }
                if(now-lastElection>=100_000){Elect(now);lastElection=now;}
                var window=clock.At(now);
                int channel=schedule[window.Slot];
                if(channel!=radio.Channel)
                {
                    await radio.Tune((byte)channel,stop.Token).ConfigureAwait(false);
                    lastTune=Now();nextSend=lastTune+TuneGuard;tunes++;
                }
                now=Now();window=clock.At(now);
                long remaining=window.Remaining(now);
                if(schedule[window.Slot]==radio.Channel&&now>=nextSend&&now-lastTune>=TuneGuard&&
                    now-window.Start>=TuneGuard&&remaining>=SendGuard+2_000)
                {
                    if(now-lastAction>=50_000)
                    {
                        var timing=clock.Timing(now,schedule);
                        var frame=AwdlFrames.ActionFrame(self,sequence++,timing,election,name,radio.Channel,socialChannels,
                            actionCount++%4==0,now,country);
                        await radio.Transmit(frame,stop.Token).ConfigureAwait(false);
                        lastAction=Now();nextSend=lastAction+AirTime(frame.Length);actions++;
                    }
                    else if(ready)
                    {
                        int index=SelectPacket(now,window,channel);
                        if(index>=0)
                        {
                            var item=pending[index];
                            var frame=AwdlFrames.DataFrame(self,item.Target,sequence++,item.Data);
                            if(remaining>=AirTime(frame.Length)+SendGuard)
                            {
                                pending.RemoveAt(index);
                                await radio.Transmit(frame,stop.Token).ConfigureAwait(false);
                                sent+=item.Data.Length;nextSend=Now()+AirTime(frame.Length);
                                if(item.Target.Multicast)lastMulticast=now;
                                else if(peers.TryGetValue(item.Target,out var peer))peer.LastSend=now;
                            }
                        }
                    }
                }
                if(now-lastStatus>=750_000)
                {
                    if(ready&&tun.Link() is not {Multicast:true})throw new IOException(I18n.Diagnostic("The AWDL-IP adapter has been changed.", "0473b66cb03b"));
                    Update(ready?"ready":"starting");lastStatus=now;
                }
                if(timer==null||!timer.WaitUntil(2_000,stop.Token))
                    await Task.Delay(2,stop.Token).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(receive,ip).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private async Task RadioInput(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            var sample=await radio.Receive(token).ConfigureAwait(false);
            if(!radioFrames.Writer.TryWrite(sample))Interlocked.Increment(ref dropped);
        }
    }
    private void IpInput(CancellationToken token)
    {
        var bytes=new byte[AwdlFrames.Mtu];
        while(!token.IsCancellationRequested)
        {
            int length=tun.Read(bytes,token);
            if(length==0)continue;
            if(!ipPackets.Writer.TryWrite(bytes.AsSpan(0,length).ToArray()))Interlocked.Increment(ref dropped);
        }
    }
    private byte[] DefaultSchedule()
    {
        var result=new byte[16];
        byte primary=socialChannels.Contains((byte)44)?(byte)44:socialChannels[0];
        for(int i=0;i<16;i++)result[i]=socialChannels[i*socialChannels.Length/16];
        result[0]=result[10]=primary;
        return result;
    }
    private static long AirTime(int bytes)=>800+bytes*8L/6;
    private void Receive(AwdlRadioSample sample,long now)
    {
        long captured=sample.CapturedUs;
        if(captured>now+2_000||now-captured>250_000){Interlocked.Increment(ref dropped);return;}
        var ad=AwdlFrames.Advertisement(sample.Frame);
        if(ad!=null)
        {
            if(ad.Sender==self||!ad.Timing.Channels.Any(channel=>socialChannels.Contains(channel)))return;
            if(!peers.TryGetValue(ad.Sender,out var peer))
            {
                if(peers.Count>=128)return;
                peer=new(ad,captured);peers.Add(ad.Sender,peer);
            }
            if(peer.Duplicate(peer.Actions,ad.FrameSequence,captured))return;
            peer.LastSeen=Math.Max(peer.LastSeen,captured);
            if(peer.Clock.Observe(ad.Timing,captured,ad.TransmitDelayUs))
            {
                if(ad.Mif&&ad.Version!=0&&ad.DeviceClass!=0)peer.Identified=true;
                peer.Advertisement=ad with{Name=ad.Name??peer.Advertisement.Name,
                    Version=ad.Version!=0?ad.Version:peer.Advertisement.Version,
                    DeviceClass=ad.DeviceClass!=0?ad.DeviceClass:peer.Advertisement.DeviceClass};
                peer.LastTiming=captured;
                if(peer.Ready(now))
                    foreach(var waiting in waitingSyn.Where(item=>item.Data.Sender==ad.Sender).ToArray())
                    {
                        waitingSyn.Remove(waiting);
                        if(now-waiting.Captured<=PacketLifetime)
                        {
                            if(Deliver(waiting.Data,peer,waiting.Captured,now))recoveredConnections++;
                        }
                        else{expiredConnections++;Interlocked.Increment(ref dropped);}
                    }
            }
            return;
        }
        var packets=AwdlFrames.DataPackets(sample.Frame,self);
        if(packets.Length>1)aggregates++;
        foreach(var data in packets)
        {
            if(peers.TryGetValue(data.Sender,out var known)&&known.Ready(now))
            {Deliver(data,known,captured,now);continue;}
            // A peer may open its TCP connection before its first valid
            // MIF. Hold only the initial SYN addressed to this AWDL node.
            if(data.Target!=self||data.Packet[6]!=6||data.Packet.Length<60||
                (data.Packet[53]&0x17)!=2||data.Packet[52]>>4<5||
                (data.Packet[52]>>4)*4>data.Packet.Length-40)continue;
            if(waitingSyn.Count>=32||waitingSyn.Count(item=>item.Data.Sender==data.Sender)>=2)continue;
            if(!waitingSyn.Any(item=>item.Data.Sender==data.Sender&&item.Data.Sequence==data.Sequence))
                waitingSyn.Add(new(data,captured));
        }
    }
    private bool Deliver(AwdlData data,Peer known,long captured,long now)
    {
        if(known.Duplicate(known.Recent,data.Sequence,captured))return false;
        known.LastSeen=Math.Max(known.LastSeen,captured);
        var reply=AwdlFrames.NeighborReply(self,data.Packet);
        if(reply!=null){Enqueue(reply,now);return true;}
        if(tun.Write(data.Packet)){received+=data.Packet.Length;return true;}
        Interlocked.Increment(ref dropped);return false;
    }
    private void Enqueue(byte[] packet,long now)
    {
        if(!AwdlFrames.ValidPacket(packet)||!packet.AsSpan(8,16).SequenceEqual(tun.Address))return;
        var destination=packet.AsSpan(24,16);
        AwdlMac target=AwdlFrames.LocalMulticast(destination)?AwdlMac.FromMulticast(destination):AwdlMac.FromLinkAddress(destination);
        if(target==self||!target.Multicast&&!target.Unicast)return;
        if(pending.Count>=256){Interlocked.Increment(ref dropped);return;}
        pending.Add(new(target,packet,now));
    }
    private int SelectPacket(long now,AwdlWindow local,int channel)
    {
        int selected=-1;
        long oldestSend=long.MaxValue;
        var visited=new HashSet<AwdlMac>();
        for(int i=0;i<pending.Count;i++)
        {
            var packet=pending[i];
            if(now-packet.Created>PacketLifetime){pending.RemoveAt(i--);Interlocked.Increment(ref dropped);continue;}
            if(!visited.Add(packet.Target))continue; // preserve order for each destination
            long duration=AirTime(packet.Data.Length+49);
            if(local.Remaining(now)<duration+SendGuard)continue;
            long previous;
            if(packet.Target.Multicast)
            {
                if(socialChannels.Length>1&&(local.Slot is not (0 or 10)||
                    now-local.Start<16*1024||local.Remaining(now)<duration+16*1024))continue;
                previous=lastMulticast;
            }
            else
            {
                if(!peers.TryGetValue(packet.Target,out var peer)||!peer.Ready(now)||peer.Channel(now)!=channel)continue;
                var remote=peer.Clock.At(now);
                long guard=Math.Clamp(peer.Clock.JitterUs+1024,SendGuard,12_000);
                if(now-remote.Start<guard||remote.Remaining(now)<duration+guard)continue;
                previous=peer.LastSend;
            }
            if(previous<oldestSend){oldestSend=previous;selected=i;}
        }
        return selected;
    }
    private void Elect(long now)
    {
        foreach(var expired in peers.Where(item=>now-item.Value.LastSeen>PeerLifetime).Select(item=>item.Key).ToArray())
            peers.Remove(expired);
        AwdlElection best=new(self,self,0,0,LocalMetric,LocalMetric,0);
        Peer? selected=null;
        uint bestHeight=0;
        AwdlMac bestSender=self;
        foreach(var peer in peers.Values)
        {
            if(!peer.Ready(now))continue;
            var ad=peer.Advertisement;var candidate=ad.Election;
            if(candidate.Master==self||candidate.Sync==self||candidate.Distance>=15)continue;
            bool better=candidate.MasterCounter>best.MasterCounter||
                candidate.MasterCounter==best.MasterCounter&&(candidate.Metric>best.Metric||
                    candidate.Metric==best.Metric&&(candidate.Distance<bestHeight||
                        candidate.Distance==bestHeight&&ad.Sender.Value>bestSender.Value));
            if(!better)continue;
            best=new(candidate.Master,ad.Sender,candidate.MasterCounter,candidate.Distance+1,candidate.Metric,LocalMetric,0);
            bestHeight=candidate.Distance;bestSender=ad.Sender;selected=peer;
        }
        if(selected!=null)
        {
            bool changed=election.Sync!=best.Sync;
            if(changed||selected.LastTiming>lastAlignment)
            {
                long error=clock.Align(selected.Clock.At(now),now,changed);
                if(changed||Math.Abs(error)>AwdlTime.Aw){nextSend=Math.Max(nextSend,now+TuneGuard);lastTune=now;}
                lastAlignment=selected.LastTiming;
            }
            var next=DefaultSchedule();
            for(int i=0;i<next.Length;i++)
                if(socialChannels.Contains(selected.Advertisement.Timing.Channels[i]))next[i]=selected.Advertisement.Timing.Channels[i];
            schedule=next;
        }
        else if(election.Master!=self)
        {
            clock.Reset(now,0);schedule=DefaultSchedule();lastAlignment=0;nextSend=now+TuneGuard;
        }
        election=best;
    }
    private void Update(string state)
    {
        long now=Now();
        var list=peers.Values.Select(item=>
        {
            var ad=item.Advertisement;
            bool ready=item.Ready(now);
            return new NativeAwdlPeer(ad.Name??ad.Sender.ToString(),new IPAddress(ad.Sender.LinkAddress(),tun.Index).ToString(),
                ad.Sender.ToString(),ready?item.Channel(now):0,ad.Version,ready,item.Clock.JitterUs);
        }).OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        long jitter=peers.TryGetValue(election.Sync,out var parent)?parent.Clock.JitterUs:0;
        update(new(state,Adapter:tun.Alias,Address:tun.ScopedAddress,Channel:radio.Channel,Peers:list,
            Received:received,Sent:sent,Dropped:Interlocked.Read(ref dropped),Master:election.Master.ToString(),
            Sync:election.Sync.ToString(),Window:clock.At(now).Slot,JitterMicroseconds:jitter,ActionFrames:actions,ChannelChanges:tunes,
            Aggregates:aggregates,WaitingConnections:waitingSyn.Count,RecoveredConnections:recoveredConnections,ExpiredConnections:expiredConnections));
    }
}
