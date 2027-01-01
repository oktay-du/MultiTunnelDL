using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record TvImport(int Lists,int Guides,int Channels,int Entries,int Ignored,string[] SourceIds);
public sealed record TvImportSource(string Id,string Name,string Origin,string Kind,bool Local,int Channels,int Programmes);
public sealed record TvImportReview(TvImport Summary,TvImportSource[] Sources,string Revision);
public sealed record TvImportChange(string Path,bool Kodi,string Revision,bool Confirm=false,string[]? Selected=null);

public static partial class TvLibrary
{
    public static string KodiPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Kodi");

    internal static byte[] Limited(Stream input,int cap,CancellationToken token)
    {
        using var buffer=new MemoryStream();
        byte[] chunk=new byte[65536];
        int length;
        while((length=input.Read(chunk))>0)
        {
            token.ThrowIfCancellationRequested();
            if(buffer.Length+length>cap)throw new InvalidDataException(I18n.Diagnostic("Source exceeds the size limit.", "d6ecb9c45829"));
            buffer.Write(chunk,0,length);
        }
        return buffer.ToArray();
    }

    private sealed class ImportSession(string origin,string selected,CancellationToken token,bool prepare):IDisposable
    {
        readonly string root=Storage.Root;
        readonly HashSet<string> ids=[];
        readonly Dictionary<string,string> playlists=new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> guides=new(StringComparer.OrdinalIgnoreCase);
        readonly List<TvImportSource> descriptions=[];
        readonly List<(TvDefinition Definition,TvSnapshot? Data)> prepared=[];
        readonly IncrementalHash digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int ignored,channels,entries,lists,epg,files;
        long remaining=256L*1024*1024;

        void Remember(TvDefinition def)
        {
            if(!ids.Add(def.Id))return;
            if(ids.Count>2048)throw new InvalidDataException(I18n.Diagnostic("Too many sources in this package.", "204497b0240a"));
            Require(root);
            descriptions.Add(new(def.Id,def.Name,def.Origin,def.Kind,def.Local,0,0));
            if(prepare)prepared.Add((def,null));
            if(def.Kind=="EPG")epg++;else lists++;
        }

