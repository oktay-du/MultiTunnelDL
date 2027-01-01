using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record MediaCriteria(string? Language=null,bool? HearingImpaired=null,string? Title=null,string? Artist=null,
    string? Album=null,string? Version=null,int? Seconds=null,string? ProviderHash=null,int? Year=null,int? Season=null,int? Episode=null);
public sealed record MediaTrack(string Id,string Type,string Title,string? Artist,string? Album,string? Version,
    int? Seconds,int? Year,int? Season,EpisodeSpan[] Episodes,string? Language,bool HearingImpaired,string? ProviderHash,
    bool Private=false);
public sealed record MediaMatchList(MediaTrack Subject,MediaTrack[] Matches,int Unreadable,bool Limited);
public sealed record MediaExportReceipt(string Id,string Type,string Status,long Bytes,string Sha256);
public sealed record MediaExportRequest(string Directory,bool Confirm);
public sealed record MediaResumeChange(int PositionMs);
public sealed record MediaPosition(string Id,string Kind,int PositionMs,int DelayMs=0,string Charset="utf-8");
public sealed record MediaFrame(int Lines,long LengthMs,string Text);
public sealed record MediaPlaylist(string Id,string Name,string[] Items,string Revision);
public sealed record MediaPlaylistChange(string? Name,string[]? Items=null,string? Id=null,string? Revision=null,bool Confirm=false);
public sealed record MediaPlaylistRemoval(string Id,string Revision,bool Confirm=false);

