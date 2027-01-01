namespace MultiTunnelDL.Core;

public sealed record BroadcastContinuationRequest(string Id,DateTimeOffset? Start=null,string? Revision=null,bool Confirm=false);
public sealed record BroadcastContinuationReview(string Id,string Name,DateTimeOffset Start,DateTimeOffset End,int PartNumber,
    bool CanContinue,string[] Conflicts,string Revision,string? Reason=null);
public sealed record BroadcastContinuationReceipt(string OriginalId,string ContinuedId,int PartNumber,DateTimeOffset Start,DateTimeOffset End);
internal sealed class BroadcastSignalEndedException():IOException(I18n.Diagnostic("The recording ended before the selected time, and the received part is retained.", "a765f671afc8"));

public sealed partial class Engine
{
    private static bool CanContinueRecording(DownloadItem job,DateTimeOffset now)=>job.Recording is {RadioClip:false} rec &&
        job.Status is ("Paused" or "Error") && rec.Start<=now && rec.End>now.AddSeconds(30) && rec.PartNumber<32 &&
        job.BroadcastContinuationId==null && RecordingRetryAt(job)<rec.End.AddSeconds(-30);
    private static DateTimeOffset RecordingRetryAt(DownloadItem job)=>new[]{
        job.Failure?.RetryAt??DateTimeOffset.MinValue,job.HlsAttempts?.LastOrDefault()?.RetryAt??DateTimeOffset.MinValue,
        job.DashLastAttempt?.RetryAt??DateTimeOffset.MinValue}.Max();

