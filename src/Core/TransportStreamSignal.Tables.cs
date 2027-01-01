using System.Text;

namespace MultiTunnelDL.Core;

public sealed record TvTransportLanguage(string Code,bool AudioDescription=false,bool HearingImpaired=false,
    bool SpokenSubtitles=false);
public sealed record TvTransportSubtitle(string Language,int Type,int CompositionPage,int AncillaryPage,bool HearingImpaired);
public sealed record TvTransportTrack(int Pid,int StreamType,string Kind,string Codec,TvTransportLanguage[] Languages,
    TvTransportSubtitle[] Subtitles,bool DependentAudio=false,bool ConditionalAccess=false,int? ComponentTag=null);
public sealed record TvTransportProgramme(int Number,int MapPid,int ClockPid,TvTransportTrack[] Tracks,bool ConditionalAccess,
    string? Name=null,string? Provider=null,int? ServiceType=null,int? RunningStatus=null,int? OriginalNetworkId=null,
    bool AdvertisesConditionalAccess=false);

internal static partial class TransportStreamSignal
{
    private readonly record struct PacketLayout(int First,int Stride);
    internal static bool HasPacketLayout(ReadOnlySpan<byte> sample)=>FindLayout(sample).HasValue;
    private static PacketLayout? FindLayout(ReadOnlySpan<byte> sample)
    {
        foreach(int stride in new[]{188,192,204})
            for(int offset=0;offset<stride&&offset+stride*2+PacketSize<=sample.Length;offset++)
                if(sample[offset]==0x47&&sample[offset+stride]==0x47&&sample[offset+stride*2]==0x47)
                    return new(offset,stride);
        return null;
    }
    private static int Pid(ReadOnlySpan<byte> packet)=>((packet[1]&31)<<8)|packet[2];
    private static int Word(ReadOnlySpan<byte> bytes,int offset)=>(bytes[offset]<<8)|bytes[offset+1];
    private static bool ValidSection(ReadOnlySpan<byte> section,byte table)
    {
        if(section.Length<8||section[0]!=table||(section[1]&0xf0)!=0xb0||
            3+((section[1]&15)<<8)+section[2]!=section.Length)return false;
        uint crc=uint.MaxValue;
        foreach(byte value in section)
        {
            crc^=(uint)value<<24;
            for(int bit=0;bit<8;bit++)crc=(crc&0x80000000)!=0?(crc<<1)^0x04c11db7:crc<<1;
        }
        return crc==0;
    }

    // ISO/IEC 13818-1 long sections can span transport packets. The
    // pointer on a unit start can complete a previous section and introduce
    // several following sections. Gaps never join unrelated data.
    private sealed class TableAssembler(byte table,Action<byte[]> section)
    {
        private readonly byte[] buffer=new byte[1024];
        private int used,expected,continuity=-1;
        private void ResetSection(){used=expected=0;}
        private void Reset(){ResetSection();continuity=-1;}

        internal void Packet(ReadOnlySpan<byte> packet)
        {
            if(packet[0]!=0x47||(packet[1]&0x80)!=0||(packet[3]&0xc0)!=0){Reset();return;}
            int mode=(packet[3]>>4)&3;
            if(mode==0){Reset();return;}
            int offset=4;
            if(mode is 2 or 3)
            {
                int length=packet[4];
                if(length>183){Reset();return;}
                offset+=1+length;
                if(length>0&&(packet[5]&0x80)!=0)Reset();
            }
            if(mode==2||offset>=PacketSize)return;
            int counter=packet[3]&15;
            if(continuity==counter)return;
            if(continuity>=0&&counter!=((continuity+1)&15))ResetSection();
            continuity=counter;
            var payload=packet[offset..];
            if((packet[1]&0x40)!=0)
            {
                int pointer=payload[0];
                if(pointer>payload.Length-1){ResetSection();return;}
                if(used>0)Feed(payload.Slice(1,pointer),false);
                ResetSection();
                Feed(payload[(pointer+1)..],true);
            }
            else if(used>0)Feed(payload,false);
        }

