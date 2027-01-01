using MultiTunnelDL.Core;
using System.Text;

internal static partial class ReviewChecks
{
    // Uncompressed AVI at 4 fps, generated from synthetic pixels.
    private static void ColourMovie(string file)
    {
        using var writer=new BinaryWriter(File.Create(file));
        void Tag(string value)=>writer.Write(System.Text.Encoding.ASCII.GetBytes(value));
        void Chunk(string kind,Action write)
        {
            Tag(kind);
            long mark=writer.BaseStream.Position;
            writer.Write(0);
            write();
            int length=checked((int)(writer.BaseStream.Position-mark-4));
            if(length%2==1)writer.Write((byte)0);
            long end=writer.BaseStream.Position;
            writer.BaseStream.Position=mark;writer.Write(length);writer.BaseStream.Position=end;
        }
        void Four(params int[] nums){foreach(int n in nums)writer.Write(n);}
        const int w=80,h=48,size=w*h*3,frames=8;
        Chunk("RIFF",()=>{
            Tag("AVI ");
            Chunk("LIST",()=>{
                Tag("hdrl");
                Chunk("avih",()=>Four(250000,4*size,0,16,frames,0,1,size,w,h,0,0,0,0));
                Chunk("LIST",()=>{
                    Tag("strl");
                    Chunk("strh",()=>{
                        Tag("vids");Tag("DIB ");
                        Four(0,0,0,1,4,0,frames,size,-1,0,0,(h<<16)|w);
                    });
                    Chunk("strf",()=>Four(40,w,h,(24<<16)|1,0,size,0,0,0,0));
                });
            });
            Chunk("LIST",()=>{
                Tag("movi");
                for(int n=0;n<frames;n++)Chunk("00db",()=>{
                    var bg=new byte[size];
                    for(int pos=n<4?2:0;pos<size;pos+=3)bg[pos]=255;
                    writer.Write(bg);
                });
            });
            Chunk("idx1",()=>{
                for(int i=0;i<frames;i++){Tag("00db");Four(16,4+(size+8)*i,size);}
            });
        });
    }

