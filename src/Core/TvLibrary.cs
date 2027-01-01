using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace MultiTunnelDL.Core;

public sealed record TvSource(string Id,string Origin,string Kind,string Publisher,string Name,string Server,bool Enabled,
    bool Local,bool HasGuide,DateTimeOffset? Updated,int Count,string? EpgId,string[]? SuggestedGuideIds=null,string? CacheIssue=null,
    int GuideConflicts=0);
public sealed record TvProgramme(string ChannelId,string Title,DateTimeOffset Start,DateTimeOffset End,string Category,
    string? Subtitle=null,string? Episode=null,string? Description=null,string? Language=null,string? OriginalLanguage=null,
    string? Country=null,string? Credits=null,string? Year=null,bool Subtitles=false,bool Repeat=false,bool EndEstimated=false,
    string? SubtitleLanguage=null,string? SubtitleTypes=null,bool AudioDescribed=false,bool HearingImpaired=false,
    string? AlternateTitles=null,string? ProgrammeIdentifiers=null,int ConflictCount=0,bool ConflictResolved=false,
    string? GuideSource=null,bool GuideFallback=false,int GuideCorrection=0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Caption=>string.Join(" · ",new[]{Title,Episode,Subtitle}.Where(x=>!string.IsNullOrWhiteSpace(x)));
    [System.Text.Json.Serialization.JsonIgnore]
    public string Details=>string.Join(" · ",new[]{Category,Year,Country,Language,
        OriginalLanguage==null?null:"Original language "+OriginalLanguage,Subtitles?"UT "+SubtitleLanguage:null,
        SubtitleTypes,AudioDescribed?"Audio description":null,HearingImpaired?"Hearing impaired frame":null,Repeat?"Repeat":null,
        EndEstimated?"End estimated":null,GuideFallback?"Replacement EPG":null,
        ConflictCount>0?(ConflictResolved?"EPG selection confirmed":"EPG Contradiction · "+ConflictCount+" Alternative alternatives"):null,Credits}
        .Where(x=>!string.IsNullOrWhiteSpace(x)));
}
public sealed record TvStation(string Id,string SourceId,string Name,string Network,string Group,string Country,
    string Language,string GuideKey,bool Radio,bool Favorite,TvProgramme? Now,TvProgramme? Next,bool HasLogo=false,
    bool LocalTuner=false,string? GroupIdentity=null,DateTimeOffset? LastSuccess=null,string? ReceptionOrigin=null,
    int ReceptionPriority=0,bool AutomaticReception=true);
public sealed record TvStationGroup(string Identity,TvStation[] Alternatives);
internal sealed record TvDefinition(string Id,string Origin,string Kind,string Publisher,string Name,string Url,string? Guide,
    bool Local=false,bool Tuner=false,bool TunerUdp=false,string? MulticastInterface=null,string? MulticastSender=null,
    string? TunerHttpInterface=null,string? TunerHttpAdapter=null);
internal sealed record TvLine(string Id,string Name,string Protocol,string Group,string Country,string Language,string GuideKey,
    bool Radio,string? Url,string? Logo=null,string? FamilyIdentity=null);
internal sealed record TvRevision(string Address,string? ETag,DateTimeOffset? LastModified);
internal sealed record TvSnapshot(string SourceId,TvLine[] Stations,TvProgramme[] Programmes,DateTimeOffset Updated,
    TvRevision? ListRevision=null,TvRevision? GuideRevision=null,TvGuideChannel[]? GuideChannels=null,string[]? DiscoveredGuides=null,
    TvGuideConflict[]? GuideConflicts=null);
