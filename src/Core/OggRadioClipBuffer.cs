using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// Reconstruct independent Ogg logical streams from complete packets.
// Decoder headers are immutable once audio starts and remain available for
// each group across a chained title change.
internal sealed class OggRadioClipBuffer
{
    private const int HeaderLimit=1024*1024,PacketLimit=1024*1024,BufferLimit=8*1024*1024,WishLimit=32*1024*1024;
    private sealed class StreamDefinition(string codec,uint serial,byte[][] headers,int bytes)
    {
        internal string Codec{get;}=codec;
        internal uint Serial{get;}=serial;
        internal byte[][] Headers{get;}=headers;
        internal int Bytes{get;}=bytes;
    }
    private sealed record AudioGroup(StreamDefinition Stream,byte[][] Packets,long PreviousGranule,long Granule,bool First,
        long Offset,long EndOffset,DateTimeOffset Time,int Size);
    private sealed class Wish(DateTimeOffset trigger)
    {
        internal readonly List<AudioGroup> Groups=[];
        internal readonly HashSet<StreamDefinition> Streams=[];
        internal int Bytes;
        internal bool Full;
        internal void Add(AudioGroup group,DateTimeOffset now)
        {
            if(Full)return;
            int added=group.Size+(Streams.Contains(group.Stream)?0:group.Stream.Bytes);
            if(Bytes+added>WishLimit||now-trigger>TimeSpan.FromMinutes(20)){Full=true;return;}
            Groups.Add(group);Streams.Add(group.Stream);Bytes+=added;
        }
    }
    private readonly byte[] page=new byte[27+255+255*255];
    private readonly MemoryStream packet=new();
    private readonly List<byte[]> headers=[];
    private readonly Queue<AudioGroup> audio=new();
    private readonly Dictionary<StreamDefinition,int> retained=new();
    private int used,required=27,seconds,headerBytes,audioBytes,retainedHeaders,expectedHeaders;
    private uint? serial;
    private uint sequence;
    private long offset,pageOffset,previousGranule;
    private bool broken,packetPending,firstAudio=true,ended;
    private string codec="";
    private StreamDefinition? definition;
    private Wish? wish;
    internal long OldestOffset=>audio.TryPeek(out var first)?first.Offset:offset;
    internal bool Ready=>audio.Count>0;
    internal bool WishFull=>wish?.Full==true;

