namespace MultiTunnelDL.Core;

// Native FLAC radio does not have container page lengths. Find boundaries
// using the next valid frame header, original frame/footer CRC, and the
// encoded sample/frame sequence. The compressed subframes stay untouched.
internal sealed class NativeFlacRadioClipBuffer
{
    private const int BufferLimit=8*1024*1024,WishLimit=32*1024*1024,MaximumFrame=2*1024*1024,MaximumMetadata=2*1024*1024;
    private sealed record Frame(byte[] Bytes,long Offset,long EndOffset,DateTimeOffset Time,int Run);
    private readonly Queue<Frame> ring=new();
    private readonly List<byte[]> metadata=[];
    private readonly List<Frame> wishFrames=[];
    private byte[] pending=new byte[65536];
    private int used,scan,seconds,ringBytes,wishBytes,metadataBytes,blocks,run;
    private long offset;
    private bool signature,headersDone,invalid,wishActive,wishFull;
    private DateTimeOffset wishStarted;
    private FlacFrameRebaser.FrameHeader? frameHeader;
    internal long OldestOffset=>ring.TryPeek(out var first)?first.Offset:offset;
    internal bool WishFull=>wishFull;
    internal void Configure(int duration){seconds=duration;Trim(DateTimeOffset.UtcNow);}