internal sealed record TvGuideChannel(string Id,string[] Names);
internal sealed record TvGuideData(TvProgramme[] Programmes,TvGuideChannel[] Channels,TvGuideConflict[]? Conflicts=null);
internal sealed record TvRefreshCache(TvSnapshot? Snapshot,string Revision,bool Damaged);
public sealed record TvGuideCandidate(string Key,string Name,int Score,string Reason,int Programmes);
public sealed record TvGuideOption(string Id,string Name,bool Enabled,bool Default,bool Current,DateTimeOffset? Updated);
internal sealed record TvConfig
{
    public TvPolicy? Policy {get;init;}
    public Dictionary<string,TvDefinition> Added {get;init;}=new();
    public HashSet<string> Enabled {get;init;}=[];
    public HashSet<string> Favorites {get;init;}=[];
    public Dictionary<string,string> Guides {get;init;}=new();
    public Dictionary<string,string[]> SuggestedGuides {get;init;}=new();
    public Dictionary<string,string> StationGuides {get;init;}=new();
    public Dictionary<string,TvGuideFallback[]> GuideFallbacks {get;init;}=new();
    public Dictionary<string,int> TimeCorrection {get;init;}=new();
    public Dictionary<string,int> StationTimeCorrection {get;init;}=new();
    public Dictionary<string,string> GuideKeys {get;init;}=new();
    public Dictionary<string,TvGuideChoice> GuideChoices{get;init;}=new();
    public Dictionary<string,int> GuideConflictCounts{get;init;}=new();
    public Dictionary<string,string> StationFamilies {get;init;}=new();
    public Dictionary<string,TvReceptionPreference> ReceptionPreferences {get;init;}=new();
    public Dictionary<string,int> Counts {get;init;}=new();
    public Dictionary<string,DateTimeOffset> Updated {get;init;}=new();
    public Dictionary<string,DateTimeOffset> Retry {get;init;}=new();
    public Dictionary<string,DateTimeOffset> RuleHistory {get;init;}=new();
    public Dictionary<string,TvRecordingRule> Rules {get;init;}=new();
    public Dictionary<string,TvReminder> Reminders {get;init;}=new();
    public Dictionary<string,TvUpdate> AutoUpdates {get;init;}=new();
    public Dictionary<string,string> RecordingProviders{get;init;}=new();
    public Dictionary<string,TvProviderLimit> RecordingProviderLimits{get;init;}=new();
    public Dictionary<string,int> RecordingTunerLimits{get;init;}=new();
    public Dictionary<string,TvEventGroup> EventGroups{get;init;}=new();
    public HashSet<string> WatchLater {get;init;}=[];
    public int RadioBufferSeconds {get;init;}
}

