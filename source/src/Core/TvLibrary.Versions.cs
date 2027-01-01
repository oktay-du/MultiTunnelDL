using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record TvPolicy(string[] Languages,string[] Countries,string[]? SubtitleLanguages=null,
    bool PreferAudioDescription=false,bool PreferHearingImpairedCaptions=false,bool PreferEnhancedSpeech=false,TvDescriptionMixSettings? DescriptionMix=null)
{
    internal static TvPolicy Default=>new(["de"],["DE","AT","CH"]);
    internal TvDescriptionMixSettings EffectiveDescriptionMix=>DescriptionMix??new();
    internal int LanguageRank(string code)=>Array.IndexOf(Languages,code) is int n && n>=0?n:Languages.Length+(code==""?1:0);
    internal int CountryRank(string code)=>Array.IndexOf(Countries,code) is int n && n>=0?n:Countries.Length;
    internal int SubtitleRank(string code)
    {
        var preferred=SubtitleLanguages??Languages;
        return Array.IndexOf(preferred,code) is int n && n>=0?n:preferred.Length+(code==""?1:0);
    }
}
internal sealed record TvAudioOption(string Name,string Selector,string? Language,bool Default,bool Available,
    bool AudioDescription=false,bool EnhancedSpeech=false,bool Embedded=false,int? Program=null,int? SourcePid=null,
    int? VideoPid=null,int[]? ProgramIds=null,bool Dependent=false,bool ReceiverMixed=false,int? MixMainPid=null);
internal sealed record TvSignal(int Height,long Rate,string[] Tracks,DateTimeOffset Seen,string Evidence="Manifest",
    TvAudioOption[]? AudioOptions=null,TvAudioOption[]? DecodedAudioOptions=null,DateTimeOffset? DecodedProgrammeStart=null,
    TvTransportProgramme[]? Programmes=null,int? SelectedProgramme=null);
