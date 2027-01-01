using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TvReminder(string Id,string Source,string Station,string StationName,string Title,
    DateTimeOffset Start,DateTimeOffset End,int LeadMinutes,DateTimeOffset? Delivered=null,bool Missed=false,
    string? GuideRevision=null,bool NeedsReview=false);
public sealed record TvReminderChange(string Source,string Station,DateTimeOffset Start,int LeadMinutes=10,
    string? Id=null,string? Revision=null,bool Confirm=false);
public sealed record TvReminderReview(TvReminder Reminder,string Revision,bool New);
public sealed record TvReminderRemoval(string Id,string Revision,bool Confirm);

public static partial class TvLibrary
{
    private static string ReminderRevision(TvReminder reminder)=>Hash(JsonSerializer.Serialize(
        new{Profile=Storage.Root,Reminder=reminder},Storage.Json));

    private static string ReminderGuideRevision(TvConfig config,string source,string station,DateTimeOffset start)
    {
        string guide=EffectiveGuide(config,source,station);
        int correction=config.StationTimeCorrection.GetValueOrDefault(station,config.TimeCorrection.GetValueOrDefault(source));
        var raw=start.AddMinutes(-correction);
        string? key=config.GuideKeys.GetValueOrDefault(station);
        var choices=config.GuideChoices.Values.Where(choice=>choice.Guide==guide&&choice.Start==raw&&(key==null||choice.Channel==key))
            .OrderBy(choice=>choice.Channel,StringComparer.Ordinal).ToArray();
        return Hash(JsonSerializer.Serialize(new{Source=config.Updated.GetValueOrDefault(source),
            Guide=guide,GuideUpdated=config.Updated.GetValueOrDefault(guide),SourceEnabled=config.Enabled.Contains(source),
            GuideEnabled=config.Enabled.Contains(guide),Key=config.GuideKeys.GetValueOrDefault(station),
            Correction=correction,Choices=choices},
            Storage.Json));
    }

    public static TvReminderReview[] Reminders()
    {
        lock(Gate)return Read().Reminders.Values.OrderByDescending(r=>r.Delivered==null && !r.Missed)
            .ThenBy(r=>r.Start).Select(r=>new TvReminderReview(r,ReminderRevision(r),false)).ToArray();
    }

    private static TvReminderReview ReviewReminder(TvConfig config,TvReminderChange request)
    {
        if(request.LeadMinutes is <0 or >120)
            throw new FormatException(I18n.Diagnostic("The reminder time must be between 0 and 120 minutes.", "cbfd6224c2b6"));
        TvReminder? current=null;
        if(request.Id!=null && !config.Reminders.TryGetValue(request.Id,out current))
            throw new FormatException(I18n.Diagnostic("The memory has been removed.", "1848d97488c6"));
        var station=Stations(request.Source).FirstOrDefault(s=>s.SourceId==request.Source && s.Id==request.Station)
            ??throw new FormatException(I18n.Diagnostic("The transmitter is not active.", "95c89c23aad9"));
        var matches=Programme(request.Source,request.Station).Where(p=>p.Start==request.Start).Take(2).ToArray();
        if(matches.Length!=1 || matches[0].End<=DateTimeOffset.UtcNow)
            throw new FormatException(I18n.Diagnostic("Select a unique current or future broadcast.", "e73f9906605d"));
        var show=matches[0];
        if(show.ConflictCount>0&&!show.ConflictResolved)
            throw new FormatException(I18n.Diagnostic("First, select one of the conflicting EPG program variants.", "91f13c43e29b"));
        if(show.Start>DateTimeOffset.UtcNow.AddDays(60))
            throw new FormatException(I18n.Diagnostic("Memories are available for the next 60 days.", "90ca71e29ac2"));
        if(config.Reminders.Values.Any(r=>r.Id!=current?.Id && r.Source==request.Source && r.Station==request.Station &&
            r.Start==show.Start && r.Delivered==null && !r.Missed))
            throw new FormatException(I18n.Diagnostic("There is already an active memory for this program.", "d1d5f6c32422"));
        var draft=new TvReminder(current?.Id??"",station.SourceId,station.Id,station.Name,show.Caption,
            show.Start,show.End,request.LeadMinutes,GuideRevision:ReminderGuideRevision(config,station.SourceId,station.Id,show.Start));
        return new(draft,Hash(JsonSerializer.Serialize(new{Profile=Storage.Root,Current=current,Draft=draft,Show=show},
            Storage.Json)),current==null);
    }

    public static TvReminderReview PreviewReminder(TvReminderChange request)
    {
        lock(Gate)return ReviewReminder(Read(),request);
    }