    internal void Append(ReadOnlySpan<byte> data,DateTimeOffset now)
    {
        if(invalid){offset+=data.Length;return;}
        while(data.Length>0)
        {
            if(used==pending.Length)
            {
                if(pending.Length>=MaximumFrame+32){Reject();offset+=data.Length;return;}
                Array.Resize(ref pending,Math.Min(MaximumFrame+32,pending.Length*2));
            }
            int count=Math.Min(pending.Length-used,data.Length);
            data[..count].CopyTo(pending.AsSpan(used));used+=count;data=data[count..];
            Process(now);
            if(invalid){offset+=data.Length;return;}
        }
        Trim(now);
    }
    private void Consume(int count)
    {
        pending.AsSpan(count,used-count).CopyTo(pending);used-=count;offset+=count;
    }
    private void Reject()
    {
        invalid=true;offset+=used;used=0;frameHeader=null;scan=0;
        if(wishActive)wishFull=true;
    }
    private void Process(DateTimeOffset now)
    {
        if(!signature)
        {
            if(used<4)return;
            if(!pending.AsSpan(0,4).SequenceEqual("fLaC"u8)){Reject();return;}
            Consume(4);signature=true;
        }
        while(!headersDone)
        {
            if(used<4)return;
            int type=pending[0]&127;bool last=(pending[0]&128)!=0;
            int length=(pending[1]<<16)|(pending[2]<<8)|pending[3];
            if(type==127||blocks>=128||length+metadataBytes+4>MaximumMetadata||
                blocks==0&&(type!=0||length!=34)||blocks!=0&&type==0)
            {Reject();return;}
            if(used<length+4)return;
            metadataBytes+=length+4;blocks++;
            // Seek tables and cue sheets describe positions in the original
            // longer stream. Padding need not consume memory in a clip.
            if(type is not (1 or 3 or 5))metadata.Add(pending.AsSpan(0,length+4).ToArray());
            Consume(length+4);headersDone=last;
        }
        while(used>=16)
        {
            if(frameHeader==null)
            {
                int start=FindHeader(0,out var header);
                if(start<0)
                {
                    if(used>16){Consume(used-16);run++;}
                    return;
                }
                if(start>0){Consume(start);run++;}
                frameHeader=header;scan=header.HeaderCrc+2;
            }
            var current=frameHeader.Value;
            int next=FindHeader(scan,out var following);
            if(next<0)
            {
                scan=Math.Max(scan,used-15);
                if(used>MaximumFrame){Reject();}
                return;
            }
            scan=next+1;
            bool continuous=current.Variable==following.Variable&&following.Number==current.Number+
                (current.Variable?(ulong)current.SampleCount:1);
            if(next<current.HeaderCrc+4)continue;
            var candidate=pending.AsSpan(0,next);
            bool valid=FlacFrameRebaser.Crc16(candidate[..^2])==
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(candidate[^2..]);
            if(!valid&&!continuous)continue; // likely a sync pattern in compressed samples
            if(valid)AddFrame(candidate,now);
            if(!continuous||!valid)run++;
            if(!continuous&&wishActive)wishFull=true;
            Consume(next);frameHeader=following;scan=following.HeaderCrc+2;
        }
    }
    private int FindHeader(int start,out FlacFrameRebaser.FrameHeader header)
    {
        for(int i=start;i<=used-16;i++)
        {
            if(pending[i]==255&&(pending[i+1]&0xfe)==0xf8&&
                FlacFrameRebaser.TryHeader(pending.AsSpan(i,used-i),out header))return i;
        }
        header=default;return -1;
    }
    private void AddFrame(ReadOnlySpan<byte> frame,DateTimeOffset now)
    {
        if(seconds==0&&!wishActive)return;
        var item=new Frame(frame.ToArray(),offset,offset+frame.Length,now,run);
        if(seconds>0){ring.Enqueue(item);ringBytes+=item.Bytes.Length;}
        if(wishActive)AddWish(item,now);
    }
    private void AddWish(Frame item,DateTimeOffset now)
    {
        if(wishFull)return;
        if(wishFrames.Count>0&&wishFrames[^1].Run!=item.Run||wishBytes+item.Bytes.Length+metadataBytes>WishLimit||
            now-wishStarted>TimeSpan.FromMinutes(20)){wishFull=true;return;}
        wishFrames.Add(item);wishBytes+=item.Bytes.Length;
    }
    internal void Trim(DateTimeOffset now)
    {
        while(ring.TryPeek(out var first)&&(seconds==0||ringBytes+metadataBytes>BufferLimit||first.Time<now.AddSeconds(-seconds)))
            ringBytes-=ring.Dequeue().Bytes.Length;
        if(wishActive&&now-wishStarted>TimeSpan.FromMinutes(20))wishFull=true;
    }
    internal void BeginWish(long position,DateTimeOffset now,int preRoll)
    {
        CancelWish();wishActive=true;wishStarted=now;
        var candidates=ring.Where(item=>item.EndOffset>position||preRoll>0&&item.Time>=now.AddSeconds(-preRoll)).ToArray();
        if(candidates.Length==0)return;
        int selected=candidates[^1].Run;
        foreach(var item in candidates.Where(item=>item.Run==selected))AddWish(item,now);
    }
    internal Func<RadioClip> FinishWish(long end,RadioTitleMarker[] markers,string title)
    {
        var frames=wishFrames.Where(item=>item.EndOffset<=end).ToArray();
        var headers=metadata.ToArray();CancelWish();
        return ()=>Build(headers,frames,markers,title,true);
    }
    internal void Complete(DateTimeOffset now)
    {
        if(invalid||!headersDone||frameHeader is not {} header||used<header.HeaderCrc+4)return;
        var candidate=pending.AsSpan(0,used);
        if(FlacFrameRebaser.Crc16(candidate[..^2])!=System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(candidate[^2..]))return;
        AddFrame(candidate,now);Consume(used);frameHeader=null;scan=0;Trim(now);
    }
    internal void CancelWish()
    {
        wishActive=false;wishFull=false;wishBytes=0;wishFrames.Clear();
    }
    internal Func<RadioClip> Capture(RadioTitleMarker[] markers,string title)
    {
        Trim(DateTimeOffset.UtcNow);
        if(ring.Count==0)throw new IOException(I18n.Diagnostic("No full FLAC frames in the radio buffer yet.", "665c019ae05f"));
        int selected=ring.Last().Run;
        var frames=ring.Where(item=>item.Run==selected).ToArray();var headers=metadata.ToArray();
        return ()=>Build(headers,frames,markers,title,false);
    }
    private static RadioClip Build(byte[][] metadata,Frame[] frames,RadioTitleMarker[] markers,string title,bool preferTitle)
    {
        if(metadata.Length==0||metadata[0].Length!=38||frames.Length==0)
            throw new IOException(I18n.Diagnostic("No full FLAC frames for this title have yet been received.", "779bff2cd420"));
        var rewrite=new FlacFrameRebaser();var outputFrames=new byte[frames.Length][];
        for(int i=0;i<frames.Length;i++)outputFrames[i]=rewrite.Rewrite(frames[i].Bytes);
        var headers=metadata.Select(block=>block.ToArray()).ToArray();
        rewrite.UpdateStreamInfo(headers[0].AsSpan(4));
        using var output=new MemoryStream();output.Write("fLaC"u8);
        for(int i=0;i<headers.Length;i++)
        {
            headers[i][0]=(byte)((headers[i][0]&127)|(i==headers.Length-1?128:0));output.Write(headers[i]);
        }
        var mapped=new long[frames.Length];
        for(int i=0;i<frames.Length;i++){mapped[i]=output.Position;output.Write(outputFrames[i]);}
        var observed=new List<RadioTitleMarker>();
        if(markers.LastOrDefault(m=>m.AudioBytes<frames[0].Offset) is {} before)observed.Add(before with{AudioBytes=0});
        foreach(var marker in markers.Where(item=>item.AudioBytes>=frames[0].Offset&&item.AudioBytes<frames[^1].EndOffset))
        {
            int i=Array.FindIndex(frames,frame=>frame.Offset>=marker.AudioBytes);
            if(observed.Count==0||observed[^1].Title!=marker.Title)
                observed.Add(marker with{AudioBytes=mapped[i<0?frames.Length-1:i]});
        }
        string name=preferTitle&&title.Length>0?title:observed.LastOrDefault(item=>item.Title!="")?.Title??title;
        return new(output.ToArray(),".flac",frames[0].Time,frames[^1].Time,name,observed.ToArray());
    }
}
