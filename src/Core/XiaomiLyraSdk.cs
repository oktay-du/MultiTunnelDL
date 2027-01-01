using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// Application byte channel shared by Xiaomi's authenticated Lyra services.
// The underlying KCP lane is bound to the selected device and local adapter.
internal sealed class XiaomiLyraSdk:IAsyncDisposable
{
    private readonly KcpLocalLink link;
    private readonly byte[] key;
    private readonly SemaphoreSlim sending=new(1,1);
    private readonly List<byte[]> fragments=[];
    private int expectedFragments,fragmentBytes;
    private const int MaximumPayload=16*1024*1024;
    private bool disposed;

    private XiaomiLyraSdk(KcpLocalLink link,byte[] key)
    {
        this.link=link;this.key=key.Length==32?key.ToArray():throw new CryptographicException(I18n.Diagnostic("Invalid Lyra SDK key.", "9375ddc74e5d"));
    }
    internal static async Task<XiaomiLyraSdk> Open(KcpLocalLink link,byte[] key,uint id,CancellationToken owner)
    {
        var sdk=new XiaomiLyraSdk(link,key);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await link.Send(XiaomiLyraExpress.Encode(0,XiaomiLyraExpress.Int(0,id),XiaomiLyraExpress.Int(1,1),
                XiaomiLyraExpress.Int(2,0xff00)),timeout.Token).ConfigureAwait(false);
            var reply=await sdk.ReadPacket(timeout.Token).ConfigureAwait(false);
            if(reply.Kind is not (0 or 4)||reply.Number(0)!=id)throw new IOException(I18n.Diagnostic("Lyra SDK channel is not part of the confirmed session.", "dcc7cab06137"));
            return sdk;
        }
        catch{await sdk.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal static async Task<XiaomiLyraSdk> Accept(KcpLocalLink link,byte[] key,uint id,CancellationToken owner)
    {
        var sdk=new XiaomiLyraSdk(link,key);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var request=await sdk.ReadPacket(timeout.Token).ConfigureAwait(false);
            if(request.Kind!=0||request.Number(0)!=id)throw new IOException(I18n.Diagnostic("Invalid Lyra SDK channel allocation.", "44bdb3d65120"));
            await link.Send(XiaomiLyraExpress.Encode(4,XiaomiLyraExpress.Int(0,id),XiaomiLyraExpress.Int(1,0xff00)),timeout.Token).ConfigureAwait(false);
            await link.Flush(timeout.Token).ConfigureAwait(false);
            return sdk;
        }
        catch{await sdk.DisposeAsync().ConfigureAwait(false);throw;}
    }
    private async Task<XiaomiLyraExpress.Frame> ReadPacket(CancellationToken token)
    {
        while(true)
        {
            byte[] data=await link.Read(token).ConfigureAwait(false);
            if(data.Length>=4&&data.AsSpan(0,4).SequenceEqual(new byte[]{1,1,255,255}))
            {
                if(fragments.Count!=0)throw new IOException(I18n.Diagnostic("Incomplete Lyra SDK fragments.", "f6384bec3eb1"));
                var association=XiaomiLyraExpress.Parse(data);
                if(association.Kind is not (0 or 4))throw new CryptographicException(I18n.Diagnostic("Unencrypted Lyra SDK application data.", "de3a6f2c3a5d"));
                return association;
            }
            if(data.Length<36||(data[1]&15)!=8||BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2))!=data.Length)
                throw new IOException(I18n.Diagnostic("Invalid encrypted Lyra SDK frame.", "3a3a6365d34e"));
            int index=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
            int count=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6));
            if(count is <1 or >1024||index>=count)throw new IOException(I18n.Diagnostic("Invalid Lyra SDK fragment number.", "c1ae41fd862b"));
            if(index==0)
            {
                if(fragments.Count!=0)throw new IOException(I18n.Diagnostic("Lyra SDK message was prematurely replaced.", "7868cf2b4226"));
                expectedFragments=count;fragmentBytes=0;
            }
            if(index!=fragments.Count||count!=expectedFragments)throw new IOException(I18n.Diagnostic("Lyra SDK fragment is missing.", "5dabb7b04c1a"));
            byte[] piece=XiaomiLyraCrypto.Open(key,data[8..]);
            if(piece.Length>MaximumPayload-fragmentBytes)throw new IOException(I18n.Diagnostic("Lyra SDK message is too big.", "0e0c22c84e93"));
            fragments.Add(piece);fragmentBytes+=piece.Length;
            if(fragments.Count!=count)continue;
            byte[] message=new byte[fragmentBytes];int offset=0;
            foreach(var part in fragments){part.CopyTo(message,offset);offset+=part.Length;}
            fragments.Clear();
            return XiaomiLyraExpress.Parse(message);
        }
    }
    internal async Task<byte[]> Read(CancellationToken token)
    {
        while(true)
        {
            var packet=await ReadPacket(token).ConfigureAwait(false);
            if(packet.Kind==1&&packet.Fields.TryGetValue(0,out var content))return content;
            if(packet.Kind is 2 or 3)throw new IOException(I18n.Diagnostic("Xiaomi-address ends the SDK channel.", "483007f7c412"));
            if(packet.Kind is not (0 or 4))throw new IOException(I18n.Diagnostic("Unknown Lyra SDK message.", "6c020c834dd8"));
        }
    }
    internal Task<XiaomiLyraExpress.Frame> ReadRaw(CancellationToken token)=>ReadPacket(token);
    internal Task Send(byte[] data,CancellationToken token)=>SendRaw(XiaomiLyraExpress.Encode(1,XiaomiLyraExpress.Bytes(0,data)),token);
    internal async Task SendRaw(byte[] clear,CancellationToken token)
    {
        if(clear.Length>MaximumPayload||clear.Length<18)throw new IOException(I18n.Diagnostic("Lyra SDK application message is too big.", "96af510043fd"));
        await sending.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            const int chunk=60000;
            int count=(clear.Length+chunk-1)/chunk;
            for(int index=0;index<count;index++)
            {
                byte[] cipher=XiaomiLyraCrypto.Seal(key,clear.AsSpan(index*chunk,Math.Min(chunk,clear.Length-index*chunk)).ToArray());
                byte[] packet=new byte[8+cipher.Length];
                packet[0]=0x82;packet[1]=0x58;
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),(ushort)packet.Length);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4),(ushort)index);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6),(ushort)count);
                cipher.CopyTo(packet,8);
                await link.Send(packet,token).ConfigureAwait(false);
            }
        }
        finally{sending.Release();}
    }
    internal Task Flush(CancellationToken token)=>link.Flush(token);
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;
        disposed=true;
        await link.DisposeAsync().ConfigureAwait(false);
        await sending.WaitAsync().ConfigureAwait(false);
        try{CryptographicOperations.ZeroMemory(key);}
        finally{sending.Release();}
    }
}
