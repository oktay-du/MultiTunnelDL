using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// Xiaomi distributed camera preview uses private AES-CBC IVs in video PES
// headers. Decode only the negotiated local camera's complete PES payloads;
// damaged ciphertext is discarded before it can reach the media decoder.
internal sealed class XiaomiCameraMedia:IDisposable
{
    private readonly byte[] key;
    private readonly BroadcastSink sink;
    private readonly bool hevc;
    private readonly int width,height;
    private readonly MemoryStream pes=new();
    private int pid=-1,counter=-1,length;
    private bool assembling;
    private byte[]? vps,sps,pps;
    private LiveMatroska? mux;
    private AirPlayAvcConfig? config;
    private long? origin,lastPts;
    private readonly long started=Stopwatch.GetTimestamp();
    private long frames,bytes,gaps,lastFlush;
    internal long Frames=>Interlocked.Read(ref frames);
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal long Gaps=>Interlocked.Read(ref gaps);
    internal int Width=>config?.Width??width;
    internal int Height=>config?.Height??height;
    internal XiaomiCameraMedia(byte[] key,bool hevc,int width,int height,BroadcastSink sink)
    {
        if(key.Length!=16||width<1||height<1||width>1920||height>1920||width*height>1920*1080)
            throw new FormatException(I18n.Diagnostic("Invalid Xiaomi camera configuration.", "7ab95ac0bb3b"));
        this.key=key.ToArray();this.hevc=hevc;this.width=width;this.height=height;this.sink=sink;
    }
    private void Gap()
    {
        Interlocked.Increment(ref gaps);sink.AddPacketGaps(1);
        assembling=false;pes.SetLength(0);length=0;counter=-1;
    }
    internal async Task Feed(ReadOnlyMemory<byte> data,CancellationToken token)
    {
        if(data.Length%188!=0){Gap();return;}
        for(int position=0;position<data.Length;position+=188)
        {
            var packet=data.Slice(position,188).ToArray();
            if(packet[0]!=0x47){Gap();continue;}
            int current=((packet[1]&31)<<8)|packet[2];
            if((packet[1]&0x80)!=0)
            {if(current==pid)Gap();continue;}
            bool start=(packet[1]&64)!=0,adapted=(packet[3]&32)!=0,hasData=(packet[3]&16)!=0;
            if(!hasData)continue;
            int offset=adapted?5+packet[4]:4;
            if(offset>=188){if(current==pid)Gap();continue;}
            bool video=start&&188-offset>=6&&packet[offset]==0&&packet[offset+1]==0&&packet[offset+2]==1&&
                packet[offset+3] is >=0xe0 and <=0xef;
            if(pid<0){if(!video)continue;pid=current;}
            if(pid!=current)continue;
            int next=packet[3]&15;
            if(counter>=0&&next==counter)continue;
            if(counter>=0&&next!=((counter+1)&15))Gap();
            counter=next;
            if(start)
            {
                if(assembling)await Finish(token).ConfigureAwait(false);
                if(!video)continue;
                assembling=true;pes.SetLength(0);
                int declared=BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset+4));
                length=declared==0?0:declared+6;
            }
            if(!assembling)continue;
            int count=188-offset;
            if(length>0)count=(int)Math.Min(count,length-pes.Length);
            if(count<0||pes.Length+count>4*1024*1024){Gap();continue;}
            pes.Write(packet,offset,count);
            if(length>0&&pes.Length==length)await Finish(token).ConfigureAwait(false);
        }
    }
    private async Task Finish(CancellationToken token)
    {
        byte[] packet=pes.ToArray();pes.SetLength(0);assembling=false;length=0;
        if(packet.Length<9||packet[0]!=0||packet[1]!=0||packet[2]!=1){Gap();return;}
        try
        {
            int declared=BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4));
            if(declared!=0&&declared+6!=packet.Length){Gap();return;}
            int header=9+packet[8],flags=packet[7];
            if(header>packet.Length||header<9)throw new IOException(I18n.Diagnostic("Incomplete Xiaomi camera PES head.", "632004508491"));
            int ptsType=flags>>6;
            int extended=9+(ptsType==3?10:ptsType==2?5:0);
            if((flags&32)!=0)extended+=6;
            if((flags&16)!=0)extended+=3;
            if((flags&8)!=0)extended++;
            if((flags&4)!=0)extended++;
            if((flags&2)!=0)extended+=2;
            if((flags&1)==0||extended+17>header||(packet[extended]&128)==0)
                throw new IOException(I18n.Diagnostic("Xiaomi Camera PES does not include an agreed AES-IV.", "426cac21765b"));
            long? stamp=ptsType is 2 or 3?Timestamp(packet.AsSpan(9,5)):null;
            byte[] payload=packet[header..];
            int encrypted=payload.Length&~15;
            if(encrypted>0)
            {
                using var aes=Aes.Create();aes.Key=key;
                byte[] clear=aes.DecryptCbc(payload.AsSpan(0,encrypted),packet.AsSpan(extended+1,16),PaddingMode.None);
                clear.CopyTo(payload,0);CryptographicOperations.ZeroMemory(clear);
            }
            await Picture(payload,stamp,token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is IOException or CryptographicException or ArgumentException){Gap();}
    }
    private static long Timestamp(ReadOnlySpan<byte> data)
    {
        if(data.Length<5||(data[0]&1)==0||(data[2]&1)==0||(data[4]&1)==0)
            throw new IOException(I18n.Diagnostic("Invalid Xiaomi camera timestamp.", "16451275654f"));
        return ((long)(data[0]&14)<<29)|((long)data[1]<<22)|((long)(data[2]&254)<<14)|((long)data[3]<<7)|(uint)(data[4]>>1);
    }
    private long Presentation(long? pts)
    {
        long time=(long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if(pts.HasValue)
        {
            const long wrap=1L<<33;
            long value=pts.Value;
            if(lastPts.HasValue)
            {
                long previous=lastPts.Value;
                value+=(previous/wrap)*wrap;
                if(value-previous>wrap/2)value-=wrap;
                if(previous-value>wrap/2)value+=wrap;
            }
            if(origin==null)origin=value;
            lastPts=value;time=Math.Max(0,(value-origin.Value)/90);
        }
        return time;
    }
    private async Task Picture(byte[] payload,long? pts,CancellationToken token)
    {
        if(payload.Length<4)return;
        var units=H264AccessUnits.AnnexB(payload);
        bool keyframe=false,picture=false;
        foreach(var nal in units)
        {
            if(hevc&&nal.Length<2)throw new IOException(I18n.Diagnostic("Incomplete HEVC camera NAL unit.", "a929c1ad7a77"));
            int type=hevc?(nal[0]>>1)&63:nal[0]&31;
            if(hevc)
            {
                if(type==32)vps=nal;
                if(type==33)sps=nal;
                if(type==34)pps=nal;
                picture|=type<=31;keyframe|=type is >=16 and <=21;
            }
            else
            {
                if(type==7)sps=nal;
                if(type==8)pps=nal;
                picture|=type is >=1 and <=5;keyframe|=type==5;
            }
        }
        if(sps==null||pps==null||hevc&&vps==null||!picture||mux==null&&!keyframe)return;
        bool starting=mux==null;
        if(starting||config!=null&&!config.ParameterSets.Any(value=>value.AsSpan().SequenceEqual(sps))||
            config!=null&&!config.ParameterSets.Any(value=>value.AsSpan().SequenceEqual(pps)))
        {
            var next=hevc?AirPlayHevcConfig.Build(vps!,sps,pps,width,height):H264AccessUnits.Config(sps,pps);
            if(next.Width>1920||next.Height>1920||next.Width*next.Height>1920*1080)
                throw new IOException(I18n.Diagnostic("Xiaomi camera format exceeds the confirmed resolution.", "8f5126db2488"));
            if(config!=null&&(config.Width!=next.Width||config.Height!=next.Height))throw new IOException(I18n.Diagnostic("Xiaomi camera has changed the resolution.", "321433e72fa6"));
            config=next;
        }
        if(config==null)return;
        if(starting)
        {
            mux=new(sink.Video,[config.Track()]);
            await mux.Start(token).ConfigureAwait(false);
        }
        byte[] frame=H264AccessUnits.Avcc(units);
        if(keyframe)frame=config.Prepend(frame);
        long timestamp=Presentation(pts);
        await mux!.Packet(1,timestamp,frame,keyframe,token).ConfigureAwait(false);
        Interlocked.Increment(ref frames);Interlocked.Add(ref bytes,payload.Length);
        if(starting||timestamp-lastFlush>=70)
        {
            await mux.Flush(token).ConfigureAwait(false);lastFlush=timestamp;
            if(starting)sink.Ready(false);
        }
    }
    public void Dispose(){pes.Dispose();CryptographicOperations.ZeroMemory(key);}
}