    internal static async Task Vision(string folder)
    {
        await Task.Run(()=>
        {
            var source=new byte[48*24*4];
            for(int i=0;i<48*24;i++)
            {
                source[4*i]=(byte)(i%48<24?64:192);
                source[4*i+1]=(byte)(i%48*4);
                source[4*i+2]=144;
                source[4*i+3]=255;
            }
            var sequence=MotionPreview.Compute(null,0,"cpu",default);
            Need(sequence.Frames.Length==8 && sequence.Frames[7].RequestedMs==1750 &&
                sequence.Frames.All(x=>x.Before.Width*2==x.After.Width && x.Before.Height*2==x.After.Height) &&
                !sequence.Frames[0].Before.Bgra.SequenceEqual(sequence.Frames[^1].Before.Bgra),"motion sample");
            try{MotionPreview.Compute(null,0,"cpu",new CancellationToken(true));throw new Exception("motion cancellation");}
            catch(OperationCanceledException){}
            var original=source.ToArray();
            var frame=new VisionFrame(48,24,source);
            var testPattern=new byte[8*8*4];
            for(int y=0;y<8;y++)for(int x=0;x<8;x++){
                int pixel=4*(y*8+x);
                if(y<2 && x<2)continue;
                testPattern[pixel+(x<6?2:0)]=255;
                testPattern[pixel+3]=(byte)(x<6?128:255);
            }
            var parts=new ImageComparison(new VisionFrame(8,8,testPattern)).ReadColours();
            Need(parts.Contains("Top left · transparent") && parts.Contains("Center of the image · Red") &&
                parts.Contains("RGB 255, 0, 0") && parts.Contains("Bottom right · Blue") && parts.Contains("opacity"),"image areas");
            Console.WriteLine("PASS nine image regions, transparency, opacity and colour order");
            var canonical=LocalVisionModel.Onnx(144,96);
            Need(ModelTrust.Verified(canonical,true) && !ModelTrust.Verified(canonical,false),"signature domain");
            canonical[^1]^=1;
            Need(!ModelTrust.Verified(canonical,true) && LocalVisionModel.CheckTraining(),"signature tampering or training");
            Need(SignedPhi3.FirstParagraph("A brief statement.\r\n\r\n**Instruction 2**")=="A brief statement." &&
                SignedPhi3.FirstParagraph("<|system|>")=="","generated document boundary");
            var result=LocalVision.Enhance(frame,"cpu",default);
            Need(result.Backend=="cpu" && result.Frame is {Width:96,Height:48} && original.SequenceEqual(source),"size or mutation");
            byte[] expected=result.Frame.Bgra;
            Need(expected[0]==64 && expected[^4]==192 && expected[12*4+2]==144 && expected[4*25+1]>expected[4*24+1],"learned interpolation");
            var flat=new VisionFrame(1,1,[31,82,77,0]);
            Need(LocalVision.Enhance(flat,"cpu",default).Frame.Bgra.All(b=>b==0),"transparent pixel");
            foreach(var rejected in new[]{new VisionFrame(1,1,[]),new VisionFrame(50000,50000,[]),new VisionFrame(-1,0,[])})
            {
                try {LocalVision.Enhance(rejected,"cpu",default);throw new Exception("dimensions");}catch(FormatException){}
            }
            try{LocalVision.Enhance(frame,"cpu",new CancellationToken(true));throw new Exception("cancellation");}
            catch(OperationCanceledException){}
            try
            {
                var ml=LocalVision.Enhance(frame,"winml",default);
                int error=expected.Zip(ml.Frame.Bgra,(a,b)=>Math.Abs(a-b)).Max();
                Need(error<=1 && ml.Backend=="winml" && ml.Adapter=="cpu","WinML parity "+error);
                Console.WriteLine("Windows ML CPU and embedded model, maximum byte delta "+error);
            }
            catch(NotSupportedException error){Console.WriteLine("WinML unavailable: "+error.Message);}
            foreach(string device in new[]{"winml","directx"}){
                var comparison=LocalCompute.Compare(new(device),default).GetAwaiter().GetResult();
                Need(comparison.Status is "measured" or "unavailable","bad comparison "+device);
                if(comparison.Status=="measured"){
                    Need(comparison.Width==288 && comparison.Height==192 && comparison.MaxChannelDelta is >=0 and <=2 &&
                        comparison.ChangedPixels is >=0 and <=55296,"parity "+device);
                    Need(device=="winml"?comparison.Adapter=="cpu":comparison.Adapter is "hardware" or "software" or "remote" or "unknown","bad adapter");
                }else Need(comparison.Adapter=="unknown" && comparison.ModelMs==null,"unavailable adapter");
                Console.WriteLine($"Compare {device} status={comparison.Status} adapter={comparison.Adapter} changed={comparison.ChangedPixels} maxDelta={comparison.MaxChannelDelta}");
            }
            try{
                var languages=LocalVision.InstalledLanguages();
                Console.WriteLine("Local OCR language count: "+languages.Length);
                Need(languages.Length==languages.Distinct().Count() && languages.All(x=>x.Length>0),"OCR languages");
            }catch(NotSupportedException){Console.WriteLine("No native language listing");}
            try{LocalVision.Recognize(frame,"en-US"+(char)0+"unexpected");throw new Exception("invalid language");}catch(FormatException){}
            try{Console.WriteLine("Windows OCR: "+LocalVision.Recognize(frame).Length+" output characters, synthetic pixels");}
            catch(NotSupportedException error){Console.WriteLine("OCR unavailable: "+error.Message);}
            var tile=Enumerable.Repeat((byte)255,5*5*4).ToArray();
            for(int y=1;y<=3;y++)
                for(int x=1;x<=3;x++)if(x!=2 || y!=2)tile[(y*5+x)*4]=0;
            var pattern=new VisionFrame(5,5,tile);
            var corner=PictureArea.Apply(pattern,new(4,4,1,1),"crop",0,default);
            Need(corner.Width==1 && corner.Height==1 && corner.Bgra.All(v=>v==255),"last pixel cropped");
            var isolated=PictureArea.Apply(pattern,new(0,0,5,5),"isolate",0,default);
            Need(isolated.Bgra[12*4+3]==255 && isolated.Bgra.Sum(x=>(int)x)==1020,"isolated center, outside untouched");
            var covered=PictureArea.Apply(pattern,new(1,1,3,3),"cover",0,default);
            Need(covered.Bgra.AsSpan(4*12,4).SequenceEqual(new byte[]{0,0,0,255}) && covered.Bgra[0]==255 && tile[48]==255,"black overwrite");
            foreach(var b in new[]{new PixelBox(-1,1,2,2),new(2,2,4,4),new(0,1,int.MaxValue,3),new(2,1,0,1)}){
                try{PictureArea.Apply(pattern,b,"crop",0,default);throw new Exception("invalid box");}catch(FormatException){}
            }
            try{PictureArea.Apply(pattern,new(0,0,5,5),"isolate",0,new CancellationToken(true));throw new Exception("area ignored cancellation");}
            catch(OperationCanceledException){}
            Console.WriteLine("PASS connected region, one-pixel crop, opaque mask, invalid bounds and cancellation");
            var cut=LocalForeground.Separate(new VisionFrame(5,5,tile),20,default);
            Need(cut.Bgra.Take(20).All(b=>b==0) && cut.Bgra[4*12+3]==255 && tile[3]==255,"preserve enclosed background and original");
            try{LocalForeground.Separate(new(5,5,Enumerable.Repeat((byte)255,100).ToArray()),20,default);throw new Exception("empty foreground");}
            catch(FormatException){}
            var blue=new VisionFrame(1,1,[255,0,0,255]);
            var matches=ImageComparison.Rank(blue,["hidden/other","invalid","hidden/same"],s=>s switch{
                "invalid"=>throw new FormatException(),
                "hidden/same"=>new VisionFrame(2,1,[255,0,0,255,255,0,0,255]),
                _=>new VisionFrame(1,1,[0,0,255,255])
            },default);
            Need(matches is [{Name:"same",Score:100},{Name:"other",Score:<40},{Name:"invalid",Score:null}] &&
                matches[0].Detail.Contains("Blue"),"selection ranking, path protection, error isolation");
            try{ImageComparison.Rank(blue,Enumerable.Repeat("x",33).ToList(),_=>blue,default);throw new Exception("limit");}
            catch(FormatException){}
            string movie=Path.Combine(folder,"two-colours.avi");
            ColourMovie(movie);
            try{
                var a=LocalVision.ReadStill(movie,250);
                var b=LocalVision.ReadStill(movie,1500);
                int Channel(VisionFrame image,int c)=>image.Bgra[(image.Width*image.Height/2+image.Width/2)*4+c];
                Need(Channel(a,2)>210 && Channel(a,0)<50 && Channel(b,0)>210 && Channel(b,2)<50,"frame time or colour");
                var enlarged=LocalVision.Enhance(b,"cpu",default).Frame;
                Need(enlarged.Width==b.Width*2 && Channel(enlarged,0)>210,"upscaled video still");
                var clip=MotionPreview.Compute(movie,0,"cpu",default);
                Need(clip.Frames.Length==8 && clip.Frames[1].Before.Bgra.SequenceEqual(a.Bgra) && clip.Frames[6].Before.Bgra.SequenceEqual(b.Bgra),"motion AVI timing");
                Console.WriteLine("PASS 8 paired video frames at 250 ms, exact frame match at 250 and 1500 ms");
                Console.WriteLine($"AVI red 250 ms, blue 1500 ms, {b.Width} x {b.Height}, 2x still.");
            }catch(NotSupportedException ex){Console.WriteLine("Video still unavailable: "+ex.Message);}
            Console.WriteLine("Verified learned 2x filter, original preserved, alpha, validation and cancellation.");
        });
    }

