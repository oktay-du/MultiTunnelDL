using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Dash
{
    internal sealed record CaptionRendition(BroadcastCaptionTrack View,string Key,Track Track);
    private static bool IsCaptionCodec(string? codec)=>codec?.ToLowerInvariant() is "wvtt" or "stpp" or
        "stpp.ttml" or "stpp.ttml.etd1" or "stpp.ttml.im1t" or "stpp.ttml.im2t" or "stpp.ttml.im1i" or "stpp.ttml.im2i";
    private static bool IsFragmentedCaption(Track track)=>track.Info.MimeType=="application/mp4" && IsCaptionCodec(track.Info.Codecs);
    private const int MaximumCaptionSegmentBytes=8*1024*1024;
    private static bool IsImageCaption(Track track)=>track.Info.Codecs?.ToLowerInvariant() is "stpp.ttml.im1i" or "stpp.ttml.im2i";
    private static bool IsTtml(Track track)=>track.Info.Codecs?.StartsWith("stpp",StringComparison.OrdinalIgnoreCase)==true;

    private static CaptionRendition[] ReadCaptionTracks(Uri address,Representation[] representations,TimeSpan? duration,TimeSpan? from)
    {
        List<CaptionRendition> result=[];
        foreach(var selection in representations.Where(item=>item.FragmentedCaption).GroupBy(item=>item.AudioSelection,StringComparer.Ordinal).Take(32))
        {
            var item=selection.OrderByDescending(rep=>rep.Bandwidth).First();
            try
            {
                var track=ReadTrack(address,item,duration,from);
                _=Timed(track);
                result.Add(new(new(result.Count+1,item.Label??item.Language??"Subtitles "+(result.Count+1),item.Language,
                    item.Main,item.ForcedSubtitle,item.HearingImpaired,IsImageCaption(track)),selection.Key,track));
            }
            catch(Exception error) when(error is FormatException or OverflowException or ArgumentException){}
        }
        return result.ToArray();
    }

    private static string CaptionWebVtt(IEnumerable<BroadcastCaptionCue> cues)
    {
        var output=new StringBuilder(); CaptionTextVtt.Header(output,cues);
        foreach(var cue in cues.Where(cue=>cue.Image==null).Distinct().OrderBy(item=>item.Start).ThenBy(item=>item.End))
        {
            if(cue.End<=0 || cue.End<=cue.Start)continue;
            output.Append(FormatWebVttTime(TimeSpan.FromMilliseconds(Math.Max(0,cue.Start)))).Append(" --> ")
                .Append(FormatWebVttTime(TimeSpan.FromMilliseconds(cue.End)));
            CaptionTextVtt.Write(output,cue);
            if(output.Length>MaximumManifestBytes)throw new IOException(I18n.Diagnostic("The DASH subtitle file is too large.", "54763c7f1ee9"));
        }
        return output.ToString();
    }

    private sealed class CaptionWindow
    {
        private readonly object gate=new();
        private (BroadcastWindow? Manifest,long Start,long End,long Version,bool Verified,long Shift) value;
        private TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Update(BroadcastWindow current,long start,long end,bool verified,long shift)
        {
            lock(gate)
            {
                value=(current,start,end,value.Version+1,verified,shift);
                changed.TrySetResult();
                changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        internal (BroadcastWindow? Manifest,long Start,long End,long Version,bool Verified,long Shift,Task Changed) Current
        {
            get{lock(gate)return(value.Manifest,value.Start,value.End,value.Version,value.Verified,value.Shift,changed.Task);}
        }
    }

    private static int CaptionSelection(CaptionRendition[] tracks,string[]? preferred,string? language,bool any,
        bool preferHearingImpaired,bool requireHearingImpaired)
    {
        var sorted=tracks.Where(item=>!requireHearingImpaired || item.View.HearingImpaired)
            .OrderBy(item=>preferHearingImpaired && !item.View.HearingImpaired).ThenBy(item=>item.View.Forced)
            .ThenByDescending(item=>item.View.Default).ToArray();
        if(TvLibrary.Code(language) is {Length:>0} code)
            return sorted.FirstOrDefault(item=>TvLibrary.Code(item.View.Language)==code)?.View.Id??0;
        foreach(var candidate in preferred??[])
        {
            var match=sorted.FirstOrDefault(item=>TvLibrary.Code(item.View.Language)==TvLibrary.Code(candidate));
            if(match!=null)return match.View.Id;
        }
        return any?sorted.FirstOrDefault()?.View.Id??0:0;
    }

    private static async Task CaptureDashCaptions(HttpClient client,CaptionRendition[] initial,BroadcastCaptions feed,
        CaptionWindow clock,DownloadPacer? pacer,CancellationToken token)
    {
        long generation=-1,lastVersion=-1;
        long acceptedUntil=long.MinValue;
        IsoBmffTextTrack? parser=null;
        Segment? initialized=null;
        long initializedShift=long.MinValue;
        while(!token.IsCancellationRequested)
        {
            var selection=feed.Selection;
            var view=clock.Current;
            if(selection.Generation!=generation)
            {
                generation=selection.Generation;lastVersion=-1;acceptedUntil=long.MinValue;
                parser=null;initialized=null;initializedShift=long.MinValue;
            }
            if(selection.Id==0 || view.Manifest==null || view.Version==lastVersion)
            {
                await Task.WhenAny(selection.Changed,view.Changed).WaitAsync(token).ConfigureAwait(false);
                continue;
            }
            lastVersion=view.Version;
            if(!view.Verified)
            {
                feed.Progress(generation,acceptedUntil==long.MinValue?"clock-unavailable":"partial",
                    missing:acceptedUntil==long.MinValue?0:1);
                continue;
            }
            var selected=initial.FirstOrDefault(item=>item.View.Id==selection.Id);
            var current=view.Manifest.Plan.CaptionTracks.FirstOrDefault(item=>item.Key==selected?.Key);
            if(current==null){feed.Progress(generation,"partial",missing:1);continue;}
            using var attempt=CancellationTokenSource.CreateLinkedTokenSource(token);
            var work=Read(current,view.Start,view.End,view.Shift,attempt.Token);
            try
            {
                await Task.WhenAny(work,selection.Changed).WaitAsync(token).ConfigureAwait(false);
                if(!work.IsCompleted)await attempt.CancelAsync().ConfigureAwait(false);
                await work.ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(!token.IsCancellationRequested && !feed.IsCurrent(generation)){}
            catch(Exception error) when(error is FormatException or InvalidOperationException or OverflowException or DecoderFallbackException)
            {feed.Progress(generation,"unsupported",missing:1);}
            catch(Exception error) when(error is IOException or HttpRequestException)
            {feed.Progress(generation,"partial");}
            finally
            {
                await attempt.CancelAsync().ConfigureAwait(false);
                await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        async Task Read(CaptionRendition rendition,long start,long end,long shift,CancellationToken ct)
        {
            var track=rendition.Track;
            var segments=Timed(track,shift);
            var ready=segments.Where(item=>item.End>Math.Max(start,acceptedUntil) &&
                item.Start<end && item.End<=end+AlignmentTolerance).Take(128).ToArray();
            if(ready.Length==0)return;
            if(acceptedUntil!=long.MinValue && ready[0].Start>acceptedUntil+AlignmentTolerance)
                feed.Progress(generation,"partial",missing:1);
            if(parser==null || initializedShift!=shift || initialized?.Address!=track.Segments[0].Address || initialized?.Range!=track.Segments[0].Range)
            {
                parser=IsoBmffTextTrack.Parse(await Load(track.Segments[0],ct).ConfigureAwait(false),IsTtml(track));
                initialized=track.Segments[0];
                initializedShift=shift;
            }
            foreach(var item in ready)
            {
                ct.ThrowIfCancellationRequested();
                if(acceptedUntil!=long.MinValue && item.Start>acceptedUntil+AlignmentTolerance)
                    feed.Progress(generation,"partial",missing:1);
                var segment=item.Segment;
                var bytes=await Load(segment,ct).ConfigureAwait(false);
                var cues=parser.Read(bytes,segment.Range?.First??0,segment.PresentationOffset,segment.TimeScale,
                    item.Start-shift,item.End-shift,start-shift);
                if(!feed.Publish(generation,cues))return;
                acceptedUntil=item.End;
                feed.Progress(generation,"ready",addedSegments:1);
            }
        }

        async Task<byte[]> Load(Segment segment,CancellationToken ct)
        {
            using var data=new MemoryStream();
            await CopySegment(client,segment,data,new byte[65536],pacer,null,_=>{},ct,MaximumCaptionSegmentBytes).ConfigureAwait(false);
            return data.ToArray();
        }
    }
}
