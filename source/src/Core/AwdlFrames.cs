using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// AWDL v1/v2 wire format. The radio transport supplies radiotap/802.11
// frames, while this layer deals exclusively with the AWDL IPv6 data link.
internal readonly record struct AwdlMac(ulong Value)
{
    internal static AwdlMac Read(ReadOnlySpan<byte> bytes)
    {
        ulong value=0;
        for(int i=0;i<6;i++)value=(value<<8)|bytes[i];
        return new(value);
    }
    internal void CopyTo(Span<byte> bytes)
    {
        for(int i=0;i<6;i++)bytes[i]=(byte)(Value>>(40-8*i));
    }
    internal byte[] Bytes(){var result=new byte[6];CopyTo(result);return result;}
    internal bool Unicast=>Value!=0&&(Value&0x010000000000)==0;
    internal bool Multicast=>(Value&0x010000000000)!=0;
    internal static readonly AwdlMac Broadcast=new(0xffffffffffff),Bssid=new(0x002500ff9473);
    internal byte[] LinkAddress()
    {
        var mac=Bytes();return [0xfe,0x80,0,0,0,0,0,0,(byte)(mac[0]^2),mac[1],mac[2],0xff,0xfe,mac[3],mac[4],mac[5]];
    }
    internal static AwdlMac FromLinkAddress(ReadOnlySpan<byte> ip)=>ip.Length==16&&ip[11]==0xff&&ip[12]==0xfe?
        Read([(byte)(ip[8]^2),ip[9],ip[10],ip[13],ip[14],ip[15]]):default;
    internal static AwdlMac FromMulticast(ReadOnlySpan<byte> ip)=>Read([0x33,0x33,ip[12],ip[13],ip[14],ip[15]]);
    public override string ToString()=>string.Join(":",Bytes().Select(value=>value.ToString("x2")));
}

internal sealed record AwdlTiming(ushort Counter,ushort Remaining,int Period,int Presence,byte[] Channels)
{
    internal long WindowUs=>Period*Presence*1024L;
    internal long Anchor(long now)=>now-WindowUs+Remaining*1024L;
    internal ushort BaseCounter=>(ushort)(Counter-Counter%Presence);
}
internal sealed record AwdlElection(AwdlMac Master,AwdlMac Sync,uint MasterCounter,uint Distance,uint Metric,uint OwnMetric,uint OwnCounter);
internal sealed record AwdlAdvertisement(AwdlMac Sender,AwdlTiming Timing,AwdlElection Election,string? Name,
    byte Version,int Channel,ushort FrameSequence,int TransmitDelayUs,bool Mif,byte DeviceClass=0);
internal sealed record AwdlData(AwdlMac Sender,AwdlMac Target,ushort Sequence,byte[] Packet);