        private void Feed(ReadOnlySpan<byte> bytes,bool allowStart)
        {
            while(!bytes.IsEmpty)
            {
                if(used==0&&(!allowStart||bytes[0]==0xff))return;
                if(used<3)
                {
                    int count=Math.Min(3-used,bytes.Length);
                    bytes[..count].CopyTo(buffer.AsSpan(used));used+=count;bytes=bytes[count..];
                    if(used<3)return;
                    expected=3+((buffer[1]&15)<<8)+buffer[2];
                    if(expected is <8 or >1024){ResetSection();return;}
                }
                int length=Math.Min(expected-used,bytes.Length);
                bytes[..length].CopyTo(buffer.AsSpan(used));used+=length;bytes=bytes[length..];
                if(used!=expected)return;
                var candidate=buffer.AsSpan(0,used);
                if(ValidSection(candidate,table))section(candidate.ToArray());
                ResetSection();
                if(!allowStart)return;
            }
        }
    }

    private sealed class AssociationTable
    {
        private (int Stream,int Version,int Last)? identity;
        private readonly Dictionary<int,(int Number,int MapPid)[]> parts=[];
        internal (int Number,int MapPid)[] Complete{get;private set;}=[];
        internal int? TransportId{get;private set;}

        internal void Accept(byte[] bytes)
        {
            if(bytes.Length<12||(bytes[5]&1)==0||bytes[6]>bytes[7]||(bytes.Length-12)%4!=0)return;
            var current=(Stream:Word(bytes,3),Version:(bytes[5]>>1)&31,Last:(int)bytes[7]);
            if(identity!=current){identity=current;parts.Clear();}
            var programs=new List<(int Number,int MapPid)>();
            for(int offset=8;offset+4<=bytes.Length-4;offset+=4)
            {
                int number=Word(bytes,offset),pid=Word(bytes,offset+2)&0x1fff;
                if(number!=0&&pid is >0 and <0x1fff)programs.Add((number,pid));
            }
            parts[bytes[6]]=programs.ToArray();
            if(parts.Count!=current.Last+1)return;
            var combined=parts.OrderBy(item=>item.Key).SelectMany(item=>item.Value).ToArray();
            if(combined.GroupBy(item=>item.Number).Any(group=>group.Select(item=>item.MapPid).Distinct().Count()!=1))return;
            Complete=combined.DistinctBy(item=>item.Number).Take(256).ToArray();
            TransportId=current.Stream;
        }
    }
    private sealed record ServiceDescription(string? Name,string? Provider,int? Type,int RunningStatus,int NetworkId,bool ConditionalAccess);
    private sealed class ServiceTable(int? transportId)
    {
        private (int Stream,int Network,int Version)? identity;
        internal readonly Dictionary<int,ServiceDescription> Services=[];
        internal void Accept(byte[] bytes)
        {
            if(bytes.Length<15||(bytes[5]&1)==0||bytes[6]>bytes[7]||Word(bytes,3)!=transportId)return;
            var current=(Stream:Word(bytes,3),Network:Word(bytes,8),Version:(bytes[5]>>1)&31);
            if(identity!=current){identity=current;Services.Clear();}
            int offset=11,end=bytes.Length-4;
            while(offset+5<=end)
            {
                int number=Word(bytes,offset),flags=bytes[offset+3],length=Word(bytes,offset+3)&0xfff;
                int running=(flags>>5)&7;bool ca=(flags&0x10)!=0;
                offset+=5;
                if(offset+length>end)return;
                var descriptors=bytes.AsSpan(offset,length);offset+=length;
                string? name=null,provider=null;int? type=null;
                while(descriptors.Length>=2)
                {
                    int count=descriptors[1];
                    if(count>descriptors.Length-2)break;
                    var value=descriptors.Slice(2,count);
                    if(descriptors[0]==0x48&&value.Length>=3)
                    {
                        int providerLength=value[1],nameOffset=2+providerLength;
                        if(nameOffset<value.Length&&value[nameOffset]<=value.Length-nameOffset-1)
                        {
                            type=value[0];
                            provider=DvbText(value.Slice(2,providerLength));
                            name=DvbText(value.Slice(nameOffset+1,value[nameOffset]));
                        }
                    }
                    descriptors=descriptors[(count+2)..];
                }
                if(Services.Count<4096||Services.ContainsKey(number))
                    Services[number]=new(name,provider,type,running,current.Network,ca);
            }
        }
    }

