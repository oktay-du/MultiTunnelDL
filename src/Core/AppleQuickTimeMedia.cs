using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class AppleQuickTimeValues
{
    internal sealed record Field(uint Tag,byte[] Body);
    internal static uint Tag(string name)
    {
        if(name.Length!=4)throw new ArgumentException("FourCC");
        return BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(name));
    }
    internal static uint U32(ReadOnlySpan<byte> data)=>BinaryPrimitives.ReadUInt32LittleEndian(data);
    internal static ulong U64(ReadOnlySpan<byte> data)=>BinaryPrimitives.ReadUInt64LittleEndian(data);
    internal static byte[] Num(uint value){byte[] data=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(data,value);return data;}
    internal static byte[] Num(ulong value){byte[] data=new byte[8];BinaryPrimitives.WriteUInt64LittleEndian(data,value);return data;}
    internal static byte[] Real(double value)=>Num(unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));
    internal static byte[] Box(string tag,params byte[][] parts)
    {
        int size=checked(8+parts.Sum(item=>item.Length));
        byte[] result=new byte[size];Num((uint)size).CopyTo(result,0);Num(Tag(tag)).CopyTo(result,4);
        int offset=8;foreach(byte[] part in parts){part.CopyTo(result,offset);offset+=part.Length;}
        return result;
    }
    internal static Field[] Fields(ReadOnlySpan<byte> bytes)
    {
        var result=new List<Field>();int offset=0;
        while(offset<bytes.Length)
        {
            if(bytes.Length-offset<8||result.Count>=4096)throw new IOException(I18n.Diagnostic("Invalid Apple CoreMedia fields.", "3fd51c3ef819"));
            uint length=U32(bytes[offset..]),tag=U32(bytes[(offset+4)..]);
            if(length<8||length>bytes.Length-offset)throw new IOException(I18n.Diagnostic("Invalid Apple CoreMedia field length.", "990b50fdf893"));
            result.Add(new(tag,bytes.Slice(offset+8,(int)length-8).ToArray()));offset+=(int)length;
        }
        return result.ToArray();
    }
    internal static Field? Find(Field[] fields,string tag)=>fields.SingleOrDefault(item=>item.Tag==Tag(tag));
    internal static Field? Index(Field field,uint key)
    {
        foreach(var pair in Fields(field.Body).Where(item=>item.Tag==Tag("keyv")))
        {
            var children=Fields(pair.Body);
            if(children.Length!=2)throw new IOException(I18n.Diagnostic("Invalid CoreMedia dictionary entry.", "cfbf240b7211"));
            if(children[0].Tag==Tag("idxk")&&children[0].Body.Length==4&&U32(children[0].Body)==key)return children[1];
        }
        return null;
    }
    internal static Field? Nested(Field field,string tag,int depth=0)
    {
        if(depth>8)return null;
        if(field.Tag==Tag(tag))return field;
        if(field.Tag!=Tag("dict")&&field.Tag!=Tag("keyv")&&field.Tag!=Tag("extn"))return null;
        foreach(var child in Fields(field.Body))
            if(Nested(child,tag,depth+1) is {} result)return result;
        return null;
    }
    internal static byte[] Dictionary(params (string Key,byte[] Value)[] entries)
        =>Box("dict",entries.Select(item=>Box("keyv",Box("strk",Encoding.UTF8.GetBytes(item.Key)),item.Value)).ToArray());
    internal static byte[] Boolean(bool value)=>Box("bulv",[value?(byte)1:(byte)0]);
    internal static byte[] Number(uint value)=>Box("nmbv",Num(3U),Num(value));
    internal static byte[] Number(double value)=>Box("nmbv",Num(6U),Real(value));
    internal static byte[] Text(string value)=>Box("strv",Encoding.UTF8.GetBytes(value));
    internal static byte[] Data(byte[] value)=>Box("datv",value);
    internal static long? Timestamp(ReadOnlySpan<byte> value)
    {
        if(value.Length<24)return null;
        long ticks=unchecked((long)U64(value)),epoch=unchecked((long)U64(value[16..]));
        uint scale=U32(value[8..]),flags=U32(value[12..]);
        if((flags&1)==0||(flags&28)!=0||scale is <1 or >1_000_000_000||epoch!=0)return null;
        Int128 time=(Int128)ticks*1000/scale;
        return time>long.MinValue&&time<long.MaxValue?(long)time:null;
    }
    internal static byte[] Time(long nanoseconds)=>[..Num(unchecked((ulong)nanoseconds)),..Num(1_000_000_000U),..Num(1U),..Num(0UL)];
}

