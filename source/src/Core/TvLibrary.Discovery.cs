namespace MultiTunnelDL.Core;

public sealed record Airing(TvStation Station,TvProgramme Show);
public sealed record ProgrammeQuery(string Text="",string Genre="",string Language="",string Country="",
    bool OnlySubtitles=false,bool OnlyFavorites=false,bool? Radio=null,DateTimeOffset? From=null,DateTimeOffset? Until=null,
    bool SkipRepeats=false,string Audio="",string SubtitleLanguage="",bool AudioDescription=false,bool HearingImpaired=false);
public sealed record TvRecordingRule(string Id,string Match,string Phrase,string? Station,string? Source,
    string Route,int Before,int After,bool SkipRepeat,bool Enabled,string StationName,
    string[]? Languages=null,DayOfWeek? Weekday=null,int? Season=null,int? Episode=null,int Priority=5,
    bool SkipExisting=true,int MaximumMiB=0,int RetentionDays=0,string AudioMode="",bool RequireSubtitles=false,
    string SubtitleLanguage="",bool RequireAudioDescription=false,bool RequireHearingImpaired=false,
    bool TryAlternativeOnFailure=false,bool ContinueAfterInterruption=false,
    string Scope="favorites",string[]? SourceIds=null,bool AllowLocalTuners=false);
internal sealed record TvUpdate(string Route,int Hours,bool OnStartup=false,bool PauseMetered=false,int MaximumCacheMiB=128);

public static partial class TvLibrary
{
    // XMLTV uses both natural-language labels and ISO codes. Never infer dubbing
    // just from the language attribute of a translated title.
    private static string LanguageCode(string name)
    {
        var raw=name.Trim().ToLowerInvariant();
        return raw switch
        {
            "deu" or "ger" or "german" or "deutsch"=>"de",
            "eng" or "englisch" or "english"=>"en",
            "fra" or "fre" or "französisch" or "français" or "french"=>"fr",
            "tur" or "türkisch" or "türkçe" or "turkish"=>"tr",
            "spa" or "spanisch" or "español" or "spanish"=>"es",
            "jpn" or "japanese" or "japanisch" or "日本語"=>"ja",
            "ita" or "italiano" or "italian" or "italienisch"=>"it",
            _=>raw
        };
    }
    private static bool InLanguage(string? source,string query)
    {
        if(string.IsNullOrWhiteSpace(query))return true;
        if(string.IsNullOrWhiteSpace(source))return false;
        string sought=Code(query);
        if(sought!="")return LanguageCodes(source).Contains(sought,StringComparer.Ordinal);
        sought=LanguageCode(query);
        return source.Split([',',';','/','|'],StringSplitOptions.RemoveEmptyEntries)
            .Any(x=>LanguageCode(x)==sought || x.Trim().StartsWith(sought+"-",StringComparison.OrdinalIgnoreCase));
    }
    private static string[] LanguageCodes(string? source)=>(source??"")
        .Split([',',';','/','|'],StringSplitOptions.RemoveEmptyEntries).Select(Code)
        .Where(code=>code!="").Distinct(StringComparer.Ordinal).ToArray();

