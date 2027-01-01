using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record EmbeddedArtwork(byte[] Bytes,string Mime,string Source,int PictureType);
public sealed record MediaArtworkInfo(string Id,bool Found,string? Mime=null,string? Source=null,int Bytes=0);

// Read bounded embedded pictures directly from local media metadata. No decoder
// process, extracted file, URL or network connection is required.
internal static class MediaEmbeddedArtwork
{
    private const int PictureLimit=16*1024*1024;
    private const int TagLimit=32*1024*1024;
    private static readonly string[] Extensions=[".mp3",".aac",".flac",".m4a",".m4b",".mp4",".m4v",".mov",".ogg",".opus",".oga",".mkv",".mka",".webm",
        ".epub",".cbz",".cbr",".cb7",".fb2",".mobi",".azw",".azw3"];
    internal static bool Supports(string path)=>Extensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase)||
        Path.GetExtension(path).ToLowerInvariant() is (".prc" or ".pdb")&&LibraryReader.IsPalmTextContainer(path);
    internal static EmbeddedArtwork? Read(string path,CancellationToken token)
    {
        if(!Supports(path))return null;
        if(Path.GetExtension(path).ToLowerInvariant() is ".epub" or ".cbz" or ".cbr" or ".cb7" or ".fb2" or ".mobi" or ".azw" or ".azw3" or ".prc" or ".pdb")
        {
            using var reader=new LibraryReader(path,token);
            return reader.Cover(token) is {} cover?Picture(cover,reader.Format+" cover",3):null;
        }
        using var file=LocalShareFiles.Open(path,true);token.ThrowIfCancellationRequested();
        if(file.Length<4)return null;
        try
        {
            Span<byte> signature=stackalloc byte[4];file.ReadExactly(signature);file.Position=0;
            if(signature[..3].SequenceEqual("ID3"u8))
            {
                var picture=Id3(file,token);if(picture!=null)return picture;
                if(file.Length-file.Position>=4)
                {
                    long start=file.Position;file.ReadExactly(signature);file.Position=start;
                    if(signature.SequenceEqual("fLaC"u8))return Flac(file,token);
                }
                return null;
            }
            if(signature.SequenceEqual("fLaC"u8))return Flac(file,token);
            if(signature.SequenceEqual("OggS"u8))return Ogg(file,token);
            if(signature.SequenceEqual(new byte[]{0x1a,0x45,0xdf,0xa3}))return Matroska(file,token);
            return Path.GetExtension(path).ToLowerInvariant() is ".m4a" or ".m4b" or ".mp4" or ".m4v" or ".mov"?
                Mp4(file,token):null;
        }
        catch(Exception error)when(error is IOException or FormatException or ArgumentException or OverflowException){return null;}
    }
    private static EmbeddedArtwork? Picture(ReadOnlySpan<byte> bytes,string source,int type)
    {
        if(bytes.Length is <8 or >PictureLimit)return null;
        string? mime=bytes.StartsWith(new byte[]{0xff,0xd8,0xff})?"image/jpeg":
            bytes.StartsWith(new byte[]{137,80,78,71,13,10,26,10})?"image/png":
            bytes.StartsWith("BM"u8)?"image/bmp":
            bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)?"image/gif":null;
        return mime==null || !ValidDimensions(bytes,mime)?null:new(bytes.ToArray(),mime,source,type);
    }
    private static bool ValidDimensions(ReadOnlySpan<byte> bytes,string mime)
    {
        static bool Size(long width,long height)=>width is >0 and <=8192 && height is >0 and <=8192 && width*height<=32000000;
        switch(mime)
        {
            case "image/png":
                return bytes.Length>=24 && bytes.Slice(12,4).SequenceEqual("IHDR"u8) &&
                    Size(BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16,4)),BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20,4)));
            case "image/gif":
                return bytes.Length>=10 && Size(BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(6,2)),BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(8,2)));
            case "image/bmp":
                if(bytes.Length<26)return false;
                uint header=BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(14,4));
                if(header==12)return Size(BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(18,2)),BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(20,2)));
                return header>=40 && Size(BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(18,4)),Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(22,4))));
            case "image/jpeg":
                int offset=2;
                while(offset<bytes.Length-3 && bytes[offset++]==255)
                {
                    while(offset<bytes.Length && bytes[offset]==255)offset++;
                    if(offset>bytes.Length-3)return false;
                    int marker=bytes[offset++];
                    if(marker is 0xd9 or 0xda or 0)return false;
                    if(marker is 0x01 or >=0xd0 and <=0xd7)continue;
                    int length=BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset,2));
                    if(length<2 || length>bytes.Length-offset)return false;
                    if(marker is 0xc0 or 0xc1 or 0xc2 or 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xc9 or 0xca or 0xcb or 0xcd or 0xce or 0xcf)
                        return length>=8 && Size(BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset+5,2)),BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset+3,2)));
                    offset+=length;
                }
                return false;
            default:return false;
        }
    }
    private static bool Prefer(EmbeddedArtwork? current,EmbeddedArtwork candidate)=>current==null || current.PictureType!=3 && candidate.PictureType==3;
    private static int Synchsafe(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length!=4 || (bytes[0]|bytes[1]|bytes[2]|bytes[3])>=128)throw new FormatException(I18n.Diagnostic("Invalid ID3 size.", "56ac7d202855"));
        return (bytes[0]<<21)|(bytes[1]<<14)|(bytes[2]<<7)|bytes[3];
    }
    private static byte[] Unsync(ReadOnlySpan<byte> input)
    {
        var bytes=new byte[input.Length];int length=0;
        for(int i=0;i<input.Length;i++)
        {
            bytes[length++]=input[i];
            if(input[i]==255 && i+1<input.Length && input[i+1]==0)i++;
        }
        return bytes.AsSpan(0,length).ToArray();
    }
    private static EmbeddedArtwork? Id3(FileStream file,CancellationToken token)
    {
        var header=new byte[10];file.ReadExactly(header);
        int version=header[3],flags=header[5],size=Synchsafe(header.AsSpan(6,4));
        if(version is <2 or >4 || size<=0 || size>TagLimit || size>file.Length-file.Position)return null;
        var tag=new byte[size];file.ReadExactly(tag);
        if(version==4 && (flags&16)!=0 && file.Length-file.Position>=10)file.Position+=10;
        if(version==2 && (flags&64)!=0)return null;
        bool globalUnsync=(flags&128)!=0;
        if(globalUnsync && version<4)tag=Unsync(tag);
        var bytes=tag.AsSpan();int offset=0;
        if(version>=3 && (flags&64)!=0)
        {
            if(bytes.Length<4)return null;
            int sizeHeader=version==4?Synchsafe(bytes[..4]):checked((int)BinaryPrimitives.ReadUInt32BigEndian(bytes[..4])+4);
            if(sizeHeader<4 || sizeHeader>bytes.Length)return null;
            offset=sizeHeader;
        }
        EmbeddedArtwork? found=null;
        int headerSize=version==2?6:10,frames=0;
        while(offset<=bytes.Length-headerSize && ++frames<=10000)
        {
            token.ThrowIfCancellationRequested();
            var frame=bytes[offset..];
            if(frame[0]==0)break;
            bool art=version==2?frame[..3].SequenceEqual("PIC"u8):frame[..4].SequenceEqual("APIC"u8);
            int length=version switch
            {
                2=>(frame[3]<<16)|(frame[4]<<8)|frame[5],
                4=>Synchsafe(frame.Slice(4,4)),
                _=>checked((int)BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(4,4)))
            };
            if(length<0 || length>frame.Length-headerSize)break;
            if(art && length>5 && length<=PictureLimit+4096)
            {
                var content=frame.Slice(headerSize,length);bool permitted=true;
                if(version==3)
                {
                    int format=frame[9];permitted=(format&0xc0)==0;
                    if((format&32)!=0 && content.Length!=0)content=content[1..];
                }
                if(version==4)
                {
                    int format=frame[9];permitted=(format&12)==0;
                    if((format&64)!=0 && content.Length!=0)content=content[1..];
                    if((format&1)!=0)content=content.Length>=4?content[4..]:[];
                    if(globalUnsync || (format&2)!=0)content=Unsync(content);
                }
                if(permitted && ParseId3Picture(content,version) is {} picture && Prefer(found,picture))
                {found=picture;if(picture.PictureType==3)return picture;}
            }
            offset+=headerSize+length;
        }
        return found;
    }
    private static EmbeddedArtwork? ParseId3Picture(ReadOnlySpan<byte> value,int version)
    {
        if(value.Length<6 || value[0]>3)return null;
        int encoding=value[0],offset;
        if(version==2)offset=4;
        else
        {
            int mimeEnd=value[1..].IndexOf((byte)0);
            if(mimeEnd<0)return null;
            offset=mimeEnd+2;
        }
        if(offset>=value.Length)return null;
        int type=value[offset++];
        if(encoding is 1 or 2)
        {
            while(offset+1<value.Length && (value[offset]!=0 || value[offset+1]!=0))offset+=2;
            if(offset+1>=value.Length)return null;
            offset+=2;
        }
        else
        {
            int end=value[offset..].IndexOf((byte)0);
            if(end<0)return null;
            offset+=end+1;
        }
        return Picture(value[offset..],version==2?"ID3v2.2 PIC":"ID3 APIC",type);
    }
    private static uint Big(ReadOnlySpan<byte> input,ref int offset)
    {
        if(offset>input.Length-4)throw new FormatException(I18n.Diagnostic("Image metadata cut off.", "757a791cbc7b"));
        uint value=BinaryPrimitives.ReadUInt32BigEndian(input[offset..]);offset+=4;return value;
    }
    private static void Skip(ReadOnlySpan<byte> input,ref int offset,uint length)
    {if(length>(uint)(input.Length-offset))throw new FormatException(I18n.Diagnostic("Image metadata cut off.", "757a791cbc7b"));offset+=(int)length;}
    private static EmbeddedArtwork? FlacPicture(ReadOnlySpan<byte> data,string source)
    {
        int offset=0;uint type=Big(data,ref offset);
        uint mime=Big(data,ref offset);Skip(data,ref offset,mime);
        uint description=Big(data,ref offset);Skip(data,ref offset,description);
        Skip(data,ref offset,16);
        uint size=Big(data,ref offset);
        if(size>(uint)(data.Length-offset) || size>PictureLimit)return null;
        return Picture(data.Slice(offset,(int)size),source,type<=int.MaxValue?(int)type:0);
    }
    private static EmbeddedArtwork? Flac(FileStream file,CancellationToken token)
    {
        file.Position+=4;
        EmbeddedArtwork? found=null;Span<byte> header=stackalloc byte[4];
        for(int block=0;block<1024 && file.Length-file.Position>=4;block++)
        {
            token.ThrowIfCancellationRequested();file.ReadExactly(header);
            bool last=(header[0]&128)!=0;int type=header[0]&127,length=(header[1]<<16)|(header[2]<<8)|header[3];
            if(length>file.Length-file.Position)return found;
            if(type==6 && length<=PictureLimit+4096)
            {
                var data=new byte[length];file.ReadExactly(data);
                if(FlacPicture(data,"FLAC PICTURE") is {} image && Prefer(found,image))
                {found=image;if(image.PictureType==3)return image;}
            }
            else file.Position+=length;
            if(last)break;
        }
        return found;
    }
    private static int LittleLength(ReadOnlySpan<byte> bytes,ref int cursor)
    {
        if(cursor>bytes.Length-4)throw new FormatException(I18n.Diagnostic("Ogg comment cut off.", "341ef988d63c"));
        uint value=BinaryPrimitives.ReadUInt32LittleEndian(bytes[cursor..]);cursor+=4;
        if(value>int.MaxValue)throw new FormatException(I18n.Diagnostic("Ogg comment too big.", "3ae4315db0d3"));return (int)value;
    }
    private static EmbeddedArtwork? OggComment(byte[] packet,int offset)
    {
        var data=packet.AsSpan();int vendor=LittleLength(data,ref offset);
        Skip(data,ref offset,(uint)vendor);int count=LittleLength(data,ref offset);
        if(count>10000)return null;
        EmbeddedArtwork? found=null;
        for(int i=0;i<count;i++)
        {
            int length=LittleLength(data,ref offset);
            if(length>data.Length-offset)return found;
            var comment=data.Slice(offset,length);offset+=length;
            int equal=comment.IndexOf((byte)'=');
            if(equal is <1 or >64)continue;
            string field=Encoding.ASCII.GetString(comment[..equal]);
            if(!field.Equals("METADATA_BLOCK_PICTURE",StringComparison.OrdinalIgnoreCase) &&
                !field.Equals("COVERART",StringComparison.OrdinalIgnoreCase))continue;
            try
            {
                byte[] picture=Convert.FromBase64String(Encoding.ASCII.GetString(comment[(equal+1)..]));
                var image=field.Equals("COVERART",StringComparison.OrdinalIgnoreCase)?Picture(picture,"Vorbis COVERART",3):
                    FlacPicture(picture,"Vorbis METADATA_BLOCK_PICTURE");
                if(image!=null && Prefer(found,image)){found=image;if(image.PictureType==3)return found;}
            }
            catch(FormatException){}
        }
        return found;
    }
    private static EmbeddedArtwork? Ogg(FileStream file,CancellationToken token)
    {
        var streams=new Dictionary<uint,MemoryStream>();byte[] header=new byte[27];
        try
        {
            for(int page=0;page<1024 && file.Position<TagLimit && file.Length-file.Position>=27;page++)
            {
                token.ThrowIfCancellationRequested();file.ReadExactly(header);
                if(!header.AsSpan(0,4).SequenceEqual("OggS"u8)||header[4]!=0)return null;
                uint serial=BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(14,4));
                var sizes=new byte[header[26]];file.ReadExactly(sizes);
                if(!streams.TryGetValue(serial,out var packet))
                {if(streams.Count>=8)return null;streams[serial]=packet=new();}
                foreach(byte size in sizes)
                {
                    if(packet.Length+size>TagLimit)return null;
                    var body=new byte[size];file.ReadExactly(body);packet.Write(body);
                    if(size==255)continue;
                    byte[] data=packet.ToArray();packet.SetLength(0);packet.Position=0;
                    if(data.AsSpan().StartsWith("OpusTags"u8))return OggComment(data,8);
                    if(data.AsSpan().StartsWith(new byte[]{3,118,111,114,98,105,115}))return OggComment(data,7);
                }
            }
            return null;
        }
        finally{foreach(var packet in streams.Values)packet.Dispose();}
    }
    private static EmbeddedArtwork? Mp4(FileStream file,CancellationToken token)
    {
        int boxes=0;
        EmbeddedArtwork? Walk(long end,int state,int depth)
        {
            if(depth>8)return null;
            Span<byte> header=stackalloc byte[8];
            while(file.Position<=end-8 && ++boxes<=8192)
            {
                token.ThrowIfCancellationRequested();
                long start=file.Position;
                file.ReadExactly(header);
                ulong size=BinaryPrimitives.ReadUInt32BigEndian(header);string type=Encoding.ASCII.GetString(header[4..8]);
                if(size==1){file.ReadExactly(header);size=BinaryPrimitives.ReadUInt64BigEndian(header);}
                else if(size==0)size=(ulong)(end-start);
                if(size>(ulong)(end-start) || size<(ulong)(file.Position-start))return null;
                long limit=start+(long)size;
                if(state==4 && type=="data" && limit-file.Position>=8 && limit-file.Position-8<=PictureLimit)
                {
                    file.Position+=8;var data=new byte[(int)(limit-file.Position)];file.ReadExactly(data);
                    if(Picture(data,"MP4 covr",3) is {} picture)return picture;
                }
                int next=(state,type) switch{(0,"moov")=>1,(1,"udta")=>2,(1 or 2,"meta")=>3,(3,"ilst")=>5,(5,"covr")=>4,_=>-1};
                if(next>=0)
                {
                    if(type=="meta"){if(limit-file.Position<4)return null;file.Position+=4;}
                    if(Walk(limit,next,depth+1) is {} image)return image;
                }
                file.Position=limit;
            }
            return null;
        }
        return Walk(file.Length,0,0);
    }
    private static (ulong Id,long Size) Ebml(FileStream file,long end)
    {
        ulong Read(bool id,int maximum)
        {
            int first=file.ReadByte();if(first<=0)throw new FormatException(I18n.Diagnostic("Invalid EBML identifier.", "85aa16a0b6fe"));
            int length=1,marker=128;while((first&marker)==0){length++;marker>>=1;}
            if(length>maximum || file.Position>end-(length-1))throw new FormatException(I18n.Diagnostic("EBML identifier abbreviated.", "af64db4c1b4e"));
            ulong value=(uint)(id?first:first&(marker-1));
            for(int i=1;i<length;i++){int next=file.ReadByte();if(next<0)throw new EndOfStreamException();value=(value<<8)|(uint)next;}
            if(!id && value==((1UL<<(length*7))-1))return ulong.MaxValue;
            return value;
        }
        ulong id=Read(true,4),size=Read(false,8);
        if(size!=ulong.MaxValue && size>(ulong)(end-file.Position))throw new FormatException(I18n.Diagnostic("EBML element cut off.", "7cceac4e6357"));
        return (id,size==ulong.MaxValue?-1:(long)size);
    }
    private static EmbeddedArtwork? Matroska(FileStream file,CancellationToken token)
    {
        int entries=0;EmbeddedArtwork? found=null;
        void Walk(long end,int state,int depth)
        {
            if(depth>5)return;
            while(file.Position<end && ++entries<=8192 && found?.PictureType!=3)
            {
                token.ThrowIfCancellationRequested();
                var element=Ebml(file,end);
                long limit=element.Size<0?end:file.Position+element.Size;
                if(state==0 && element.Id==0x18538067){Walk(limit,1,depth+1);}
                else if(state==1 && element.Id==0x1941a469){Walk(limit,2,depth+1);}
                else if(state==2 && element.Id==0x61a7)
                {
                    string name="";byte[]? image=null;
                    while(file.Position<limit && ++entries<=8192)
                    {
                        var part=Ebml(file,limit);
                        if(part.Size<0)break;
                        long next=file.Position+part.Size;
                        if(part.Id==0x466e && part.Size<=1024)
                        {var bytes=new byte[(int)part.Size];file.ReadExactly(bytes);name=Encoding.UTF8.GetString(bytes);}
                        else if(part.Id==0x465c && part.Size<=PictureLimit)
                        {image=new byte[(int)part.Size];file.ReadExactly(image);}
                        file.Position=next;
                    }
                    if(image!=null)
                    {
                        string lower=name.ToLowerInvariant();
                        int type=lower is "cover.jpg" or "cover.png" or "cover.jpeg" || lower.StartsWith("cover.",StringComparison.Ordinal)?3:
                            lower.Contains("cover",StringComparison.Ordinal)?0:4;
                        if(Picture(image,"Matroska attachment",type) is {} picture && Prefer(found,picture))found=picture;
                    }
                }
                else if(element.Size<0)return;
                file.Position=limit;
            }
        }
        Walk(file.Length,0,0);return found;
    }
}
