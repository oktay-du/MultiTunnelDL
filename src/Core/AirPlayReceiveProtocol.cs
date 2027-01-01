using System.Globalization;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class AirPlayReceiveProtocol
{
    internal const string AirPlayService="_airplay._tcp.local",RaopService="_raop._tcp.local";
    internal static ulong FeatureBits(bool transient,bool photo=true,bool media=true,bool mirror=false,bool ptp=false,bool fairPlay=false)=>
        (1UL<<9)|(1UL<<15)|(1UL<<16)|(1UL<<17)|(1UL<<19)|(1UL<<20)|(1UL<<30)|(1UL<<40)|
        (transient?1UL<<48:0)|(photo?1UL<<1:0)|(media?(1UL<<0)|(1UL<<49):0)|(mirror?1UL<<7:0)|(ptp?1UL<<41:0)|
        (fairPlay?1UL<<14:0);
    internal static string Features(ulong value)=>$"0x{(uint)value:X},0x{value>>32:X}";
    internal static long Integer(IReadOnlyDictionary<string,object?> map,string name,long otherwise=0)=>
        map.TryGetValue(name,out var value)?value switch{long number=>number,int number=>number,_=>throw new FormatException(I18n.Diagnostic("Invalid AirPlay numerical value.", "503d5a67c800"))}:otherwise;
    internal static ulong Unsigned(IReadOnlyDictionary<string,object?> map,string name)=>
        map.TryGetValue(name,out var value)?value switch{long number=>unchecked((ulong)number),ulong number=>number,int number when number>=0=>(ulong)number,
            _=>throw new FormatException(I18n.Diagnostic("Invalid AirPlay numerical value.", "503d5a67c800"))}:throw new FormatException(I18n.Diagnostic("AirPlay time anchor is missing.", "5787e54b2e0f"));
    internal static string Text(IReadOnlyDictionary<string,object?> map,string name)=>
        map.GetValueOrDefault(name) as string??"";
    internal static double Number(IReadOnlyDictionary<string,object?> fields,string name,double otherwise=0)=>
        fields.GetValueOrDefault(name) switch{double value when double.IsFinite(value)=>value,long value=>value,int value=>value,_=>otherwise};
    internal static Dictionary<string,object?>[] Streams(Dictionary<string,object?> root)
    {
        if(!root.TryGetValue("streams",out var value))return [];
        if(value is not object?[] streams || streams.Length is <1 or >2 || streams.Any(item=>item is not Dictionary<string,object?>))
            throw new FormatException(I18n.Diagnostic("Invalid AirPlay track list.", "a0656a713649"));
        return streams.Cast<Dictionary<string,object?>>().ToArray();
    }
    internal static byte[] Info(AirPlayReceiverIdentity identity,string name,bool transient,bool busy,bool photo=true,bool media=true,bool mirror=false,bool ptp=false,bool fairPlay=false)
    {
        ulong features=FeatureBits(transient,photo,media,mirror,ptp,fairPlay);long flags=(1<<3)|(1<<9)|(busy?1<<17:0);
        return AirPlayPlist.WriteBinary(new Dictionary<string,object>
        {
            ["deviceid"]=identity.DeviceId,["macAddress"]=identity.DeviceId,["name"]=name,["model"]="MultiTunnelDL",
            ["manufacturer"]="MultiTunnelDL",["features"]=(long)features,["statusFlags"]=flags,["srcvers"]="320.20",
            ["protovers"]="1.1",["pi"]=identity.DeviceId,["pk"]=identity.Public(),["vv"]=2,
            ["initialVolume"]=0d,["keepAliveLowPower"]=false,["keepAliveSendStatsAsBody"]=false,
            ["audioFormats"]=new object[]{new Dictionary<string,object>
                {["type"]=96,["audioInputFormats"]=0,["audioOutputFormats"]=mirror?AirPlayReceiveFormat.MirrorSupported:AirPlayReceiveFormat.Supported},
                new Dictionary<string,object>{["type"]=103,["audioInputFormats"]=0,["audioOutputFormats"]=AirPlayReceiveFormat.Supported}},
            ["audioLatencies"]=new object[]{new Dictionary<string,object>
                {["type"]=96,["audioType"]="default",["inputLatencyMicros"]=0,["outputLatencyMicros"]=150000}},
            ["supportedFormats"]=mirror?AirPlayReceiveFormat.MirrorSupported:AirPlayReceiveFormat.Supported
        },extended:true);
    }
    internal static string[] AirPlayTxt(AirPlayReceiverIdentity identity,bool transient,bool photo=true,bool media=true,bool mirror=false,bool ptp=false,bool fairPlay=false)=>
        ["deviceid="+identity.DeviceId,"features="+Features(FeatureBits(transient,photo,media,mirror,ptp,fairPlay)),
         "model=MultiTunnelDL","srcvers=320.20","protovers=1.1","flags=0x208","vv=2","pi="+identity.DeviceId,
         "pk="+Convert.ToHexStringLower(identity.Public())];
    internal static string[] RaopTxt(AirPlayReceiverIdentity identity,bool transient,bool photo=true,bool media=true,bool mirror=false,bool ptp=false,bool fairPlay=false)=>
        ["ft="+Features(FeatureBits(transient,photo,media,mirror,ptp,fairPlay)),"am=MultiTunnelDL","vs=320.20","vn=65537",
         mirror?"cn=0,1,2,3":"cn=0,1,2","ch=2","sr=44100","ss=16","tp=UDP","md=0,1,2","sf=0x208","pw=false",
         "pk="+Convert.ToHexStringLower(identity.Public())];
    internal static Dictionary<string,string> Parameters(byte[] body)
    {
        if(body.Length>65536)throw new FormatException(I18n.Diagnostic("AirPlay control parameters too large.", "055a1223661c"));
        string text=new UTF8Encoding(false,true).GetString(body);
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            int colon=line.IndexOf(':');
            if(colon<1 || colon>128 || line.Any(char.IsControl) || !fields.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim()) ||
                fields.Count>32)throw new FormatException(I18n.Diagnostic("Invalid AirPlay control parameters.", "55b2642de7ac"));
        }
        return fields;
    }
    internal static (Uri Uri,double Start) Play(AirPlayHapTransport.Incoming request,LocalLink link,IPAddress peer)
    {
        string address;double start=0;
        if(request.Body.AsSpan().StartsWith("bplist00"u8))
        {
            var map=AirPlayPlist.ReadObject(request.Body);address=Text(map,"Content-Location");start=Number(map,"Start-Position-Seconds");
            if(map.ContainsKey("rate") && Number(map,"rate",1) is not (0 or 1))throw new FormatException(I18n.Diagnostic("Invalid AirPlay playback rate.", "e46f9d68a6f3"));
        }
        else
        {
            var fields=Parameters(request.Body);address=fields.GetValueOrDefault("Content-Location")??"";
            if(fields.TryGetValue("Start-Position",out var value) && !double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out start))
                throw new FormatException(I18n.Diagnostic("Invalid AirPlay starting position.", "5819839a5a54"));
        }
        if(!double.IsFinite(start) || start<0 || start>604800)throw new FormatException(I18n.Diagnostic("Invalid AirPlay starting position.", "5819839a5a54"));
        return (LocalPeerMedia.Address(link,peer,address),start);
    }
    internal static (ushort? Sequence,uint? Timestamp) RtpInfo(string value)
    {
        ushort? sequence=null;uint? timestamp=null;
        foreach(string pair in value.Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            if(pair.StartsWith("seq=",StringComparison.OrdinalIgnoreCase) && ushort.TryParse(pair[4..],out ushort n))sequence=n;
            if(pair.StartsWith("rtptime=",StringComparison.OrdinalIgnoreCase) && uint.TryParse(pair[8..],out uint time))timestamp=time;
        }
        return (sequence,timestamp);
    }
    internal static EmbeddedArtwork? Artwork(byte[] bytes,string mime)
    {
        if(bytes.Length is <24 or >512*1024)return null;
        if(mime=="image/png")
        {
            try{_=CaptionPng.Dimensions(bytes);return new(bytes,mime,"AirPlay",3);}
            catch(FormatException){return null;}
        }
        if(mime!="image/jpeg"||bytes[0]!=0xff||bytes[1]!=0xd8)return null;
        int position=2;
        while(position+4<=bytes.Length)
        {
            if(bytes[position++]!=0xff)return null;
            while(position<bytes.Length&&bytes[position]==0xff)position++;
            if(position>=bytes.Length)return null;
            byte marker=bytes[position++];
            if(marker is 0xd9 or 0xda)return null;
            if(marker is 0x01 or >=0xd0 and <=0xd7)continue;
            if(position+2>bytes.Length)return null;
            int length=(bytes[position]<<8)|bytes[position+1];
            if(length<2||position+length>bytes.Length)return null;
            if(marker is >=0xc0 and <=0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if(length<8)return null;
                int h=(bytes[position+3]<<8)|bytes[position+4],w=(bytes[position+5]<<8)|bytes[position+6];
                return w is >0 and <=4096&&h is >0 and <=4096&&(long)w*h<=8388608?new(bytes,mime,"AirPlay",3):null;
            }
            position+=length;
        }
        return null;
    }
    internal static (long Position,long Duration)? Progress(string value,int rate)
    {
        string[] fields=value.Split('/');
        if(rate is <8000 or >192000||fields.Length!=3||
            !uint.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out uint start)||
            !uint.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint current)||
            !uint.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out uint end))return null;
        uint elapsed=unchecked(current-start),duration=unchecked(end-start);
        if(elapsed>duration||duration==0)return null;
        return ((long)elapsed*1000/rate,(long)duration*1000/rate);
    }
    internal static (string Title,string Artist,string Album) Metadata(byte[] bytes)
    {
        string title="",artist="",album="";int count=0;
        Read(bytes,0);
        void Read(ReadOnlySpan<byte> data,int depth)
        {
            if(depth>6)return;
            int offset=0;
            while(data.Length-offset>=8 && ++count<=256)
            {
                string tag=Encoding.ASCII.GetString(data.Slice(offset,4));
                uint length=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[(offset+4)..]);offset+=8;
                if(length>(uint)(data.Length-offset))return;
                var field=data.Slice(offset,(int)length);offset+=(int)length;
                if(tag is "mlit" or "cmst" or "msrv")Read(field,depth+1);
                else if((tag is "minm" or "asar" or "asal") && length<=4096)
                {
                    string text=TvLibrary.Title(Encoding.UTF8.GetString(field),180);
                    if(tag=="minm")title=text;else if(tag=="asar")artist=text;else album=text;
                }
            }
        }
        return (title,artist,album);
    }
}
