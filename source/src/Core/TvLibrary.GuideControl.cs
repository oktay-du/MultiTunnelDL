namespace MultiTunnelDL.Core;

public sealed record TvGuideMapChange(string Source,string Station,string? Guide,string? Key,int? Correction=null,
    bool StationOnly=true,string? Revision=null,bool Confirm=false);
public sealed record TvGuideMapping(string Source,string Station,string Name,string Guide,string Key,int Correction,
    bool StationCorrection,TvGuideOption[] Options);
public sealed record TvGuideMapReview(string Revision,TvGuideMapping Current,string NewGuide,string NewKey,int Correction,
    bool StationOnly,TvProgramme[] Programmes);
public sealed record TvFavoriteReview(string Source,string Station,string Name,bool Favorite,string Revision);
public sealed record TvFavoriteChange(string Source,string Station,bool Favorite,string Revision,bool Confirm=false);

public static partial class TvLibrary
{
    public static TvFavoriteReview FavoriteStatus(string source,string station)
    {
        lock(Gate)
        {
            var config=Read();
            var line=Station(source,station);
            bool favorite=config.Favorites.Contains(station);
            return new(source,station,line.Name,favorite,RuleRevision(new{Profile=Storage.Root,Source=source,Station=station,
                Favorite=favorite,Name=line.Name}));
        }
    }
    public static TvFavoriteReview SaveFavorite(TvFavoriteChange change)
    {
        lock(Gate)
        {
            var current=FavoriteStatus(change.Source,change.Station);
            if(!change.Confirm || current.Revision!=change.Revision)
                throw new FormatException(I18n.Diagnostic("Retrieve and confirm favorite status.", "0c214d04f830"));
            var config=Read();
            if(change.Favorite)config.Favorites.Add(change.Station);
            else config.Favorites.Remove(change.Station);
            Save(config);
            return FavoriteStatus(change.Source,change.Station);
        }
    }
    public static TvGuideMapping GuideMapping(string source,string station)
    {
        lock(Gate)
        {
            var settings=Read();
            var line=Station(source,station);
            return new(source,station,line.Name,EffectiveGuide(settings,source,station),
                settings.GuideKeys.GetValueOrDefault(station,line.GuideKey),TimeCorrection(source,station),
                settings.StationTimeCorrection.ContainsKey(station),GuideOptions(source,station));
        }
    }

    public static TvGuideCandidate[] SavedGuideCandidates(string source,string station,string? guide,CancellationToken token)
    {
        var selected=Stations(source).FirstOrDefault(s=>s.Id==station)??throw new FormatException(I18n.Diagnostic("No station found.", "3c175e1737f0"));
        if(guide!=null && !GuideOptions(source,station).Any(option=>option.Id==guide && option.Enabled))
            throw new FormatException(I18n.Diagnostic("Select an activated program guide.", "23d0e1b0c139"));
        return GuideCandidates(selected,token,guideId:guide);
    }

    private static TvGuideMapReview ReviewGuideMap(TvConfig config,TvGuideMapChange change)
    {
        var line=Station(change.Source,change.Station);
        var current=GuideMapping(change.Source,change.Station);
        string normal=config.Guides.GetValueOrDefault(change.Source,change.Source);
        string target=change.Guide??normal;
        var option=current.Options.FirstOrDefault(x=>x.Id==target);
        if(option==null || change.Guide!=null && !option.Enabled)
            throw new FormatException(I18n.Diagnostic("Choose an available program guide.", "23df958a666f"));
        string key=change.Key?.Trim()??"";
        if(key.Length!=0 && Title(key,128)!=key || change.Correction is < -840 or >840)
            throw new FormatException(I18n.Diagnostic("Test transmitter detection or time correction.", "37799790f54b"));
        var guide=CatalogSnapshot(config,target,Storage.Root);
        if(key!="" && (guide==null || guide.GuideChannels?.Any(c=>c.Id==key)!=true &&
            !guide.Programmes.Any(p=>p.ChannelId==key)))
            throw new FormatException(I18n.Diagnostic("This transmitter recognition has not yet been found in the selected program guide.", "6b70c5d4a5f9"));
        string selectedKey=key==""?line.GuideKey:key;
        int correction=change.Correction??current.Correction;
        var now=DateTimeOffset.UtcNow;
        var programmes=selectedKey==""||guide==null||!option.Enabled?[]:
            Shift(ResolvedProgrammes(config,guide).Where(item=>item.ChannelId==selectedKey),correction)
                .Where(item=>item.End>now).OrderBy(item=>item.Start).Take(12).ToArray();
        string revision=RuleRevision(new{Profile=Storage.Root,Current=current,Target=target,Key=key,
            change.Correction,change.StationOnly,SourceUpdated=Snapshot(change.Source)?.Updated,GuideUpdated=guide?.Updated});
        return new(revision,current,target,selectedKey,correction,change.Correction.HasValue?change.StationOnly:current.StationCorrection,programmes);
    }

    public static TvGuideMapReview PreviewGuideMap(TvGuideMapChange change)
    {
        lock(Gate)return ReviewGuideMap(Read(),change);
    }

    public static TvGuideMapping SaveGuideMap(TvGuideMapChange change)
    {
        lock(Gate)
        {
            var config=Read();
            var review=ReviewGuideMap(config,change);
            if(!change.Confirm || review.Revision!=change.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the program guide assignment.", "71d208b1a404"));
            string normal=config.Guides.GetValueOrDefault(change.Source,change.Source);
            MapStation(change.Source,change.Station,change.Key?.Trim(),change.Correction,change.StationOnly,
                review.NewGuide==normal?null:review.NewGuide,replaceGuide:true);
            return GuideMapping(change.Source,change.Station);
        }
    }
}