internal static class AwdlFrames
{
    internal const int Mtu=1500;
    private static ReadOnlySpan<byte> DataPrefix=>[0xaa,0xaa,3,0,0x17,0xf2,8,0];
    private static ReadOnlySpan<byte> ActionPrefix=>[127,0,0x17,0xf2,8,0x10];
    private const int WifiHeader=24,ActionHeader=16;
    private static ushort U16(ReadOnlySpan<byte> source)=>BinaryPrimitives.ReadUInt16LittleEndian(source);
    private static uint U32(ReadOnlySpan<byte> source)=>BinaryPrimitives.ReadUInt32LittleEndian(source);
    private static void Put16(Span<byte> destination,int value)=>BinaryPrimitives.WriteUInt16LittleEndian(destination,(ushort)value);
    private static void Put32(Span<byte> destination,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(destination,value);

    // Radiotap has variable-length presence bitmaps and alignment relative
    // to the header start. Inspect just the fields preceding frequency.
    private static bool Wifi(ReadOnlySpan<byte> input,out ReadOnlySpan<byte> frame,out int channel,out bool padded)
    {
        frame=default;channel=0;padded=false;
        if(input.Length<8||input[0]!=0)return false;
        int length=U16(input[2..]);
        if(length<8||length>input.Length-WifiHeader)return false;
        uint mask=U32(input[4..]),word=mask;int offset=8;
        while((word&0x80000000)!=0)
        {
            if(offset+4>length)return false;
            word=U32(input[offset..]);offset+=4;
        }
        if((mask&1)!=0)offset=((offset+7)&~7)+8;
        byte flags=0;
        if((mask&2)!=0)
        {
            if(offset>=length)return false;
            flags=input[offset++];
        }
        if((flags&0x40)!=0)return false; // bad FCS
        if((mask&4)!=0)offset++;
        if((mask&8)!=0)
        {
            offset=(offset+1)&~1;
            if(offset+4>length)return false;
            int frequency=U16(input[offset..]);
            channel=frequency==2484?14:frequency is >=2412 and <=2472?(frequency-2407)/5:
                frequency is >=5160 and <=5885?(frequency-5000)/5:0;
        }
        if(offset>length)return false;
        int fcs=(flags&0x10)!=0?4:0;
        if(input.Length-length-fcs<WifiHeader)return false;
        frame=input.Slice(length,input.Length-length-fcs);
        padded=(flags&0x20)!=0;
        if(fcs!=0)
        {
            var crc=new Crc32Accumulator();
            int fc=U16(frame);
            int header=WifiHeader;
            if((fc&0x0c)==8)
            {
                if((fc&0x0300)==0x0300)header+=6;
                if((fc&0x80)!=0)header+=2+((fc&0x8000)!=0?4:0);
            }
            int payload=padded?(header+3)&~3:header;
            if(frame.Length<payload)return false;
            crc.Append(frame[..header]);crc.Append(frame[payload..]);
            if(crc.Value!=U32(input[^4..]))return false;
        }
        return true;
    }

    internal static AwdlAdvertisement? Advertisement(ReadOnlySpan<byte> input)
    {
        if(!Wifi(input,out var frame,out int channel,out _)||frame.Length<WifiHeader+ActionHeader||
            (U16(frame)&0xc7ff)!=0x00d0||(frame[22]&15)!=0||AwdlMac.Read(frame[16..])!=AwdlMac.Bssid)return null;
        var sender=AwdlMac.Read(frame[10..]);
        var action=frame[WifiHeader..];
        if(!sender.Unicast||!action[..6].SequenceEqual(ActionPrefix)||action[6] is not (0 or 3))return null;
        AwdlTiming? timing=null;AwdlElection? election=null;byte version=0,deviceClass=0;string? name=null;
        bool v2=false;
        var tlvs=action[ActionHeader..];
        while(tlvs.Length>=3)
        {
            int type=tlvs[0],length=U16(tlvs[1..]);tlvs=tlvs[3..];
            if(length>tlvs.Length)return null;
            var value=tlvs[..length];tlvs=tlvs[length..];
            switch(type)
            {
                case 4:
                    if(timing!=null||length<39)return null;
                    int period=U16(value[5..]),presence=value[27];
                    if(period!=16||presence!=4)return null; // currently supported AWDL window format
                    int remaining=U16(value[1..]);
                    if(remaining is <1 ||remaining>period*presence)return null;
                    var channels=DecodeChannels(value[33..]);
                    if(channels==null)return null;
                    timing=new(U16(value[29..]),(ushort)remaining,period,presence,channels);
                    break;
                case 5 when length>=21&&!v2:
                    var master=AwdlMac.Read(value[5..]);
                    election=new(master,sender,0,value[3],U32(value[11..]),U32(value[15..]),0);
                    break;
                case 24 when length>=40:
                    election=new(AwdlMac.Read(value),AwdlMac.Read(value[6..]),U32(value[12..]),U32(value[16..]),
                        U32(value[20..]),U32(value[24..]),U32(value[36..]));
                    v2=true;
                    break;
                case 16 when length>=4&&value[0]==3&&value[1]<=length-4:
                    try
                    {
                        var label=new UTF8Encoding(false,true).GetString(value.Slice(2,value[1]));
                        if(value[1] is >0 and <=63&&!label.Any(char.IsControl))name=label;
                    }
                    catch(DecoderFallbackException){}
                    break;
                case 21 when length>=2:version=value[0];deviceClass=value[1];break;
            }
        }
        if(tlvs.IndexOfAnyExcept((byte)0)>=0||timing==null||election==null||!election.Master.Unicast||!election.Sync.Unicast||
            election.Distance>15)return null;
        int delay=unchecked((int)(U32(action[8..])-U32(action[12..])));
        return new(sender,timing,election,name,version,channel,(ushort)(U16(frame[22..])>>4),
            delay is >=0 and <=32000?delay:0,action[6]==3,deviceClass);
    }

    private static byte[]? DecodeChannels(ReadOnlySpan<byte> value)
    {
        if(value.Length<6||value[0]!=15||value[2]!=0||value[3]!=3||U16(value[4..])!=65535)return null;
        int encoding=value[1],width=encoding==0?1:encoding is 1 or 3?2:0;
        if(width==0||value.Length<6+16*width)return null;
        var sequence=new byte[16];
        for(int i=0;i<sequence.Length;i++)
        {
            var channel=value.Slice(6+i*width,width);
            byte number=channel[encoding==1?1:0];
            sequence[i]=number is 0 or 255?(byte)0:number;
        }
        return sequence;
    }

    internal static bool ValidPacket(ReadOnlySpan<byte> packet)
    {
        if(packet.Length<40||packet.Length>Mtu||packet[0]>>4!=6||
            BinaryPrimitives.ReadUInt16BigEndian(packet[4..])+40!=packet.Length)return false;
        if(!LinkLocal(packet.Slice(8,16))||!(LinkLocal(packet.Slice(24,16))||LocalMulticast(packet.Slice(24,16))))return false;
        // Only link-local application traffic and neighbor discovery are
        // required. Never forward router advertisements, redirects or a
        // tunneled IP packet, including inside an extension header.
        return packet[6] switch
        {
            6=>packet.Length>=60,
            17=>packet.Length>=48&&BinaryPrimitives.ReadUInt16BigEndian(packet[40..]) is not (546 or 547)&&
                BinaryPrimitives.ReadUInt16BigEndian(packet[42..]) is not (546 or 547),
            58=>packet.Length>=48&&packet[40] is 1 or 2 or 3 or 4 or 128 or 129 or 135 or 136,
            _=>false
        };
    }
    internal static bool LinkLocal(ReadOnlySpan<byte> ip)=>ip.Length==16&&ip[0]==0xfe&&(ip[1]&0xc0)==0x80;
    internal static bool LocalMulticast(ReadOnlySpan<byte> ip)=>ip.Length==16&&ip[0]==0xff&&(ip[1]&15)==2;

    // The IP-only Windows adapter cannot always answer Ethernet-like
    // neighbor solicitations. Answer requests for this exact AWDL address
    // with a solicited IPv6 neighbor advertisement and its MAC option.
    internal static byte[]? NeighborReply(AwdlMac self,ReadOnlySpan<byte> request)
    {
        if(request.Length<64||request[6]!=58||request[7]!=255||request[40]!=135||request[41]!=0||
            !request.Slice(48,16).SequenceEqual(self.LinkAddress())||Checksum(request)!=0)return null;
        var response=new byte[72];response[0]=0x60;response[5]=32;response[6]=58;response[7]=255;
        self.LinkAddress().CopyTo(response,8);request.Slice(8,16).CopyTo(response.AsSpan(24));
        response[40]=136;response[44]=0x60; // solicited + override
        self.LinkAddress().CopyTo(response,48);response[64]=2;response[65]=1;self.CopyTo(response.AsSpan(66));
        BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(42),Checksum(response));
        return response;
    }
    private static ushort Checksum(ReadOnlySpan<byte> packet)
    {
        uint sum=(uint)(packet.Length-40)+58;
        for(int i=8;i<40;i+=2)sum+=BinaryPrimitives.ReadUInt16BigEndian(packet[i..]);
        for(int i=40;i+1<packet.Length;i+=2)sum+=BinaryPrimitives.ReadUInt16BigEndian(packet[i..]);
        if((packet.Length&1)!=0)sum+=(uint)packet[^1]<<8;
        while(sum>65535)sum=(sum&65535)+(sum>>16);
        return (ushort)~sum;
    }