internal sealed record AppleQuickTimeSample(long? Timestamp,byte[] Data,AppleQuickTimeValues.Field? Format,int Samples)
{
    internal static AppleQuickTimeSample Parse(byte[] data)
    {
        var outer=AppleQuickTimeValues.Fields(data);
        if(outer.Length!=1||outer[0].Tag!=AppleQuickTimeValues.Tag("sbuf"))throw new IOException(I18n.Diagnostic("Invalid Apple USB media block.", "436d49d8cd81"));
        var fields=AppleQuickTimeValues.Fields(outer[0].Body);
        var stamp=AppleQuickTimeValues.Find(fields,"opts");
        long? milliseconds=stamp==null?null:AppleQuickTimeValues.Timestamp(stamp.Body);
        if(milliseconds==null&&AppleQuickTimeValues.Find(fields,"stia") is {Body.Length:>=72} timing)
            milliseconds=AppleQuickTimeValues.Timestamp(timing.Body.AsSpan(24,24));
        var bytes=AppleQuickTimeValues.Find(fields,"sdat")?.Body??[];
        var count=AppleQuickTimeValues.Find(fields,"nsmp");
        uint samples=count is {Body.Length:4}?AppleQuickTimeValues.U32(count.Body):0;
        if(samples>10_000_000||bytes.Length>16*1024*1024)throw new IOException(I18n.Diagnostic("Apple USB media block is too big.", "4ddb53676829"));
        return new(milliseconds,bytes,AppleQuickTimeValues.Find(fields,"fdsc"),(int)samples);
    }
    internal static AirPlayAvcConfig Video(AppleQuickTimeValues.Field format)
    {
        var fields=AppleQuickTimeValues.Fields(format.Body);
        var type=AppleQuickTimeValues.Find(fields,"mdia");var size=AppleQuickTimeValues.Find(fields,"vdim");
        var codec=AppleQuickTimeValues.Find(fields,"codc");var extensions=AppleQuickTimeValues.Find(fields,"extn");
        if(type is not {Body.Length:4}||AppleQuickTimeValues.U32(type.Body)!=AppleQuickTimeValues.Tag("vide")||
            size is not {Body.Length:8}||codec is not {Body.Length:4}||AppleQuickTimeValues.U32(codec.Body)!=AppleQuickTimeValues.Tag("avc1")||extensions==null)
            throw new IOException(I18n.Diagnostic("Apple USB mirroring requires an H.264 media description.", "191927bb8abe"));
        int width=checked((int)AppleQuickTimeValues.U32(size.Body)),height=checked((int)AppleQuickTimeValues.U32(size.Body.AsSpan(4)));
        if(width is <1 or >8192||height is <1 or >8192)throw new IOException(I18n.Diagnostic("Invalid Apple video resolution.", "5d55f393e7c6"));
        var configuration=AppleQuickTimeValues.Index(extensions,49);
        var entry=configuration==null?null:AppleQuickTimeValues.Index(configuration,105);
        if(entry==null||entry.Tag!=AppleQuickTimeValues.Tag("datv")||entry.Body.Length is <8 or >65536)
            throw new IOException(I18n.Diagnostic("Apple USB H.264 parameters are missing.", "453746f6aadd"));
        byte[] raw=entry.Body;int lengthBytes=(raw[4]&3)+1,offset=6;
        if(raw[0]!=1||lengthBytes==3)throw new IOException(I18n.Diagnostic("Invalid Apple AVC configuration.", "f6c083f4965b"));
        var sets=new List<byte[]>();
        void ReadSets(int count)
        {
            if(count is <1 or >32)throw new IOException(I18n.Diagnostic("Invalid number of Apple video parameter sets.", "d156df452780"));
            for(int i=0;i<count;i++)
            {
                if(offset>raw.Length-2)throw new IOException(I18n.Diagnostic("Apple Video Parameter Set incomplete.", "94771d85bd37"));
                int length=BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(offset));offset+=2;
                if(length<2||length>raw.Length-offset)throw new IOException(I18n.Diagnostic("Invalid Apple Video Parameter Set.", "2d98dff31735"));
                sets.Add(raw.AsSpan(offset,length).ToArray());offset+=length;
            }
        }
        ReadSets(raw[5]&31);
        if(offset>=raw.Length)throw new IOException(I18n.Diagnostic("Apple video PPS is missing.", "4f3913eae951"));
        ReadSets(raw[offset++]);
        var sps=sets.Where(x=>(x[0]&31)==7).ToArray();var pps=sets.Where(x=>(x[0]&31)==8).ToArray();
        if(sps.Length is <1 or >16||pps.Length is <1 or >32||sps[0].Length<4||sets.Count!=sps.Length+pps.Length)
            throw new IOException(I18n.Diagnostic("Apple USB AVC parameters are invalid.", "b6e74bd87b9d"));
        using var header=new MemoryStream();
        header.Write([1,sps[0][1],sps[0][2],sps[0][3],(byte)(0xFC|(lengthBytes-1)),(byte)(0xE0|sps.Length)]);
        void Set(byte[] value)
        {Span<byte> length=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(length,(ushort)value.Length);header.Write(length);header.Write(value);}
        foreach(var value in sps)Set(value);header.WriteByte((byte)pps.Length);foreach(var value in pps)Set(value);
        return new(header.ToArray(),lengthBytes,width,height,[..sps,..pps]);
    }
    internal static LiveMatroskaTrack Audio(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<40)throw new IOException(I18n.Diagnostic("Apple USB audio format is missing.", "2a73241d6e96"));
        double rate=BitConverter.Int64BitsToDouble(unchecked((long)AppleQuickTimeValues.U64(bytes)));
        uint format=AppleQuickTimeValues.U32(bytes[8..]),flags=AppleQuickTimeValues.U32(bytes[12..]),
            frameBytes=AppleQuickTimeValues.U32(bytes[24..]),channels=AppleQuickTimeValues.U32(bytes[28..]),bits=AppleQuickTimeValues.U32(bytes[32..]);
        if(rate is not (44100 or 48000)||format!=AppleQuickTimeValues.Tag("lpcm")||(flags&1)!=0||(flags&4)==0||
            (flags&32)!=0||channels is <1 or >2||bits is not (16 or 24)||frameBytes!=channels*(bits/8))
            throw new IOException(I18n.Diagnostic("The Apple USB device reports an unsupported audio format.", "6944fbed8d77"));
        return new(2,(flags&2)==0?"A_PCM/INT/LIT":"A_PCM/INT/BIG",(int)rate,(int)channels,(int)bits);
    }
}