    private static BroadcastContinuationReview ReviewContinuation(State state,BroadcastContinuationRequest request)
    {
        TvLibrary.Require();
        var job=state.Jobs.FirstOrDefault(item=>item.Id==request.Id && item.Recording!=null)
            ??throw new FormatException(I18n.Diagnostic("Recording not found.", "edbdcec98d86"));
        var rec=job.Recording!;
        var now=DateTimeOffset.UtcNow;
        var retry=RecordingRetryAt(job);
        var earliest=retry>now?retry:now;
        var start=request.Start??earliest;
        if(start<now.AddMinutes(-2) || start<retry || start>earliest.AddSeconds(5) || start<rec.Start || start>=rec.End)
            throw new FormatException(I18n.Diagnostic("Continuation must begin within the remaining recording time and after the provider wait time.", "4551f4d8b515"));
        string? reason=CanContinueRecording(job,now)?null:"This recording cannot be continued.";
        string? tuner=null;
        string? stamp=null;
        try
        {
            var station=TvLibrary.Station(rec.Source,rec.Station);
            if(rec.Route==TunerConfig.Route)
            {
                var target=TvLibrary.TunerEndpoint(rec.Source,rec.Station);
                tuner=target.Device.ToString();stamp=target.Stamp;
                if(target.Address.AbsoluteUri!=job.Url || target.Kind!=job.Kind || rec.TunerStamp!=null && stamp!=rec.TunerStamp)
                    reason="The original home network reception path has been changed.";
            }
            else if(!TvLibrary.PublicMedia(station.Url,out var address) || address.AbsoluteUri!=job.Url ||
                job.RequiredRoute!=rec.Route || rec.Route==DirectRoute || !state.Profiles.Any(profile=>profile.Id==rec.Route && profile.Enabled))
                reason="The originally confirmed sender address or protected route is no longer available.";
        }
        catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException)
        {reason="The stored transmitter source is no longer available.";}
        var conflicts=state.Jobs.Where(item=>item.Id!=job.Id && item.Recording is {} other &&
            item.Status is not ("Finished" or "Error") && RecordingManager.Conflicts(other,rec.Station,rec.Track,start,rec.End,rec.AudioName,rec.StreamSelection))
            .Select(item=>item.Id).Concat(RecordingManager.CapacityConflicts(state,rec.Source,tuner,start,rec.End,job.Id))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if(conflicts.Length>0)reason="The remaining recording time overlaps with an occupied receiving capacitance.";
        int part=Math.Max(1,rec.PartNumber)+1;
        if(part>32)reason="Too many successive receiving parts.";
        string revision=BroadcastRevision(new{Profile=Storage.Root,job.Id,job.Status,job.File,job.Bytes,Recording=rec,
            job.BroadcastContinuationId,job.BroadcastCaptureEnded,job.BroadcastCaptureClock,Start=start.UtcTicks,Retry=retry.UtcTicks,
            Conflicts=conflicts,Tuner=stamp,Reason=reason,Part=part});
        return new(job.Id,rec.Label,start,rec.End,part,reason==null,conflicts,revision,reason??(retry>now?
            "Continuation after the waiting period reported by the provider.":null));
    }
    public static BroadcastContinuationReview SavedBroadcastContinuation(BroadcastContinuationRequest request)=>
        ReviewContinuation(Storage.Read(),request);
    public BroadcastContinuationReview PreviewBroadcastContinuation(BroadcastContinuationRequest request)
    {
        lock(gate)return ReviewContinuation(state,request);
    }
    public BroadcastContinuationReceipt ContinueReviewedBroadcast(BroadcastContinuationRequest request)
    {
        lock(gate)
        {
            if(request.Start==null)throw new FormatException(I18n.Diagnostic("Take the proposed start from the recording preview.", "e2b2b9be1d9c"));
            var review=ReviewContinuation(state,request);
            if(!request.Confirm || request.Revision!=review.Revision || !review.CanContinue || running.ContainsKey(request.Id))
                throw new FormatException(review.Reason??I18n.Diagnostic("Re-examine the continuation and expressly confirm it.", "e14fa38290c5"));
            var parent=state.Jobs.First(item=>item.Id==request.Id);
            return CreateContinuation(parent,review);
        }
    }
    private BroadcastContinuationReceipt CreateContinuation(DownloadItem parent,BroadcastContinuationReview review)
    {
        var previous=parent.Recording!;
        string label=previous.Label;
        int oldPart=label.LastIndexOf(" (part of) ",StringComparison.Ordinal);
        if(previous.PartNumber>1 && oldPart>=0 && label.EndsWith(')'))label=label[..oldPart];
        var next=previous with
        {
            Start=review.Start,Label=SanitizeFileName(label[..Math.Min(label.Length,120)]+" (part of) "+review.PartNumber+")"),
            ContinuationOf=parent.Id,PartNumber=review.PartNumber,PreviousCapturedUntil=parent.BroadcastCaptureEnded,
            PreviousCaptureClock=parent.BroadcastCaptureClock??parent.HlsMedia?.CaptureClock??parent.DashMedia?.CaptureClock
        };
        string? folder=parent.File.Length>0?Path.GetDirectoryName(parent.File):parent.OutputFolder;
        if(!string.IsNullOrWhiteSpace(folder))folder=LocalShareFiles.ValidateLocalOutputDirectory(folder);
        _=Enqueue([parent.Url],previous.Route,parent.Kind,recording:next,priority:parent.Priority,
            continuationParent:parent,outputFolder:folder);
        return new(parent.Id,parent.BroadcastContinuationId!,review.PartNumber,review.Start,review.End);
    }
    private int ContinueInterruptedRecordings()
    {
        lock(gate)
        {
            if(!started || state.QueueHeld || !BackgroundNetworkEnabled || LocalUsers.Locked || lifetime.IsCancellationRequested)return 0;
            var now=DateTimeOffset.UtcNow;
            var eligible=state.Jobs.Where(item=>item.Recording is {ContinueAfterInterruption:true,PartNumber:<4} rec &&
                CanContinueRecording(item,now) && !item.BroadcastManualStop && !running.ContainsKey(item.Id) &&
                item.BroadcastInterruptedAt is {} at && at<=now.AddSeconds(-10) &&
                RecordingRetryAt(item)<=now &&
                item.BroadcastInterruption is ("restart" or "app-ended" or "schedule" or "period-change" or "vpn-lost" or "signal-lost" or "provider-cooldown") &&
                !(rec.TryAlternativeOnFailure && item.BroadcastInterruption=="signal-lost"))
                .OrderByDescending(item=>item.Priority).ThenBy(item=>item.Recording!.End).Take(8).ToArray();
            int added=0;
            foreach(var item in eligible)
            {
                try
                {
                    var review=ReviewContinuation(state,new(item.Id));
                    if(review.CanContinue){CreateContinuation(item,review);added++;}
                }
                catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){}
            }
            return added;
        }
    }
}