        private void HashInput(string name,long size,byte[]? data)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(name+"\n"+size+"\n"));
            if(data!=null)digest.AppendData(SHA256.HashData(data));
        }

        public TvImportReview Review()
        {
            Require(root);token.ThrowIfCancellationRequested();
            digest.AppendData(Encoding.UTF8.GetBytes(root+"\n"+origin+"\n"+selected+"\n"+ignored));
            string revision=Convert.ToHexStringLower(digest.GetHashAndReset());
            return new(new(lists,epg,channels,entries,ignored,ids.ToArray()),descriptions.ToArray(),revision);
        }
        public TvImport Apply(TvImportReview review,string[]? selectedIds=null)
        {
            Require(root);token.ThrowIfCancellationRequested();
            var committed=new HashSet<string>();
            int loadedLists=0,loadedGuides=0,loadedChannels=0,loadedEntries=0,failed=review.Summary.Ignored;
            var selected=selectedIds==null?ids:selectedIds.ToHashSet(StringComparer.Ordinal);
            if(selectedIds==null && selected.Count==0)return review.Summary;
            if(selected.Count==0 || selected.Count>2048 || selected.Any(id=>!ids.Contains(id)) ||
                selectedIds!=null && selected.Count!=selectedIds.Length)
                throw new FormatException(I18n.Diagnostic("Select only unique sources from the import preview.", "b187aee85614"));
            foreach(var item in prepared.Where(item=>selected.Contains(item.Definition.Id)))
            {
                token.ThrowIfCancellationRequested();
                Require(root);
                try
                {
                    if(item.Data==null)Register(item.Definition);
                    else
                    {
                        var snapshot=item.Data;
                        if(snapshot.DiscoveredGuides!=null)
                            snapshot=snapshot with{DiscoveredGuides=snapshot.DiscoveredGuides.Where(address=>
                                selected.Contains(Online(item.Definition.Origin,"EPG",item.Definition.Publisher,
                                    item.Definition.Name,address,null).Id)).ToArray()};
                        Commit(root,item.Definition,snapshot,true);
                    }
                    committed.Add(item.Definition.Id);
                    if(item.Definition.Kind=="EPG")loadedGuides++;else loadedLists++;
                    loadedChannels+=item.Data?.Stations.Length??0;
                    loadedEntries+=item.Data?.Programmes.Length??0;
                }
                catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException or InvalidDataException)
                {failed++;}
            }
            foreach(var (name,id) in playlists)
                if(guides.TryGetValue(name,out string? guide) && committed.Contains(id) && committed.Contains(guide))
                {
                    lock(Gate)
                    {
                        if(!Read().Guides.ContainsKey(id))MapGuide(id,guide);
                    }
                }
            return new(loadedLists,loadedGuides,loadedChannels,loadedEntries,failed,committed.ToArray());
        }

        void Pvr(byte[] content,string publisher)
        {
            using var input=new MemoryStream(content,false);
            using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=2*1024*1024});
            var doc=XDocument.Load(reader);
            var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var e in doc.Descendants().Where(element=>element.Name.LocalName=="setting"))
            {
                token.ThrowIfCancellationRequested();
                if(e.Attribute("id") is not XAttribute key)continue;
                string? value=(string?)e.Attribute("value")??e.Elements().FirstOrDefault(element=>element.Name.LocalName=="value")?.Value??
                    (!e.HasElements?e.Value:null);
                if(string.IsNullOrWhiteSpace(value))
                    value=(string?)e.Attribute("default")??e.Elements().FirstOrDefault(element=>element.Name.LocalName=="default")?.Value;
                if(!string.IsNullOrWhiteSpace(value))fields[key.Value]=value.Trim();
            }
            string label=Title(fields.GetValueOrDefault("kodi_addon_instance_name"));
            if(label=="")label=publisher;
            if(fields.GetValueOrDefault("kodi_addon_instance_enabled")?.Equals("false",StringComparison.OrdinalIgnoreCase)==true)
                label+=" · Deactivated in Kodi";
            var groups=new Dictionary<string,(string? Playlist,string? Guide,bool Radio)>(StringComparer.Ordinal);
            string[] playlistKeys=["iptvm3uurl","radiom3uurl","radioplaylisturl","playlisturl","m3uurl","playlist","m3u"];
            string[] guideKeys=["xmltvurl","guideurl","epgurl","xmltv","guide","epg"];
            foreach(var (key,value) in fields)
            {
                string canonical=new(key.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
                string? playlist=playlistKeys.FirstOrDefault(candidate=>canonical.StartsWith(candidate,StringComparison.Ordinal));
                string? guide=guideKeys.FirstOrDefault(candidate=>canonical.StartsWith(candidate,StringComparison.Ordinal));
                string? prefix=playlist??guide;
                if(prefix==null || !PublicList(value,out var uri))continue;
                string suffix=canonical[prefix.Length..];
                if(suffix.Length>4 || !suffix.All(char.IsAsciiDigit))continue;
                bool radio=playlist?.StartsWith("radio",StringComparison.Ordinal)==true;
                string group=radio?"radio"+suffix:suffix;
                var current=groups.GetValueOrDefault(group);
                groups[group]=(playlist!=null?uri.AbsoluteUri:current.Playlist,guide!=null?uri.AbsoluteUri:current.Guide,radio||current.Radio);
            }
            foreach(var (suffix,group) in groups.OrderBy(pair=>pair.Key,StringComparer.Ordinal))
            {
                string name=suffix==""?label:label+" · "+suffix;
                if(PublicList(group.Playlist,out var url))
                    Remember(Online("Kodi",group.Radio?"Radio":"TV",publisher,name,url.AbsoluteUri,
                        PublicList(group.Guide,out var epgUri)?epgUri.AbsoluteUri:null));
                if(PublicList(group.Guide,out var guide))
                    Remember(Online("Kodi","EPG",publisher,name+" · XMLTV",guide.AbsoluteUri,null));
            }
        }

        void Presets(byte[] content,string publisher)
        {
            using var doc=JsonDocument.Parse(content,new JsonDocumentOptions{MaxDepth=16,AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
            Walk(doc.RootElement);
            void Walk(JsonElement entry)
            {
                token.ThrowIfCancellationRequested();
                if(entry.ValueKind==JsonValueKind.Array){foreach(var item in entry.EnumerateArray())Walk(item);return;}
                if(entry.ValueKind!=JsonValueKind.Object)return;
                string? Get(params string[] keys)
                {
                    foreach(var property in entry.EnumerateObject())
                        if(keys.Contains(property.Name,StringComparer.OrdinalIgnoreCase) && property.Value.ValueKind==JsonValueKind.String)
                            return property.Value.GetString();
                    return null;
                }
                string label=Get("name","title","label")??publisher;
                if(entry.TryGetProperty("enabled",out var enabled) && enabled.ValueKind==JsonValueKind.False)
                    label+=" · Deactivated in source";
                string? m3u=Get("m3u","m3uUrl","m3u_url","playlistUrl","playlist_url","playlist");
                string? epg=Get("epg","epgUrl","epg_url","xmltv","xmltvUrl","xmltv_url","guideUrl");
                bool radio=Get("type","kind")?.Equals("radio",StringComparison.OrdinalIgnoreCase)==true;
                if(m3u==null && PublicList(Get("url"),out var candidate) &&
                    (candidate.AbsolutePath.EndsWith(".m3u",StringComparison.OrdinalIgnoreCase) ||
                     candidate.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)))m3u=candidate.AbsoluteUri;
                if(PublicList(m3u,out var url))
                    Remember(Online(origin,radio?"Radio":"TV",publisher,label,url.AbsoluteUri,
                        PublicList(epg,out var guide)?guide.AbsoluteUri:null));
                if(PublicList(epg,out var guideUrl))
                    Remember(Online(origin,"EPG",publisher,label+" · XMLTV",guideUrl.AbsoluteUri,null));
                foreach(var item in entry.EnumerateObject())Walk(item.Value);
            }
        }

        public void Visit(string name,string publisher,Func<Stream> open,long size,int level=0,bool explicitFile=false,
            Uri? directAddress=null,Uri? playlistBase=null)
        {
            token.ThrowIfCancellationRequested();
            Require(root);
            if(++files>45000 || ids.Count>=2048 || remaining<=0)throw new FormatException(I18n.Diagnostic("Import limit reached. Use smaller choices.", "dd7c568a54a2"));
            var leaf=Path.GetFileName(name).ToLowerInvariant();
            bool zip=origin is ("Kodi" or "Free TV") && leaf.EndsWith(".zip") && level<2;
            bool pvr=origin=="Kodi" && (leaf.Contains("instance-settings") && leaf.EndsWith(".xml") ||
                leaf=="settings.xml");
            bool preset=origin is ("Kodi" or "Free TV") && leaf is ("baked_in.json" or "playlists.json" or "sources.json" or "presets.json" or "channels.json" or "iptv.json");
            bool guide=leaf.Contains("xmltv.xml.cache") || leaf.EndsWith(".xmltv") || leaf.EndsWith(".xmltv.gz") ||
                (leaf.EndsWith(".xml") || leaf.EndsWith(".xml.gz")) &&
                (explicitFile || leaf.Contains("guide") || leaf.Contains("epg") || leaf.Contains("xmltv"));
            bool playlist=leaf.EndsWith(".m3u") || leaf.EndsWith(".m3u8") || leaf.EndsWith(".pls") || leaf.EndsWith(".xspf") ||
                leaf.EndsWith(".m3u.gz") || leaf.EndsWith(".m3u8.gz") || leaf.EndsWith(".pls.gz") || leaf.EndsWith(".xspf.gz") ||
                leaf.StartsWith("iptv.m3u.cache");
            if(!playlist && !guide && !pvr && !preset && !zip)return;
            int cap=zip?96*1024*1024:guide?XmlMax:playlist?PlayMax:2*1024*1024;
            if(size<=0 || size>cap || size>remaining){HashInput(name,size,null);ignored++;return;}
            try
            {
                using var stream=open();
                var data=Limited(stream,(int)Math.Min(remaining,cap),token);
                remaining-=data.Length;
                HashInput(name,size,data);
                if(zip)
                {
                    using var archive=new ZipArchive(new MemoryStream(data,false),ZipArchiveMode.Read);
                    if(archive.Entries.Count>16000)throw new InvalidDataException();
                    foreach(var entry in archive.Entries)
                    {
                        string key=entry.FullName.Replace('\\','/');
                        if(key.StartsWith('/') || key.Contains(':') || key.Split('/').Contains("..") ||
                            entry.Length>1024*1024 && entry.Length/Math.Max(1,entry.CompressedLength)>250){ignored++;continue;}
                        Visit(name+"/"+key,Title(leaf),entry.Open,entry.Length,level+1);
                    }
                    return;
                }
                if(pvr){Pvr(data,publisher);return;}
                if(preset){Presets(data,publisher);return;}
                string label=Title(Path.GetFileName(name));
                string id=Hash(origin+"\n"+publisher+"\n"+name);
                string kind=guide?"EPG":(leaf.EndsWith(".pls") || leaf.EndsWith(".pls.gz") ||
                    name.Contains("radio",StringComparison.OrdinalIgnoreCase)?"Radio":"TV");
                var def=directAddress==null?new TvDefinition(id,origin,kind,Title(publisher),label,"",null,true):
                    Online(origin,kind,publisher,label,directAddress.AbsoluteUri,null);
                id=def.Id;
                TvLine[] lines=[];
                string[]? discovered=null;
                if(!guide)(lines,discovered)=ParsePlaylistDetailed(def,data,(playlistBase??directAddress)?.AbsoluteUri,CachedBroadcast(root,id)?.Stations,token);
                var guideData=guide?ParseGuideDetails(data,token):null;
                var shows=guideData?.Programmes??[];
                if(channels+lines.Length>100000 || entries+shows.Length>500000)
                    throw new FormatException(I18n.Diagnostic("Too many broadcasters or shows in one import. Use smaller selections.", "f3fc331c883a"));
                if(!ids.Add(id))return;
                if(prepare)prepared.Add((def,new(id,lines,shows,DateTimeOffset.UtcNow,GuideChannels:guideData?.Channels,
                    DiscoveredGuides:discovered,GuideConflicts:guideData?.Conflicts)));
                descriptions.Add(new(id,def.Name,def.Origin,def.Kind,def.Local,lines.Length,shows.Length));
                channels+=lines.Length;entries+=shows.Length;
                if(guide)epg++;else lists++;
                foreach(string address in discovered??[])
                    Remember(Online(origin,"EPG",publisher,label+" · XMLTV",address,null));
                if(leaf.Contains(".cache-"))
                {
                    var suffix=leaf[(leaf.LastIndexOf('-')+1)..];
                    string pair=publisher+"/"+Path.GetDirectoryName(name)+"#"+suffix;
                    (guide?guides:playlists)[pair]=id;
                }
            }
            catch(Exception ex) when(!explicitFile && (ex is XmlException or JsonException or IOException or InvalidDataException or
                FormatException or UnauthorizedAccessException or NotSupportedException or ArgumentException)){ignored++;}
        }

        public void Folder(string location,string scope)
        {
            if(!Directory.Exists(location))return;
            var options=new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=9,
                IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System};
            foreach(string f in Directory.EnumerateFiles(location,"*",options).Take(45001).Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                string relative=Path.GetRelativePath(location,f);
                if(relative.Split(Path.DirectorySeparatorChar).Any(x=>x is "Thumbnails" or "Database" or "temp"))continue;
                string owner=relative.Split(Path.DirectorySeparatorChar)[0];
                var info=new FileInfo(f);
                Visit(scope+"/"+relative,Title(owner),()=>info.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite),info.Length);
            }
        }
        public void Dispose()=>digest.Dispose();
    }

    private static ImportSession ReadImport(string file,bool kodi,CancellationToken token,bool prepare)
    {
        Require();
        file=LocalShareFiles.ValidatePath(file);
        var import=new ImportSession(kodi?"Kodi":"Own files",file,token,prepare);
        try
        {
        if(Directory.Exists(file))
        {
            if(!kodi)throw new FormatException(I18n.Diagnostic("Please select an M3U, PLS, XSPF or XMLTV file.", "9d7573c7bd8b"));
            if(Directory.Exists(Path.Combine(file,"addons")) || Directory.Exists(Path.Combine(file,"userdata","addon_data")))
            {
                import.Folder(Path.Combine(file,"addons"),"addons");
                import.Folder(Path.Combine(file,"userdata","addon_data"),"userdata");
            }
            else import.Folder(file,"Kodi");
        }
        else
        {
            var info=new FileInfo(file);
            import.Visit(Hash(Path.GetFullPath(file))+"/"+info.Name,kodi?"Kodi":"Local",info.OpenRead,info.Length,explicitFile:true);
        }
        return import;
        }
        catch{import.Dispose();throw;}
    }

    public static TvImportReview PreviewLocalImport(string file,bool kodi,CancellationToken token)
    {
        using var import=ReadImport(file,kodi,token,false);
        return import.Review();
    }
    private static ImportSession ReadRemoteImport(byte[] data,Uri address,Uri baseAddress,string origin,bool archive,CancellationToken token,bool prepare)
    {
        Require();
        if(origin is not ("Kodi" or "Free TV") || address.Query!="" || !PublicList(address.AbsoluteUri,out _) ||
            data.Length is <1 or >32*1024*1024)
            throw new FormatException(I18n.Diagnostic("Only import a limited public Kodi or free TV source.", "6e75544b0a31"));
        string leaf=Path.GetFileName(address.AbsolutePath);
        if(leaf.Length==0)throw new FormatException(I18n.Diagnostic("Select a specific source file.", "884f894a884c"));
        var import=new ImportSession(origin,address.AbsoluteUri,token,prepare);
        try
        {
            import.Visit(Hash(address.AbsoluteUri)+"/"+leaf,address.IdnHost,()=>new MemoryStream(data,false),data.Length,
                explicitFile:true,directAddress:archive?null:address,playlistBase:archive?null:baseAddress);
            return import;
        }
        catch{import.Dispose();throw;}
    }
    internal static TvImportReview PreviewRemoteImport(byte[] data,Uri address,Uri baseAddress,string origin,bool archive,CancellationToken token)
    {
        using var import=ReadRemoteImport(data,address,baseAddress,origin,archive,token,false);
        return import.Review();
    }
    internal static TvImport ApplyRemoteImport(byte[] data,Uri address,Uri baseAddress,string origin,bool archive,string revision,string[] selected,CancellationToken token)
    {
        using var import=ReadRemoteImport(data,address,baseAddress,origin,archive,token,true);
        var review=import.Review();
        if(review.Revision!=revision)throw new FormatException(I18n.Diagnostic("The source file has been changed. Please check again.", "7b44a5b1b33c"));
        return import.Apply(review,selected);
    }
    public static TvImport ApplyReviewedLocalImport(TvImportChange change,CancellationToken token)
    {
        if(!change.Confirm)throw new FormatException(I18n.Diagnostic("Confirm local source import.", "697a36d38abd"));
        using var import=ReadImport(change.Path,change.Kodi,token,true);
        var review=import.Review();
        if(review.Revision!=change.Revision)
            throw new FormatException(I18n.Diagnostic("The contents of the import package have been changed.", "887691822a87"));
        return import.Apply(review,change.Selected);
    }
    public static TvImport ImportLocal(string file,bool kodi,CancellationToken token)
    {
        using var import=ReadImport(file,kodi,token,true);
        return import.Apply(import.Review());
    }

    public static TvImport ImportTunerList(string file,string approvedIp,bool udp,CancellationToken token)
    {
        string root=Storage.Root;
        Require(root);
        if(!System.Net.IPAddress.TryParse(approvedIp.Trim(),out var ip) ||
            ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
            throw new FormatException(I18n.Diagnostic("Specify the private IPv4 address of the tuner.", "859d45c530c3"));
        _=TunerConfig.Parse("rtsp://"+ip+":554/");
        string path=LocalShareFiles.ValidatePath(file);
        if(Path.GetExtension(path).ToLowerInvariant() is not (".m3u" or ".m3u8"))
            throw new FormatException(I18n.Diagnostic("Select a local M3U sender list.", "4b1df5361025"));
        using var input=File.OpenRead(path);
        byte[] bytes=Limited(input,PlayMax,token);
        string text;
        try{text=new System.Text.UTF8Encoding(false,true).GetString(bytes);}
        catch(System.Text.DecoderFallbackException){text=System.Text.Encoding.Latin1.GetString(bytes);}
        var parsed=PlaylistReader.Parse(text,home:true,catalog:true);
        if(parsed.Kind!="M3U")throw new FormatException(I18n.Diagnostic("Select a sender list with RTSP addresses.", "6b5aacdb7229"));
        string id=Hash("tuner-list\n"+path+"\n"+ip+"\n"+udp);
        var previous=CachedBroadcast(root,id);
        var families=(previous?.Stations??[]).DistinctBy(x=>x.Id).ToDictionary(x=>x.Id,x=>x.FamilyIdentity);
        var channels=new List<TvLine>();
        int ignored=parsed.Blocked;
        foreach(var item in parsed.Entries)
        {
            token.ThrowIfCancellationRequested();
            if(item.Location is not {} original || original.Scheme!="rtsp" ||
                original.IdnHost!="fritz.box" && original.IdnHost!=ip.ToString())
            {ignored++;continue;}
            var uri=new UriBuilder(original){Host=ip.ToString()}.Uri;
            try{_=TunerConfig.Parse(uri.AbsoluteUri);}
            catch(FormatException){ignored++;continue;}
            var info=item.Info;
            bool radio=info.Audio.Equals("Radio",StringComparison.OrdinalIgnoreCase) ||
                info.Group.Contains("radio",StringComparison.OrdinalIgnoreCase);
            string stationId=Hash(id+"\n"+uri.AbsoluteUri+"\n"+radio);
            channels.Add(new(stationId,info.Name,"RTSP",info.Group==""?"Home network":info.Group,info.Country,info.Language,
                info.Id,radio,uri.AbsoluteUri,null,families.GetValueOrDefault(stationId)??
                    DefaultFamily(info.Name,info.Id,stationId,radio)));
        }
        var unique=channels.DistinctBy(x=>x.Id).ToArray();
        if(unique.Length==0)throw new FormatException(I18n.Diagnostic("No RTSP transmitters for the expressly specified tuner address were found.", "612b18265096"));
        string label=Title(Path.GetFileNameWithoutExtension(path));
        if(label=="")label="Home network list";
        var def=new TvDefinition(id,"Own files",unique.All(x=>x.Radio)?"Radio":"TV","Home tuner",label,"",null,true,true,udp);
        token.ThrowIfCancellationRequested();
        Commit(root,def,new(id,unique,[],DateTimeOffset.UtcNow),true);
        return new(1,0,unique.Length,0,ignored+channels.Count-unique.Length,[id]);
    }
}
