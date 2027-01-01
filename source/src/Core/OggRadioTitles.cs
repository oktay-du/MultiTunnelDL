using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// Inspect Ogg headers without altering the bytes delivered to the decoder or recorder.
// A chained logical stream can announce a new artist/title.
internal sealed class OggRadioTitles : IDisposable
{
    private const int MaximumHeader=1024*1024;
    private readonly byte[] page=new byte[27+255+255*255];
    private readonly Dictionary<uint,LogicalStream> streams=new();
    private readonly Action<long,string> publish;
    private int used,required=27;
    private long offset,pageOffset;
    private bool stopped;
    private string? previous;
    private static readonly uint[] CrcTable=CreateCrcTable();

    private sealed class LogicalStream : IDisposable
    {
        internal uint Sequence;
        internal int Codec;
        internal bool Done;
        internal readonly MemoryStream Packet=new();
        public void Dispose()=>Packet.Dispose();
    }
    internal OggRadioTitles(Action<long,string> publish)=>this.publish=publish;

    internal void Append(ReadOnlySpan<byte> data)
    {
        while(!stopped && data.Length>0)
        {
            int count=Math.Min(required-used,data.Length);
            data[..count].CopyTo(page.AsSpan(used));
            used+=count;offset+=count;data=data[count..];
            if(used!=required)continue;
            if(required==27)
            {
                if(!page.AsSpan(0,4).SequenceEqual("OggS"u8)||page[4]!=0||(page[5]&~7)!=0)
                {
                    stopped=true;Dispose();return;
                }
                required+=page[26];
                if(required>used)continue;
            }
            int header=27+page[26];
            if(required==header)
            {
                for(int i=27;i<header;i++)required+=page[i];
                if(required>used)continue;
            }
            ReadPage(page.AsSpan(0,used));
            pageOffset=offset;used=0;required=27;
        }
    }

    private void ReadPage(ReadOnlySpan<byte> data)
    {
        uint serial=BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        uint sequence=BinaryPrimitives.ReadUInt32LittleEndian(data[18..]);
        byte flags=data[5];
        if(BinaryPrimitives.ReadUInt32LittleEndian(data[22..])!=Checksum(data))
        {
            Remove(serial);
            return;
        }
        if((flags&2)!=0)
        {
            Remove(serial);
            if(sequence!=0||(flags&1)!=0||streams.Count>=8)return;
            streams.Add(serial,new LogicalStream());
        }
        if(!streams.TryGetValue(serial,out var stream))return;
        if(stream.Sequence!=sequence)
        {
            Remove(serial);
            return;
        }
        stream.Sequence=unchecked(sequence+1);
        if(!stream.Done)
        {
            if(((flags&1)!=0)!=(stream.Packet.Length>0))
            {
                Remove(serial);
                return;
            }
            int position=27+data[26];
            foreach(byte lace in data.Slice(27,data[26]))
            {
                if(stream.Packet.Length+lace>MaximumHeader)
                {
                    stream.Done=true;
                    stream.Packet.SetLength(0);
                    stream.Packet.Capacity=0;
                    break;
                }
                stream.Packet.Write(data.Slice(position,lace));
                position+=lace;
                if(lace==255)continue;
                ReadPacket(stream,stream.Packet.GetBuffer().AsSpan(0,checked((int)stream.Packet.Length)));
                stream.Packet.SetLength(0);
                if(stream.Done){stream.Packet.Capacity=0;break;}
            }
        }
        if((flags&4)!=0)Remove(serial);
    }

