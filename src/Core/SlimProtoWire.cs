using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class SlimProtoWire
{
    internal sealed record Message(string Type,byte[] Data);
    internal sealed record Codec(char Format,char SampleSize,char SampleRate,char Channels,char Endian)
    {
        internal static Codec Read(ReadOnlySpan<byte> bytes)
        {
            if(bytes.Length<5)throw new IOException(I18n.Diagnostic("Incomplete SlimProto audio format.", "7ac27eb82229"));
            var codec=new Codec((char)bytes[0],(char)bytes[1],(char)bytes[2],(char)bytes[3],(char)bytes[4]);
            if(codec.Format is not ('p' or 'm' or 'f' or 'o' or 'a' or 'l' or 'w' or 'u' or '?'))
                throw new IOException(I18n.Diagnostic("The SlimProto audio format is not supported.", "a32b0af5dc26"));
            return codec;
        }
    }
    internal sealed record Source(Codec Codec,int AutoStart,int BufferMs,uint ReplayGain,bool Invert,bool LeftOnly,bool RightOnly,
        string Path,AuthenticationHeaderValue? Authorization,long? Offset);
    internal static byte[] Hello(byte[] identity)
    {
        if(identity.Length!=6)throw new FormatException(I18n.Diagnostic("Invalid SlimProto player identity.", "08cdae3ca075"));
        // A local application identity, independent of the computer's physical adapters.
        byte[] capabilities=Encoding.ASCII.GetBytes("Model=squeezeplay,ModelName=MultiTunnelDL,Firmware=1.0,MaxSampleRate=192000,MultiTunnelDLGapless=1,flc,pcm,mp3,ogg,aac,alc,wma,ops");
        byte[] body=new byte[36+capabilities.Length];body[0]=12;identity.CopyTo(body,2);
        body[34]=(byte)'e';body[35]=(byte)'n';capabilities.CopyTo(body,36);return body;
    }
    internal static byte[] Name(string name)=>[0,..Encoding.UTF8.GetBytes(name),0];
    internal static byte[] Packet(string type,ReadOnlySpan<byte> payload)
    {
        if(type.Length!=4||payload.Length>65536)throw new FormatException(I18n.Diagnostic("Invalid SlimProto broadcasting frame.", "6be36baefd0b"));
        byte[] buffer=new byte[8+payload.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(buffer,0);BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(4),(uint)payload.Length);
        payload.CopyTo(buffer.AsSpan(8));return buffer;
    }
    internal static async Task<Message> Read(Stream stream,CancellationToken token)
    {
        byte[] size=new byte[2];await stream.ReadExactlyAsync(size,token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadUInt16BigEndian(size);
        if(length<4||length>32768)throw new IOException(I18n.Diagnostic("Invalid SlimProto frame length.", "0552805fb0af"));
        byte[] packet=new byte[length];await stream.ReadExactlyAsync(packet,token).ConfigureAwait(false);
        return new(Encoding.ASCII.GetString(packet,0,4),packet[4..]);
    }
    internal static uint U32(ReadOnlySpan<byte> bytes,int offset)
    {
        if(offset<0||bytes.Length-offset<4)throw new IOException(I18n.Diagnostic("Incomplete SlimProto value.", "d3413c42fd2b"));
        return BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
    }
    internal static byte[] Status(string code,uint clock,long received,long queued,long elapsed,uint timestamp=0,ushort error=0)
    {
        if(code.Length!=4||received<0||queued<0||elapsed<0)throw new FormatException(I18n.Diagnostic("Invalid SlimProto status.", "ee8c56061526"));
        // Network framing is separate from the 53-byte status body.
        byte[] body=new byte[53];Encoding.ASCII.GetBytes(code).CopyTo(body,0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(7),65536);
        BinaryPrimitives.WriteUInt64BigEndian(body.AsSpan(15),(ulong)received);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(23),ushort.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(25),clock);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(29),524288);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(33),(uint)Math.Min(524288,queued));
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(37),(uint)Math.Min(uint.MaxValue,elapsed/1000));
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(43),(uint)Math.Min(uint.MaxValue,elapsed));
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(47),timestamp);
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(51),error);
        return body;
    }
    internal static Source StreamSource(ReadOnlySpan<byte> data,LocalLink link,IPAddress peer,int port,int localBufferMs)
    {
        if(data.Length is <28 or >16384||data[0]!='s'||data[1] is <(byte)'0' or >(byte)'3')
            throw new IOException(I18n.Diagnostic("Invalid SlimProto streaming request.", "71646e2de6bd"));
        var codec=Codec.Read(data[2..7]);int auto=data[1]-'0';
        if(codec.Format=='?'&&auto<2)throw new IOException(I18n.Diagnostic("SlimProto must agree on the audio format before the decoded stream.", "c1388756fc2f"));
        int suppliedPort=BinaryPrimitives.ReadUInt16BigEndian(data[18..20]);
        var suppliedAddress=new IPAddress(data[20..24]);
        if(suppliedPort!=port||!suppliedAddress.Equals(IPAddress.Any)&&!link.IsPeer(suppliedAddress,peer)||
            (data[11]&0x20)!=0)throw new IOException(I18n.Diagnostic("SlimProto has suggested a different media endpoint, or TLS, using only the shared LMS data port.", "6d41333e244d"));
        string header=new UTF8Encoding(false,true).GetString(data[24..]).TrimEnd('\0');
        if(header.Length>8192||!header.EndsWith("\r\n\r\n",StringComparison.Ordinal))throw new IOException("Invalid SlimProto HTTP head.");
        var lines=header[..^4].Split("\r\n",StringSplitOptions.None);
        var first=lines[0].Split(' ');
        if(first.Length!=3||first[0]!="GET"||first[2] is not ("HTTP/1.0" or "HTTP/1.1")||
            !first[1].StartsWith('/')||first[1].StartsWith("//",StringComparison.Ordinal)||first[1].Contains('\\')||
            first[1].Any(char.IsControl)||first[1].Contains('#')||!Uri.TryCreate(new UriBuilder("http",peer.ToString(),port).Uri,first[1],out var uri)||
            !IPAddress.TryParse(uri.IdnHost.Replace("%25","%"),out var host)||!link.IsPeer(host,peer)||uri.Port!=port)
            throw new IOException(I18n.Diagnostic("SlimProto did not offer a local HTTP media path.", "16fcfef234dc"));
        AuthenticationHeaderValue? authentication=null;long? offset=null;
        foreach(string line in lines.Skip(1))
        {
            int separator=line.IndexOf(':');
            if(separator<=0||line.Any(character=>character=='\0'||character=='\r'||character=='\n'))
                throw new IOException(I18n.Diagnostic("Invalid SlimProto HTTP head.", "ce1bd3cc57d1"));
            string key=line[..separator].Trim(),value=line[(separator+1)..].Trim();
            if(key.Equals("Authorization",StringComparison.OrdinalIgnoreCase))
            {
                if(authentication!=null||!AuthenticationHeaderValue.TryParse(value,out authentication)||
                    !authentication.Scheme.Equals("Basic",StringComparison.OrdinalIgnoreCase)||authentication.Parameter is not {Length:>0 and <=2048})
                    throw new IOException(I18n.Diagnostic("Unsupported SlimProto media registration.", "dc13cd529e73"));
            }
            if(key.Equals("Range",StringComparison.OrdinalIgnoreCase))
            {
                if(offset!=null||!RangeHeaderValue.TryParse(value,out var range)||range.Unit!="bytes"||range.Ranges.Count!=1||
                    range.Ranges.First().From is not long from||range.Ranges.First().To!=null)
                    throw new IOException(I18n.Diagnostic("Unsupported SlimProto byte range.", "d77bd6e83200"));
                offset=from;
            }
        }
        int buffer= Math.Clamp(Math.Max(localBufferMs,data[12]*100),50,2000);
        byte flags=data[11];uint gain=U32(data,14);
        return new(codec,auto,buffer,gain,(flags&3)==3,(flags&0x0c)==8,(flags&0x0c)==4,uri.PathAndQuery,authentication,offset);
    }
    internal static string[] DecoderFormat(Codec codec)
    {
        if(codec.Format!='p')return codec.Format switch
        {'m'=>["-f","mp3"],'f' when codec.SampleSize!='o'=>["-f","flac"],'f' or 'o' or 'u'=>["-f","ogg"],
         'a' when codec.SampleSize=='2'=>["-f","aac"],'a' when codec.SampleSize=='5'=>["-f","mov"],
         'l'=>["-f","mov"],'w'=>["-f","asf"],'a'=>[],_=>throw new IOException(I18n.Diagnostic("SlimProto decoder format is missing.", "915ae391ac5b"))};
        if(codec.SampleSize=='?'||codec.SampleRate=='?'||codec.Channels=='?'||codec.Endian=='?')return [];
        int rate=codec.SampleRate switch{'0'=>11025,'1'=>22050,'2'=>32000,'3'=>44100,'4'=>48000,'5'=>8000,'6'=>12000,'7'=>16000,
            '8'=>24000,'9'=>96000,':'=>88200,';'=>176400,'<'=>192000,'='=>352800,'>'=>384000,_=>0};
        if(rate==0||codec.Channels is not ('1' or '2')||codec.Endian is not ('0' or '1'))
            throw new IOException(I18n.Diagnostic("Invalid SlimProto-PCM format.", "db8e2ff7dac4"));
        string bits=codec.SampleSize switch{'0'=>"u8",'1'=>"s16",'2'=>"s24",'3'=>"s32",_=>throw new IOException(I18n.Diagnostic("Invalid SlimProto-PCM bit depth.", "2d67148b3b5c"))};
        string format=bits=="u8"?bits:bits+(codec.Endian=='1'?"le":"be");
        return ["-f",format,"-ar",rate.ToString(CultureInfo.InvariantCulture),"-ac",codec.Channels.ToString()];
    }
}
