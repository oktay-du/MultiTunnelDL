using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private const int MaxMobiRecord=1024*1024;
    private static ushort MobiU16(ReadOnlySpan<byte> data,int offset)=>BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    private static uint MobiU32(ReadOnlySpan<byte> data,int offset)=>BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
    internal static bool IsPalmTextContainer(string path)
    {
        // The .pdb extension is also used by debugger symbols. Inspect only
        // the fixed Palm database signature before classifying the local file.
        try
        {
            using var stream=LocalShareFiles.Open(path,true);
            if(stream.Length<78)return false;
            Span<byte> header=stackalloc byte[78];stream.ReadExactly(header);
            return header.Slice(60,8).SequenceEqual("BOOKMOBI"u8)||header.Slice(60,8).SequenceEqual("TEXtREAd"u8);
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {return false;}
    }

    private Chapter[] MobiDocument(CancellationToken token)
    {
        if(file.Length<86||file.Length>512L*1024*1024)throw new FormatException(I18n.Diagnostic("Invalid or too large MOBI/PalmDOC file.", "110cdfdc7824"));
        byte[] fileHeader=new byte[78];file.Position=0;file.ReadExactly(fileHeader);
        bool mobi=fileHeader.AsSpan(60,8).SequenceEqual("BOOKMOBI"u8);
        bool plain=fileHeader.AsSpan(60,8).SequenceEqual("TEXtREAd"u8);
        if(!mobi&&!plain)throw new FormatException(I18n.Diagnostic("No MOBI or PalmDOC text containers.", "717167ec2c63"));
        int count=MobiU16(fileHeader,76);
        if(count is <2 or >20000||78L+count*8>file.Length)throw new FormatException(I18n.Diagnostic("Invalid Palm Records Directory.", "27742b5d67b4"));
        byte[] index=new byte[count*8];file.ReadExactly(index);
        var offsets=new long[count+1];
        for(int i=0;i<count;i++)
        {
            offsets[i]=MobiU32(index,8*i);
            if(offsets[i]<78L+index.Length||offsets[i]>=file.Length||i>0&&offsets[i]<=offsets[i-1])
                throw new FormatException(I18n.Diagnostic("Invalid record position in the book.", "def7c36c5fb0"));
        }
        offsets[count]=file.Length;
        byte[] Record(int pos,int maximum)
        {
            token.ThrowIfCancellationRequested();
            if(pos<0||pos>=count||offsets[pos+1]-offsets[pos]>maximum)
                throw new FormatException(I18n.Diagnostic("A MOBI record is invalid or too large.", "7d5e97e85518"));
            var bytes=new byte[checked((int)(offsets[pos+1]-offsets[pos]))];
            file.Position=offsets[pos];file.ReadExactly(bytes);return bytes;
        }
        byte[] header=Record(0,MaxXml);
        if(header.Length<16)throw new FormatException(I18n.Diagnostic("PalmDOC header is missing.", "06c14767b47d"));
        int headerRecord=0;uint originalResource=uint.MaxValue,originalCover=uint.MaxValue;
        int originalTextCount=MobiU16(header,8);
        if(mobi&&header.Length>=132&&header.AsSpan(16,4).SequenceEqual("MOBI"u8)&&MobiU32(header,36)<8)
        {
            originalResource=MobiU32(header,108);
            originalCover=MobiExthNumber(header,201);
            uint declared=MobiExthNumber(header,121);
            // The hybrid boundary is a dedicated eight-byte record. Inspect
            // that exact record before selecting a second MOBI header.
            var candidates=new List<int>();
            if(declared>0&&declared<(uint)count)
            {
                candidates.Add((int)declared-1);candidates.Add((int)declared);
            }
            for(int i=originalTextCount+1;i<count-1;i++)
                if(offsets[i+1]-offsets[i]==8&&(declared==uint.MaxValue||i!=(long)declared-1&&i!=declared))candidates.Add(i);
            foreach(int boundary in candidates)
            {
                if(boundary<=originalTextCount||boundary>=count-1||offsets[boundary+1]-offsets[boundary]!=8||
                    !Record(boundary,8).AsSpan().SequenceEqual("BOUNDARY"u8))continue;
                var next=Record(boundary+1,MaxXml);
                if(next.Length<0x108||!next.AsSpan(16,4).SequenceEqual("MOBI"u8)||MobiU32(next,36)!=8)continue;
                headerRecord=boundary+1;header=next;break;
            }
        }
        int compression=MobiU16(header,0);
        uint declaredLength=MobiU32(header,4);
        int textCount=MobiU16(header,8),recordSize=MobiU16(header,10);
        bool kf8=mobi&&header.Length>=40&&MobiU32(header,36)==8;
        int textLimit=kf8?32*1024*1024:MaxXml;
        if(declaredLength==0||declaredLength>textLimit||textCount<=0||headerRecord+textCount>=count||recordSize is <1 or >65535)
            throw new FormatException(I18n.Diagnostic("Invalid text size in the book.", "683c1a3367b4"));
        if(mobi&&MobiU16(header,12)!=0)throw new ArchivePasswordException(I18n.Diagnostic("The MOBI text is encrypted.", "8dac55db41e7"));
        if(compression is not (1 or 2 or 17480)||!mobi&&compression==17480)
            throw new FormatException(I18n.Diagnostic("This MOBI compression is not yet available in the integrated reader.", "3532ce861260"));
        uint codePage=1252,firstImage=uint.MaxValue,coverOffset=uint.MaxValue;
        ushort flags=0;
        MobiHuffDictionary? huff=null;
        string title=TvLibrary.Title(DecodeMobi(fileHeader.AsSpan(0,32),1252).TrimEnd('\0'),180);
        string author="",description="",publisher="",subject="",date="",language="",identifier="";
        if(mobi)
        {
            if(header.Length<132||!header.AsSpan(16,4).SequenceEqual("MOBI"u8))
                throw new FormatException(I18n.Diagnostic("MOBI header is missing.", "e2cec0079508"));
            uint mobiLength=MobiU32(header,20),version=MobiU32(header,36);
            if(mobiLength<116||mobiLength>header.Length-16||version>8||version==8&&mobiLength+16<0x108)
                throw new FormatException(I18n.Diagnostic("This Kindle layout version requires an advanced KF8 reader.", "9e5db73a2bcb"));
            codePage=MobiU32(header,28);
            if(codePage is not (1252 or 65001))throw new FormatException(I18n.Diagnostic("Unknown MOBI text coding.", "dd99edd878f7"));
            uint titleOffset=MobiU32(header,84),titleLength=MobiU32(header,88);
            if(titleOffset<(uint)header.Length&&titleLength<=4096&&titleLength<=(uint)header.Length-titleOffset)
            {
                string longTitle=TvLibrary.Title(DecodeMobi(header.AsSpan((int)titleOffset,(int)titleLength),codePage),180);
                if(longTitle.Length>0)title=longTitle;
            }
            uint locale=MobiU32(header,92);
            if(locale>0&&locale<=ushort.MaxValue)
            {
                try{language=CultureInfo.GetCultureInfo((int)locale).TwoLetterISOLanguageName;}
                catch(CultureNotFoundException){}
            }
            uint relativeImage=MobiU32(header,108);
            if(relativeImage!=uint.MaxValue&&(ulong)relativeImage+(uint)headerRecord<(uint)count)
                firstImage=relativeImage+(uint)headerRecord;
            if(headerRecord>0&&originalResource!=uint.MaxValue&&originalResource>(uint)originalTextCount&&originalResource<(uint)headerRecord)
                firstImage=originalResource;
            if(mobiLength>=228&&header.Length>=244&&version>=5)flags=MobiU16(header,242);
            if(compression==17480)
            {
                uint first=MobiU32(header,112),records=MobiU32(header,116);
                if(first<=(uint)textCount||records is <2 or >128||(ulong)headerRecord+first+records>(ulong)count)
                    throw new FormatException(I18n.Diagnostic("The HUFF/CDIC records are missing.", "c69c996b8302"));
                int huffStart=headerRecord+(int)first;
                huff=new MobiHuffDictionary(Record(huffStart,MaxMobiRecord),
                    Enumerable.Range(huffStart+1,(int)records-1).Select(pos=>Record(pos,MaxMobiRecord)),token);
            }
            int exth=checked((int)mobiLength+16);
            if((MobiU32(header,128)&0x40)!=0)
            {
                if(header.Length-exth<12||!header.AsSpan(exth,4).SequenceEqual("EXTH"u8))
                    throw new FormatException(I18n.Diagnostic("Invalid MOBI metadata header.", "4aa607a73f4d"));
                uint length=MobiU32(header,exth+4),entries=MobiU32(header,exth+8);
                if(length<12||length>header.Length-exth||entries>8192)
                    throw new FormatException(I18n.Diagnostic("Invalid MOBI metadata size.", "c1ff01e3e847"));
                int position=exth+12,end=exth+(int)length;
                for(int i=0;i<entries;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if(end-position<8)throw new FormatException(I18n.Diagnostic("Incomplete MOBI metadata.", "154a52f78d7d"));
                    uint type=MobiU32(header,position),size=MobiU32(header,position+4);
                    if(size<8||size>end-position)throw new FormatException(I18n.Diagnostic("Invalid MOBI metadata field.", "4bfed7a93167"));
                    var value=header.AsSpan(position+8,(int)size-8);
                    if(type==201&&value.Length==4)coverOffset=MobiU32(value,0);
                    else if(value.Length<=16000&&type is (100 or 101 or 103 or 104 or 105 or 106 or 113 or 503 or 524))
                    {
                        string text=TvLibrary.Title(DecodeMobi(value,codePage),type==103?1800:180);
                        if(text.Length>0)
                            switch(type)
                            {
                                case 100: if(author.Length==0)author=text;break;
                                case 101: if(publisher.Length==0)publisher=text;break;
                                case 103: if(description.Length==0)description=text;break;
                                case 104: case 113: if(identifier.Length==0)identifier=text;break;
                                case 105: if(subject.Length==0)subject=text;break;
                                case 106: if(date.Length==0)date=text;break;
                                case 503: title=text;break;
                                case 524: language=TvLibrary.Title(text,30);break;
                            }
                    }
                    position+=(int)size;
                }
            }
        }
        if(coverOffset==uint.MaxValue&&headerRecord>0)coverOffset=originalCover;
        Metadata=new(title,author,description,language,publisher,subject,date,Identifier:identifier);
        if(firstImage!=uint.MaxValue&&coverOffset!=uint.MaxValue&&(ulong)firstImage+coverOffset<(ulong)count)
        {
            int coverIndex=(int)(firstImage+coverOffset);
            if((coverIndex>headerRecord+textCount||headerRecord>0&&coverIndex>originalTextCount&&coverIndex<headerRecord-1)&&
                offsets[coverIndex+1]-offsets[coverIndex]<=MaxImage)
            {
                var cover=Record(coverIndex,MaxImage);
                if(cover.AsSpan().StartsWith(new byte[]{255,216,255})||
                    cover.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})||
                    cover.AsSpan().StartsWith("GIF87a"u8)||cover.AsSpan().StartsWith("GIF89a"u8))
                    fb2Cover=cover;
            }
        }
        using var decoded=new MemoryStream((int)declaredLength);
        for(int i=1;i<=textCount;i++)
        {
            var record=Record(headerRecord+i,MaxMobiRecord);
            int length=TrimMobiTrailer(record,flags);
            byte[] data=compression switch
            {
                2=>DecodePalmDoc(record.AsSpan(0,length),recordSize),
                17480=>huff!.Decode(record.AsSpan(0,length),recordSize,token),
                _=>record.AsSpan(0,length).ToArray()
            };
            if(decoded.Length+data.Length>declaredLength+recordSize||decoded.Length+data.Length>textLimit+65535)
                throw new FormatException(I18n.Diagnostic("Decoded book text exceeds the specified size.", "02aeb21fa26d"));
            decoded.Write(data);
        }
        if(decoded.Length<declaredLength)throw new FormatException(I18n.Diagnostic("The MOBI text is incomplete.", "6436b2f07c0a"));
        if(kf8)return Kf8Document(decoded.GetBuffer().AsMemory(0,(int)declaredLength),header,headerRecord,textCount,count,
            firstImage,offsets,Record,codePage,token);
        string content=DecodeMobi(decoded.GetBuffer().AsSpan(0,(int)declaredLength),codePage);
        if(mobi)return HtmlDocument(content,token);
        var pages=new List<Chapter>();
        AppendTextPages(pages,content,"",token);return pages.ToArray();
    }

    private static uint MobiExthNumber(byte[] header,uint desired)
    {
        if(header.Length<132||!header.AsSpan(16,4).SequenceEqual("MOBI"u8)||(MobiU32(header,128)&0x40)==0)return uint.MaxValue;
        uint size=MobiU32(header,20);
        if(size>header.Length-16)return uint.MaxValue;
        int start=(int)size+16;
        if(header.Length-start<12||!header.AsSpan(start,4).SequenceEqual("EXTH"u8))return uint.MaxValue;
        uint length=MobiU32(header,start+4),count=MobiU32(header,start+8);
        if(length<12||length>header.Length-start||count>8192)return uint.MaxValue;
        int end=start+(int)length,startItem=start+12;
        for(int i=0;i<count;i++)
        {
            if(end-startItem<8)return uint.MaxValue;
            uint id=MobiU32(header,startItem),itemSize=MobiU32(header,startItem+4);
            if(itemSize<8||itemSize>end-startItem)return uint.MaxValue;
            if(itemSize==12&&id==desired)return MobiU32(header,startItem+8);
            startItem+=(int)itemSize;
        }
        return uint.MaxValue;
    }

    private static int TrimMobiTrailer(ReadOnlySpan<byte> record,ushort flags)
    {
        int end=record.Length;
        for(int remaining=flags>>1;remaining!=0;remaining>>=1)
        {
            if((remaining&1)==0)continue;
            uint size=0;int shift=0,used=0;bool terminated=false;
            while(used<4&&used<end)
            {
                byte value=record[end-1-used++];
                size|=(uint)(value&127)<<shift;
                if((value&128)!=0){terminated=true;break;}
                shift+=7;
            }
            if(!terminated||size<(uint)used||size>(uint)end)
                throw new FormatException(I18n.Diagnostic("Invalid MOBI record additional data.", "1b7274c788a1"));
            end-=(int)size;
        }
        if((flags&1)!=0)
        {
            if(end==0)throw new FormatException(I18n.Diagnostic("MOBI character overlap is missing.", "1428c2b4d26f"));
            int overlap=(record[end-1]&3)+1;
            if(overlap>end)throw new FormatException(I18n.Diagnostic("Invalid MOBI character overlap.", "830f0aee5178"));
            end-=overlap;
        }
        return end;
    }

    private static byte[] DecodePalmDoc(ReadOnlySpan<byte> data,int maximum)
    {
        byte[] output=new byte[maximum];
        int read=0,written=0;
        void Space(int length)
        {
            if(length>maximum-written)throw new FormatException(I18n.Diagnostic("PalmDOC text record is too big.", "e767010fcb48"));
        }
        while(read<data.Length)
        {
            byte value=data[read++];
            if(value is >=1 and <=8)
            {
                Space(value);
                if(data.Length-read<value)throw new FormatException(I18n.Diagnostic("PalmDOC text record is cut off.", "0b88341ec2e8"));
                data.Slice(read,value).CopyTo(output.AsSpan(written));read+=value;written+=value;
            }
            else if(value<128){Space(1);output[written++]=value;}
            else if(value>=192){Space(2);output[written++]=32;output[written++]=(byte)(value^128);}
            else
            {
                if(read>=data.Length)throw new FormatException(I18n.Diagnostic("PalmDOC reference is cut off.", "79f067e10a63"));
                int pair=((value&63)<<8)|data[read++];
                int distance=pair>>3,length=(pair&7)+3;
                Space(length);
                if(distance==0||distance>written)throw new FormatException(I18n.Diagnostic("Invalid palm DOC reference.", "6f3c694cb5f6"));
                for(int n=0;n<length;n++){output[written]=output[written-distance];written++;}
            }
        }
        return output.AsSpan(0,written).ToArray();
    }
    private static string DecodeMobi(ReadOnlySpan<byte> data,uint codePage)
    {
        if(codePage==65001)
        {
            try{return new UTF8Encoding(false,true).GetString(data);}
            catch(DecoderFallbackException){throw new FormatException(I18n.Diagnostic("Invalid UTF-8 MOBI text.", "96361607ee11"));}
        }
        const string cp1252="€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";
        var chars=new char[data.Length];
        for(int i=0;i<data.Length;i++)
        {
            byte value=data[i];
            chars[i]=value is >=128 and <=159?cp1252[value-128]:(char)value;
        }
        return new string(chars);
    }
}