    private static TvTransportProgramme[] ReadProgrammes(ReadOnlySpan<byte> sample,PacketLayout layout)
    {
        var association=new AssociationTable();
        var pat=new TableAssembler(0,association.Accept);
        for(int offset=layout.First;offset+PacketSize<=sample.Length;offset+=layout.Stride)
        {
            var packet=sample.Slice(offset,PacketSize);
            if(packet[0]!=0x47)continue;
            if(Pid(packet)==0)pat.Packet(packet);
        }
        var maps=association.Complete;
        var expected=maps.ToDictionary(item=>item.Number,item=>item.MapPid);
        var found=new Dictionary<int,TvTransportProgramme>();
        var readers=new Dictionary<int,TableAssembler>();
        var descriptions=new ServiceTable(association.TransportId);
        var sdt=new TableAssembler(0x42,descriptions.Accept);
        foreach(int pid in maps.Select(item=>item.MapPid).Distinct())
        {
            readers[pid]=new TableAssembler(2,bytes=>
            {
                if(bytes.Length<16)return;
                int number=Word(bytes,3);
                if(!expected.TryGetValue(number,out int mapped)||mapped!=pid)return;
                var program=ReadProgramMap(bytes,pid);
                if(program!=null)found[number]=program;
            });
        }
        for(int offset=layout.First;offset+PacketSize<=sample.Length;offset+=layout.Stride)
        {
            var packet=sample.Slice(offset,PacketSize);
            if(packet[0]!=0x47)continue;
            if(Pid(packet)==17)sdt.Packet(packet);
            if(readers.TryGetValue(Pid(packet),out var reader))reader.Packet(packet);
        }
        return maps.Where(item=>found.ContainsKey(item.Number)).Select(item=>
        {
            var program=found[item.Number];
            if(!descriptions.Services.TryGetValue(item.Number,out var service))return program;
            return program with{Name=service.Name,Provider=service.Provider,ServiceType=service.Type,RunningStatus=service.RunningStatus,
                OriginalNetworkId=service.NetworkId,AdvertisesConditionalAccess=service.ConditionalAccess};
        }).ToArray();
    }
    internal static TvTransportProgramme[] InspectProgrammes(ReadOnlySpan<byte> sample)=>
        FindLayout(sample) is {} layout?ReadProgrammes(sample,layout):[];