    internal void Configure(int duration)
    {
        seconds=duration;Trim(DateTimeOffset.UtcNow);
    }
    private void ResetStream()
    {
        packet.SetLength(0);packet.Capacity=0;packetPending=false;headers.Clear();headerBytes=0;
        expectedHeaders=0;serial=null;sequence=0;previousGranule=0;firstAudio=true;ended=false;codec="";definition=null;
    }
    internal void Append(ReadOnlySpan<byte> data,DateTimeOffset now)
    {
        if(broken){offset+=data.Length;Trim(now);return;}
        while(data.Length>0)
        {
            int count=Math.Min(required-used,data.Length);
            data[..count].CopyTo(page.AsSpan(used));data=data[count..];used+=count;offset+=count;
            if(used!=required)continue;
            if(required==27)
            {
                if(!page.AsSpan(0,4).SequenceEqual("OggS"u8)||page[4]!=0||(page[5]&~7)!=0)
                {
                    ResetStream();broken=true;offset+=data.Length;break;
                }
                required+=page[26];if(required>used)continue;
            }
            int header=27+page[26];
            if(required==header)
            {
                for(int i=27;i<header;i++)required+=page[i];
                if(required>used)continue;
            }
            ReadPage(page.AsSpan(0,used),now);
            pageOffset=offset;used=0;required=27;
        }
        Trim(now);
    }
    private void ReadPage(ReadOnlySpan<byte> data,DateTimeOffset now)
    {
        uint id=BinaryPrimitives.ReadUInt32LittleEndian(data[14..]),number=BinaryPrimitives.ReadUInt32LittleEndian(data[18..]);
        byte flags=data[5];
        if(BinaryPrimitives.ReadUInt32LittleEndian(data[22..])!=OggRadioTitles.Checksum(data))
        {if(serial==id)ResetStream();return;}
        if((flags&2)!=0)
        {
            if(number!=0||(flags&1)!=0)return;
            if(serial.HasValue&&!ended)return;
            ResetStream();serial=id;
        }
        if(serial!=id||ended)return;
        if(number!=sequence||((flags&1)!=0)!=packetPending){ResetStream();return;}
        sequence=unchecked(number+1);
        int body=27+data[26];
        var completed=new List<byte[]>();
        int audioPackets=0;
        foreach(byte lace in data.Slice(27,data[26]))
        {
            if(packet.Length+lace>PacketLimit){ResetStream();return;}
            packet.Write(data.Slice(body,lace));body+=lace;packetPending=lace==255;
            if(packetPending)continue;
            var value=packet.GetBuffer().AsSpan(0,checked((int)packet.Length));
            if(headers.Count==0)
            {
                if(!Identify(value)){ResetStream();return;}
                headers.Add(value.ToArray());headerBytes=value.Length;
                packet.SetLength(0);continue;
            }
            if(headers.Count<expectedHeaders)
            {
                if(!ValidHeader(value)||headerBytes+value.Length>HeaderLimit){ResetStream();return;}
                headers.Add(value.ToArray());headerBytes+=value.Length;
            }
            else if(value.Length==0||!ValidAudio(value))
            {ResetStream();return;}
            else
            {
                audioPackets++;
                if(seconds>0||wish!=null)completed.Add(value.ToArray());
            }
            packet.SetLength(0);
        }
        if(audioPackets>0)
        {
            long granule=BinaryPrimitives.ReadInt64LittleEndian(data[6..]);
            if(granule<previousGranule||granule==long.MaxValue){ResetStream();return;}
            if(completed.Count>0)
            {
                definition??=new(codec,id,headers.ToArray(),headerBytes);
                int bytes=completed.Sum(item=>item.Length+item.Length/255+40)+96;
                var group=new AudioGroup(definition,completed.ToArray(),previousGranule,granule,firstAudio,pageOffset,offset,now,bytes);
                if(seconds>0)Retain(group);
                wish?.Add(group,now);
            }
            previousGranule=granule;firstAudio=false;
        }
        if((flags&4)!=0)
        {
            if(packetPending){ResetStream();return;}
            ended=true;
        }
    }
    private void Retain(AudioGroup group)
    {
        if(!retained.TryGetValue(group.Stream,out int count))retainedHeaders+=group.Stream.Bytes;
        retained[group.Stream]=count+1;audio.Enqueue(group);audioBytes+=group.Size;
    }
    private void RemoveFirst()
    {
        var group=audio.Dequeue();audioBytes-=group.Size;
        int count=retained[group.Stream]-1;
        if(count==0){retained.Remove(group.Stream);retainedHeaders-=group.Stream.Bytes;}
        else retained[group.Stream]=count;
    }
    private bool Identify(ReadOnlySpan<byte> data)
    {
        if(data.Length>=19&&data.StartsWith("OpusHead"u8)&&data[8] is >0 and <16&&data[9]>0)
        {codec="opus";expectedHeaders=2;return true;}
        if(data.Length>=30&&data[0]==1&&data[1..].StartsWith("vorbis"u8)&&data[11]>0&&BinaryPrimitives.ReadUInt32LittleEndian(data[12..])>0)
        {codec="vorbis";expectedHeaders=3;return true;}
        if(data.Length==51&&data[0]==0x7f&&data[1..].StartsWith("FLAC"u8)&&data[5]==1&&data[9..].StartsWith("fLaC"u8)&&
            (data[13]&127)==0&&data[14]==0&&data[15]==0&&data[16]==34)
        {
            int count=BinaryPrimitives.ReadUInt16BigEndian(data[7..]);
            if(count is <1 or >64)return false;
            codec="flac";expectedHeaders=count+1;return true;
        }
        return false;
    }
    private bool ValidHeader(ReadOnlySpan<byte> data)
    {
        if(codec=="opus")return data.StartsWith("OpusTags"u8)&&data.Length>=16;
        if(codec=="vorbis")return data.Length>=7&&data[0]==(headers.Count==1?3:5)&&data[1..].StartsWith("vorbis"u8);
        if(data.Length<4)return false;
        int size=(data[1]<<16)|(data[2]<<8)|data[3];
        return size==data.Length-4&&(data[0]&127) is >0 and <127&&
            (headers.Count!=1||(data[0]&127)==4)&&((data[0]&128)!=0)==(headers.Count==expectedHeaders-1);
    }
    private bool ValidAudio(ReadOnlySpan<byte> value)=>codec switch
    {
        "opus"=>!value.StartsWith("OpusHead"u8)&&!value.StartsWith("OpusTags"u8),
        "vorbis"=>(value[0]&1)==0,
        "flac"=>value.Length>=6&&value[0]==255&&(value[1]&0xfe)==0xf8,
        _=>false
    };
    internal void Trim(DateTimeOffset now)
    {
        while(audio.TryPeek(out var first)&&(seconds==0||retainedHeaders+audioBytes>BufferLimit||first.Time<now.AddSeconds(-seconds)))
            RemoveFirst();
        if(wish!=null&&wish.Groups.Count>0&&now-wish.Groups[0].Time>TimeSpan.FromMinutes(20))wish.Full=true;
    }

