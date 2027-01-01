using System.Globalization;
using System.Numerics;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private const int Kf8IndexLimit=20000;
    private sealed record Kf8Tag(byte Id,byte Width,byte Mask,int Control);
    private sealed record Kf8Entry(string Label,Dictionary<byte,uint[]> Tags)
    {
        internal uint Value(byte tag,int index=0)
        {
            if(!Tags.TryGetValue(tag,out var values)||index>=values.Length)throw new FormatException(I18n.Diagnostic("A KF8 index field is missing.", "e533d7f07bb2"));
            return values[index];
        }
    }
    private sealed record Kf8Value(Kf8Tag Tag,int Count,int Bytes);
    private readonly record struct Kf8Piece(int Offset,int Length);

    private static int Kf8Record(uint relative,int header,int textRecords,int count)
    {
        if(relative==uint.MaxValue)return -1;
        if(relative<=(uint)textRecords||(ulong)relative+(uint)header>=(uint)count)
            throw new FormatException(I18n.Diagnostic("Invalid KF8 metadata position.", "169a2c773c10"));
        return checked(header+(int)relative);
    }
    private static int Kf8Range(uint value,int limit,string label)
    {
        if(value>(uint)limit)throw new FormatException((I18n.Diagnostic("Invalid KF8 heading for:", "de95ff61c5d8") + " ")+label+".");
        return (int)value;
    }
    private Chapter[] Kf8Document(ReadOnlyMemory<byte> raw,byte[] header,int headerRecord,int textRecords,int count,uint imageBase,
        long[] offsets,Func<int,int,byte[]> record,uint codePage,CancellationToken token)
    {
        int htmlEnd=raw.Length;
        var flows=new List<ReadOnlyMemory<byte>>{raw};
        uint flowCount=MobiU32(header,0xc4);
        if(flowCount>1)
        {
            int id=Kf8Record(MobiU32(header,0xc0),headerRecord,textRecords,count);
            if(id<0)throw new FormatException(I18n.Diagnostic("KF8 flow directory is missing.", "f1b2afc7c85b"));
            byte[] flow=record(id,MaxMobiRecord);
            if(flow.Length<12||!flow.AsSpan(0,4).SequenceEqual("FDST"u8))throw new FormatException(I18n.Diagnostic("Invalid KF8 flow directory.", "8cb519275d2a"));
            int entries=Kf8Range(MobiU32(flow,8),4096,"Flows");
            if(entries<1||entries!=flowCount||flow.Length<12+entries*8)throw new FormatException(I18n.Diagnostic("Incomplete KF8 flow positions.", "8d308bd717bf"));
            int previous=0;flows.Clear();
            for(int i=0;i<entries;i++)
            {
                int start=Kf8Range(MobiU32(flow,12+i*8),raw.Length,"Flowbeginn"),end=Kf8Range(MobiU32(flow,16+i*8),raw.Length,"Flow end");
                if(start!=previous||end<start)throw new FormatException(I18n.Diagnostic("Overlapping KF8 flow positions.", "226f6ce430b3"));
                if(i==0)htmlEnd=end;
                flows.Add(raw.Slice(start,end-start));
                previous=end;
            }
        }
        string? ResolveFlow(string reference)
        {
            if(!reference.StartsWith("kindle:flow:",StringComparison.OrdinalIgnoreCase))return null;
            string id=reference[12..].Split('?',2)[0];
            if(!KindleNumber(id,out uint number)||number==0||number>=(uint)flows.Count)return null;
            var flow=flows[(int)number];
            if(flow.Length==0||flow.Length>MaxXml)return null;
            return DecodeMobi(flow.Span,codePage);
        }
        double? pageWidth=null,pageHeight=null;
        if(Kf8ExthText(header,122,codePage).Equals("true",StringComparison.OrdinalIgnoreCase))
        {
            var parts=Kf8ExthText(header,126,codePage).Split(['x','X','×'],StringSplitOptions.TrimEntries);
            if(parts.Length==2){pageWidth=ReaderLayoutCss.Length(parts[0],960,18);pageHeight=ReaderLayoutCss.Length(parts[1],1280,18);}
        }
        int skeleton=Kf8Record(MobiU32(header,0xfc),headerRecord,textRecords,count);
        int fragments=Kf8Record(MobiU32(header,0xf8),headerRecord,textRecords,count);
        var pages=new List<Chapter>();
        void Add(ReadOnlyMemory<byte> section)
        {
            token.ThrowIfCancellationRequested();
            if(section.Length>MaxXml)throw new FormatException(I18n.Diagnostic("A Kindle chapter is too big.", "88f11553a93e"));
            string html=DecodeMobi(section.Span,codePage);
            var text=HtmlDocument(html,token);
            var builder=new Kf8LayoutBuilder(ResolveFlow,
                (reference,kind,label)=>Kf8Resource(reference,kind,label,imageBase,headerRecord,textRecords,count,offsets,token),token);
            ReaderLayoutPage[] layoutPages;
            try{layoutPages=builder.Build(html,pageWidth,pageHeight);}
            catch(FormatException){layoutPages=[];}
            if(layoutPages.Length==0)
            {
                if(FindKf8Image(html,text,imageBase,headerRecord,textRecords,count,offsets,token) is {} image)
                    pages.Add(new("Image page "+(pages.Count+1),image,null,true));
                else pages.AddRange(text);
            }
            else
            {
                foreach(var layout in layoutPages)
                {
                    string title=text.FirstOrDefault()?.Title??"Side "+(pages.Count+1);
                    if(layout.Blocks is [ReaderLayoutBlock {Kind:"image",Resource:{} picture}]&&picture.Kind=="image")
                        pages.Add(new(title,picture.Id,null,true));
                    else pages.Add(new(title,null,layout.PlainText,false,layout));
                }
            }
            if(pages.Count>MaxPages)throw new FormatException(I18n.Diagnostic("The Kindle book contains too many pages.", "6efd51898769"));
        }
        if(skeleton<0)
        {
            if(fragments>=0)throw new FormatException(I18n.Diagnostic("KF8 fragment index without layout index.", "731fb91cb0bc"));
            Add(raw[..htmlEnd]);return pages.ToArray();
        }
        var layouts=ReadKf8Index(skeleton,count,record,token);
        Kf8Entry[] pieces=fragments<0?[]:ReadKf8Index(fragments,count,record,token);
        int nextFragment=0,previousEnd=0,work=0;
        for(int number=0;number<layouts.Length;number++)
        {
            token.ThrowIfCancellationRequested();
            var layout=layouts[number];
            int start=Kf8Range(layout.Value(6),htmlEnd,"Kapitelbeginn");
            int length=Kf8Range(layout.Value(6,1),htmlEnd-start,"Chapter length");
            int amount=Kf8Range(layout.Value(1),pieces.Length-nextFragment,"Fragments");
            if(start<previousEnd||length==0)throw new FormatException(I18n.Diagnostic("Overlapping KF8 chapter positions.", "15d4233cb926"));
            int source=start+length,assembled=length;
            var ranges=new List<Kf8Piece>{new(start,length)};
            for(int j=0;j<amount;j++)
            {
                var fragment=pieces[nextFragment++];
                if(fragment.Value(3)!=(uint)number||!uint.TryParse(fragment.Label,NumberStyles.None,CultureInfo.InvariantCulture,out uint absolute))
                    throw new FormatException(I18n.Diagnostic("KF8 fragment does not belong to the expected chapter.", "7f879bee1d63"));
                int size=Kf8Range(fragment.Value(6,1),htmlEnd-source,"Fragment length");
                if(absolute<(uint)start||absolute-start>(uint)assembled||size>MaxXml-assembled)
                    throw new FormatException(I18n.Diagnostic("Invalid KF8 fragment insertion.", "107695b0b2ab"));
                int insert=(int)absolute-start;
                InsertKf8Piece(ranges,insert,new(source,size),ref work);
                assembled+=size;source+=size;
            }
            previousEnd=source;
            if(assembled>MaxXml)throw new FormatException(I18n.Diagnostic("A Kindle chapter is too big.", "88f11553a93e"));
            var bytes=new byte[assembled];int target=0;
            foreach(var range in ranges)
            {
                raw.Slice(range.Offset,range.Length).CopyTo(bytes.AsMemory(target));target+=range.Length;
            }
            Add(bytes);
        }
        if(nextFragment!=pieces.Length)throw new FormatException(I18n.Diagnostic("Unallocated KF8 text fragments.", "2eeaa084fcdb"));
        return pages.ToArray();
    }
    private static string Kf8ExthText(byte[] header,uint wanted,uint codePage)
    {
        if(header.Length<132||(MobiU32(header,128)&0x40)==0)return "";
        uint mobiLength=MobiU32(header,20);
        if(mobiLength>header.Length-28)return "";
        int start=checked((int)mobiLength+16);
        if(!header.AsSpan(start,4).SequenceEqual("EXTH"u8))return "";
        uint length=MobiU32(header,start+4),count=MobiU32(header,start+8);
        if(length<12||length>header.Length-start||count>8192)return "";
        int offset=start+12,end=start+(int)length;
        for(int i=0;i<count;i++)
        {
            if(end-offset<8)return "";
            uint id=MobiU32(header,offset),size=MobiU32(header,offset+4);
            if(size<8||size>end-offset)return "";
            if(id==wanted&&size<=1024)return DecodeMobi(header.AsSpan(offset+8,(int)size-8),codePage).TrimEnd('\0').Trim();
            offset+=(int)size;
        }
        return "";
    }
    private static void InsertKf8Piece(List<Kf8Piece> pieces,int position,Kf8Piece fragment,ref int work)
    {
        if(fragment.Length==0)return;
        int remaining=position;
        for(int i=0;i<pieces.Count;i++)
        {
            if(++work>4_000_000)throw new FormatException(I18n.Diagnostic("KF8 fragment structure is too complex.", "a70c88567c92"));
            var item=pieces[i];
            if(remaining>item.Length){remaining-=item.Length;continue;}
            if(remaining==0)pieces.Insert(i,fragment);
            else if(remaining==item.Length)pieces.Insert(i+1,fragment);
            else
            {
                pieces[i]=new(item.Offset,remaining);
                pieces.InsertRange(i+1,[fragment,new Kf8Piece(item.Offset+remaining,item.Length-remaining)]);
            }
            return;
        }
        throw new FormatException(I18n.Diagnostic("The KF8 fragment position is outside the chapter.", "1c7c011b4008"));
    }
    private static Kf8Entry[] ReadKf8Index(int index,int recordCount,Func<int,int,byte[]> record,CancellationToken token)
    {
        byte[] meta=record(index,MaxMobiRecord);
        if(meta.Length<56||!meta.AsSpan(0,4).SequenceEqual("INDX"u8))throw new FormatException(I18n.Diagnostic("KF8 index header is missing.", "4c3c85b2e5d7"));
        int tagOffset=Kf8Range(MobiU32(meta,4),meta.Length,"TAGX");
        int sections=Kf8Range(MobiU32(meta,24),Math.Min(512,recordCount-index-1),"Index-Records");
        if(sections<1||tagOffset<56||meta.Length-tagOffset<12||!meta.AsSpan(tagOffset,4).SequenceEqual("TAGX"u8))
            throw new FormatException(I18n.Diagnostic("KF8 tag description is missing.", "a6ecbe96fc8f"));
        int tagBytes=Kf8Range(MobiU32(meta,tagOffset+4),meta.Length-tagOffset,"Day description");
        int controls=Kf8Range(MobiU32(meta,tagOffset+8),32,"Kontrollbytes");
        if(controls<1||tagBytes<12||(tagBytes-12)%4!=0||tagBytes>2048)throw new FormatException(I18n.Diagnostic("Invalid KF8 tag description.", "24033d4de564"));
        int control=0;var tags=new List<Kf8Tag>();
        for(int i=tagOffset+12;i<tagOffset+tagBytes;i+=4)
        {
            if(meta[i+3]==1){control++;continue;}
            if(control>=controls||meta[i+3]!=0||meta[i+1]==0||meta[i+2]==0)
                throw new FormatException(I18n.Diagnostic("Invalid KF8 control day.", "c001719cb1bb"));
            tags.Add(new(meta[i],meta[i+1],meta[i+2],control));
        }
        if(tags.Count==0)throw new FormatException(I18n.Diagnostic("Empty KF8 tag description.", "4299d36ffa81"));
        var result=new List<Kf8Entry>();
        long indexBytes=meta.Length;
        for(int n=1;n<=sections;n++)
        {
            token.ThrowIfCancellationRequested();
            byte[] part=record(index+n,MaxMobiRecord);
            indexBytes+=part.Length;
            if(indexBytes>32*1024*1024)throw new FormatException(I18n.Diagnostic("The KF8 index is too large.", "977eb55a1e1c"));
            if(part.Length<28||!part.AsSpan(0,4).SequenceEqual("INDX"u8))throw new FormatException(I18n.Diagnostic("KF8 index record is missing.", "6e4917645e7e"));
            int headerSize=Kf8Range(MobiU32(part,4),part.Length,"Indexheader");
            int table=Kf8Range(MobiU32(part,20),part.Length,"IDXT");
            int entries=Kf8Range(MobiU32(part,24),Kf8IndexLimit-result.Count,"Index records");
            if(table<headerSize||part.Length-table<4+entries*2||!part.AsSpan(table,4).SequenceEqual("IDXT"u8))
                throw new FormatException(I18n.Diagnostic("Invalid KF8 index list.", "e0f4e9a5c73a"));
            for(int i=0;i<entries;i++)
            {
                token.ThrowIfCancellationRequested();
                int begin=MobiU16(part,table+4+i*2),end=i==entries-1?table:MobiU16(part,table+6+i*2);
                if(begin<headerSize||end>table||end<=begin)throw new FormatException(I18n.Diagnostic("Invalid KF8 index entry.", "f1f9c2b06d70"));
                int label=part[begin],position=begin+1+label;
                if(end-position<controls)throw new FormatException(I18n.Diagnostic("Incomplete KF8 index entry.", "94fd70f96c95"));
                string name=Encoding.ASCII.GetString(part,begin+1,label);
                result.Add(new(name,ReadKf8Tags(part.AsSpan(position,end-position),controls,tags)));
            }
        }
        return result.ToArray();
    }
    private static Dictionary<byte,uint[]> ReadKf8Tags(ReadOnlySpan<byte> entry,int controls,List<Kf8Tag> tags)
    {
        int position=controls;
        var active=new List<Kf8Value>();
        foreach(var tag in tags)
        {
            int bits=entry[tag.Control]&tag.Mask;
            if(bits==0)continue;
            if(bits==tag.Mask&&BitOperations.PopCount((uint)tag.Mask)>1)
                active.Add(new(tag,0,Kf8Range(ReadKf8Number(entry,ref position),entry.Length-position,"Day data")));
            else
                active.Add(new(tag,(bits>>BitOperations.TrailingZeroCount((uint)tag.Mask))*tag.Width,0));
        }
        var values=new Dictionary<byte,uint[]>();
        foreach(var item in active)
        {
            if(item.Count>1024||item.Bytes>entry.Length-position)throw new FormatException(I18n.Diagnostic("KF8 tag data is too large.", "2c823a4c4205"));
            var decoded=new List<uint>();
            if(item.Count>0)
            {
                for(int j=0;j<item.Count;j++)decoded.Add(ReadKf8Number(entry,ref position));
            }
            else
            {
                int end=position+item.Bytes;
                while(position<end)
                {
                    if(decoded.Count>=1024)throw new FormatException(I18n.Diagnostic("KF8 tag contains too many values.", "84a9db9e8e1d"));
                    decoded.Add(ReadKf8Number(entry[..end],ref position));
                }
                if(decoded.Count%item.Tag.Width!=0)throw new FormatException(I18n.Diagnostic("Incomplete KF8 tag group.", "5b11420d3d49"));
            }
            if(!values.TryAdd(item.Tag.Id,decoded.ToArray()))throw new FormatException(I18n.Diagnostic("Double KF8 index entry.", "65bb8bc04e1f"));
        }
        return values;
    }
    private static uint ReadKf8Number(ReadOnlySpan<byte> bytes,ref int position)
    {
        uint value=0;
        for(int i=0;i<5&&position<bytes.Length;i++)
        {
            byte next=bytes[position++];
            if(value>(uint.MaxValue>>7))throw new FormatException(I18n.Diagnostic("KF8 numerical value exceeds 32 bits.", "82bd74ae2a3c"));
            value=(value<<7)|(uint)(next&127);
            if((next&128)!=0)return value;
        }
        throw new FormatException(I18n.Diagnostic("Incomplete KF8 numerical value.", "25a88c63f3e5"));
    }
    private string? FindKf8Image(string html,Chapter[] text,uint imageBase,int headerRecord,int textRecords,int count,long[] offsets,CancellationToken token)
    {
        if(imageBase==uint.MaxValue)return null;
        string? reference=null;string alt="";
        for(int position=0;position<html.Length;)
        {
            token.ThrowIfCancellationRequested();
            int open=html.IndexOf('<',position);
            if(open<0)break;
            if(html.AsSpan(open).StartsWith("<!--",StringComparison.Ordinal))
            {
                int endComment=html.IndexOf("-->",open+4,StringComparison.Ordinal);
                if(endComment<0)break;
                position=endComment+3;continue;
            }
            if(!HtmlTag(html,open,out int end,out string name,out bool closing,out string attributes))
            {position=open+1;continue;}
            position=end+1;
            if(closing||name is not ("img" or "image"))continue;
            if(reference!=null)return null;
            reference=TitleAttribute(attributes,name=="img"?"src":"xlink:href",256);
            if(reference.Length==0&&name=="image")reference=TitleAttribute(attributes,"href",256);
            alt=TitleAttribute(attributes,"alt",300);
        }
        if(reference==null||!reference.StartsWith("kindle:embed:",StringComparison.OrdinalIgnoreCase)||
            text.Any(chapter=>chapter.Text?.Trim() is {Length:>0} value&&value!="["+alt+"]"))return null;
        string id=reference[13..].Split('?',2)[0];
        if(id.Length is <1 or >6)return null;
        uint number=0;
        foreach(char ch in id)
        {
            char upper=char.ToUpperInvariant(ch);
            int digit=ch is >= '0' and <= '9'?ch-'0':upper is >= 'A' and <= 'V'?upper-'A'+10:-1;
            if(digit is <0 or >31)return null;
            number=checked(number*32+(uint)digit);
        }
        if(number==0||(ulong)imageBase+number-1>=(uint)count)return null;
        int index=checked((int)(imageBase+number-1));
        if(index>=headerRecord&&index<=headerRecord+textRecords)return null;
        long length=offsets[index+1]-offsets[index];
        if(length<12||length>MaxImage)return null;
        file.Position=offsets[index];Span<byte> signature=stackalloc byte[12];file.ReadExactly(signature);
        if(!signature.StartsWith(new byte[]{255,216,255})&&!signature.StartsWith(new byte[]{137,80,78,71,13,10,26,10})&&
            !signature.StartsWith("GIF87a"u8)&&!signature.StartsWith("GIF89a"u8)&&
            !(signature.StartsWith("RIFF"u8)&&signature[8..].SequenceEqual("WEBP"u8)))return null;
        string key="kf8:"+index.ToString(CultureInfo.InvariantCulture);
        mobiImages[key]=(offsets[index],(int)length);return key;
    }
}