public sealed partial class Engine
{
    private static readonly Regex MediaSuffix=new(@"(?:^|[._ (\[])(?:[12]\d{3}|s\d{1,3}(?:e\d+)?|\d+x\d+|staffel|season|\d{3,4}p|[48]k|webrip|bluray|sdh|hoh|cc)(?=$|[._ ()\]-])",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    private static readonly Regex MediaTokens=new(@"[^\p{L}\p{N}]+");
    public static string? MediaType(DownloadItem item)
    {
        string name=Path.GetFileName(item.File);
        if(string.IsNullOrWhiteSpace(name) && item.Status!="Finished")
        {
            try{name=TaskName(item);}
            catch(Exception error) when(error is FormatException or IOException or ArgumentException){return null;}
        }
        string ext=Path.GetExtension(name).ToLowerInvariant();
        return ext switch {
            ".srt" or ".vtt" or ".sup"=>"subtitle", ".lrc"=>"lyrics", ".pdf" or ".epub" or ".mobi" or ".azw" or ".fb2" or ".cbz" or ".cbr" or ".cb7"=>"book",
            ".m4b"=>"audiobook",
            ".wav" or ".mp3" or ".m4a" or ".aac" or ".aiff" or ".ogg" or ".opus" or ".flac" or ".alac" or ".wma" =>
                item.ContentCategory switch{ContentCategories.Audiobooks=>"audiobook",ContentCategories.Podcasts=>"podcast",_=>"music"},
            ".mp4" or ".mov" or ".m4v" or ".wmv" or ".mkv" or ".webm" or ".avi" or ".ts" or ".mpeg" or ".mpg" =>
                item.ContentCategory is ContentCategories.Television or ContentCategories.Anime || item.SearchDetails?.Season!=null || SearchMedia.FromRelease(name).Season.HasValue ? "episode":"movie",
            _=>null
        };
    }

    private static string? MediaTag(DownloadItem job,string key) => job.ContentTags?
        .FirstOrDefault(x=>x.StartsWith(key+"=",StringComparison.OrdinalIgnoreCase))?[(key.Length+1)..].Trim();

    public static MediaTrack DescribeMedia(DownloadItem item, MediaTimeline? timeline=null)
    {
        string type=MediaType(item) ?? throw new FormatException(I18n.Diagnostic("This file format is not a supported medium.", "64b3243bccb8"));
        string stem=Path.GetFileNameWithoutExtension(item.File);
        var parsed=SearchMedia.FromRelease(Path.GetFileName(item.File));
        var info=item.SearchDetails ?? parsed;
        var tokens=MediaTokens.Split(stem);
        bool hi=item.HlsMedia?.SubtitleHearingImpaired==true || tokens.Any(t=>t.ToLowerInvariant() is "sdh" or "hoh" or "cc");
        string? lang=MediaTag(item,"language")??item.HlsMedia?.SubtitleLanguage??tokens.Reverse().Select(SearchMedia.KnownLanguage).FirstOrDefault(x=>x!=null);
        string? Field(string tag,string key)=>timeline?.Tags.GetValueOrDefault(tag)??MediaTag(item,key);
        string? artist=Field("ar","artist")??info.Artist;
        string? album=Field("al","album")??info.Album;
        var suffix=MediaSuffix.Match(stem);
        if(type is "episode" or "movie" or "subtitle")
        {
            if(suffix.Success && suffix.Index>0) stem=stem[..suffix.Index];
            if(type=="subtitle")
                while(stem.LastIndexOfAny(['.','_',' ']) is int last && last>0 && SearchMedia.KnownLanguage(stem[(last+1)..])!=null)
                    stem=stem[..last];
        }
        else if(stem.Split(" - ",2) is [var prefix,var track])
        {
            artist??=prefix;
            stem=track;
        }
        string? length=Field("length","seconds");
        int? seconds=length?.Split(':') switch
        {
            [var m,var s] when int.TryParse(m,out int a)&&a is >=0 and <=10000&&int.TryParse(s,out int b)&&b is >=0 and <60=>a*60+b,
            [var sec] when int.TryParse(sec,out int n)&&n is >0 and <=604800=>n,
            _=>null
        };
        return new(item.Id,type,Field("ti","title")??stem.Trim(' ','.','_','-'),artist,album,Field("version","version"),seconds,
            info.Year??parsed.Year,info.Season??parsed.Season,info.Episodes??parsed.Episodes??[],lang,hi,MediaTag(item,"providerhash"),
            item.ContentCategory is ContentCategories.Adult or ContentCategories.Hentai);
    }

    private static bool MediaFits(MediaTrack source,MediaTrack other,MediaCriteria search)
    {
        static string Clean(string? text)=>MediaTokens.Replace((text??"").Normalize()," ").Trim().ToUpperInvariant();
        static bool Equal(string? expected,string? value)=>string.IsNullOrWhiteSpace(expected) || Clean(expected)==Clean(value);
        static string? Language(string? code)=>code is null ? null:SearchMedia.KnownLanguage(code)??code;
        string title=search.Title??source.Title;
        string? hash=search.ProviderHash??source.ProviderHash;
        if(Clean(title).Length==0 || !Equal(title,other.Title) ||
            !Equal(Language(search.Language),Language(other.Language)) ||
            hash!=null && !string.Equals(hash,other.ProviderHash,StringComparison.OrdinalIgnoreCase)) return false;
        if(other.Type=="lyrics")
            return Equal(search.Artist??source.Artist,other.Artist) && Equal(search.Album??source.Album,other.Album) &&
                Equal(search.Version??source.Version,other.Version) &&
                ((search.Seconds??source.Seconds) is not int s || other.Seconds is int actual && Math.Abs((long)s-actual)<=2);
        if(search.HearingImpaired is bool hi && hi!=other.HearingImpaired ||
            (search.Year??source.Year) is int year && year!=other.Year || (search.Season??source.Season)!=other.Season) return false;
        return search.Episode is int episode ? other.Episodes.Any(span=>span.From<=episode && span.To>=episode)
            : source.Episodes.SequenceEqual(other.Episodes);
    }

    public MediaTrack[] MediaQueue()
    {
        lock(gate) return state.Jobs.Where(x=>x.Status=="Finished" && MediaType(x) is "music" or "audiobook" or "podcast" or "episode" or "movie")
            .Select(x=>DescribeMedia(x)).OrderBy(x=>x.Album).ThenBy(x=>x.Artist).ThenBy(x=>x.Title).ToArray();
    }

    public static MediaPlaylist[] SavedMediaPlaylists()=>TheaterCatalog.Playlists();
    public MediaPlaylist SaveMediaPlaylist(MediaPlaylistChange request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("expressly store the playlist.", "33deecdcf36c"));
        lock(gate)
        {
            var available=state.Jobs.Concat(TheaterCatalog.Snapshot().Files.Values.Select(TheaterCatalog.Link))
                .Where(x=>x.Status=="Finished" && MediaType(x) is "music" or "audiobook" or "podcast" or "episode" or "movie")
                .Select(x=>x.Id).ToHashSet(StringComparer.Ordinal);
            return TheaterCatalog.SavePlaylist(request,available);
        }
    }
    public object RemoveMediaPlaylist(MediaPlaylistRemoval request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove the playlist.", "35103304e9e9"));
        lock(gate)
        {
            TheaterCatalog.RemovePlaylist(request.Id,request.Revision);
            return new{request.Id,removed=true};
        }
    }

