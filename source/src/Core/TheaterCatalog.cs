using System.Xml;
using System.Xml.Linq;
namespace MultiTunnelDL.Core;

// Local library references never enter the transfer queue or sharing inventory.
internal sealed record FilmCredit(string Name,string Role,string? Portrait=null);
internal sealed record FilmCard(string Title="",string Year="",string Genre="",string Plot="",string Cast="",
    string? Poster=null,string? Backdrop=null,int Duration=0,bool Watched=false,DateTimeOffset? Viewed=null,string? Section=null,string? SourceKey=null,
    string? Credit=null,string? Thumbnail=null,string? Trailer=null,string[]? AdditionalSections=null,
    FilmCredit[]? People=null,string Director="",string Studio="",string Collection="",string Platform="",
    string Publisher="",string ProductVersion="",string Identifier="",string? RemotePoster=null,string? RemoteBackdrop=null);
internal sealed record LibraryFile(string Id,string File,long Size,long Ticks,bool Adult=false,int Position=0,string? Section=null);
internal sealed record TheaterCaptionStyle(bool Enabled=false,string Font="Segoe UI",int Size=48,int Position=95,
    string Contrast="standard",int Outline=3,bool ForceAss=false);
internal sealed record TheaterData
{
    public Dictionary<string,LibraryFile> Files{get;init;}=new();
    public Dictionary<string,FilmCard> Cards{get;init;}=new();
    public bool HidePictures{get;init;}
    public bool RemoteArtwork{get;init;}
    public int Size{get;init;}=1;
    public int View{get;init;}
    public string[] Order{get;init;}=[];
    public TheaterCaptionStyle? CaptionStyle{get;init;}
    public Dictionary<string,MediaPlaylist> Playlists{get;init;}=new();
    public Dictionary<string,ReaderProgress> ReaderPositions{get;init;}=new();
    public Dictionary<string,StoredMediaBookmarks> MediaBookmarks{get;init;}=new();
    public string WindowsMediaMode{get;init;}="controls";
    public MediaPlaybackOptions? PlaybackOptions{get;init;}
    public Dictionary<string,MediaAudioEffects> AudioEffects{get;init;}=new();
    public Dictionary<string,StoredWatchTitle> WatchTitles{get;init;}=new();
}
internal static partial class TheaterCatalog
{
    internal const string LocalKind="local-media";
    private static readonly object Gate=new();
    private static string DataPath=>Path.Combine(Storage.Root,"theater-library.dat");
    private static TheaterData Read()
    {
        TvLibrary.Require();
        return Storage.ReadProtected<TheaterData>(DataPath)??new();
    }
    private static void Save(TheaterData data)
    {
        TvLibrary.Require();
        Storage.WriteProtected(DataPath,data);
    }
    internal static TheaterData Snapshot(){lock(Gate)return Read();}
    internal static string WindowsMediaMode()
    {
        lock(Gate)
        {
            string mode=Read().WindowsMediaMode;
            return mode is ("off" or "details" or "controls")?mode:"controls";
        }
    }
    internal static void SetWindowsMediaMode(string mode)
    {
        if(mode is not ("off" or "details" or "controls"))throw new FormatException(I18n.Diagnostic("Check Windows Media Control.", "a293ba04672d"));
        lock(Gate)Save(Read() with{WindowsMediaMode=mode});
    }
    internal static TheaterCaptionStyle CaptionPreferences(){lock(Gate)return Read().CaptionStyle??new();}
    internal static void SetCaptionPreferences(TheaterCaptionStyle style)
    {
        if(style.Size is <16 or >96 || style.Position is <0 or >100 || style.Outline is <0 or >8 ||
            style.Font is not ("Segoe UI" or "Arial" or "Verdana" or "Tahoma" or "Consolas") ||
            style.Contrast is not ("standard" or "dark" or "high" or "yellow"))
            throw new FormatException(I18n.Diagnostic("Check the subtitle presentation.", "601a012c3612"));
        lock(Gate)Save(Read() with{CaptionStyle=style});
    }
    internal static void Preferences(int layout,int size,bool hide,string[] order)
    {
        lock(Gate)Save(Read() with{View=Math.Clamp(layout,0,2),Size=Math.Clamp(size,0,2),HidePictures=hide,Order=order});
    }
    internal static void SetRemoteArtwork(bool enabled)
    {
        lock(Gate)Save(Read() with{RemoteArtwork=enabled});
    }
    internal static void Card(string id,FilmCard? card)
    {
        lock(Gate)
        {
            var data=Read();
            if(card==null)data.Cards.Remove(id);
            else data.Cards[id]=card;
            Save(data);
        }
    }
    internal static void Forget(string id)
    {
        lock(Gate)
        {
            var data=Read();
            data.Files.Remove(id);data.Cards.Remove(id);data.ReaderPositions.Remove(id);
            foreach(var key in data.MediaBookmarks.Where(pair=>pair.Value.ItemId==id).Select(pair=>pair.Key).ToArray())
                data.MediaBookmarks.Remove(key);
            Save(data);
        }
    }
    internal static MediaPlaylist[] Playlists()
    {
        lock(Gate)return Read().Playlists.Values.OrderBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    internal static MediaPlaylist SavePlaylist(MediaPlaylistChange request,IReadOnlySet<string> available)
    {
        string name=TvLibrary.Title(request.Name,100);
        if(name.Length==0 || request.Name?.Length>100)throw new FormatException(I18n.Diagnostic("Enter the name of the playlist.", "4c21d2dbaa37"));
        lock(Gate)
        {
            var data=Read();
            MediaPlaylist? prior=null;
            if(request.Id!=null)
            {
                prior=data.Playlists.GetValueOrDefault(request.Id);
                if(prior==null || prior.Revision!=request.Revision)
                    throw new FormatException(I18n.Diagnostic("Playlist has been changed. Please reopen it.", "9c1b7dc50f4e"));
            }
            if(data.Playlists.Values.Any(p=>p.Id!=request.Id && p.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("This name is already used.", "26a4d3f76cee"));
            var items=request.Items??prior?.Items??[];
            if(items.Length is <1 or >2000 || items.Any(string.IsNullOrWhiteSpace) ||
                items.Distinct(StringComparer.Ordinal).Count()!=items.Length)
                throw new FormatException(I18n.Diagnostic("A playlist needs 1 to 2,000 different media.", "b7fc904c6e33"));
            if(request.Items!=null && items.Any(id=>!available.Contains(id)))
                throw new FormatException(I18n.Diagnostic("At least one medium is no longer available in the library.", "ea0d0f8e727a"));
            if(prior==null && data.Playlists.Count>=500)throw new FormatException(I18n.Diagnostic("A maximum of 500 playlists are possible.", "31b736cfb344"));
            var result=new MediaPlaylist(prior?.Id??Guid.NewGuid().ToString("N"),name,items.ToArray(),Guid.NewGuid().ToString("N"));
            data.Playlists[result.Id]=result;
            Save(data);
            return result;
        }
    }
    internal static void RemovePlaylist(string id,string revision)
    {
        lock(Gate)
        {
            var data=Read();
            if(!data.Playlists.TryGetValue(id,out var prior) || prior.Revision!=revision)
                throw new FormatException(I18n.Diagnostic("Playlist has been changed. Please reopen it.", "9c1b7dc50f4e"));
            data.Playlists.Remove(id);
            Save(data);
        }
    }
    internal static void Position(string id,int milliseconds,int duration,bool watched)
    {
        if(milliseconds<0 || duration<=1 || milliseconds>604800000)return;
        lock(Gate)
        {
            var data=Read();
            if(data.Files.TryGetValue(id,out var item))data.Files[id]=item with{Position=milliseconds};
            if(id.StartsWith("file-",StringComparison.Ordinal) && item==null)return;
            var card=data.Cards.GetValueOrDefault(id)??new();
            data.Cards[id]=card with{Duration=duration,Watched=watched,Viewed=DateTimeOffset.UtcNow};
            Save(data);
        }
    }
    internal static DownloadItem Link(LibraryFile data)=>new(data.Id,"","")
    {
        Kind=LocalKind,Status="Finished",File=data.File,Bytes=data.Size,Total=data.Size,MediaPositionMs=data.Position,
        ContentCategory=data.Adult && data.Section!=ContentCategories.Hentai?ContentCategories.Adult:data.Section??SectionOf(data.File)
    };

    internal static string PlaybackFile(string id)
    {
        LibraryFile local;
        lock(Gate)local=Read().Files.GetValueOrDefault(id)??throw new FormatException(I18n.Diagnostic("This library entry has been removed.", "82fdfc50936b"));
        using var stream=LocalShareFiles.Open(local.File,true);
        if(stream.Length!=local.Size || File.GetLastWriteTimeUtc(stream.Name).Ticks!=local.Ticks ||
            stream.Name.Any(char.IsControl) || stream.Name.Contains('"'))
            throw new IOException(I18n.Diagnostic("The file has been changed. Please add it to the library again.", "0cc03be374de"));
        return stream.Name;
    }
    internal static string SectionOf(string file)=>Path.GetExtension(file).ToLowerInvariant() switch{
        ".pdf" or ".fb2" or ".djvu" or ".lit"=>ContentCategories.Books,
        ".pdb" or ".prc" when LibraryReader.IsPalmTextContainer(file)=>ContentCategories.Books,
        ".xci" or ".nsp" or ".gog" or ".gba" or ".nes" or ".sfc" or ".gbc" or ".gb"=>ContentCategories.Games,
        ".appxbundle" or ".msixbundle" or ".pkg"=>ContentCategories.Software,
        _=>ContentCategories.FromFileName(file)
    };
    internal static string SectionFor(DownloadItem job,FilmCard card,string[] topics)
    {
        if(ContentCategories.Restricted(card.Section))return card.Section!;
        if(ContentCategories.Restriction(job.ContentCategory,null,topics) is {} restricted)return restricted;
        if(!string.IsNullOrWhiteSpace(card.Section) && card.Section!=ContentCategories.Unknown)return card.Section;
        if(job.Kind==LocalKind && job.ContentCategory is {Length:>0} local && local!=ContentCategories.Unknown)return local;
        if(job.ContentCategory is not (null or "" or ContentCategories.Unknown or ContentCategories.Other) &&
            !(job.ContentCategory==ContentCategories.Documents && Path.GetExtension(job.File).Equals(".pdf",StringComparison.OrdinalIgnoreCase)))
            return job.ContentCategory;
        return ContentCategories.Topic(topics)??SectionOf(job.File);
    }
    internal static LibraryFile[] Preview(IEnumerable<string> files,bool adult,CancellationToken token,string? section=null)
    {
        var result=new List<LibraryFile>();
        foreach(string file in files.Distinct(StringComparer.OrdinalIgnoreCase).Take(2001))
        {
            token.ThrowIfCancellationRequested();
            if(result.Count==2000)throw new FormatException(I18n.Diagnostic("Please add a maximum of 2,000 media at once.", "0d5066e111d5"));
            string extension=Path.GetExtension(file).ToLowerInvariant();
            bool package=extension is ".rar" or ".7z" or ".zip" or ".iso" or ".tar" or ".gz" or ".bin";
            if(SectionOf(file) is not (ContentCategories.Books or ContentCategories.Comics or ContentCategories.Software or ContentCategories.Games or
                ContentCategories.Documents or ContentCategories.SourceCode or ContentCategories.Data or ContentCategories.Images) &&
                section!=ContentCategories.Other &&
                !(package && (section is ContentCategories.Games or ContentCategories.Software or ContentCategories.Books or ContentCategories.Mods or ContentCategories.Comics or
                    ContentCategories.SourceCode or ContentCategories.Data or ContentCategories.Documents or ContentCategories.BoysLove or ContentCategories.Hentai || ContentCategories.Illustrated(section))) &&
                extension is not (".png" or ".jpg" or ".jpeg" or ".bmp") &&
                Engine.MediaType(new DownloadItem("","",""){File=file,Status="Finished"}) is not ("movie" or "episode" or "music" or "audiobook"))continue;
            try
            {
                var source=new FileInfo(LocalShareFiles.ValidatePath(file));
                if(!source.Exists || source.Length==0 || (source.Attributes&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))!=0)continue;
                string key="file-"+TvLibrary.Hash(source.FullName.ToUpperInvariant());
                var topics=ContentCategories.Subjects(source.Name);
                var area=ContentCategories.Restriction(section,adult?ContentCategories.Adult:null,topics)??section??ContentCategories.Topic(topics);
                result.Add(new(key,source.FullName,source.Length,source.LastWriteTimeUtc.Ticks,ContentCategories.Restricted(area),Section:area));
            }
            catch(Exception e) when(e is FormatException or IOException or UnauthorizedAccessException){}
        }
        return result.ToArray();
    }
    internal static int Include(string root,LibraryFile[] inputs)
    {
        lock(Gate)
        {
            TvLibrary.Require(root);
            var data=Read();
            foreach(var item in inputs)
            {
                var prior=data.Files.GetValueOrDefault(item.Id);
                bool same=prior!=null && prior.Size==item.Size && prior.Ticks==item.Ticks;
                if(!same){data.Cards.Remove(item.Id);data.ReaderPositions.Remove(item.Id);}
                else if(item.Section!=null && data.Cards.TryGetValue(item.Id,out var card) && !ContentCategories.Restricted(card.Section))
                    data.Cards[item.Id]=card with{Section=null};
                data.Files[item.Id]=item with{Section=ContentCategories.Restriction(item.Section,prior?.Section,[])??item.Section??prior?.Section,Position=same?prior!.Position:0,Adult=item.Adult || prior?.Adult==true};
            }
            if(data.Files.Count>12000)throw new FormatException(I18n.Diagnostic("The media library can hold a maximum of 12,000 own files.", "14229879003e"));
            Save(data);
            return inputs.Length;
        }
    }
    internal static FilmCard ImportNfo(string path,FilmCard prior)
    {
        if(!Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase))throw new FormatException("Select a local NFO file.");
        using var stream=LocalShareFiles.Open(path);
        if(stream.Length>1024*1024)throw new FormatException(I18n.Diagnostic("The NFO file is larger than 1 MiB.", "2965c697f086"));
        using var xml=XmlReader.Create(stream,new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024,MaxCharactersFromEntities=1024});
        var doc=XElement.Load(xml);
        if(doc.Name.LocalName is not ("movie" or "tvshow" or "episodedetails" or "musicvideo" or "album"))
            throw new FormatException(I18n.Diagnostic("Select a Kodi description for a movie, series, episode or music.", "8191732e6ef4"));
        static string Clean(string? x,int cap=180)=>TvLibrary.Title(x?.Replace('\r',' ').Replace('\n',' '),cap);
        string title=Clean((string?)doc.Element("title"));
        string plot=Clean((string?)doc.Element("plot")??(string?)doc.Element("outline"),1800);
        string year=Clean((string?)doc.Element("year")??(string?)doc.Element("premiered"),4);
        var people=doc.Elements("actor").Take(32).Select(x=>new FilmCredit(Clean((string?)x.Element("name"),120),
            Clean((string?)x.Element("role"),140),LocalNfoAsset(path,(string?)x.Element("thumb"),image:true)))
            .Where(x=>x.Name!="").DistinctBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        string cast=Clean(string.Join(", ",people.Take(12).Select(x=>x.Name)),520);
        string genre=Clean(string.Join(", ",doc.Elements("genre").Take(6).Select(x=>Clean(x.Value))));
        string director=Clean(string.Join(", ",doc.Elements("director").Take(8).Select(x=>Clean(x.Value))));
        string studio=Clean(string.Join(", ",doc.Elements("studio").Take(8).Select(x=>Clean(x.Value))));
        string collection=Clean((string?)doc.Element("set")?.Element("name")??(string?)doc.Element("set"));
        string? poster=doc.Elements("thumb").Where(x=>(string?)x.Attribute("aspect") is null or "poster")
            .Select(x=>LocalNfoAsset(path,x.Value,true)).FirstOrDefault(x=>x!=null);
        string? backdrop=doc.Element("fanart")?.Elements("thumb").Select(x=>LocalNfoAsset(path,x.Value,true)).FirstOrDefault(x=>x!=null);
        string? trailer=LocalNfoAsset(path,(string?)doc.Element("trailer"),false);
        int duration=int.TryParse((string?)doc.Element("runtime"),out int minutes) && minutes is >0 and <=1000?minutes*60000:prior.Duration;
        return prior with{Title=title.Length>0?title:prior.Title,Year=year.Length==4 && year.All(char.IsAsciiDigit)?year:prior.Year,
            Genre=genre.Length>0?genre:prior.Genre,Cast=cast.Length>0?cast:prior.Cast,Plot=plot.Length>0?plot:prior.Plot,
            People=people.Length>0?people:prior.People,Director=director.Length>0?director:prior.Director,
            Studio=studio.Length>0?studio:prior.Studio,Collection=collection.Length>0?collection:prior.Collection,
            Poster=poster??prior.Poster,Backdrop=backdrop??prior.Backdrop,Trailer=trailer??prior.Trailer,Duration=duration};
    }
    private static string? LocalNfoAsset(string nfo,string? value,bool image)
    {
        if(string.IsNullOrWhiteSpace(value) || value.Length>1024 || value.Contains("://",StringComparison.Ordinal) ||
            value.StartsWith(@"\\",StringComparison.Ordinal) || value.StartsWith("//",StringComparison.Ordinal))return null;
        try
        {
            string directory=Path.GetDirectoryName(LocalShareFiles.ValidatePath(nfo))!;
            string candidate=Path.GetFullPath(value.Trim(),directory);
            string prefix=directory.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(!candidate.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
            string extension=Path.GetExtension(candidate).ToLowerInvariant();
            if(image?extension is not (".png" or ".jpg" or ".jpeg" or ".bmp"):extension is not (".mp4" or ".mkv" or ".webm" or ".mov"))return null;
            candidate=LocalShareFiles.ValidatePath(candidate);
            var file=new FileInfo(candidate);
            return file.Exists && file.Length>0 && (!image || file.Length<=24L*1024*1024)?candidate:null;
        }
        catch(Exception e) when(e is IOException or FormatException or ArgumentException or UnauthorizedAccessException){return null;}
    }
}