    private static string[] AudioCandidates(TvProgramme programme,string stationLanguage,string mode)
    {
        var known=LanguageCodes(programme.Language??stationLanguage);
        if(string.IsNullOrEmpty(mode))return known;
        var original=LanguageCodes(programme.OriginalLanguage);
        if(programme.Language==null || original.Length==0)return [];
        return known.Where(code=>original.Contains(code,StringComparer.Ordinal)==(mode=="original")).ToArray();
    }
    public static Airing[] Find(TvStation[] stations,IReadOnlyDictionary<string,TvProgramme[]> programmes,
        ProgrammeQuery filter,CancellationToken token,int limit=501)
    {
        if(limit is <1 or >2001 || filter.Text==null || filter.Text.Length>220 ||
            filter.Audio is not ("" or "original" or "different"))throw new FormatException(I18n.Diagnostic("Please select a valid program search.", "291e37f59cfe"));
        var words=filter.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var from=filter.From??DateTimeOffset.UtcNow;
        var until=filter.Until??DateTimeOffset.MaxValue;
        var hits=new PriorityQueue<Airing,long>();
        foreach(var station in stations)
        {
            token.ThrowIfCancellationRequested();
            if(filter.OnlyFavorites && !station.Favorite || filter.Radio!=null && station.Radio!=filter.Radio ||
                !programmes.TryGetValue(station.Id,out var guide))continue;
            int n=0;
            foreach(var show in guide)
            {
                if((n++&127)==0)token.ThrowIfCancellationRequested();
                if(show.Start>=until)break;
                if(show.End<=from || filter.OnlySubtitles && !show.Subtitles || filter.SkipRepeats && show.Repeat ||
                    filter.AudioDescription && !show.AudioDescribed || filter.HearingImpaired && !show.HearingImpaired ||
                    !InLanguage(show.SubtitleLanguage,filter.SubtitleLanguage) ||
                    !show.Category.Contains(filter.Genre,StringComparison.OrdinalIgnoreCase) ||
                    !InLanguage(show.Language??station.Language,filter.Language) ||
                    !(show.Country??station.Country).Contains(filter.Country,StringComparison.OrdinalIgnoreCase))continue;
                if(filter.Audio.Length>0)
                {
                    var candidates=AudioCandidates(show,station.Language,filter.Audio);
                    if(candidates.Length==0 || !string.IsNullOrWhiteSpace(filter.Language) &&
                        !candidates.Contains(Code(filter.Language),StringComparer.Ordinal))continue;
                }
                if(words.Length!=0)
                {
                    string text=string.Join(' ',show.Caption,show.AlternateTitles,show.Category,show.Credits,show.Year,station.Name,show.Description);
                    if(!words.All(word=>text.Contains(word,StringComparison.CurrentCultureIgnoreCase)))continue;
                }
                long weight=-show.Start.UtcTicks;
                if(hits.Count>=limit)
                {
                    hits.TryPeek(out _,out long last);
                    if(last>=weight)break;
                    hits.Dequeue();
                }
                hits.Enqueue(new(station,show),weight);
            }
        }
        return hits.UnorderedItems.Select(x=>x.Element).OrderBy(x=>x.Show.Start).ThenBy(x=>x.Station.Name).ToArray();
    }

