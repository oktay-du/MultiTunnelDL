using System.Buffers.Binary;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

// The compatibility receiver outputs Annex B AVC or HEVC access units and raw
// audio with a common sender presentation clock. Convert these to the
// same combined Matroska path used by the managed AirPlay receiver.
internal sealed class AirPlayBridgeMedia:IDisposable
{
    private readonly AirPlayMirrorMux mux;
    private readonly BroadcastSink sink;
    private readonly Queue<AirPlayBridgeWire.Frame> startupVideo=new();
    private readonly List<byte[]> parameterSets=[];
    private int width,height,queuedBytes;
    private long firstVideo;
    private bool audioConfigured,videoStarted,pcm,hevc;
    private AirPlayReceiveFormat? negotiatedAudio;
    private AirPlayAvcConfig? videoConfig;
    internal long VideoPackets{get;private set;}
    internal long AudioPackets{get;private set;}
    internal long Bytes{get;private set;}
    internal string? VideoCodec=>width==0?null:hevc?"HEVC":"H.264";
    internal AirPlayBridgeMedia(BroadcastSink sink){this.sink=sink;mux=new(sink);}
    private static int StartCode(byte[] data,int start,out int marker)
    {
        for(int index=Math.Max(0,start);index<data.Length-2;index++)
        {
            if(data[index]!=0 || data[index+1]!=0)continue;
            if(data[index+2]==1){marker=3;return index;}
            if(index+3<data.Length && data[index+2]==0 && data[index+3]==1){marker=4;return index;}
        }
        marker=0;return -1;
    }
    private void SaveParameter(byte[] nal)
    {
        int type=NalType(nal);
        if(nal.Length<2 || nal.Length>65535)return;
        if(parameterSets.Any(value=>value.AsSpan().SequenceEqual(nal)))return;
        parameterSets.RemoveAll(value=>NalType(value)==type);
        parameterSets.Add(nal);
        videoConfig=null;
    }
    private AirPlayAvcConfig? Config()
    {
        if(videoConfig!=null)return videoConfig;
        if(hevc)
        {
            byte[]? vps=parameterSets.FirstOrDefault(value=>NalType(value)==32);
            byte[]? spsHevc=parameterSets.FirstOrDefault(value=>NalType(value)==33);
            byte[]? ppsHevc=parameterSets.FirstOrDefault(value=>NalType(value)==34);
            if(vps==null||spsHevc==null||ppsHevc==null||width==0||height==0)return null;
            return videoConfig=AirPlayHevcConfig.Build(vps,spsHevc,ppsHevc,width,height);
        }
        byte[]? sps=parameterSets.FirstOrDefault(value=>(value[0]&31)==7);
        byte[]? pps=parameterSets.FirstOrDefault(value=>(value[0]&31)==8);
        if(sps==null || pps==null || sps.Length<4 || width==0 || height==0)return null;
        using var output=new MemoryStream();
        output.Write([1,sps[1],sps[2],sps[3],0xff,0xe1]);
        Span<byte> length=stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length,(ushort)sps.Length);output.Write(length);output.Write(sps);
        output.WriteByte(1);BinaryPrimitives.WriteUInt16BigEndian(length,(ushort)pps.Length);output.Write(length);output.Write(pps);
        return videoConfig=new(output.ToArray(),4,width,height,[sps,pps]);
    }
    private int NalType(byte[] nal)=>hevc?(nal[0]>>1)&63:nal[0]&31;
    private async Task Video(AirPlayBridgeWire.Frame frame,CancellationToken token)
    {
        byte[] data=frame.Payload;
        using var unit=new MemoryStream();
        int start=StartCode(data,0,out int marker);bool picture=false,key=false;
        if(start<0)throw new IOException(I18n.Diagnostic("AirPlay video package does not contain an Annex B identifier.", "7112b23cc23e"));
        byte[] length=new byte[4];
        for(int count=0;start>=0;count++)
        {
            if(count>=4096)throw new IOException(I18n.Diagnostic("Too many AirPlay video NAL units.", "2f874a4d739a"));
            int payload=start+marker;
            int next=StartCode(data,payload,out int nextMarker);
            int end=next<0?data.Length:next;
            if(end<=payload)throw new IOException(I18n.Diagnostic("Empty AirPlay Video NAL unit.", "b94f2f8525e3"));
            byte[] nal=data.AsSpan(payload,end-payload).ToArray();
            int type=NalType(nal);
            if((nal[0]&128)!=0 || (hevc?nal.Length<2||(nal[1]&7)==0:type is <1 or >23))
                throw new IOException(I18n.Diagnostic("Invalid AirPlay Video NAL unit.", "0f90f1930da8"));
            if(hevc)
            {
                if(type is 32 or 33 or 34)SaveParameter(nal);
                if(type<=31){picture=true;key|=type is >=16 and <=23;}
            }
            else
            {
                if(type is 7 or 8)SaveParameter(nal);
                if(type is >=1 and <=5){picture=true;key|=type==5;}
            }
            BinaryPrimitives.WriteUInt32BigEndian(length,(uint)nal.Length);unit.Write(length);unit.Write(nal);
            start=next;marker=nextMarker;
        }
        if(!picture || frame.Nanoseconds==0 || Config() is not {} config || !videoStarted && !key)return;
        byte[] bytes=unit.ToArray();
        if(key)bytes=config.Prepend(bytes);
        await mux.Video(config,AirPlayBridgeWire.FixedTimestamp(frame.Nanoseconds),bytes,key,token).ConfigureAwait(false);
        videoStarted=true;VideoPackets++;Bytes+=data.Length;
    }
    private async Task FlushStartup(CancellationToken token)
    {
        while(startupVideo.TryDequeue(out var frame))
        {
            queuedBytes-=frame.Payload.Length;
            await Video(frame,token).ConfigureAwait(false);
        }
    }
    internal async Task Process(AirPlayBridgeWire.Frame frame,CancellationToken token)
    {
        switch(frame.Kind)
        {
            case AirPlayBridgeWire.VideoFormat:
                int nextWidth=BinaryPrimitives.ReadUInt16BigEndian(frame.Payload),nextHeight=BinaryPrimitives.ReadUInt16BigEndian(frame.Payload.AsSpan(2));
                byte codec=frame.Payload.Length==5?frame.Payload[4]:(byte)1;
                if(codec is not (1 or 2))throw new IOException(I18n.Diagnostic("The AirPlay video codec is not supported.", "6dc767f2017b"));
                bool nextHevc=codec==2;
                if(videoStarted&&nextHevc!=hevc)
                    throw new IOException(I18n.Diagnostic("The AirPlay video codec was changed during playback.", "d541cb352b60"));
                if(width!=0&&(nextWidth!=width||nextHeight!=height||nextHevc!=hevc))
                {
                    if(!videoStarted){parameterSets.Clear();startupVideo.Clear();queuedBytes=0;firstVideo=0;}
                    videoConfig=null;
                }
                width=nextWidth;height=nextHeight;hevc=nextHevc;
                if(width is <1 or >8192 || height is <1 or >8192)throw new IOException(I18n.Diagnostic("Invalid AirPlay image size.", "c327225459ea"));
                break;
            case AirPlayBridgeWire.AudioFormat:
                byte compression=frame.Payload[0];
                int samples=BinaryPrimitives.ReadUInt16BigEndian(frame.Payload.AsSpan(1));
                ulong format=BinaryPrimitives.ReadUInt64BigEndian(frame.Payload.AsSpan(3));
                if(format==0)format=compression switch{1=>0x800UL,2=>0x40000UL,3 or 4=>0x400000UL,8=>0x1000000UL,_=>0};
                if(samples==0)samples=compression switch{2=>352,3 or 4=>1024,8=>480,_=>352};
                var audio=AirPlayReceiveFormat.Parse(new Dictionary<string,object?>
                {["ct"]=(long)compression,["spf"]=(long)samples,["audioFormat"]=checked((long)format)});
                if(audioConfigured)
                {
                    if(negotiatedAudio==audio)break;
                    throw new IOException(I18n.Diagnostic("The AirPlay sound recording was changed during the mirroring.", "fad55978ddf7"));
                }
                if(!await mux.RegisterAudio(audio,token).ConfigureAwait(false))
                    throw new IOException(I18n.Diagnostic("The AirPlay audio track was announced too late.", "7d39692bde90"));
                audioConfigured=true;negotiatedAudio=audio;pcm=compression==1;
                await FlushStartup(token).ConfigureAwait(false);break;
            case AirPlayBridgeWire.Video:
                if(firstVideo==0)firstVideo=Stopwatch.GetTimestamp();
                if(!audioConfigured && !videoStarted && Stopwatch.GetElapsedTime(firstVideo)<TimeSpan.FromSeconds(2) &&
                    queuedBytes+frame.Payload.Length<12*1024*1024 && startupVideo.Count<96)
                {
                    startupVideo.Enqueue(frame);queuedBytes+=frame.Payload.Length;break;
                }
                await FlushStartup(token).ConfigureAwait(false);
                await Video(frame,token).ConfigureAwait(false);break;
            case AirPlayBridgeWire.Audio:
                if(!audioConfigured){sink.AddPacketGaps(1);break;}
                uint rtp=BinaryPrimitives.ReadUInt32BigEndian(frame.Payload);
                byte[] packet=frame.Payload[4..];
                if(pcm)
                {
                    if(packet.Length%2!=0)throw new IOException(I18n.Diagnostic("Invalid AirPlay PCM package.", "14ec66432658"));
                    // The compatibility library delivers 16-bit PCM in
                    // little-endian order; the shared track uses big-endian.
                    for(int i=0;i<packet.Length;i+=2)(packet[i],packet[i+1])=(packet[i+1],packet[i]);
                }
                await mux.Sync(rtp,AirPlayBridgeWire.FixedTimestamp(frame.Nanoseconds),token).ConfigureAwait(false);
                await mux.Audio(rtp,packet,token).ConfigureAwait(false);
                AudioPackets++;Bytes+=packet.Length;break;
        }
    }
    internal async Task Complete(CancellationToken token)
    {
        await FlushStartup(token).ConfigureAwait(false);
        await mux.Complete(token).ConfigureAwait(false);
    }
    public void Dispose(){mux.Dispose();startupVideo.Clear();}
}
