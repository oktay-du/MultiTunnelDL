using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// Shared DNS-SD packet framing for local-only device discovery.
internal static class DnsSdWire
{
    internal sealed record Question(string Name,int Type,int Class);
    internal sealed record Resource(string Owner,int Type,int Class,uint Ttl,int Offset,int Length);
    internal sealed record Packet(int Flags,int Id,Question[] Questions,Resource[] Records);
    internal sealed record Answer(string Owner,int Type,uint Ttl,byte[] Data,bool Flush=false);
    private static readonly UTF8Encoding Utf8=new(false,true);

    internal static string Name(byte[] data,ref int offset)
    {
        var labels=new List<string>();
        int cursor=offset,after=-1,hops=0,total=0;
        while(true)
        {
            if(cursor<0 || cursor>=data.Length || ++hops>128)throw new IOException(I18n.Diagnostic("Invalid mDNS name.", "d4565ab4bb9d"));
            int size=data[cursor++];
            if(size==0){offset=after<0?cursor:after;return string.Join(".",labels);}
            if((size&0xc0)==0xc0)
            {
                if(cursor>=data.Length)throw new IOException(I18n.Diagnostic("Cut-off mDNS pointer.", "fda187d9cc88"));
                int pointer=((size&63)<<8)|data[cursor++];
                if(pointer>=cursor-2)throw new IOException(I18n.Diagnostic("Invalid mDNS pointer.", "0fd346e14d3a"));
                if(after<0)after=cursor;cursor=pointer;continue;
            }
            if(size>63 || cursor+size>data.Length || total+size+1>255)throw new IOException(I18n.Diagnostic("Invalid mDNS label.", "73bae2820fbe"));
            string label;
            try{label=Utf8.GetString(data,cursor,size);}
            catch(DecoderFallbackException error){throw new IOException(I18n.Diagnostic("Invalid mDNS characters.", "0a7676c2bc3f"),error);}
            if(label.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Invalid mDNS name.", "d4565ab4bb9d"));
            labels.Add(label);cursor+=size;total+=size+1;
        }
    }
    internal static ushort U16(byte[] bytes,ref int offset)
    {
        if(offset<0 || offset>bytes.Length-2)throw new IOException(I18n.Diagnostic("mDNS message cut off.", "4c8139936228"));
        ushort result=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset));offset+=2;return result;
    }
    internal static uint U32(byte[] bytes,ref int offset)
    {
        if(offset<0 || offset>bytes.Length-4)throw new IOException(I18n.Diagnostic("mDNS message cut off.", "4c8139936228"));
        uint result=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset));offset+=4;return result;
    }
    internal static Packet Parse(byte[] data)
    {
        int cursor=0,id=U16(data,ref cursor),flags=U16(data,ref cursor),questions=U16(data,ref cursor),
            answer=U16(data,ref cursor),authority=U16(data,ref cursor),additional=U16(data,ref cursor);
        int count=answer+authority+additional;
        if(questions>64 || count>128)throw new IOException(I18n.Diagnostic("mDNS message too large.", "2a532bbef0de"));
        var q=new List<Question>();var r=new List<Resource>();
        for(int i=0;i<questions;i++)q.Add(new(Name(data,ref cursor),U16(data,ref cursor),U16(data,ref cursor)));
        for(int i=0;i<count;i++)
        {
            string name=Name(data,ref cursor);int type=U16(data,ref cursor),cls=U16(data,ref cursor);
            uint ttl=U32(data,ref cursor);int length=U16(data,ref cursor);
            if(cursor>data.Length-length)throw new IOException(I18n.Diagnostic("mDNS resource cut off.", "62b793092801"));
            r.Add(new(name,type,cls,ttl,cursor,length));cursor+=length;
        }
        return new(flags,id,q.ToArray(),r.ToArray());
    }
    internal static void Put16(Stream stream,int value)
    {Span<byte> bytes=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(bytes,checked((ushort)value));stream.Write(bytes);}
    internal static void Put32(Stream stream,uint value)
    {Span<byte> bytes=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,value);stream.Write(bytes);}
    internal static void PutName(Stream stream,string name)
    {
        int total=1;
        foreach(string label in name.Split('.'))
        {
            byte[] bytes=Utf8.GetBytes(label);
            total+=1+bytes.Length;
            if(bytes.Length is <1 or >63 || total>255 || label.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid mDNS name.", "d4565ab4bb9d"));
            stream.WriteByte((byte)bytes.Length);stream.Write(bytes);
        }
        stream.WriteByte(0);
    }
    internal static byte[] NameData(string name)
    {using var stream=new MemoryStream();PutName(stream,name);return stream.ToArray();}
    internal static byte[] Query(int id,string name,int type,bool unicast=true)
        =>QueryMany(id,[(name,type)],unicast);
    internal static byte[] QueryMany(int id,(string Name,int Type)[] questions,bool unicast=true)
    {
        if(questions.Length is <1 or >32)throw new FormatException(I18n.Diagnostic("Invalid number of local DNS SD queries.", "cba14958848d"));
        using var stream=new MemoryStream();
        Put16(stream,id);Put16(stream,0);Put16(stream,questions.Length);Put16(stream,0);Put16(stream,0);Put16(stream,0);
        foreach(var question in questions)
        {PutName(stream,question.Name);Put16(stream,question.Type);Put16(stream,unicast?0x8001:1);}
        return stream.ToArray();
    }
    internal static byte[] ServiceData(int port,string host)
    {
        using var stream=new MemoryStream();Put16(stream,0);Put16(stream,0);Put16(stream,port);PutName(stream,host);
        return stream.ToArray();
    }
    internal static byte[] TxtData(IEnumerable<string> attributes)
    {
        using var stream=new MemoryStream();
        foreach(string value in attributes)
        {
            byte[] bytes=Utf8.GetBytes(value);
            if(bytes.Length>255 || stream.Length+bytes.Length>4095)throw new FormatException(I18n.Diagnostic("mDNS-TXT field too large.", "d3ceace31f2d"));
            stream.WriteByte((byte)bytes.Length);stream.Write(bytes);
        }
        return stream.ToArray();
    }
    internal static Dictionary<string,string> Txt(byte[] packet,Resource record)
    {
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int cursor=record.Offset,end=cursor+record.Length;
        while(cursor<end)
        {
            int len=packet[cursor++];
            if(len>end-cursor || fields.Count>=32)throw new IOException(I18n.Diagnostic("Invalid mDNS-TXT field.", "becbeda7e2cc"));
            string field;
            try{field=Utf8.GetString(packet,cursor,len);}
            catch(DecoderFallbackException error){throw new IOException(I18n.Diagnostic("Invalid mDNS-TXT field.", "becbeda7e2cc"),error);}
            cursor+=len;
            int split=field.IndexOf('=');
            string key=split<0?field:field[..split];
            if(key.Length is >0 and <=64 && !key.Any(char.IsControl))
                fields.TryAdd(key,split<0?"":field[(split+1)..]);
        }
        return fields;
    }
    internal static byte[] Response(int id,IEnumerable<Answer> records,Question[]? echoed=null,bool legacy=false)
    {
        var answers=records.ToArray();echoed??=[];
        using var stream=new MemoryStream();
        Put16(stream,id);Put16(stream,0x8400);Put16(stream,echoed.Length);Put16(stream,answers.Length);Put16(stream,0);Put16(stream,0);
        foreach(var question in echoed)
        {PutName(stream,question.Name);Put16(stream,question.Type);Put16(stream,question.Class&0x7fff);}
        foreach(var answer in answers)
        {
            PutName(stream,answer.Owner);Put16(stream,answer.Type);Put16(stream,answer.Flush && !legacy?0x8001:1);
            Put32(stream,answer.Ttl);Put16(stream,answer.Data.Length);stream.Write(answer.Data);
        }
        return stream.ToArray();
    }
}
