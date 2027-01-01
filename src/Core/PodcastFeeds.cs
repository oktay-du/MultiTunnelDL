using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record PodcastSubscriptionView(string Id,string Name,string Host,string Route,bool Automatic,int Minutes,
    int Episodes,DateTimeOffset? Checked,DateTimeOffset? RetryAt,string? Status,string Revision);
public sealed record PodcastMediaView(string Id,string Type,long? Bytes);
public sealed record PodcastEpisodeView(string Id,string Title,string Description,DateTimeOffset? Published,int? Seconds,
    string? Language,string? Author,PodcastMediaView[] Media,string? DownloadId=null,string? DownloadStatus=null);
public sealed record PodcastSubscriptionChange(string? Id,string? Name,string? Address,string Route,bool Automatic=false,int Minutes=60,
    string? Revision=null,bool Confirm=false);
public sealed record PodcastSubscriptionReview(string Revision,string Name,string Host,string Route,bool Automatic,int Minutes,bool Existing);
public sealed record PodcastRefreshRequest(string Id,string Revision,bool Confirm=false);
public sealed record PodcastDownloadRequest(string Feed,string Episode,string Media,string? Revision=null,bool Confirm=false);
public sealed record PodcastDownloadReview(string Revision,string Feed,string Episode,string Media,string Title,string Route,string Type,long? Bytes,
    string? ExistingDownload=null);
public sealed record PodcastImportRequest(string File,string Route,string[]? Selected=null,string? Revision=null,bool Confirm=false);
public sealed record PodcastImportEntry(string Id,string Name,string Host,bool Existing);
public sealed record PodcastImportReview(string Revision,PodcastImportEntry[] Feeds);

internal sealed record PodcastMedia(string Id,string Address,string Type,long? Bytes)
{
    internal PodcastMediaView View=>new(Id,Type,Bytes);
}
internal sealed record PodcastEpisode(string Id,string Title,string Description,DateTimeOffset? Published,int? Seconds,
    string? Language,string? Author,PodcastMedia[] Media);
internal sealed record PodcastFeed(string Id,string Name,string Address,string Route,bool Automatic,int Minutes,string Revision,
    PodcastEpisode[] Episodes,DateTimeOffset? Checked=null,DateTimeOffset? RetryAt=null,string? Status=null,TvRevision? Cache=null);
internal sealed record PodcastData(PodcastFeed[] Feeds);

