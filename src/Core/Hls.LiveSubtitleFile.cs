using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Hls
{
    private sealed record LiveSubtitleFileResult(string Name,HlsMediaInfo Info);
    private static async Task<LiveSubtitleFileResult> SaveLiveSubtitleFile(HttpClient client,Manifest manifest,ResolvedSubtitle subtitle,
        string staging,TimeSpan duration,Action<long,long?> progress,DownloadPacer? pacer,DownloadHttpHeaders? headers,
        TrackCounter counter,CancellationToken token)
    {
        if(duration<=TimeSpan.Zero || duration>TimeSpan.FromDays(1))
            throw new FormatException(I18n.Diagnostic("Set an HLS recording time for live subtitle recording.", "1a3678cebeac"));
        var track=new BroadcastCaptionTrack(1,subtitle.Track.Option.Name,subtitle.Track.Option.Language,
            subtitle.Track.Option.Default,subtitle.Track.Option.Forced,subtitle.Track.Option.HearingImpaired);
        var feed=new BroadcastCaptions(recording:true);
        feed.Configure([track],1);
        long generation=feed.Selection.Generation;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(duration);
        using var captionLifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        var videoUri=manifest.Video.Uri;
        var videoLines=manifest.Video.Lines;
        LiveMediaClock? clock=null;
        Task? captions=null;
        MediaSegment? originalMap=null;
        ulong? last=null;
        try
        {
            while(!limit.IsCancellationRequested)
            {
                var (items,fragmented)=ReadMedia(videoUri,videoLines,allowEmpty:true);
                var media=items.Skip(fragmented?1:0).ToArray();
                if(clock==null && media.Length>0)
                {
                    byte[]? initialization=fragmented?await ClockSample(client,items[0],headers,pacer,limit.Token).ConfigureAwait(false):null;
                    HlsFragmentClock? fragmentClock=initialization!=null?HlsFragmentClock.Parse(initialization):null;
                    foreach(var candidate in media.Take(3))
                    {
                        var sample=await ClockSample(client,candidate,headers,pacer,limit.Token).ConfigureAwait(false);
                        long? origin=fragmented?fragmentClock?.FirstPresentationTicks(sample):TransportStreamSignal.FirstPresentationTicks(sample);
                        if(origin==null)continue;
                        clock=new();
                        if(fragmented){originalMap=items[0];clock.Accepted(items[0],true,initialization!);}
                        clock.Accepted(candidate,false,sample);last=candidate.Sequence;
                        if(candidate.Sequence!=media[0].Sequence)feed.Progress(generation,"partial",missing:1);
                        captions=ReadLiveCaptionTrack(client,subtitle.Track.Address!,feed,generation,clock,headers,pacer,counter,captionLifetime.Token);
                        break;
                    }
                    if(clock==null)throw new IOException(I18n.Diagnostic("The media time for these live subtitles could not be determined.", "13acb1a8c960"));
                }
                if(clock!=null)
                {
                    if(last.HasValue && media.Length>0 && (fragmented!=(originalMap!=null) ||
                        originalMap!=null && !SameMap(originalMap,items[0])))
                    {
                        feed.Progress(generation,"partial",missing:1);counter.Boundary="initialization-changed";break;
                    }
                    bool gap=false;
                    foreach(var item in media)
                    {
                        if(last.HasValue && item.Sequence<=last.Value)continue;
                        if(last.HasValue && (last.Value==ulong.MaxValue || item.Sequence!=last.Value+1) ||
                            item.DurationSeconds==null)
                        {
                            feed.Progress(generation,"partial",missing:1);counter.Boundary="playlist-gap";gap=true;break;
                        }
                        // Only the first media sample is downloaded for clock
                        // verification; subsequent durations come from the
                        // selected video playlist, not a second video transfer.
                        byte[]? sample=clock.NeedsSample(item,false)?
                            await ClockSample(client,item,headers,pacer,limit.Token).ConfigureAwait(false):null;
                        clock.Accepted(item,false,sample??[]);last=item.Sequence;
                    }
                    progress(Interlocked.Read(ref counter.Bytes),null);
                    if(gap || captions?.IsCompleted==true)break;
                }
                if(videoLines.Contains("#EXT-X-ENDLIST")){counter.Boundary="end-list";break;}
                await Task.Delay(ReloadDelay(videoLines),limit.Token).ConfigureAwait(false);
                int retries=0;
                while(true)
                {
                    try
                    {
                        (videoUri,videoLines)=await Playlist(client,manifest.Video.Uri,limit.Token,headers,refresh:true).ConfigureAwait(false);
                        if(counter.Boundary=="provider-cooldown")counter.Boundary=null;
                        break;
                    }
                    catch(Exception error) when(!limit.IsCancellationRequested && retries<3 &&
                        error is (HttpRequestException or IOException))
                    {
                        retries++;
                        TimeSpan delay=TimeSpan.FromSeconds(Math.Min(8,1<<retries));
                        if(error is ProviderFailureException retryProvider && retryProvider.Failure.RetryAt is {} retryAt)
                        {
                            var retry=retryAt-DateTimeOffset.UtcNow;
                            if(retry>delay)delay=retry;
                            counter.Boundary="provider-cooldown";
                        }
                        // Cancellation of the bounded capture also interrupts
                        // a long provider-mandated cooldown.
                        await Task.Delay(delay>duration?duration:delay,limit.Token).ConfigureAwait(false);
                    }
                }
            }
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested && limit.IsCancellationRequested)
        {
            if(counter.Boundary=="provider-cooldown")feed.Progress(generation,"partial",missing:1);
        }
        catch(Exception error)when(!token.IsCancellationRequested && clock?.Time.Origin!=null &&
            error is IOException or HttpRequestException or FormatException)
        {
            feed.Progress(generation,"partial",missing:1);
            counter.Boundary="playlist-interrupted";
        }
        finally
        {
            clock?.Finish();
            try
            {
                if(captions!=null && !token.IsCancellationRequested)
                {
                    try{await captions.WaitAsync(TimeSpan.FromSeconds(8),token).ConfigureAwait(false);}
                    catch(Exception error)when(!token.IsCancellationRequested && error is TimeoutException or IOException or
                        HttpRequestException or FormatException or OperationCanceledException)
                    {feed.Progress(generation,"partial",missing:1);}
                }
            }
            finally
            {
                await captionLifetime.CancelAsync().ConfigureAwait(false);
                if(captions!=null)await captions.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        token.ThrowIfCancellationRequested();
        var status=feed.Status;
        if(clock==null || clock.Time.Origin==null || status.Segments==0)
            throw new IOException(I18n.Diagnostic("No chronologically assigned live subtitle segments were received within the selected recording period.", "e3dabcf439bd"));
        var mediaClock=clock.Time;
        long clipEnd=Math.Min(mediaClock.DurationMs,(long)duration.TotalMilliseconds);
        string? text=feed.RecordingText(clipEnd);
        if(clipEnd<=0)throw new IOException(I18n.Diagnostic("The live subtitles do not have valid media time.", "c46cf18ba7e9"));
        string result=status.Gaps>0 || status.State is "partial" or "unsupported" or "limit"?"standalone-partial":
            text==null?"empty":"standalone";
        await File.WriteAllTextAsync(staging,text??"WEBVTT\n\n",new UTF8Encoding(false),token).ConfigureAwait(false);
        counter.Boundary??="recording-limit";counter.Publish();
        long bytes=new FileInfo(staging).Length;progress(bytes,bytes);
        DateTimeOffset? from=mediaClock.ProgrammeTimeReliable?mediaClock.ProgrammeStart:null;
        DateTimeOffset? until=from?.AddMilliseconds(clipEnd);
        return new(subtitle.Info.OutputName,subtitle.Info with
        {
            LiveSubtitleStatus=result,LiveSubtitleGaps=status.Gaps,SubtitleSegments=status.Segments,
            SubtitleAlignment="live-media-clock",CapturedFrom=from,CapturedUntil=until,CaptureClock="sampled-video-clock",
            Duration=TimeSpan.FromMilliseconds(clipEnd)
        });
    }
    private static async Task<byte[]> ClockSample(HttpClient client,MediaSegment segment,DownloadHttpHeaders? headers,
        DownloadPacer? pacer,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response=await GetSegment(client,segment,timeout.Token,headers).ConfigureAwait(false);
        if(ProviderFailureException.HasCooldown(response))
            throw new ProviderFailureException(ProviderFailureException.Http(response,accountApi:false));
        response.EnsureSuccessStatusCode();
        long? declared=SegmentLength(response,segment);
        int maximum=(int)Math.Min(declared??2*1024*1024,2*1024*1024);
        if(maximum<=0)throw new IOException(I18n.Diagnostic("The HLS media segment is empty.", "78e9dfd1b79b"));
        byte[] sample=new byte[maximum];int received=0;
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        while(received<maximum)
        {
            int count=await stream.ReadAsync(sample.AsMemory(received),timeout.Token).ConfigureAwait(false);
            if(count==0)break;
            received+=count;
            if(pacer!=null)await pacer.Pace(count,timeout.Token).ConfigureAwait(false);
        }
        if(declared.HasValue && received<Math.Min(declared.Value,maximum))throw new IOException(I18n.Diagnostic("Incomplete media time test.", "84a1e894db3a"));
        if(segment.Key==null)return sample.AsSpan(0,received).ToArray();
        byte[] key=await ReadKey(client,segment.Key.Address,timeout.Token,headers).ConfigureAwait(false);
        try
        {
            using var cipher=Aes.Create();cipher.Key=key;
            int aligned=received&~15;
            return aligned==0?[]:cipher.DecryptCbc(sample.AsSpan(0,aligned),SegmentIv(segment),PaddingMode.None);
        }
        finally{CryptographicOperations.ZeroMemory(key);}
    }
}
