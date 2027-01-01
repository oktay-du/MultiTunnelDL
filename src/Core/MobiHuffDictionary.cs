using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// MOBI's static Huffman code maps bit prefixes to phrases in one or more CDIC
// records. Phrase expansions are cached within this document only.
internal sealed class MobiHuffDictionary
{
    private readonly record struct Prefix(int Length,bool Complete,uint Maximum);
    private sealed record Phrase(byte[] Bytes,bool Literal)
    {
        internal byte[]? Expanded;
        internal bool Expanding;
    }
    private const int MaxDictionaryBytes=16*1024*1024;
    private readonly Prefix[] lookup=new Prefix[256];
    private readonly uint[] minimum=new uint[33],maximum=new uint[33];
    private readonly List<Phrase> phrases=[];
    private int cachedBytes;
    private static uint UInt(ReadOnlySpan<byte> data,int position)=>BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
    private static int Short(ReadOnlySpan<byte> data,int position)=>BinaryPrimitives.ReadUInt16BigEndian(data[position..]);

    internal MobiHuffDictionary(byte[] huff,IEnumerable<byte[]> dictionary,CancellationToken token)
    {
        if(huff.Length<24||!huff.AsSpan(0,4).SequenceEqual("HUFF"u8)||UInt(huff,4)!=24)
            throw new FormatException(I18n.Diagnostic("Invalid HUFF table header.", "855deeb4c7b8"));
        uint cache=UInt(huff,8),bounds=UInt(huff,12);
        if(cache<24||bounds<24||cache>huff.Length-1024||bounds>huff.Length-256)
            throw new FormatException(I18n.Diagnostic("HUFF code tables are missing.", "57d9e205ff07"));
        static uint High(uint prefix,int length)
        {
            ulong full=((ulong)prefix+1)<<(32-length);
            return full>0&&full<=1UL<<32?(uint)(full-1):throw new FormatException(I18n.Diagnostic("HUFF code outside its bit length.", "687194f407d8"));
        }
        for(int i=0;i<256;i++)
        {
            uint entry=UInt(huff,(int)cache+i*4);
            int length=(int)(entry&31);
            bool complete=(entry&128)!=0;
            if(length==0||!complete&&length<=8)
                throw new FormatException(I18n.Diagnostic("Invalid HUFF prefix.", "399dc676e0fd"));
            lookup[i]=new(length,complete,complete?High(entry>>8,length):0);
        }
        for(int length=1;length<=32;length++)
        {
            uint lower=UInt(huff,(int)bounds+(length-1)*8);
            uint upper=UInt(huff,(int)bounds+(length-1)*8+4);
            ulong low=(ulong)lower<<(32-length);
            if(low>uint.MaxValue)
            {
                // Some encoders leave unavailable code lengths as out-of-range
                // sentinel values. Such a range can never resolve a symbol.
                minimum[length]=uint.MaxValue;maximum[length]=0;
                continue;
            }
            minimum[length]=(uint)low;
            ulong high=((ulong)upper+1)<<(32-length);
            maximum[length]=high<=1UL<<32?(uint)(high-1):0;
        }
        int? total=null,codeBits=null;
        int storedBytes=0;
        foreach(byte[] record in dictionary)
        {
            token.ThrowIfCancellationRequested();
            if(record.Length<16||!record.AsSpan(0,4).SequenceEqual("CDIC"u8)||UInt(record,4)!=16)
                throw new FormatException(I18n.Diagnostic("Invalid CDIC dictionary header.", "94a663188274"));
            uint declared=UInt(record,8),bits=UInt(record,12);
            if(declared is 0 or >131072||bits is <1 or >16||
                total!=null&&declared!=total.Value||codeBits!=null&&bits!=codeBits.Value)
                throw new FormatException(I18n.Diagnostic("Conflicting CDIC dictionary data.", "6edd9e9f9abc"));
            total=(int)declared;codeBits=(int)bits;
            int entries=Math.Min(1<<codeBits.Value,total.Value-phrases.Count);
            if(entries<=0||entries>(record.Length-16)/2)throw new FormatException(I18n.Diagnostic("CDIC record directory is missing.", "5d35da65e075"));
            for(int i=0;i<entries;i++)
            {
                int position=16+Short(record,16+i*2);
                if(position<16+entries*2||position>record.Length-2)
                    throw new FormatException(I18n.Diagnostic("Invalid CDIC phrase position.", "34eb26fc79d4"));
                int length=Short(record,position),size=length&32767;
                if(size>record.Length-position-2||size>MaxDictionaryBytes-storedBytes)
                    throw new FormatException(I18n.Diagnostic("CDIC dictionary is too large or cut off.", "bf183de58caf"));
                storedBytes+=size;
                phrases.Add(new(record.AsSpan(position+2,size).ToArray(),(length&32768)!=0));
            }
        }
        if(total==null||phrases.Count!=total.Value)throw new FormatException(I18n.Diagnostic("CDIC dictionary is incomplete.", "6918bc7c09ce"));
    }