    internal static async Task WaveReader(string folder)
    {
        var file=Path.Combine(folder,"Preview.wav");
        byte[] Wave(int bits=16, int channels=1, int tag=1, int hz=1000, bool extended=false)
        {
            using var data=new MemoryStream();
            using var w=new BinaryWriter(data);
            int step=bits/8,align=channels*step;
            w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
            w.Write("JUNK"u8); w.Write(1); w.Write((ushort)42);
            w.Write("fmt "u8); w.Write(extended?40:16);
            w.Write((ushort)(extended?65534:tag));w.Write((ushort)channels);w.Write(hz);w.Write(align*hz);
            w.Write((ushort)align);w.Write((ushort)bits);
            if (extended)
            {
                w.Write((ushort)22); w.Write((ushort)bits); w.Write(0);
                w.Write(new Guid($"{tag:x8}-0000-0010-8000-00aa00389b71").ToByteArray());
            }
            w.Write("data"u8); w.Write(201*align);
            for(int i=0;i<201;i++)
                for(int channel=0;channel<channels;channel++)
                {
                    bool tone=i>=100 && i<200 && channel==channels-1;
                    if(tag==3 && bits==64) w.Write(tone?0.5:double.NaN);
                    else if(tag==3 && bits==32) w.Write(tone?-0.5f:float.PositiveInfinity);
                    else if(bits==8) w.Write((byte)(tone?64:128));
                    else for(int j=0;j<step;j++) w.Write((byte)(tone && j==step-1 ? 192 : 0));
                }
            if((align&1)!=0)w.Write((byte)0);
            w.Write("LIST"u8);w.Write(0);
            int length=(int)data.Length;
            data.Position=4;w.Write(length-8);
            return data.ToArray();
        }

        File.WriteAllBytes(file,Wave());
        await using var engine=Start(Job("wave",file));
        float[] peaks=new float[25];
        foreach(var (bits,channels,format,ext) in new[]{(8,1,1,false),(16,2,1,false),(24,1,1,false),
            (32,2,1,true),(32,1,3,false),(64,2,3,true)})
        {
            File.WriteAllBytes(file,Wave(bits,channels,format,extended:ext));
            using var reader=engine.OpenWavePreview("wave");
            Need(reader.Format==new WaveFormat(channels,1000,bits,format==3,201,201),"format");
            reader.ReadPeaks(100,peaks);
            Need(peaks.All(v=>v==0.5f),"channel peak "+bits);
            reader.ReadPeaks(0,peaks);
            Need(peaks.All(v=>v==0),"silence after seek back");
            reader.ReadPeaks(201,peaks);
            Need(peaks.All(v=>v==0),"end");
            try{reader.ReadPeaks(-1,peaks);throw new Exception("negative");}
            catch(ArgumentOutOfRangeException){}
        }
        void Reject(byte[] b)
        {
            File.WriteAllBytes(file,b);
            try {using var reader=engine.OpenWavePreview("wave");throw new Exception("invalid wav");}
            catch(FormatException) {}
        }
        var valid=Wave();
        foreach(var n in new[]{0,5,12,14,25,54,valid.Length-1})Reject(valid[..n]);
        foreach(var offset in new[]{0,4,8,16,22,26,30,32,34,38,42,44,46,50})
        {
            var bytes=valid.ToArray();
            bytes[offset]^=0xff;
            Reject(bytes);
        }
        Reject(Wave(tag:6));
        Reject(Wave(hz:0));
        File.WriteAllBytes(file,Wave(hz:44100));
        using(var shortFile=engine.OpenWavePreview("wave"))
            Need(shortFile.Format.DurationMs==5,"round up partial frame");
        Console.WriteLine("Verified PCM 8/16/24/32, float 32/64, extensible, padding, stereo, seek, truncated chunks and invalid formats.");
    }

