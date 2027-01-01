using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// Narrow protobuf reader/writer for Nearby Connections and Sharing. Field
// numbers are defined by Google's offline_wire_formats.proto and wire_format.proto.
internal sealed class NearbyWire
{
    internal sealed record Field(int Number,int Wire,ulong Value=0,byte[]? Bytes=null);
    private readonly Field[] fields;
    private NearbyWire(Field[] fields)=>this.fields=fields;
    internal static Field Integer(int number,long value)=>new(number,0,unchecked((ulong)value));
    internal static Field Data(int number,byte[] bytes)=>new(number,2,Bytes:bytes);
    internal static Field Text(int number,string text)=>Data(number,Encoding.UTF8.GetBytes(text));
    internal static byte[] Write(params Field[] fields)
    {
        using var output=new MemoryStream();
        foreach(var field in fields)
        {
            Varint(output,((ulong)field.Number<<3)|(uint)field.Wire);
            if(field.Wire==0)Varint(output,field.Value);
            else if(field.Wire==2 && field.Bytes!=null)
            {Varint(output,(ulong)field.Bytes.Length);output.Write(field.Bytes);}
            else throw new InvalidOperationException(I18n.Diagnostic("Invalid nearby field.", "a2d983568dc4"));
        }
        return output.ToArray();
    }
    private static void Varint(Stream output,ulong value)
    {
        while(value>=128){output.WriteByte((byte)((value&127)|128));value>>=7;}
        output.WriteByte((byte)value);
    }
    private static ulong Varint(ReadOnlySpan<byte> data,ref int offset)
    {
        ulong result=0;
        for(int shift=0;shift<70;shift+=7)
        {
            if(offset>=data.Length)throw new IOException(I18n.Diagnostic("Nearby Varint cut off.", "2a81a84f924a"));
            byte current=data[offset++];
            if(shift==63 && current>1)throw new IOException(I18n.Diagnostic("Nearby-Varint too big.", "22ba5a041dea"));
            result|=(ulong)(current&127)<<shift;
            if((current&128)==0)return result;
        }
        throw new IOException(I18n.Diagnostic("Nearby-Varint too big.", "22ba5a041dea"));
    }
    internal static NearbyWire Read(byte[] bytes,int limit=5*1024*1024,int maximumFields=512)
    {
        if(bytes.Length>limit)throw new IOException(I18n.Diagnostic("Nearby message too big.", "e915d4676c5e"));
        var fields=new List<Field>();
        int offset=0;
        while(offset<bytes.Length)
        {
            if(fields.Count>=maximumFields)throw new IOException(I18n.Diagnostic("Too many protobuf fields.", "8f5f1f41e83f"));
            ulong key=Varint(bytes,ref offset);
            ulong number=key>>3;
            int wire=(int)(key&7);
            if(number is 0 or >536870911)throw new IOException(I18n.Diagnostic("Invalid nearby field number.", "8a0b95501d59"));
            if(wire==0){fields.Add(new((int)number,wire,Varint(bytes,ref offset)));continue;}
            ulong length=wire switch{1=>8UL,2=>Varint(bytes,ref offset),5=>4UL,_=>throw new IOException(I18n.Diagnostic("Unsupported nearby field type.", "a13b6c067a74"))};
            if(length>(ulong)(bytes.Length-offset))throw new IOException(I18n.Diagnostic("Nearby field cut off.", "48e111c764ac"));
            fields.Add(new((int)number,wire,Bytes:bytes.AsSpan(offset,(int)length).ToArray()));
            offset+=(int)length;
        }
        return new(fields.ToArray());
    }
    private Field? Single(int number,int wire,bool required)
    {
        var values=fields.Where(field=>field.Number==number).Take(2).ToArray();
        if(values.Length==0 && !required)return null;
        if(values.Length!=1 || values[0].Wire!=wire)throw new IOException(I18n.Diagnostic("Invalid Nearby Mandatory Field.", "15c2070a22ea"));
        return values[0];
    }
    internal long Number(int number,bool required=true,long fallback=0)=>Single(number,0,required) is {} field?
        unchecked((long)field.Value):fallback;
    internal byte[] Bytes(int number,bool required=true)=>Single(number,2,required)?.Bytes??[];
    internal string String(int number,bool required=true)
    {
        try{return new UTF8Encoding(false,true).GetString(Bytes(number,required));}
        catch(DecoderFallbackException error){throw new IOException(I18n.Diagnostic("Invalid Nearby text.", "84fdd49e5b02"),error);}
    }
    internal NearbyWire Message(int number,bool required=true,int limit=5*1024*1024)=>Read(Bytes(number,required),limit);
    internal byte[][] Repeated(int number)
    {
        var values=fields.Where(field=>field.Number==number).ToArray();
        if(values.Any(field=>field.Wire!=2 || field.Bytes==null))throw new IOException(I18n.Diagnostic("Invalid Nearby List.", "d9d173435c23"));
        return values.Select(field=>field.Bytes!).ToArray();
    }
    internal long[] RepeatedNumbers(int number,int maximum=32)
    {
        var values=new List<long>();
        foreach(var field in fields.Where(item=>item.Number==number))
        {
            if(field.Wire==0)values.Add(unchecked((long)field.Value));
            else if(field.Wire==2 && field.Bytes!=null)
            {
                int offset=0;
                while(offset<field.Bytes.Length)
                {
                    values.Add(unchecked((long)Varint(field.Bytes,ref offset)));
                    if(values.Count>maximum)throw new IOException(I18n.Diagnostic("Too many Nearby list values.", "5fe7f6b0b43b"));
                }
            }
            else throw new IOException(I18n.Diagnostic("Invalid nearby number field.", "21acf3c3f517"));
            if(values.Count>maximum)throw new IOException(I18n.Diagnostic("Too many Nearby list values.", "5fe7f6b0b43b"));
        }
        return values.ToArray();
    }
    internal bool Has(int number)=>fields.Any(field=>field.Number==number);
    internal static byte[] Frame(int type,byte[] body)=>Write(Integer(1,1),Data(2,Write(Integer(1,type),Data(type+1,body))));
    internal static (int Type,NearbyWire Body) ParseFrame(byte[] bytes)
    {
        var outer=Read(bytes);
        if(outer.Number(1)!=1)throw new IOException(I18n.Diagnostic("Unsupported nearby protocol version.", "2877dec04724"));
        var inner=outer.Message(2);
        long type=inner.Number(1);
        if(type is <1 or >64)throw new IOException(I18n.Diagnostic("Invalid nearby message type.", "5107f3f82135"));
        return ((int)type,inner.Message((int)type+1,required:false));
    }
    internal static async Task<byte[]> ReadFrame(Stream stream,CancellationToken token,int maximum=5*1024*1024)
    {
        var length=new byte[4];await stream.ReadExactlyAsync(length,token).ConfigureAwait(false);
        int count=BinaryPrimitives.ReadInt32BigEndian(length);
        if(count<=0 || count>maximum)throw new IOException(I18n.Diagnostic("Invalid nearby message length.", "1de5cd110ad0"));
        var frame=new byte[count];await stream.ReadExactlyAsync(frame,token).ConfigureAwait(false);return frame;
    }
    internal static async Task WriteFrame(Stream stream,byte[] frame,CancellationToken token)
    {
        if(frame.Length is <=0 or >5*1024*1024)throw new IOException(I18n.Diagnostic("Invalid nearby message length.", "1de5cd110ad0"));
        var framed=new byte[frame.Length+4];
        BinaryPrimitives.WriteInt32BigEndian(framed,frame.Length);frame.CopyTo(framed,4);
        await stream.WriteAsync(framed,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
}
