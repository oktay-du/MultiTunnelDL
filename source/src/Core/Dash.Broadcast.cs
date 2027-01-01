using System.Xml;
using System.Xml.Linq;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class DashPeriodChangedException() : IOException(I18n.Diagnostic("The DASH program section has changed.", "41b279483335"));

internal static partial class Dash
{
    private sealed record BroadcastWindow(Presentation Plan,bool Live,string Period,TimeSpan Refresh,long? AvailableUntil=null,
        DateTimeOffset? AvailabilityStart=null,TimeSpan? PeriodStart=null,TimeSpan? BufferDepth=null,TimeSpan? PeriodLength=null);
    private sealed record TimedSegment(Segment Segment,long Start,long End);
    private static readonly long AlignmentTolerance=TimeSpan.FromMilliseconds(80).Ticks;

    private static async Task<BroadcastWindow> BroadcastManifest(HttpClient client,Uri origin,int height,string? language,
        CancellationToken token,string[]? preferredLanguages=null,string? audioSelection=null,bool requireAudioDescription=false,
        bool preferAudioDescription=false,bool preferEnhancedSpeech=false,string? retainPeriod=null,bool allowReceiverMix=true)
    {
        var (address,manifest)=await ReadManifest(client,origin,null,token).ConfigureAwait(false);
        using var data=new MemoryStream(manifest,false);
        using var reader=XmlReader.Create(data,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=MaximumManifestBytes});
        var root=XDocument.Load(reader).Root;
        if(root?.Name!=Mpd+"MPD")throw new FormatException(I18n.Diagnostic("Invalid DASH manifest.", "020cf63cb6d3"));
        if((string?)root.Attribute("type")!="dynamic")
            return new(Parse(address,manifest,height,language:language??(audioSelection==null?PreferredRelayLanguage(root):null),
                audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,
                preferEnhancedSpeech:preferEnhancedSpeech,allowReceiverMix:allowReceiverMix),false,"",TimeSpan.Zero);
        if(root.Descendants(Mpd+"ContentProtection").Any() || root.DescendantsAndSelf().Attributes(XLink+"href").Any())
            throw new FormatException(I18n.Diagnostic("This DASH livestream requires unsupported protected or external media.", "e405f19284be"));
        var periods=root.Elements(Mpd+"Period").Take(MaximumPeriods+1).ToArray();
        if(periods.Length is <1 or >MaximumPeriods)throw new FormatException(I18n.Diagnostic("Invalid DASH Live time window.", "3283f9f5100a"));
        var periodStarts=new TimeSpan[periods.Length];
        for(int index=0;index<periods.Length;index++)
        {
            var explicitStart=ReadDuration(periods[index],"start");
            if(explicitStart.HasValue)periodStarts[index]=explicitStart.Value;
            else if(index==0)periodStarts[index]=TimeSpan.Zero;
            else if(ReadDuration(periods[index-1],"duration") is {} previousLength)
                periodStarts[index]=periodStarts[index-1]+previousLength;
            else throw new FormatException(I18n.Diagnostic("For the DASH live periods, there are no clear start times.", "abd452d3acec"));
            if(index>0 && periodStarts[index]<=periodStarts[index-1])
                throw new FormatException(I18n.Diagnostic("DASH live periods have overlapping start times.", "cc95cba02e02"));
        }
        TimeSpan? elapsed=null;
        DateTimeOffset? availabilityStart=null;
        if(DateTimeOffset.TryParse((string?)root.Attribute("availabilityStartTime"),
            System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out var available))
        {
            availabilityStart=available;
            var now=DateTimeOffset.UtcNow;
            if(DateTimeOffset.TryParse((string?)root.Attribute("publishTime"),System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,out var published) && published<now)now=published;
            elapsed=now-available;
            if(elapsed<=TimeSpan.Zero)throw new IOException(I18n.Diagnostic("The DASH live window has not yet begun.", "74707651d8ee"));
        }
        int retained=retainPeriod==null?-1:Array.FindIndex(periods,candidate=>Identity(candidate)==retainPeriod);
        int chosenPeriod=retained>=0?retained:elapsed is {} age?Array.FindLastIndex(periodStarts,start=>start<=age):periods.Length-1;
        var period=chosenPeriod<0?null:periods[chosenPeriod];
        if(period==null)throw new IOException(I18n.Diagnostic("The DASH live window does not yet contain an active media section.", "0230fe482d50"));
        string identity=Identity(period);
        var periodStart=periodStarts[chosenPeriod];
        int periodIndex=chosenPeriod;
        var periodLength=ReadDuration(period,"duration");
        if(periodIndex+1<periods.Length)
        {
            var length=periodStarts[periodIndex+1]-periodStart;
            if(periodLength>length)throw new FormatException(I18n.Diagnostic("The DASH live periods overlap.", "be861b302a01"));
            periodLength??=length;
        }
        if(periodLength<=TimeSpan.Zero)throw new FormatException(I18n.Diagnostic("Invalid DASH period duration.", "a150619b971a"));
        var duration=periodLength;
        TimeSpan? from=null;
        long? until=null;
        if(elapsed is {} availableAge)
        {
            var position=availableAge-periodStart;
            if(position<=TimeSpan.Zero)throw new IOException(I18n.Diagnostic("The current DASH section has not yet begun.", "6157e8815931"));
            duration=duration is {} fixedDuration && fixedDuration<position?fixedDuration:position;
            var depth=ReadDuration(root,"timeShiftBufferDepth")??TimeSpan.FromMinutes(2);
            var span=depth<TimeSpan.FromMinutes(2)?depth:TimeSpan.FromMinutes(2);
            from=duration>span?duration-span:TimeSpan.Zero;
            until=duration.Value.Ticks;
        }
        var plan=ParsePeriod(address,root,period,height,null,Language(language??(audioSelection==null?PreferredRelayLanguage(period):null)),
            null,duration,from,AudioSelection(audioSelection),requireAudioDescription,preferAudioDescription,preferEnhancedSpeech,true,allowReceiverMix);
        foreach(var track in new[]{plan.Video,plan.Audio,plan.DescriptionMix}.OfType<Track>())_=Timed(track);
        var update=string.Equals((string?)root.Attribute("minimumUpdatePeriod"),"PT0S",StringComparison.Ordinal)?
            TimeSpan.Zero:ReadDuration(root,"minimumUpdatePeriod")??TimeSpan.FromSeconds(3);
        double seconds=Math.Clamp(update.TotalSeconds,1,15);
        return new(plan,true,identity,TimeSpan.FromSeconds(seconds),until,availabilityStart,periodStart,
            ReadDuration(root,"timeShiftBufferDepth"),periodLength);

