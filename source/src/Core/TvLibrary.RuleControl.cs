using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TvRuleChange(string Match,string Phrase,string Route,string? Source=null,string? Station=null,
    int Before=0,int After=0,bool SkipRepeat=false,string[]? Languages=null,
    DayOfWeek? Weekday=null,int? Season=null,int? Episode=null,int Priority=5,bool SkipExisting=true,
    int MaximumMiB=0,int RetentionDays=0,string? Id=null,string? Revision=null,bool Confirm=false,
    string AudioMode="",bool RequireSubtitles=false,string SubtitleLanguage="",bool RequireAudioDescription=false,
    bool RequireHearingImpaired=false,bool TryAlternativeOnFailure=false,bool ContinueAfterInterruption=false,
    string Scope="favorites",string[]? SourceIds=null,bool AllowLocalTuners=false);
public sealed record TvRuleChangeReview(TvRecordingRule Rule,string Revision,bool New);
public sealed record TvRuleStateChange(string Id,bool? Enabled,string Revision,bool Confirm);
public sealed record TvRuleStateView(TvRecordingRule Rule,string Revision);

public static partial class TvLibrary
{
    private static string RuleRevision<T>(T value)=>Hash(JsonSerializer.Serialize(value,Storage.Json));

    public static TvRuleStateView[] RuleStates()
    {
        lock(Gate)
        {
            var config=Read();
            return config.Rules.Values.OrderBy(r=>r.Phrase,StringComparer.CurrentCultureIgnoreCase)
                .Select(rule=>new TvRuleStateView(rule,RuleRevision(new{Profile=Storage.Root,Rule=rule}))).ToArray();
        }
    }

    private static TvRuleChangeReview ReviewRuleChange(TvConfig config,TvRuleChange change)
    {
        if(change.Phrase==null || change.Route==null || change.Languages is {Length:>8} ||
            change.Languages?.Any(code=>string.IsNullOrWhiteSpace(code) || code.Length>35 ||
                code.Any(c=>!(char.IsAsciiLetter(c) || c is '-' or '_')))==true ||
            (change.Source==null)!=(change.Station==null))
            throw new FormatException(I18n.Diagnostic("Check titles, languages and sender data.", "a8c4b6cd0f1d"));
        TvStation? station=null;
        if(change.Station!=null)
            station=Stations(change.Source).FirstOrDefault(s=>s.Id==change.Station && s.SourceId==change.Source)
                ??throw new FormatException(I18n.Diagnostic("The selected channel is not in the active source list.", "25e0caf84890"));
        else if(change.Scope=="favorites"&&config.Favorites.Count==0)
            throw new FormatException(I18n.Diagnostic("First mark at least one transmitter as a favorite.", "cd8800055788"));
        TvRecordingRule? previous=null;
        if(change.Id!=null && !config.Rules.TryGetValue(change.Id,out previous))
            throw new FormatException(I18n.Diagnostic("The recording rule has already been removed.", "5833fa1e4608"));
        var draft=DraftRule(change.Match,change.Phrase,station,change.Route,change.Before,change.After,change.SkipRepeat,
            string.Join(",",change.Languages??[]),change.Weekday,change.Season,change.Episode,change.Priority,
            change.SkipExisting,change.MaximumMiB,change.RetentionDays,change.AudioMode,change.RequireSubtitles,
            change.SubtitleLanguage,change.RequireAudioDescription,change.RequireHearingImpaired,change.TryAlternativeOnFailure,
            change.ContinueAfterInterruption,change.Scope,change.SourceIds,change.AllowLocalTuners) with
        {
            Id=previous?.Id??"",Enabled=previous?.Enabled??true
        };
        if(draft.Scope=="sources"&&draft.SourceIds!.Any(id=>Resolve(config,id).Kind=="EPG"))
            throw new FormatException(I18n.Diagnostic("Select a channel list and not a pure program guide for the rule.", "dd94986f2d07"));
        string revision=RuleRevision(new{Profile=Storage.Root,Previous=previous,Draft=draft,
            Favorites=change.Station==null&&change.Scope=="favorites"?config.Favorites.Order(StringComparer.Ordinal).ToArray():null,
            Sources=change.Station==null&&change.Scope=="sources"?draft.SourceIds!.Select(id=>Resolve(config,id)).ToArray():null});
        return new(draft,revision,previous==null);
    }

    public static TvRuleChangeReview PreviewRuleChange(TvRuleChange change)
    {
        lock(Gate)return ReviewRuleChange(Read(),change);
    }

    internal static TvRecordingRule ApplyRuleChange(TvRuleChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var review=ReviewRuleChange(config,change);
            if(!change.Confirm || review.Revision!=change.Revision)
                throw new FormatException(I18n.Diagnostic("Re-examine and confirm the admission rule.", "c251d48aa8d8"));
            var previous=change.Id!=null?config.Rules[change.Id]:null;
            return SaveRule(review.New?review.Rule with{Id=Guid.NewGuid().ToString("N")}:review.Rule,previous);
        }
    }

    internal static object ApplyRuleState(TvRuleStateChange change)
    {
        lock(Gate)
        {
            var config=Read();
            if(!config.Rules.TryGetValue(change.Id,out var current) ||
                !change.Confirm || change.Revision!=RuleRevision(new{Profile=Storage.Root,Rule=current}))
                throw new FormatException(I18n.Diagnostic("Retrieve the current recording rule and confirm the change.", "2b84667e72c6"));
            ChangeRule(change.Id,change.Enabled);
            return new{change.Id,Removed=change.Enabled==null,change.Enabled};
        }
    }
}

public sealed partial class Engine
{
    public TvRecordingRule SaveReviewedBroadcastRule(TvRuleChange change)
    {
        lock(gate)
        {
            if(change.Route!=TunerConfig.Route && !DownloadCandidates().Any(p=>p!=null && p.Id==change.Route))
                throw new FormatException(I18n.Diagnostic("For the rule, choose an available protected tunnel.", "7c59e7848929"));
            return TvLibrary.ApplyRuleChange(change);
        }
    }
    public object ChangeReviewedBroadcastRule(TvRuleStateChange change)
    {
        lock(gate)return TvLibrary.ApplyRuleState(change);
    }
}
