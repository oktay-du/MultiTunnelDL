namespace MultiTunnelDL.Core;

internal static partial class Hls
{
    internal static string CaptionStatusText(string state)=>state switch
    {
        "embedded"=>"Subtitles embedded",
        "embedded-partial"=>"Subtitles partially embedded",
        "standalone"=>"Live subtitles recorded",
        "standalone-partial"=>"Live subtitles partially recorded",
        "mux-unavailable"=>"Subtitles could not be embedded",
        "language-unavailable"=>"Selected subtitle language missing",
        "accessibility-unavailable"=>"Subtitles for hearing impaired missing",
        "empty"=>"No lines of text in the recording window",
        "ready"=>"Live subtitles available",
        "waiting"=>"Wait for subtitles",
        "partial"=>"Some subtitle segments are missing",
        "clock-unavailable"=>"Time base could not be determined",
        "unsupported"=>"Unsupported subtitle segment",
        "limit"=>"Subtitle limit reached",
        "off"=>"Live Subtitles from",
        _=>"No live subtitles"
    };
    private sealed record LiveMediaTime(long? Origin,DateTimeOffset? ProgrammeStart,DateTimeOffset? ProgrammeEnd,
        long DurationMs,bool HasMedia,bool Finished,bool ProgrammeTimeReliable);
    private sealed record LiveClockEpoch(ulong Sequence,long StartMs,long EndMs,long? Origin,
        DateTimeOffset? ProgrammeStart,bool Closed=false,int Attempts=0);
    private sealed record LiveClockMatch(LiveClockEpoch Epoch,long? ProgrammeOffset);
    private sealed class LiveMediaClock(bool captureOrigin=true,Action<long>? discontinuity=null)
    {
        private readonly object gate=new();
        private HlsFragmentClock? fragmented;
        private bool initialization,hasMedia,finished,reliable;
        private long? origin;
        private DateTimeOffset? programme;
        private double duration;
        private readonly List<LiveClockEpoch> epochs=[];
        internal bool NeedsSample(MediaSegment item,bool init)
        {
            lock(gate)return captureOrigin && (init?!initialization:epochs.Count==0 ||
                epochs[^1].Sequence!=item.Discontinuity || epochs[^1].Origin==null && epochs[^1].Attempts<3);
        }
        internal void Accepted(MediaSegment item,bool init,ReadOnlySpan<byte> sample)
        {
            lock(gate)
            {
                if(init)
                {
                    initialization=true;
                    if(captureOrigin)fragmented=HlsFragmentClock.Parse(sample);
                    return;
                }
                if(!hasMedia)
                {
                    programme=item.ProgrammeTime;
                    reliable=programme.HasValue && item.DurationSeconds.HasValue;
                    hasMedia=true;
                }
                else if(reliable && item.ProgrammeTime is {} time && programme is {} first &&
                    Math.Abs((time-first).TotalMilliseconds-duration)>2000)reliable=false;
                long start=(long)Math.Round(duration);
                if(captureOrigin)
                {
                    if(epochs.Count==0 || epochs[^1].Sequence!=item.Discontinuity)
                    {
                        if(epochs.Count>0)
                        {
                            epochs[^1]=epochs[^1] with{Closed=true};
                            discontinuity?.Invoke(start);
                        }
                        if(epochs.Count>=512)epochs.RemoveAt(0);
                        epochs.Add(new(item.Discontinuity,start,start,null,item.ProgrammeTime));
                    }
                    var epoch=epochs[^1];
                    if(epoch.Origin==null && epoch.Attempts<3)
                    {
                        long? timestamp=initialization?fragmented?.FirstPresentationTicks(sample):TransportStreamSignal.FirstPresentationTicks(sample);
                        long? mapped=timestamp.HasValue?timestamp.Value-start*90:null;
                        epoch=epoch with{Origin=mapped,Attempts=epoch.Attempts+1};
                        if(mapped.HasValue)origin??=mapped;
                        epochs[^1]=epoch;
                    }
                }
                if(item.DurationSeconds is double seconds)
                    duration=Math.Min(86400000*7d,duration+seconds*1000);
                else reliable=false;
                if(captureOrigin && epochs.Count>0)epochs[^1]=epochs[^1] with{EndMs=(long)Math.Round(duration)};
            }
        }
        internal LiveMediaTime Time
        {
            get
            {
                lock(gate)
                {
                    DateTimeOffset? end=null;
                    if(reliable && programme is {} first)
                        try{end=first.AddMilliseconds(duration);}
                        catch(ArgumentOutOfRangeException){reliable=false;}
                    return new(origin,programme,end,(long)Math.Round(duration),hasMedia,finished,reliable);
                }
            }
        }
        internal LiveClockMatch? Match(MediaSegment subtitle)
        {
            lock(gate)
            {
                var candidates=epochs.Where(epoch=>epoch.Sequence==subtitle.Discontinuity && epoch.Origin.HasValue).ToArray();
                if(subtitle.ProgrammeTime is {} date)
                {
                    var dated=epochs.Where(epoch=>epoch.Origin.HasValue && epoch.ProgrammeStart.HasValue).
                        Select(epoch=>new LiveClockMatch(epoch,epoch.StartMs+(long)Math.Round((date-epoch.ProgrammeStart!.Value).TotalMilliseconds)))
                        .Where(match=>match.ProgrammeOffset>=match.Epoch.StartMs-2000 &&
                            match.ProgrammeOffset<=match.Epoch.EndMs+(match.Epoch.Closed?1000:60000)).ToArray();
                    var exact=dated.Where(match=>match.ProgrammeOffset>=match.Epoch.StartMs && match.ProgrammeOffset<=match.Epoch.EndMs).ToArray();
                    var numbered=exact.Where(match=>match.Epoch.Sequence==subtitle.Discontinuity).ToArray();
                    if(numbered.Length==1)return numbered[0];
                    if(exact.Length==1)return exact[0];
                    var matching=dated.Where(match=>match.Epoch.Sequence==subtitle.Discontinuity).ToArray();
                    if(matching.Length==1)return matching[0];
                    if(dated.Length==1)return dated[0];
                    if(dated.Length>0)return null;
                    if(candidates.Any(epoch=>epoch.ProgrammeStart.HasValue))return null;
                }
                return candidates.Length==1?new(candidates[0],null):null;
            }
        }
        internal void Finish(){lock(gate){finished=true;if(epochs.Count>0)epochs[^1]=epochs[^1] with{Closed=true};}}
    }