    internal static async Task TextTracks(string folder)
    {
        DownloadItem FileJob(string id,string name,string body)
        {
            string path=Path.Combine(folder,name);
            File.WriteAllText(path,body);
            return Job(id,path);
        }
        const string srt="1\r\n00:00:01,050 --> 00:00:03,500\r\nMünchen\r\nZwei\r\n\r\n2\r\n00:00:02,500 --> 00:00:04,000\r\nEnde";
        const string lrc="[ar:Band]\n[al:Blue]\n[ti:North]\n[version:live]\n[length:03:00]\n[offset:+250]\n[00:02.00][00:06.00]A\n[00:04.10]B";
        var movie=FileJob("film","City.2025.S02E04.1080p.mp4","vid");
        var sub=FileJob("sub","City.2025.S02E04.de.sdh.srt",srt);
        sub.ContentTags=["providerhash=abc123"];
        var song=FileJob("audio","Band - North.mp3","sig");
        song.SearchDetails=new(){Artist="Band",Album="Blue"};
        song.ContentTags=["version=live","seconds=182"];
        var lyric=FileJob("song","North.lrc",lrc);
        await using var engine=Start(movie,sub,song,lyric,
            FileJob("wrong","City.2025.S02E05.de.sdh.srt",srt),
            FileJob("lang","City.2025.S02E04.en.sdh.srt",srt),
            FileJob("year","City.2024.S02E04.de.sdh.srt",srt),
            FileJob("regular","City.2025.S02E04.de.srt",srt),
            FileJob("band","wrong.lrc",lrc.Replace("Band","Other")),
            FileJob("long","long.lrc",lrc.Replace("03:00","03:05")),
            FileJob("studio","studio.lrc",lrc.Replace("live","studio")),
            FileJob("other","else.lrc",lrc.Replace("Blue","Red")),
            FileJob("bad","bad.srt","00:01,123 --> 00:00,001\nbad"));
        var subs=engine.FindMediaTracks("film",new("de",true));
        Need(subs.Matches is [{Id:"sub"}] && subs.Unreadable==1,"episode year hearing and language");
        Need(engine.FindMediaTracks("film",new(ProviderHash:"abc123")).Matches is [{Id:"sub"}],"provider id");
        Need(engine.FindMediaTracks("audio",new()).Matches is [{Id:"song"}],"song identity");
        Need(engine.MediaQueue().Length==2,"playable tracks");
        engine.UpdateMediaSidecar("film",new("subtitle",SourceId:"sub"));
        engine.UpdateMediaSidecar("audio",new("lyrics",SourceId:"song"));
        Need(engine.MediaAt(new("film","subtitle",1049)).Text=="" &&
            engine.MediaAt(new("film","subtitle",2500)).Text.ReplaceLineEndings("\n")=="München\nZwei\nEnde" &&
            engine.MediaAt(new("film","subtitle",3500)).Text=="Ende" &&
            engine.MediaAt(new("film","subtitle",4000)).Text=="","inclusive start exclusive end");
        var timed=MediaTimeline.Load(lyric.File);
        Need(timed.At(1749)=="" && timed.At(1750)=="A" && timed.At(1850,101)=="" &&
            timed.At(3850)=="B" && timed.At(5750)=="A" && timed.At(3700,-150)=="B","LRC offsets");
        var vtt=Path.Combine(folder,"text.vtt");
        File.WriteAllBytes(vtt,Encoding.Latin1.GetBytes("WEBVTT\n\nNOTE intro\nignored\n\n00:01.500 --> 00:02.000 align:start\nGrün"));
        Need(MediaTimeline.Load(vtt,"latin1").At(1500)=="Grün","VTT Latin1");
        var overlapping=MediaTimeline.Parse("00:01.500 --> 00:04.000\nDie Reise\nbeginnt\n\n00:02.000 --> 00:03.000\nZweite Reise",".srt");
        var combined=MediaTranscript.Find(overlapping,MediaTimeline.Load(vtt,"latin1"),-400,"",false,default);
        Need(combined is [{Track:1,StartMs:1100,EndMs:3600},{Track:2,StartMs:1100},{Track:1,StartMs:1600}],"overlap and tie");
        Need(MediaTranscript.Find(overlapping,null,0,"Wann beginnt die Reise?",true,default) is [{Cue:1}],"multiline question");
        Need(MediaTranscript.Find(null,overlapping,0,"Reise",false,default).Length==2,"second track only");
        var group=string.Join("\n",Enumerable.Repeat("[00:00.00]Reise",108));
        Need(MediaTranscript.Lookup(new("lrc",group,"Reise"),default) is {Truncated:true,Total:108,Hits.Length:100},"timestamp cap");
        Console.WriteLine("PASS transcript overlap, delay, question, second language, cue cap");
        Need(Engine.MediaSearchUrl("https://example.invalid/q?t={title}&e={episode}&s={season}",subs.Subject,new(Title:"A&B"))==
            "https://example.invalid/q?t=A%26B&e=4&s=2","escaped search fields");
        Console.WriteLine("Verified episode, year, SDH, language, provider ID, artist, album, duration, version, SRT overlap, VTT charset and LRC offsets.");
    }

