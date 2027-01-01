using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class AirPlayPlist
{
    private static readonly Encoding Ascii=Encoding.GetEncoding("us-ascii",EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    private static readonly Encoding Utf8=new UTF8Encoding(false,true);
    private static readonly Encoding Utf16=new UnicodeEncoding(true,false,true);

    internal static Dictionary<string,string> Binary(byte[] bytes)
    {
        if(bytes.Length is <40 or >256*1024 || !bytes.AsSpan().StartsWith("bplist00"u8))
            throw Invalid();
        return new Reader(bytes).Dictionary();
    }
    internal static (int Control,int Data) StreamPorts(byte[] bytes)
    {
        if(bytes.Length is <40 or >256*1024 || !bytes.AsSpan().StartsWith("bplist00"u8))throw Invalid();
        return new Reader(bytes).StreamPorts();
    }
    // AirDrop needs nested file descriptions and transfer dictionaries. Preserve
    // the exact string value for path validation instead of formatting it as a label.
    internal static Dictionary<string,object?> ReadObject(byte[] bytes)
    {
        if(bytes.Length is <40 or >256*1024 || !bytes.AsSpan().StartsWith("bplist00"u8))throw Invalid();
        return new Reader(bytes).ObjectDictionary();
    }
    internal static object? ReadValue(byte[] bytes)
    {
        if(bytes.Length is <40 or >256*1024||!bytes.AsSpan().StartsWith("bplist00"u8))throw Invalid();
        return new Reader(bytes).ObjectValue();
    }

    internal static byte[] WriteBinary(IReadOnlyDictionary<string,object> fields,bool extended=false)
    {
        if(fields.Count>100 || !extended && fields.Count==0)throw new FormatException(I18n.Diagnostic("Invalid Plist Properties.", "8f93bd8de6ae"));
        return WriteBinaryValue(fields,extended);
    }

    internal static byte[] WriteBinaryArray(object[] values,bool extended=false)
    {
        if(values.Length is <1 or >32)throw new FormatException(I18n.Diagnostic("Invalid plist list.", "98d04b385195"));
        return WriteBinaryValue(values,extended);
    }

    private static byte[] WriteBinaryValue(object fields,bool extended)
    {
        var objects=new List<byte[]>();
        int referenceSize=extended?2:1;
        int payload=0;
        Add(fields,0);
        using var result=new MemoryStream();
        result.Write("bplist00"u8);
        var offsets=new List<int>(objects.Count);
        foreach(var item in objects){offsets.Add(checked((int)result.Position));result.Write(item);}
        int table=checked((int)result.Position),offsetSize=table<=byte.MaxValue?1:table<=ushort.MaxValue?2:4;
        foreach(int offset in offsets)result.Write(Unsigned((ulong)offset,offsetSize));
        var trailer=new byte[32];trailer[6]=(byte)offsetSize;trailer[7]=(byte)referenceSize;
        BinaryPrimitives.WriteUInt64BigEndian(trailer.AsSpan(8),(ulong)objects.Count);
        BinaryPrimitives.WriteUInt64BigEndian(trailer.AsSpan(24),(ulong)table);
        result.Write(trailer);
        if(result.Length>256*1024)throw new FormatException(I18n.Diagnostic("AirPlay features are too big.", "486a512f8994"));
        return result.ToArray();

        int Add(object value,int depth)
        {
            if(depth>8 || objects.Count>=(extended?4096:255))throw new FormatException(I18n.Diagnostic("Too many plist properties.", "3f596c685595"));
            int index=objects.Count;
            objects.Add([]);
            byte[] data=value switch
            {
                string str=>Text(str),
                bool flag=>flag?new byte[]{9}:new byte[]{8},
                int number when number>=0=>Integer((ulong)number),
                long number when number>=0=>Integer((ulong)number),
                uint number=>Integer(number),
                ulong number=>Integer(number),
                double real when double.IsFinite(real)=>[0x23,..Unsigned((ulong)BitConverter.DoubleToInt64Bits(real),8)],
                DateTimeOffset date=>[0x33,..Unsigned(unchecked((ulong)BitConverter.DoubleToInt64Bits((date-DateTimeOffset.UnixEpoch).TotalSeconds-978307200d)),8)],
                byte[] raw when raw.Length<=128*1024=>[..Marker(0x40,raw.Length),..raw],
                IReadOnlyDictionary<string,object> map when map.Count<=100=>Map(map,depth),
                object[] array when array.Length<=32=>[..Marker(0xA0,array.Length),..array.SelectMany(item=>Unsigned((ulong)Add(item,depth+1),referenceSize))],
                _=>throw new FormatException(I18n.Diagnostic("Unsupported AirPlay property.", "b98a6b6ee14e"))
            };
            payload+=data.Length;
            if(payload>256*1024)throw new FormatException(I18n.Diagnostic("AirPlay features are too big.", "486a512f8994"));
            objects[index]=data;
            return index;
        }
        byte[] Map(IReadOnlyDictionary<string,object> map,int depth)
        {
            var keys=map.Keys.SelectMany(key=>Unsigned((ulong)Add(key,depth+1),referenceSize)).ToArray();
            var values=map.Values.SelectMany(value=>Unsigned((ulong)Add(value,depth+1),referenceSize)).ToArray();
            return [..Marker(0xD0,map.Count),..keys,..values];
        }

        static byte[] Unsigned(ulong number,int size)
        {
            var bytes=new byte[size];
            for(int i=size-1;i>=0;i--){bytes[i]=(byte)number;number>>=8;}
            return bytes;
        }
        static byte[] Integer(ulong number)
        {
            int size=number<=byte.MaxValue?1:number<=ushort.MaxValue?2:number<=uint.MaxValue?4:8;
            return [(byte)(0x10+(size==1?0:size==2?1:size==4?2:3)),..Unsigned(number,size)];
        }
        static byte[] Marker(byte kind,int count)=>count<15?[(byte)(kind|count)]:[(byte)(kind|15),..Integer((ulong)count)];
        static byte[] Text(string value)
        {
            if(value.Length>32768 || value.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid AirPlay text.", "a86d6ae7e6fe"));
            bool ascii=value.All(c=>c<=127);
            return [..Marker(ascii?(byte)0x50:(byte)0x60,value.Length),..(ascii?Encoding.ASCII:Encoding.BigEndianUnicode).GetBytes(value)];
        }
    }

    private static IOException Invalid()=>new("The binary AirPlay status information is invalid.");

    private sealed class Reader
    {
        private readonly byte[] bytes;
        private readonly int[] offsets,sorted;
        private readonly int referenceSize,table,root;

        internal Reader(byte[] bytes)
        {
            this.bytes=bytes;
            int trailer=bytes.Length-32;
            int offsetSize=bytes[trailer+6];
            referenceSize=bytes[trailer+7];
            ulong count=Number(trailer+8,8),top=Number(trailer+16,8),start=Number(trailer+24,8);
            if(offsetSize is <1 or >8 || referenceSize is <1 or >8 || count is <1 or >4096 || top>=count ||
                start<8 || start>(ulong)trailer || count*(ulong)offsetSize>(ulong)trailer-start)throw Invalid();
            table=(int)start;root=(int)top;
            offsets=new int[(int)count];
            for(int index=0;index<offsets.Length;index++)
            {
                ulong offset=Number(table+index*offsetSize,offsetSize);
                if(offset<8 || offset>=(ulong)table)throw Invalid();
                offsets[index]=(int)offset;
            }
            sorted=offsets.Distinct().Order().ToArray();
        }

        private ulong Number(int offset,int length)
        {
            if(length is <1 or >8 || offset<0 || offset>bytes.Length-length)throw Invalid();
            ulong value=0;
            for(int index=0;index<length;index++)value=(value<<8)|bytes[offset+index];
            return value;
        }
        private int Boundary(int offset)
        {
            int position=Array.BinarySearch(sorted,offset);
            if(position<0)throw Invalid();
            return position+1<sorted.Length?sorted[position+1]:table;
        }
        private int Length(int marker,ref int cursor,int end)
        {
            int inline=marker&15;
            if(inline!=15)return inline;
            if(cursor>=end)throw Invalid();
            byte integer=bytes[cursor++];
            if((integer>>4)!=1 || (integer&15)>3)throw Invalid();
            int size=1<<(integer&15);
            if(cursor>end-size)throw Invalid();
            ulong length=Number(cursor,size);cursor+=size;
            if(length>256*1024)throw Invalid();
            return (int)length;
        }
        private int Reference(int offset)
        {
            ulong reference=Number(offset,referenceSize);
            if(reference>=(ulong)offsets.Length)throw Invalid();
            return (int)reference;
        }
        private string? Scalar(int reference,bool key=false)
        {
            int cursor=offsets[reference],end=Boundary(cursor);
            byte marker=bytes[cursor++];
            int kind=marker>>4;
            if(kind is 5 or 6 or 7)
            {
                int size=Length(marker,ref cursor,end);
                if(kind==6)size=checked(size*2);
                if(size>end-cursor || size>(key?1024:128*1024))throw Invalid();
                var codec=kind switch{5=>Ascii,6=>Utf16,_=>Utf8};
                try{return TvLibrary.Title(codec.GetString(bytes,cursor,size),key?128:180);}
                catch(DecoderFallbackException){throw Invalid();}
            }
            if(key)return null;
            if(marker is 0x08 or 0x09)return marker==0x09?"true":"false";
            if(kind==1)
            {
                int shift=marker&15;
                if(shift>3)return null;
                int size=1<<shift;
                if(size>end-cursor)throw Invalid();
                return Number(cursor,size).ToString(CultureInfo.InvariantCulture);
            }
            if(kind==2)
            {
                int shift=marker&15;
                if(shift is not (2 or 3))return null;
                int size=1<<shift;
                if(size>end-cursor)throw Invalid();
                double value=size==4?
                    BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(cursor,size))):
                    BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(cursor,size)));
                return double.IsFinite(value)?value.ToString("R",CultureInfo.InvariantCulture):null;
            }
            // Nested arrays and dictionaries are not needed for the status fields.
            return null;
        }
        private Dictionary<string,int> Fields(int reference)
        {
            int cursor=offsets[reference],end=Boundary(cursor);
            byte marker=bytes[cursor++];
            if((marker>>4)!=13)throw Invalid();
            int count=Length(marker,ref cursor,end);
            if(count>200 || count*referenceSize*2>end-cursor)throw Invalid();
            int values=cursor+count*referenceSize;
            var result=new Dictionary<string,int>(StringComparer.Ordinal);
            for(int index=0;index<count;index++)
            {
                string key=Scalar(Reference(cursor+index*referenceSize),key:true)??throw Invalid();
                if(key=="" || !result.TryAdd(key,Reference(values+index*referenceSize)))throw Invalid();
            }
            return result;
        }
        internal Dictionary<string,string> Dictionary()=>Fields(root)
            .Select(field=>(field.Key,Value:Scalar(field.Value))).Where(field=>field.Value!=null)
            .ToDictionary(field=>field.Key,field=>field.Value!,StringComparer.Ordinal);

        internal Dictionary<string,object?> ObjectDictionary()=>ObjectValue() as Dictionary<string,object?>??throw Invalid();
        internal object? ObjectValue()
        {
            int remaining=4096,scalarBytes=512*1024;
            var active=new HashSet<int>();
            object? Read(int reference,int depth)
            {
                if(depth>12 || --remaining<0 || !active.Add(reference))throw Invalid();
                try
                {
                    int cursor=offsets[reference],end=Boundary(cursor);
                    byte marker=bytes[cursor++];int kind=marker>>4;
                    switch(kind)
                    {
                        case 0:
                            return marker switch{0=>null,8=>false,9=>true,_=>throw Invalid()};
                        case 1:
                            if((marker&15)>3)throw Invalid();
                            int size=1<<(marker&15);
                            if(size>end-cursor)throw Invalid();
                            // Apple's binary format uses 8-byte two's-complement
                            // integers for negatives, with small positives compressed.
                            return unchecked((long)Number(cursor,size));
                        case 2:
                            int realSize=1<<(marker&15);
                            if(realSize is not (4 or 8) || realSize>end-cursor)throw Invalid();
                            double real=realSize==4?BitConverter.Int32BitsToSingle(unchecked((int)Number(cursor,4))):
                                BitConverter.Int64BitsToDouble(unchecked((long)Number(cursor,8)));
                            if(!double.IsFinite(real))throw Invalid();
                            return real;
                        case 3:
                            if(marker!=0x33 || end-cursor<8)throw Invalid();
                            double seconds=BitConverter.Int64BitsToDouble(unchecked((long)Number(cursor,8)));
                            if(!double.IsFinite(seconds) || seconds is < -63113904000d or >252423993599d)throw Invalid();
                            return seconds;
                        case 4:
                            int binary=Length(marker,ref cursor,end);
                            if(binary>end-cursor || binary>128*1024 || (scalarBytes-=binary)<0)throw Invalid();
                            return bytes.AsSpan(cursor,binary).ToArray();
                        case 5: case 6: case 7:
                            int count=Length(marker,ref cursor,end);
                            int length=kind==6?checked(count*2):count;
                            if(length>end-cursor || length>128*1024 || (scalarBytes-=length)<0)throw Invalid();
                            try{return (kind==5?Ascii:kind==6?Utf16:Utf8).GetString(bytes,cursor,length);}
                            catch(DecoderFallbackException){throw Invalid();}
                        case 8:
                            int uid=(marker&15)+1;
                            if(uid>8 || uid>end-cursor)throw Invalid();
                            return Number(cursor,uid);
                        case 10: case 12:
                            int items=Length(marker,ref cursor,end);
                            if(items>256 || items*referenceSize>end-cursor)throw Invalid();
                            var array=new object?[items];
                            for(int i=0;i<items;i++)array[i]=Read(Reference(cursor+i*referenceSize),depth+1);
                            return array;
                        case 13:
                            int fields=Length(marker,ref cursor,end);
                            if(fields>200 || fields*referenceSize*2>end-cursor)throw Invalid();
                            var map=new Dictionary<string,object?>(StringComparer.Ordinal);
                            int values=cursor+fields*referenceSize;
                            for(int i=0;i<fields;i++)
                            {
                                if(Read(Reference(cursor+i*referenceSize),depth+1) is not string key ||
                                    key.Length is <1 or >128 || key.Any(char.IsControl))throw Invalid();
                                if(!map.TryAdd(key,Read(Reference(values+i*referenceSize),depth+1)))throw Invalid();
                            }
                            return map;
                        default:throw Invalid();
                    }
                }
                finally{active.Remove(reference);}
            }
            return Read(root,0);
        }

        internal (int Control,int Data) StreamPorts()
        {
            if(!Fields(root).TryGetValue("streams",out int streams))throw Invalid();
            int cursor=offsets[streams],end=Boundary(cursor);
            byte marker=bytes[cursor++];
            if((marker>>4)!=10 || Length(marker,ref cursor,end)!=1 || cursor>end-referenceSize)throw Invalid();
            var stream=Fields(Reference(cursor));
            int Port(string name)
            {
                if(!stream.TryGetValue(name,out int index) || !int.TryParse(Scalar(index),NumberStyles.None,
                    CultureInfo.InvariantCulture,out int port) || port is <1 or >65535)throw Invalid();
                return port;
            }
            return (Port("controlPort"),Port("dataPort"));
        }
    }
}