        string Identity(XElement item)=>((string?)item.Attribute("id")??"")+"|"+
            periodStarts[Array.IndexOf(periods,item)].Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);

        string? PreferredRelayLanguage(XElement scope)
        {
            if(preferredLanguages is not {Length:>0})return null;
            var available=scope.Descendants(Mpd+"AdaptationSet").SelectMany(set=>set.Elements(Mpd+"Representation").Select(rep=>
                (Mime:Inherit([set,rep],"mimeType"),Code:LanguageTag(Inherit([set,rep],"lang")))))
                .Where(item=>item.Mime=="audio/mp4" && item.Code!=null).Select(item=>item.Code!).ToArray();
            foreach(string preferred in preferredLanguages)
            {
                var match=available.FirstOrDefault(code=>TvLibrary.Code(code)==TvLibrary.Code(preferred));
                if(match!=null)return match;
            }
            return null;
        }
    }

    private static TimedSegment[] Timed(Track track,long periodShift=0)
    {
        if(track.Segments.Length<2 || track.Segments[0].StartUnits!=null)
            throw new FormatException(I18n.Diagnostic("For DASH-Live, a time-described MP4 segment list is required.", "710eab707b30"));
        return track.Segments.Skip(1).Select(segment=>
        {
            if(segment.StartUnits is not long start || segment.DurationUnits<=0 || segment.TimeScale<=0)
                throw new FormatException(I18n.Diagnostic("For DASH-Live, an explicit segment timeline is required.", "56c84a1ed342"));
            long ticks=checked(periodShift+(long)(((decimal)start-segment.PresentationOffset)*TimeSpan.TicksPerSecond/segment.TimeScale));
            long duration=checked((long)((decimal)segment.DurationUnits*TimeSpan.TicksPerSecond/segment.TimeScale));
            if(duration<=0)throw new FormatException(I18n.Diagnostic("Invalid DASH segment duration.", "4992fd9d0014"));
            return new TimedSegment(segment,ticks,checked(ticks+duration));
        }).ToArray();
    }

    internal static async Task<TvSignal> InspectBroadcast(HttpClient client,Uri origin,int height,CancellationToken token,string? ffmpeg=null)
    {
        var window=await BroadcastManifest(client,origin,height,null,token,allowReceiverMix:MixHelperReady(ffmpeg)).ConfigureAwait(false);
        var plan=window.Plan;
        return new(plan.Video?.Info.Height??0,(plan.Video?.Info.Bandwidth??0)+(plan.Audio?.Info.Bandwidth??0)+(plan.DescriptionMix?.Info.Bandwidth??0),
            plan.Languages.Where(x=>x.Kind=="audio").Select(x=>x.Language).Distinct().ToArray(),DateTimeOffset.UtcNow,
            AudioOptions:plan.AudioTracks.Select(option=>new TvAudioOption(option.Name,option.Id,option.Language,option.Default,
                option.Available,option.AudioDescription,option.EnhancedSpeech,ReceiverMixed:option.ReceiverMixed)).ToArray());
    }

    internal static async Task PlayBroadcast(HttpClient client,Uri origin,int height,string? language,BroadcastSink sink,
        CancellationToken token,string? audioSelection=null,bool requireAudioDescription=false,bool preferAudioDescription=false,
        bool preferEnhancedSpeech=false,bool? subtitles=null,string? subtitleLanguage=null,string[]? preferredSubtitles=null,
        bool preferHearingImpaired=false,string ffmpeg="")
    {
        var first=await BroadcastManifest(client,origin,height,language,token,audioSelection:audioSelection,
            requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech,allowReceiverMix:MixHelperReady(ffmpeg)).ConfigureAwait(false);
        bool separate=first.Plan.Video!=null && first.Plan.Audio!=null;
        var tracks=first.Plan.CaptionTracks;
        var clock=new CaptionWindow();
        var feed=sink.Captions;
        feed.Configure(tracks.Select(item=>item.View).ToArray(),subtitles==false?0:
            CaptionSelection(tracks,preferredSubtitles,subtitleLanguage,subtitles==true,preferHearingImpaired,false));
        using var captionStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var captionWork=tracks.Length==0?Task.CompletedTask:CaptureDashCaptions(client,tracks,feed,clock,null,captionStop.Token);
        sink.Ready(separate);
        try
        {
            if(first.Plan.DescriptionMix!=null)
                await TransferReceiverMix(client,origin,height,language,first,sink.Video,separate?sink.Audio:null,null,null,
                    ffmpeg,token,token,audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,
                    preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech,mediaWindow:clock.Update).ConfigureAwait(false);
            else
                await TransferBroadcast(client,origin,height,language,first,sink.Video,separate?sink.Audio:null,null,null,token,
                    audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,
                    preferEnhancedSpeech:preferEnhancedSpeech,mediaWindow:clock.Update).ConfigureAwait(false);
        }
        finally
        {
            await captionStop.CancelAsync().ConfigureAwait(false);
            await captionWork.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    internal static async Task<string> RecordBroadcast(HttpClient client,Uri origin,int height,string? language,string staging,
        string ffmpeg,DateTimeOffset end,DownloadPacer pacer,Action<long,long?> progress,CancellationToken token,
        string? audioSelection=null,bool requireAudioDescription=false,Action<DashTrackInfo?>? selectedAudio=null,
        bool captureSubtitles=false,string? subtitleLanguage=null,string[]? preferredSubtitles=null,bool requireHearingImpaired=false,
        Action<long>? captionOutputCheck=null,Action<DashMediaInfo>? completed=null,DateTimeOffset? recordingStart=null,
        Action<DateTimeOffset,DateTimeOffset>? programmeTime=null)
    {
        var first=await BroadcastManifest(client,origin,height,language,token,audioSelection:audioSelection,
            requireAudioDescription:requireAudioDescription,allowReceiverMix:MixHelperReady(ffmpeg)).ConfigureAwait(false);
        selectedAudio?.Invoke(first.Plan.Audio?.Info);
        if(!first.Live)throw new FormatException(I18n.Diagnostic("A live manifesto is required for a limited-time DASH recording.", "43aedb47649c"));
        TimeSpan duration=end-DateTimeOffset.UtcNow;
        if(duration<=TimeSpan.Zero || duration>TimeSpan.FromDays(1))throw new FormatException(I18n.Diagnostic("Invalid DASH recording time.", "1a9ca9a9a620"));
        using var window=CancellationTokenSource.CreateLinkedTokenSource(token);
        // A segment can become available after the programme ends. The
        // presentation-time boundary still limits what is retained.
        window.CancelAfter(duration+(first.AvailabilityStart.HasValue?TimeSpan.FromSeconds(30):TimeSpan.Zero));
        var tracks=first.Plan.CaptionTracks;
        var clock=new CaptionWindow();
        var feed=new BroadcastCaptions(recording:true);
        int selection=captureSubtitles?CaptionSelection(tracks,preferredSubtitles,subtitleLanguage,true,requireHearingImpaired,
            requireHearingImpaired):0;
        feed.Configure(tracks.Select(item=>item.View).ToArray(),selection);
        using var captionStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var captionWork=selection==0?Task.CompletedTask:CaptureDashCaptions(client,tracks,feed,clock,pacer,captionStop.Token);
        DateTimeOffset? capturedFrom=null,capturedUntil=null;
        void MediaWindow(BroadcastWindow manifest,long start,long finish,bool verified,long shift)
        {
            clock.Update(manifest,start,finish,verified,shift);
            if(!verified || finish<=start || manifest.AvailabilityStart is not {} availability || manifest.PeriodStart is not {} period)return;
            var baseTime=availability+period-TimeSpan.FromTicks(shift);
            capturedFrom=baseTime+TimeSpan.FromTicks(start);
            capturedUntil=baseTime+TimeSpan.FromTicks(finish);
            programmeTime?.Invoke(capturedFrom.Value,capturedUntil.Value);
        }
        async Task Capture(Stream main,Stream? sound)
        {
            int primarySegments=0,secondarySegments=0;
            try
            {
                void Accepted(bool secondary){if(secondary)Interlocked.Increment(ref secondarySegments);else Interlocked.Increment(ref primarySegments);}
                if(first.Plan.DescriptionMix!=null)
                    await TransferReceiverMix(client,origin,height,language,first,main,sound,pacer,n=>progress(n,null),ffmpeg,window.Token,token,
                        Accepted,audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,mediaWindow:MediaWindow,
                        recordingStart:recordingStart,recordingEnd:end).ConfigureAwait(false);
                else
                    await TransferBroadcast(client,origin,height,language,first,main,sound,pacer,n=>progress(n,null),window.Token,
                        Accepted,audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,mediaWindow:MediaWindow,
                        recordingStart:recordingStart,recordingEnd:end).ConfigureAwait(false);
                if(first.AvailabilityStart==null)
                    throw new IOException(I18n.Diagnostic("The DASH Live Manifesto was terminated prematurely.", "936037520e67"));
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && window.IsCancellationRequested){}
            if(primarySegments==0 || sound!=null && secondarySegments==0)
                throw new IOException(I18n.Diagnostic("DASH recording does not contain complete media traces.", "d42d98c79fbe"));
        }
        string result;
        try
        {
            if(first.Plan.Video!=null && first.Plan.Audio!=null)
            {
                string executable=MediaMuxer.LocalExecutable(ffmpeg);
                if(executable.Length==0)throw new FormatException(I18n.Diagnostic("For separate sound DASH recording, select FFmpeg first.", "e74af82ea013"));
                result=await MediaMuxer.SaveRecordingTracks(executable,staging,async (video,audio,ct)=>
                {
                    await using var main=new FileStream(video,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,true);
                    await using var sound=new FileStream(audio,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,true);
                    await Capture(main,sound).ConfigureAwait(false);
                    return "DASH-Aufnahme.mkv";
                },token,true,audioMetadata:MediaMuxer.ForAudio(first.Plan.Audio?.Info)).ConfigureAwait(false);
            }
            else
            {
                await using(var main=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,true))
                    await Capture(main,null).ConfigureAwait(false);
                result=first.Plan.Video==null?"DASH image.m4a":"DASH-Aufnahme.mp4";
            }
            if(selection!=0)await Task.Delay(TimeSpan.FromMilliseconds(500),token).ConfigureAwait(false);
        }
        finally
        {
            await captionStop.CancelAsync().ConfigureAwait(false);
            await captionWork.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        var info=Describe(first.Plan,origin,ffmpeg,null) with{CapturedFrom=capturedFrom,CapturedUntil=capturedUntil,
            CaptureClock=capturedFrom.HasValue?"programme-date-time":"elapsed"};
        if(captureSubtitles)
        {
            var status=feed.Status;
            var chosen=status.Tracks.FirstOrDefault(item=>item.Id==status.Selected);
            var extent=clock.Current;
            string note=selection==0?(tracks.Length==0?"unavailable":requireHearingImpaired?"accessibility-unavailable":"language-unavailable"):status.State;
            DashTrackInfo? subtitle=null;
            if(chosen!=null && extent.End>extent.Start)
            {
                try
                {
                    long endMs=(extent.End-extent.Start)/TimeSpan.TicksPerMillisecond;
                    string? text=feed.RecordingText(endMs);
                    var images=feed.RecordingImages(endMs);
                    byte[]? pgs=images.Length==0?null:CaptionPgs.Write(images,token);
                    if(text!=null||pgs!=null)
                    {
                        await MediaMuxer.AddLiveCaptions(ffmpeg,staging,text,pgs,chosen,captionOutputCheck,token).ConfigureAwait(false);
                        result=Path.ChangeExtension(result,".mkv");
                        note=status.Gaps>0 || status.State!="ready"?"embedded-partial":"embedded";
                        subtitle=tracks.First(item=>item.View.Id==selection).Track.Info;
                    }
                    else if(note=="ready")note="empty";
                }
                catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or
                    System.Text.Json.JsonException or InvalidOperationException){note="mux-unavailable";}
            }
            info=info with{Subtitle=subtitle,LiveSubtitleStatus=note,LiveSubtitleGaps=status.Gaps,SubtitleSegments=status.Segments};
        }
        completed?.Invoke(info with{OutputName=result});
        return result;
    }

    private static async Task TransferBroadcast(HttpClient client,Uri origin,int height,string? language,BroadcastWindow first,
        Stream main,Stream? sound,DownloadPacer? pacer,Action<long>? progress,CancellationToken token,
        Action<bool>? mediaAccepted=null,string? audioSelection=null,bool requireAudioDescription=false,
        bool preferAudioDescription=false,bool preferEnhancedSpeech=false,Action<BroadcastWindow,long,long,bool,long>? mediaWindow=null,
        DateTimeOffset? recordingStart=null,DateTimeOffset? recordingEnd=null)
    {
        Track primary=first.Plan.Video??first.Plan.Audio??throw new FormatException(I18n.Diagnostic("DASH does not contain any media trace.", "92ffdce4f468"));
        Track? secondary=first.Plan.Video!=null?first.Plan.Audio:null;
        long transferred=0;
        byte[]? mainInitialization=null,soundInitialization=null;
        decimal? mainSampleEnd=null,soundSampleEnd=null;
        HlsFragmentClock? mainClock=null,soundClock=null;
        long? actualStart=null;
        bool mainClockValid=true,soundClockValid=true;
        object reporting=new();
        using var pair=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=pair.Token;
        async Task Send(Stream output,IEnumerable<Segment> segments,bool media,bool secondaryTrack)
        {
            try
            {
                var buffer=new byte[65536];
                foreach(var segment in segments)
                {
                    ct.ThrowIfCancellationRequested();
                    // Publish a segment only after its byte range and length are verified.
                    using var data=new MemoryStream();
                    await CopySegment(client,segment,data,buffer,pacer,null,_=>{},ct,32L*1024*1024).ConfigureAwait(false);
                    if(first.Live)
                    {
                        if(!media)
                        {
                            var hash=SHA256.HashData(data.GetBuffer().AsSpan(0,(int)data.Length));
                            if(secondaryTrack)soundInitialization=hash;else mainInitialization=hash;
                        }
                        else if(segment.StartUnits is {} timestamp && segment.TimeScale>0)
                        {
                            decimal sampleStart=(decimal)timestamp*TimeSpan.TicksPerSecond/segment.TimeScale;
                            decimal sampleEnd=sampleStart+(decimal)segment.DurationUnits*TimeSpan.TicksPerSecond/segment.TimeScale;
                            decimal? previous=secondaryTrack?soundSampleEnd:mainSampleEnd;
                            if(previous is {} last && Math.Abs(last-sampleStart)>AlignmentTolerance)
                                throw new DashPeriodChangedException();
                            if(secondaryTrack)soundSampleEnd=sampleEnd;else mainSampleEnd=sampleEnd;
                        }
                    }
                    if(first.Live && mediaWindow!=null)
                    {
                        if(!media)
                        {
                            var parsed=HlsFragmentClock.Parse(data.GetBuffer().AsSpan(0,(int)data.Length));
                            if(secondaryTrack)soundClock=parsed;else mainClock=parsed;
                        }
                        else if(segment.StartUnits is {} start && segment.TimeScale>0)
                        {
                            var clock=secondaryTrack?soundClock:mainClock;
                            long? actual=clock?.FirstAbsolutePresentationTicks(data.GetBuffer().AsSpan(0,(int)data.Length));
                            decimal expected=(decimal)start*TimeSpan.TicksPerSecond/segment.TimeScale;
                            bool verified=actual is {} time && Math.Abs((decimal)time-expected)<=AlignmentTolerance;
                            if(secondaryTrack)soundClockValid&=verified;
                            else
                            {
                                mainClockValid&=verified;
                                if(verified && actualStart==null)
                                    actualStart=checked(actual!.Value-(long)((decimal)segment.PresentationOffset*TimeSpan.TicksPerSecond/segment.TimeScale));
                            }
                        }
                    }
                    long prior=output.CanSeek?output.Position:-1;
                    try{await output.WriteAsync(data.GetBuffer().AsMemory(0,(int)data.Length),ct).ConfigureAwait(false);}
                    catch
                    {
                        if(prior>=0){output.SetLength(prior);output.Position=prior;}
                        throw;
                    }
                    lock(reporting)
                    {
                        long next=checked(transferred+data.Length);
                        try{progress?.Invoke(next);}
                        catch
                        {
                            if(prior>=0){output.SetLength(prior);output.Position=prior;}
                            throw;
                        }
                        transferred=next;
                    }
                    if(media)mediaAccepted?.Invoke(secondaryTrack);
                }
            }
            catch{await pair.CancelAsync().ConfigureAwait(false);throw;}
        }
        Task SendPair(IEnumerable<Segment> a,IEnumerable<Segment> b,bool media=true)=>secondary==null?Send(main,a,media,false):
            Task.WhenAll(Send(main,a,media,false),Send(sound??throw new FormatException(I18n.Diagnostic("DASH audio track missing.", "13b3d1848b7f")),b,media,true));
        if(!first.Live)
        {
            await SendPair(primary.Segments,secondary?.Segments??[]).ConfigureAwait(false);
            return;
        }

        var a=Timed(primary);
        TimedSegment[] b=secondary==null?[]:Timed(secondary);
        long earliest=Math.Max(a[0].Start,b.Length==0?long.MinValue:b[0].Start);
        long latest=Math.Min(Math.Min(a[^1].End,b.Length==0?long.MaxValue:b[^1].End),first.AvailableUntil??long.MaxValue);
        long target=Math.Max(earliest,latest-TimeSpan.FromSeconds(12).Ticks);
        long? scheduleBegin=null,scheduleEnd=null;
        if(first.AvailabilityStart is {} availability && first.PeriodStart is {} periodStart)
        {
            var originTime=availability+periodStart;
            if(recordingStart is {} requestedStart)
                scheduleBegin=(requestedStart-originTime).Ticks;
            if(recordingEnd is {} requestedEnd)
                scheduleEnd=(requestedEnd-originTime).Ticks;
        }
        while(scheduleBegin is {} waitBegin && !a.Any(segment=>segment.End>waitBegin &&
            segment.Start>=earliest-AlignmentTolerance && segment.End<=latest+AlignmentTolerance &&
            (b.Length==0 || b.Any(audio=>Math.Abs(audio.Start-segment.Start)<=AlignmentTolerance))))
        {
            await Task.Delay(first.Refresh,ct).ConfigureAwait(false);
            var refreshed=await BroadcastManifest(client,origin,height,language,ct,audioSelection:audioSelection,
                requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,
                preferEnhancedSpeech:preferEnhancedSpeech,allowReceiverMix:false).ConfigureAwait(false);
            var nextPrimary=refreshed.Plan.Video??refreshed.Plan.Audio;
            var nextSecondary=refreshed.Plan.Video!=null?refreshed.Plan.Audio:null;
            if(!refreshed.Live || refreshed.Period!=first.Period || !Compatible(primary,nextPrimary) || !Compatible(secondary,nextSecondary))
                throw new IOException(I18n.Diagnostic("The DASH section changed before the scheduled start of recording.", "33fd1c0ffe21"));
            first=refreshed;
            a=Timed(nextPrimary!);b=nextSecondary==null?[]:Timed(nextSecondary);
            earliest=Math.Max(a[0].Start,b.Length==0?long.MinValue:b[0].Start);
            latest=Math.Min(Math.Min(a[^1].End,b.Length==0?long.MaxValue:b[^1].End),first.AvailableUntil??long.MaxValue);
            target=Math.Max(earliest,latest-TimeSpan.FromSeconds(12).Ticks);
        }
        if(scheduleBegin is {} begin)target=Math.Max(earliest,begin);
        var aligned=a.Where(x=>x.Start>=earliest-AlignmentTolerance && x.End<=latest+AlignmentTolerance)
            .Where(x=>scheduleBegin==null || x.End>scheduleBegin.Value)
            .OrderBy(x=>scheduleBegin.HasValue && x.Start>scheduleBegin.Value)
            .ThenBy(x=>Math.Abs(x.Start-target))
            .Select(x=>(Main:x,Sound:b.Length==0?null:b.OrderBy(y=>Math.Abs(y.Start-x.Start)).First()))
            .FirstOrDefault(x=>x.Sound==null || Math.Abs(x.Sound.Start-x.Main.Start)<=AlignmentTolerance);
        if(aligned.Main==null)throw new IOException(I18n.Diagnostic("The sound and the picture in the DASH live window do not start together.", "d0c9d22dd5b9"));
        long nextA=aligned.Main.Start,nextB=aligned.Sound?.Start??0;
        long playbackStart=nextA;
        await SendPair([primary.Segments[0]],secondary==null?[]:[secondary.Segments[0]],false).ConfigureAwait(false);
        var current=first;
        var active=first;
        long shift=0;
        long lastProgress=Environment.TickCount64;
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            var p=current.Plan.Video??current.Plan.Audio??throw new IOException(I18n.Diagnostic("DASH Livestream has lost its track.", "5dfc81f49091"));
            var s=current.Plan.Video!=null?current.Plan.Audio:null;
            if(!current.Live)throw new DashPeriodChangedException();
            if(current.Period!=active.Period)
            {
                if(first.PeriodStart is not {} originPeriod || current.PeriodStart is not {} nextPeriod ||
                    active.PeriodStart is not {} priorPeriod || nextPeriod<=priorPeriod ||
                    !SameLiveFormat(primary,p) || !SameLiveFormat(secondary,s) ||
                    active.AvailabilityStart!=current.AvailabilityStart)throw new DashPeriodChangedException();
                long nextShift=(nextPeriod-originPeriod).Ticks;
                if(Math.Abs(nextA-nextShift)>AlignmentTolerance || secondary!=null && Math.Abs(nextB-nextShift)>AlignmentTolerance)
                    throw new DashPeriodChangedException();
                var nextSegments=Timed(p,nextShift);
                TimedSegment[] nextSound=s==null?[]:Timed(s,nextShift);
                if(Math.Abs(nextSegments[0].Start-nextA)>AlignmentTolerance ||
                    s!=null && Math.Abs(nextSound[0].Start-nextB)>AlignmentTolerance ||
                    !Continuous(nextSegments[0].Segment,mainSampleEnd) ||
                    s!=null && !Continuous(nextSound[0].Segment,soundSampleEnd))
                    throw new DashPeriodChangedException();
                await VerifyInitialization(p.Segments[0],mainInitialization,ct).ConfigureAwait(false);
                if(s!=null)await VerifyInitialization(s.Segments[0],soundInitialization,ct).ConfigureAwait(false);
                shift=nextShift;primary=p;secondary=s;active=current;
            }
            else if(!Compatible(primary,p) || !Compatible(secondary,s))throw new DashPeriodChangedException();
            a=Timed(p,shift);b=s==null?[]:Timed(s,shift);
            long boundary=Math.Min(Math.Min(a[^1].End,b.Length==0?long.MaxValue:b[^1].End),
                current.AvailableUntil is {} available?checked(shift+available):long.MaxValue);
            var readyA=Next(a,nextA,boundary,scheduleEnd);
            TimedSegment[] readyB=b.Length==0?[]:Next(b,nextB,boundary,scheduleEnd);
            if(readyA.Length>0 || readyB.Length>0)
            {
                await SendPair(readyA.Select(x=>x.Segment),readyB.Select(x=>x.Segment)).ConfigureAwait(false);
                if(readyA.Length>0)nextA=readyA[^1].End;
                if(readyB.Length>0)nextB=readyB[^1].End;
                lastProgress=Environment.TickCount64;
            }
            else if(Environment.TickCount64-lastProgress>45000)
                throw new IOException(I18n.Diagnostic("The DASH live window was not continued.", "a6aca251f0e3"));
            mediaWindow?.Invoke(current,actualStart??playbackStart,b.Length==0?nextA:Math.Min(nextA,nextB),
                mainClockValid && (secondary==null || soundClockValid) && actualStart.HasValue,shift);
            if(scheduleEnd is {} endTick && nextA>=endTick-AlignmentTolerance &&
                (secondary==null || nextB>=endTick-AlignmentTolerance))return;
            await Task.Delay(current.Refresh,ct).ConfigureAwait(false);
            string? retain=current.PeriodLength==null ||
                Math.Min(nextA,secondary==null?nextA:nextB)<checked(shift+current.PeriodLength.Value.Ticks)-AlignmentTolerance?current.Period:null;
            current=await BroadcastManifest(client,origin,height,language,ct,audioSelection:audioSelection,
                requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech,
                retainPeriod:retain,allowReceiverMix:false)
                .ConfigureAwait(false);
        }

        static bool Continuous(Segment segment,decimal? previous)=>previous.HasValue && segment.StartUnits is {} start &&
            segment.TimeScale>0 && Math.Abs(previous.Value-(decimal)start*TimeSpan.TicksPerSecond/segment.TimeScale)<=AlignmentTolerance;
        async Task VerifyInitialization(Segment segment,byte[]? expected,CancellationToken ct)
        {
            using var bytes=new MemoryStream();
            await CopySegment(client,segment,bytes,new byte[65536],pacer,null,_=>{},ct,MaximumManifestBytes).ConfigureAwait(false);
            if(expected==null || !CryptographicOperations.FixedTimeEquals(expected,SHA256.HashData(bytes.GetBuffer().AsSpan(0,(int)bytes.Length))))
                throw new DashPeriodChangedException();
        }
    }

    private static TimedSegment[] Next(TimedSegment[] items,long expected,long boundary,long? scheduleEnd=null)
    {
        var candidate=items.Where(x=>x.Start>=expected-AlignmentTolerance && x.End>expected &&
            x.End<=boundary+AlignmentTolerance && (scheduleEnd==null || x.Start<scheduleEnd.Value &&
                x.End<=scheduleEnd.Value+TimeSpan.FromSeconds(30).Ticks)).Take(64).ToArray();
        if(candidate.Length==0)return [];
        if(Math.Abs(candidate[0].Start-expected)>AlignmentTolerance)
            throw new IOException(I18n.Diagnostic("A DASH segment has fallen out of the live window.", "b7927d227655"));
        for(int i=1;i<candidate.Length;i++)
            if(Math.Abs(candidate[i].Start-candidate[i-1].End)>AlignmentTolerance)
                throw new IOException(I18n.Diagnostic("The DASH live window contains a time gap.", "01a27bb68f2a"));
        return candidate;
    }
    private static bool Compatible(Track? initial,Track? current)
    {
        if(initial==null || current==null)return initial==null && current==null;
        return initial.RepresentationId==current.RepresentationId && initial.Info.MimeType==current.Info.MimeType &&
            initial.Info.Codecs==current.Info.Codecs && initial.Info.Language==current.Info.Language &&
            initial.Info.AudioSelection==current.Info.AudioSelection && initial.Info.AudioDescription==current.Info.AudioDescription &&
            initial.Info.EnhancedSpeech==current.Info.EnhancedSpeech&&initial.Info.ReceiverMixed==current.Info.ReceiverMixed &&
            initial.Info.Height==current.Info.Height &&
            initial.Segments[0].Address.GetLeftPart(UriPartial.Path)==current.Segments[0].Address.GetLeftPart(UriPartial.Path) &&
            initial.Segments[0].Range==current.Segments[0].Range;
    }
    private static bool SameLiveFormat(Track? initial,Track? current)=>initial==null || current==null?initial==null && current==null:
        initial.Info.MimeType==current.Info.MimeType && initial.Info.Codecs==current.Info.Codecs &&
        initial.Info.Language==current.Info.Language && initial.Info.AudioDescription==current.Info.AudioDescription &&
        initial.Info.EnhancedSpeech==current.Info.EnhancedSpeech&&initial.Info.ReceiverMixed==current.Info.ReceiverMixed && initial.Info.Height==current.Info.Height;
}