    public MediaMatchList FindMediaTracks(string id,MediaCriteria search)
    {
        MediaTrack subject;
        DownloadItem[] candidates;
        lock(gate)
        {
            subject=DescribeMedia(CompletedMediaJob(id));
            string type=subject.Type switch {"music" or "audiobook" or "podcast"=>"lyrics","episode" or "movie"=>"subtitle",
                _=>throw new FormatException(I18n.Diagnostic("Select a finished audio or video job.", "8e748d63e00a"))};
            candidates=state.Jobs.Where(x=>x.Id!=id && x.Status=="Finished" && MediaType(x)==type).Take(257).ToArray();
        }
        int unreadable=0;
        List<MediaTrack> matches=[];
        foreach(var job in candidates.Take(256))
        {
            try
            {
                var timeline=MediaTimeline.Load(job.File);
                var candidate=DescribeMedia(job,timeline);
                if(MediaFits(subject,candidate,search)) matches.Add(candidate);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException or ArgumentException) {++unreadable;}
        }
        return new(subject,matches.ToArray(),unreadable,candidates.Length>256);
    }

    public string LocalPlaybackFile(string id)
    {
        string path;
        lock(gate)
        {
            var job=CompletedMediaJob(id);
            if(MediaType(job) is not ("music" or "movie" or "episode" or "audiobook" or "podcast"))
                throw new FormatException(I18n.Diagnostic("Select a finished audio or video job.", "8e748d63e00a"));
            path=job.File;
        }
        using var input=LocalShareFiles.Open(path);
        if(input.Name.Any(char.IsControl) || path.Contains('"')) throw new FormatException("Invalid media path.");
        return input.Name;
    }

    public int MediaResume(string id,int? position=null)
    {
        lock(gate)
        {
            var job=CompletedMediaJob(id);
            if(position is null) return job.MediaPositionMs;
            if(position<0 || position>604800000 || MediaType(job) is not ("music" or "movie" or "episode" or "audiobook" or "podcast")) throw new FormatException(I18n.Diagnostic("Position outside the first seven days.", "02118f2e4588"));
            int before=job.MediaPositionMs;
            if(before==position.Value) return before;
            job.MediaPositionMs=position.Value;
            try { Storage.Save(state); }
            catch { job.MediaPositionMs=before; throw; }
            return position.Value;
        }
    }

    public MediaFrame MediaAt(MediaPosition request)
    {
        var pair=MediaSidecars(request.Id);
        var path=request.Kind switch {"lyrics"=>pair.Lyrics,"subtitle"=>pair.Subtitle,_=>null};
        var timeline=MediaTimeline.Load(path??throw new FormatException(I18n.Diagnostic("First, link a text track.", "3453d0b6e494")),request.Charset);
        return new(timeline.Lines.Count,timeline.LengthMs,timeline.At(request.PositionMs,request.DelayMs));
    }