public static partial class TvLibrary
{
    internal const int PlayMax=16*1024*1024, XmlMax=64*1024*1024;
    internal static readonly object Gate=new();
    static readonly Lazy<TvDefinition[]> Defaults=new(LoadDefaults);
    internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..28];
    internal static string Title(string? text,int maximum=150)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Contains("://")||text.Contains("token=",StringComparison.OrdinalIgnoreCase))return "";
        return new string(text.Where(c=>!char.IsControl(c) && c is not ('\u202e' or '\u202d')).Take(maximum).ToArray()).Trim();
    }
    static TvDefinition[] LoadDefaults()
    {
        using var stream=typeof(Engine).Assembly.GetManifestResourceStream("TvSources.tsv")??throw new InvalidDataException();
        using var reader=new StreamReader(stream,Encoding.UTF8);
        var sources=new List<TvDefinition>();
        while(reader.ReadLine() is string line)
        {
            var a=line.Split('\t');
            if(a.Length is <5 or >6 || a[0] is not ("Kodi" or "Free TV") || !PublicList(a[4],out _))continue;
            sources.Add(new(Hash(a[0]+"\n"+a[4]),a[0],a[1],a[2],a[3],a[4],
                a.Length==6 && PublicList(a[5],out _)?a[5]:null));
        }
        return sources.DistinctBy(s=>s.Id).ToArray();
    }
    internal static bool Public(string? address,out Uri uri)
    {
        uri=null!;
        if(!Uri.TryCreate(address,UriKind.Absolute,out var parsed) || !Engine.PublicPluginUrl(parsed) ||
            parsed.UserInfo!="" || parsed.Fragment!="" || parsed.AbsoluteUri.Contains('\\'))return false;
        uri=parsed;
        return true;
    }
    internal static bool PublicMedia(string? address,out Uri uri)
    {
        if(Public(address,out uri))return true;
        if(!Uri.TryCreate(address,UriKind.Absolute,out var parsed) || parsed.Scheme!="http" ||
            parsed.Port is not (80 or 8000 or 8001 or 8080) || parsed.UserInfo!="" || parsed.Fragment!="" ||
            parsed.OriginalString.Any(c=>char.IsControl(c) || c=='\\') || parsed.AbsoluteUri.Length>8192)
            return false;
        // Restrict plain HTTP media to the same public DNS hosts as HTTPS.
        var secure=new UriBuilder(parsed){Scheme="https",Port=443}.Uri;
        if(!Engine.PublicPluginUrl(secure))return false;
        uri=parsed;
        return true;
    }
    internal static bool PublicList(string? address,out Uri uri)
    {
        if(Public(address,out uri))return true;
        return PublicMedia(address,out uri) && uri.Scheme=="http" && uri.Query=="";
    }

    private static string SettingsPath=>Path.Combine(Storage.Root,"theater-sources.dat");
    private static string CachePath(string id)
    {
        if(id.Length!=28 || !id.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Source identifier invalid.", "db6e89cb0847"));
        return Path.Combine(Storage.Root,"tv-"+id+".dat");
    }
    internal static void Require(string? root=null)
    {
        if(LocalUsers.Locked || root!=null && root!=Storage.Root)throw new IOException(I18n.Diagnostic("Profile is not open.", "7254adc93304"));
    }
    static TvConfig Read()
    {
        Require();
        return Storage.ReadProtected<TvConfig>(SettingsPath)??new();
    }
    static void Save(TvConfig config){Require();Storage.WriteProtected(SettingsPath,config);}
    internal static TvDefinition Resolve(TvConfig config,string id)=>
        config.Added.GetValueOrDefault(id)??Defaults.Value.FirstOrDefault(x=>x.Id==id)
            ??throw new FormatException(I18n.Diagnostic("The source is not there.", "faefc3172d31"));
    static TvSnapshot? Snapshot(string id)
    {
        var file=CachePath(id);
        string pending=file+".pending";
        if(File.Exists(pending))
        {
            var settings=Read();
            if(settings.Updated.TryGetValue(id,out var committed))
            {
                try
                {
                    var staged=ReadSnapshotFile(pending,id);
                    if(staged!=null && staged.Updated==committed)
                    {
                        try{File.Move(pending,file,true);}
                        catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
                        return staged;
                    }
                }
                catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or
                    System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
                {return ReadSnapshotFile(file,id);}
            }
            try{File.Delete(pending);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
        return ReadSnapshotFile(file,id);
    }
    private static TvSnapshot? ReadSnapshotFile(string file,string id)
    {
        if(!File.Exists(file))return null;
        if(new FileInfo(file).Length>128L*1024*1024)throw new InvalidDataException(I18n.Diagnostic("Local program data too large.", "9ee0ce7020b0"));
        var data=Storage.ReadProtected<TvSnapshot>(file);
        if(data?.SourceId!=id||data.Stations==null||data.Programmes==null||data.Updated==default)
            throw new InvalidDataException(I18n.Diagnostic("Inappropriate program data.", "4704300714f5"));
        return data;
    }
    private static bool DamagedCache(Exception error)=>error is IOException or System.Text.Json.JsonException or
        System.Security.Cryptography.CryptographicException;
    private static string? cacheIssueRoot;
    private static readonly Dictionary<string,string> cacheIssues=new(StringComparer.Ordinal);
    private static void SelectCacheIssues(string root)
    {
        if(cacheIssueRoot==root)return;
        cacheIssueRoot=root;cacheIssues.Clear();
    }
    private static string? CacheIssue(TvConfig config,string id)
    {
        SelectCacheIssues(Storage.Root);
        if(cacheIssues.TryGetValue(id,out var issue))return issue;
        if(config.Updated.ContainsKey(id)&&!File.Exists(CachePath(id))&&!File.Exists(CachePath(id)+".pending"))
            return "Saved data missing. Updated again.";
        return null;
    }
    private static TvSnapshot? CatalogSnapshot(TvConfig config,string id,string root)
    {
        lock(Gate)
        {
            Require(root);SelectCacheIssues(root);
            try
            {
                var snapshot=Snapshot(id);
                bool missing=snapshot==null&&config.Updated.ContainsKey(id);
                bool older=snapshot!=null&&config.Updated.TryGetValue(id,out var updated)&&snapshot.Updated<updated;
                if(missing||older)cacheIssues[id]=missing?"Saved data missing. Updated again.":
                    "Last usable version. Update again.";
                else cacheIssues.Remove(id);
                return snapshot;
            }
            catch(Exception error)when(DamagedCache(error)||error is UnauthorizedAccessException)
            {cacheIssues[id]="Stored data unreadable. Updated again.";return null;}
        }
    }
    private static string RefreshCacheRevision(TvConfig config,string id)
    {
        static object? FileRevision(string path)
        {
            var file=new FileInfo(path);
            return file.Exists?new{file.Length,file.LastWriteTimeUtc,file.CreationTimeUtc}:null;
        }
        string path=CachePath(id);
        return RuleRevision(new{Id=id,Committed=config.Updated.GetValueOrDefault(id),Active=FileRevision(path),
            Pending=FileRevision(path+".pending")});
    }
    internal static TvRefreshCache CacheForRefresh(string root,string id)
    {
        lock(Gate)
        {
            Require(root);
            var config=Read();
            TvSnapshot? snapshot=null;
            bool damaged=false;
            try{snapshot=Snapshot(id);}
            catch(Exception error)when(DamagedCache(error)){damaged=true;}
            if(snapshot==null&&(config.Updated.ContainsKey(id)||File.Exists(CachePath(id))))damaged=true;
            if(snapshot!=null&&config.Updated.TryGetValue(id,out var committed)&&snapshot.Updated!=committed)damaged=true;
            SelectCacheIssues(root);
            if(damaged)cacheIssues[id]="Incomplete or unreadable stored data. Update again.";
            else cacheIssues.Remove(id);
            return new(snapshot,RefreshCacheRevision(config,id),damaged);
        }
    }
    internal static TvSnapshot? CachedBroadcast(string root,string id)
    {
        lock(Gate)
        {
            Require(root);
            return Snapshot(id);
        }
    }
    internal static BroadcastRefresh CompareBroadcast(TvSnapshot? previous,TvSnapshot current,bool epg,bool preview)
    {
        static (int Added,int Removed,int Changed) Compare<T,TKey>(IEnumerable<T> before,IEnumerable<T> after,
            Func<T,TKey> key) where TKey:notnull
        {
            var old=before.DistinctBy(key).ToDictionary(key);
            int added=0,changed=0;
            foreach(var entry in after.DistinctBy(key))
            {
                if(!old.Remove(key(entry),out var saved))added++;
                else if(!EqualityComparer<T>.Default.Equals(saved,entry))changed++;
            }
            return (added,old.Count,changed);
        }
        var stations=Compare((previous?.Stations??[]).Select(x=>x with{FamilyIdentity=null}),
            current.Stations.Select(x=>x with{FamilyIdentity=null}),x=>x.Id);
        var programmes=Compare(previous?.Programmes??[],current.Programmes,x=>(x.ChannelId,x.Start));
        var channels=Compare((previous?.GuideChannels??[]).Select(x=>(x.Id,Names:string.Join("\n",x.Names))),
            (current.GuideChannels??[]).Select(x=>(x.Id,Names:string.Join("\n",x.Names))),x=>x.Id);
        var guideSources=Compare(previous?.DiscoveredGuides??[],current.DiscoveredGuides??[],address=>address);
        var guideConflicts=Compare((previous?.GuideConflicts??[]).Select(item=>(item.Channel,item.Start,item.Revision)),
            (current.GuideConflicts??[]).Select(item=>(item.Channel,item.Start,item.Revision)),item=>(item.Channel,item.Start));
        return new(epg?current.Programmes.Length:current.Stations.Length,stations.Added,stations.Removed,stations.Changed,
            programmes.Added,programmes.Removed,programmes.Changed,preview,
            stations==(0,0,0) && programmes==(0,0,0) && channels==(0,0,0) && guideSources==(0,0,0)&&guideConflicts==(0,0,0),
            channels.Added,channels.Removed,channels.Changed,guideSources.Added,guideSources.Removed,
            AddedGuideConflicts:guideConflicts.Added,RemovedGuideConflicts:guideConflicts.Removed,ChangedGuideConflicts:guideConflicts.Changed);
    }

    public static TvSource[] Sources()
    {
        lock(Gate)
        {
            var settings=Read();
            return settings.Added.Values.Concat(Defaults.Value).DistinctBy(x=>x.Id).Select(s=>new TvSource(s.Id,s.Origin,
                s.Kind,s.Publisher,s.Name,s.Local?"Local":(new Uri(s.Url).Scheme=="http"?"HTTP · ":"")+new Uri(s.Url).IdnHost,settings.Enabled.Contains(s.Id),
                s.Local,s.Guide!=null || settings.SuggestedGuides.GetValueOrDefault(s.Id)?.Length>0,
                settings.Updated.TryGetValue(s.Id,out var value)?value:null,
                settings.Counts.GetValueOrDefault(s.Id),settings.Guides.GetValueOrDefault(s.Id),
                settings.SuggestedGuides.GetValueOrDefault(s.Id),CacheIssue(settings,s.Id),settings.GuideConflictCounts.GetValueOrDefault(s.Id))).ToArray();
        }
    }

    public static void Enable(string id,bool enable)
    {
        lock(Gate)
        {
            var config=Read();
            Resolve(config,id);
            if(enable)config.Enabled.Add(id);else config.Enabled.Remove(id);
            Save(config);
        }
    }

    public static void MapGuide(string sourceId,string? guideId)
    {
        lock(Gate)
        {
            var config=Read();
            if(Resolve(config,sourceId).Kind=="EPG")throw new FormatException(I18n.Diagnostic("Please select a channel list.", "9ab53628cc0d"));
            if(guideId==null)config.Guides.Remove(sourceId);
            else
            {
                if(Resolve(config,guideId).Kind!="EPG")throw new FormatException(I18n.Diagnostic("Select XMLTV program guides.", "b9cded27a244"));
                config.Guides[sourceId]=guideId;
            }
            Save(config);
        }
    }
    private static string EffectiveGuide(TvConfig config,string source,string station)=>
        config.StationGuides.GetValueOrDefault(station,config.Guides.GetValueOrDefault(source,source));
    public static TvGuideOption[] GuideOptions(string sourceId,string stationId)
    {
        lock(Gate)
        {
            var config=Read();
            _=Station(sourceId,stationId);
            string normal=config.Guides.GetValueOrDefault(sourceId,sourceId);
            string selected=EffectiveGuide(config,sourceId,stationId);
            return config.Added.Values.Concat(Defaults.Value).DistinctBy(s=>s.Id)
                .Where(s=>s.Id==normal || s.Id==selected || config.GuideFallbacks.GetValueOrDefault(stationId)?.Any(f=>f.Guide==s.Id)==true ||
                    config.SuggestedGuides.GetValueOrDefault(sourceId)?.Contains(s.Id)==true ||
                    config.Enabled.Contains(s.Id) && (s.Kind=="EPG" || s.Guide!=null || s.Id==sourceId))
                .Select(s=>new TvGuideOption(s.Id,s.Name,config.Enabled.Contains(s.Id),s.Id==normal,s.Id==selected,
                    config.Updated.TryGetValue(s.Id,out var updated)?updated:null))
                .OrderByDescending(s=>s.Default).ThenByDescending(s=>s.Current).ThenBy(s=>s.Name).ToArray();
        }
    }

    public static int TimeCorrection(string sourceId,string? stationId=null)
    {
        lock(Gate)
        {
            var settings=Read();
            return stationId!=null && settings.StationTimeCorrection.TryGetValue(stationId,out int own)?own:
                settings.TimeCorrection.GetValueOrDefault(sourceId);
        }
    }
    internal static bool HasStationCorrection(string stationId)
    {
        lock(Gate)return Read().StationTimeCorrection.ContainsKey(stationId);
    }
    public static void MapStation(string sourceId,string id,string? key,int? correction=null,bool stationOnly=false,
        string? guideId=null,bool replaceGuide=false)
    {
        lock(Gate)
        {
            var config=Read();
            if(Snapshot(sourceId)?.Stations.Any(x=>x.Id==id)!=true)throw new FormatException(I18n.Diagnostic("The transmitter is missing.", "48c31dd8994c"));
            if(replaceGuide)
            {
                if(string.IsNullOrEmpty(guideId))config.StationGuides.Remove(id);
                else
                {
                    var guide=Resolve(config,guideId);
                    if(!config.Enabled.Contains(guideId) || guide.Kind!="EPG" && guide.Guide==null &&
                        Snapshot(guideId)?.Programmes.Length is not >0)
                        throw new FormatException(I18n.Diagnostic("Select an activated program guide.", "23d0e1b0c139"));
                    config.StationGuides[id]=guideId;
                }
            }
            if(correction is int minutes)
            {
                if(minutes is < -840 or >840)throw new FormatException(I18n.Diagnostic("The EPG offset is limited to 14 hours.", "60d29214dc24"));
                if(stationOnly)config.StationTimeCorrection[id]=minutes;
                else
                {
                    config.StationTimeCorrection.Remove(id);
                    if(minutes==0)config.TimeCorrection.Remove(sourceId);else config.TimeCorrection[sourceId]=minutes;
                }
            }
            if(string.IsNullOrWhiteSpace(key))config.GuideKeys.Remove(id);
            else if(Title(key,128)!=key)throw new FormatException(I18n.Diagnostic("Invalid transmitter detection.", "4207879ba14f"));
            else config.GuideKeys[id]=key;
            Save(config);
        }
    }

    public static string[] SavedMovies(){lock(Gate)return Read().WatchLater.ToArray();}
    public static bool Bookmark(string id,bool movie=false)
    {
        lock(Gate)
        {
            var config=Read();
            var marks=movie?config.WatchLater:config.Favorites;
            bool add=marks.Add(id);
            if(!add)marks.Remove(id);
            Save(config);
            return add;
        }
    }

    internal static TvDefinition Online(string origin,string type,string publisher,string name,string url,string? guide)
    {
        if(!PublicList(url,out var source) || !string.IsNullOrWhiteSpace(guide) && !PublicList(guide,out _))
            throw new FormatException(I18n.Diagnostic("Specify a public HTTPS address or an HTTP address without access data and parameters.", "de1f9d6e7802"));
        if(string.IsNullOrWhiteSpace(guide))guide=null;
        if(type is not ("EPG" or "TV" or "Radio"))throw new FormatException(I18n.Diagnostic("Invalid nature of source.", "96c595e51079"));
        return new(Hash(origin+"\n"+source.AbsoluteUri),origin,type,Title(publisher),Title(name).Length==0?source.IdnHost:Title(name),
            source.AbsoluteUri,guide);
    }

    public static string AddStream(string name,string address,bool radio=false)
    {
        if(!PublicMedia(address,out var link))throw new FormatException(I18n.Diagnostic("Enter public HTTP or HTTPS sender address.", "3d3385a2730a"));
        string id=Hash("stream\n"+link.AbsoluteUri);
        var label=Title(name);
        if(label=="")label=link.IdnHost;
        var source=new TvDefinition(id,"Own files",radio?"Radio":"TV","Direktstream",label,"",null,true);
        var channel=new TvLine(Hash(id),label,link.Scheme.ToUpperInvariant(),"Direktstreams","","","",radio,link.AbsoluteUri);
        Commit(Storage.Root,source,new(id,[channel],[],DateTimeOffset.UtcNow),true);
        return id;
    }
    public static string AddTuner(string name,string address,bool radio=false,bool udp=false)
    {
        var (uri,_)=TunerConfig.Parse(address);
        string id=Hash("tuner\n"+uri.AbsoluteUri+"\n"+radio+(udp?"\nUDP":""));
        var label=Title(name);
        if(label=="")label="Home tuner";
        var source=new TvDefinition(id,"Own files",radio?"Radio":"TV","Home tuner",label,"",null,true,true,udp);
        var channel=new TvLine(Hash(id),label,"RTSP",udp?"Home network · RTP/UDP":"Home network · RTP/TCP","","","",radio,uri.AbsoluteUri);
        Commit(Storage.Root,source,new(id,[channel],[],DateTimeOffset.UtcNow),true);
        return id;
    }
    internal static string AddMulticast(string name,string address,string adapter,string sender,bool radio=false)
    {
        var target=TunerConfig.ParseMulticast(address,adapter,sender);
        string id=Hash("multicast\n"+target.Address.AbsoluteUri+"\n"+target.LocalInterface+"\n"+target.Sender+"\n"+radio);
        string label=Title(name);
        if(label=="")label="Home network multicast";
        var source=new TvDefinition(id,"Own files",radio?"Radio":"TV","Home network multicast",label,"",null,true,true,true,
            target.LocalInterface!.ToString(),target.Sender!.ToString());
        var channel=new TvLine(Hash(id),label,target.Address.Scheme.ToUpperInvariant(),"Home Network · Multicast","","","",radio,target.Address.AbsoluteUri);
        Commit(Storage.Root,source,new(id,[channel],[],DateTimeOffset.UtcNow),true);
        return id;
    }
    internal static TunerTarget TunerEndpoint(string source,string station)
    {
        lock(Gate)
        {
            var config=Read();
            var definition=Resolve(config,source);
            if(!definition.Local || !definition.Tuner || !config.Enabled.Contains(source))
                throw new FormatException(I18n.Diagnostic("Add and activate the Homenet Tuner as your own source first.", "3e2fc4a99ca6"));
            var entry=Station(source,station);
            if(definition.MulticastInterface!=null && definition.MulticastSender!=null && (entry.Protocol is "UDP" or "RTP"))
                return TunerConfig.ParseMulticast(entry.Url,definition.MulticastInterface,definition.MulticastSender);
            if(definition.TunerHttpInterface!=null&&definition.TunerHttpAdapter!=null&&entry.Protocol=="HTTP")
                return TunerConfig.ParseHttp(entry.Url,definition.TunerHttpInterface,definition.TunerHttpAdapter);
            if(entry.Protocol!="RTSP")throw new FormatException(I18n.Diagnostic("Invalid home network tuner.", "3793ca6d8fbd"));
            var (address,endpoint)=TunerConfig.Parse(entry.Url);
            return new(address,endpoint,definition.TunerUdp);
        }
    }

    public static string AddUrl(string type,string name,string url,string? guide=null)
    {
        var s=Online("Free TV",type,"Own list",name,url,guide);
        Register(s);
        return s.Id;
    }
    internal static void Register(TvDefinition def)
    {
        lock(Gate)
        {
            var settings=Read();
            if(!Defaults.Value.Any(x=>x.Id==def.Id))settings.Added[def.Id]=def;
            Save(settings);
        }
    }

    public static void Remove(string id)
    {
        lock(Gate)
        {
            var settings=Read();
            Resolve(settings,id);
            settings.Enabled.Remove(id);settings.Added.Remove(id);settings.Guides.Remove(id);settings.SuggestedGuides.Remove(id);
            foreach(var key in settings.SuggestedGuides.Keys.ToArray())
                settings.SuggestedGuides[key]=settings.SuggestedGuides[key].Where(guide=>guide!=id).ToArray();
            settings.AutoUpdates.Remove(id);settings.TimeCorrection.Remove(id);settings.Counts.Remove(id);settings.Retry.Remove(id);settings.Updated.Remove(id);
            settings.GuideConflictCounts.Remove(id);
            foreach(var choice in settings.GuideChoices.Where(item=>item.Value.Guide==id).Select(item=>item.Key).ToArray())
                settings.GuideChoices.Remove(choice);
            if(settings.RecordingProviders.Remove(id,out var group) && !settings.RecordingProviders.ContainsValue(group))
                settings.RecordingProviderLimits.Remove(group);
            foreach(var key in settings.Guides.Where(x=>x.Value==id).Select(x=>x.Key).ToArray())settings.Guides.Remove(key);
            foreach(var key in settings.StationGuides.Where(x=>x.Value==id).Select(x=>x.Key).ToArray())
            {
                settings.StationGuides.Remove(key);settings.GuideKeys.Remove(key);
            }
            foreach(var key in settings.GuideFallbacks.Keys.ToArray())
            {
                var remaining=settings.GuideFallbacks[key].Where(x=>x.Guide!=id).ToArray();
                if(remaining.Length==0)settings.GuideFallbacks.Remove(key);
                else settings.GuideFallbacks[key]=remaining;
            }
            foreach(var station in CatalogSnapshot(settings,id,Storage.Root)?.Stations??[])
            {
                settings.GuideKeys.Remove(station.Id);
                settings.Favorites.Remove(station.Id);
                settings.StationFamilies.Remove(station.Id);
                settings.ReceptionPreferences.Remove(station.Id);
                settings.StationTimeCorrection.Remove(station.Id);
                settings.StationGuides.Remove(station.Id);
                settings.GuideFallbacks.Remove(station.Id);
            }
            Save(settings);
            File.Delete(CachePath(id));
            File.Delete(CachePath(id)+".pending");
            SelectCacheIssues(Storage.Root);cacheIssues.Remove(id);
        }
    }

    internal static void Commit(string root,TvDefinition source,TvSnapshot data,bool local=false,
        bool checkRevision=false,DateTimeOffset? previousUpdated=null,string? refreshRevision=null)
    {
        lock(Gate)
        {
            Require(root);
            var settings=Read();
            if(local)settings.Added[source.Id]=source;
            else if(Resolve(settings,source.Id)!=source || !settings.Enabled.Contains(source.Id))
                throw new OperationCanceledException(I18n.Diagnostic("Source has been changed or switched off.", "008d1bbcb944"));
            if(refreshRevision!=null&&RefreshCacheRevision(settings,source.Id)!=refreshRevision||
                refreshRevision==null&&checkRevision&&Snapshot(source.Id)?.Updated!=previousUpdated)
                throw new OperationCanceledException(I18n.Diagnostic("Source has already been updated by another retrieval.", "b1ecb6b572d4"));
            settings.Updated[source.Id]=data.Updated;
            settings.Counts[source.Id]=source.Kind=="EPG"?data.Programmes.Length:data.Stations.Length;
            settings.GuideConflictCounts[source.Id]=data.Programmes.Count(programme=>programme.ConflictCount>0);
            settings.Retry.Remove(source.Id);
            if(source.Kind!="EPG" && data.DiscoveredGuides!=null)
            {
                var suggested=new List<string>();
                foreach(string address in data.DiscoveredGuides.Distinct(StringComparer.Ordinal).Take(64))
                {
                    if(!PublicList(address,out var guide) || source.Guide==guide.AbsoluteUri)continue;
                    var definition=Online(source.Origin,"EPG",source.Publisher,source.Name+" · "+guide.IdnHost,
                        guide.AbsoluteUri,null);
                    if(!settings.Added.ContainsKey(definition.Id) && !Defaults.Value.Any(x=>x.Id==definition.Id))
                        settings.Added[definition.Id]=definition;
                    suggested.Add(definition.Id);
                }
                settings.SuggestedGuides[source.Id]=suggested.Distinct().ToArray();
            }
            if(data.Programmes.Length!=0)
            {
                long length=0;
                foreach(var listing in data.Programmes)
                {
                    length+=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(listing,Storage.Json).Length+1;
                    if(length>105L*1024*1024)throw new FormatException(I18n.Diagnostic("Program data too big. Please select a regional list.", "6799eba275ef"));
                }
            }
            int maximum=Math.Clamp(settings.AutoUpdates.GetValueOrDefault(source.Id)?.MaximumCacheMiB??128,8,128);
            string path=CachePath(source.Id),pending=path+".pending";
            if(File.Exists(pending))
            {
                try{_=Snapshot(source.Id);}
                catch(Exception error)when(refreshRevision!=null&&DamagedCache(error)){}
                if(File.Exists(pending))
                {
                    // A valid committed pending version must be published first.
                    // A damaged pending record can be replaced by the newly verified
                    // snapshot while the previous active file remains available.
                    TvSnapshot? staged=null;
                    try{staged=ReadSnapshotFile(pending,source.Id);}
                    catch(Exception error)when(refreshRevision!=null&&DamagedCache(error)){}
                    if(refreshRevision==null||staged!=null)
                        throw new IOException(I18n.Diagnostic("The previous source update has not yet been published.", "a0dce38f6c42"));
                }
            }
            Storage.WriteProtected(pending,data,maximum*1024L*1024);
            try{Save(settings);}
            catch
            {
                try{File.Delete(pending);}
                catch(Exception cleanup) when(cleanup is IOException or UnauthorizedAccessException){}
                throw;
            }
            try{File.Move(pending,path,true);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException)
            {
                // The committed configuration identifies the durable pending
                // snapshot. A later reader can use or publish it without losing the update.
            }
            SelectCacheIssues(root);cacheIssues.Remove(source.Id);
        }
    }
    internal static TvDefinition Selected(string id)
    {
        lock(Gate)return Selected(Read(),id);
    }
    private static TvDefinition Selected(TvConfig config,string id)
    {
        if(!config.Enabled.Contains(id))throw new FormatException("Select the source first.");
        if(config.Retry.TryGetValue(id,out var until) && until>DateTimeOffset.UtcNow)
            throw new IOException($"{I18n.Diagnostic("The source is back off", "c6508bf70b26")} {until.LocalDateTime:g} {I18n.Diagnostic("Available.", "a7a9ced1931f")}");
        return Resolve(config,id);
    }
    internal static void WaitUntil(string root,TvDefinition source,DateTimeOffset until)
    {
        lock(Gate)
        {
            Require(root);
            var config=Read();
            if(!config.Enabled.Contains(source.Id)||Resolve(config,source.Id)!=source)
                throw new OperationCanceledException(I18n.Diagnostic("Source has been changed or switched off.", "008d1bbcb944"));
            if(config.Retry.GetValueOrDefault(source.Id)>=until)return;
            config.Retry[source.Id]=until;
            Save(config);
        }
    }
    internal static TvLine Station(string source,string id)
    {
        lock(Gate)
        {
            if(!Read().Enabled.Contains(source))throw new FormatException("Source is deactivated.");
            return Snapshot(source)?.Stations.FirstOrDefault(x=>x.Id==id)??throw new FormatException(I18n.Diagnostic("No station found.", "3c175e1737f0"));
        }
    }
    internal static void SetStationFamily(TvStation source,TvStation? target,bool separate=false)
    {
        lock(Gate)
        {
            var config=Read();
            var entry=Station(source.SourceId,source.Id);
            if(target!=null)
            {
                var other=Station(target.SourceId,target.Id);
                if(entry.Radio!=other.Radio || entry.Id==other.Id)
                    throw new FormatException(I18n.Diagnostic("Select another transmitter of the same type of media.", "54c30626f05b"));
                config.StationFamilies[entry.Id]=config.StationFamilies.GetValueOrDefault(other.Id)??
                    other.FamilyIdentity??DefaultFamily(other.Name,other.GuideKey,other.Id,other.Radio);
            }
            else if(separate)config.StationFamilies[entry.Id]=(entry.Radio?"radio:":"tv:")+"single:"+entry.Id;
            else config.StationFamilies.Remove(entry.Id);
            Save(config);
        }
    }
}