    internal static TvReminder SaveReminder(TvReminderChange request)
    {
        lock(Gate)
        {
            var config=Read();
            var review=ReviewReminder(config,request);
            if(!request.Confirm || request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Reconfirm the current broadcast and reminder time.", "f54decd4f82c"));
            if(review.New && config.Reminders.Count>=512)
                throw new FormatException(I18n.Diagnostic("There are already 512 memories stored. Remove old memories.", "a03f07d5647c"));
            var reminder=review.New?review.Reminder with{Id=Guid.NewGuid().ToString("N")}:review.Reminder;
            config.Reminders[reminder.Id]=reminder;
            Save(config);
            return reminder;
        }
    }

    internal static object RemoveReminder(TvReminderRemoval request)
    {
        lock(Gate)
        {
            var config=Read();
            if(!request.Confirm || !config.Reminders.TryGetValue(request.Id,out var reminder) ||
                request.Revision!=ReminderRevision(reminder))
                throw new FormatException(I18n.Diagnostic("Re-select the current reminder and confirm the removal.", "dbdbd520842f"));
            config.Reminders.Remove(reminder.Id);
            Save(config);
            return new{request.Id,Removed=true};
        }
    }

    // Called only by the unlocked desktop. A CLI list is a read-only operation.
    internal static TvReminder[] TakeDueReminders(DateTimeOffset now)
    {
        lock(Gate)
        {
            var config=Read();
            var deliver=new List<TvReminder>();
            var snapshots=new Dictionary<string,TvSnapshot?>();
            TvSnapshot? Cached(string id)
            {
                if(!snapshots.TryGetValue(id,out var snapshot))
                {
                    if(snapshots.Count>=2)snapshots.Remove(snapshots.Keys.First());
                    snapshot=CatalogSnapshot(config,id,Storage.Root);
                }
                else snapshots.Remove(id);
                snapshots[id]=snapshot;
                return snapshot;
            }
            bool changed=false;
            foreach(var saved in config.Reminders.Values.Where(r=>r.Delivered==null && !r.Missed &&
                r.Start<=now.AddHours(6)).OrderBy(r=>EffectiveGuide(config,r.Source,r.Station),StringComparer.Ordinal)
                .ThenBy(r=>r.Source,StringComparer.Ordinal).ToArray())
            {
                var reminder=saved;
                string revision=ReminderGuideRevision(config,reminder.Source,reminder.Station,reminder.Start);
                if(revision!=reminder.GuideRevision)
                {
                    reminder=RetimeReminder(config,reminder,revision,Cached);
                    config.Reminders[reminder.Id]=reminder;
                    changed=true;
                }
                if(now>=reminder.End)
                {
                    config.Reminders[reminder.Id]=reminder with{Missed=true};
                    changed=true;
                }
                else if(!reminder.NeedsReview && now>=reminder.Start.AddMinutes(-reminder.LeadMinutes))
                {
                    var delivered=reminder with{Delivered=now};
                    config.Reminders[reminder.Id]=delivered;
                    deliver.Add(delivered);
                    changed=true;
                }
            }
            if(changed)Save(config);
            return deliver.OrderBy(r=>r.Start).ToArray();
        }
    }

    private static TvReminder RetimeReminder(TvConfig config,TvReminder reminder,string revision,Func<string,TvSnapshot?> cached)
    {
        string guide=EffectiveGuide(config,reminder.Source,reminder.Station);
        var line=config.Enabled.Contains(reminder.Source)?cached(reminder.Source)?.Stations.FirstOrDefault(s=>s.Id==reminder.Station):null;
        if(line==null || !config.Enabled.Contains(guide) || cached(guide) is not {} snapshot)
            return reminder with{GuideRevision=revision,NeedsReview=true};
        string key=config.GuideKeys.GetValueOrDefault(line.Id,line.GuideKey);
        int correction=config.StationTimeCorrection.GetValueOrDefault(line.Id,config.TimeCorrection.GetValueOrDefault(reminder.Source));
        var candidates=Shift(ResolvedProgrammes(config,snapshot).Where(p=>p.ChannelId==key),correction)
            .Where(p=>p.Caption==reminder.Title && (p.Start-reminder.Start).Duration()<=TimeSpan.FromMinutes(45))
            .OrderBy(p=>p.Start==reminder.Start?0:1).Take(3).ToArray();
        var exact=candidates.Where(p=>p.Start==reminder.Start).ToArray();
        var show=exact.Length==1?exact[0]:exact.Length==0 && candidates.Length==1?candidates[0]:null;
        if(show==null || show.ConflictCount>0&&!show.ConflictResolved || config.Reminders.Values.Any(r=>r.Id!=reminder.Id && r.Source==reminder.Source &&
            r.Station==reminder.Station && r.Start==show.Start && r.Delivered==null && !r.Missed))
            return reminder with{GuideRevision=revision,NeedsReview=true};
        return reminder with{StationName=line.Name,Start=show.Start,End=show.End,
            GuideRevision=ReminderGuideRevision(config,reminder.Source,reminder.Station,show.Start),NeedsReview=false};
    }
}
