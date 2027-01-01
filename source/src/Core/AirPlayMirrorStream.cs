using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// The mirror data path accepts a session key from the authenticated HAP
// channel or the explicitly configured FairPlay receiver component.
internal sealed class AirPlayMirrorCipher:IDisposable
{
    private readonly Aes aes;
    private readonly ICryptoTransform encryptor;
    private readonly byte[] counter,keystream=new byte[16];
    private int offset=16;
    internal AirPlayMirrorCipher(byte[] baseKey,ulong streamId)
    {
        if(baseKey.Length!=16||streamId==0)throw new FormatException(I18n.Diagnostic("AirPlay mirroring requires a directly negotiated 128-bit key.", "b370156528be"));
        byte[] Derive(string prefix)
        {
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            digest.AppendData(Encoding.ASCII.GetBytes(prefix+streamId.ToString(CultureInfo.InvariantCulture)));
            digest.AppendData(baseKey);return digest.GetHashAndReset();
        }
        byte[] key=Derive("AirPlayStreamKey"),iv=Derive("AirPlayStreamIV"),material=key[..16];
        aes=Aes.Create();
        try
        {
            aes.Mode=CipherMode.ECB;aes.Padding=PaddingMode.None;aes.Key=material;counter=iv[..16];encryptor=aes.CreateEncryptor();
        }
        catch{aes.Dispose();throw;}
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(iv);CryptographicOperations.ZeroMemory(material);}
    }
    internal void Apply(Span<byte> payload)
    {
        for(int i=0;i<payload.Length;i++)
        {
            if(offset==16)
            {
                _=encryptor.TransformBlock(counter,0,16,keystream,0);
                for(int index=counter.Length-1;index>=0;index--)
                {
                    counter[index]=unchecked((byte)(counter[index]+1));if(counter[index]!=0)break;
                }
                offset=0;
            }
            payload[i]^=keystream[offset++];
        }
    }
    public void Dispose(){encryptor.Dispose();aes.Dispose();CryptographicOperations.ZeroMemory(counter);CryptographicOperations.ZeroMemory(keystream);}
}

internal sealed record AirPlayAvcConfig(byte[] Avcc,int LengthBytes,int Width,int Height,byte[][] ParameterSets,
    string CodecId="V_MPEG4/ISO/AVC")
{
    private static IOException Invalid()=>new("Invalid H.264 configuration of AirPlay mirroring.");
    internal static AirPlayAvcConfig Parse(byte[] header,byte[] payload)
    {
        if(header.Length!=128||payload.Length is <8 or >65536||payload[0]!=1)throw Invalid();
        int length=(payload[4]&3)+1;if(length==3)throw Invalid();
        int count=payload[5]&31;if(count is <1 or >16)throw Invalid();
        var sets=new List<byte[]>();int offset=6;
        void ReadSets(int number,int kind)
        {
            for(int i=0;i<number;i++)
            {
                if(offset>payload.Length-2)throw Invalid();
                int size=BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(offset));offset+=2;
                if(size<2||size>payload.Length-offset||(payload[offset]&31)!=kind||(payload[offset]&128)!=0)throw Invalid();
                sets.Add(payload.AsSpan(offset,size).ToArray());offset+=size;
            }
        }
        ReadSets(count,7);if(offset>=payload.Length)throw Invalid();
        count=payload[offset++];if(count is <1 or >32)throw Invalid();ReadSets(count,8);
        float w=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(40))),
            h=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(44)));
        if(!float.IsFinite(w)||!float.IsFinite(h)||w is <1 or >8192||h is <1 or >8192||
            w!=MathF.Truncate(w)||h!=MathF.Truncate(h))
        {
            w=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16)));
            h=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20)));
            if(!float.IsFinite(w)||!float.IsFinite(h)||w is <1 or >8192||h is <1 or >8192||w!=MathF.Truncate(w)||h!=MathF.Truncate(h))throw Invalid();
        }
        return new(payload,length,(int)w,(int)h,sets.ToArray());
    }
    internal bool KeyFrame(byte[] packet)
    {
        int offset=0,count=0;bool idr=false;
        while(offset<packet.Length)
        {
            if(packet.Length-offset<LengthBytes||++count>4096)throw Invalid();
            uint length=0;for(int i=0;i<LengthBytes;i++)length=(length<<8)|packet[offset++];
            if(length==0||length>packet.Length-offset)throw Invalid();
            int nal=packet[offset]&31;if((packet[offset]&128)!=0||nal is <1 or >23)throw Invalid();
            if(nal==5)idr=true;offset+=(int)length;
        }
        return idr;
    }
    internal byte[] Prepend(byte[] packet)
    {
        using var output=new MemoryStream();Span<byte> size=stackalloc byte[4];
        foreach(byte[] set in ParameterSets)
        {
            if(LengthBytes<4&&set.Length>=(1<<(LengthBytes*8)))throw Invalid();
            BinaryPrimitives.WriteUInt32BigEndian(size,(uint)set.Length);
            output.Write(size[(4-LengthBytes)..]);output.Write(set);
        }
        output.Write(packet);return output.ToArray();
    }
    internal LiveMatroskaTrack Track()=>new(1,CodecId,Private:Avcc,Width:Width,Height:Height);
}