internal sealed class AppleQuickTimeReceiver(AppleQuickTimeUsb usb,BroadcastSink sink,Func<bool> allowed,Action<AppleMirrorStatus> update,string serial,
    Stream? recordingOutput=null)
{
    private readonly byte[] incoming=new byte[512*1024];
    private int from,to;
    private ulong remoteAudio,remoteVideo,localAudio,localVideo;
    private readonly Dictionary<ulong,long> clocks=new();
    private AirPlayAvcConfig? video;
    private LiveMatroskaTrack? audio;
    private LiveMatroska? mux;
    private bool muxHasAudio;
    private long? origin;
    private long frames,audioPackets,bytes,lastVideo=-1,lastAudio=-1;
    private readonly Queue<AppleQuickTimeSample> pendingAudio=new();
    private int pendingBytes;
    private long? firstAudioTime;
    private long firstAudioClock;
    private double audioRate=48000;
    private ulong nextClock=0x100000000000;
    private long lastReport;
    private void Report(string state,string? issue=null)=>update(new(state,serial,video?.Width??0,video?.Height??0,frames,audioPackets,bytes,issue));
    private byte[] ReadExact(int length,CancellationToken token)
    {
        byte[] result=new byte[length];int position=0;
        while(position<length)
        {
            token.ThrowIfCancellationRequested();
            if(!allowed())throw new IOException(I18n.Diagnostic("USB mirroring release has been revoked.", "7f8332fd4b64"));
            if(from==to){from=0;to=usb.Read(incoming,token);if(to==0)continue;}
            int take=Math.Min(to-from,length-position);
            incoming.AsSpan(from,take).CopyTo(result.AsSpan(position));from+=take;position+=take;
        }
        return result;
    }
    private byte[] Packet(CancellationToken token)
    {
        byte[] length=ReadExact(4,token);uint size=AppleQuickTimeValues.U32(length);
        if(size is <8 or >20*1024*1024)throw new IOException(I18n.Diagnostic("Invalid Apple USB video package length.", "b34cb6f90b2d"));
        return ReadExact((int)size-4,token);
    }
    private static uint Tag(string name)=>AppleQuickTimeValues.Tag(name);
    private void Send(byte[] packet,CancellationToken token)=>usb.Write(packet,token);
    private void Async(string type,ulong clock,CancellationToken token,params byte[][] data)
        =>Send(AppleQuickTimeValues.Box("asyn",[AppleQuickTimeValues.Num(clock),AppleQuickTimeValues.Num(Tag(type)),..data]),token);
    private void Reply(ulong correlation,CancellationToken token,params byte[][] data)
        =>Send(AppleQuickTimeValues.Box("rply",[AppleQuickTimeValues.Num(correlation),AppleQuickTimeValues.Num(0U),..data]),token);
    private ulong Clock()
    {
        if(clocks.Count>=128)throw new IOException(I18n.Diagnostic("Too many Apple USB media watches.", "3ad65f2ce68b"));
        ulong reference=++nextClock;clocks.Add(reference,Stopwatch.GetTimestamp());return reference;
    }
    private static byte[] AudioDescription()=>[..AppleQuickTimeValues.Real(48000),..AppleQuickTimeValues.Num(Tag("lpcm")),
        ..AppleQuickTimeValues.Num(12U),..AppleQuickTimeValues.Num(4U),..AppleQuickTimeValues.Num(1U),..AppleQuickTimeValues.Num(4U),
        ..AppleQuickTimeValues.Num(2U),..AppleQuickTimeValues.Num(16U),..new byte[20]];
    private void VideoRequest(CancellationToken token)
    {
        byte[] display=AppleQuickTimeValues.Dictionary(("Width",AppleQuickTimeValues.Number(1920d)),("Height",AppleQuickTimeValues.Number(1200d)));
        Async("hpd1",1,token,AppleQuickTimeValues.Dictionary(("Valeria",AppleQuickTimeValues.Boolean(true)),
            ("HEVCDecoderSupports444",AppleQuickTimeValues.Boolean(false)),("DisplaySize",display)));
        Async("hpa1",remoteAudio,token,AppleQuickTimeValues.Dictionary(("BufferAheadInterval",AppleQuickTimeValues.Number(0.073d)),
            ("deviceUID",AppleQuickTimeValues.Text("Valeria")),("ScreenLatency",AppleQuickTimeValues.Number(0.04d)),
            ("formats",AppleQuickTimeValues.Data(AudioDescription())),("EDIDAC3Support",AppleQuickTimeValues.Number(0U)),
            ("deviceName",AppleQuickTimeValues.Text("Valeria"))));
    }
    private bool Sync(byte[] data,CancellationToken token,bool stopping=false)
    {
        if(data.Length<24)throw new IOException(I18n.Diagnostic("Incomplete Apple USB sync message.", "06661b3b79b2"));
        ulong clock=AppleQuickTimeValues.U64(data.AsSpan(4)),correlation=AppleQuickTimeValues.U64(data.AsSpan(16));
        uint type=AppleQuickTimeValues.U32(data.AsSpan(12));
        if(type==Tag("stop")){Reply(correlation,token,AppleQuickTimeValues.Num(0U));return false;}
        if(stopping)return true;
        if(type==Tag("cwpa"))
        {
            if(data.Length<32||remoteAudio!=0)throw new IOException(I18n.Diagnostic("Invalid Apple USB audio watch.", "dd3100e145ba"));
            remoteAudio=AppleQuickTimeValues.U64(data.AsSpan(24));localAudio=Clock();
            Reply(correlation,token,AppleQuickTimeValues.Num(localAudio));VideoRequest(token);
        }
        else if(type==Tag("afmt"))
        {
            if(clock!=localAudio)throw new IOException(I18n.Diagnostic("Apple USB audio watch does not match.", "46f9a2395cd2"));
            audio=AppleQuickTimeSample.Audio(data.AsSpan(24));audioRate=audio.SampleRate;
            Reply(correlation,token,AppleQuickTimeValues.Dictionary(("Error",AppleQuickTimeValues.Number(0U))));
        }
        else if(type==Tag("cvrp"))
        {
            if(data.Length<32||remoteVideo!=0)throw new IOException(I18n.Diagnostic("Invalid Apple USB video clock.", "f85b4818efad"));
            remoteVideo=AppleQuickTimeValues.U64(data.AsSpan(24));localVideo=Clock();
            if(data.Length>32)
            {
                var format=AppleQuickTimeValues.Fields(data.AsSpan(32)).Select(x=>AppleQuickTimeValues.Nested(x,"fdsc")).FirstOrDefault(x=>x!=null);
                if(format!=null)video=AppleQuickTimeSample.Video(format);
            }
            Reply(correlation,token,AppleQuickTimeValues.Num(localVideo));Async("need",remoteVideo,token);
        }
        else if(type==Tag("clok"))Reply(correlation,token,AppleQuickTimeValues.Num(Clock()));
        else if(type==Tag("time"))
        {
            if(!clocks.TryGetValue(clock,out long started))throw new IOException(I18n.Diagnostic("Unknown Apple USB media watch.", "4942e613f3b3"));
            long ns=(long)((Int128)(Stopwatch.GetTimestamp()-started)*1_000_000_000/Stopwatch.Frequency);
            Reply(correlation,token,AppleQuickTimeValues.Time(ns));
        }
        else if(type==Tag("skew"))Reply(correlation,token,AppleQuickTimeValues.Real(audioRate));
        else if(type==Tag("go! "))Reply(correlation,token,AppleQuickTimeValues.Num(0U));
        else throw new IOException(I18n.Diagnostic("Unsupported Apple USB sync message.", "5274a0022458"));
        return true;
    }
    private async Task WriteAudio(AppleQuickTimeSample sample,CancellationToken token)
    {
        if(mux==null||!muxHasAudio||audio==null||origin==null||sample.Timestamp is not long timestamp)return;
        int frame=audio.Channels*audio.BitDepth/8;
        if(sample.Data.Length==0)return;
        if(sample.Data.Length%frame!=0)throw new IOException(I18n.Diagnostic("Incomplete Apple USB audio frames.", "1f2ffa5a2724"));
        long time=timestamp-origin.Value;
        if(time<0)return;
        if(time<lastAudio||time-lastVideo>5000)throw new IOException(I18n.Diagnostic("Apple USB audio clock is not synchronized with the image.", "b4ddae43cf52"));
        lastAudio=time;
        await mux.Packet(2,time,sample.Data,true,token).ConfigureAwait(false);
        audioPackets++;bytes+=sample.Data.Length;
    }
    private async Task Media(byte[] packet,CancellationToken token)
    {
        if(packet.Length<16)throw new IOException(I18n.Diagnostic("Incomplete Apple USB media package.", "d557c99b1fde"));
        ulong clock=AppleQuickTimeValues.U64(packet.AsSpan(4));uint type=AppleQuickTimeValues.U32(packet.AsSpan(12));
        if(type==Tag("eat!"))
        {
            if(clock!=localAudio||audio==null)return;
            var sample=AppleQuickTimeSample.Parse(packet[16..]);
            if(sample.Format!=null)
            {
                var description=AppleQuickTimeValues.Find(AppleQuickTimeValues.Fields(sample.Format.Body),"asdb");
                if(description!=null&&AppleQuickTimeSample.Audio(description.Body)!=audio)
                    throw new IOException(I18n.Diagnostic("The Apple USB audio format has been changed.", "5b132f7d6b6c"));
            }
            if(sample.Timestamp is long audioTime)
            {
                long now=Stopwatch.GetTimestamp();
                if(firstAudioTime==null){firstAudioTime=audioTime;firstAudioClock=now;}
                else if(audioTime-firstAudioTime.Value>=5000)
                {
                    double elapsed=(now-firstAudioClock)*1000d/Stopwatch.Frequency;
                    double measured=audio.SampleRate*elapsed/(audioTime-firstAudioTime.Value);
                    if(double.IsFinite(measured))audioRate=Math.Clamp(measured,audio.SampleRate-100,audio.SampleRate+100);
                }
            }
            if(mux!=null)await WriteAudio(sample,token).ConfigureAwait(false);
            else
            {
                while(pendingAudio.Count>=128||pendingBytes+sample.Data.Length>2*1024*1024)
                {if(!pendingAudio.TryDequeue(out var old))return;pendingBytes-=old.Data.Length;}
                pendingAudio.Enqueue(sample);pendingBytes+=sample.Data.Length;
            }
            return;
        }
        if(type!=Tag("feed"))return;
        if(clock!=localVideo||remoteVideo==0)throw new IOException(I18n.Diagnostic("Apple USB video clock does not match.", "82ed8ac79e3e"));
        var frameSample=AppleQuickTimeSample.Parse(packet[16..]);
        if(frameSample.Format!=null)
        {
            var next=AppleQuickTimeSample.Video(frameSample.Format);
            if(mux!=null&&video!=null&&(next.Width!=video.Width||next.Height!=video.Height||!next.Avcc.AsSpan().SequenceEqual(video.Avcc)))
                throw new IOException(I18n.Diagnostic("The Apple USB video resolution was changed during playback.", "8ec70127648f"));
            video=next;
        }
        Async("need",remoteVideo,token);
        if(video==null||frameSample.Data.Length==0||frameSample.Timestamp is not long pts)return;
        bool key=video.KeyFrame(frameSample.Data);
        if(mux==null)
        {
            if(!key||remoteAudio!=0&&audio==null)return;
            origin=pts;lastVideo=0;
            muxHasAudio=audio!=null;
            mux=new(recordingOutput??sink.Video,audio==null?[video.Track()]:[video.Track(),audio]);
            await mux.Start(token).ConfigureAwait(false);sink.Ready(false);Report("playing");
        }
        long time=pts-origin!.Value;
        if(time<0||time<lastVideo-250||time-lastVideo>30000)throw new IOException(I18n.Diagnostic("The Apple USB video clock has been interrupted.", "3f60a13ebce4"));
        lastVideo=Math.Max(lastVideo,time);
        await mux.Packet(1,time,frameSample.Data,key,token).ConfigureAwait(false);frames++;bytes+=frameSample.Data.Length;
        while(pendingAudio.TryDequeue(out var buffered))
        {pendingBytes-=buffered.Data.Length;await WriteAudio(buffered,token).ConfigureAwait(false);}
        long nowTick=Environment.TickCount64;
        if(nowTick-lastReport>=200){Report("playing");lastReport=nowTick;}
    }
    internal async Task Run(CancellationToken token)
    {
        bool normal=false;Report("connecting");
        try
        {
            while(!token.IsCancellationRequested&&allowed())
            {
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(TimeSpan.FromSeconds(20));
                var packet=Packet(idle.Token);uint type=AppleQuickTimeValues.U32(packet);
                if(type==Tag("ping"))
                {
                    if(packet.Length!=12)throw new IOException(I18n.Diagnostic("Invalid Apple USB ping.", "bf496db21f6d"));
                    Send(AppleQuickTimeValues.Box("ping",AppleQuickTimeValues.Num(0U),AppleQuickTimeValues.Num(1U)),token);
                }
                else if(type==Tag("sync")){if(!Sync(packet,token)){normal=true;break;}}
                else if(type==Tag("asyn"))await Media(packet,token).ConfigureAwait(false);
                else throw new IOException(I18n.Diagnostic("Unknown Apple USB video message.", "a9b909351434"));
            }
            if(mux!=null&&normal)await mux.Flush(token).ConfigureAwait(false);
        }
        finally
        {
            if(!normal&&allowed())
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    if(remoteAudio!=0)Async("hpa0",remoteAudio,stop.Token);
                    if(remoteVideo!=0)Async("hpd0",1,stop.Token);
                    while(!stop.IsCancellationRequested)
                    {
                        var packet=Packet(stop.Token);
                        if(AppleQuickTimeValues.U32(packet)==Tag("sync")&&!Sync(packet,stop.Token,true))break;
                    }
                }
                catch(Exception error)when(error is not OutOfMemoryException){}
            }
            sink.Video.Dispose();sink.Audio.Dispose();
        }
    }
}