    private sealed record LiveCaptionSelection(BroadcastCaptionTrack View,SubtitleRendition Rendition);
    private static LiveCaptionSelection[] LiveCaptionTracks(Manifest manifest)=>manifest.Subtitles
        .Where(item=>item.Address!=null && item.Option.Available).Take(100).Select((item,index)=>new LiveCaptionSelection(
            new(index+1,TvLibrary.Title(item.Option.Name,120) is {Length:>0} name?name:"Subtitles "+(index+1),
                item.Option.Language,item.Option.Default,item.Option.Forced,item.Option.HearingImpaired),item)).ToArray();

    private static int SelectLiveCaption(LiveCaptionSelection[] tracks,string[] languages,string? requested,bool any,
        bool preferHearingImpaired=false,bool requireHearingImpaired=false)
    {
        var ordered=tracks.Where(item=>!requireHearingImpaired || item.View.HearingImpaired)
            .OrderBy(item=>preferHearingImpaired && !item.View.HearingImpaired)
            .ThenBy(item=>item.View.Forced).ThenByDescending(item=>item.View.Default).ToArray();
        string exact=TvLibrary.Code(requested);
        if(exact!="")return ordered.FirstOrDefault(item=>TvLibrary.Code(item.View.Language)==exact)?.View.Id??0;
        foreach(string language in languages)
        {
            string code=TvLibrary.Code(language);
            if(code=="")continue;
            var chosen=ordered.FirstOrDefault(item=>TvLibrary.Code(item.View.Language)==code);
            if(chosen!=null)return chosen.View.Id;
        }
        return any?ordered.FirstOrDefault()?.View.Id??0:0;
    }

