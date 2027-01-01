using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// Screen packets always share a 128-byte little-endian header. For the
// CoreUtils media profile the header is also authenticated as AEAD data.
internal sealed class AirPlayMirrorFrameWriter:IDisposable
{
    private readonly AirPlayMirrorCipher? aes;
    private readonly ChaCha20Poly1305? chacha;
    private readonly bool external;
    private ulong nonce;
    private long lastHeartbeat;
    internal AirPlayMirrorFrameWriter(byte[] key,ulong id,bool authenticated,bool external)
    {
        this.external=external;
        if(authenticated)chacha=new ChaCha20Poly1305(key);
        else aes=new AirPlayMirrorCipher(key,id);
    }
    internal async Task Config(Stream stream,ulong timestamp,AirPlayAvcConfig config,CancellationToken token)
    {
        var header=Header(1,config.Avcc.Length,timestamp);
        if(external)header[6]=6;
        int width=BitConverter.SingleToInt32Bits(config.Width),height=BitConverter.SingleToInt32Bits(config.Height);
        foreach(int offset in external?new[]{16,40,56}:new[]{16,40})
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(offset),width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(offset+4),height);
        }
        await Send(stream,header,config.Avcc,token).ConfigureAwait(false);
    }
    internal async Task Frame(Stream stream,ulong timestamp,byte[] payload,bool key,CancellationToken token)
    {
        if(payload.Length is <1 or >16*1024*1024)throw new IOException(I18n.Diagnostic("AirPlay mirror package is too big.", "5ac199a429fa"));
        var header=Header(0,payload.Length+(chacha==null?0:16),timestamp);
        if(external&&key)header[5]=0x10;
        if(chacha!=null)
        {
            if(nonce==ulong.MaxValue)throw new CryptographicException(I18n.Diagnostic("AirPlay data channel needs a new key.", "0ad945583823"));
            byte[] iv=new byte[12];BinaryPrimitives.WriteUInt64LittleEndian(iv.AsSpan(4),nonce++);
            var encrypted=new byte[payload.Length+16];
            chacha.Encrypt(iv,payload,encrypted.AsSpan(0,payload.Length),encrypted.AsSpan(payload.Length),header);
            await Send(stream,header,encrypted,token).ConfigureAwait(false);
        }
        else
        {
            aes!.Apply(payload);
            await Send(stream,header,payload,token).ConfigureAwait(false);
        }
        if(external&&Environment.TickCount64-lastHeartbeat>=1000)
        {
            var heartbeat=Header(2,0,0);heartbeat[6]=0x1e;
            await Send(stream,heartbeat,[],token).ConfigureAwait(false);lastHeartbeat=Environment.TickCount64;
        }
    }
    private static byte[] Header(byte type,int size,ulong timestamp)
    {
        var header=new byte[128];header[4]=type;
        BinaryPrimitives.WriteUInt32LittleEndian(header,(uint)size);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8),timestamp);
        return header;
    }
    private static async Task Send(Stream stream,byte[] header,byte[] payload,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await stream.WriteAsync(header,timeout.Token).ConfigureAwait(false);
        if(payload.Length>0)await stream.WriteAsync(payload,timeout.Token).ConfigureAwait(false);
    }
    public void Dispose(){chacha?.Dispose();aes?.Dispose();}
}
