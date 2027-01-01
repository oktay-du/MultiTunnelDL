using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record NoticePreferences(string[]? Events=null,string? QuietStart=null,string? QuietEnd=null);
public sealed record NoticeGroup(string Kind,int Count,string? TaskId);
public sealed record NoticeEntry(long Sequence,string TaskId,string Kind,DateTimeOffset At,string Mail);
public sealed record NoticeBatch(long Cursor,bool Gap,bool Quiet,NoticeGroup[] Groups);
public sealed record NoticeInbox(NoticePreferences Preferences,string[] Choices,long Latest,long Oldest,NoticeEntry[] Entries);
public sealed record NoticeDelivery(long Sequence,string Status,DateTimeOffset Updated);
internal sealed record NoticeAccount(string Server,string Address,string Secret,string Route);
public sealed record NoticeMailState(bool Configured,string? Route,NoticeDelivery[] Deliveries);
public sealed record NoticeMailAction(long Sequence,bool Confirm);

public sealed partial class Engine
{
    private static readonly string[] NoticeKinds=["queued","finished","failed","conflict","extracted","archive-error",
        "missing-source","vpn-lost","match","shared","imported"];

    public static string NoticeLabel(string kind)=>kind switch {
        "queued"=>"Farmed","finished"=>"Finished","failed"=>"Failed","conflict"=>"Name conflict",
        "extracted"=>"Unpacked","archive-error"=>"Unpacking failed","missing-source"=>"Source missing",
        "vpn-lost"=>"Tunnel interrupted","match"=>"Findings of hits","shared"=>"Released",
        "imported"=>"Import confirmed",_=>"Event"
    };

    private static string? NoticeKind(string name)=>name switch{
        "created" or "queued"=>"queued","archive-finished"=>"extracted",
        "archive-failed" or "archive-password"=>"archive-error",
        _=>NoticeKinds.Contains(name)?name:null
    };

    private static NoticePreferences NormalizeNotices(NoticePreferences input)
    {
        var events=(input.Events??NoticeKinds).Distinct().ToArray();
        if(events.Except(NoticeKinds).Any())throw new FormatException(I18n.Diagnostic("Unknown type of event.", "133e85ca381f"));
        if(string.IsNullOrWhiteSpace(input.QuietStart)&&string.IsNullOrWhiteSpace(input.QuietEnd))return new(events);
        if(!Clock(input.QuietStart,out var start)||!Clock(input.QuietEnd,out var end)||start==end)
            throw new FormatException(I18n.Diagnostic("Specify two different times (HH:mm) or leave them blank.", "b6fe7d5809dc"));
        return new(events,input.QuietStart,input.QuietEnd);
        static bool Clock(string? value,out TimeOnly result)=>TimeOnly.TryParseExact(value,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out result);
    }

    internal static bool IsQuiet(NoticePreferences options,DateTimeOffset at)
    {
        if(options.QuietStart is null || options.QuietEnd is null)return false;
        var local=TimeOnly.FromDateTime(at.DateTime);
        return local.IsBetween(TimeOnly.ParseExact(options.QuietStart,"HH:mm",CultureInfo.InvariantCulture),
            TimeOnly.ParseExact(options.QuietEnd,"HH:mm",CultureInfo.InvariantCulture));
    }

    public NoticePreferences ConfigureNotices(NoticePreferences input)
    {
        var clean=NormalizeNotices(input);
        lock(gate)
        {
            var before=state.Notices;
            state.Notices=clean;
            try{Storage.Save(state);}
            catch{state.Notices=before;throw;}
            return NormalizeNotices(clean);
        }
    }

    public string NoticeFolder(string id)
    {
        string path;
        lock(gate)path=CompletedMediaJob(id).File;
        string validated=LocalShareFiles.ValidatePath(path);
        return Directory.Exists(validated)?validated:Path.GetDirectoryName(validated)??throw new IOException("The destination folder is missing.");
    }

    public NoticeInbox Notices(bool subscribedOnly=false)
    {
        lock(gate)
        {
            var prefs=NormalizeNotices(state.Notices);
            var events=state.TaskEvents.Where(e=>NoticeKind(e.Event) is string kind && (!subscribedOnly || prefs.Events!.Contains(kind)))
                .Select(e=>new NoticeEntry(e.Sequence,e.Id,NoticeKind(e.Event)!,e.At,
                    state.NoticeDeliveries.LastOrDefault(r=>r.Sequence==e.Sequence)?.Status??"none")).ToArray();
            return new(prefs,[..NoticeKinds],state.TaskEventSequence,state.TaskEvents.FirstOrDefault()?.Sequence??0,events);
        }
    }

    // The caller owns the high-water mark. Quiet-time entries remain in history without a delayed notification burst.
    public NoticeBatch PendingNotices(long after,DateTimeOffset now)
    {
        if(after<0)throw new FormatException(I18n.Diagnostic("Invalid event counter.", "e49ab5f1b650"));
        lock(gate)
        {
            var prefs=state.Notices;
            bool muted=IsQuiet(prefs,now);
            long first=state.TaskEvents.FirstOrDefault()?.Sequence??0;
            var items=state.TaskEvents.Where(e=>e.Sequence>after && !muted && !IsQuiet(prefs,e.At.ToLocalTime()))
                .Select(e=>(e.Id,Kind:NoticeKind(e.Event))).Where(e=>e.Kind!=null && (prefs.Events??NoticeKinds).Contains(e.Kind))
                .Distinct().GroupBy(e=>e.Kind!).Select(g=>new NoticeGroup(g.Key,g.Count(),g.Count()==1?g.First().Id:null)).ToArray();
            return new(state.TaskEventSequence,first>after && first-after>1 || after>state.TaskEventSequence,muted,items);
        }
    }

    private void SaveWithNotice(DownloadItem job,string? kind)
    {
        if(kind==null){Storage.Save(state);return;}
        var seq=state.TaskEventSequence;
        var first=state.TaskEvents.Count>=TaskEventLimit?state.TaskEvents[0]:null;
        TaskEvent(job,kind);
        try{Storage.Save(state);}
        catch
        {
            state.TaskEvents.RemoveAt(state.TaskEvents.Count-1);
            if(first!=null)state.TaskEvents.Insert(0,first);
            state.TaskEventSequence=seq;
            throw;
        }
    }
}