    private static async Task CaptureLiveCaptions(HttpClient client,LiveCaptionSelection[] tracks,BroadcastCaptions feed,
        LiveMediaClock clock,DownloadHttpHeaders? headers,DownloadPacer? pacer,TrackCounter? counter,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            var selection=feed.Selection;
            if(clock.Time.Finished)return;
            if(selection.Id==0)
            {
                await Task.WhenAny(selection.Changed,Task.Delay(250,token)).ConfigureAwait(false);
                continue;
            }
            var track=tracks.FirstOrDefault(item=>item.View.Id==selection.Id);
            if(track==null)return;
            using var attempt=CancellationTokenSource.CreateLinkedTokenSource(token);
            var work=ReadLiveCaptionTrack(client,track.Rendition.Address!,feed,selection.Generation,clock,headers,pacer,counter,attempt.Token);
            try
            {
                await Task.WhenAny(work,selection.Changed).WaitAsync(token).ConfigureAwait(false);
                if(!work.IsCompleted)await attempt.CancelAsync().ConfigureAwait(false);
                await work.ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && !feed.IsCurrent(selection.Generation)){}
            finally
            {
                await attempt.CancelAsync().ConfigureAwait(false);
                await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            token.ThrowIfCancellationRequested();
            if(clock.Time.Finished)return;
            while(feed.IsCurrent(selection.Generation) && !clock.Time.Finished && !token.IsCancellationRequested)
            {
                // An ended or unsupported subtitle playlist should not be
                // restarted in a tight loop while the video continues.
                await Task.WhenAny(selection.Changed,Task.Delay(250,token)).ConfigureAwait(false);
            }
        }
    }

