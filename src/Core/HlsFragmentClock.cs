using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// Read the presentation origin of an unencrypted, already received CMAF
// initialization and first fragment. The caller supplies bounded byte prefixes.
internal sealed class HlsFragmentClock
{
    private sealed record Track(uint Scale,uint DefaultDuration);
    private readonly Dictionary<uint,Track> tracks;
    private HlsFragmentClock(Dictionary<uint,Track> tracks)=>this.tracks=tracks;
    private static uint U32(ReadOnlySpan<byte> data)=>BinaryPrimitives.ReadUInt32BigEndian(data);
    private static ulong U64(ReadOnlySpan<byte> data)=>BinaryPrimitives.ReadUInt64BigEndian(data);

    // A complete metadata box must fit in the prefix. A truncated mdat at
    // the end is harmless because its bytes are never interpreted here.
    private static bool Next(ReadOnlySpan<byte> bytes,out uint type,out int length,out ReadOnlySpan<byte> payload)
    {
        type=0;length=0;payload=default;
        if(bytes.Length<8)return false;
        ulong size=U32(bytes);
        type=U32(bytes[4..]);
        int header=8;
        if(size==1)
        {
            if(bytes.Length<16)return false;
            size=U64(bytes[8..]);header=16;
        }
        if(size==0)size=(ulong)bytes.Length;
        if(size<(ulong)header || size>(ulong)bytes.Length)return false;
        length=(int)size;
        payload=bytes.Slice(header,length-header);
        return true;
    }
    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> container,uint wanted)
    {
        while(Next(container,out uint type,out int length,out var payload))
        {
            if(type==wanted)return payload;
            container=container[length..];
        }
        return default;
    }
    internal static HlsFragmentClock? Parse(ReadOnlySpan<byte> initialization)
    {
        var movie=Find(initialization,0x6d6f6f76); // moov
        if(movie.IsEmpty)return null;
        var defaults=new Dictionary<uint,uint>();
        var mvex=Find(movie,0x6d766578);
        while(Next(mvex,out uint kind,out int extensionSize,out var payload))
        {
            if(kind==0x74726578 && payload.Length>=24)
                defaults[U32(payload[4..])]=U32(payload[12..]); // trex
            mvex=mvex[extensionSize..];
        }
        var result=new Dictionary<uint,Track>();
        while(Next(movie,out uint type,out int trackSize,out var track))
        {
            movie=movie[trackSize..];
            if(type!=0x7472616b)continue; // trak
            var media=Find(track,0x6d646961);
            var handler=Find(media,0x68646c72);
            if(handler.Length<12 || U32(handler[8..]) is not (0x76696465 or 0x736f756e))continue;
            var trackHeader=Find(track,0x746b6864);
            var mediaHeader=Find(media,0x6d646864);
            if(trackHeader.IsEmpty || mediaHeader.IsEmpty)return null;
            int trackOffset=trackHeader[0] switch{0=>12,1=>20,_=>-1};
            int scaleOffset=mediaHeader[0] switch{0=>12,1=>20,_=>-1};
            if(trackOffset<0 || scaleOffset<0 || trackHeader.Length<trackOffset+4 || mediaHeader.Length<scaleOffset+4)
                return null;
            uint id=U32(trackHeader[trackOffset..]),scale=U32(mediaHeader[scaleOffset..]);
            if(id==0 || scale==0 || result.Count>=16)return null;
            // Nontrivial edit lists change the presented clock. Do not infer
            // an origin from their decode timestamps.
            var edits=Find(Find(track,0x65647473),0x656c7374);
            if(!edits.IsEmpty && !IdentityEdit(edits))return null;
            if(!result.TryAdd(id,new(scale,defaults.GetValueOrDefault(id))))return null;
        }
        return result.Count>0?new(result):null;
    }
    private static bool IdentityEdit(ReadOnlySpan<byte> edit)
    {
        if(edit.Length<8 || U32(edit[4..])!=1)return false;
        return edit[0] switch
        {
            0=>edit.Length==20 && U32(edit[12..])==0 && U32(edit[16..])==0x10000,
            1=>edit.Length==28 && U64(edit[16..])==0 && U32(edit[24..])==0x10000,
            _=>false
        };
    }
    internal long? FirstPresentationTicks(ReadOnlySpan<byte> fragment)
    {
        var earliest=FirstPresentation90k(fragment);
        if(!earliest.HasValue)return null;
        decimal modulo=earliest.Value%TransportStreamSignal.PtsWrap;
        return (long)((decimal.Round(modulo)+TransportStreamSignal.PtsWrap)%TransportStreamSignal.PtsWrap);
    }
    internal long? FirstAbsolutePresentationTicks(ReadOnlySpan<byte> fragment)
    {
        var earliest=FirstPresentation90k(fragment);
        if(earliest is null)return null;
        decimal ticks=earliest.Value*TimeSpan.TicksPerSecond/90000;
        return ticks>=long.MinValue && ticks<=long.MaxValue?(long)decimal.Round(ticks):null;
    }
    private decimal? FirstPresentation90k(ReadOnlySpan<byte> fragment)
    {
        var movie=Find(fragment,0x6d6f6f66); // moof
        decimal? earliest=null;
        while(Next(movie,out uint type,out int size,out var traf))
        {
            movie=movie[size..];
            if(type!=0x74726166)continue;
            var header=Find(traf,0x74666864);
            var time=Find(traf,0x74666474);
            if(header.Length<8 || !tracks.TryGetValue(U32(header[4..]),out var track))continue;
            if(time.Length<8 || time[0] is not (0 or 1) || time[0]==1 && time.Length<12)return null;
            ulong decode=time[0]==1?U64(time[4..]):U32(time[4..]);
            uint flags=U32(header)&0xffffff;
            int offset=8;
            if((flags&1)!=0)offset+=8;
            if((flags&2)!=0)offset+=4;
            uint duration=track.DefaultDuration;
            if((flags&8)!=0)
            {
                if(header.Length<offset+4)return null;
                duration=U32(header[offset..]);
            }
            bool found=false;
            while(Next(traf,out uint box,out int runSize,out var run))
            {
                traf=traf[runSize..];
                if(box!=0x7472756e)continue;
                if(run.Length<8 || run[0] is not (0 or 1))return null;
                uint count=U32(run[4..]),options=U32(run)&0xffffff;
                if(count>50000)return null;
                int cursor=8;
                if((options&1)!=0)cursor+=4;
                if((options&4)!=0)cursor+=4;
                for(uint i=0;i<count;i++)
                {
                    uint length=duration;
                    if((options&0x100)!=0)
                    {
                        if(run.Length<cursor+4)return null;
                        length=U32(run[cursor..]);cursor+=4;
                    }
                    if((options&0x200)!=0)cursor+=4;
                    if((options&0x400)!=0)cursor+=4;
                    long composition=0;
                    if((options&0x800)!=0)
                    {
                        if(run.Length<cursor+4)return null;
                        uint raw=U32(run[cursor..]);cursor+=4;
                        composition=run[0]==1?unchecked((int)raw):(long)raw;
                    }
                    if(cursor>run.Length || length==0 || decode>ulong.MaxValue-length)return null;
                    decimal presentation=((decimal)decode+composition)*90000/track.Scale;
                    earliest=earliest.HasValue?Math.Min(earliest.Value,presentation):presentation;
                    decode+=length;found=true;
                }
            }
            if(!found)return null;
        }
        return earliest;
    }
}
