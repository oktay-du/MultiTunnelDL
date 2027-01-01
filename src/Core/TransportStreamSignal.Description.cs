namespace MultiTunnelDL.Core;

internal static partial class TransportStreamSignal
{
    internal sealed record DescriptionControl(byte Fade,byte Pan,int Revision,sbyte? Centre,sbyte? Front,sbyte? Surround);
    internal sealed record DescriptionCue(long RelativePts,DescriptionControl? Control);
    internal sealed record DescriptionTimeline(TvLibrary.TransportDescriptionPair Pair,long? MainFirstPts,long? DescriptionFirstPts,
        DescriptionCue[] Cues,int DescriptorPackets,bool Continuous);

    internal static DescriptionControl? ParseDescriptionControl(ReadOnlySpan<byte> data)
    {
        // ETSI TS 101 154, annex E.2. Only the sixteen-byte MPEG PES private
        // data field is inspected. Never search arbitrary coded audio for tags.
        if(data.Length!=16||(data[0]&0xf0)!=0xf0||(data[0]&15)<8||!data.Slice(1,5).SequenceEqual("DTGAD"u8)||
            data[6] is <(byte)'1' or >(byte)'9')return null;
        int revision=data[6]-'0';
        if(revision==1&&(data[0]&15)!=8||revision==2&&(data[0]&15)!=11)return null;
        return new(data[7],data[8],revision,revision==2?unchecked((sbyte)data[9]):null,
            revision==2?unchecked((sbyte)data[10]):null,revision==2?unchecked((sbyte)data[11]):null);
    }

    internal static long DescriptionPtsDelta(long previous,long next)
    {
        long distance=(next-previous)%PtsWrap;
        if(distance>PtsWrap/2)distance-=PtsWrap;
        else if(distance< -PtsWrap/2)distance+=PtsWrap;
        return distance;
    }

    private sealed record DescriptionHeader(long Pts,DescriptionControl? Control);
    private sealed class DescriptionPes
    {
        private readonly byte[] header=new byte[264];
        private int used,needed=9,continuity=-1;
        private bool collecting;
        private void Reset(){used=0;needed=9;collecting=false;}

        internal DescriptionHeader? Feed(ReadOnlySpan<byte> packet)
        {
            if(packet.Length!=PacketSize||packet[0]!=0x47||(packet[1]&0x80)!=0||(packet[3]&0xc0)!=0)
            {Reset();continuity=-1;return null;}
            int mode=(packet[3]>>4)&3,offset=4;
            if(mode==0){Reset();continuity=-1;return null;}
            if(mode is 2 or 3)
            {
                int length=packet[4];offset+=1+length;
                if(offset>PacketSize){Reset();continuity=-1;return null;}
                if(length>0&&(packet[5]&0x80)!=0){Reset();continuity=-1;}
            }
            if(mode==2||offset>=PacketSize)return null;
            int counter=packet[3]&15;
            if(continuity==counter)return null;
            if(continuity>=0&&counter!=((continuity+1)&15))Reset();
            continuity=counter;
            if((packet[1]&0x40)!=0){Reset();collecting=true;}
            if(!collecting)return null;
            var bytes=packet[offset..];
            while(!bytes.IsEmpty&&collecting)
            {
                int count=Math.Min(needed-used,bytes.Length);
                bytes[..count].CopyTo(header.AsSpan(used));used+=count;bytes=bytes[count..];
                if(used<needed)return null;
                if(needed==9)
                {
                    if(!header.AsSpan(0,3).SequenceEqual(new byte[]{0,0,1})||
                        header[3]!=0xbd&&header[3] is not (>=0xc0 and <=0xdf)||
                        (header[6]&0xc0)!=0x80||header[8]<5){Reset();return null;}
                    needed=9+header[8];
                    int pesSize=(header[4]<<8)|header[5];
                    if(pesSize!=0&&pesSize<needed-6){Reset();return null;}
                    continue;
                }
                var result=Decode(header.AsSpan(0,needed));Reset();return result;
            }
            return null;
        }

        private static DescriptionHeader? Decode(ReadOnlySpan<byte> bytes)
        {
            int ptsDts=bytes[7]>>6;
            if(ptsDts is not (2 or 3)||bytes.Length<(ptsDts==3?19:14))return null;
            var p=bytes.Slice(9,5);
            if((p[0]>>4)!=ptsDts||(p[0]&1)==0||(p[2]&1)==0||(p[4]&1)==0)return null;
            long pts=((long)(p[0]&14)<<29)|((long)p[1]<<22)|((long)(p[2]&254)<<14)|((long)p[3]<<7)|(uint)(p[4]>>1);
            int cursor=ptsDts==3?19:14;
            byte flags=bytes[7];
            if((flags&0x20)!=0)cursor+=6; // ESCR
            if((flags&0x10)!=0)cursor+=3; // ES rate
            if((flags&0x08)!=0)cursor++;  // trick mode
            if((flags&0x04)!=0)cursor++;  // additional copy
            if((flags&0x02)!=0)cursor+=2; // CRC
            if(cursor>bytes.Length)return null;
            if((flags&1)==0)return new(pts,null);
            if(cursor>=bytes.Length)return null;
            bool privateData=(bytes[cursor++]&0x80)!=0;
            if(!privateData)return new(pts,null);
            if(cursor+16>bytes.Length)return null;
            return new(pts,ParseDescriptionControl(bytes.Slice(cursor,16)));
        }
    }