    private static async Task ReadLiveCaptionTrack(HttpClient client,Uri source,BroadcastCaptions feed,long generation,
        LiveMediaClock clock,DownloadHttpHeaders? headers,DownloadPacer? pacer,TrackCounter? counter,CancellationToken token)
    {
        while(!clock.Time.HasMedia && !clock.Time.Finished)
            await Task.Delay(100,token).ConfigureAwait(false);
        ulong? last=null;
        int errors=0;
        long received=0;
        using var reader=new SubtitleSegmentReader();
        byte[]? initialization=null;
        MediaSegment? currentMap=null;
        while(!token.IsCancellationRequested && feed.IsCurrent(generation))
        {
            var available=clock.Time;
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var (address,lines)=await Playlist(client,source,timeout.Token,headers,refresh:true).ConfigureAwait(false);
                if(counter!=null){counter.RefreshRequests++;counter.Publish();}
                var (items,fragmented)=ReadMedia(address,lines,allowEmpty:true);
                if(items.Length>1024)throw new IOException(I18n.Diagnostic("Too many entries in the live subtitle list.", "75bd64dfc6a5"));
                if(fragmented && (currentMap==null || !SameMap(currentMap,items[0])))
                {
                    initialization=await reader.Initialization(client,items[0],headers,timeout.Token).ConfigureAwait(false);
                    currentMap=items[0];received+=initialization.Length;
                    if(counter!=null && received>64L*1024*1024)
                    {feed.Progress(generation,"limit",missing:1);return;}
                    if(pacer!=null)await pacer.Pace(initialization.Length,timeout.Token).ConfigureAwait(false);
                    if(counter!=null){counter.Initialization++;counter.Bytes=received;counter.Publish();}
                }
                else if(!fragmented){currentMap=null;initialization=null;}
                foreach(var item in items.Skip(fragmented?1:0))
                {
                    token.ThrowIfCancellationRequested();
                    if(last.HasValue && item.Sequence<=last.Value)continue;
                    var current=clock.Time;
                    var matched=clock.Match(item);
                    var epoch=matched?.Epoch;
                    long? programmeOffset=matched?.ProgrammeOffset;
                    if(programmeOffset==null && current.ProgrammeTimeReliable && current.ProgrammeStart is {} first && item.ProgrammeTime is {} date)
                    {
                        double difference=(date-first).TotalMilliseconds;
                        if(double.IsFinite(difference) && Math.Abs(difference)<=7d*86400000)
                            programmeOffset=(long)Math.Round(difference);
                    }
                    // Avoid fetching hours of captions while video is paused
                    // or the receiver has yet to reach a later playlist window.
                    if(programmeOffset>current.DurationMs+60000)break;
                    if(programmeOffset is long early && early+(item.DurationSeconds??30)*1000< -60000)
                    {last=item.Sequence;continue;}
                    if(epoch?.Origin is not long origin)
                    {
                        feed.Progress(generation,"clock-unavailable");
                        if(current.Finished || programmeOffset is long offset && offset+(item.DurationSeconds??30)*1000<current.DurationMs-60000)
                        {feed.Progress(generation,"partial",missing:1);last=item.Sequence;continue;}
                        break;
                    }
                    if(last.HasValue && item.Sequence-last.Value>1)
                        feed.Progress(generation,"partial",missing:(int)Math.Min((ulong)100000,item.Sequence-last.Value-1));
                    try
                    {
                        byte[] bytes=await reader.Read(client,item,headers,timeout.Token).ConfigureAwait(false);
                        received=checked(received+bytes.LongLength);
                        if(counter!=null && received>64L*1024*1024)
                        {
                            feed.Progress(generation,"limit",missing:1);
                            return;
                        }
                        if(pacer!=null)await pacer.Pace(bytes.Length,timeout.Token).ConfigureAwait(false);
                        long reference=programmeOffset??Math.Min(current.DurationMs,epoch.EndMs);
                        // The explicit programme date constrains the mapping.
                        // Without it, accept only cues near the actually
                        // received video clock, including a modest live window.
                        long minimum=Math.Max(epoch.StartMs-2000,programmeOffset.HasValue?reference-60000:Math.Max(-180000,reference-180000));
                        long maximum=Math.Min(epoch.EndMs+(epoch.Closed?1000:60000),programmeOffset.HasValue?
                            reference+(long)((item.DurationSeconds??30)*1000)+60000:reference+60000);
                        var cues=HlsWebVtt.Live(SubtitleSegmentReader.WithHeader(bytes,initialization),origin,reference,minimum,maximum);
                        if(!feed.Publish(generation,epoch.Closed?cues.Cues.Select(cue=>cue with{End=Math.Min(cue.End,epoch.EndMs)}):cues.Cues))return;
                        feed.Progress(generation,cues.Unmatched>0?"partial":cues.Cues.Length>0?"ready":"waiting",1,cues.Unmatched>0?1:0);
                        if(counter!=null)
                        {
                            counter.Completed++;counter.Bytes=received;counter.LastSequence=item.Sequence;counter.Publish();
                        }
                        last=item.Sequence;
                    }
                    catch(ProviderFailureException){throw;}
                    catch(Exception error) when(error is FormatException or IOException or HttpRequestException)
                    {
                        // A missing or malformed caption segment is isolated
                        // from the A/V stream. The next playlist may continue.
                        feed.Progress(generation,"partial",missing:1);
                        last=item.Sequence;
                    }
                }
                errors=0;
                if(lines.Contains("#EXT-X-ENDLIST") || available.Finished || clock.Time.Finished)return;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(ReloadDelay(lines).TotalMilliseconds,500,5000)),token)
                    .ConfigureAwait(false);
            }
            catch(ProviderFailureException error)
            {
                feed.Progress(generation,"waiting");
                if(counter!=null){counter.Retries++;counter.Publish();}
                DateTimeOffset retry=error.Failure.RetryAt??DateTimeOffset.UtcNow.AddSeconds(5);
                TimeSpan delay=retry-DateTimeOffset.UtcNow;
                if(clock.Time.Finished)return;
                if(delay>TimeSpan.Zero)await Task.Delay(delay>TimeSpan.FromHours(24)?TimeSpan.FromHours(24):delay,token).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested)
            {
                feed.Progress(generation,"waiting");
                if(clock.Time.Finished)return;
                await Task.Delay(1000,token).ConfigureAwait(false);
            }
            catch(Exception error) when(error is FormatException or IOException or HttpRequestException)
            {
                feed.Progress(generation,"waiting");
                if(clock.Time.Finished)return;
                errors=Math.Min(5,errors+1);
                if(counter!=null){counter.Retries++;counter.Publish();}
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30,1<<errors)),token).ConfigureAwait(false);
            }
        }
    }
}