    private static void MediaBitBoundaries()
    {
        // Check every transition of the FLAC frame/sample number encoding.
        ulong[] limits=[0x7f,0x7ff,0xffff,0x1fffff,0x3ffffff,0x7fffffff,0xfffffffff];
        for(int i=0;i<limits.Length;i++)
        {
            foreach(ulong number in new[]{i==0?0UL:limits[i-1]+1,limits[i]})
            {
                var encoded=FlacFrameRebaser.EncodeNumber(number,true);
                byte[] frame=[0xff,0xf9,0x10,0x00,..encoded,0];
                frame[^1]=FlacFrameRebaser.Crc8(frame.AsSpan(0,frame.Length-1));
                Need(encoded.Length==i+1&&FlacFrameRebaser.TryHeader(frame,out var header)&&header.Number==number,
                    "flac-number-boundary");
            }
        }

        // PCR bases span 33 bits. Check the low bit and a wrap at 2^33.
        foreach(long start in new[]{0L,(1L<<33)-901})
        {
            var sample=new byte[188*4];
            for(int index=0;index<4;index++)
            {
                long clock=(start+index*901)&((1L<<33)-1);
                var packet=sample.AsSpan(index*188,188);
                packet[0]=0x47;packet[2]=42;packet[3]=0x20;packet[4]=183;packet[5]=0x10;
                packet[6]=(byte)(clock>>25);packet[7]=(byte)(clock>>17);
                packet[8]=(byte)(clock>>9);packet[9]=(byte)(clock>>1);
                packet[10]=(byte)(((clock&1)<<7)|0x7eL);
            }
            Need(TransportStreamSignal.Inspect(sample).Rate==188L*8*90000/901,"mpeg-ts-pcr-boundary");
        }
    }

