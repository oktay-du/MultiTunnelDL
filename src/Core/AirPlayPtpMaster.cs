using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

// A selected private interface has one monotonic clock and one bound pair
// of PTP sockets. Individual approved receivers lease that clock; closing
// one player leaves the remaining receivers' timeline and sockets intact.
internal sealed class AirPlayPtpMaster:IDisposable
{
    private static readonly object poolGate=new();
    private static readonly Dictionary<(string Id,int Index,string Address),ClockHub> hubs=[];
    private readonly (string Id,int Index,string Address) adapter;
    private readonly ClockHub hub;
    private readonly PeerSlot slot;
    private int disposed;
    internal ulong Identity=>hub.Identity;
    internal long Nanoseconds=>hub.Nanoseconds;

    internal AirPlayPtpMaster(LocalLink link,IPAddress peer,ReadOnlySpan<byte> controller)
    {
        OfflineTestGuard.RequireLive("AirPlay PTP output");
        adapter=(link.View.Id,link.Index,link.View.Address);
        peer=link.Peer(peer.ToString());
        lock(poolGate)
        {
            if(!hubs.TryGetValue(adapter,out var existing))
            {
                existing=new(link,BinaryPrimitives.ReadUInt64BigEndian(controller)|0x0200000000000000UL);
                hubs.Add(adapter,existing);
            }
            hub=existing;
            try{slot=hub.Add(peer);}
            catch
            {
                if(hub.Empty){hubs.Remove(adapter);hub.Stop();}
                throw;
            }
        }
    }
    internal Task Run(CancellationToken token)=>slot.Completion.Task.WaitAsync(token);
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        lock(poolGate)
        {
            hub.Remove(slot);
            if(hub.Empty)
            {
                hubs.Remove(adapter);
                hub.Stop();
            }
        }
    }

    private sealed class PeerSlot(IPAddress address)
    {
        internal IPAddress Address{get;}=address;
        internal TaskCompletionSource Completion{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationTokenSource Stop{get;}=new();
        internal bool Active=>!Stop.IsCancellationRequested&&!Completion.Task.IsCompleted;
        private long interval;
        private int replies;
        internal bool AdmitDelay()
        {
            long now=Environment.TickCount64/1000;
            if(interval!=now){interval=now;replies=0;}
            return Active&&++replies<=32;
        }
        internal void End(Exception? error=null)
        {
            if(error!=null)Completion.TrySetException(error);else Completion.TrySetResult();
            Stop.Cancel();
        }
    }

    private sealed class ClockHub
    {
        private readonly LocalLink link;
        private readonly Socket events,general;
        private readonly object gate=new();
        private readonly Dictionary<IPAddress,PeerSlot> peers=[];
        private readonly CancellationTokenSource stop=new();
        private readonly long start=AirPlayPtpClock.Now;
        private readonly long epoch=checked((DateTimeOffset.UtcNow.UtcTicks-DateTimeOffset.UnixEpoch.UtcTicks)*100);
        private Task? work;
        private bool failed;
        internal ulong Identity{get;}
        internal long Nanoseconds=>checked(epoch+AirPlayPtpClock.Now-start);
        internal bool Empty{get{lock(gate)return peers.Count==0;}}

        internal ClockHub(LocalLink link,ulong identity)
        {
            this.link=link;Identity=identity;
            events=Bind(319);
            try{general=Bind(320);}catch{events.Dispose();stop.Dispose();throw;}
        }
        private Socket Bind(int port)
        {
            var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
            try{socket.ExclusiveAddressUse=true;socket.Bind(new IPEndPoint(link.Address,port));return socket;}
            catch{socket.Dispose();throw;}
        }
        internal PeerSlot Add(IPAddress address)
        {
            lock(gate)
            {
                if(failed||stop.IsCancellationRequested||peers.Count>=8||peers.ContainsKey(address))
                    throw new IOException(I18n.Diagnostic("This AirPlay timer or the selected device is already occupied.", "8af06c85fee1"));
                var slot=new PeerSlot(address);peers.Add(address,slot);
                work??=Run();
                return slot;
            }
        }
        internal void Remove(PeerSlot slot)
        {
            lock(gate)
            {
                if(peers.GetValueOrDefault(slot.Address)!=slot)return;
                peers.Remove(slot.Address);slot.End();
            }
        }
        private PeerSlot[] Snapshot(){lock(gate)return peers.Values.Where(peer=>peer.Active).ToArray();}
        private PeerSlot? Find(IPAddress address)
        {
            lock(gate)return peers.Values.FirstOrDefault(peer=>peer.Active&&link.IsPeer(address,peer.Address));
        }
        private byte[] Message(byte type,int length,ushort sequence,byte control,byte interval,ushort flags=0x0400)
        {
            var bytes=new byte[length];bytes[0]=type;bytes[1]=2;
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2),(ushort)length);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6),flags);
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(20),Identity);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(28),1);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(30),sequence);
            bytes[32]=control;bytes[33]=interval;
            return bytes;
        }
        private static void WriteTime(Span<byte> destination,long value)
        {
            ulong seconds=(ulong)(value/1000000000);
            BinaryPrimitives.WriteUInt16BigEndian(destination,(ushort)(seconds>>32));
            BinaryPrimitives.WriteUInt32BigEndian(destination[2..],(uint)seconds);
            BinaryPrimitives.WriteUInt32BigEndian(destination[6..],(uint)(value%1000000000));
        }
        private async Task Timeline(CancellationToken token)
        {
            ushort syncSequence=0,announceSequence=0;
            while(!token.IsCancellationRequested)
            {
                link.RequireAvailable();
                bool announce=syncSequence%8==0;
                syncSequence=unchecked((ushort)(syncSequence+1));
                if(announce)announceSequence=unchecked((ushort)(announceSequence+1));
                foreach(var peer in Snapshot())
                {
                    if(!peer.Active)continue;
                    try
                    {
                        var peerToken=peer.Stop.Token;
                        var eventAddress=new IPEndPoint(peer.Address,319);var generalAddress=new IPEndPoint(peer.Address,320);
                        if(announce)
                        {
                            var message=Message(11,64,announceSequence,5,1);
                            message[47]=128;message[48]=248;message[49]=0xfe;
                            BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(50),0xffff);
                            message[52]=128;BinaryPrimitives.WriteUInt64BigEndian(message.AsSpan(53),Identity);
                            message[63]=0xa0;
                            await general.SendToAsync(message,SocketFlags.None,generalAddress,peerToken).ConfigureAwait(false);
                        }
                        var sync=Message(0,44,syncSequence,0,0xfe,0x0600);
                        long origin=Nanoseconds;
                        await events.SendToAsync(sync,SocketFlags.None,eventAddress,peerToken).ConfigureAwait(false);
                        var follow=Message(8,44,syncSequence,2,0xfe);
                        WriteTime(follow.AsSpan(34),origin);
                        await general.SendToAsync(follow,SocketFlags.None,generalAddress,peerToken).ConfigureAwait(false);
                    }
                    catch(OperationCanceledException)when(!peer.Active||token.IsCancellationRequested){}
                    catch(SocketException error)when(!token.IsCancellationRequested)
                    {peer.End(new IOException(I18n.Diagnostic("AirPlay PTP item no longer accessible.", "c79292ccd7ea"),error));}
                }
                await Task.Delay(250,token).ConfigureAwait(false);
            }
        }
        private async Task DelayRequests(CancellationToken token)
        {
            var buffer=new byte[2048];var any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
            while(!token.IsCancellationRequested)
            {
                var received=await events.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
                long time=Nanoseconds;
                if(received.RemoteEndPoint is not IPEndPoint remote||remote.Port!=319||
                    received.ReceivedBytes!=44||(buffer[0]&15)!=1||(buffer[1]&15)!=2||
                    BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2))!=44||buffer[4]!=0||
                    Find(remote.Address) is not {} peer||!peer.AdmitDelay())continue;
                var reply=Message(9,54,BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(30)),3,0x7f);
                WriteTime(reply.AsSpan(34),time);buffer.AsSpan(20,10).CopyTo(reply.AsSpan(44));
                try{await general.SendToAsync(reply,SocketFlags.None,new IPEndPoint(peer.Address,320),peer.Stop.Token).ConfigureAwait(false);}
                catch(OperationCanceledException)when(!peer.Active||token.IsCancellationRequested){}
                catch(SocketException error)when(!token.IsCancellationRequested){peer.End(error);}
            }
        }
        private async Task Run()
        {
            Exception? failure=null;
            var send=Timeline(stop.Token);var receive=DelayRequests(stop.Token);
            try{await (await Task.WhenAny(send,receive).ConfigureAwait(false)).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {if(!stop.IsCancellationRequested)failure=error;}
            finally
            {
                lock(gate)
                {
                    failed=true;
                    foreach(var peer in peers.Values)peer.End(failure??new IOException(I18n.Diagnostic("AirPlay PTP timer has been terminated.", "a1b549728779")));
                }
                await stop.CancelAsync().ConfigureAwait(false);
                events.Dispose();general.Dispose();
                await Task.WhenAll(send,receive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        internal void Stop()
        {
            stop.Cancel();events.Dispose();general.Dispose();
            if(work==null)stop.Dispose();
            else _=Release(work);
        }
        private async Task Release(Task task)
        {
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            stop.Dispose();
        }
    }
}