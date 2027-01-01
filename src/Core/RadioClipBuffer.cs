namespace MultiTunnelDL.Core;

internal sealed record RadioClip(byte[] Bytes,string Extension,DateTimeOffset From,DateTimeOffset Until,
    string Title,RadioTitleMarker[] Titles);

internal sealed class RadioClipBuffer
{
    private const int MaximumBytes=8*1024*1024;
    private const int WishMaximumBytes=32*1024*1024;
    private readonly object gate=new();
    private sealed record Chunk(long Offset,DateTimeOffset Time,byte[] Bytes);
    private readonly Queue<Chunk> chunks=new();
    private readonly List<RadioTitleMarker> markers=[];
    private int seconds,size;
    private long offset;
    private string? extension;
    private OggRadioClipBuffer? ogg;
    private NativeFlacRadioClipBuffer? flac;
    private string title="";
    private sealed class Wish(string title,string format,DateTimeOffset trigger)
    {
        internal string Title{get;}=title;
        internal string Format{get;}=format;
        internal DateTimeOffset Trigger{get;}=trigger;
        internal readonly List<Chunk> Chunks=[];
        internal readonly List<RadioTitleMarker> Markers=[];
        internal int Size;
        internal Func<RadioClip>? PacketClip;
    }
    private string? wanted;
    private bool exact;
    private int preRoll;
    private Wish? capturing,completed;
    internal bool Supported{get{lock(gate)return extension is ".mp3" or ".aac" or ".ogg" or ".flac";}}
    internal bool WishSupported{get{lock(gate)return extension is ".mp3" or ".aac" or ".ogg" or ".flac";}}
    internal string WishStatus
    {
        get{lock(gate)return capturing!=null?"Title Wish · Recording is underway":completed!=null?"Title Wish · Save":
            wanted!=null?"Title Wish · Waiting for "+wanted:"";}
    }
    internal void Configure(int duration)
    {
        if(duration is not (0 or 15 or 30 or 60 or 120))throw new FormatException(I18n.Diagnostic("Check radio buffer time.", "f6b8f12c7205"));
        lock(gate)
        {
            seconds=duration;
            ConfigurePacketBuffer(wanted!=null||capturing!=null?Math.Max(duration,15):duration);
            Trim(DateTimeOffset.UtcNow);
        }
    }
    private void ConfigurePacketBuffer(int duration){ogg?.Configure(duration);flac?.Configure(duration);}
    internal void Format(string? media)
    {
        lock(gate)
        {
            if(extension==media)return;
            Clear();
            wanted=null;capturing=completed=null;
            title="";
            extension=media;
            ogg=media==".ogg"?new OggRadioClipBuffer():null;
            flac=media==".flac"?new NativeFlacRadioClipBuffer():null;
            ConfigurePacketBuffer(seconds);
        }
    }
    internal void Title(string value,long? sourcePosition=null)
    {
        lock(gate)
        {
            var now=DateTimeOffset.UtcNow;
            long position=sourcePosition.HasValue?Math.Clamp(sourcePosition.Value,0,offset):offset;
            if(markers.Count>0)position=Math.Max(position,markers[^1].AudioBytes);
            if(capturing!=null&&value!=capturing.Title)EndWish(position);
            title=value;
            if((seconds!=0||wanted!=null||capturing!=null)&&(extension is ".mp3" or ".aac" or ".ogg" or ".flac"))
            {
                if(markers.Count>=256)markers.RemoveRange(0,markers.Count-255);
                markers.Add(new(position,now,value));
            }
            BeginWish(now,position);
        }
    }
    internal void ArmWish(string phrase,bool exactMatch,int preRollSeconds)
    {
        phrase=phrase.Trim();
        if(phrase.Length is <2 or >120 || TvLibrary.Title(phrase,120)!=phrase || preRollSeconds is not (0 or 5 or 10 or 15))
            throw new FormatException(I18n.Diagnostic("Check the title and the pre-run.", "b6c1d8cb3f80"));
        lock(gate)
        {
            if(extension is not (".mp3" or ".aac" or ".ogg" or ".flac"))throw new FormatException(I18n.Diagnostic("The title request requires a direct MP3, AAC, Ogg or FLAC stream.", "4aebe4a298d8"));
            if(capturing!=null || completed!=null)throw new FormatException(I18n.Diagnostic("The previous title request is still recorded or stored.", "4de345e9e92f"));
            wanted=phrase;exact=exactMatch;preRoll=preRollSeconds;
            if(preRoll>0 && seconds<preRoll)seconds=15;
            ConfigurePacketBuffer(Math.Max(seconds,15));
            BeginWish(DateTimeOffset.UtcNow,offset);
        }
    }
    internal void CancelWish()
    {
        lock(gate){wanted=null;capturing=completed=null;ogg?.CancelWish();flac?.CancelWish();ConfigurePacketBuffer(seconds);}
    }
    private void BeginWish(DateTimeOffset now,long position)
    {
        if(wanted==null || capturing!=null || completed!=null || extension is not (".mp3" or ".aac" or ".ogg" or ".flac") ||
            !(exact?title.Equals(wanted,StringComparison.CurrentCultureIgnoreCase):title.Contains(wanted,StringComparison.CurrentCultureIgnoreCase)))return;
        Trim(now);
        var wish=new Wish(title,extension,now);
        if(ogg!=null||flac!=null)
        {
            wish.Markers.AddRange(markers);
            wish.Markers.Add(new(position,now,title));
            ogg?.BeginWish(position,now,preRoll);flac?.BeginWish(position,now,preRoll);capturing=wish;return;
        }
        foreach(var chunk in chunks.Where(c=>preRoll>0 && c.Time>=now.AddSeconds(-preRoll)))
        {
            wish.Chunks.Add(chunk);wish.Size+=chunk.Bytes.Length;
        }
        if(wish.Chunks.Count>0)
        {
            long first=wish.Chunks[0].Offset;
            var previous=markers.LastOrDefault(m=>m.AudioBytes<first);
            if(previous!=null)wish.Markers.Add(previous);
            wish.Markers.AddRange(markers.Where(m=>m.AudioBytes>=first && m.AudioBytes<offset));
        }
        wish.Markers.Add(new(position,now,title));
        capturing=wish;
    }
    private void EndWish(long endOffset)
    {
        if(capturing is not {} wish)return;
        if(ogg!=null)wish.PacketClip=ogg.FinishWish(endOffset,wish.Markers.ToArray(),wish.Title);
        else if(flac!=null)wish.PacketClip=flac.FinishWish(endOffset,wish.Markers.ToArray(),wish.Title);
        completed=wish;capturing=null;wanted=null;
        ConfigurePacketBuffer(seconds);
    }
    internal void FinishWish()
    {
        lock(gate){flac?.Complete(DateTimeOffset.UtcNow);if(capturing!=null)EndWish(offset);}
    }
    internal Func<RadioClip>? TakeWish()
    {
        lock(gate)
        {
            var wish=completed;
            if(wish==null)return null;
            completed=null;
            return wish.PacketClip??(()=>BuildClip(wish.Chunks.ToArray(),wish.Markers.ToArray(),wish.Format,wish.Title,preferTitle:true));
        }
    }
    internal void Add(ReadOnlyMemory<byte> bytes)
    {
        lock(gate)
        {
            if(extension is not (".mp3" or ".aac" or ".ogg" or ".flac") || bytes.IsEmpty)return;
            var now=DateTimeOffset.UtcNow;
            if(bytes.Length>MaximumBytes)throw new IOException(I18n.Diagnostic("Audio section too large.", "f056fdf3ebab"));
            if(ogg!=null||flac!=null)
            {
                if(seconds>0&&markers.Count==0&&title.Length>0)markers.Add(new(offset,now,title));
                ogg?.Append(bytes.Span,now);flac?.Append(bytes.Span,now);offset+=bytes.Length;Trim(now);
                if(ogg?.WishFull==true||flac?.WishFull==true)EndWish(offset);return;
            }
            if(seconds==0 && capturing==null){offset+=bytes.Length;return;}
            byte[] copy=bytes.ToArray();
            var chunk=new Chunk(offset,now,copy);
            if(seconds>0)
            {
                if(chunks.Count==0 && title.Length>0)markers.Add(new(offset,now,title));
                chunks.Enqueue(chunk);size+=copy.Length;
            }
            if(capturing is {} wish)
            {
                if(wish.Size+copy.Length>WishMaximumBytes || now-wish.Trigger>TimeSpan.FromMinutes(20))EndWish(offset);
                else{wish.Chunks.Add(chunk);wish.Size+=copy.Length;}
            }
            offset+=copy.Length;
            Trim(now);
        }
    }
    private void Trim(DateTimeOffset now)
    {

        if(ogg!=null||flac!=null)
        {
            ogg?.Trim(now);flac?.Trim(now);
            long oldest=ogg?.OldestOffset??flac!.OldestOffset;
            int keepOgg=markers.FindLastIndex(marker=>marker.AudioBytes<=oldest);
            if(keepOgg>0)markers.RemoveRange(0,keepOgg);
            return;
        }
        if(seconds==0){chunks.Clear();markers.Clear();size=0;return;}
        while(chunks.TryPeek(out var first) && (size>MaximumBytes || first.Time<now.AddSeconds(-seconds)))
        {
            size-=chunks.Dequeue().Bytes.Length;
        }
        long start=chunks.TryPeek(out var head)?head.Offset:offset;
        int keep=markers.FindLastIndex(m=>m.AudioBytes<=start);
        if(keep>0)markers.RemoveRange(0,keep);
    }
    private void Clear()
    {
        chunks.Clear();markers.Clear();offset=0;size=0;
    }
    internal RadioClip Snapshot()
    {
        Chunk[] entries;
        RadioTitleMarker[] observed;
        string format,current;
        Func<RadioClip>? capture=null;
        lock(gate)
        {
            Trim(DateTimeOffset.UtcNow);
            if(ogg!=null||flac!=null)
            {
                if(seconds==0)throw new FormatException(I18n.Diagnostic("For a radio clipping, turn on the buffer first.", "15bc3fa76913"));
                capture=ogg!=null?ogg.Capture(markers.ToArray(),title):flac!.Capture(markers.ToArray(),title);
            }
            else if(extension is not (".mp3" or ".aac" or ".ogg" or ".flac") || chunks.Count==0)
                throw new FormatException(I18n.Diagnostic("For a radio clip, first turn on the buffer and play an MP3, AAC, Ogg or FLAC transmitter.", "3e161ef8fb31"));
            entries=chunks.ToArray();observed=markers.ToArray();format=extension??"";current=title;
        }
        return capture!=null?capture():BuildClip(entries,observed,format,current);
    }
    private static RadioClip BuildClip(Chunk[] entries,RadioTitleMarker[] markers,string format,string title,bool preferTitle=false)
    {
        if(entries.Length==0)throw new IOException(I18n.Diagnostic("No audio data for this title has yet been received.", "c1c97eb315e9"));
        byte[] data=new byte[entries.Sum(e=>e.Bytes.Length)];
        int position=0;
        foreach(var entry in entries)
        {
            entry.Bytes.CopyTo(data,position);
            position+=entry.Bytes.Length;
        }
        var (start,end)=CompleteFrames(data,format);
        if(end<=start)throw new IOException(I18n.Diagnostic("No continuous readable audio frames in the buffer yet.", "c0459b1b4839"));
        long origin=entries[0].Offset+start,final=entries[0].Offset+end;
        var observed=markers.Where(m=>m.AudioBytes>=origin && m.AudioBytes<final)
            .Select(m=>m with{AudioBytes=m.AudioBytes-origin}).ToList();
        var before=markers.LastOrDefault(m=>m.AudioBytes<origin);
        if(before!=null)observed.Insert(0,before with{AudioBytes=0});
        return new(data[start..end],format,entries[0].Time,entries[^1].Time,
            preferTitle && title.Length>0?title:observed.LastOrDefault(m=>m.Title!="")?.Title??title,observed.ToArray());
    }

