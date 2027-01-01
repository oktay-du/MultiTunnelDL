using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace MultiTunnelDL.Core;

// The local transcoder emits a bounded Matroska pipe. Reading its container
// timestamps keeps both RTP tracks on the same source presentation clock.
internal sealed class WebRtcEncodedMatroska(Stream stream,bool video,bool audio,bool mirrorPcm=false,AirPlaySendAudioFormat? eld=null)
{
    private sealed record Element(uint Id,long? Size,long Offset);
    private sealed record Track(int Number,string Kind,AirPlayAvcConfig? Avc,long DefaultNs);
    internal sealed record Sample(string Kind,long Milliseconds,byte[] Data,bool Key);
    private readonly Dictionary<int,Track> tracks=[];
    private readonly Queue<Sample> remaining=[];
    private readonly byte[] one=new byte[1];
    private long position,scale=1000000,clusterTime;
    private long? segmentEnd,clusterEnd;
    private bool segment,cluster,haveClusterTime;
    internal int Width=>tracks.Values.FirstOrDefault(value=>value.Kind=="video")?.Avc?.Width??0;
    internal int Height=>tracks.Values.FirstOrDefault(value=>value.Kind=="video")?.Avc?.Height??0;
    internal AirPlayAvcConfig? VideoConfig=>tracks.Values.FirstOrDefault(value=>value.Kind=="video")?.Avc;
    private static int VintLength(byte first,int max)
    {
        int length=1;byte mask=128;
        while((first&mask)==0&&length<=max){length++;mask>>=1;}
        if(length>max)throw new IOException(I18n.Diagnostic("Invalid Matroska identifier.", "77526e07d62a"));
        return length;
    }
    private async Task<byte> Byte(CancellationToken token)
    {
        await stream.ReadExactlyAsync(one,token).ConfigureAwait(false);position++;return one[0];
    }
    private async Task<Element?> Header(CancellationToken token)
    {
        if(await stream.ReadAsync(one,token).ConfigureAwait(false)==0)return null;
        position++;byte first=one[0];int count=VintLength(first,4);uint id=first;
        for(int i=1;i<count;i++)id=(id<<8)|await Byte(token).ConfigureAwait(false);
        first=await Byte(token).ConfigureAwait(false);count=VintLength(first,8);
        ulong size=(ulong)(first&((1<<(8-count))-1));
        for(int i=1;i<count;i++)size=(size<<8)|await Byte(token).ConfigureAwait(false);
        bool unknown=size==(1UL<<(7*count))-1;
        return new(id,unknown?null:(long)size,position);
    }
    private async Task<byte[]> Value(Element element,int maximum,CancellationToken token)
    {
        if(element.Size is not long length||length<0||length>maximum)throw new IOException(I18n.Diagnostic("Matroska element crosses the media boundary.", "125cbac7f68a"));
        byte[] bytes=new byte[(int)length];await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);position+=length;return bytes;
    }
    private async Task Skip(Element element,CancellationToken token)
    {
        if(element.Size is not long length||length<0||length>16*1024*1024)throw new IOException(I18n.Diagnostic("Unexpected amount of Matroska data.", "28c653d9b409"));
        byte[] buffer=new byte[65536];
        while(length>0)
        {
            int count=(int)Math.Min(buffer.Length,length);await stream.ReadExactlyAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            position+=count;length-=count;
        }
    }
    private static (ulong Value,int Bytes) Vint(byte[] data,ref int offset,bool identifier=false)
    {
        if(offset>=data.Length)throw new IOException(I18n.Diagnostic("Incomplete Matroska data.", "099324e44e93"));
        int count=VintLength(data[offset],identifier?4:8);
        if(count>data.Length-offset)throw new IOException(I18n.Diagnostic("Incomplete Matroska value.", "03e04c73fffc"));
        ulong value=identifier?data[offset]:(ulong)(data[offset]&((1<<(8-count))-1));offset++;
        for(int i=1;i<count;i++)value=(value<<8)|data[offset++];
        return (value,count);
    }
    private static List<(uint Id,byte[] Value)> Children(byte[] data)
    {
        var result=new List<(uint,byte[])>();int offset=0;
        while(offset<data.Length)
        {
            uint id=(uint)Vint(data,ref offset,true).Value;
            var size=Vint(data,ref offset);
            if(size.Value==(1UL<<(size.Bytes*7))-1||size.Value>(ulong)(data.Length-offset)||result.Count>=2048)
                throw new IOException(I18n.Diagnostic("Invalid Matroska substructure.", "d3f0577069fa"));
            int length=(int)size.Value;result.Add((id,data.AsSpan(offset,length).ToArray()));offset+=length;
        }
        return result;
    }
    private static ulong Unsigned(byte[] data)
    {
        if(data.Length is <1 or >8)throw new IOException(I18n.Diagnostic("Invalid Matroska integer.", "660dd4e0a790"));
        ulong value=0;foreach(byte item in data)value=(value<<8)|item;return value;
    }
    private void ReadInfo(byte[] data)
    {
        foreach(var item in Children(data))if(item.Id==0x2AD7B1)
        {
            ulong value=Unsigned(item.Value);
            if(value is <1000 or >1000000000)throw new IOException(I18n.Diagnostic("Invalid Matroska time base.", "1bfdec80d97d"));
            scale=(long)value;
        }
    }
    private void ReadTracks(byte[] data)
    {
        if(tracks.Count>0)throw new IOException(I18n.Diagnostic("Double Matroska track list.", "977deb198791"));
        foreach(var track in Children(data).Where(item=>item.Id==0xAE))
        {
            var entries=Children(track.Value);
            ulong number=Unsigned(entries.FirstOrDefault(item=>item.Id==0xD7).Value??[]);
            ulong kind=Unsigned(entries.FirstOrDefault(item=>item.Id==0x83).Value??[]);
            string codec=Encoding.ASCII.GetString(entries.FirstOrDefault(item=>item.Id==0x86).Value??[]);
            byte[] extra=entries.FirstOrDefault(item=>item.Id==0x63A2).Value??[];
            long duration=0;if(entries.FirstOrDefault(item=>item.Id==0x23E383).Value is {} time)duration=checked((long)Unsigned(time));
            if(number is <1 or >126||duration is <0 or >1000000000)throw new IOException(I18n.Diagnostic("Invalid Matroska media identifier.", "6c24448623a0"));
            Track item;
            if(kind==1&&codec=="V_MPEG4/ISO/AVC"&&video)item=new((int)number,"video",H264AccessUnits.Config(extra),duration);
            else if(kind==2&&codec=="A_PCM/INT/BIG"&&audio&&mirrorPcm)
            {
                var details=Children(entries.FirstOrDefault(item=>item.Id==0xE1).Value??[]);
                byte[] frequency=details.FirstOrDefault(item=>item.Id==0xB5).Value??[];
                double rate=frequency.Length switch{4=>BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(frequency)),
                    8=>BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(frequency)),_=>0};
                if(rate!=44100||Unsigned(details.FirstOrDefault(item=>item.Id==0x9F).Value??[])!=2||
                    Unsigned(details.FirstOrDefault(item=>item.Id==0x6264).Value??[])!=16)
                    throw new IOException(I18n.Diagnostic("AirPlay mirroring requires PCM 44.1 kHz, stereo, 16 bits.", "5b299543c7a3"));
                item=new((int)number,"audio",null,duration);
            }
            else if(kind==2&&codec=="A_AAC"&&audio&&eld?.Eld==true)
            {
                var details=Children(entries.FirstOrDefault(item=>item.Id==0xE1).Value??[]);
                byte[] frequency=details.FirstOrDefault(item=>item.Id==0xB5).Value??[];
                double rate=frequency.Length switch{4=>BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(frequency)),
                    8=>BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(frequency)),_=>0};
                if(rate!=eld.Rate||Unsigned(details.FirstOrDefault(item=>item.Id==0x9F).Value??[])!=2||
                    !eld.ValidEldConfig(extra))throw new IOException(I18n.Diagnostic("FFmpeg does not provide a suitable AAC-ELD track.", "daff198ccfc5"));
                item=new((int)number,"audio",null,checked(eld.Frames*1000000000L/eld.Rate));
            }
            else if(kind==2&&codec=="A_OPUS"&&audio&&!mirrorPcm&&eld==null)
            {
                if(extra.Length<19||!extra.AsSpan(0,8).SequenceEqual("OpusHead"u8)||extra[9]!=2||extra[18]!=0)
                    throw new IOException(I18n.Diagnostic("WebRTC requires a stereo opus stream.", "311d8d4a89a6"));
                item=new((int)number,"audio",null,duration);
            }
            else throw new IOException(I18n.Diagnostic("Unexpected Matroska media trail.", "4c0971badfa2"));
            if(tracks.Values.Any(value=>value.Kind==item.Kind)||!tracks.TryAdd(item.Number,item))throw new IOException(I18n.Diagnostic("Double Matroska media track.", "5a02cb18f83b"));
        }
        if(tracks.Count!=(video?1:0)+(audio?1:0))throw new IOException(I18n.Diagnostic("Local transcoder did not deliver the selected tracks.", "919f0774c9c6"));
    }
    private static int OpusSamples(byte[] packet)
    {
        if(packet.Length==0)throw new IOException(I18n.Diagnostic("Empty opus package.", "c21df68df1c8"));
        int config=packet[0]>>3;
        int samples=config>=16?120<<(config&3):config>=12?480<<(config&1):(config&3)==3?2880:480<<(config&3);
        int frames=(packet[0]&3) switch{0=>1,1 or 2=>2,_=>packet.Length>1?packet[1]&63:0};
        if(frames<1||frames*samples>5760)throw new IOException(I18n.Diagnostic("Invalid opus packet duration.", "58c6bf66c185"));
        return frames*samples;
    }
    private static int[] Lace(byte[] bytes,ref int offset,int mode)
    {
        if(mode==0)return [bytes.Length-offset];
        if(offset>=bytes.Length)throw new IOException(I18n.Diagnostic("Matroska-Lacing is incomplete.", "bee71261bd23"));
        int count=bytes[offset++]+1;var sizes=new int[count];long sum=0;
        if(count==1)return [bytes.Length-offset];
        if(mode==2)
        {
            int remaining=bytes.Length-offset;if(remaining%count!=0)throw new IOException(I18n.Diagnostic("Invalid Matroska-Fixed-Lacing.", "20c11951b56c"));
            Array.Fill(sizes,remaining/count);return sizes;
        }
        for(int i=0;i<count-1;i++)
        {
            long size;
            if(mode==1)
            {
                size=0;int value;
                do{if(offset>=bytes.Length)throw new IOException(I18n.Diagnostic("Matroska-Xiph-Lacing is incomplete.", "4c9749b81237"));value=bytes[offset++];size+=value;}while(value==255);
            }
            else
            {
                var coded=Vint(bytes,ref offset);
                size=i==0?checked((long)coded.Value):sizes[i-1]+checked((long)coded.Value)-((1L<<(coded.Bytes*7-1))-1);
            }
            if(size is <1 or >16*1024*1024)throw new IOException(I18n.Diagnostic("Invalid Matroska Lacing size.", "64bdcdb8ab9c"));
            sizes[i]=(int)size;sum+=size;
        }
        long last=bytes.Length-offset-sum;if(last is <1 or >16*1024*1024)throw new IOException(I18n.Diagnostic("Invalid Matroska Lacing ending.", "fe3565df2ad7"));
        sizes[^1]=(int)last;return sizes;
    }
    private Sample[] Block(byte[] data)
    {
        if(!haveClusterTime||tracks.Count==0)throw new IOException(I18n.Diagnostic("Matroska media time is missing.", "fe16276530ed"));
        int offset=0;ulong number=Vint(data,ref offset).Value;
        if(number>int.MaxValue||!tracks.TryGetValue((int)number,out var track)||data.Length-offset<3)
            throw new IOException(I18n.Diagnostic("Invalid Matroska block.", "4b58af23b09f"));
        short relative=BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(offset));offset+=2;byte flags=data[offset++];
        long time=checked((long)((Int128)(clusterTime+relative)*scale/1000000));
        int[] sizes=Lace(data,ref offset,(flags>>1)&3);var result=new List<Sample>();
        long elapsedNs=0;
        foreach(int length in sizes)
        {
            if(length<1||length>data.Length-offset)throw new IOException(I18n.Diagnostic("Incomplete Matroska media block.", "8766171a6ed3"));
            byte[] packet=data.AsSpan(offset,length).ToArray();offset+=length;
            bool key=track.Kind=="audio"||H264AccessUnits.KeyFrame(packet);
            if(track.Kind=="video"&&key)packet=track.Avc!.Prepend(packet);
            if(track.Kind=="video"&&sizes.Length>1&&track.DefaultNs==0)throw new IOException(I18n.Diagnostic("H.264 Lacing has no time interval.", "b3d72fc6dfce"));
            result.Add(new(track.Kind,Math.Max(0,time+elapsedNs/1000000),packet,key));
            if(track.Kind=="audio"&&mirrorPcm&&packet.Length%4!=0)throw new IOException(I18n.Diagnostic("PCM media block is incomplete.", "a29969958948"));
            if(eld!=null&&packet.Length>8191)throw new IOException(I18n.Diagnostic("AAC-ELD package crosses the media boundary.", "87bb1f867087"));
            elapsedNs+=track.Kind=="audio"&&eld==null?
                (mirrorPcm?packet.Length/4*1000000000L/44100:OpusSamples(packet)*1000000000L/48000):track.DefaultNs;
        }
        if(offset!=data.Length)throw new IOException(I18n.Diagnostic("Matroska media block contains additional data.", "a7626d7ec234"));
        return result.ToArray();
    }
    internal async IAsyncEnumerable<Sample> Read([EnumeratorCancellation]CancellationToken token)
    {
        while(await ReadNext(token).ConfigureAwait(false) is {} sample)yield return sample;
    }

    internal async Task<Sample?> ReadNext(CancellationToken token)
    {
        while(true)
        {
            token.ThrowIfCancellationRequested();
            if(remaining.TryDequeue(out var cached))return cached;
            if(segmentEnd.HasValue&&position==segmentEnd.Value)return null;
            if(clusterEnd.HasValue&&position>=clusterEnd.Value){cluster=false;clusterEnd=null;}
            var element=await Header(token).ConfigureAwait(false);
            if(element==null)return null;
            if(element.Id==0x18538067)
            {
                if(segment)throw new IOException(I18n.Diagnostic("Double Matroska segment identifier.", "31e2b49a9323"));
                segment=true;segmentEnd=element.Size.HasValue?checked(position+element.Size.Value):null;continue;
            }
            if(element.Id==0x1F43B675)
            {
                if(!segment)throw new IOException(I18n.Diagnostic("The Matroska segment is missing.", "0e5e25e187d8"));
                cluster=true;clusterEnd=element.Size.HasValue?checked(position+element.Size.Value):null;haveClusterTime=false;continue;
            }
            if(element.Size.HasValue&&clusterEnd.HasValue&&position+element.Size.Value>clusterEnd.Value)
                throw new IOException(I18n.Diagnostic("Matroska cluster is incomplete.", "76573842901b"));
            if(element.Id==0x1549A966){ReadInfo(await Value(element,65536,token).ConfigureAwait(false));continue;}
            if(element.Id==0x1654AE6B){ReadTracks(await Value(element,256*1024,token).ConfigureAwait(false));continue;}
            if(cluster&&element.Id==0xE7)
            {clusterTime=checked((long)Unsigned(await Value(element,8,token).ConfigureAwait(false)));haveClusterTime=true;continue;}
            if(cluster&&element.Id==0xA3)
            {
                var data=await Value(element,16*1024*1024,token).ConfigureAwait(false);
                foreach(var sample in Block(data))remaining.Enqueue(sample);
                continue;
            }
            if(cluster&&element.Id==0xA0)
            {
                var group=Children(await Value(element,16*1024*1024,token).ConfigureAwait(false));
                byte[] block=group.FirstOrDefault(item=>item.Id==0xA1).Value??throw new IOException(I18n.Diagnostic("Matroska block group does not contain a package.", "77e15d558ccb"));
                foreach(var sample in Block(block))remaining.Enqueue(sample);
                continue;
            }
            await Skip(element,token).ConfigureAwait(false);
        }
    }
}
