using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// MiExpress metadata and bulk-channel framing. The encrypted transport keys
// come from the authenticated account-bound Lyra service negotiation.
internal sealed class XiaomiLyraExpress:IAsyncDisposable
{
    private readonly KcpLocalLink link;
    private readonly byte[] key;
    private uint serial;
    internal const int MaximumChunk=16*1024*1024;
    internal sealed record Chunk(uint Id,long Offset,byte[] Data);
    internal sealed record Frame(ushort Kind,Dictionary<ushort,byte[]> Fields)
    {
        internal byte[] Value(ushort tag)=>Fields.TryGetValue(tag,out var value)?value:throw new IOException(I18n.Diagnostic("MiExpress mandatory field is missing.", "c0ef8a7b2897"));
        internal uint Number(ushort tag)
        {
            byte[] value=Value(tag);
            return value.Length switch
            {
                1=>value[0],2=>BinaryPrimitives.ReadUInt16BigEndian(value),4=>BinaryPrimitives.ReadUInt32BigEndian(value),
                _=>throw new IOException(I18n.Diagnostic("Invalid MiExpress number field.", "bf06a58342ea"))
            };
        }
        internal long Size(ushort tag)
        {
            byte[] value=Value(tag);
            if(value.Length!=8)throw new IOException(I18n.Diagnostic("Invalid MiExpress size.", "c12d6e0efe1c"));
            return BinaryPrimitives.ReadInt64BigEndian(value);
        }
        internal string String(ushort tag)=>new UTF8Encoding(false,true).GetString(Value(tag));
    }
    private XiaomiLyraExpress(KcpLocalLink link,byte[] key)
    {this.link=link;this.key=key.Length==32?key.ToArray():throw new CryptographicException(I18n.Diagnostic("MiExpress key is invalid.", "fdea93ba4021"));}