internal sealed class AirPlayMirrorStream:IDisposable
{
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly Socket listener;
    private readonly AirPlayMirrorCipher cipher;
    private readonly AirPlayMirrorMux mux;
    private readonly Func<bool> allowed;
    private long packets,invalid,bytes;
    internal int Port=>((IPEndPoint)listener.LocalEndPoint!).Port;
    internal long Packets=>Interlocked.Read(ref packets);
    internal long Invalid=>Interlocked.Read(ref invalid);
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal AirPlayMirrorStream(LocalLink link,IPAddress peer,byte[] key,ulong connection,AirPlayMirrorMux mux,Func<bool> allowed)
    {
        this.link=link;this.peer=peer;this.mux=mux;this.allowed=allowed;cipher=new(key,connection);
        try
        {
            listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
            try{listener.Bind(new IPEndPoint(link.Address,0));listener.Listen(2);}catch{listener.Dispose();throw;}
        }
        catch{cipher.Dispose();throw;}
    }
    private async Task<Socket> Accept(CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        while(!timeout.IsCancellationRequested)
        {
            var socket=await listener.AcceptAsync(timeout.Token).ConfigureAwait(false);
            if(socket.RemoteEndPoint is IPEndPoint endpoint&&link.IsPeer(endpoint.Address,peer))return socket;
            socket.Dispose();
        }
        throw new IOException(I18n.Diagnostic("AirPlay mirror data connection was not opened.", "cb2cc3fe569d"));
    }
    internal async Task Receive(CancellationToken token)
    {
        using var socket=await Accept(token).ConfigureAwait(false);using var stream=new NetworkStream(socket,false);
        byte[] header=new byte[128];AirPlayAvcConfig? config=null;
        long lastCheck=0;bool needKeyFrame=true,includeParameters=true;
        while(!token.IsCancellationRequested)
        {
                if(Environment.TickCount64>=lastCheck)
                {
                    if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("AirPlay mirroring has been revoked.", "ac736972119b"));
                    lastCheck=Environment.TickCount64+750;
                }
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(35));
                await stream.ReadExactlyAsync(header,timeout.Token).ConfigureAwait(false);
                uint size=BinaryPrimitives.ReadUInt32LittleEndian(header);
                if(size>16*1024*1024)throw new IOException(I18n.Diagnostic("AirPlay image pack exceeds the reception limit.", "8d0b9944389b"));
                byte[] payload=new byte[(int)size];await stream.ReadExactlyAsync(payload,timeout.Token).ConfigureAwait(false);
                if(header[4]==1)
                {
                    var next=AirPlayAvcConfig.Parse(header,payload);
                    if(config!=null&&config.LengthBytes!=next.LengthBytes)throw new IOException(I18n.Diagnostic("AirPlay mirroring has changed the NAL frame.", "e3cf9ac614f7"));
                    config=next;includeParameters=needKeyFrame=true;continue;
                }
                if(header[4] is 2 or 5)continue;
                if(header[4]!=0||payload.Length==0)throw new IOException(I18n.Diagnostic("Unknown AirPlay mirror package.", "5fd19823f212"));
                // CTR is continuous across encrypted video packets even when
                // the player discards frames before an IDR.
                cipher.Apply(payload);
                if(config==null){Interlocked.Increment(ref invalid);continue;}
                bool keyFrame=config.KeyFrame(payload);
                if(needKeyFrame&&!keyFrame){Interlocked.Increment(ref invalid);continue;}
                if(keyFrame)needKeyFrame=false;
                if(includeParameters){payload=config.Prepend(payload);includeParameters=false;}
                ulong timestamp=BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8));
                await mux.Video(config,timestamp,payload,keyFrame,token).ConfigureAwait(false);
                Interlocked.Increment(ref packets);Interlocked.Add(ref bytes,size);
        }
    }
    public void Dispose(){listener.Dispose();cipher.Dispose();}
}