    // Find real frame boundaries and discard incomplete edges. A title marker
    // is advisory because the broadcaster can send it after the song started.
    private static (int Start,int End) CompleteFrames(byte[] data,string extension)
    {
        int bestStart=0,bestEnd=0;
        for(int index=0;index<=data.Length-7;)
        {
            int length=FrameLength(data.AsSpan(index),extension);
            if(length<=0 || index+length>data.Length){index++;continue;}
            int next=index+length,frames=1;
            while(next<=data.Length-7)
            {
                int size=FrameLength(data.AsSpan(next),extension);
                if(size<=0 || next+size>data.Length)break;
                next+=size;frames++;
            }
            if(frames>=2 && next-index>bestEnd-bestStart){bestStart=index;bestEnd=next;}
            index=frames>=2?next:index+1;
        }
        return (bestStart,bestEnd);
    }
    private static readonly int[] Mpeg1Bitrates=[0,32,40,48,56,64,80,96,112,128,160,192,224,256,320,0];
    private static readonly int[] Mpeg2Bitrates=[0,8,16,24,32,40,48,56,64,80,96,112,128,144,160,0];
    private static readonly int[] SampleRates=[44100,48000,32000];
    private static int FrameLength(ReadOnlySpan<byte> data,string extension)
    {
        if(data.Length<7 || data[0]!=0xff)return 0;
        if(extension==".aac")
        {
            if((data[1]&0xf6)!=0xf0 || ((data[2]>>2)&15)>=13)return 0;
            int header=(data[1]&1)==1?7:9;
            int length=((data[3]&3)<<11)|(data[4]<<3)|(data[5]>>5);
            return length>=header?length:0;
        }
        if((data[1]&0xe0)!=0xe0 || (data[1]&6)!=2)return 0;
        int version=(data[1]>>3)&3,rate=(data[2]>>2)&3;
        if(version==1 || rate==3)return 0;
        var table=version==3?Mpeg1Bitrates:Mpeg2Bitrates;
        int bitrate=table[data[2]>>4];
        if(bitrate==0)return 0;
        int sampleRate=SampleRates[rate]/(version==3?1:version==2?2:4);
        return (version==3?144000:72000)*bitrate/sampleRate+((data[2]>>1)&1);
    }
}