    internal void BeginWish(long sourcePosition,DateTimeOffset now,int preRoll)
    {
        var capture=new Wish(now);
        foreach(var group in audio)
            if(group.EndOffset>sourcePosition||preRoll>0&&group.Time>=now.AddSeconds(-preRoll))capture.Add(group,now);
        wish=capture;
    }
    internal Func<RadioClip> FinishWish(long endOffset,RadioTitleMarker[] markers,string title)
    {
        var saved=wish;wish=null;
        var groups=saved?.Groups.Where(group=>group.EndOffset<=endOffset).ToArray()??[];
        return ()=>Build(groups,markers,title,true);
    }
    internal void CancelWish()=>wish=null;

    internal Func<RadioClip> Capture(RadioTitleMarker[] markers,string title)
    {
        Trim(DateTimeOffset.UtcNow);
        if(!Ready)throw new IOException(I18n.Diagnostic("No full Ogg audio packages and decoder headers in the radio buffer yet.", "b5e366c4b57e"));
        var groups=audio.ToArray();
        return ()=>Build(groups,markers,title,false);
    }

    private static RadioClip Build(AudioGroup[] groups,RadioTitleMarker[] markers,string title,bool preferTitle)
    {
        if(groups.Length==0)throw new IOException(I18n.Diagnostic("No full audio packages for this title have yet been received.", "190d2b36e95e"));
        using var output=new MemoryStream();
        var mapped=new List<(long Original,long Output)>();
        var serials=new HashSet<uint>();
        int start=0;
        while(start<groups.Length)
        {
            int end=start+1;
            while(end<groups.Length&&ReferenceEquals(groups[start].Stream,groups[end].Stream))end++;
            var streamGroups=groups[start..end];
            var stream=groups[start].Stream;uint serial=stream.Serial;
            while(!serials.Add(serial))serial=unchecked(serial+1);
            WriteStream(output,streamGroups,stream,serial,mapped);
            start=end;
        }
        var first=groups[0];var last=groups[^1];
        var titles=new List<RadioTitleMarker>();
        if(markers.LastOrDefault(marker=>marker.AudioBytes<first.Offset) is {} previous)
            titles.Add(previous with{AudioBytes=0});
        foreach(var marker in markers.Where(item=>item.AudioBytes>=first.Offset&&item.AudioBytes<last.EndOffset))
        {
            int group=mapped.FindIndex(item=>item.Original>=marker.AudioBytes);
            long position=mapped[group<0?mapped.Count-1:group].Output;
            if(titles.Count==0||titles[^1].Title!=marker.Title)titles.Add(marker with{AudioBytes=position});
        }
        string name=preferTitle&&title.Length>0?title:titles.LastOrDefault(item=>item.Title!="")?.Title??title;
        return new(output.ToArray(),".ogg",first.Time,last.Time,name,titles.ToArray());
    }
    private static void WriteStream(Stream output,AudioGroup[] groups,StreamDefinition stream,uint serial,List<(long Original,long Output)> mapped)
    {
        var first=groups[0];var last=groups[^1];long origin=first.First?0:first.PreviousGranule;
        if(last.Granule<=origin)throw new IOException(I18n.Diagnostic("In the Ogg buffer, a completed audio time span is missing.", "204546733ee0"));
        var headers=stream.Headers.ToArray();
        if(stream.Codec=="opus"&&!first.First)
        {
            var identification=headers[0].ToArray();
            if(last.Granule-origin<=3840)throw new IOException(I18n.Diagnostic("Still too little Ogg-Opus audio for the decoder lead.", "9798362dd3a6"));
            BinaryPrimitives.WriteUInt16LittleEndian(identification.AsSpan(10),3840);
            headers[0]=identification;
        }
        if(stream.Codec=="flac")
        {
            var identification=headers[0].ToArray();
            var rewrite=new FlacFrameRebaser();
            for(int i=0;i<groups.Length;i++)
            {
                var group=groups[i];long before=rewrite.Samples;
                var packets=group.Packets.Select(packet=>rewrite.Rewrite(packet)).ToArray();
                if(rewrite.Samples-before!=group.Granule-group.PreviousGranule)
                    throw new IOException(I18n.Diagnostic("FLAC audio frames do not match the Ogg sample position.", "664e3f026b00"));
                groups[i]=group with{Packets=packets};
            }
            rewrite.UpdateStreamInfo(identification.AsSpan(17,34));
            var metadata=headers.Skip(1).Where(block=>(block[0]&127) is not (3 or 5)).Select(block=>block.ToArray()).ToArray();
            if(metadata.Length==0)throw new IOException(I18n.Diagnostic("Ogg-FLAC comment header is missing.", "874121b1faa0"));
            for(int i=0;i<metadata.Length;i++)metadata[i][0]=(byte)((metadata[i][0]&127)|(i==metadata.Length-1?128:0));
            BinaryPrimitives.WriteUInt16BigEndian(identification.AsSpan(7),(ushort)metadata.Length);
            headers=[identification,..metadata];
        }
        uint sequence=0;
        for(int i=0;i<headers.Length;i++)WritePackets(output,[headers[i]],0,serial,ref sequence,i==0,false);
        for(int i=0;i<groups.Length;i++)
        {
            var group=groups[i];mapped.Add((group.Offset,output.Position));
            WritePackets(output,group.Packets,group.Granule-origin,serial,ref sequence,false,i==groups.Length-1);
        }
    }
    private static void WritePackets(Stream output,byte[][] packets,long granule,uint serial,ref uint sequence,bool bos,bool eos)
    {
        int laces=packets.Sum(item=>item.Length/255+1),firstPosition=0;
        bool continued=false;
        while(laces>255)
        {
            int fullLaces=Math.Min(255,(packets[0].Length-firstPosition)/255);
            if(fullLaces<=0)throw new IOException(I18n.Diagnostic("Ogg package group exceeds one page.", "709348add264"));
            var table=Enumerable.Repeat((byte)255,fullLaces).ToArray();
            WritePage(output,table,packets[0].AsSpan(firstPosition,fullLaces*255),-1,serial,ref sequence,
                (byte)((continued?1:0)|(bos?2:0)));
            firstPosition+=fullLaces*255;laces-=fullLaces;continued=true;bos=false;
        }
        var finalTable=new byte[laces];using var body=new MemoryStream();int index=0;
        for(int i=0;i<packets.Length;i++)
        {
            var remaining=packets[i].AsSpan(i==0?firstPosition:0);body.Write(remaining);
            int n=remaining.Length;
            while(n>=255){finalTable[index++]=255;n-=255;}
            finalTable[index++]=(byte)n;
        }
        WritePage(output,finalTable,body.GetBuffer().AsSpan(0,(int)body.Length),granule,serial,ref sequence,
            (byte)((continued?1:0)|(bos?2:0)|(eos?4:0)));
    }
    private static void WritePage(Stream output,byte[] table,ReadOnlySpan<byte> body,long granule,uint serial,ref uint sequence,byte flags)
    {
        byte[] result=new byte[27+table.Length+body.Length];"OggS"u8.CopyTo(result);
        result[5]=flags;BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(6),granule);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(14),serial);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(18),sequence++);
        result[26]=(byte)table.Length;table.CopyTo(result,27);body.CopyTo(result.AsSpan(27+table.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(22),OggRadioTitles.Checksum(result));output.Write(result);
    }
}
