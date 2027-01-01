namespace MultiTunnelDL.Core;

public sealed record BroadcastTimeChange(string Id,DateTimeOffset Start,DateTimeOffset End,int? Priority=null,
    string? Revision=null,bool Confirm=false);
public sealed record BroadcastTimeReview(string Id,string Name,DateTimeOffset PreviousStart,DateTimeOffset PreviousEnd,
    DateTimeOffset Start,DateTimeOffset End,int Priority,bool CanChange,string[] Conflicts,string Revision);

public sealed partial class Engine
{
    private static bool MayAdjustRecording(DownloadItem job,DateTimeOffset now)=>
        job.Recording is {RadioClip:false} recorded && recorded.Start>now && job.Status is "Waiting" or "Paused" &&
        job.Bytes==0 && job.File=="" && job.CompletedAt==null;

    private static BroadcastTimeReview ReviewRecordingTime(State state,BroadcastTimeChange change)
    {
        TvLibrary.Require();
        var task=state.Jobs.FirstOrDefault(j=>j.Id==change.Id && j.Recording!=null)
            ??throw new FormatException(I18n.Diagnostic("Recording not found.", "edbdcec98d86"));
        var recording=task.Recording!;
        var now=DateTimeOffset.UtcNow;
        if(change.End<=change.Start || change.Start<now || change.End-change.Start>TimeSpan.FromDays(1) ||
            change.Start>now.AddDays(60) || change.Priority is <0 or >9)
            throw new FormatException(I18n.Diagnostic("Check future recording window up to a maximum of 24 hours and priority.", "8ba1dfd035f0"));
        var conflicts=state.Jobs.Where(j=>j.Id!=task.Id && j.Recording is {} other &&
            ((other.Station==recording.Station && other.Start==change.Start && other.Track==recording.Track &&
             other.AudioName==recording.AudioName&&other.StreamSelection?.Identity==recording.StreamSelection?.Identity) ||
            j.Status is not ("Finished" or "Error") &&
            RecordingManager.Conflicts(other,recording.Station,recording.Track,change.Start,change.End,recording.AudioName,recording.StreamSelection)))
            .Select(j=>j.Id).Concat(RecordingManager.CapacityConflicts(state,recording.Source,
                recording.Route==TunerConfig.Route?RecordingManager.TunerDevice(task):null,change.Start,change.End,task.Id))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        bool available=MayAdjustRecording(task,now);
        int priority=change.Priority??task.Priority;
        string revision=BroadcastRevision(new{Profile=Storage.Root,task.Id,task.Status,task.File,task.Bytes,Recording=recording,
            PreviousPriority=task.Priority,Start=change.Start.UtcTicks,End=change.End.UtcTicks,Priority=priority,Conflicts=conflicts,Available=available});
        return new(task.Id,recording.Label,recording.Start,recording.End,change.Start,change.End,priority,
            available && conflicts.Length==0,conflicts,revision);
    }

    public static BroadcastTimeReview SavedRecordingTime(BroadcastTimeChange change)=>ReviewRecordingTime(Storage.Read(),change);

    public BroadcastTimeReview PreviewRecordingTime(BroadcastTimeChange change)
    {
        lock(gate)return ReviewRecordingTime(state,change);
    }

    public BroadcastReschedule ApplyReviewedRecordingTime(BroadcastTimeChange change)
    {
        lock(gate)
        {
            var review=ReviewRecordingTime(state,change);
            if(!change.Confirm || change.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Re-examine and confirm the new period of inclusion.", "e20e141c23dd"));
            var task=state.Jobs.First(j=>j.Id==change.Id);
            if(!review.CanChange || running.ContainsKey(task.Id))
                throw new FormatException(I18n.Diagnostic("Only a job that has not yet been started without a time conflict can be postponed.", "18906c00b39d"));
            var previous=task.Recording!;
            string label=previous.Label;
            string oldTime=previous.Start.ToLocalTime().ToString(" yyyy-MM-dd HH-mm");
            int timestamp=label.LastIndexOf(oldTime,StringComparison.Ordinal);
            if(timestamp>=0)
                label=label[..timestamp]+change.Start.ToLocalTime().ToString(" yyyy-MM-dd HH-mm")+label[(timestamp+oldTime.Length)..];
            bool overlaps=previous.ProgrammeStart is {} begin && previous.ProgrammeEnd is {} end && change.Start<end && change.End>begin;
            bool complete=overlaps && change.Start<=previous.ProgrammeStart && change.End>=previous.ProgrammeEnd;
            var next=previous with
            {
                Start=change.Start,End=change.End,Label=SanitizeFileName(label),
                ProgrammeStart=overlaps?previous.ProgrammeStart:null,ProgrammeEnd=overlaps?previous.ProgrammeEnd:null,
                WorkKey=overlaps?previous.WorkKey:null,EditionKey=complete?previous.EditionKey:null,AiringKey=overlaps?previous.AiringKey:null,
                SharedAiringKey=overlaps?previous.SharedAiringKey:null
            };
            var replacement=task with{Recording=next,NotBefore=change.Start,Priority=review.Priority};
            int index=state.Jobs.IndexOf(task);
            var events=state.TaskEvents.ToArray();
            long sequence=state.TaskEventSequence;
            state.Jobs[index]=replacement;
            TaskEvent(replacement,"rescheduled");
            try{Storage.Save(state);}
            catch
            {
                state.Jobs[index]=task;state.TaskEvents.Clear();state.TaskEvents.AddRange(events);state.TaskEventSequence=sequence;
                throw;
            }
            return new(task.Id,next.Start,next.End);
        }
    }
}
