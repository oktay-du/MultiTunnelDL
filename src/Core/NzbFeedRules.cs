using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// A desktop-only form contains the feed URL. IPC and automation get NzbFeedStatus instead.
public sealed record NzbFeedOptions(string Name,string Indexer,string Url,string Include,string Exclude,
    int Minutes=15,bool SkipBacklog=true,bool PauseNew=false,int Priority=0,string Category="",
    bool CategoryFromFeed=false,bool Enabled=false);

public sealed record NzbFeedStatus(string Id,bool Enabled,int Minutes,bool Baseline,DateTimeOffset? Checked,
    int Matched,int Ignored,int Added,string? Problem,DateTimeOffset? RetryAfter);
public sealed record NzbFeedRecord(NzbFeedOptions Settings,string Route,string SourceStamp,
    NzbFeedStatus Status,string[] Seen,string RouteStamp="");
public sealed record NzbFeedPreview(int Matches,int Ignored,int Pending,string[] Titles);
internal sealed record NzbFeedBatch(SearchHit[] Matched,SearchHit[] Pending,string[] Mark,int Ignored);

public static class NzbFeedRules
{
    public static NzbFeedOptions Template()=>new("New NCBs","","","","");
    public static WeeklyQueueWindow[] NightWindows()=>Enumerable.Range(1,7).Select(day=>
        new WeeklyQueueWindow((DayOfWeek)(day%7),new(20,0),new(8,0))).ToArray();

    public static object Templates()=>new {
        Feed=new { Values=Template(), CategorySource="NzbFile", CertificateVerification="strict", Extensions=Array.Empty<string>() },
        Schedule=new { Pause="08:00", Resume="20:00", Weekdays="1-7", PauseActive=true,
            Windows=NightWindows().Select(w=>w.ToString()).ToArray() },
        Commented=true, Enabled=false
    };

    internal static string Stamp(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    internal static bool PublicUrl(Uri uri)=>Engine.PublicPluginUrl(uri)&&uri.Fragment.Length==0 &&
        uri.UserInfo.Length==0 && !Engine.IsOnion(uri.IdnHost) && !uri.IdnHost.EndsWith(".i2p",StringComparison.OrdinalIgnoreCase);
    internal static Uri Address(string value)
    {
        if(value.Length is 0 or >8192 || value.Any(char.IsControl)||
            !Uri.TryCreate(value,UriKind.Absolute,out var uri)||!PublicUrl(uri))
            throw new FormatException(I18n.Diagnostic("Specify a public HTTPS feed address without user info or fragment.", "be3f8a8d304e"));
        return uri;
    }

    internal static NzbFeedOptions Validate(NzbFeedOptions o)
    {
        var clean=o with {
            Name=o.Name.Trim(), Indexer=o.Indexer.Trim(), Url=o.Url.Trim(), Include=o.Include.Trim(),
            Exclude=o.Exclude.Trim(), Category=o.Category.Trim()
        };
        if(clean.Name.Length is 0 or >80 || clean.Indexer.Length>128 || clean.Include.Length>240 ||
           clean.Exclude.Length>240 || clean.Minutes is <5 or >1440 || clean.Priority is <-3 or >3 ||
           new[]{clean.Name,clean.Indexer,clean.Include,clean.Exclude}.Any(s=>s.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Check name, search terms, priority (−3 to 3) or interval (5 to 1440 minutes).", "c8bc6814ce06"));
        if((clean.Indexer.Length==0)==(clean.Url.Length==0))
            throw new FormatException(I18n.Diagnostic("Either select an indexer or enter an HTTPS feed address.", "034f61c5dcf2"));
        if(clean.Url.Length!=0) Address(clean.Url);
        if(clean.Include.Length==0 && (o.Enabled || clean.Indexer.Length!=0))
            throw new FormatException(I18n.Diagnostic("For index search and automatic downloads, a search term is required.", "b58fcfe40984"));
        if(clean.Category.Length!=0)clean=clean with { Category=ContentCategories.NormalizeCategory(clean.Category) };
        return clean;
    }

    internal static bool RetainHistory(NzbFeedRecord before,NzbFeedOptions next,string stamp)=>
        before.SourceStamp==stamp && before.Settings.Indexer==next.Indexer &&
        before.Settings.Include==next.Include && before.Settings.Exclude==next.Exclude;

    private static string ItemKey(SearchHit item) => Stamp(item.Link);

    internal static NzbFeedBatch Select(NzbFeedRecord rule,IEnumerable<SearchHit> hits,Uri origin)
    {
        var o=rule.Settings;
        string[] include=o.Include.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        string[] exclude=o.Exclude.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var eligible=hits.Take(500).Where(h=>h.Kind=="nzb" && h.Title.Length is >0 and <=1024 && !h.Title.Any(char.IsControl) &&
            Uri.TryCreate(h.Link,UriKind.Absolute,out var target) && PublicUrl(target) &&
            origin.IdnHost.Equals(target.IdnHost,StringComparison.OrdinalIgnoreCase) && origin.Port==target.Port &&
            include.All(term=>h.Title.Contains(term,StringComparison.OrdinalIgnoreCase)) &&
            !exclude.Any(term=>h.Title.Contains(term,StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(ItemKey).ToArray();
        if(!rule.Status.Baseline && o.SkipBacklog)
            return new(eligible,[],eligible.Select(ItemKey).ToArray(),eligible.Length);
        var known=rule.Seen.ToHashSet(StringComparer.Ordinal);
        var fresh=eligible.Where(item=>!known.Contains(ItemKey(item))).Take(24).ToArray();
        return new(eligible,fresh,fresh.Select(ItemKey).ToArray(),0);
    }

    internal static NzbFeedRecord Success(NzbFeedRecord rule,NzbFeedBatch batch,int added,DateTimeOffset now)=>
        rule with {
            Status=rule.Status with { Baseline=true, Checked=now, Matched=batch.Matched.Length,Ignored=batch.Ignored,
                Added=added,Problem=null,RetryAfter=null },
            Seen=batch.Mark.Concat(rule.Seen).Distinct(StringComparer.Ordinal).Take(2048).ToArray()
        };

    internal static bool Due(NzbFeedStatus rule,DateTimeOffset now)=>rule.Enabled &&
        !(rule.RetryAfter>now) && (rule.Checked==null||now-rule.Checked.Value>=TimeSpan.FromMinutes(rule.Minutes));
}