    private sealed class DescriptionClock(bool collect)
    {
        internal long? First{get;private set;}
        private long last,elapsed;
        internal int MetadataPackets{get;private set;}
        internal bool Continuous{get;private set;}=true;
        internal List<DescriptionCue> Cues{get;}=[];
        internal DescriptionCue[] Finished()
        {
            if(Continuous&&previous!=null&&Cues.Count<50000)Cues.Add(new(elapsed+45000,null));
            return Cues.ToArray();
        }
        private DescriptionControl? previous;

        internal void Observe(DescriptionHeader header)
        {
            long delta=0;
            if(!First.HasValue){First=header.Pts;}
            else
            {
                delta=DescriptionPtsDelta(last,header.Pts);
                if(delta<0||delta>90000L*10)Continuous=false;
                if(delta>0)elapsed=checked(elapsed+delta);
            }
            last=header.Pts;
            if(!collect)return;
            if(header.Control!=null&&MetadataPackets<int.MaxValue)MetadataPackets++;
            if(!Continuous)return;
            if(Cues.Count>=50000){Continuous=false;return;}
            // Missing descriptors or a long gap restore the programme sound.
            if(delta>45000&&previous!=null)
            {
                Cues.Add(new(elapsed-delta+45000,null));previous=null;
            }
            if(Cues.Count==0||header.Control!=previous)
            {
                Cues.Add(new(elapsed,header.Control));previous=header.Control;
            }
        }
    }

    internal static async Task<DescriptionTimeline[]> ReadDescriptionTimelines(string file,int? programme,int[] selectedPids,
        string[] languages,CancellationToken token,int[]? requestedDescriptions=null)
    {
        using var input=LocalShareFiles.Open(file,true);
        int sampleLength=(int)Math.Min(input.Length,8L*1024*1024);
        byte[] sample=new byte[sampleLength];
        int available=await input.ReadAtLeastAsync(sample,sampleLength,false,token).ConfigureAwait(false);
        if(FindLayout(sample.AsSpan(0,available)) is not {} layout)return [];
        var programmes=ReadProgrammes(sample.AsSpan(0,available),layout);
        var selected=programme.HasValue?programmes.FirstOrDefault(item=>item.Number==programme.Value):
            programmes.Length==1?programmes[0]:null;
        if(selected==null)return [];
        var pairs=TvLibrary.TransportDescriptionPairs(selected).Where(pair=>selectedPids.Contains(pair.Main.Pid)&&
            (languages.Length==0||languages.Contains(pair.Language))&&
            (requestedDescriptions==null||requestedDescriptions.Contains(pair.Description.Pid))&&
            !(requestedDescriptions==null&&selected.Tracks.Any(track=>selectedPids.Contains(track.Pid)&&track.Kind=="audio"&&!track.DependentAudio&&
                track.Languages.Any(language=>TvLibrary.Code(language.Code)==pair.Language&&language.AudioDescription))))
            .GroupBy(pair=>requestedDescriptions==null?pair.Language:pair.Language+":"+pair.Description.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparer.Ordinal).Where(group=>group.Count()==1).Select(group=>group.Single()).ToArray();
        if(requestedDescriptions!=null&&requestedDescriptions.Any(pid=>!pairs.Any(pair=>pair.Description.Pid==pid)))
            throw new IOException(I18n.Diagnostic("A selected DVB diode script does not have a uniquely assigned main soundtrack.", "a7a1869c03d0"));
        if(pairs.Length==0)return [];
        if(pairs.Length>8)throw new FormatException(I18n.Diagnostic("Too many audio descriptions for one recording.", "ded12b986095"));
        var clocks=new Dictionary<int,DescriptionClock>();
        foreach(var pair in pairs){clocks.TryAdd(pair.Main.Pid,new(false));clocks.TryAdd(pair.Description.Pid,new(true));}
        var parsers=clocks.Keys.ToDictionary(pid=>pid,_=>new DescriptionPes());
        input.Position=layout.First;
        // Read the file in fixed-size sections, maintaining PES state across
        // section and packet boundaries. No media data is copied to disk.
        var buffer=new byte[layout.Stride*4096];
        while(true)
        {
            token.ThrowIfCancellationRequested();
            int count=await input.ReadAtLeastAsync(buffer,buffer.Length,false,token).ConfigureAwait(false);
            if(count==0)break;
            for(int offset=0;offset+PacketSize<=count;offset+=layout.Stride)
            {
                if(buffer[offset]!=0x47)throw new IOException(I18n.Diagnostic("Transport stream loses its packet limit during audio description checking.", "401927ffde2f"));
                int pid=((buffer[offset+1]&31)<<8)|buffer[offset+2];
                if(parsers.TryGetValue(pid,out var parser)&&parser.Feed(buffer.AsSpan(offset,PacketSize)) is {} header)
                    clocks[pid].Observe(header);
            }
            if(count<buffer.Length)break;
        }
        return pairs.Select(pair=>
        {
            var main=clocks[pair.Main.Pid];var description=clocks[pair.Description.Pid];
            return new DescriptionTimeline(pair,main.First,description.First,description.Finished(),description.MetadataPackets,
                main.Continuous&&description.Continuous);
        }).ToArray();
    }
}