    internal byte[] Decode(ReadOnlySpan<byte> input,int max,CancellationToken token)=>Decode(input,max,token,0);

    private byte[] Decode(ReadOnlySpan<byte> input,int max,CancellationToken token,int depth)
    {
        if(depth>48||max<0||input.Length>MaxDictionaryBytes)
            throw new FormatException(I18n.Diagnostic("The HUFF dictionary is too complex.", "bc00f4b4b956"));
        using var text=new MemoryStream(Math.Min(max,8192));
        int bit=0,bits=checked(input.Length*8),symbols=0;
        while(bit<bits)
        {
            if((symbols++&1023)==0)token.ThrowIfCancellationRequested();
            uint code=Window(input,bit);
            Prefix prefix=lookup[code>>24];
            int length=prefix.Length;
            uint upper=prefix.Maximum;
            if(!prefix.Complete)
            {
                while(length<=32&&code<minimum[length])length++;
                if(length>32)throw new FormatException(I18n.Diagnostic("Invalid HUFF code word.", "4e948c975a51"));
                upper=maximum[length];
            }
            if(length>bits-bit)break; // the final partial code is record padding
            if(code>upper)throw new FormatException(I18n.Diagnostic("HUFF code is outside its table.", "c9cc9081a29a"));
            uint phraseNumber=(upper-code)>>(32-length);
            if(phraseNumber>=(uint)phrases.Count)throw new FormatException(I18n.Diagnostic("HUFF code does not reference a CDIC phrase.", "4c4f850c570a"));
            var phrase=Resolve((int)phraseNumber,token,depth);
            if(phrase.Length>max-text.Length)throw new FormatException(I18n.Diagnostic("HUFF text exceeds the record size.", "ce79b359d53b"));
            text.Write(phrase);bit+=length;
        }
        return text.ToArray();
    }
    private byte[] Resolve(int index,CancellationToken token,int depth)
    {
        var phrase=phrases[index];
        if(phrase.Literal)return phrase.Bytes;
        if(phrase.Expanded!=null)return phrase.Expanded;
        if(phrase.Expanding||depth>=48)throw new FormatException(I18n.Diagnostic("Cyclical CDIC phrase reference.", "5c5d231677f6"));
        phrase.Expanding=true;
        try
        {
            byte[] value=Decode(phrase.Bytes,Math.Min(1024*1024,MaxDictionaryBytes-cachedBytes),token,depth+1);
            if(value.Length>MaxDictionaryBytes-cachedBytes)throw new FormatException(I18n.Diagnostic("Expanded CDIC dictionary is too big.", "b5a886342bb8"));
            cachedBytes+=value.Length;
            phrase.Expanded=value;
            return value;
        }
        finally{phrase.Expanding=false;}
    }
    private static uint Window(ReadOnlySpan<byte> data,int bit)
    {
        int offset=bit>>3,skip=bit&7;
        ulong word=0;
        for(int i=0;i<5;i++)word=(word<<8)|(offset+i<data.Length?data[offset+i]:0u);
        return (uint)(word>>(8-skip));
    }
}
