namespace MultiTunnelDL.Core;

internal static partial class Dash
{
    // Only mix a declared pair with overlapping, continuous MP4 media time.
    // Unknown timestamps or a missing dependency are never treated as a full
    // audiodescription track.
    private static bool MixHelperReady(string? ffmpeg)
    {
        try{return MediaMuxer.LocalExecutable(ffmpeg).Length>0;}
        catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){return false;}
    }
    private static void RequireMixTimeline(Track main,Track description,bool live)
    {
        try
        {
            var a=Timed(main);var b=Timed(description);
            static bool Continuous(TimedSegment[] items)=>items.Zip(items.Skip(1),(prior,next)=>
                Math.Abs(prior.End-next.Start)<=AlignmentTolerance).All(value=>value);
            if(!Continuous(a)||!Continuous(b))throw new FormatException(I18n.Diagnostic("Gap in the timeline.", "ea4d576f92dd"));
            long earliest=Math.Max(a[0].Start,b[0].Start),latest=Math.Min(a[^1].End,b[^1].End);
            if(latest<=earliest||(!live&&(Math.Abs(a[0].Start-b[0].Start)>AlignmentTolerance||
                Math.Abs(a[^1].End-b[^1].End)>AlignmentTolerance)))
                throw new FormatException(I18n.Diagnostic("No common time domain.", "08c39113e1ae"));
            if(live&&!a.Any(segment=>segment.Start>=earliest-AlignmentTolerance&&segment.End<=latest+AlignmentTolerance&&
                b.Any(other=>Math.Abs(other.Start-segment.Start)<=AlignmentTolerance)))
                throw new FormatException(I18n.Diagnostic("No common segment start.", "0e78ad96cbc0"));
        }
        catch(FormatException error){throw new FormatException(I18n.Diagnostic("The main tone and audio description have no confirmed common DASH timeline.", "7cbb61946b1a"),error);}
    }

    private static void VerifyMixFragment(Segment segment,MemoryStream data,ref HlsFragmentClock? clock,bool initialization)
    {
        if(initialization)
        {
            clock=HlsFragmentClock.Parse(data.GetBuffer().AsSpan(0,(int)data.Length));
            if(clock==null)throw new FormatException(I18n.Diagnostic("The DASH mixed track does not have a readable MP4 time base.", "49f35b1f3ad8"));
            return;
        }
        long? actual=clock?.FirstAbsolutePresentationTicks(data.GetBuffer().AsSpan(0,(int)data.Length));
        if(segment.StartUnits is not long start||segment.TimeScale<=0||actual==null||
            Math.Abs(actual.Value-(decimal)start*TimeSpan.TicksPerSecond/segment.TimeScale)>AlignmentTolerance)
            throw new FormatException(I18n.Diagnostic("A mixed DASH fragment does not match his media time.", "99c4dce51955"));
    }

    private static int RelativeDescriptionDelay(Track main,Track description)
    {
        long difference=checked(Timed(description)[0].Start-Timed(main)[0].Start);
        if(Math.Abs(difference)>AlignmentTolerance)throw new FormatException(I18n.Diagnostic("The audio description begins outside the mixing boundary.", "5d71e90ee58b"));
        return checked((int)Math.Round(difference/(double)TimeSpan.TicksPerMillisecond));
    }

    private static async Task TransferReceiverMix(HttpClient client,Uri origin,int height,string? language,BroadcastWindow first,
        Stream main,Stream? audio,DownloadPacer? pacer,Action<long>? progress,string ffmpeg,CancellationToken token,
        CancellationToken finishToken,Action<bool>? accepted=null,string? audioSelection=null,bool requireAudioDescription=false,
        bool preferAudioDescription=false,bool preferEnhancedSpeech=false,Action<BroadcastWindow,long,long,bool,long>? mediaWindow=null,
        DateTimeOffset? recordingStart=null,DateTimeOffset? recordingEnd=null)
    {
        if(MediaMuxer.LocalExecutable(ffmpeg).Length==0)
            throw new FormatException(I18n.Diagnostic("Audio description with separate main tone requires FFmpeg.", "f674d70fe362"));
        bool video=first.Plan.Video!=null;
        if(video&&audio==null)throw new FormatException(I18n.Diagnostic("The mixed soundtrack needs its own output.", "c58d99dfb766"));
        Track[] Legs(BroadcastWindow window)
        {
            var baseTrack=window.Plan.Audio??throw new DashPeriodChangedException();
            var description=window.Plan.DescriptionMix??throw new DashPeriodChangedException();
            if((window.Plan.Video!=null)!=video)throw new DashPeriodChangedException();
            return video?[window.Plan.Video!,baseTrack,description]:[baseTrack,description];
        }
        int audioIndex=video?1:0,descriptionIndex=audioIndex+1;
        var initial=Legs(first);
        var active=first;
        var timing=initial.Select(track=>Timed(track)).ToArray();
        long? scheduleBegin=null,scheduleEnd=null;
        if(first.AvailabilityStart is {} availability&&first.PeriodStart is {} periodStart)
        {
            var originTime=availability+periodStart;
            if(recordingStart.HasValue)scheduleBegin=(recordingStart.Value-originTime).Ticks;
            if(recordingEnd.HasValue)scheduleEnd=(recordingEnd.Value-originTime).Ticks;
        }
        long Boundary(BroadcastWindow window,TimedSegment[][] times)=>
            Math.Min(times.Min(items=>items[^1].End),window.AvailableUntil??long.MaxValue);
        bool CanUseStart(TimedSegment[][] times,long boundary,TimedSegment candidate)
        {
            if(candidate.End>boundary+AlignmentTolerance||candidate.Start<times.Max(items=>items[0].Start)-AlignmentTolerance||
                scheduleBegin is long begin&&candidate.End<=begin)return false;
            return times.Skip(1).All(items=>items.Any(item=>Math.Abs(item.Start-candidate.Start)<=AlignmentTolerance));
        }
        TimedSegment[]? ChooseStart(BroadcastWindow window,TimedSegment[][] times)
        {
            long boundary=Boundary(window,times);
            if(!window.Live)
            {
                return times.All(items=>Math.Abs(items[0].Start-times[0][0].Start)<=AlignmentTolerance)
                    ?times.Select(items=>items[0]).ToArray():null;
            }
            long target=scheduleBegin??Math.Max(times.Max(items=>items[0].Start),boundary-TimeSpan.FromSeconds(12).Ticks);
            var selected=times[0].Where(candidate=>CanUseStart(times,boundary,candidate))
                .OrderBy(candidate=>scheduleBegin.HasValue&&candidate.Start>scheduleBegin.Value)
                .ThenBy(candidate=>Math.Abs(candidate.Start-target)).FirstOrDefault();
            if(selected==null)return null;
            return times.Select(items=>items.MinBy(item=>Math.Abs(item.Start-selected.Start))!).ToArray();
        }
        TimedSegment[]? aligned=ChooseStart(active,timing);
        while(aligned==null&&first.Live&&scheduleBegin.HasValue)
        {
            await Task.Delay(active.Refresh,token).ConfigureAwait(false);
            active=await BroadcastManifest(client,origin,height,language,token,audioSelection:audioSelection,
                requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech)
                .ConfigureAwait(false);
            var refresh=Legs(active);
            if(!active.Live||active.Period!=first.Period||!initial.Zip(refresh,Compatible).All(value=>value))throw new DashPeriodChangedException();
            timing=refresh.Select(track=>Timed(track)).ToArray();aligned=ChooseStart(active,timing);
        }
        if(aligned==null)throw new IOException(I18n.Diagnostic("Picture, main sound and audio description do not have a common start.", "e234c822e618"));
        long[] next=aligned.Select(item=>item.Start).ToArray();
        long playbackStart=next[0];
        int delay=checked((int)Math.Round((next[descriptionIndex]-next[audioIndex])/(double)TimeSpan.TicksPerMillisecond));
        if(Math.Abs(delay)>80)throw new FormatException(I18n.Diagnostic("The two tracks start too far apart.", "2be0721dd033"));
        using var basePipe=new BroadcastPipe();using var descriptionPipe=new BroadcastPipe();
        Stream[] outputs=video?[main,basePipe,descriptionPipe]:[basePipe,descriptionPipe];
        using var sourceStop=CancellationTokenSource.CreateLinkedTokenSource(finishToken);
        using var waits=CancellationTokenSource.CreateLinkedTokenSource(token,sourceStop.Token);
        using var mixStop=CancellationTokenSource.CreateLinkedTokenSource(finishToken);
        var ct=sourceStop.Token;
        var clocks=new HlsFragmentClock?[initial.Length];
        var hashes=new byte[initial.Length][];
        var sampleEnds=new decimal?[initial.Length];
        long transferred=0;object reporting=new();
        long lastProgress=Environment.TickCount64;bool sentMedia=false;
        async Task Send(int index,IEnumerable<Segment> segments,bool initialization=false)
        {
            try
            {
                var buffer=new byte[65536];
                foreach(var segment in segments)
                {
                    using var data=new MemoryStream();
                    await CopySegment(client,segment,data,buffer,pacer,null,_=>{},ct,initialization?MaximumManifestBytes:32L*1024*1024).ConfigureAwait(false);
                    VerifyMixFragment(segment,data,ref clocks[index],initialization);
                    if(initialization)hashes[index]=System.Security.Cryptography.SHA256.HashData(data.GetBuffer().AsSpan(0,(int)data.Length));
                    else
                    {
                        decimal start=(decimal)segment.StartUnits!.Value*TimeSpan.TicksPerSecond/segment.TimeScale;
                        if(sampleEnds[index] is decimal previous&&Math.Abs(previous-start)>AlignmentTolerance)throw new DashPeriodChangedException();
                        sampleEnds[index]=start+(decimal)segment.DurationUnits*TimeSpan.TicksPerSecond/segment.TimeScale;
                    }
                    var output=outputs[index];long prior=output.CanSeek?output.Position:-1;
                    try{await output.WriteAsync(data.GetBuffer().AsMemory(0,(int)data.Length),ct).ConfigureAwait(false);}
                    catch{if(prior>=0){output.SetLength(prior);output.Position=prior;}throw;}
                    lock(reporting)
                    {
                        transferred=checked(transferred+data.Length);progress?.Invoke(transferred);
                        if(!initialization&&index!=descriptionIndex)accepted?.Invoke(index!=0);
                    }
                }
            }
            catch{await sourceStop.CancelAsync().ConfigureAwait(false);throw;}
        }
        async Task Produce()
        {
            try
            {
                var tracks=Legs(active);
                // Start all three streams together. The private audio queues
                // buffer headers while the decoder opens its second input.
                await Task.WhenAll(tracks.Select((track,index)=>Send(index,[track.Segments[0]],true))).ConfigureAwait(false);
                if(!first.Live)
                {
                    await Task.WhenAll(tracks.Select((track,index)=>Send(index,track.Segments.Skip(1)))).ConfigureAwait(false);
                    sentMedia=true;return;
                }
                var current=active;long shift=0;
                while(true)
                {
                    waits.Token.ThrowIfCancellationRequested();
                    tracks=Legs(current);
                    if(!current.Live)throw new DashPeriodChangedException();
                    if(current.Period!=active.Period)
                    {
                        var prior=Legs(active);
                        if(first.PeriodStart is not {} initialStart||current.PeriodStart is not {} newStart||
                            active.PeriodStart is not {} oldStart||newStart<=oldStart||
                            !prior.Zip(tracks,SameLiveFormat).All(value=>value)||current.AvailabilityStart!=active.AvailabilityStart)
                            throw new DashPeriodChangedException();
                        long newShift=(newStart-initialStart).Ticks;
                        for(int i=0;i<tracks.Length;i++)
                        {
                            var segment=Timed(tracks[i],newShift)[0];
                            if(Math.Abs(next[i]-newShift)>AlignmentTolerance||Math.Abs(segment.Start-next[i])>AlignmentTolerance||
                                segment.Segment.StartUnits is not long units||sampleEnds[i] is not decimal previous||
                                Math.Abs(previous-(decimal)units*TimeSpan.TicksPerSecond/segment.Segment.TimeScale)>AlignmentTolerance)
                                throw new DashPeriodChangedException();
                            using var initialization=new MemoryStream();
                            await CopySegment(client,tracks[i].Segments[0],initialization,new byte[65536],pacer,null,_=>{},ct,MaximumManifestBytes).ConfigureAwait(false);
                            if(!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(hashes[i],
                                System.Security.Cryptography.SHA256.HashData(initialization.GetBuffer().AsSpan(0,(int)initialization.Length))))
                                throw new DashPeriodChangedException();
                        }
                        shift=newShift;active=current;
                    }
                    else if(!Legs(active).Zip(tracks,Compatible).All(value=>value))throw new DashPeriodChangedException();
                    timing=tracks.Select(track=>Timed(track,shift)).ToArray();
                    long boundary=Math.Min(timing.Min(items=>items[^1].End),current.AvailableUntil is long until?checked(shift+until):long.MaxValue);
                    var ready=timing.Select((items,index)=>Next(items,next[index],boundary,scheduleEnd).Take(4).ToArray()).ToArray();
                    if(ready.Any(items=>items.Length>0))
                    {
                        await Task.WhenAll(ready.Select((items,index)=>Send(index,items.Select(item=>item.Segment)))).ConfigureAwait(false);
                        for(int i=0;i<ready.Length;i++)if(ready[i].Length>0)next[i]=ready[i][^1].End;
                        sentMedia|=next.Min()>playbackStart;lastProgress=Environment.TickCount64;
                    }
                    else if(Environment.TickCount64-lastProgress>45000)throw new IOException("The DASH mixed traces are not continued.");
                    mediaWindow?.Invoke(current,playbackStart,next.Min(),sentMedia,shift);
                    if(scheduleEnd is long stop&&next.All(position=>position>=stop-AlignmentTolerance))return;
                    await Task.Delay(current.Refresh,waits.Token).ConfigureAwait(false);
                    string? retain=current.PeriodLength==null||next.Min()<checked(shift+current.PeriodLength.Value.Ticks)-AlignmentTolerance?current.Period:null;
                    current=await BroadcastManifest(client,origin,height,language,waits.Token,audioSelection:audioSelection,
                        requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,
                        preferEnhancedSpeech:preferEnhancedSpeech,retainPeriod:retain).ConfigureAwait(false);
                }
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested&&!finishToken.IsCancellationRequested&&sentMedia)
            {
                // The recording window ended. Close the audio inputs and
                // let the encoder flush the last complete AAC packets.
            }
            finally{basePipe.Dispose();descriptionPipe.Dispose();}
        }
        Task encoder=MediaMuxer.StreamDescription(ffmpeg,basePipe,descriptionPipe,video?audio!:main,delay,
            MediaMuxer.ForAudio(initial[audioIndex].Info),mixStop.Token);
        Task producer=Produce();
        try
        {
            Task firstDone=await Task.WhenAny(producer,encoder).ConfigureAwait(false);
            if(firstDone==encoder&&!producer.IsCompleted)
            {
                await sourceStop.CancelAsync().ConfigureAwait(false);
                await encoder.ConfigureAwait(false);
                throw new IOException(I18n.Diagnostic("The mixed soundtrack was finished before the DASH inputs.", "47b17fa5404d"));
            }
            await producer.ConfigureAwait(false);
            await encoder.ConfigureAwait(false);
        }
        finally
        {
            await sourceStop.CancelAsync().ConfigureAwait(false);
            await mixStop.CancelAsync().ConfigureAwait(false);
            basePipe.Interrupt();descriptionPipe.Interrupt();
            await Task.WhenAll(producer,encoder).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}