    private static string? DvbText(ReadOnlySpan<byte> bytes)
    {
        if(bytes.IsEmpty)return null;
        Encoding? encoding=null;int start=0;
        if(bytes[0] is >=1 and <=11)
        {
            encoding=DvbEncoding(28594+bytes[0]);start=1;
        }
        else if(bytes[0]==0x10&&bytes.Length>=3&&bytes[1]==0)
        {encoding=DvbEncoding(28590+bytes[2]);start=3;}
        else if(bytes[0]==0x11){encoding=Encoding.BigEndianUnicode;start=1;}
        else if(bytes[0]==0x12){encoding=DvbEncoding(949);start=1;}
        else if(bytes[0]==0x13){encoding=DvbEncoding(936);start=1;}
        else if(bytes[0]==0x14){encoding=DvbEncoding(950);start=1;}
        else if(bytes[0]==0x15){encoding=Encoding.UTF8;start=1;}
        else if(bytes[0]<0x20)return null;
        string text;
        if(start>0)
        {
            if(encoding==null)return null;
            text=encoding.GetString(bytes[start..]);
        }
        else
        {
            // Default DVB text uses ISO 6937 non-spacing accents. Use the
            // platform decoder where present and a bounded composition
            // fallback for ordinary broadcast names on other installations.
            var iso=DvbEncoding(20269);
            if(iso!=null)text=iso.GetString(bytes);
            else
            {
                var builder=new StringBuilder(bytes.Length);
                for(int i=0;i<bytes.Length;i++)
                {
                    byte value=bytes[i];
                    char accent=value switch
                    {
                        0xc1=>'\u0300',0xc2=>'\u0301',0xc3=>'\u0302',0xc4=>'\u0303',0xc5=>'\u0304',
                        0xc6=>'\u0306',0xc7=>'\u0307',0xc8=>'\u0308',0xca=>'\u030a',0xcb=>'\u0327',
                        0xcd=>'\u030b',0xce=>'\u0328',0xcf=>'\u030c',_=>'\0'
                    };
                    if(accent!='\0'&&i+1<bytes.Length)
                    {builder.Append((char)bytes[++i]);builder.Append(accent);}
                    else if(value==0xa4)builder.Append('€');
                    else if(value==0x8a)builder.Append(' ');
                    else if(value is >=0x20 and <0x7f||value>=0xa0)builder.Append((char)value);
                }
                text=builder.ToString().Normalize(NormalizationForm.FormC);
            }
        }
        text=TvLibrary.Title(new string(text.Select(character=>character=='\u008a'?' ':character)
            .Where(character=>!char.IsControl(character)).ToArray()),180);
        return text==""?null:text;
    }
    private static Encoding? DvbEncoding(int codePage)
    {
        try{return CodePagesEncodingProvider.Instance.GetEncoding(codePage);}
        catch(Exception error)when(error is ArgumentException or NotSupportedException){return null;}
    }

    private static TvTransportProgramme? ReadProgramMap(ReadOnlySpan<byte> bytes,int mapPid)
    {
        if(bytes.Length<16||(bytes[5]&1)==0||bytes[6]!=0||bytes[7]!=0)return null;
        int program=Word(bytes,3),clock=Word(bytes,8)&0x1fff;
        int infoLength=Word(bytes,10)&0xfff,end=bytes.Length-4,offset=12+infoLength;
        if(offset>end)return null;
        bool ca=ContainsCa(bytes.Slice(12,infoLength));
        var streams=new List<TvTransportTrack>();
        var pids=new HashSet<int>();
        while(offset<end)
        {
            if(offset+5>end)return null;
            int type=bytes[offset],pid=Word(bytes,offset+1)&0x1fff,descriptors=Word(bytes,offset+3)&0xfff;
            offset+=5;
            if(pid is <=0 or >=0x1fff||offset+descriptors>end||!pids.Add(pid))return null;
            var stream=ReadElementary(type,pid,bytes.Slice(offset,descriptors));
            if(stream==null)return null;
            streams.Add(stream);offset+=descriptors;
            if(streams.Count>256)return null;
        }
        return new(program,mapPid,clock,streams.ToArray(),ca);
    }

    private static bool ContainsCa(ReadOnlySpan<byte> descriptors)
    {
        while(descriptors.Length>=2)
        {
            int length=descriptors[1]+2;
            if(length>descriptors.Length)return false;
            if(descriptors[0]==9&&length>=6)return true;
            descriptors=descriptors[length..];
        }
        return false;
    }

    private static string DescriptorLanguage(ReadOnlySpan<byte> language)
    {
        if(language.Length!=3||!char.IsAsciiLetter((char)language[0])||
            !char.IsAsciiLetter((char)language[1])||!char.IsAsciiLetter((char)language[2]))return "";
        return TvLibrary.Code(Encoding.ASCII.GetString(language));
    }