    internal static byte[] Field(ushort type,ushort tag,byte[] value)
    {
        byte[] encoded=new byte[8+value.Length];
        BinaryPrimitives.WriteUInt16BigEndian(encoded,type);
        BinaryPrimitives.WriteUInt16BigEndian(encoded.AsSpan(2),tag);
        BinaryPrimitives.WriteInt32BigEndian(encoded.AsSpan(4),value.Length);
        value.CopyTo(encoded,8);return encoded;
    }
    internal static byte[] Int(ushort tag,uint value)
    {
        byte[] bytes=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,value);return Field(3,tag,bytes);
    }
    internal static byte[] Long(ushort tag,long value)
    {
        byte[] bytes=new byte[8];BinaryPrimitives.WriteInt64BigEndian(bytes,value);return Field(4,tag,bytes);
    }
    internal static byte[] Bytes(ushort tag,byte[] value)=>Field(5,tag,value);
    internal static byte[] Byte(ushort tag,byte value)=>Field(1,tag,[value]);
    internal static byte[] Encode(ushort kind,params byte[][] fields)
    {
        int length=fields.Sum(field=>field.Length);
        byte[] body=new byte[length+2+8];
        BinaryPrimitives.WriteUInt16BigEndian(body,kind);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2),256);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(4),kind);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(6),length);
        int offset=10;
        foreach(var field in fields){field.CopyTo(body,offset);offset+=field.Length;}
        return Field(257,65535,body);
    }
    internal static Frame Parse(byte[] message)
    {
        if(message.Length<18||BinaryPrimitives.ReadUInt16BigEndian(message)!=257||
            BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(2))!=65535||
            BinaryPrimitives.ReadInt32BigEndian(message.AsSpan(4))!=message.Length-8||
            BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(10))!=256||
            BinaryPrimitives.ReadInt32BigEndian(message.AsSpan(14))!=message.Length-18)
            throw new IOException(I18n.Diagnostic("MiExpress frame head is invalid.", "cd7b13db674a"));
        ushort kind=BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(8));
        if(kind!=BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(12)))throw new IOException(I18n.Diagnostic("MiExpress frame type is not correct.", "5c39fa412cbf"));
        var fields=new Dictionary<ushort,byte[]>();
        for(int offset=18;offset<message.Length;)
        {
            if(message.Length-offset<8||fields.Count>=64)throw new IOException(I18n.Diagnostic("Incomplete MiExpress fields.", "0aa1106855a3"));
            ushort id=BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(offset+2));
            int length=BinaryPrimitives.ReadInt32BigEndian(message.AsSpan(offset+4));
            offset+=8;
            if(length<0||length>message.Length-offset||!fields.TryAdd(id,message.AsSpan(offset,length).ToArray()))
                throw new IOException(I18n.Diagnostic("Invalid or repeated MiExpress field.", "860fc9fa779a"));
            offset+=length;
        }
        return new(kind,fields);
    }
    internal static byte[] Initial()=>Encoding.ASCII.GetBytes(Convert.ToBase64String(Encode(1,Bytes(0,[]),Byte(1,0)))+"\0");

    internal static async Task<XiaomiLyraExpress> Open(KcpLocalLink link,byte[] key,uint id,bool server,CancellationToken token)
    {
        var media=new XiaomiLyraExpress(link,key);
        try
        {
            if(!server)await link.Send(Encode(0,Int(0,id),Int(1,1),Int(2,0xff00)),token).ConfigureAwait(false);
            var answer=await media.Packet(true,token).ConfigureAwait(false);
            if(answer.Kind is not (0 or 4)||answer.Number(0)!=id)throw new IOException(I18n.Diagnostic("MiExpress channel is not part of the agreed session.", "18e4a7f24aab"));
            if(server)await link.Send(Encode(4,Int(0,id),Int(1,0xff00)),token).ConfigureAwait(false);
            return media;
        }
        catch{await media.DisposeAsync().ConfigureAwait(false);throw;}
    }
    private async Task<Frame> Packet(bool association,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(120));
        byte[] message=await link.Read(timeout.Token).ConfigureAwait(false);
        if(association&&message.Length>=4&&message.AsSpan(0,4).SequenceEqual(new byte[]{1,1,255,255}))return Parse(message);
        if(message.Length<36||(message[1]&15)!=8||BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(4))!=1||
            BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(2))!=message.Length)
            throw new IOException(I18n.Diagnostic("MiExpress SDK frame is invalid.", "c3c16ded6054"));
        return Parse(XiaomiLyraCrypto.Open(key,message[8..]));
    }
    private async Task Send(ushort kind,uint number,byte[][] fields,CancellationToken token)
    {
        byte[] message=Encode(kind,[Int(0,number),..fields]);
        byte[] raw=XiaomiLyraCrypto.Seal(key,Encode(1,Bytes(0,message)));
        if(raw.Length>ushort.MaxValue-8)throw new IOException(I18n.Diagnostic("MiExpress control message is too big.", "9d81337b80b2"));
        byte[] packet=new byte[8+raw.Length];packet[0]=0x82;packet[1]=0x58;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),(ushort)packet.Length);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4),1);
        raw.CopyTo(packet,8);
        await link.Send(packet,token).ConfigureAwait(false);
    }
    internal Task Event(ushort kind,CancellationToken token,params byte[][] fields)=>Send(kind,serial++,fields,token);
    internal async Task<Frame> ReadEvent(ushort kind,CancellationToken token)
    {
        var packet=await Packet(false,token).ConfigureAwait(false);
        if(packet.Kind!=1)throw new IOException(I18n.Diagnostic("MiExpress SDK data is expected.", "0a10c3c5dc55"));
        var result=Parse(packet.Value(0));
        if(result.Kind!=kind)throw new IOException(I18n.Diagnostic("Unexpected MiExpress event or cancellation.", "b27208eb4020"));
        return result;
    }
    internal async Task SendEnvelope(int tag,byte[] content,CancellationToken token)
    {
        byte[] encoded=Write(Integer(1,tag),Data(2,content),Integer(3,1));
        if(encoded.Length>1024*1024)throw new IOException(I18n.Diagnostic("MiExpress file offering is too large.", "abb376185628"));
        uint number=serial++;
        for(int offset=0;offset<encoded.Length;)
        {
            int length=Math.Min(48000,encoded.Length-offset);
            await Send(2,number,[Bytes(1,encoded.AsSpan(offset,length).ToArray()),Byte(2,(byte)(offset+length<encoded.Length?1:0))],token).ConfigureAwait(false);
            offset+=length;
        }
    }
    internal async Task<byte[]> ReadEnvelope(int tag,CancellationToken token)
    {
        using var output=new MemoryStream();
        uint? number=null;
        for(int part=0;part<64;part++)
        {
            var message=await ReadEvent(2,token).ConfigureAwait(false);
            uint current=message.Number(0);
            if(number.HasValue&&number!=current)throw new IOException(I18n.Diagnostic("MiExpress parts belong to different messages.", "d8e42171eb64"));
            number=current;
            byte[] data=message.Value(1);
            if(output.Length+data.Length>1024*1024)throw new IOException(I18n.Diagnostic("MiExpress control message is too big.", "9d81337b80b2"));
            output.Write(data);
            if(message.Number(2)==0)
            {
                var envelope=Read(output.ToArray(),1024*1024);
                if(envelope.Number(1)!=tag)throw new IOException(I18n.Diagnostic("MiExpress file offer was cancelled or answered differently.", "6e09ca3f0fc4"));
                return envelope.Bytes(2,false);
            }
        }
        throw new IOException(I18n.Diagnostic("MiExpress control message is not complete.", "6554024cad12"));
    }
    internal Task Flush(CancellationToken token)=>link.Flush(token);

    internal static async Task WriteChunk(Stream lane,byte[] mediaKey,uint id,long offset,byte[] data,CancellationToken token)
    {
        if(offset<0||data.Length>MaximumChunk-128)throw new IOException(I18n.Diagnostic("MiExpress file block is too large.", "cc2d03dc974a"));
        byte[] meta=Encode(256,Bytes(0,[]),Int(1,id),Long(2,offset),Int(3,(uint)data.Length));
        var plain=new byte[data.Length+meta.Length+2];
        data.CopyTo(plain,0);meta.CopyTo(plain,data.Length);
        BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(plain.Length-2),(ushort)meta.Length);
        byte[] sealedData=XiaomiLyraCrypto.Seal(mediaKey,plain);
        byte[] frame=new byte[10+sealedData.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(6),sealedData.Length);
        sealedData.AsSpan(0,12).CopyTo(frame.AsSpan(10));
        sealedData.AsSpan(sealedData.Length-16,16).CopyTo(frame.AsSpan(22));
        sealedData.AsSpan(12,sealedData.Length-28).CopyTo(frame.AsSpan(38));
        await HuaweiShareWire.Write(lane,frame,token,120).ConfigureAwait(false);
    }
    internal static async Task<Chunk?> ReadChunk(Stream lane,byte[] mediaKey,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(120));
        var token=timeout.Token;
        byte[] header=new byte[10];
        int got=await lane.ReadAsync(header.AsMemory(),token).ConfigureAwait(false);
        if(got==0)return null;
        await lane.ReadExactlyAsync(header.AsMemory(got),token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(6));
        if(length is <30 or >MaximumChunk)throw new IOException(I18n.Diagnostic("Invalid MiExpress file block length.", "37d6b95bc03d"));
        var data=new byte[length];
        await lane.ReadExactlyAsync(data,token).ConfigureAwait(false);
        byte[] sealedData=new byte[length];
        data.AsSpan(0,12).CopyTo(sealedData);
        data.AsSpan(28).CopyTo(sealedData.AsSpan(12));
        data.AsSpan(12,16).CopyTo(sealedData.AsSpan(length-16));
        byte[] plain=XiaomiLyraCrypto.Open(mediaKey,sealedData);
        if(plain.Length<2)throw new IOException(I18n.Diagnostic("MiExpress file block is incomplete.", "bc86f000a7c6"));
        int metadata=BinaryPrimitives.ReadUInt16BigEndian(plain.AsSpan(plain.Length-2));
        int payload=plain.Length-2-metadata;
        if(payload<0||metadata<18)throw new IOException(I18n.Diagnostic("MiExpress file block does not contain valid metadata.", "c68f0b449a4b"));
        var frame=Parse(plain.AsSpan(payload,metadata).ToArray());
        long offset=frame.Size(2);
        if(frame.Kind!=256||frame.Number(3)!=payload||offset<0)throw new IOException(I18n.Diagnostic("MiExpress file block does not fit its metadata.", "92a7f22042f7"));
        return new(frame.Number(1),offset,plain[..payload]);
    }
    public async ValueTask DisposeAsync()
    {
        await link.DisposeAsync().ConfigureAwait(false);
        CryptographicOperations.ZeroMemory(key);
    }
}