    internal static AwdlData? Data(ReadOnlySpan<byte> input,AwdlMac self)
    {
        var packets=DataPackets(input,self);return packets.Length==1?packets[0]:null;
    }
    internal static AwdlData[] DataPackets(ReadOnlySpan<byte> input,AwdlMac self)
    {
        if(!Wifi(input,out var frame,out _,out bool padded)||AwdlMac.Read(frame[16..])!=AwdlMac.Bssid)return [];
        int fc=U16(frame);
        if((fc&0x470f)!=8)return [];
        bool qos=(fc&0x80)!=0;
        if((fc&0x70)!=0|| (frame[22]&15)!=0)return []; // no 802.11 fragmentation or protected data
        int header=WifiHeader+(qos?2:0)+(qos&&(fc&0x8000)!=0?4:0);
        if(frame.Length<header+16)return [];
        var sender=AwdlMac.Read(frame[10..]);var target=AwdlMac.Read(frame[4..]);
        if(!sender.Unicast||sender==self||target!=self&&!target.Multicast)return [];
        int payload=padded?(header+3)&~3:header;
        if(frame.Length<payload+16)return [];
        var data=frame[payload..];
        if(!qos||(frame[24]&0x80)==0)
            return DecodeData(data,self,sender,target) is {} single?[single]:[];
        // An A-MSDU contains complete, separately addressed LLC/AWDL MSDUs.
        // Validate the entire bounded aggregate before delivering any packet.
        var packets=new List<AwdlData>();
        while(!data.IsEmpty)
        {
            if(packets.Count>=16||data.Length<14)return [];
            var destination=AwdlMac.Read(data);var source=AwdlMac.Read(data[6..]);
            int length=BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
            int consumed=14+length;
            if(source!=sender||destination!=target||length<56||length>16+Mtu||consumed>data.Length||
                DecodeData(data.Slice(14,length),self,sender,destination) is not {} packet)return [];
            packets.Add(packet);
            if(consumed==data.Length)break;
            int aligned=(consumed+3)&~3;
            if(aligned>=data.Length)return [];
            data=data[aligned..];
        }
        return packets.ToArray();
    }
    private static AwdlData? DecodeData(ReadOnlySpan<byte> data,AwdlMac self,AwdlMac sender,AwdlMac target)
    {
        if(data.Length<16)return null;
        if(!data[..8].SequenceEqual(DataPrefix)||U16(data[8..])!=0x0403||
            U16(data[12..])!=0||data[14]!=0x86||data[15]!=0xdd)return null;
        var packet=data[16..];
        if(!ValidPacket(packet)||!packet.Slice(8,16).SequenceEqual(sender.LinkAddress())||
            (target==self?!packet.Slice(24,16).SequenceEqual(self.LinkAddress()):
                !LocalMulticast(packet.Slice(24,16))||target!=AwdlMac.FromMulticast(packet.Slice(24,16))))return null;
        return new(sender,target,U16(data[10..]),packet.ToArray());
    }

