namespace MultiTunnelDL.Core;

public sealed record TvGuideFallback(string Guide,string Key,int Correction=0);
public sealed record TvGuideFallbackView(string Source,string Station,string Name,string Primary,
    TvGuideFallback[] Fallbacks,TvGuideOption[] Options);
public sealed record TvGuideFallbackChange(string Source,string Station,TvGuideFallback[] Fallbacks,
    string? Revision=null,bool Confirm=false);
public sealed record TvGuideFallbackReview(TvGuideFallbackView Current,TvGuideFallback[] Proposed,
    TvProgramme[] Preview,string Revision);

public static partial class TvLibrary
{
    // Reuse decoded guide data and corrected channel schedules across stations.
    private sealed class GuideReadContext(TvConfig config,string root)
    {
        private readonly Dictionary<string,ILookup<string,TvProgramme>> guides=new(StringComparer.Ordinal);
        private readonly Dictionary<(string Guide,string Key,int Correction,bool Fallback),TvProgramme[]> schedules=new();
        private TvProgramme[] Read(string guide,string key,int correction,bool fallback)
        {
            if(key.Length==0||!config.Enabled.Contains(guide))return [];
            var identity=(guide,key,correction,fallback);
            if(schedules.TryGetValue(identity,out var cached))return cached;
            if(!guides.TryGetValue(guide,out var lookup))
            {
                var snapshot=CatalogSnapshot(config,guide,root);
                var rows=snapshot==null?[]:ResolvedProgrammes(config,snapshot);
                guides[guide]=lookup=rows.ToLookup(x=>x.ChannelId,StringComparer.Ordinal);
            }
            schedules[identity]=cached=Shift(lookup[key],correction).OrderBy(p=>p.Start)
                .Select(row=>row with{GuideSource=guide,GuideFallback=fallback,GuideCorrection=correction}).ToArray();
            return cached;
        }

        internal TvProgramme[] ForStation(string source,string station,string defaultKey,
            TvGuideFallback[]? replacement=null)
        {
            string guide=EffectiveGuide(config,source,station);
            string key=config.GuideKeys.GetValueOrDefault(station,defaultKey);
            int correction=config.StationTimeCorrection.GetValueOrDefault(station,config.TimeCorrection.GetValueOrDefault(source));
            var primary=Read(guide,key,correction,false);
            var fallbacks=replacement??config.GuideFallbacks.GetValueOrDefault(station)??[];
            if(fallbacks.Length==0)return primary;
            var combined=new List<TvProgramme>(primary);
            var coverage=Coverage(primary);
            foreach(var alternate in fallbacks.Take(8))
            {
                if(alternate.Guide==guide)continue;
                var additions=Read(alternate.Guide,alternate.Key,alternate.Correction,true)
                    .Where(row=>!Overlaps(coverage,row)).ToArray();
                if(additions.Length==0)continue;
                combined.AddRange(additions);
                coverage=Coverage(combined);
            }
            return combined.OrderBy(row=>row.Start).ThenBy(row=>row.End).ToArray();
        }

        private static (long Start,long End)[] Coverage(IEnumerable<TvProgramme> programmes)
        {
            var result=new List<(long Start,long End)>();
            foreach(var row in programmes.Where(row=>row.End>row.Start).OrderBy(row=>row.Start))
            {
                long start=row.Start.UtcTicks,end=row.End.UtcTicks;
                if(result.Count==0||start>result[^1].End)result.Add((start,end));
                else if(end>result[^1].End)result[^1]=(result[^1].Start,end);
            }
            return result.ToArray();
        }
        private static bool Overlaps((long Start,long End)[] coverage,TvProgramme row)
        {
            long start=row.Start.UtcTicks,end=row.End.UtcTicks;
            if(end<=start)return true;
            int lo=0,hi=coverage.Length;
            while(lo<hi)
            {
                int middle=lo+(hi-lo)/2;
                if(coverage[middle].End<=start)lo=middle+1;
                else hi=middle;
            }
            return lo<coverage.Length&&coverage[lo].Start<end;
        }
    }

    private static TvGuideFallbackView FallbackView(TvConfig config,string source,string station)
    {
        var line=Station(source,station);
        return new(source,station,line.Name,EffectiveGuide(config,source,station),
            config.GuideFallbacks.GetValueOrDefault(station)??[],GuideOptions(source,station));
    }

    public static TvGuideFallbackView GuideFallbacks(string source,string station)
    {
        lock(Gate)return FallbackView(Read(),source,station);
    }

    private static TvGuideFallbackReview ReviewFallbacks(TvConfig config,TvGuideFallbackChange change)
    {
        var current=FallbackView(config,change.Source,change.Station);
        var line=Station(change.Source,change.Station);
        if(change.Fallbacks==null||change.Fallbacks.Length>8||
            change.Fallbacks.Any(x=>x==null||string.IsNullOrWhiteSpace(x.Guide)||string.IsNullOrWhiteSpace(x.Key)||
                x.Key!=Title(x.Key,128)||x.Correction is <-840 or >840)||
            change.Fallbacks.Select(x=>x.Guide).Distinct(StringComparer.Ordinal).Count()!=change.Fallbacks.Length)
            throw new FormatException(I18n.Diagnostic("Select up to eight different program guides with transmitter recognition and time correction.", "7f4e4faeeaf3"));
        var versions=new List<object>();
        string root=Storage.Root;
        foreach(var fallback in change.Fallbacks)
        {
            if(fallback.Guide==current.Primary)throw new FormatException(I18n.Diagnostic("The main program guide is already assigned.", "f3e4ecf9cad2"));
            var option=current.Options.SingleOrDefault(x=>x.Id==fallback.Guide);
            if(option==null)throw new FormatException(I18n.Diagnostic("Program guide not found.", "e72a047c4621"));
            var snapshot=CatalogSnapshot(config,fallback.Guide,root);
            bool exists=snapshot!=null&&(snapshot.GuideChannels?.Any(x=>x.Id==fallback.Key)==true||
                snapshot.Programmes.Any(x=>x.ChannelId==fallback.Key));
            if((!option.Enabled||!exists)&&!current.Fallbacks.Contains(fallback))
                throw new FormatException(I18n.Diagnostic("Select an active program guide with an existing transmitter recognition.", "3b46c01d23a1"));
            versions.Add(new{fallback.Guide,Updated=snapshot?.Updated,option.Enabled});
        }
        var primary=CatalogSnapshot(config,current.Primary,root);
        string revision=RuleRevision(new{Profile=root,Current=current,Proposed=change.Fallbacks,
            PrimaryUpdated=primary?.Updated,Versions=versions});
        var merged=new GuideReadContext(config,root).ForStation(change.Source,change.Station,line.GuideKey,change.Fallbacks);
        var preview=merged.Where(row=>row.End>DateTimeOffset.UtcNow).Take(24).ToArray();
        return new(current,change.Fallbacks.ToArray(),preview,revision);
    }

    public static TvGuideFallbackReview PreviewGuideFallbacks(TvGuideFallbackChange change)
    {lock(Gate)return ReviewFallbacks(Read(),change);}

    public static TvGuideFallbackView SaveGuideFallbacks(TvGuideFallbackChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var review=ReviewFallbacks(config,change);
            if(!change.Confirm||change.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm replacement program guides.", "52f52d7bb999"));
            if(review.Proposed.Length==0)config.GuideFallbacks.Remove(change.Station);
            else config.GuideFallbacks[change.Station]=review.Proposed;
            Save(config);
            return FallbackView(config,change.Source,change.Station);
        }
    }
}