    public static string MediaSearchUrl(string template, MediaTrack media, MediaCriteria filters)
    {
        Dictionary<string,string?> fields=new()
        {
            ["title"]=filters.Title??media.Title,["artist"]=filters.Artist??media.Artist,["album"]=filters.Album??media.Album,
            ["version"]=filters.Version??media.Version,["seconds"]=(filters.Seconds??media.Seconds)?.ToString(CultureInfo.InvariantCulture),
            ["year"]=(filters.Year??media.Year)?.ToString(CultureInfo.InvariantCulture),
            ["season"]=(filters.Season??media.Season)?.ToString(CultureInfo.InvariantCulture),
            ["episode"]=(filters.Episode??media.Episodes.FirstOrDefault()?.From)?.ToString(CultureInfo.InvariantCulture),
            ["language"]=filters.Language,["sdh"]=filters.HearingImpaired switch {true=>"1",false=>"0",_=>null},
            ["hash"]=filters.ProviderHash??media.ProviderHash
        };
        if(!Uri.TryCreate(template,UriKind.Absolute,out var original) || original.Scheme!="https" || original.UserInfo.Length!=0)
            throw new FormatException(I18n.Diagnostic("Use a fixed HTTPS address without access data.", "0d9cad414d28"));
        string result=template;
        foreach(var pair in fields)
            result=result.Replace("{"+pair.Key+"}",Uri.EscapeDataString(pair.Value??""));
        if(result.Contains('{') || result.Contains('}') || !Uri.TryCreate(result,UriKind.Absolute,out var checkedUrl) ||
            checkedUrl.Authority!=original.Authority || checkedUrl.UserInfo.Length!=0)
            throw new FormatException(I18n.Diagnostic("Use placeholders only in the path or in the search query.", "f47f116ad1c4"));
        return checkedUrl.AbsoluteUri;
    }

    public async Task<MediaExportReceipt> ExportMedia(string id,MediaExportRequest request,CancellationToken token=default)
    {
        if(!request.Confirm) throw new FormatException(I18n.Diagnostic("Export explicitly confirm.", "df0e50bfde61"));
        string file,type;
        long expected;
        lock(gate)
        {
            var job=CompletedMediaJob(id);
            type=MediaType(job)??"";
            file=job.File;
            expected=job.Bytes;
        }
        if(type is not ("music" or "audiobook" or "podcast" or "episode" or "movie" or "book"))
            throw new FormatException(I18n.Diagnostic("Export only music, audiobooks, movies, series, EPUB and PDF.", "60023de8c635"));
        string folder=LocalShareFiles.ValidatePath(request.Directory);
        if(!Directory.Exists(folder)) throw new DirectoryNotFoundException(I18n.Diagnostic("Select an existing transfer list.", "82a66fc9ba9b"));
        string target=Path.Combine(folder,Path.GetFileName(file));
        string temp=Path.Combine(folder,".mtdl-"+Guid.NewGuid().ToString("N")+".partial");
        await using var input=LocalShareFiles.Open(file);
        if(input.Length<=0 || expected>0 && input.Length!=expected) throw new IOException(I18n.Diagnostic("The file size is no longer correct.", "904d5a0d98f6"));
        if(File.Exists(target)) throw new IOException("The target file already exists.");
        bool owned=false;
        try
        {
            byte[] digest;
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous))
            {
                owned=true;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buf=new byte[131072];
                int n;
                while((n=await input.ReadAsync(buf,token))>0)
                {
                    hash.AppendData(buf,0,n);
                    await output.WriteAsync(buf.AsMemory(0,n),token);
                }
                digest=hash.GetHashAndReset();
                await output.FlushAsync(token);
                output.Position=0;
                byte[] actual=await SHA256.HashDataAsync(output,token);
                if(!digest.SequenceEqual(actual) || input.Length!=output.Length) throw new IOException(I18n.Diagnostic("Export verification failed.", "cf493aaa1c15"));
            }
            token.ThrowIfCancellationRequested();
            LocalShareFiles.ValidatePath(temp);
            File.Move(temp,target,false);
            owned=false;
            return new(id,type,"exported",input.Length,Convert.ToHexStringLower(digest));
        }
        finally { if(owned) File.Delete(temp); }
    }
}
