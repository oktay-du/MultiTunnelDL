using System.Buffers.Binary;
using System.Globalization;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private sealed record Kf8MediaRange(long Offset,long Length,string Format);
    private readonly Dictionary<string,Kf8MediaRange> mobiMedia=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(long Offset,int Length,int Decoded)> mobiFonts=new(StringComparer.Ordinal);

    private static bool KindleNumber(string text,out uint number)
    {
        number=0;
        if(text.Length is <1 or >6)return false;
        foreach(char ch in text)
        {
            char upper=char.ToUpperInvariant(ch);
            int digit=ch is >= '0' and <= '9'?ch-'0':upper is >= 'A' and <= 'V'?upper-'A'+10:-1;
            if(digit is <0 or >31)return false;
            number=checked(number*32+(uint)digit);
        }
        return true;
    }
    private ReaderLayoutResource? Kf8Resource(string reference,string kind,string label,uint imageBase,int headerRecord,
        int textRecords,int count,long[] offsets,CancellationToken token)
    {
        if(imageBase==uint.MaxValue||reference.Length>512)return null;
        uint number;
        if(reference.StartsWith("kindle:embed:",StringComparison.OrdinalIgnoreCase))
        {
            if(!KindleNumber(reference[13..].Split('?',2)[0],out number))return null;
        }
        else if(reference.StartsWith("mobi:record:",StringComparison.Ordinal))
        {
            if(!uint.TryParse(reference[12..],NumberStyles.None,CultureInfo.InvariantCulture,out number))return null;
        }
        else return null;
        if(number==0||(ulong)imageBase+number-1>=(uint)count)return null;
        int index=checked((int)(imageBase+number-1));
        if(index>=headerRecord&&index<=headerRecord+textRecords)return null;
        long length=offsets[index+1]-offsets[index],start=offsets[index];
        if(length<12||length>256L*1024*1024)return null;
        token.ThrowIfCancellationRequested();
        byte[] prefix=new byte[(int)Math.Min(length,64)];file.Position=start;file.ReadExactly(prefix);
        ReadOnlySpan<byte> head=prefix;
        if(kind=="image"&&length<=MaxImage)
        {
            string? type=ImageFormat(head);
            if(type==null)return null;
            string key="kf8:"+index.ToString(CultureInfo.InvariantCulture);
            mobiImages[key]=(start,(int)length);
            return new(key,"image",type,length,label.Length==0?"Picture":label);
        }
        if(kind=="font")
        {
            if(length>ReaderEmbeddedFont.MaximumRecord||!ReaderEmbeddedFont.TryHeader(head,(int)length,out int decoded))return null;
            string key="kf8-font:"+index.ToString(CultureInfo.InvariantCulture);
            mobiFonts[key]=(start,(int)length,decoded);
            return new(key,"font","sfnt",decoded,label);
        }
        if(kind is not ("audio" or "video"))return null;
        if(head.StartsWith("AUDI"u8)||head.StartsWith("VIDE"u8))
        {
            bool audio=head.StartsWith("AUDI"u8);
            if(audio!=(kind=="audio"))return null;
            uint payload=BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
            if(payload<8||payload>=length-12)return null;
            start+=payload;length-=payload;
            prefix=new byte[(int)Math.Min(length,64)];file.Position=start;file.ReadExactly(prefix);
            head=prefix;
        }
        string? format=MediaFormat(head,kind);
        if(format==null)return null;
        string mediaKey="kf8-media:"+index.ToString(CultureInfo.InvariantCulture);
        mobiMedia[mediaKey]=new(start,length,format);
        return new(mediaKey,kind,format,length,label.Length==0?(kind=="audio"?"Embedded clay":"Embedded video"):label);
    }
    private static string? ImageFormat(ReadOnlySpan<byte> bytes)
    {
        if(bytes.StartsWith(new byte[]{255,216,255}))return "jpeg";
        if(bytes.StartsWith(new byte[]{137,80,78,71,13,10,26,10}))return "png";
        if(bytes.StartsWith("GIF87a"u8)||bytes.StartsWith("GIF89a"u8))return "gif";
        if(bytes.StartsWith("BM"u8))return "bmp";
        return bytes.Length>=12&&bytes.StartsWith("RIFF"u8)&&bytes.Slice(8,4).SequenceEqual("WEBP"u8)?"webp":null;
    }
    private static string? MediaFormat(ReadOnlySpan<byte> bytes,string kind)
    {
        if(bytes.Length<12)return null;
        if(bytes.Slice(4,4).SequenceEqual("ftyp"u8))return kind=="audio"?"m4a":"mp4";
        if(bytes.StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3}))return "webm";
        if(bytes.StartsWith("OggS"u8))return "ogg";
        if(kind=="video")
            return bytes.StartsWith(new byte[]{0,0,1,0xba})||bytes.StartsWith(new byte[]{0,0,1,0xb3})?"mpeg":null;
        if(bytes.StartsWith("ID3"u8)||bytes[0]==255&&(bytes[1]&0xe0)==0xe0&&(bytes[1]&6)==2)return "mp3";
        if(bytes[0]==255&&(bytes[1]&0xf6)==0xf0)return "aac";
        if(bytes.StartsWith("fLaC"u8))return "flac";
        return bytes.StartsWith("RIFF"u8)&&bytes.Slice(8,4).SequenceEqual("WAVE"u8)?"wav":null;
    }
    private ReaderLayoutResource SelectedLayoutResource(int index,string id)
    {
        if(index<0||index>=chapters.Length||chapters[index].Layout==null)
            throw new FormatException(I18n.Diagnostic("No designed book page selected.", "51fc2eccdfda"));
        return chapters[index].Layout!.Blocks.Select(block=>block.Resource)
            .FirstOrDefault(item=>item?.Id==id)??throw new FormatException(I18n.Diagnostic("The resource does not belong to the selected book page.", "3a582119c8dd"));
    }
    internal ReaderEmbeddedFontData LayoutFont(int index,ReaderLayoutFont face,CancellationToken token)
    {
        lock(sync)
        {
            if(index<0||index>=chapters.Length||chapters[index].Layout?.Fonts is not {} fonts||
                !fonts.Contains(face)||!mobiFonts.TryGetValue(face.Resource.Id,out var range))
                throw new FormatException(I18n.Diagnostic("The embedded font does not belong to the selected book page.", "965c59de65a2"));
            token.ThrowIfCancellationRequested();
            file.Position=range.Offset;byte[] data=new byte[range.Length];
            for(int offset=0;offset<data.Length;)
            {
                token.ThrowIfCancellationRequested();int size=file.Read(data,offset,Math.Min(65536,data.Length-offset));
                if(size==0)throw new EndOfStreamException(I18n.Diagnostic("Incomplete Kindle font record.", "c42a26c2a0ed"));
                offset+=size;
            }
            return ReaderEmbeddedFont.Decode(face,data,range.Decoded,token);
        }
    }
    internal byte[] LayoutImage(int index,string id,CancellationToken token)
    {
        lock(sync)
        {
            var resource=SelectedLayoutResource(index,id);
            if(resource.Kind!="image"||!mobiImages.TryGetValue(id,out var range))throw new FormatException(I18n.Diagnostic("No embedded image file.", "17bcfb0b423f"));
            token.ThrowIfCancellationRequested();file.Position=range.Offset;
            var bytes=new byte[range.Length];
            for(int position=0;position<bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count=file.Read(bytes,position,Math.Min(65536,bytes.Length-position));
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("Incomplete book picture.", "bd57824e534b"));
                position+=count;
            }
            return bytes;
        }
    }
    internal ReaderLayoutResource LayoutMedia(int index,string id)
    {
        lock(sync)
        {
            var resource=SelectedLayoutResource(index,id);
            if(resource.Kind is not ("audio" or "video")||!mobiMedia.ContainsKey(id))
                throw new FormatException(I18n.Diagnostic("No embedded sound or video file.", "b97bd0b87af5"));
            return resource;
        }
    }
    internal ReaderMediaStream OpenLayoutMedia(int index,string id,CancellationToken token)
    {
        lock(sync)
        {
            var resource=SelectedLayoutResource(index,id);
            if(resource.Kind is not ("audio" or "video")||!mobiMedia.TryGetValue(id,out var range))
                throw new FormatException(I18n.Diagnostic("No embedded sound or video file.", "b97bd0b87af5"));
            TvLibrary.Require();token.ThrowIfCancellationRequested();
            var input=LocalShareFiles.Open(file.Name,true);
            try
            {
                if(input.Length!=Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=Modified)
                    throw new IOException(I18n.Diagnostic("The book has been changed.", "e63ff7578a10"));
                return new ReaderMediaStream(input,range.Offset,range.Length,Storage.Root,token);
            }
            catch{input.Dispose();throw;}
        }
    }
}