internal static partial class PodcastFeeds
{
    internal const int MaximumFeeds=48,MaximumEpisodes=150,MaximumDocument=4*1024*1024;
    private const int MaximumStore=24*1024*1024;
    private static string PathName=>Path.Combine(Storage.Root,"podcast-feeds.dat");
    internal static PodcastFeed[] Read()
    {
        TvLibrary.Require();
        var path=PathName;
        if(new FileInfo(path) is {Exists:true,Length:>MaximumStore})throw new IOException(I18n.Diagnostic("The stored podcast data is too large.", "f81278564c4e"));
        var feeds=Storage.ReadProtected<PodcastData>(path)?.Feeds??[];
        if(feeds.Length>MaximumFeeds||feeds.Any(feed=>feed==null||feed.Episodes==null||feed.Episodes.Length>MaximumEpisodes||
            !Address(feed.Address,out _)||feed.Episodes.Any(episode=>episode==null||episode.Media is not {Length:>0 and <=4}||
                episode.Media.Any(media=>media==null||!Address(media.Address,out _))))||
            feeds.DistinctBy(feed=>feed.Id).Count()!=feeds.Length)
            throw new IOException(I18n.Diagnostic("The stored podcast data is corrupted.", "f7525f8ad2bb"));
        return feeds;
    }
    internal static void Save(PodcastFeed[] feeds)
    {
        TvLibrary.Require();
        Storage.WriteProtected(PathName,new PodcastData(feeds),MaximumStore);
    }
    internal static bool Address(string? address,out Uri uri)=>TvLibrary.Public(address,out uri)&&uri.AbsoluteUri.Length<=4096;
    internal static PodcastSubscriptionView View(PodcastFeed feed)=>new(feed.Id,feed.Name,new Uri(feed.Address).IdnHost,
        feed.Route,feed.Automatic,feed.Minutes,feed.Episodes.Length,feed.Checked,feed.RetryAt,feed.Status,feed.Revision);
    private static XElement Document(Stream stream)
    {
        var settings=new XmlReaderSettings
        {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaximumDocument,MaxCharactersFromEntities=0
        };
        long position=stream.Position;
        using(var check=XmlReader.Create(stream,settings))
        {
            int nodes=0;
            while(check.Read())
                if(check.Depth>64||++nodes>300000)throw new FormatException(I18n.Diagnostic("The XML structure of the podcast feed is too large.", "e789a02116d3"));
        }
        stream.Position=position;
        using var reader=XmlReader.Create(stream,settings);
        return XElement.Load(reader,LoadOptions.None);
    }
    private static string? Value(XElement element,string name)=>element.Elements().FirstOrDefault(child=>child.Name.LocalName==name)?.Value;
    private static string Text(string? value,int maximum)
    {
        if(string.IsNullOrWhiteSpace(value))return "";
        // Treat descriptions and Atom HTML as text, with no external markup or script execution.
        value=WebUtility.HtmlDecode(value);
        value=Markup().Replace(value," ");
        return TvLibrary.Title(Whitespace().Replace(value," "),maximum);
    }
    [GeneratedRegex("<[^<>]{0,1024}>",RegexOptions.CultureInvariant)]
    private static partial Regex Markup();
    [GeneratedRegex(@"\s+",RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
    private static int? Duration(string? value)
    {
        if(int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int seconds)&&seconds is >0 and <=604800)return seconds;
        if(value==null)return null;
        string[] parts=value.Split(':');
        if(parts.Length is not (2 or 3)||parts.Any(part=>!int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out _)))return null;
        int[] numbers=parts.Select(part=>int.Parse(part,CultureInfo.InvariantCulture)).ToArray();
        if(numbers[^1]>59||parts.Length==3&&numbers[1]>59)return null;
        long total=parts.Length==3?numbers[0]*3600L+numbers[1]*60L+numbers[2]:numbers[0]*60L+numbers[1];
        return total is >0 and <=604800?(int)total:null;
    }
    private static DateTimeOffset? Published(string? value)=>
        DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AllowWhiteSpaces|DateTimeStyles.AssumeUniversal,out var date)&&
        date.Year>=1900&&date.Year<=2100?date.ToUniversalTime():null;
    private static Uri? Resolve(XElement element,Uri address,string? link)
    {
        if(string.IsNullOrWhiteSpace(link)||link.Length>4096)return null;
        foreach(var parent in element.AncestorsAndSelf().Reverse())
            if((string?)parent.Attribute(XNamespace.Xml+"base") is {} xmlBase)
            {
                if(!Uri.TryCreate(address,xmlBase,out var next)||!Address(next.AbsoluteUri,out address))return null;
            }
        return Uri.TryCreate(address,link,out var candidate)&&Address(candidate.AbsoluteUri,out var media)?media:null;
    }
    internal static PodcastEpisode[] Parse(byte[] bytes,Uri address)
    {
        if(bytes.Length>MaximumDocument)throw new IOException(I18n.Diagnostic("The podcast feed is too big.", "470a41e28d66"));
        using var input=new MemoryStream(bytes,false);
        XElement document=Document(input);
        bool atom=document.Name=="{http://www.w3.org/2005/Atom}feed";
        XElement feed=atom?document:document.Name.LocalName=="rss"?document.Element("channel")??
            throw new FormatException(I18n.Diagnostic("RSS channel is missing.", "fec0f28ffd5c")):throw new FormatException(I18n.Diagnostic("Select an RSS 2.0 or Atom feed.", "293fef230e50"));
        string language=TvLibrary.Code(Value(feed,"language")??(string?)feed.Attribute(XNamespace.Xml+"lang"));
        string author=Text(Value(feed,"author"),180);
        var episodes=new List<PodcastEpisode>();
        foreach(var entry in feed.Elements().Where(element=>element.Name.LocalName==(atom?"entry":"item")).Take(3000))
        {
            var media=new List<PodcastMedia>();
            foreach(var enclosure in entry.Elements().Where(element=>atom?
                element.Name.LocalName=="link"&&(string?)element.Attribute("rel")=="enclosure":element.Name.LocalName=="enclosure"))
            {
                var uri=Resolve(enclosure,address,(string?)enclosure.Attribute(atom?"href":"url"));
                if(uri==null)continue;
                string type=((string?)enclosure.Attribute("type")??"").Split(';')[0].Trim().ToLowerInvariant();
                if(!type.StartsWith("audio/",StringComparison.Ordinal)&&!type.StartsWith("video/",StringComparison.Ordinal))
                {
                    if(type!=""&&type!="application/octet-stream")continue;
                    type=Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
                    {
                        ".mp3"=>"audio/mpeg",".m4a"=>"audio/mp4",".aac"=>"audio/aac",".ogg" or ".opus"=>"audio/ogg",
                        ".flac"=>"audio/flac",".wav"=>"audio/wav",".mp4" or ".m4v"=>"video/mp4",".webm"=>"video/webm",_=>""
                    };
                }
                if(type.Length is 0 or >80||type.Any(char.IsControl))continue;
                long? size=long.TryParse((string?)enclosure.Attribute("length"),NumberStyles.None,CultureInfo.InvariantCulture,out long length)&&
                    length>0?length:null;
                var item=new PodcastMedia(TvLibrary.Hash(uri.AbsoluteUri),uri.AbsoluteUri,type,size);
                if(!media.Any(prior=>prior.Id==item.Id))media.Add(item);
                if(media.Count==4)break;
            }
            string title=Text(Value(entry,"title"),240);
            if(media.Count==0||title=="")continue;
            string? guid=Value(entry,atom?"id":"guid");
            string id=TvLibrary.Hash(guid is {Length:>0 and <=4096}?"guid:"+guid:"media:"+media[0].Address);
            string episodeLanguage=TvLibrary.Code(Value(entry,"language")??(string?)entry.Attribute(XNamespace.Xml+"lang"));
            episodes.Add(new(id,title,Text(Value(entry,"summary")??Value(entry,"description")??Value(entry,"content"),1200),
                Published(Value(entry,"published")??Value(entry,"pubDate")??Value(entry,"updated")),Duration(Value(entry,"duration")),
                episodeLanguage!=""?episodeLanguage:language!=""?language:null,Text(Value(entry,"author"),180) is {Length:>0} creator?creator:author,
                media.ToArray()));
        }
        return episodes.DistinctBy(episode=>episode.Id).OrderByDescending(episode=>episode.Published).Take(MaximumEpisodes).ToArray();
    }
    internal static (string Id,string Name,string Address)[] Import(string file)
    {
        using var stream=LocalShareFiles.Open(file);
        if(stream.Length>1024*1024)throw new IOException(I18n.Diagnostic("The OPML file is too large.", "3e2ec2a8152d"));
        var doc=Document(stream);
        if(doc.Name.LocalName!="opml")throw new FormatException(I18n.Diagnostic("Select an OPML subscription list.", "8114466e19d7"));
        return doc.Descendants().Where(node=>node.Name.LocalName=="outline").Take(4096)
            .Select(node=>Address((string?)node.Attribute("xmlUrl"),out var uri)?
                (Id:TvLibrary.Hash(uri.AbsoluteUri),Name:Text((string?)node.Attribute("title")??(string?)node.Attribute("text"),120),Address:uri.AbsoluteUri):
                (Id:"",Name:"",Address:""))
            .Where(item=>item.Id!="").DistinctBy(item=>item.Id).Take(512)
            .Select(item=>(item.Id,item.Name==""?new Uri(item.Address).IdnHost:item.Name,item.Address)).ToArray();
    }
}
