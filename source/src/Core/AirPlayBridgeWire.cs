using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// Private inherited streams to the separately built AirPlay protocol helper.
// The helper emits bounded codec frames and never receives application
// credentials or arbitrary file paths.
internal static class AirPlayBridgeWire
{
    internal const byte Ready=1,Offer=2,Pin=3,VideoFormat=4,AudioFormat=5,Video=6,Audio=7,End=8,Error=9,Pause=10,Resume=11;
    internal sealed record Frame(byte Kind,ulong Nanoseconds,byte[] Payload);
    internal sealed record Advertisement(int Port,string DeviceId,string[] AirPlay,string[] Raop);
    internal static async Task<Frame> Read(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[20];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        byte kind=header[5];
        if(!header.AsSpan(0,4).SequenceEqual("MTAP"u8) || header[4]!=1 || header[6]!=0 || header[7]!=0 ||
            kind is <Ready or >Resume)throw new IOException(I18n.Diagnostic("Invalid AirPlay compatibility data stream.", "18c51b95421e"));
        uint length=BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
        bool valid=kind switch
        {
            Ready=>length is >=12 and <=8192,
            Offer or Error=>length is >=1 and <=1024,
            Pin=>length==4,
            VideoFormat=>length is 4 or 5,
            AudioFormat=>length==11,
            Video=>length is >=4 and <=16*1024*1024,
            Audio=>length is >=5 and <=65540,
            _=>length==0
        };
        if(!valid)throw new IOException(I18n.Diagnostic("AirPlay compatibility message exceeds the receiving limit.", "c48db7f06d0a"));
        ulong timestamp=BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(12));
        if(kind==Audio && timestamp==0)throw new IOException(I18n.Diagnostic("AirPlay media timestamp is missing.", "579bc461043d"));
        byte[] bytes=new byte[(int)length];await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
        return new(kind,timestamp,bytes);
    }
    internal static Advertisement ParseAdvertisement(byte[] payload)
    {
        if(payload.Length<12)throw new IOException(I18n.Diagnostic("AirPlay service announcement is missing.", "c72645b36164"));
        int port=BinaryPrimitives.ReadUInt16BigEndian(payload);
        string id=string.Join(':',payload.AsSpan(2,6).ToArray().Select(value=>value.ToString("X2")));
        if(port==0 || (payload[2]&3)!=2)throw new IOException(I18n.Diagnostic("Invalid AirPlay receiver identifier.", "c2fd127f9dd9"));
        int offset=8;
        string[] ReadTxt()
        {
            if(payload.Length-offset<2)throw new IOException(I18n.Diagnostic("AirPlay service announcement is incomplete.", "efa34137b44e"));
            int length=BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(offset));offset+=2;
            if(length is <1 or >4096 || length>payload.Length-offset)throw new IOException(I18n.Diagnostic("Invalid AirPlay TXT length.", "efe5ea8b18d3"));
            int end=offset+length;var values=new List<string>();var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while(offset<end)
            {
                int count=payload[offset++];
                if(count==0 || count>end-offset || values.Count>=64)throw new IOException(I18n.Diagnostic("Invalid AirPlay TXT entry.", "bb71179d7eaa"));
                string value=new UTF8Encoding(false,true).GetString(payload,offset,count);offset+=count;
                int separator=value.IndexOf('=');
                if(separator<=0 || !keys.Add(value[..separator]) || value.Any(char.IsControl))
                    throw new IOException(I18n.Diagnostic("Invalid AirPlay TXT key.", "e1eeea758561"));
                values.Add(value);
            }
            return values.ToArray();
        }
        var air=ReadTxt();var raop=ReadTxt();
        if(offset!=payload.Length || !air.Any(value=>value.Equals("deviceid="+id,StringComparison.OrdinalIgnoreCase)) ||
            !air.Any(value=>value.StartsWith("pk=",StringComparison.Ordinal) && value.Length==67))
            throw new IOException(I18n.Diagnostic("AirPlay service identifier does not match.", "973faa3beae8"));
        return new(port,id,air,raop);
    }
    internal static string Text(byte[] bytes)=>TvLibrary.Title(new UTF8Encoding(false,true).GetString(bytes),120);
    internal static ulong FixedTimestamp(ulong nanotime)=>unchecked((ulong)(((UInt128)nanotime<<32)/1000000000UL));
}