    internal static async Task MediaExport(string folder)
    {
        MediaBitBoundaries();
        string destination=Directory.CreateDirectory(Path.Combine(folder,"apple-fixture")).FullName;
        string[] names=["t.mp3","t.m4b","t.epub","t.pdf","t.mp4","t.S01E02.mp4","t.exe"];
        string[] types=["music","audiobook","book","book","movie","episode"];
        var jobs=names.Select(name=>{
            string source=Path.Combine(folder,name);
            File.WriteAllText(source,"only-"+name);
            return Job(name,source);
        }).ToArray();
        await using var engine=Start(jobs);
        for(int i=0;i<types.Length;i++)
        {
            var result=await engine.ExportMedia(names[i],new(destination,true));
            var target=Path.Combine(destination,names[i]);
            Need(result.Type==types[i] && result.Status=="exported" && File.ReadAllText(target)=="only-"+names[i],"type "+i);
            File.WriteAllText(target,"keep");
            try { await engine.ExportMedia(names[i],new(destination,true)); throw new Exception("replaced"); }
            catch(IOException) {}
            Need(File.ReadAllText(target)=="keep","never overwrite");
        }
        try { await engine.ExportMedia("t.exe",new(destination,true)); throw new Exception("unexpected type"); }
        catch(FormatException) {}
        try { await engine.ExportMedia("t.mp3",new(destination,false)); throw new Exception("unexpected confirmation"); }
        catch(FormatException) {}
        File.Delete(Path.Combine(destination,names[0]));
        try { await engine.ExportMedia(names[0],new(destination,true),new CancellationToken(true)); throw new Exception("cancel"); }
        catch(OperationCanceledException) {}
        Need(!File.Exists(Path.Combine(destination,names[0])) && !Directory.EnumerateFiles(destination,".mtdl-*.partial").Any(),"partial cleanup");
        Console.WriteLine("Verified 6 exports, collision, explicit consent, cancellation, type restriction. No Apple app required.");
    }
}