    private void ReadPacket(LogicalStream stream,ReadOnlySpan<byte> packet)
    {
        if(stream.Codec==0)
        {
            // The identification packet must precede comments.
            if(packet.Length>=19&&packet.StartsWith("OpusHead"u8))stream.Codec=1;
            else if(packet.Length>=30&&packet[0]==1&&packet[1..].StartsWith("vorbis"u8))stream.Codec=2;
            else if(packet.Length>=51&&packet[0]==0x7f&&packet[1..].StartsWith("FLAC"u8)&&packet[5]==1)
                stream.Codec=3;
            else stream.Done=true;
            return;
        }
        ReadOnlySpan<byte> comments;
        bool framing=stream.Codec==2;
        switch(stream.Codec)
        {
            case 1:
                stream.Done=true;
                if(!packet.StartsWith("OpusTags"u8))return;
                comments=packet[8..];
                break;
            case 2:
                stream.Done=true;
                if(packet.Length<7||packet[0]!=3||!packet[1..].StartsWith("vorbis"u8))return;
                comments=packet[7..];
                break;
            default:
                // Each subsequent Ogg FLAC header contains one metadata block.
                if(packet.Length<4){stream.Done=true;return;}
                int size=(packet[1]<<16)|(packet[2]<<8)|packet[3];
                if(size!=packet.Length-4){stream.Done=true;return;}
                if((packet[0]&127)!=4){stream.Done=(packet[0]&128)!=0;return;}
                stream.Done=true;
                comments=packet[4..];
                break;
        }
        var title=CommentTitle(comments,framing);
        if(title==null||title==previous)return;
        previous=title;
        publish(pageOffset,title);
    }

    internal static string? CommentTitle(ReadOnlySpan<byte> data,bool framing)
    {
        int position=0;
        if(!ReadVector(data,ref position,out _)||data.Length-position<4)return null;
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
        position+=4;
        if(count>16384||count>(uint)((data.Length-position)/4))return null;
        string? title=null,artist=null;
        for(int i=0;i<count;i++)
        {
            if(!ReadVector(data,ref position,out var entry))return null;
            int eq=entry.IndexOf((byte)'=');
            if(eq<=0||eq>32||entry.Length-eq>4096)continue;
            var key=Encoding.ASCII.GetString(entry[..eq]);
            if(!key.Equals("TITLE",StringComparison.OrdinalIgnoreCase)&&
                !key.Equals("ARTIST",StringComparison.OrdinalIgnoreCase))continue;
            string value;
            try{value=new UTF8Encoding(false,true).GetString(entry[(eq+1)..]);}
            catch(DecoderFallbackException){continue;}
            value=TvLibrary.Title(value,240);
            if(value.Length==0)continue;
            if(key.Equals("TITLE",StringComparison.OrdinalIgnoreCase))title??=value;
            else artist??=value;
        }
        if(framing&&(position==data.Length||(data[position]&1)==0))return null;
        if(title==null)return null;
        return TvLibrary.Title(artist==null?title:artist+" – "+title,240);
    }
    private static bool ReadVector(ReadOnlySpan<byte> data,scoped ref int position,out ReadOnlySpan<byte> value)
    {
        value=default;
        if(data.Length-position<4)return false;
        uint length=BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
        position+=4;
        if(length>(uint)(data.Length-position))return false;
        value=data.Slice(position,(int)length);position+=(int)length;
        return true;
    }
    private static uint[] CreateCrcTable()
    {
        var table=new uint[256];
        for(uint n=0;n<256;n++)
        {
            uint value=n<<24;
            for(int bit=0;bit<8;bit++)value=(value<<1)^((value&0x80000000)!=0?0x04c11db7u:0);
            table[n]=value;
        }
        return table;
    }
    internal static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint crc=0;
        for(int i=0;i<data.Length;i++)
        {
            byte value=i is >=22 and <26?(byte)0:data[i];
            crc=(crc<<8)^CrcTable[(byte)((crc>>24)^value)];
        }
        return crc;
    }
    private void Remove(uint serial)
    {
        if(streams.Remove(serial,out var stream))stream.Dispose();
    }
    public void Dispose()
    {
        stopped=true;
        foreach(var stream in streams.Values)stream.Dispose();
        streams.Clear();
    }
}