    private static byte[] Header(AwdlMac sender,AwdlMac target,int frameControl,ushort sequence,int payloadLength)
    {
        var result=new byte[9+WifiHeader+payloadLength];var bytes=result.AsSpan();
        Put16(bytes[2..],9);Put32(bytes[4..],4);bytes[8]=12; // basic 6 Mbit/s radiotap rate
        var frame=bytes[9..];Put16(frame,frameControl);
        target.CopyTo(frame[4..]);sender.CopyTo(frame[10..]);AwdlMac.Bssid.CopyTo(frame[16..]);
        Put16(frame[22..],(sequence&4095)<<4);
        return result;
    }
    internal static byte[] DataFrame(AwdlMac sender,AwdlMac target,ushort sequence,ReadOnlySpan<byte> packet)
    {
        if(!ValidPacket(packet)||!packet.Slice(8,16).SequenceEqual(sender.LinkAddress()))
            throw new FormatException(I18n.Diagnostic("AWDL only supports IPv6 packets of this local radio link.", "8718e7742c3f"));
        var frame=Header(sender,target,8,sequence,16+packet.Length);
        var data=frame.AsSpan(9+WifiHeader);
        DataPrefix.CopyTo(data);Put16(data[8..],0x0403);Put16(data[10..],sequence);
        data[14]=0x86;data[15]=0xdd;packet.CopyTo(data[16..]);
        return frame;
    }
    private static byte[] Sequence(byte[] channels)
    {
        if(channels.Length!=16)throw new ArgumentException(I18n.Diagnostic("AWDL channel sequence requires 16 windows.", "be2bc35b40fa"));
        var value=new byte[38];value[0]=15;value[1]=3;value[3]=3;Put16(value.AsSpan(4),65535);
        for(int i=0;i<16;i++)
        {
            value[6+2*i]=channels[i];value[7+2*i]=channels[i]==6?(byte)0x51:(byte)0x80;
        }
        return value;
    }
    private static void Tlv(Stream output,byte type,ReadOnlySpan<byte> value)
    {
        output.WriteByte(type);output.WriteByte((byte)value.Length);output.WriteByte((byte)(value.Length>>8));output.Write(value);
    }
    internal static byte[] ActionFrame(AwdlMac self,ushort seq,AwdlTiming timing,AwdlElection election,
        string name,int channel,byte[] socialChannels,bool mif,long nowUs,string country="XX")
    {
        using var payload=new MemoryStream();
        var action=new byte[ActionHeader];ActionPrefix.CopyTo(action);action[6]=mif?(byte)3:(byte)0;
        Put32(action.AsSpan(8),(uint)nowUs);Put32(action.AsSpan(12),(uint)nowUs);payload.Write(action);
        var sequence=Sequence(timing.Channels);
        var sync=new byte[33+sequence.Length+2];sync[0]=timing.Channels[(timing.Counter/4+1)%16];Put16(sync.AsSpan(1),timing.Remaining);
        sync[3]=(byte)channel;Put16(sync.AsSpan(5),16);Put16(sync.AsSpan(7),110);
        Put16(sync.AsSpan(9),0x1800);Put16(sync.AsSpan(11),16);Put16(sync.AsSpan(13),16);
        Put16(sync.AsSpan(15),(timing.Remaining-1)%16+1);
        sync[17]=sync[18]=sync[19]=sync[20]=3;election.Master.CopyTo(sync.AsSpan(21));sync[27]=4;
        Put16(sync.AsSpan(29),timing.Counter);Put16(sync.AsSpan(31),timing.Counter);sequence.CopyTo(sync,33);
        Tlv(payload,4,sync);
        var oldElection=new byte[21];oldElection[3]=(byte)election.Distance;
        election.Master.CopyTo(oldElection.AsSpan(5));Put32(oldElection.AsSpan(11),election.Metric);
        Put32(oldElection.AsSpan(15),election.OwnMetric);Tlv(payload,5,oldElection);
        var channelTlv=new byte[sequence.Length+3];sequence.CopyTo(channelTlv,0);Tlv(payload,18,channelTlv);
        var newElection=new byte[40];election.Master.CopyTo(newElection);election.Sync.CopyTo(newElection.AsSpan(6));
        Put32(newElection.AsSpan(12),election.MasterCounter);Put32(newElection.AsSpan(16),election.Distance);
        Put32(newElection.AsSpan(20),election.Metric);Put32(newElection.AsSpan(24),election.OwnMetric);
        Put32(newElection.AsSpan(36),election.OwnCounter);Tlv(payload,24,newElection);
        Tlv(payload,6,new byte[9]);
        if(mif)
        {
            byte[] label=Encoding.UTF8.GetBytes(name);
            var arpa=new byte[4+label.Length];arpa[0]=3;arpa[1]=(byte)label.Length;label.CopyTo(arpa,2);
            arpa[^2]=0xc0;arpa[^1]=0x0c;Tlv(payload,16,arpa);
        }
        var dataPath=new byte[15];Put16(dataPath,0x0304);
        if(country.Length!=2||country.Any(value=>value is <'A' or >'Z'))throw new FormatException(I18n.Diagnostic("Invalid AWDL country code.", "1d2ba079d022"));
        dataPath[2]=(byte)country[0];dataPath[3]=(byte)country[1];dataPath[4]=(byte)' ';
        int mask=0;
        foreach(byte social in socialChannels)mask|=social==6?1:social==44?2:4;
        Put16(dataPath.AsSpan(5),mask);self.CopyTo(dataPath.AsSpan(7));Tlv(payload,12,dataPath);
        // Desktop device class used for interoperability with AWDL peers.
        Tlv(payload,21,[0x21,1]);
        var bytes=Header(self,AwdlMac.Broadcast,0xd0,seq,(int)payload.Length);
        payload.GetBuffer().AsSpan(0,(int)payload.Length).CopyTo(bytes.AsSpan(9+WifiHeader));
        return bytes;
    }
}
