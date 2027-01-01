using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// Xiaomi Lyra DNS-SD AppData layout documented by HyperClix (MIT).
internal static class XiaomiLyraDiscovery
{
    internal sealed record Endpoint(string Name,int Port,int DeviceType);
    internal static Endpoint? Parse(string? encoded)
    {
        if(string.IsNullOrWhiteSpace(encoded)||encoded.Length>512)return null;
        string input=encoded.Trim();
        if(input.Length%4==1)return null;
        input=input.PadRight((input.Length+3)/4*4,'=');
        byte[] data;
        try{data=Convert.FromBase64String(input);}
        catch(FormatException){return null;}
        if(data.Length<7||data[2] is 4 or 14 or 21)return null;
        int flags=BinaryPrimitives.ReadUInt16BigEndian(data),offset=7;
        if((flags&1)!=0)offset+=2;
        if((flags&2)!=0)offset+=2;
        if((flags&4)!=0)offset+=3;
        if(offset>data.Length)return null;
        string name="";
        int port=0;
        while(offset<data.Length)
        {
            if(offset+2>data.Length)return null;
            int tag=data[offset++],length=data[offset++];
            if(length>data.Length-offset)return null;
            var field=data.AsSpan(offset,length);
            if(tag==2)
            {
                try{name=TvLibrary.Title(new UTF8Encoding(false,true).GetString(field),100);}
                catch(DecoderFallbackException){return null;}
            }
            if(tag==10&&length>=3&&(field[0]&1)!=0)
            {
                if(port!=0)return null;
                port=BinaryPrimitives.ReadUInt16BigEndian(field[1..]);
            }
            offset+=length;
        }
        return port>0?new(name,port,data[2]):null;
    }
}