internal sealed record TvVersion(TvStation Station,TvProgramme? Show,string Language,string Country,
    string? Track,int Height,long Rate,bool Checked,string? TrackName=null,bool AudioDescription=false,bool EnhancedSpeech=false,
    bool DefaultTrack=false,string? TrackLabel=null,bool EmbeddedAudio=false,int? Program=null,int? SourcePid=null,int? VideoPid=null,bool ReceiverMixed=false,int? MixMainPid=null)
{
    internal string? BroadcastTrack=>Station.LocalTuner||EmbeddedAudio?null:Track;
    internal string? BroadcastAudioName=>Station.LocalTuner||EmbeddedAudio?null:TrackName;
    internal bool BroadcastAudioDescription=>!Station.LocalTuner&&!EmbeddedAudio&&AudioDescription;
    internal string Quality=>string.Join(" · ",new[]{Height>0?Height+"p":null,Rate>0?$"{Rate/1000000d:0.##} Mbit/s":null}
        .Where(x=>x!=null));
    internal string Info=>string.Join(" · ",new[]{Language==""?"Language unknown":Language.ToUpperInvariant(),Country,Quality,TrackLabel??TrackName??"",
        AudioDescription?"Audio description":"",EnhancedSpeech?"Language intelligibility":""}
        .Where(x=>x.Length>0));
}
public static partial class TvLibrary
{
    internal static TvPolicy Preferences(){lock(Gate)return Read().Policy??TvPolicy.Default;}
    internal static string[] PreferredCaptionLanguages()
    {
        var policy=Preferences();
        return (policy.SubtitleLanguages??policy.Languages).ToArray();
    }
    internal static void SetOrder(TvPolicy settings)
    {
        if(settings.Languages.Length is 0 or >64 || settings.Countries.Length>64 || settings.SubtitleLanguages is {Length:>64} ||
            settings.Languages.Concat(settings.Countries).Concat(settings.SubtitleLanguages??[]).Any(x=>x.Length is <2 or >3 || !x.All(char.IsAsciiLetter)))
            throw new FormatException(I18n.Diagnostic("Select at least one language and valid country abbreviations.", "39d5fff2857f"));
        settings.EffectiveDescriptionMix.Validate();
        lock(Gate)Save(Read() with{Policy=settings});
    }
    internal static string Code(string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return "";
        var lang=LanguageCode(text.Replace('_','-').Split('-')[0]);
        if(lang is "und" or "mul" or "zxx")return "";
        if(lang.Length==3 && ISO.TryGetValue(lang,out var value))return value;
        return lang.Length is 2 or 3 && lang.All(char.IsAsciiLetter)?lang:"";
    }
    private static readonly Dictionary<string,string> ISO=CultureInfo.GetCultures(CultureTypes.NeutralCultures)
        .GroupBy(x=>x.ThreeLetterISOLanguageName).ToDictionary(x=>x.Key,x=>x.First().TwoLetterISOLanguageName);
    private static readonly Regex RegionToken=new(@"(?:^|[\s\[\(:|/])(?<code>DE|DEU|CH|AT|AUT|CHE|Deutschland|Germany|Schweiz|Swiss|Suisse|Österreich|Austria|TR|NL|ES|UK|US|FR|IT)(?=$|[\s\]\):|/])",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    internal static string Region(TvStation s)
    {
        var raw=s.Country.Split([',',';','/','|'])[0].Trim();
        if(raw.Length==0)raw=RegionToken.Match(s.Name).Groups["code"].Value;
        return raw.ToUpperInvariant() switch{
            "DEU" or "DEUTSCHLAND" or "GERMANY"=>"DE","CHE" or "SCHWEIZ" or "SWISS" or "SUISSE"=>"CH",
            "AUT" or "ÖSTERREICH" or "AUSTRIA"=>"AT","UK"=>"GB",var code=>code};
    }
    private static string Words(string text)=>Regex.Replace(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant(),
        @"[^\p{L}\p{N}]+"," ").Trim();
    internal static string Family(TvStation station)=>station.GroupIdentity??
        DefaultFamily(station.Name,station.GuideKey,station.Id,station.Radio);

    private static string DefaultFamily(string stationName,string guideKey,string stationId,bool radio)
    {
        var title=Regex.Replace(stationName,@"^\s*(?:[A-Z]{2,3}\s*[:|]|\[\w{2,3}\])\s*","");
        title=Regex.Replace(title,@"(?i)\b(?:FHD|UHD|SD|4K|8K|HD|HEVC|H[.]?26[45]|[1-9]\d{2,3}[pi](?:50|60)?|[1-9]\d{2,3}\s*kbps)\b","");
        title=Regex.Replace(title,@"(?i)(?:\s+|[\[(|:])(?:DE|AT|CH|DEU|AUT|CHE|deutschland|germany|österreich|austria|schweiz|swiss|suisse)[\s\])|]*$","");
        bool plus=title.Contains('+');
        var name=Words(title).Replace(" ","");
        name=name switch{"pro7"=>"prosieben","daserstehd"=>"daserste",_=>name};
        if(name=="" || name.All(char.IsDigit) || name is "live" or "tv" or "sport" or "radio" or "news")
            name=guideKey==""?stationId:guideKey;
        return (radio?"radio:":"tv:")+name+(plus?"+":"");
    }
    internal static bool Sport(TvProgramme? p)=>p!=null && Regex.IsMatch(p.Category+" "+p.Caption,
        @"(?i)\b(?:sport(?:s|veranstaltung|übertragung)?|fußball|fussball|soccer|football|fútbol|futbol|calcio|bundesliga|champions league|uefa|fifa|nba|nfl|tennis|basketball|hockey|formel 1|formula 1|motogp)\b");
    internal static bool Fiction(TvProgramme? p)=>p!=null && !Sport(p) && (p.Episode?.Length>0 ||
        Regex.IsMatch(p.Category,@"(?i)\b(?:film\w*|movie\w*|spielfilm\w*|kino|serie\w*|serial\w*|dizi|cinema|drama|fiction|anime|krimi\w*)\b"));
    internal static string? WorkIdentity(TvProgramme programme)
    {
        if(!Fiction(programme))return null;
        string title=Words(programme.Title);
        if(title.Length<3)return null;
        if(programme.Episode is {Length:>0} episode &&
            Regex.IsMatch(episode,@"(?i)\bS\d+E\d+\b"))
            return Hash("episode\n"+title+"\n"+Words(episode)+"\n"+programme.Year);
        if(string.IsNullOrWhiteSpace(programme.Episode) && programme.Year is {Length:4} year &&
            year.All(char.IsAsciiDigit) && Regex.IsMatch(programme.Category,@"(?i)\b(?:spielfilm|film\w*|movie\w*|kino|cinema)\b"))
            return Hash("movie\n"+title+"\n"+year);
        return null;
    }
    internal static string? RecordingEdition(string stationLanguage,TvProgramme programme,string? track=null)
    {
        string? work=WorkIdentity(programme);
        string language=RecordingLanguages(track??programme.Language??stationLanguage);
        if(work==null || language=="")return null;
        return Hash(work+"\n"+language+"\n"+Code(programme.OriginalLanguage)+"\n"+programme.Subtitles+
            "\n"+Words(programme.Subtitle??"")+"\n"+Words(programme.Country??"")+
            (programme.SubtitleLanguage==null && programme.SubtitleTypes==null && !programme.AudioDescribed && !programme.HearingImpaired?
                "":"\n"+Words(programme.SubtitleLanguage??"")+"\n"+Words(programme.SubtitleTypes??"")+"\n"+
                programme.AudioDescribed+"\n"+programme.HearingImpaired));
    }
    internal static string RecordingAiringKey(string stationId,string guideKey,string stationLanguage,TvProgramme programme,string? track=null)
    {
        string language=RecordingLanguages(track??programme.Language??stationLanguage);
        string effectiveGuide=string.IsNullOrWhiteSpace(programme.ChannelId)?guideKey:programme.ChannelId;
        string channel=string.IsNullOrWhiteSpace(effectiveGuide)?"station:"+stationId:"guide:"+effectiveGuide;
        return Hash("airing\n"+channel+"\n"+programme.Start.UtcTicks+"\n"+programme.End.UtcTicks+
            "\n"+Words(programme.Caption)+"\n"+language+"\n"+Words(programme.Country??""));
    }
    internal static string? SharedRecordingAiringKey(TvStation station,TvProgramme programme,string? track,
        IReadOnlyDictionary<string,string> groups)
    {
        string languages=string.Join("+",(track??programme.Language??station.Language).Split(['+',',',';','/','|'],
            StringSplitOptions.RemoveEmptyEntries).Select(Code).Where(code=>code.Length>0)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        if(languages.Length==0)return null;
        string edition=languages+"\n"+Code(programme.OriginalLanguage)+"\n"+Words(programme.SubtitleLanguage??"")+
            "\n"+Words(programme.SubtitleTypes??"")+"\n"+programme.AudioDescribed+"\n"+programme.HearingImpaired;
        if(groups.TryGetValue(EventFingerprint(new(station,programme)),out var group))
            return Hash("record-event\n"+group+"\n"+edition);
        string title=Words(programme.Caption);
        if(title.Length<3||programme.EndEstimated||programme.ConflictCount>0&&!programme.ConflictResolved)return null;
        // Same channel family, time window and programme description, with the
        // same known audio edition. Different times or languages stay independent.
        return Hash("record-family\n"+Family(station)+"\n"+programme.Start.UtcTicks+"\n"+programme.End.UtcTicks+
            "\n"+title+"\n"+Words(programme.Year??"")+"\n"+edition);
    }
    private static string RecordingLanguages(string value)=>string.Join("+",value
        .Split('+',StringSplitOptions.RemoveEmptyEntries).Select(Code).Where(code=>code!="")
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    internal static string? RecordingTrack(string route,string? track,bool embedded=false)
    {
        if(route!=TunerConfig.Route&&!embedded)return Hls.AudioLanguage(track);
        if(string.IsNullOrWhiteSpace(track))return null;
        var values=track.Split('+',StringSplitOptions.TrimEntries);
        var languages=values.Select(Code).ToArray();
        if(values.Length>16 || languages.Any(code=>code==""))
            throw new FormatException(I18n.Diagnostic("Select valid voice identifiers for the embedded soundtracks.", "8a70c8f51ad8"));
        return string.Join("+",languages.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }
    private static string MatchTitle(TvProgramme p)
    {
        foreach(string part in new[]{p.Subtitle,p.Title}.OfType<string>()
            .SelectMany(title=>title.Split([':', '|','·'],StringSplitOptions.TrimEntries).Reverse()))
        {
            var teams=Regex.Split(part,@"(?i)\s+(?:-|–|—|gegen|vs[.]?|v[.]?|versus|contra|karşı|contre)\s+");
            if(teams.Length!=2)continue;
            var names=teams.Select(TeamName).Order(StringComparer.Ordinal).ToArray();
            if(names.Any(name=>name.Length<2) || names[0]==names[1])continue;
            return string.Join(" vs ",names);
        }
        return "";
    }
    internal static string EventName(TvStation station,TvProgramme p)
    {
        bool sports=Sport(p);
        string game=sports?MatchTitle(p):"";
        if(game!="")return "match:"+game;
        string title=Words(p.Title);
        if(title.Length<3 || sports && string.IsNullOrWhiteSpace(p.Subtitle) ||
            title is "news" or "nachrichten" or "live" or "sport" or "programm" or "film")
            title=Family(station)+":"+title;
        return (sports?"sports:":"show:")+title+"|"+Words(p.Episode??"")+"|"+Words(p.Subtitle??"");
    }
    internal static bool SameEvent(Airing a,Airing b,IReadOnlyDictionary<string,string>? groups=null)
    {
        var x=a.Show;var y=b.Show;
        if(a.Station.Radio!=b.Station.Radio || x.Start>=y.End || y.Start>=x.End || RestrictedProgramme(x)!=RestrictedProgramme(y))return false;
        if(LinkedEvent(a,b,groups))return true;
        if(
            Math.Abs((x.Start-y.Start).TotalMinutes)>(Sport(x) || Sport(y)?45:10) ||
            !string.IsNullOrEmpty(x.Year) && !string.IsNullOrEmpty(y.Year) && x.Year!=y.Year)return false;
        if(DifferentProgrammeIds(x,y))return false;
        if(!string.IsNullOrWhiteSpace(x.Episode) && !string.IsNullOrWhiteSpace(y.Episode) &&
            Words(x.Episode)!=Words(y.Episode))return false;
        if(ProgrammeKeys(x).Intersect(ProgrammeKeys(y),StringComparer.Ordinal).Any())return true;
        if(Sport(x)!=Sport(y))return false;
        if(!Sport(x) && x.Episode!=null && y.Episode!=null && Regex.IsMatch(x.Episode,@"(?i)\bS\d+E\d+\b") &&
            Words(x.Episode)==Words(y.Episode) && ProgrammeTitles(x).Select(Words).Intersect(ProgrammeTitles(y).Select(Words),StringComparer.Ordinal).Any())
            return true;
        return EventKeys(a.Station,x).Intersect(EventKeys(b.Station,y),StringComparer.Ordinal).Any();
    }
    internal static IEnumerable<TvVersion> Versions(TvStation station,TvProgramme? programme,TvSignal? probe,bool playback=false,
        bool allProgrammes=false)
    {
        var region=Region(station);
        bool decodedCurrent=probe?.DecodedProgrammeStart==programme?.Start;
        var languages=playback&&station.LocalTuner&&!decodedCurrent?Array.Empty<string>():
            probe?.Tracks.Where(x=>Code(x)!="").ToArray()??[];
        bool separate=languages.Length>0;
        if(!separate)
        {
            var hint=string.IsNullOrWhiteSpace(programme?.Language)?station.Language:programme.Language;
            languages=hint.Split([',','/',';','|'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                .Where(x=>Code(x)!="").Take(1).DefaultIfEmpty("").ToArray();
        }
        int hintHeight=Regex.IsMatch(station.Name,@"(?i)\b(?:4k|uhd|2160p)\b")?2160:
            Regex.IsMatch(station.Name,@"(?i)\b(?:fhd|1080[pi])\b")?1080:
            Regex.IsMatch(station.Name,@"(?i)\b(?:hd|720p)\b")?720:0;
        bool showAllTransport=allProgrammes&&probe?.Programmes is {Length:>0};
        var availableOptions=playback&&!showAllTransport&&decodedCurrent&&probe?.DecodedAudioOptions is {Length:>0} decoded?
            decoded:playback&&probe?.Programmes is {Length:>0} transport?
                TransportAudioOptions(transport,probe.SelectedProgramme,allProgrammes,station.Radio):probe?.AudioOptions;
        var explicitTracks=availableOptions?.Where(option=>option.Available)
            .Where(option=>!option.Dependent&&(!playback||!station.LocalTuner||!option.Embedded||decodedCurrent||option.SourcePid!=null))
            .Where(option=>!playback||allProgrammes||probe?.SelectedProgramme is not int selected||
                option.Program==selected||option.ProgramIds?.Contains(selected)==true||option.Program==null&&option.ProgramIds is not {Length:>0})
            .DistinctBy(option=>option.Selector).ToArray()??[];
        if(explicitTracks.Length>0)
        {
            foreach(var option in explicitTracks)
            {
                bool otherProgram=probe?.Programmes is {Length:>1}&&option.Program!=null&&option.Program!=probe.SelectedProgramme;
                yield return new(station,programme,Code(option.Language),region,option.Language,
                    otherProgram?0:probe?.Height>0?probe.Height:hintHeight,
                    probe?.Programmes is {Length:>1}?0:probe?.Rate??0,true,option.Selector,
                    option.AudioDescription,option.EnhancedSpeech,option.Default,option.Name,option.Embedded,
                    option.Program,option.SourcePid,option.VideoPid,option.ReceiverMixed,option.MixMainPid);
            }
            yield break;
        }
        foreach(var raw in languages.DistinctBy(Code))
            yield return new(station,programme,Code(raw),region,separate?raw:null,
                probe?.Height>0?probe.Height:hintHeight,probe?.Rate??0,probe!=null&&(!station.LocalTuner||!playback||decodedCurrent));
    }
    internal sealed record TransportDescriptionPair(TvTransportTrack Main,TvTransportTrack Description,string Language);
    internal static TransportDescriptionPair[] TransportDescriptionPairs(TvTransportProgramme programme)
    {
        if(programme.ConditionalAccess)return [];
        var pairs=new List<TransportDescriptionPair>();
        var audio=programme.Tracks.Where(track=>track.Kind=="audio"&&!track.ConditionalAccess).ToArray();
        foreach(var description in audio.Where(track=>track.DependentAudio))
        {
            var languages=description.Languages.Where(language=>language.AudioDescription).Select(language=>Code(language.Code))
                .Where(code=>code!="").Distinct(StringComparer.Ordinal).ToArray();
            if(languages.Length!=1)continue;
            string code=languages[0];
            var candidates=audio.Where(track=>!track.DependentAudio&&track.Codec==description.Codec&&
                track.Languages.Any(language=>Code(language.Code)==code&&!language.AudioDescription&&!language.SpokenSubtitles)&&
                !track.Languages.Any(language=>language.AudioDescription||language.SpokenSubtitles)).ToArray();
            if(candidates.Length==1)pairs.Add(new(candidates[0],description,code));
        }
        return pairs.ToArray();
    }

    private static TvAudioOption[] TransportAudioOptions(TvTransportProgramme[] programmes,int? selected,bool allProgrammes,bool radio)
    {
        if(selected==null&&programmes.Length==1)selected=programmes[0].Number;
        IEnumerable<TvAudioOption> Options(TvTransportProgramme program)
        {
            int? video=program.Tracks.FirstOrDefault(item=>item.Kind=="video"&&!item.ConditionalAccess)?.Pid;
            foreach(var track in program.Tracks.Where(track=>track.Kind=="audio"&&!track.ConditionalAccess&&!track.DependentAudio))
            {
                var languages=track.Languages.Select(language=>language.Code).Distinct(StringComparer.Ordinal).ToArray();
                string? code=languages.Length==1?languages[0]:null;
                yield return new($"{program.Name??"Programme"} ({program.Number}) · {track.Codec} · PID {track.Pid}",
                    $"ts:{program.Number}:{track.Pid}",code,false,true,
                    code!=null&&track.Languages.Any(language=>language.Code==code&&language.AudioDescription),
                    code!=null&&track.Languages.Any(language=>language.Code==code&&language.HearingImpaired),
                    Embedded:true,Program:program.Number,SourcePid:track.Pid,VideoPid:video,ProgramIds:[program.Number]);
            }
            foreach(var pair in TransportDescriptionPairs(program))
                yield return new($"{program.Name??"Programme"} ({program.Number}) · Main sound + audio description",
                    $"tsmix:{program.Number}:{pair.Main.Pid}:{pair.Description.Pid}",pair.Language,false,true,
                    AudioDescription:true,Embedded:true,Program:program.Number,SourcePid:pair.Description.Pid,
                    VideoPid:video,ProgramIds:[program.Number],ReceiverMixed:true,MixMainPid:pair.Main.Pid);
        }
        return programmes.Where(program=>!program.ConditionalAccess&&(allProgrammes||program.Number==selected)&&
            (radio||program.Tracks.Any(track=>track.Kind=="video"&&!track.ConditionalAccess))).SelectMany(Options).ToArray();
    }
    internal static TvVersion[] Rank(IEnumerable<TvVersion> versions,TvPolicy prefs,bool strict)=>
        versions.Where(x=>!strict || prefs.Languages.Contains(x.Language))
            .OrderBy(x=>prefs.LanguageRank(x.Language))
            .ThenBy(x=>prefs.PreferAudioDescription && !x.AudioDescription)
            .ThenBy(x=>prefs.PreferEnhancedSpeech && !x.EnhancedSpeech)
            .ThenByDescending(x=>x.Station.ReceptionPriority)
            .ThenByDescending(x=>x.Height).ThenByDescending(x=>x.Rate)
            .ThenByDescending(x=>x.DefaultTrack)
            .ThenBy(x=>prefs.CountryRank(x.Country)).ThenByDescending(x=>x.Checked)
            .ThenByDescending(x=>x.Station.Favorite).ThenBy(x=>x.Station.Id,StringComparer.Ordinal).ToArray();
}
