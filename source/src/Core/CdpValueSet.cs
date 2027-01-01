using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// NearShare application messages use the Bond Compact Binary v1 ValueSet
// schema. Only the known application property types are interpreted.
internal static class CdpValueSet
{
    private const byte UInt8=3,UInt16=4,UInt32=5,UInt64=6,String=9,Struct=10,List=11,Map=13,Int32=16,WString=18;
    private static readonly Encoding Utf8=new UTF8Encoding(false,true),Utf16=new UnicodeEncoding(false,false,true);
    private sealed class Output
    {
        private readonly MemoryStream bytes=new();
        internal void Byte(byte value)=>bytes.WriteByte(value);
        internal void Var(ulong value)
        {
            while(value>=128){Byte((byte)(value|128));value>>=7;}Byte((byte)value);
        }
        internal void Signed(int value)=>Var(unchecked((uint)((value<<1)^(value>>31))));
        internal void Field(int id,byte type)
        {
            if(id is >=0 and <=5)Byte((byte)((id<<5)|type));
            else if(id<=255){Byte((byte)(0xc0|type));Byte((byte)id);}
            else{Byte((byte)(0xe0|type));Byte((byte)id);Byte((byte)(id>>8));}
        }
        internal void Text(string value,bool wide)
        {
            byte[] data=(wide?Utf16:Utf8).GetBytes(value);
            Var((uint)(wide?data.Length/2:data.Length));bytes.Write(data);
        }
        internal void Collection(byte item,int count){Byte(item);Var((uint)count);}
        internal void Blob(byte[] value)=>bytes.Write(value);
        internal byte[] Finish()=>bytes.ToArray();
    }
    private sealed class Input(byte[] data)
    {
        private int at;
        internal int Remaining=>data.Length-at;
        internal ReadOnlySpan<byte> Take(int count)
        {
            if(count<0 || count>Remaining)throw CdpWire.Invalid();
            var part=data.AsSpan(at,count);at+=count;return part;
        }
        internal byte Byte()=>Take(1)[0];
        internal ulong Var()
        {
            ulong value=0;
            for(int index=0;index<10;index++)
            {
                byte next=Byte();
                if(index==9 && next>1)throw CdpWire.Invalid();
                value|=(ulong)(next&127)<<(7*index);
                if((next&128)==0)return value;
            }
            throw CdpWire.Invalid();
        }
        internal uint U32(){ulong value=Var();if(value>uint.MaxValue)throw CdpWire.Invalid();return (uint)value;}
        internal ushort U16(){uint value=U32();if(value>ushort.MaxValue)throw CdpWire.Invalid();return (ushort)value;}
        internal int Signed(){uint code=U32();return unchecked((int)((code>>1)^(uint)-(int)(code&1)));}
        internal (int Id,byte Type) Field()
        {
            byte value=Byte(),type=(byte)(value&31);int id=value>>5;
            if(type>18 || type==1)throw CdpWire.Invalid();
            if(id==6)id=Byte();else if(id==7)id=BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            return (id,type);
        }
        internal int Count(int maximum)
        {
            uint count=U32();if(count>(uint)maximum)throw CdpWire.Invalid();return (int)count;
        }
        internal string Text(bool wide,int maximum)
        {
            int units=Count(maximum);
            try{return (wide?Utf16:Utf8).GetString(Take(wide?units*2:units));}
            catch(DecoderFallbackException){throw CdpWire.Invalid();}
        }
        internal int Collection(byte expected,int maximum)
        {if(Byte()!=expected)throw CdpWire.Invalid();return Count(maximum);}
        internal void Skip(byte type,int depth=0)
        {
            if(depth>8)throw CdpWire.Invalid();
            switch(type)
            {
                case 2:case 3:case 14:Take(1);break;
                case 4:case 5:case 6:case 15:case 16:case 17:Var();break;
                case 7:Take(4);break;
                case 8:Take(8);break;
                case 9:Take(Count(CdpWire.MaximumMessage));break;
                case 18:Take(checked(Count(CdpWire.MaximumMessage/2)*2));break;
                case 10:
                    for(int i=0;i<128;i++)
                    {var field=Field();if(field.Type==0)return;Skip(field.Type,depth+1);}
                    throw CdpWire.Invalid();
                case 11:case 12:
                    byte item=Byte();int count=Count(CdpWire.MaximumMessage);
                    if(item is 2 or 3 or 14){Take(count);break;}
                    if(count>1024)throw CdpWire.Invalid();
                    for(int i=0;i<count;i++)Skip(item,depth+1);break;
                case 13:
                    byte key=Byte(),value=Byte();int entries=Count(128);
                    for(int i=0;i<entries;i++){Skip(key,depth+1);Skip(value,depth+1);}break;
                default:throw CdpWire.Invalid();
            }
        }
    }
    internal static byte[] Encode(IReadOnlyDictionary<string,object> entries)
    {
        if(entries.Count is <1 or >32)throw CdpWire.Invalid();
        var output=new Output();output.Field(1,Map);output.Byte(WString);output.Byte(Struct);output.Var((uint)entries.Count);
        foreach(var entry in entries)
        {
            if(entry.Key.Length is <1 or >80 || entry.Key.Any(char.IsControl))throw CdpWire.Invalid();
            output.Text(entry.Key,true);
            void Type(int type){output.Field(0,Int32);output.Signed(type);}
            switch(entry.Value)
            {
                case int number:Type(4);output.Field(103,Int32);output.Signed(number);break;
                case uint number:Type(5);output.Field(104,UInt32);output.Var(number);break;
                case ulong number:Type(7);output.Field(106,UInt64);output.Var(number);break;
                case string text when text.Length<=8192:
                    Type(39);output.Field(119,String);output.Text(text,false);break;
                case Guid guid:
                    Type(15);output.Field(114,List);output.Collection(Struct,1);byte[] bytes=guid.ToByteArray();
                    output.Field(0,UInt32);output.Var(BinaryPrimitives.ReadUInt32LittleEndian(bytes));
                    output.Field(1,UInt16);output.Var(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)));
                    output.Field(2,UInt16);output.Var(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6)));
                    output.Field(3,UInt64);output.Var(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8)));output.Byte(0);break;
                case byte[] blob when blob.Length<=131072:
                    Type(20);output.Field(200,List);output.Collection(UInt8,blob.Length);output.Blob(blob);break;
                case uint[] numbers when numbers.Length<=64:
                    Type(24);output.Field(204,List);output.Collection(UInt32,numbers.Length);foreach(uint value in numbers)output.Var(value);break;
                case ulong[] numbers when numbers.Length<=64:
                    Type(26);output.Field(206,List);output.Collection(UInt64,numbers.Length);foreach(ulong value in numbers)output.Var(value);break;
                case string[] text when text.Length<=64 && text.All(value=>value.Length<=1024):
                    Type(40);output.Field(219,List);output.Collection(String,text.Length);foreach(string value in text)output.Text(value,false);break;
                default:throw CdpWire.Invalid();
            }
            output.Byte(0);
        }
        output.Byte(0);byte[] result=output.Finish();
        if(result.Length>CdpWire.MaximumMessage)throw CdpWire.Invalid();return result;
    }
    internal static Dictionary<string,object> Decode(byte[] bytes)
    {
        if(bytes.Length is <4 or >CdpWire.MaximumMessage)throw CdpWire.Invalid();
        var input=new Input(bytes);var result=new Dictionary<string,object>(StringComparer.Ordinal);
        bool haveMap=false;
        while(true)
        {
            var field=input.Field();
            if(field.Type==0)break;
            if(field!=(1,Map)){input.Skip(field.Type);continue;}
            if(haveMap || input.Byte()!=WString || input.Byte()!=Struct)throw CdpWire.Invalid();
            haveMap=true;int count=input.Count(64);
            for(int i=0;i<count;i++)
            {
                string name=input.Text(true,80);
                if(name.Length==0 || name.Any(char.IsControl) || !result.TryAdd(name,ReadProperty(input)))throw CdpWire.Invalid();
            }
        }
        if(!haveMap || input.Remaining!=0)throw CdpWire.Invalid();return result;
    }
    private static object ReadProperty(Input input)
    {
        int? type=null;var fields=new Dictionary<int,object>();
        for(int i=0;i<32;i++)
        {
            var field=input.Field();
            if(field.Type==0)
            {
                object Get(int id,object fallback)=>fields.GetValueOrDefault(id)??fallback;
                return type switch
                {
                    0=>0,4=>Get(103,0),5=>Get(104,0u),7=>Get(106,0UL),
                    39=>Get(119,""),15=>Get(114,Guid.Empty),20=>Get(200,Array.Empty<byte>()),
                    24=>Get(204,Array.Empty<uint>()),26=>Get(206,Array.Empty<ulong>()),40=>Get(219,Array.Empty<string>()),
                    _=>throw CdpWire.Invalid()
                };
            }
            if(field==(0,Int32))
            {if(type!=null)throw CdpWire.Invalid();type=input.Signed();continue;}
            object? value=field switch
            {
                (103,Int32)=>input.Signed(),(104,UInt32)=>input.U32(),(106,UInt64)=>input.Var(),
                (119,String)=>input.Text(false,32768),
                (114,List)=>ReadGuid(input),
                (200,List)=>input.Take(input.Collection(UInt8,131072)).ToArray(),
                (204,List)=>Enumerable.Range(0,input.Collection(UInt32,64)).Select(_=>input.U32()).ToArray(),
                (206,List)=>Enumerable.Range(0,input.Collection(UInt64,64)).Select(_=>input.Var()).ToArray(),
                (219,List)=>Enumerable.Range(0,input.Collection(String,64)).Select(_=>input.Text(false,1024)).ToArray(),
                _=>null
            };
            if(value!=null){if(!fields.TryAdd(field.Id,value))throw CdpWire.Invalid();}
            else input.Skip(field.Type);
        }
        throw CdpWire.Invalid();
    }
    private static Guid ReadGuid(Input input)
    {
        int count=input.Collection(Struct,1);if(count==0)return Guid.Empty;
        byte[] raw=new byte[16];var seen=new HashSet<int>();
        for(int i=0;i<8;i++)
        {
            var field=input.Field();if(field.Type==0)return new Guid(raw);
            if(!seen.Add(field.Id))throw CdpWire.Invalid();
            switch(field)
            {
                case (0,UInt32):BinaryPrimitives.WriteUInt32LittleEndian(raw,input.U32());break;
                case (1,UInt16):BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),input.U16());break;
                case (2,UInt16):BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(6),input.U16());break;
                case (3,UInt64):BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(8),input.Var());break;
                default:input.Skip(field.Type);break;
            }
        }
        throw CdpWire.Invalid();
    }
    internal static ulong Number(IReadOnlyDictionary<string,object> map,string name)=>
        map.GetValueOrDefault(name) switch{uint value=>value,ulong value=>value,int value when value>=0=>(uint)value,_=>throw CdpWire.Invalid()};
    internal static T Get<T>(IReadOnlyDictionary<string,object> map,string name)=>
        map.GetValueOrDefault(name) is T value?value:throw CdpWire.Invalid();
}