    public static TvRecordingRule[] Rules()
    {
        lock(Gate)return Read().Rules.Values.OrderBy(r=>r.Phrase,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    public static TvRecordingRule NewRule(string match,string phrase,TvStation? station,string route,int before,int after,bool skipRepeat)
        =>SaveRule(DraftRule(match,phrase,station,route,before,after,skipRepeat));

    internal static TvRecordingRule DraftRule(string match,string phrase,TvStation? station,string route,int before,int after,
        bool skipRepeat,string language="",DayOfWeek? weekday=null,int? season=null,int? episode=null,int priority=5,
        bool skipExisting=true,int maximumMiB=0,int retentionDays=0,string audioMode="",bool requireSubtitles=false,
        string subtitleLanguage="",bool requireAudioDescription=false,bool requireHearingImpaired=false,
        bool tryAlternativeOnFailure=false,bool continueAfterInterruption=false,
        string scope="favorites",string[]? sourceIds=null,bool allowLocalTuners=false)
    {
        phrase=phrase.Trim();
        var languages=language.Split([',',';','/'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Select(Code).Distinct(StringComparer.Ordinal).ToArray();
        string captions=Code(subtitleLanguage);
        var selectedSources=(sourceIds??[]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if(match is not ("title" or "person" or "song" or "keyword" or "category") || Title(phrase,180)!=phrase || phrase.Length==0 ||
            before is <0 or >30 || after is <0 or >60 || string.IsNullOrWhiteSpace(route) || route=="direct" ||
            languages.Length>8 || languages.Contains("") || weekday is {} day && !Enum.IsDefined(day) ||
            season is <1 or >99999 || episode is <1 or >99999 || priority is <0 or >9 ||
            maximumMiB is <0 or >1000000 || retentionDays is <0 or >3650 ||
            audioMode is not ("" or "original" or "different") || !string.IsNullOrWhiteSpace(subtitleLanguage) && captions=="" ||
            scope is not ("favorites" or "all" or "sources")||sourceIds is {Length:>64}||
            selectedSources.Any(id=>string.IsNullOrWhiteSpace(id)||id.Length>128)||
            (scope=="sources")!=(selectedSources.Length>0)||
            station!=null&&(scope!="favorites"||allowLocalTuners||station.LocalTuner!=(route==TunerConfig.Route))||
            match=="song" && station is {Radio:false})
            throw new FormatException(I18n.Diagnostic("Please check title, transmitter area, time buffer and tunnel.", "ced06cdc3914"));
        string stationName=station?.Name??(scope switch
        {
            "all"=>"All active transmitters","sources"=>$"{selectedSources.Length} Selected lists",_=>"All Favorites"
        });
        return new(Guid.NewGuid().ToString("N"),match,phrase,station?.Id,station?.SourceId,
            route,before,after,skipRepeat,true,stationName,languages,weekday,season,episode,priority,
            skipExisting,maximumMiB,retentionDays,audioMode,requireSubtitles || captions!="",captions,
            requireAudioDescription,requireHearingImpaired,tryAlternativeOnFailure && station==null,continueAfterInterruption,
            scope,selectedSources.Length==0?null:selectedSources,allowLocalTuners&&route!=TunerConfig.Route);
    }
    internal static bool SameRule(TvRecordingRule first,TvRecordingRule second)=>
        (first with{Languages=null,SourceIds=null})==(second with{Languages=null,SourceIds=null}) &&
        (first.Languages??[]).SequenceEqual(second.Languages??[],StringComparer.Ordinal)&&
        (first.SourceIds??[]).SequenceEqual(second.SourceIds??[],StringComparer.Ordinal);

    internal static TvRecordingRule SaveRule(TvRecordingRule rule,TvRecordingRule? previous=null)
    {
        lock(Gate)
        {
            var config=Read();
            if(rule.Station!=null)Station(rule.Source??throw new FormatException(I18n.Diagnostic("Source is missing.", "d13bab75922f")),rule.Station);
            else if(rule.Scope=="favorites"&&config.Favorites.Count==0)throw new FormatException(I18n.Diagnostic("First mark at least one transmitter as a favorite.", "cd8800055788"));
            else if(rule.Scope=="sources"&&((rule.SourceIds?.Length??0)==0||rule.SourceIds!.Any(id=>Resolve(config,id).Kind=="EPG")))
                throw new FormatException(I18n.Diagnostic("Select at least one channel list.", "6a6f9b1846b2"));
            if(previous!=null)
            {
                if(!config.Rules.TryGetValue(previous.Id,out var stored) || !SameRule(stored,previous))
                    throw new FormatException(I18n.Diagnostic("The inclusion rule has since been changed.", "6e66e7e68587"));
                rule=rule with{Id=stored.Id,Enabled=stored.Enabled};
            }
            else if(config.Rules.Count>=100)throw new FormatException(I18n.Diagnostic("A maximum of 100 recording rules.", "63d29b524556"));
            if(config.Rules.Values.Any(x=>x.Id!=rule.Id && x.Match==rule.Match && x.Phrase.Equals(rule.Phrase,StringComparison.OrdinalIgnoreCase) &&
                x.Station==rule.Station && x.Weekday==rule.Weekday && x.Season==rule.Season && x.Episode==rule.Episode &&
                x.Scope==rule.Scope&&x.Route==rule.Route&&x.AllowLocalTuners==rule.AllowLocalTuners&&
                (x.SourceIds??[]).SequenceEqual(rule.SourceIds??[],StringComparer.Ordinal)&&
                x.AudioMode==rule.AudioMode && x.RequireSubtitles==rule.RequireSubtitles && x.SubtitleLanguage==rule.SubtitleLanguage &&
                x.RequireAudioDescription==rule.RequireAudioDescription && x.RequireHearingImpaired==rule.RequireHearingImpaired &&
                (x.Languages??[]).SequenceEqual(rule.Languages??[],StringComparer.Ordinal)))
                throw new FormatException(I18n.Diagnostic("That rule already exists.", "6386e8a37bc2"));
            config.Rules[rule.Id]=rule;
            Save(config);
        }
        return rule;
    }
    public static void ChangeRule(string id,bool? enabled)
    {
        lock(Gate)
        {
            var config=Read();
            if(!config.Rules.TryGetValue(id,out var rule))throw new FormatException(I18n.Diagnostic("The rule has already been removed.", "c99d6937c41b"));
            if(enabled is bool active)config.Rules[id]=rule with{Enabled=active};
            else config.Rules.Remove(id);
            Save(config);
        }
    }
    internal static string?[] RuleTracks(TvRecordingRule rule,TvStation station,TvProgramme programme)
    {
        if(rule.Languages is not {Length:>0} && string.IsNullOrEmpty(rule.AudioMode))return [null];
        var known=AudioCandidates(programme,station.Language,rule.AudioMode);
        var requested=rule.Languages is {Length:>0}?rule.Languages.Select(Code).Where(code=>known.Contains(code,StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal).ToArray():known;
        if(requested.Length==0)return [];
        if(station.LocalTuner)
        {
            return [string.Join("+",requested.Order(StringComparer.Ordinal))];
        }
        if(LanguageCodes(programme.Language??station.Language).Length<2)return [null];
        return requested.Cast<string?>().ToArray();
    }
    internal static string RuleStationKey(string station,DateTimeOffset start,string? track)=>
        Hash(station+"|"+start.UtcTicks+(track==null?"":"|"+track));
    internal static string RuleRoute(TvRecordingRule rule,TvStation station)=>station.LocalTuner?TunerConfig.Route:rule.Route;
    internal static bool RuleStationMatches(TvRecordingRule rule,TvStation station)
    {
        bool routeAllowed=station.LocalTuner?rule.Route==TunerConfig.Route||rule.AllowLocalTuners:
            rule.Route!=TunerConfig.Route&&station.Network is ("HTTP" or "HTTPS");
        if(!routeAllowed)return false;
        return RuleScopeMatches(rule,station.SourceId,station.Id,station.Favorite,station.AutomaticReception);
    }
    internal static bool RuleScopeMatches(TvRecordingRule rule,string source,string station,bool favorite,bool automatic)
    {
        if(rule.Station!=null)return rule.Station==station&&rule.Source==source;
        if(!automatic)return false;
        return rule.Scope switch
        {
            "all"=>true,"sources"=>rule.SourceIds?.Contains(source,StringComparer.Ordinal)==true,
            _=>favorite
        };
    }
    internal static bool MatchesRule(TvRecordingRule r,TvStation station,TvProgramme p)
    {
        if(!r.Enabled || r.SkipRepeat && p.Repeat || !RuleStationMatches(r,station))return false;
        if(r.Weekday is {} day && p.Start.ToLocalTime().DayOfWeek!=day)return false;
        if(r.RequireSubtitles && !p.Subtitles || !InLanguage(p.SubtitleLanguage,r.SubtitleLanguage) ||
            r.RequireAudioDescription && !p.AudioDescribed || r.RequireHearingImpaired && !p.HearingImpaired)return false;
        if(r.Languages is {Length:>0} || !string.IsNullOrEmpty(r.AudioMode))
        {
            var available=AudioCandidates(p,station.Language,r.AudioMode);
            if(available.Length==0 || r.Languages is {Length:>0} languages &&
                !languages.Any(code=>available.Contains(Code(code),StringComparer.Ordinal)))return false;
        }
        if(r.Season!=null || r.Episode!=null)
        {
            var match=System.Text.RegularExpressions.Regex.Match(p.Episode??"",
                @"(?i)(?:\bS(?<season>\d+)(?:E(?<episode>\d+))?|\bE(?<episode>\d+))\b");
            if(!match.Success || r.Season is int season && (!int.TryParse(match.Groups["season"].Value,out int actualSeason) || actualSeason!=season) ||
                r.Episode is int episode && (!int.TryParse(match.Groups["episode"].Value,out int actualEpisode) || actualEpisode!=episode))return false;
        }
        bool Exact(string? value)=>r.Phrase.Equals(value?.Trim(),StringComparison.OrdinalIgnoreCase);
        if(r.Match=="keyword")
        {
            string text=string.Join(' ',p.Caption,p.AlternateTitles,p.Category,p.Credits,p.Description);
            return r.Phrase.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).All(word=>text.Contains(word,
                StringComparison.CurrentCultureIgnoreCase));
        }
        return r.Match switch
        {
            "title"=>ProgrammeTitles(p).Any(Exact),
            "person"=>p.Credits?.Split(',',StringSplitOptions.RemoveEmptyEntries).Any(Exact)==true ||
                station.Radio && p.Title.Split([" - "," – "],StringSplitOptions.RemoveEmptyEntries).Any(Exact),
            "song"=>station.Radio && (Exact(p.Title) || Exact(p.Subtitle) ||
                p.Title.Split([" - "," – "],StringSplitOptions.RemoveEmptyEntries).Skip(1).Any(Exact)),
            "category"=>p.Category.Split([',',';','/','|'],StringSplitOptions.RemoveEmptyEntries).Any(Exact),
            _=>false
        };
    }
    public static Airing[] PreviewRule(TvRecordingRule rule,CancellationToken token,int limit=100)
    {
        if(limit is <1 or >500)throw new ArgumentOutOfRangeException(nameof(limit));
        rule=rule with{Enabled=true};
        var now=DateTimeOffset.UtcNow;
        var stations=Stations().Where(s=>RuleStationMatches(rule,s)).ToArray();
        var guide=Schedule(stations,token);
        var hits=new PriorityQueue<Airing,long>();
        foreach(var station in stations)
        {
            token.ThrowIfCancellationRequested();
            if(!guide.TryGetValue(station.Id,out var entries))continue;
            foreach(var p in entries)
            {
                token.ThrowIfCancellationRequested();
                if(p.Start>=now.AddDays(7))break;
                if(p.End<=now || p.Start<now.AddDays(-1) || p.End-p.Start>TimeSpan.FromDays(1) ||
                    !MatchesRule(rule,station,p))continue;
                hits.Enqueue(new(station,p),-p.Start.UtcTicks);
                if(hits.Count>limit)hits.Dequeue();
            }
        }
        return hits.UnorderedItems.Select(x=>x.Element).OrderBy(x=>x.Show.Start).ThenBy(x=>x.Station.Name).ToArray();
    }
    public static int UpdateInterval(string id)
    {
        lock(Gate)return Read().AutoUpdates.GetValueOrDefault(id)?.Hours??0;
    }
    internal static int RadioBufferDuration(){lock(Gate)return Read().RadioBufferSeconds;}
    internal static void RadioBufferDuration(int seconds)
    {
        if(seconds is not (0 or 15 or 30 or 60 or 120))throw new FormatException(I18n.Diagnostic("Check radio buffer time.", "f6b8f12c7205"));
        lock(Gate)Save(Read() with{RadioBufferSeconds=seconds});
    }
    internal static TvUpdate? UpdatePolicy(string id)
    {
        lock(Gate)return Read().AutoUpdates.GetValueOrDefault(id);
    }
    public static void ChangeUpdate(string id,string route,int hours,bool onStartup=false,bool pauseMetered=false,int maximumCacheMiB=128)
    {
        lock(Gate)
        {
            var config=Read();
            var source=Resolve(config,id);
            bool automatic=hours>0 || onStartup;
            if(source.Local || !config.Enabled.Contains(id) || hours is not (0 or 6 or 12 or 24 or 48) ||
                maximumCacheMiB is <8 or >128 || automatic && (string.IsNullOrWhiteSpace(route) || route=="direct"))
                throw new FormatException(I18n.Diagnostic("Check active online list, update interval, storage limit and tunnel.", "0e54f000699e"));
            config.AutoUpdates[id]=new(automatic?route:"",hours,onStartup,pauseMetered,maximumCacheMiB);
            Save(config);
        }
    }
    internal static void RememberScheduled(string root,string key,DateTimeOffset until,string? airingKey=null)
    {
        lock(Gate)
        {
            Require(root);
            var config=Read();
            foreach(var expired in config.RuleHistory.Where(x=>x.Value<DateTimeOffset.UtcNow).Select(x=>x.Key).ToArray())
                config.RuleHistory.Remove(expired);
            config.RuleHistory[key]=until;
            if(airingKey!=null)config.RuleHistory[airingKey]=until;
            Save(config);
        }
    }
    internal static TvConfig PlannerSettings()
    {
        lock(Gate)return Read();
    }
    internal static bool HasSettings()=>File.Exists(SettingsPath);
}
