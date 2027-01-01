using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public static partial class TvLibrary
{
    internal static TvLine[] ParsePlaylist(TvDefinition source,byte[] bytes,string? address,TvLine[]? previous=null)
        =>ParsePlaylistDetailed(source,bytes,address,previous,CancellationToken.None).Stations;
    internal static (TvLine[] Stations,string[] Guides) ParsePlaylistDetailed(TvDefinition source,byte[] bytes,string? address,
        TvLine[]? previous,CancellationToken token)
    {
        if(bytes.Length>PlayMax)throw new FormatException(I18n.Diagnostic("Channel list greater than 16 MiB.", "0f798c810352"));
        if(bytes.Length>2 && bytes[0]==31 && bytes[1]==139)
        {
            using var raw=new MemoryStream(bytes,false);
            using var gzip=new GZipStream(raw,CompressionMode.Decompress);
            bytes=Limited(gzip,PlayMax,token);
        }
        string content;
        try{content=new UTF8Encoding(false,true).GetString(bytes);}
        catch(DecoderFallbackException){content=Encoding.Latin1.GetString(bytes);}
        string? origin=PublicList(address,out var uri)?uri.GetLeftPart(UriPartial.Path):null;
        var parsed=PlaylistReader.Parse(content,origin,catalog:true,kodi:source.Origin=="Kodi");
        if(parsed.Kind is not ("M3U" or "PLS" or "XSPF"))throw new FormatException(I18n.Diagnostic("Please open individual HLS playlists as a stream.", "75eb1c08957e"));
        var entries=new List<TvLine>();
        foreach(var item in parsed.Entries)
        {
            token.ThrowIfCancellationRequested();
            var info=item.Info;
            bool kodi=source.Origin=="Kodi" && info.Protocol=="KODI";
            if(!kodi && item.Location==null)continue;
            if((info.Protocol is "HTTP" or "HTTPS") && !PublicMedia(item.Location?.AbsoluteUri,out _))continue;
            string? url=item.Location?.AbsoluteUri;
            string identity=Hash(source.Id+"\n"+info.Id+"\n"+info.Name+"\n"+(item.Location?.GetLeftPart(UriPartial.Path)??"Kodi"));
            entries.Add(new(identity,info.Name,info.Protocol,info.Group,info.Country,info.Language,info.Id,
                source.Kind=="Radio" || info.Audio.Equals("Radio",StringComparison.OrdinalIgnoreCase),url,Public(item.Logo,out var logo)?logo.AbsoluteUri:null));
        }
        if(entries.Count==0)throw new FormatException(I18n.Diagnostic("No supported channels. Please open a single HLS playlist as a stream.", "0f5f280a8e0f"));
        // Distinct URLs can represent different streams even when they share
        // a path. Reuse saved IDs so favourites and guide mappings survive refreshes.
        var unique=entries.DistinctBy(x=>(x.Radio,x.Url??x.Id)).ToArray();
        var oldIds=(previous??[]).Where(x=>x.Url!=null).DistinctBy(x=>(x.Radio,x.Url))
            .ToDictionary(x=>(x.Radio,x.Url!),x=>x.Id);
        var oldFamilies=(previous??[]).DistinctBy(x=>x.Id).ToDictionary(x=>x.Id,x=>
            x.FamilyIdentity??DefaultFamily(x.Name,x.GuideKey,x.Id,x.Radio),StringComparer.Ordinal);
        var reserved=unique.Where(x=>x.Url!=null && oldIds.ContainsKey((x.Radio,x.Url)))
            .Select(x=>oldIds[(x.Radio,x.Url!)]).ToHashSet(StringComparer.Ordinal);
        // A provider can rotate the stream URL. Only a channel key which is
        // unique in both revisions and matches language/region/media kind may
        // inherit an ID when the exact URL is gone.
        static (bool Radio,string Guide,string Country,string Language) StableKey(TvLine x)=>
            (x.Radio,x.GuideKey.Trim(),x.Country.Trim().ToUpperInvariant(),Code(x.Language));
        var oldKeys=(previous??[]).Where(x=>!string.IsNullOrWhiteSpace(x.GuideKey))
            .GroupBy(StableKey).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Id);
        var newKeys=unique.Where(x=>!string.IsNullOrWhiteSpace(x.GuideKey))
            .GroupBy(StableKey).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
        var rotatedIds=unique.Where(x=>x.GuideKey.Length>0&&(x.Url==null||!oldIds.ContainsKey((x.Radio,x.Url))))
            .Select(x=>(Line:x,Key:StableKey(x))).Where(pair=>newKeys.Contains(pair.Key)&&
                oldKeys.TryGetValue(pair.Key,out var old)&&!reserved.Contains(old))
            .ToDictionary(pair=>pair.Line,pair=>oldKeys[pair.Key]);
        reserved.UnionWith(rotatedIds.Values);
        var used=new HashSet<string>(StringComparer.Ordinal);
        var result=new List<TvLine>(unique.Length);
        foreach(var entry in unique)
        {
            string id=entry.Id;
            if(entry.Url!=null && oldIds.TryGetValue((entry.Radio,entry.Url),out var saved))
                id=saved;
            else if(rotatedIds.TryGetValue(entry,out var rotated))
                id=rotated;
            else if(reserved.Contains(id) || used.Contains(id))
                id=Hash(id+"\n"+entry.Url+"\n"+entry.Radio);
            if(used.Add(id))result.Add(entry with{Id=id,FamilyIdentity=oldFamilies.GetValueOrDefault(id)??
                DefaultFamily(entry.Name,entry.GuideKey,id,entry.Radio)});
        }
        return (result.ToArray(),parsed.GuideAddresses.Where(value=>PublicList(value,out _)).Take(64).ToArray());
    }

    internal static TvProgramme[] ParseGuide(byte[] data,CancellationToken token)=>ParseGuideDetails(data,token).Programmes;

    internal static TvGuideData ParseGuideDetails(byte[] data,CancellationToken token)
    {
        if(data.Length>XmlMax)throw new FormatException(I18n.Diagnostic("Program guide too big.", "ff43d2029a8e"));
        using var raw=new MemoryStream(data,false);
        using var xml=new MemoryStream();
        if(data.Length>2 && data[0]==31 && data[1]==139)
        {
            using var gz=new GZipStream(raw,CompressionMode.Decompress,true);
            byte[] buffer=new byte[65536];
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int count=gz.Read(buffer);
                if(count==0)break;
                if(xml.Length+count>XmlMax)throw new FormatException(I18n.Diagnostic("Unpacked program guide greater than 64 MiB.", "b45dbae0fb74"));
                xml.Write(buffer,0,count);
            }
            xml.Position=0;
        }
        using var reader=XmlReader.Create(xml.Length==0?raw:xml,new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,IgnoreComments=true,MaxCharactersInDocument=XmlMax,MaxCharactersFromEntities=1024});
        reader.MoveToContent();
        if(reader.LocalName!="tv")throw new FormatException(I18n.Diagnostic("XMLTV program guide is expected.", "0d013aef456c"));
        var result=new List<TvProgramme>();
        var channels=new Dictionary<string,TvGuideChannel>(StringComparer.Ordinal);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(reader.NodeType!=XmlNodeType.Element || reader.Depth!=1)continue;
            if(reader.LocalName=="channel")
            {
                string id=Title(reader.GetAttribute("id"),128);
                if(id=="" || channels.ContainsKey(id))continue;
                if(channels.Count>=50000)throw new FormatException(I18n.Diagnostic("The program guide contains too many transmitter identifiers.", "11a391e00380"));
                using var entry=reader.ReadSubtree();
                var names=new List<string>(4);
                while(entry.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(names.Count==10 || entry.NodeType!=XmlNodeType.Element || entry.Depth!=1 || entry.LocalName!="display-name")continue;
                    using var field=entry.ReadSubtree();
                    var text=new StringBuilder();
                    while(field.Read() && text.Length<180)
                        if(field.Depth==1 && field.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                            text.Append(field.Value.AsSpan(0,Math.Min(180-text.Length,field.Value.Length)));
                    string name=Title(text.ToString(),180);
                    if(name!="" && !names.Contains(name,StringComparer.OrdinalIgnoreCase))names.Add(name);
                }
                channels.Add(id,new(id,names.ToArray()));
                continue;
            }
            if(reader.LocalName!="programme")continue;
            var key=Title(reader.GetAttribute("channel"),128);
            if(key=="" || !EpgHelper.TryParseTimestamp(reader.GetAttribute("start"),out var start))continue;
            string? stop=reader.GetAttribute("stop");
            bool estimated=string.IsNullOrWhiteSpace(stop);
            DateTimeOffset end=start;
            if(!estimated && (!EpgHelper.TryParseTimestamp(stop,out end) || end<=start ||
                end-start>TimeSpan.FromDays(3)))continue;
            using var program=reader.ReadSubtree();
            var item=ReadListing(program,key,start,end,token);
            if(item==null)continue;
            if(result.Count>=180000)throw new FormatException(I18n.Diagnostic("More than 180,000 shows. Please select a smaller program guide.", "8cc32e81f39a"));
            result.Add(item with{EndEstimated=estimated});
        }
        var completed=CompleteGuide(result,token);
        if(completed.Programmes.Length==0)throw new FormatException(I18n.Diagnostic("No full XMLTV broadcasts found.", "37233012bbf3"));
        return new(completed.Programmes,channels.Values.ToArray(),completed.Conflicts);
    }

    private static string? EpisodeLabel(string system,string value)
    {
        if(system=="onscreen")return value;
        if(system!="xmltv_ns" || value.Length>64)return null;
        var fields=value.Split('.');
        static int? Index(string part)=>int.TryParse(part.Split('/')[0].Trim(),NumberStyles.None,
            CultureInfo.InvariantCulture,out int number)&&number is >=0 and <99999?number+1:null;
        string code="";
        if(fields.Length>=1 && Index(fields[0]) is int season)code+=$"S{season:00}";
        if(fields.Length>=2 && Index(fields[1]) is int episode)code+=$"E{episode:00}";
        if(fields.Length>=3 && Index(fields[2]) is int part)code+=$" Part {part}";
        return code==""?null:code.Trim();
    }
    private static TvProgramme? ReadListing(XmlReader p,string key,DateTimeOffset start,DateTimeOffset end,CancellationToken token)
    {
        string? title=null,category=null,subtitle=null,original=null,desc=null,country=null,episode=null,year=null;
        bool subtitles=false,repeat=false,credits=false,described=false,hearing=false;
        var names=new List<string>(4);
        var audioLanguages=new List<string>();
        var subtitleLanguages=new List<string>();
        var subtitleTypes=new List<string>();
        var alternateTitles=new List<string>();
        var identifiers=new List<string>();
        void Add(List<string> values,string value)
        {
            if(values.Count<12 && value!="" && !values.Contains(value,StringComparer.OrdinalIgnoreCase))values.Add(value);
        }
        static string Text(XmlReader reader,int maximum)
        {
            using var field=reader.ReadSubtree();
            var text=new StringBuilder();
            while(field.Read() && text.Length<maximum)
                if(field.Depth==1 && field.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                    text.Append(field.Value.AsSpan(0,Math.Min(maximum-text.Length,field.Value.Length)));
            return Title(text.ToString().Replace('\n',' ').Replace('\r',' '),maximum);
        }
        static bool Hearing(string type)=>type is "deaf-signed" or "closed-caption" or "closed-captions" or "sdh" or "hearing-impaired";
        static bool Description(string type)=>type is "description" or "audio-description" or "audio-described" or "descriptive-audio";
        while(p.Read())
        {
            token.ThrowIfCancellationRequested();
            if(p.Depth==1)credits=p.NodeType==XmlNodeType.Element && p.LocalName=="credits";
            if(p.NodeType!=XmlNodeType.Element)continue;
            string name=p.LocalName;
            if(p.Depth==1)
            {
                if(name=="subtitles")
                {
                    subtitles=true;
                    string type=Title(p.GetAttribute("type"),48).ToLowerInvariant();
                    Add(subtitleTypes,type);
                    hearing|=Hearing(type);
                    using var sub=p.ReadSubtree();
                    while(sub.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if(sub.Depth!=1 || sub.NodeType!=XmlNodeType.Element || sub.LocalName!="language")continue;
                        string lang=sub.GetAttribute("lang")??"";
                        string subLanguage=Text(sub,80);
                        Add(subtitleLanguages,subLanguage!=""?subLanguage:Title(lang,35));
                    }
                    continue;
                }
                if(name=="audio")
                {
                    string type=Title(p.GetAttribute("type")??p.GetAttribute("role"),48).ToLowerInvariant();
                    described|=Description(type);hearing|=Hearing(type);
                    using var audio=p.ReadSubtree();
                    while(audio.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if(audio.Depth!=1 || audio.NodeType!=XmlNodeType.Element)continue;
                        if(audio.LocalName=="language")
                        {
                            string lang=audio.GetAttribute("lang")??"";
                            string audioLanguage=Text(audio,80);
                            Add(audioLanguages,audioLanguage!=""?audioLanguage:Title(lang,35));
                        }
                        else if(Description(audio.LocalName))described=true;
                        else if(Hearing(audio.LocalName))hearing=true;
                    }
                    continue;
                }
                if(Description(name)){described=true;continue;}
                if(Hearing(name)){hearing=true;continue;}
                if(name=="previously-shown"){repeat=true;continue;}
                if(name is not ("title" or "sub-title" or "desc" or "episode-num" or "category" or "language" or "orig-language"
                    or "country" or "date" or "artist"))continue;
            }
            else if(p.Depth!=2 || !credits || names.Count>=8 || name is not
                ("director" or "actor" or "presenter" or "guest" or "composer" or "artist"))continue;
            var system=p.GetAttribute("system")??"onscreen";
            int cap=name switch{"desc"=>512,"title"=>240,"sub-title"=>150,_=>80};
            string languageAttribute=p.GetAttribute("lang")??"";
            string value=Text(p,cap);
            if(value=="" && name is ("language" or "orig-language"))value=Title(languageAttribute,35);
            if(value.Length==0)continue;
            switch(name)
            {
                case "title":
                    if(title==null)title=value;
                    else if(!value.Equals(title,StringComparison.OrdinalIgnoreCase))Add(alternateTitles,value);
                    break;
                case "sub-title":subtitle??=value;break;
                case "category":category??=value;break;
                case "desc":desc??=value;break;
                case "language":Add(audioLanguages,value);break;
                case "orig-language":original??=value;break;
                case "country":country??=value;break;
                case "date":if(value.Length>=4 && value[..4].All(char.IsAsciiDigit))year??=value[..4];break;
                case "episode-num":
                    var code=EpisodeLabel(system,value);
                    if(code!=null && (episode==null || system=="xmltv_ns"))episode=code;
                    if(ProgrammeIdentifier(system,value) is {} identifier)Add(identifiers,identifier);
                    break;
                default:if(names.Count<8)names.Add(value);break;
            }
        }
        return title==null?null:new(key,title,start,end,category??"",subtitle,episode,desc,
            audioLanguages.Count==0?null:Title(string.Join(", ",audioLanguages),180),original,country,
            names.Count==0?null:Title(string.Join(", ",names),220),year,subtitles,repeat,
            SubtitleLanguage:subtitleLanguages.Count==0?null:Title(string.Join(", ",subtitleLanguages),180),
            SubtitleTypes:subtitleTypes.Count==0?null:Title(string.Join(", ",subtitleTypes),180),
            AudioDescribed:described,HearingImpaired:hearing,
            AlternateTitles:alternateTitles.Count==0?null:string.Join('\n',alternateTitles),
            ProgrammeIdentifiers:identifiers.Count==0?null:string.Join('\n',identifiers.Order(StringComparer.Ordinal)));
    }
    private static IEnumerable<TvProgramme> Shift(IEnumerable<TvProgramme> rows,int offset)
    {
        if(offset==0)return rows;
        if(offset is >840 or < -840)throw new FormatException(I18n.Diagnostic("Invalid EPG offset.", "5fff51da6721"));
        return rows.Where(p=>p.Start.Year>1 && p.End.Year<9999).Select(p=>p with{
            Start=p.Start.AddMinutes(offset),End=p.End.AddMinutes(offset)});
    }

    public static TvStation[] Stations(string? onlySource=null,DateTimeOffset? at=null)
    {
        var when=at??DateTimeOffset.UtcNow;
        TvConfig config;string profileRoot;
        lock(Gate){profileRoot=Storage.Root;config=Read();}
        var result=new List<TvStation>();
        var cache=new Dictionary<string,ILookup<string,TvProgramme>>(StringComparer.Ordinal);
        var fallbackReader=new GuideReadContext(config,profileRoot);
        var addresses=new Dictionary<(bool Radio,string Url),string>();
        var aliases=new Dictionary<string,string>(StringComparer.Ordinal);
        string Canonical(string family)
        {
            string root=family;
            while(aliases.TryGetValue(root,out var parent))root=parent;
            while(family!=root && aliases.TryGetValue(family,out var prior)){aliases[family]=root;family=prior;}
            return root;
        }
        void Link(string first,string second)
        {
            first=Canonical(first);second=Canonical(second);
            int order=StringComparer.Ordinal.Compare(first,second);
            if(order<0)aliases[second]=first;else if(order>0)aliases[first]=second;
        }
        foreach(var source in config.Enabled)
        {
            var definition=Resolve(config,source);
            if(definition.Kind=="EPG")continue;
            var snapshot=CatalogSnapshot(config,source,profileRoot);
            if(snapshot==null)continue;
            int listCorrection=config.TimeCorrection.GetValueOrDefault(source);
            foreach(var station in snapshot.Stations)
            {
                // Family identity is global across enabled lists even when a single list is displayed.
                bool manual=config.StationFamilies.TryGetValue(station.Id,out var family);
                family??=station.FamilyIdentity??DefaultFamily(station.Name,station.GuideKey,station.Id,station.Radio);
                if(!manual && station.Url is string url)
                {
                    var address=(station.Radio,url);
                    if(addresses.TryGetValue(address,out var existing))Link(existing,family);
                    else addresses[address]=family;
                }
                if(onlySource!=null&&source!=onlySource)continue;
                string guide=EffectiveGuide(config,source,station.Id);
                if(!cache.TryGetValue(guide,out var byId))
                {
                    var guideData=guide==source?snapshot:config.Enabled.Contains(guide)?CatalogSnapshot(config,guide,profileRoot):null;
                    var programmes=guideData==null?[]:ResolvedProgrammes(config,guideData);
                    byId=programmes.ToLookup(x=>x.ChannelId,StringComparer.Ordinal);
                    cache[guide]=byId;
                }
                string key=config.GuideKeys.GetValueOrDefault(station.Id,station.GuideKey);
                int correction=config.StationTimeCorrection.GetValueOrDefault(station.Id,listCorrection);
                DateTimeOffset reference;
                try{reference=when.AddMinutes(-correction);}
                catch(ArgumentOutOfRangeException){reference=correction>0?DateTimeOffset.MinValue:DateTimeOffset.MaxValue;}
                var currentSource=byId[key].FirstOrDefault(x=>x.Start<=reference && x.End>reference);
                var nextSource=byId[key].FirstOrDefault(x=>x.Start>reference);
                var current=currentSource==null?null:Shift([currentSource],correction).FirstOrDefault();
                var next=nextSource==null?null:Shift([nextSource],correction).FirstOrDefault();
                if(config.GuideFallbacks.TryGetValue(station.Id,out var fallbacks)&&fallbacks.Length>0)
                {
                    var merged=fallbackReader.ForStation(source,station.Id,station.GuideKey);
                    current=merged.FirstOrDefault(x=>x.Start<=when&&x.End>when);
                    next=merged.FirstOrDefault(x=>x.Start>when);
                }
                else
                {
                    if(current!=null)current=current with{GuideSource=guide,GuideCorrection=correction};
                    if(next!=null)next=next with{GuideSource=guide,GuideCorrection=correction};
                }
                var preference=config.ReceptionPreferences.GetValueOrDefault(station.Id);
                result.Add(new(station.Id,source,station.Name,station.Protocol,station.Group,station.Country,station.Language,key,
                    station.Radio,config.Favorites.Contains(station.Id),current,next,station.Logo!=null,definition.Tuner,
                    family,snapshot.Updated,!definition.Tuner && PublicMedia(station.Url,out var mediaAddress)?
                        Hash("tv-origin\n"+mediaAddress.IdnHost.ToLowerInvariant()):null,
                    preference?.Priority??0,preference?.Automatic??true));
            }
        }
        Require(profileRoot);
        return result.Where(x=>onlySource==null||x.SourceId==onlySource)
            .Select(x=>x with{GroupIdentity=Canonical(Family(x))}).OrderByDescending(x=>x.Favorite)
            .ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static TvStationGroup[] Grouped(string? source=null)=>Stations(source)
        .GroupBy(Family,StringComparer.Ordinal)
        .Select(g=>new TvStationGroup(g.Key,g.ToArray())).ToArray();

    // Resolve a complete guide only once per active list, even when thousands
    // of channels share an XMLTV document. The caller keeps it for this view.
    public static Dictionary<string,TvProgramme[]> Schedule(IEnumerable<TvStation> stations,CancellationToken token)
    {
        TvConfig config;string root;
        lock(Gate){root=Storage.Root;config=Read();}
        var result=new Dictionary<string,TvProgramme[]>(StringComparer.Ordinal);
        var context=new GuideReadContext(config,root);
        foreach(var station in stations.Where(s=>config.Enabled.Contains(s.SourceId)))
        {
            token.ThrowIfCancellationRequested();
            var rows=context.ForStation(station.SourceId,station.Id,station.GuideKey);
            if(rows.Length>0)result[station.Id]=rows;
        }
        Require(root);return result;
    }

    public static TvProgramme[] Programme(string source,string stationId)
    {
        lock(Gate)
        {
            var config=Read();
            var line=Station(source,stationId);
            return new GuideReadContext(config,Storage.Root).ForStation(source,stationId,line.GuideKey);
        }
    }

    public static TvGuideCandidate[] GuideCandidates(TvStation station,CancellationToken token,int limit=80,string? guideId=null)
    {
        if(limit is <1 or >200)throw new ArgumentOutOfRangeException(nameof(limit));
        TvLine line;
        TvSnapshot? snapshot;
        string current;
        lock(Gate)
        {
            var config=Read();
            line=Station(station.SourceId,station.Id);
            string effective=EffectiveGuide(config,station.SourceId,station.Id);
            string guide=guideId??effective;
            if(!config.Enabled.Contains(guide))return [];
            snapshot=Snapshot(guide);
            current=guide==effective?config.GuideKeys.GetValueOrDefault(line.Id,line.GuideKey):"";
        }
        if(snapshot==null)return [];
        var counts=snapshot.Programmes.CountBy(p=>p.ChannelId,StringComparer.Ordinal).ToDictionary(p=>p.Key,p=>p.Value);
        var channels=(snapshot.GuideChannels??[]).Concat(counts.Keys.Select(id=>new TvGuideChannel(id,[])))
            .DistinctBy(x=>x.Id,StringComparer.Ordinal);
        string name=Words(line.Name),family=DefaultFamily(line.Name,line.GuideKey,line.Id,line.Radio);
        string region=Region(station with{Name=line.Name,Country=line.Country});
        var candidates=new List<TvGuideCandidate>();
        foreach(var channel in channels)
        {
            token.ThrowIfCancellationRequested();
            int score=0;
            string reason="";
            if(current!="" && channel.Id==current){score=100;reason="Current assignment";}
            else if(line.GuideKey!="" && channel.Id==line.GuideKey){score=98;reason="Identifier from the sender list";}
            else if(channel.Names.Any(n=>Words(n)==name)){score=90;reason="Same sender name";}
            else if(channel.Names.Any(n=>DefaultFamily(n,channel.Id,channel.Id,line.Radio)==family))
            {score=80;reason="Similar name of the transmitter";}
            else if(name.Length>=3 && Words(channel.Id).Contains(name,StringComparison.Ordinal))
            {score=45;reason="Similar XMLTV identifier";}
            if(score==0)continue;
            string suffix=channel.Id.Split('.').Last();
            if(score<98 && region.Length==2 && suffix.Length==2 && suffix.All(char.IsAsciiLetter))
            {
                if(region.Equals(suffix,StringComparison.OrdinalIgnoreCase))score+=5;
                else{score-=15;reason+=" · Other regions are possible";}
            }
            candidates.Add(new(channel.Id,channel.Names.FirstOrDefault()??channel.Id,score,reason,counts.GetValueOrDefault(channel.Id)));
        }
        return candidates.OrderByDescending(c=>c.Score).ThenByDescending(c=>c.Programmes).ThenBy(c=>c.Name).Take(limit).ToArray();
    }
    public static TvProgramme[] GuidePreview(string guideId,string key,int correction,DateTimeOffset? at=null)
    {
        if(correction is < -840 or >840 || string.IsNullOrWhiteSpace(key) || Title(key,128)!=key)
            throw new FormatException(I18n.Diagnostic("Check the EPG identifier and time correction.", "aa1620a3a04e"));
        lock(Gate)
        {
            var config=Read();
            if(!config.Enabled.Contains(guideId))return [];
            var now=at??DateTimeOffset.UtcNow;
            var snapshot=Snapshot(guideId);
            return Shift(snapshot==null?[]:ResolvedProgrammes(config,snapshot).Where(p=>p.ChannelId==key),correction)
                .Where(p=>p.End>now).OrderBy(p=>p.Start).Take(12).ToArray();
        }
    }
}
