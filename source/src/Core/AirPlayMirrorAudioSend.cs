using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class AirPlayMirrorAudioSend:IDisposable
{
    internal const int Frames=352,Rate=44100,PacketBytes=Frames*4;
    private readonly Socket audio,feedback;
    private readonly ChaCha20Poly1305? cipher;
    private readonly Aes? legacyCipher;
    private readonly byte[]? legacyIv;
    private readonly object gate=new();
    private readonly (ushort Sequence,byte[]? Data)[] backlog=new (ushort,byte[]?)[256];
    private readonly byte[] pending=new byte[PacketBytes];
    private readonly uint timestampBase=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    private readonly uint source=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    private ushort sequence=BinaryPrimitives.ReadUInt16BigEndian(RandomNumberGenerator.GetBytes(2));
    private long packetFrame=-1,nextFrame=-1,lastSync=-1,packets,bytes,resends;
    private int pendingSize;
    private ulong nonce;
    internal int FeedbackPort=>((IPEndPoint)feedback.LocalEndPoint!).Port;
    internal ushort Sequence=>sequence;
    internal uint Timestamp=>timestampBase;
    internal long Packets=>Interlocked.Read(ref packets);
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal long Resends=>Interlocked.Read(ref resends);
    internal AirPlayMirrorAudioSend(LocalLink link,byte[] key,byte[]? iv=null)
    {
        if(iv==null)cipher=new(key);
        else
        {
            if(key.Length!=16||iv.Length!=16)throw new CryptographicException(I18n.Diagnostic("Invalid FairPlay key.", "d9518224c036"));
            legacyCipher=Aes.Create();legacyCipher.Key=key;legacyIv=iv.ToArray();
        }
        Socket? first=null,second=null;
        try
        {
            first=Bind(link);second=Bind(link);audio=first;feedback=second;
        }
        catch{first?.Dispose();second?.Dispose();cipher?.Dispose();legacyCipher?.Dispose();if(legacyIv!=null)CryptographicOperations.ZeroMemory(legacyIv);throw;}
    }
    private static Socket Bind(LocalLink link)
    {
        var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        try{socket.Bind(new IPEndPoint(link.Address,0));return socket;}
        catch{socket.Dispose();throw;}
    }
    internal async Task Connect(IPAddress peer,int dataPort,int controlPort,CancellationToken token)
    {
        await audio.ConnectAsync(new IPEndPoint(peer,dataPort),token).ConfigureAwait(false);
        await feedback.ConnectAsync(new IPEndPoint(peer,controlPort),token).ConfigureAwait(false);
    }
    private byte[] Packet(uint timestamp)
    {
        byte[] payload=new byte[12+PacketBytes+(cipher==null?0:24)];payload[0]=0x80;payload[1]=nonce==0?(byte)0xe0:(byte)0x60;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2),sequence);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4),timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8),source);
        if(cipher!=null)
        {
            Span<byte> iv=stackalloc byte[12];iv.Clear();BinaryPrimitives.WriteUInt64LittleEndian(iv[4..],nonce++);
            cipher.Encrypt(iv,pending,payload.AsSpan(12,PacketBytes),payload.AsSpan(12+PacketBytes,16),payload.AsSpan(4,8));
            iv[4..].CopyTo(payload.AsSpan(payload.Length-8));
        }
        else
        {
            legacyCipher!.EncryptCbc(pending,legacyIv!,payload.AsSpan(12),PaddingMode.None);
            nonce++;
        }
        return payload;
    }
    private async Task SendPacket(ulong origin,Func<long,CancellationToken,Task> pace,CancellationToken token)
    {
        await pace(packetFrame*1000/Rate,token).ConfigureAwait(false);
        uint timestamp=unchecked(timestampBase+(uint)packetFrame);
        if(lastSync<0||packetFrame-lastSync>=Rate)
        {
            byte[] sync=new byte[20];sync[0]=lastSync<0?(byte)0x90:(byte)0x80;sync[1]=0xd4;sync[3]=7;
            BinaryPrimitives.WriteUInt32BigEndian(sync.AsSpan(4),timestamp);
            BinaryPrimitives.WriteUInt64BigEndian(sync.AsSpan(8),unchecked(origin+(ulong)((UInt128)packetFrame*(1UL<<32)/(uint)Rate)));
            BinaryPrimitives.WriteUInt32BigEndian(sync.AsSpan(16),timestamp);
            await feedback.SendAsync(sync.AsMemory(),SocketFlags.None,token).ConfigureAwait(false);lastSync=packetFrame;
        }
        byte[] data=Packet(timestamp);
        lock(gate)backlog[sequence%backlog.Length]=(sequence,data);
        await audio.SendAsync(data.AsMemory(),SocketFlags.None,token).ConfigureAwait(false);
        sequence=unchecked((ushort)(sequence+1));packetFrame+=Frames;pendingSize=0;
        Interlocked.Increment(ref packets);Interlocked.Add(ref bytes,data.Length);
    }
    private async Task Append(ReadOnlyMemory<byte> data,ulong origin,Func<long,CancellationToken,Task> pace,CancellationToken token)
    {
        while(!data.IsEmpty)
        {
            int count=Math.Min(PacketBytes-pendingSize,data.Length);
            data.Span[..count].CopyTo(pending.AsSpan(pendingSize));data=data[count..];pendingSize+=count;
            nextFrame+=count/4;
            if(pendingSize==PacketBytes)await SendPacket(origin,pace,token).ConfigureAwait(false);
        }
    }
    internal async Task Send(long milliseconds,byte[] data,ulong origin,Func<long,CancellationToken,Task> pace,CancellationToken token)
    {
        if(data.Length==0||data.Length%4!=0||milliseconds<0)throw new IOException(I18n.Diagnostic("Invalid AirPlay PCM package.", "14ec66432658"));
        long desired=milliseconds*Rate/1000;
        if(nextFrame<0)packetFrame=nextFrame=desired;
        long gap=desired-nextFrame;
        if(Math.Abs(gap)>Rate/2)throw new IOException(I18n.Diagnostic("The screen and sound time base has run apart.", "8d12ca501df8"));
        if(gap>Rate/100)
        {
            // Fill a real capture gap with silence while preserving RTP time.
            await Append(new byte[checked((int)gap*4)],origin,pace,token).ConfigureAwait(false);
        }
        int skip=gap<-Rate/100?(int)Math.Min(data.Length,-gap*4):0;
        await Append(data.AsMemory(skip),origin,pace,token).ConfigureAwait(false);
    }
    internal async Task Resend(Func<bool> allowed,CancellationToken token)
    {
        byte[] request=new byte[64];long window=0;int rate=0;
        while(!token.IsCancellationRequested&&allowed())
        {
            int size=await feedback.ReceiveAsync(request.AsMemory(),SocketFlags.None,token).ConfigureAwait(false);
            if(size!=8||(request[0]&0xc0)!=0x80||(request[1]&0x7f)!=0x55)continue;
            ushort start=BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(4));
            int count=BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(6));
            if(count is <1 or >64)continue;
            long current=Environment.TickCount64/1000;
            if(current!=window){window=current;rate=0;}
            for(int i=0;i<count&&rate<128&&allowed();i++)
            {
                ushort index=unchecked((ushort)(start+i));byte[]? packet;
                lock(gate){var entry=backlog[index%backlog.Length];packet=entry.Sequence==index?entry.Data:null;}
                if(packet==null)continue;
                byte[] reply=new byte[4+packet.Length];reply[0]=0x80;reply[1]=0xd6;
                request.AsSpan(2,2).CopyTo(reply.AsSpan(2));packet.CopyTo(reply,4);
                await feedback.SendAsync(reply.AsMemory(),SocketFlags.None,token).ConfigureAwait(false);
                rate++;Interlocked.Increment(ref resends);
            }
        }
    }
    public void Dispose()
    {
        audio.Dispose();feedback.Dispose();cipher?.Dispose();legacyCipher?.Dispose();
        if(legacyIv!=null)CryptographicOperations.ZeroMemory(legacyIv);CryptographicOperations.ZeroMemory(pending);
    }
}
