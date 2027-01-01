using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// Unencrypted, single-track fragmented MP4 WebVTT. Sample times, offsets
// and sizes are taken from the received boxes, never inferred from a URL.
internal sealed class IsoBmffTextTrack
{
    private sealed record Box(uint Type,int Start,int Size,int Header)
    {
        internal int Payload=>Start+Header;
        internal int End=>Start+Size;
    }
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly uint trackId,scale,defaultDuration,defaultSize;
    private readonly bool ttml;
    private IsoBmffTextTrack(uint trackId,uint scale,uint defaultDuration,uint defaultSize,bool ttml)
    {
        this.trackId=trackId;this.scale=scale;this.defaultDuration=defaultDuration;this.defaultSize=defaultSize;this.ttml=ttml;
    }
    private static uint FourCc(string name)=>((uint)name[0]<<24)|((uint)name[1]<<16)|((uint)name[2]<<8)|name[3];
    private static FormatException Invalid()=>new("Invalid or unsupported fragmented subtitle track.");
    private static uint U32(byte[] data,int offset,int end)
    {
        if(offset<0 || offset>end-4)throw Invalid();
        return BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset,4));
    }
    private static ulong U64(byte[] data,int offset,int end)
    {
        if(offset<0 || offset>end-8)throw Invalid();
        return BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset,8));
    }
    private static IEnumerable<Box> Children(byte[] data,int start,int end)
    {
        if(start<0 || end>data.Length || start>end)throw Invalid();
        int count=0;
        while(start<end)
        {
            if(++count>50000)throw Invalid();
            ulong length=U32(data,start,end);
            uint type=U32(data,start+4,end);
            int header=8;
            if(length==1){length=U64(data,start+8,end);header=16;}
            if(length==0)length=(ulong)(end-start);
            if(length<(ulong)header || length>(ulong)(end-start))throw Invalid();
            yield return new(type,start,(int)length,header);
            start+=(int)length;
        }
    }
    private static Box? Find(byte[] data,Box parent,string type)=>Children(data,parent.Payload,parent.End)
        .SingleOrDefault(box=>box.Type==FourCc(type));
    private static Box Require(byte[] data,Box parent,string type)=>Find(data,parent,type)??throw Invalid();
    internal static IsoBmffTextTrack Parse(byte[] data,bool expectTtml=false)
    {
        var moov=Require(data,new(0,0,data.Length,0),"moov");
        var track=Children(data,moov.Payload,moov.End).Where(box=>box.Type==FourCc("trak")).SingleOrDefault()??throw Invalid();
        var media=Require(data,track,"mdia");
        var tkhd=Require(data,track,"tkhd");
        var mdhd=Require(data,media,"mdhd");
        uint id=ReadVersioned(tkhd),scale=ReadVersioned(mdhd);
        if(id==0 || scale==0 || Find(data,track,"edts")!=null)throw Invalid();
        var stsd=Require(data,Require(data,Require(data,media,"minf"),"stbl"),"stsd");
        if(U32(data,stsd.Payload+4,stsd.End)!=1)throw Invalid();
        var entry=Children(data,stsd.Payload+8,stsd.End).SingleOrDefault()??throw Invalid();
        if(entry.Type!=FourCc(expectTtml?"stpp":"wvtt"))throw Invalid();
        if(expectTtml)
        {
            int offset=entry.Payload+8;
            if(offset>=entry.End)throw Invalid();
            int end=Array.IndexOf(data,(byte)0,offset,entry.End-offset);
            if(end<0 || !Utf8.GetString(data,offset,end-offset).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("http://www.w3.org/ns/ttml",StringComparer.Ordinal))throw Invalid();
        }
        var mvex=Require(data,moov,"mvex");
        var trex=Children(data,mvex.Payload,mvex.End).SingleOrDefault(box=>box.Type==FourCc("trex") &&
            U32(data,box.Payload+4,box.End)==id)??throw Invalid();
        if(U32(data,trex.Payload+8,trex.End)!=1)throw Invalid();
        return new(id,scale,U32(data,trex.Payload+12,trex.End),U32(data,trex.Payload+16,trex.End),expectTtml);

        uint ReadVersioned(Box box)
        {
            uint version=U32(data,box.Payload,box.End)>>24;
            return U32(data,box.Payload+(version switch{0=>12,1=>20,_=>throw Invalid()}),box.End);
        }
    }
    private static Dictionary<int,int[]> Subsamples(byte[] data,Box traf)
    {
        var box=Find(data,traf,"subs");
        if(box==null)return [];
        uint version=U32(data,box.Payload,box.End)>>24;
        if(version>1)throw Invalid();
        uint count=U32(data,box.Payload+4,box.End);
        if(count>20000)throw Invalid();
        int offset=box.Payload+8,sample=0;
        var result=new Dictionary<int,int[]>();
        for(uint i=0;i<count;i++)
        {
            uint delta=U32(data,offset,box.End);offset+=4;
            if(delta==0||delta>20000||offset>box.End-2)throw Invalid();
            sample=checked(sample+(int)delta);
            if(sample>20000)throw Invalid();
            int parts=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));offset+=2;
            if(parts>64)throw Invalid();
            var sizes=new int[parts];
            for(int n=0;n<parts;n++)
            {
                int sizeBytes=version==0?2:4;
                if(offset>box.End-sizeBytes-6)throw Invalid();
                uint length=version==0?BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset)):U32(data,offset,box.End);
                if(length==0||length>6*1024*1024)throw Invalid();
                sizes[n]=(int)length;offset+=sizeBytes+6;
            }
            if(parts!=0)result.Add(sample-1,sizes);
        }
        if(offset!=box.End)throw Invalid();
        return result;
    }
    internal BroadcastCaptionCue[] Read(byte[] data,long resourceOffset,long presentationOffset,long manifestScale,
        long segmentStart,long segmentEnd,long playbackStart)
    {
        if(manifestScale<=0 || segmentEnd<=segmentStart)throw Invalid();
        var top=Children(data,0,data.Length).ToArray();
        var payloads=top.Where(box=>box.Type==FourCc("mdat")).ToArray();
        var cues=new List<BroadcastCaptionCue>();
        int samples=0;
        long first=long.MaxValue,last=long.MinValue;
        foreach(var moof in top.Where(box=>box.Type==FourCc("moof")))
        {
            var traf=Require(data,moof,"traf");
            var tfhd=Require(data,traf,"tfhd");
            var tfdt=Require(data,traf,"tfdt");
            uint flags=U32(data,tfhd.Payload,tfhd.End)&0xffffff;
            if((flags&~0x03003bu)!=0 || (flags&0x010000)!=0 || U32(data,tfhd.Payload+4,tfhd.End)!=trackId)throw Invalid();
            int cursor=tfhd.Payload+8;
            long baseOffset=moof.Start;
            if((flags&1)!=0){baseOffset=checked((long)U64(data,cursor,tfhd.End)-resourceOffset);cursor+=8;}
            if((flags&2)!=0){if(U32(data,cursor,tfhd.End)!=1)throw Invalid();cursor+=4;}
            uint duration=defaultDuration,size=defaultSize;
            if((flags&8)!=0){duration=U32(data,cursor,tfhd.End);cursor+=4;}
            if((flags&16)!=0){size=U32(data,cursor,tfhd.End);cursor+=4;}
            if((flags&32)!=0)cursor+=4;
            if(cursor!=tfhd.End)throw Invalid();
            uint version=U32(data,tfdt.Payload,tfdt.End)>>24;
            ulong decode=version switch{0=>U32(data,tfdt.Payload+4,tfdt.End),1=>U64(data,tfdt.Payload+4,tfdt.End),_=>throw Invalid()};
            long position=-1;int sampleIndex=0;
            var subs=ttml?Subsamples(data,traf):new Dictionary<int,int[]>();
            foreach(var run in Children(data,traf.Payload,traf.End).Where(box=>box.Type==FourCc("trun")))
            {
                uint header=U32(data,run.Payload,run.End),options=header&0xffffff;
                if(header>>24>1 || (options&~0xf05u)!=0)throw Invalid();
                uint count=U32(data,run.Payload+4,run.End);
                if(count>20000 || samples+count>20000)throw Invalid();
                samples+=(int)count;
                cursor=run.Payload+8;
                if((options&1)!=0){position=checked(baseOffset+unchecked((int)U32(data,cursor,run.End)));cursor+=4;}
                if((options&4)!=0)cursor+=4;
                if(position<0)throw Invalid();
                for(uint i=0;i<count;i++)
                {
                    uint Get(uint mask,uint fallback)
                    {
                        if((options&mask)==0)return fallback;
                        uint value=U32(data,cursor,run.End);cursor+=4;return value;
                    }
                    uint sampleDuration=Get(0x100,duration),sampleSize=Get(0x200,size);
                    _=Get(0x400,0);
                    uint rawComposition=Get(0x800,0);
                    long composition=header>>24==1?unchecked((int)rawComposition):rawComposition;
                    if(sampleDuration==0 || sampleSize>(ttml?8*1024*1024:65536) || sampleSize==0 || cursor>run.End ||
                        !payloads.Any(box=>position>=box.Payload && position<=box.End-(long)sampleSize))throw Invalid();
                    long start=checked((long)(((decimal)decode+composition)/scale*TimeSpan.TicksPerSecond-
                        (decimal)presentationOffset/manifestScale*TimeSpan.TicksPerSecond));
                    long end=checked(start+(long)((decimal)sampleDuration*TimeSpan.TicksPerSecond/scale));
                    first=Math.Min(first,start);last=Math.Max(last,end);
                    long cueStart=(Math.Max(start,segmentStart)-playbackStart)/TimeSpan.TicksPerMillisecond;
                    long cueEnd=(Math.Min(end,segmentEnd)-playbackStart)/TimeSpan.TicksPerMillisecond;
                    if(ttml)
                    {
                        long offsetTicks=checked((long)((decimal)presentationOffset/manifestScale*TimeSpan.TicksPerSecond));
                        try
                        {
                            int xmlSize=(int)sampleSize;List<byte[]> images=[];
                            if(subs.TryGetValue(sampleIndex,out var sizes))
                            {
                                if(sizes.Sum(value=>(long)value)!=sampleSize)throw Invalid();
                                xmlSize=sizes[0];int resourcePosition=checked((int)position+xmlSize);
                                foreach(int resourceSize in sizes.Skip(1))
                                {
                                    if(resourceSize>4*1024*1024)throw Invalid();
                                    images.Add(data.AsSpan(resourcePosition,resourceSize).ToArray());resourcePosition+=resourceSize;
                                }
                            }
                            if(xmlSize>6*1024*1024)throw Invalid();
                            cues.AddRange(TtmlText.Read(data,(int)position,xmlSize,checked(start+offsetTicks),checked(end+offsetTicks),
                                offsetTicks,segmentStart,segmentEnd,playbackStart,images));
                        }
                        catch(System.Xml.XmlException error){throw new FormatException(I18n.Diagnostic("Invalid TTML document.", "71121cb62044"),error);}
                    }
                    else foreach(var entry in Children(data,(int)position,checked((int)(position+sampleSize))))
                    {
                        if(entry.Type==FourCc("vtte"))continue;
                        if(entry.Type!=FourCc("vttc"))throw Invalid();
                        var text=Require(data,entry,"payl");
                        string value=BroadcastCaptions.PlainText(Utf8.GetString(data,text.Payload,text.End-text.Payload));
                        if(cueEnd>cueStart && value.Length>0)cues.Add(new(cueStart,cueEnd,value));
                    }
                    if(cues.Count>20000)throw Invalid();
                    position+=sampleSize;decode=checked(decode+sampleDuration);sampleIndex++;
                }
                if(cursor!=run.End)throw Invalid();
            }
            if(subs.Keys.Any(index=>index>=sampleIndex))throw Invalid();
        }
        long tolerance=TimeSpan.FromMilliseconds(160).Ticks;
        if(samples==0 || first<segmentStart-tolerance || first>segmentStart+tolerance ||
            last<segmentEnd-tolerance || last>segmentEnd+tolerance)throw Invalid();
        return cues.ToArray();
    }
}