    private static TvTransportTrack? ReadElementary(int type,int pid,ReadOnlySpan<byte> descriptors)
    {
        string kind=type switch
        {
            1 or 2 or 0x10 or 0x1b or 0x24=>"video",
            3 or 4 or 0x0f or 0x11 or 0x81 or 0x87=>"audio",_=>"data"
        };
        string codec=type switch
        {
            1=>"MPEG-1 Video",2=>"MPEG-2 Video",0x10=>"MPEG-4 Video",0x1b=>"H.264",0x24=>"HEVC",
            3=>"MPEG-1 Audio",4=>"MPEG-2 Audio",0x0f=>"AAC",0x11=>"AAC LATM",0x81=>"AC-3",0x87=>"E-AC-3",_=>""
        };
        var languages=new List<TvTransportLanguage>();var subtitles=new List<TvTransportSubtitle>();
        bool dependent=false,ca=false;
        int? component=null;
        (string Code,int Editorial)? extra=null;
        while(!descriptors.IsEmpty)
        {
            if(descriptors.Length<2||descriptors[1]>descriptors.Length-2)return null;
            byte tag=descriptors[0];var value=descriptors.Slice(2,descriptors[1]);
            switch(tag)
            {
                case 5 when value.Length>=4&&type==6:
                    string? registered=value[..4].SequenceEqual("AC-3"u8)?"AC-3":
                        value[..4].SequenceEqual("EAC3"u8)?"E-AC-3":
                        value[..4].SequenceEqual("Opus"u8)?"Opus":
                        value[..4].SequenceEqual("AC-4"u8)?"AC-4":null;
                    if(registered!=null){kind="audio";codec=registered;}
                    break;
                case 9 when value.Length>=4:
                    ca=true;break;
                case 0x0a when value.Length%4==0:
                    for(int i=0;i<value.Length;i+=4)
                    {
                        string language=DescriptorLanguage(value.Slice(i,3));
                        if(language!="")languages.Add(new(language,value[i+3]==3,value[i+3]==2));
                    }
                    break;
                case 0x52 when value.Length==1:
                    component=value[0];break;
                case 0x59 when value.Length>0&&value.Length%8==0:
                    if(type==6){kind="subtitle";codec="DVB";}
                    for(int i=0;i<value.Length;i+=8)
                        subtitles.Add(new(DescriptorLanguage(value.Slice(i,3)),value[i+3],Word(value,i+4),Word(value,i+6),
                            value[i+3] is >=0x20 and <=0x25));
                    break;
                case 0x56 when value.Length>0&&value.Length%5==0:
                    if(type==6&&codec=="")codec="Teletext";
                    for(int i=0;i<value.Length;i+=5)
                    {
                        int textType=value[i+3]>>3;
                        if(textType is 2 or 5)
                        {
                            if(type==6&&codec=="Teletext")kind="subtitle";
                            languages.Add(new(DescriptorLanguage(value.Slice(i,3)),HearingImpaired:textType==5));
                        }
                    }
                    break;
                case 0x6a when type==6:kind="audio";codec="AC-3";break;
                case 0x7a when type==6:kind="audio";codec="E-AC-3";break;
                case 0x7b when type==6:kind="audio";codec="DTS";break;
                case 0x7c when type==6:kind="audio";codec="AAC";break;
                case 0x7f when value.Length>=2&&value[0]==6:
                    byte flags=value[1];dependent=(flags&0x80)==0;
                    int editorial=(flags>>2)&31;
                    string declared=(flags&1)!=0&&value.Length>=5?DescriptorLanguage(value.Slice(2,3)):"";
                    extra=(declared,editorial);break;
            }
            descriptors=descriptors[(value.Length+2)..];
        }
        if(kind=="audio"&&extra is {} supplementary)
        {
            if(supplementary.Code!="")
                languages=[new(supplementary.Code,supplementary.Editorial==1||
                    languages.Any(language=>language.Code==supplementary.Code&&language.AudioDescription),
                    supplementary.Editorial==2||languages.Any(language=>language.Code==supplementary.Code&&language.HearingImpaired),
                    supplementary.Editorial==3)];
            else
                languages=languages.Select(language=>language with{AudioDescription=language.AudioDescription||supplementary.Editorial==1,
                    HearingImpaired=language.HearingImpaired||supplementary.Editorial==2,
                    SpokenSubtitles=language.SpokenSubtitles||supplementary.Editorial==3}).ToList();
        }
        return new(pid,type,kind,codec,languages.Where(language=>language.Code!="").Distinct().ToArray(),subtitles.Distinct().ToArray(),
            dependent,ca,component);
    }
}
