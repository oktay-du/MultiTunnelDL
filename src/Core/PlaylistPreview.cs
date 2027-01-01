using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

// No source text, URL, query, path, username or arbitrary attributes cross
// the preview boundary. Even URLs in metadata are never fetched.
public sealed record PlaylistChannel(string Name, string Protocol, string Source, string Group, string Language,
    string Country, string Id, string Audio, bool HasLogo, bool HasGuide, int OtherAttributes, string Status);
public sealed record PlaylistSummary(string Kind, PlaylistChannel[] Channels, int Variants, int Segments, int Blocked,int GuideCount=0);
internal sealed class PlaylistItem
{
    internal required PlaylistChannel Info { get; init; }
    internal Uri? Location { get; init; }
    internal string? Logo { get; init; }
    internal string? Guide { get; init; }
    internal Dictionary<string,string> Extra { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}
internal sealed class ParsedList
{
    internal List<PlaylistItem> Entries { get; } = [];
    internal HashSet<string> GuideAddresses {get;}=new(StringComparer.Ordinal);
    internal string Kind = "M3U";
    internal int Blocked, Segments, Variants;
    internal PlaylistSummary Summary() => new(Kind, Entries.Select(x => x.Info).ToArray(), Variants, Segments, Blocked,GuideAddresses.Count);
}

internal static class PlaylistReader
{
    internal const int Bytes = 512 * 1024;
    const int MaxRows = 20000, MaxItems = 2000, MaxDepth = 3, MaxRedirects = 4;
    static readonly Regex Field = new("""([A-Za-z0-9_-]{1,56})\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s,]+))""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Sensitive = new(@"(://|[\\/=?&@#%<>]|bearer\s|password|secret|token|api[_-]?key|[\w-]{32,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
        { "tvg-id","tvg-name","tvg-logo","group-title","tvg-country","tvg-language","audio-track","audio","radio","url-tvg","x-tvg-url" };
    static string Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 160 || Sensitive.IsMatch(s) ||
            s.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return "";
        return s.Trim();
    }

    internal static bool LooksLike(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is string row)
        {
            string line = row.Trim().TrimStart('\uFEFF');
            if (line.StartsWith("#EXTM3U",StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#EXTINF:",StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("#EXT-X-",StringComparison.OrdinalIgnoreCase) ||
                line.Equals("[playlist]",StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("<playlist",StringComparison.OrdinalIgnoreCase) &&
                    text.Contains("xspf.org/ns/0",StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // Convert alternate radio and media list formats into the same strictly
    // limited parser. Locations remain data, including relative locations.
    private static (string Text,string Kind) NormalizePlaylist(string input,int maxItems,int maxBytes)
    {
        string trimmed=input.TrimStart('\uFEFF',' ','\r','\n','\t');
        if(!trimmed.StartsWith("[playlist]",StringComparison.OrdinalIgnoreCase) &&
            !(trimmed.StartsWith("<",StringComparison.Ordinal) &&
              (trimmed.StartsWith("<playlist",StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("xspf.org/ns/0",StringComparison.OrdinalIgnoreCase))))return (input,"M3U");
        var output=new StringBuilder("#EXTM3U\n");
        int count=0;
        void Append(string location,string? title,bool radio,string? image=null)
        {
            location=location.Trim();
            if(location.Length==0 || location.Length>8192 || location.StartsWith('#') || location.Any(char.IsControl))
                throw new FormatException(I18n.Diagnostic("Invalid media address in the playlist.", "e337a158d9a3"));
            if(++count>maxItems)throw new FormatException(I18n.Diagnostic("Too many entries in the playlist.", "681746fdf1ff"));
            string name=Clean(title);
            output.Append("#EXTINF:-1");
            if(radio)output.Append(" radio=\"true\"");
            if(image is {Length:>0 and <=2048} && !image.Any(c=>char.IsControl(c) || c is '"' or '\\'))
                output.Append(" tvg-logo=\"").Append(image).Append('"');
            output.Append(',').Append(name.Length>0?name:$"Entry {count}").Append('\n').Append(location).Append('\n');
            if(output.Length>maxBytes)throw new FormatException(I18n.Diagnostic("The converted playlist is too large.", "fe5e8e2ba4d1"));
        }
        if(trimmed.StartsWith("[playlist]",StringComparison.OrdinalIgnoreCase))
        {
            var files=new SortedDictionary<int,string>();
            var titles=new Dictionary<int,string>();
            int? declared=null;
            int rows=0;
            using var reader=new StringReader(trimmed);
            while(reader.ReadLine() is string raw)
            {
                if(++rows>maxItems*4+32 || raw.Length>8192)throw new FormatException(I18n.Diagnostic("Invalid PLS list.", "5b34405ee8d7"));
                string line=raw.Trim();
                if(line=="" || line.StartsWith(';') || line.StartsWith('#') || line.Equals("[playlist]",StringComparison.OrdinalIgnoreCase))continue;
                int separator=line.IndexOf('=');
                if(separator<1)continue;
                string key=line[..separator].Trim(),value=line[(separator+1)..].Trim();
                if(value.Length>=2 && value[0]=='"' && value[^1]=='"')value=value[1..^1];
                if(key.Equals("NumberOfEntries",StringComparison.OrdinalIgnoreCase))
                {
                    if(declared!=null || !int.TryParse(value,out int number) || number<1 || number>maxItems)
                        throw new FormatException(I18n.Diagnostic("Invalid number of entries in the PLS list.", "e2b022076136"));
                    declared=number;continue;
                }
                bool isFile=key.StartsWith("File",StringComparison.OrdinalIgnoreCase),isTitle=key.StartsWith("Title",StringComparison.OrdinalIgnoreCase);
                if(!isFile && !isTitle)continue;
                if(!int.TryParse(key[(isFile?4:5)..],out int index) || index<1 || index>maxItems)
                    throw new FormatException(I18n.Diagnostic("Invalid PLS entry number.", "4057d4f5a9e0"));
                if(isFile)
                {
                    if(!files.TryAdd(index,value))throw new FormatException(I18n.Diagnostic("Duplicate media address in the PLS list.", "3428e42d9f64"));
                }
                else if(!titles.TryAdd(index,value))throw new FormatException(I18n.Diagnostic("Double title in the PLS list.", "29f4a13bef03"));
            }
            if(files.Count==0 || declared!=null && declared!=files.Count)throw new FormatException(I18n.Diagnostic("Incomplete PLS list.", "cb58dd56f2e7"));
            foreach(var entry in files)Append(entry.Value,titles.GetValueOrDefault(entry.Key),true);
            return Complete("PLS");
        }
        using var textReader=new StringReader(trimmed);
        using var xml=XmlReader.Create(textReader,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=maxBytes});
        var root=XElement.Load(xml);
        if(root.Name.LocalName!="playlist" || root.Name.NamespaceName is not ("" or "http://xspf.org/ns/0/"))
            throw new FormatException(I18n.Diagnostic("Invalid XSPF playlist.", "6199751c53d6"));
        var ns=root.Name.Namespace;
        foreach(var track in root.Element(ns+"trackList")?.Elements(ns+"track")??[])
        {
            string? title=(string?)track.Element(ns+"title");
            string? image=(string?)track.Element(ns+"image");
            foreach(var location in track.Elements(ns+"location"))
                Append(location.Value,title,false,image);
        }
        if(count==0)throw new FormatException(I18n.Diagnostic("No media addresses in the XSPF list.", "1a1dd5200c94"));
        return Complete("XSPF");

        (string Text,string Kind) Complete(string format)
        {
            var result=output.ToString();
            if(Encoding.UTF8.GetByteCount(result)>maxBytes)
                throw new FormatException(I18n.Diagnostic("The converted playlist is too large.", "fe5e8e2ba4d1"));
            return (result,format);
        }
    }

    internal static bool IsHls(IEnumerable<string> lines) => lines.Any(line =>
        line.Split(':',2)[0] is "#EXT-X-STREAM-INF" or "#EXT-X-I-FRAME-STREAM-INF" or "#EXT-X-TARGETDURATION"
            or "#EXT-X-MEDIA-SEQUENCE" or "#EXT-X-ENDLIST" or "#EXT-X-MAP" or "#EXT-X-PART" or "#EXT-X-PLAYLIST-TYPE");

    static bool IsHomeHost(Uri url)
    {
        string host = url.IdnHost.TrimEnd('.');
        if (IPAddress.TryParse(host,out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var b = ip.GetAddressBytes();
            return ip.IsIPv6UniqueLocal || b.Length == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 ||
                b[0] == 172 && b[1] is >=16 and <=31);
        }
        return host is "fritz.box" || host.EndsWith(".fritz.box", StringComparison.OrdinalIgnoreCase);
    }

    static bool Allowed(Uri url, bool home)
    {
        if (url.Scheme is not ("http" or "https" or "rtsp" or "rtp" or "udp") ||
            url.Host.Length == 0 || url.UserInfo.Length > 0 || url.Fragment.Length > 0 || url.Port == 0) return false;
        string host = url.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (IsHomeHost(url)) return home;
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var b = ip.GetAddressBytes();
            if (home && url.Scheme is "udp" or "rtp" && b.Length == 4 && b[0] == 239) return true;
            return Engine.IsPublicTrackerAddress(ip) && !ip.IsIPv6Teredo && !(b.Length == 16 && b[0] == 32 && b[1] == 2);
        }
        return url.HostNameType == UriHostNameType.Dns && host.Contains('.') &&
            !new[]{"localhost","local","internal","home","lan","localdomain","home.arpa","onion"}.Any(x => host == x || host.EndsWith("." + x, StringComparison.Ordinal));
    }

    static bool Resolve(string raw, Uri? parent, bool home, out Uri? target)
    {
        target = null;
        if (raw.Length is 0 or > 4096 || raw.Any(c => char.IsControl(c) || c is '\\' or '<' or '>' or '"' or '|') ||
            raw.Contains("%0d",StringComparison.OrdinalIgnoreCase) || raw.Contains("%0a",StringComparison.OrdinalIgnoreCase)) return false;
        Uri? uri;
        if (!(parent == null ? Uri.TryCreate(raw,UriKind.Absolute,out uri) : Uri.TryCreate(parent,raw,out uri))) return false;
        try
        {
            if (!Allowed(uri,home)) return false;
            target = uri;
            return true;
        }
        catch (UriFormatException) { return false; }
    }

    static Dictionary<string,string> Attributes(string line, out string title)
    {
        int end = line.Length;
        char quote = '\0';
        for (int i=0; i<line.Length; i++)
        {
            if (quote != '\0') { if (line[i]==quote) quote='\0'; continue; }
            if (line[i] is '"' or '\'' && i>0 && line[i-1]=='=') quote=line[i];
            if (line[i]==',') { end=i; break; }
        }
        title = end < line.Length ? Clean(line[(end+1)..]) : "";
        Dictionary<string,string> attrs = new(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Field.Matches(line[..end]))
        {
            if (attrs.Count >= 64) throw new FormatException(I18n.Diagnostic("Too many attributes in one entry.", "202ecca92bfd"));
            var g=match.Groups;
            attrs[g[1].Value]=g[2].Success ? g[2].Value : g[3].Success ? g[3].Value : g[4].Value;
        }
        return attrs;
    }

    // A caller may supply an already available set of documents. No implicit
    // filesystem, HTTP, DNS, process or redirect access is performed here.
    internal static ParsedList Parse(string text, string? origin = null, bool home = false,
        IReadOnlyDictionary<string,string>? documents = null, IReadOnlyDictionary<string,string>? redirects = null,
        bool catalog = false, bool kodi = false)
    {
        var list = new ParsedList();
        Uri? root = null;
        if (!string.IsNullOrWhiteSpace(origin) && (!Resolve(origin.Trim(),null,home,out root) ||
            root!.Scheme is not ("http" or "https") || root.Query.Length != 0))
            throw new FormatException(I18n.Diagnostic("Enter a permitted HTTP or HTTPS list address without access data.", "030b539846ea"));
        // A public origin must never gain LAN privileges via a checkbox.
        bool local = home && (root == null || IsHomeHost(root));
        int remaining=catalog?16*1024*1024:Bytes, rows=catalog?175000:MaxRows, documentsLeft=64;
        var visited = new HashSet<Uri>();
        Read(text,root,0,local);
        if (list.Entries.Count == 0 && list.Blocked == 0) throw new FormatException(I18n.Diagnostic("No transmitters or HLS tracks found in the list.", "e4915fae63f2"));
        return list;

        void Add(PlaylistItem item)
        {
            if (list.Entries.Count >= (catalog?50000:MaxItems))
                throw new FormatException(catalog ? I18n.Diagnostic("The list contains more than 50,000 entries.", "5ee5be91b27e") : I18n.Diagnostic("The list contains more than 2,000 entries.", "2e0ad2cd1ab3"));
            list.Entries.Add(item);
        }

        void Read(string input, Uri? source, int depth, bool allowHome)
        {
            if (source != null && !visited.Add(source)) { list.Blocked++; return; }
            if (--documentsLeft < 0 || input.Length > remaining || (remaining -= Encoding.UTF8.GetByteCount(input)) < 0)
                throw new FormatException(I18n.Diagnostic("The lists exceed the common size limit.", "67a91e9bdfe6"));
            var normalized=NormalizePlaylist(input,catalog?50000:MaxItems,catalog?16*1024*1024:Bytes);
            input=normalized.Text;
            if(depth==0)list.Kind=normalized.Kind;
            var lines = new List<string>();
            using var reader = new StringReader(input.TrimStart('\uFEFF'));
            while (reader.ReadLine() is string line)
            {
                if (--rows < 0 || line.Length > 8192 || line.Contains('\0')) throw new FormatException("Too many, too long or invalid lines.");
                line=line.Trim();
                if (line.Length>0) lines.Add(line);
            }
            if (lines.Count == 0) throw new FormatException(I18n.Diagnostic("The list is empty.", "47b467624229"));
            if (IsHls(lines))
            {
                if (lines[0] != "#EXTM3U") throw new FormatException(I18n.Diagnostic("The HLS head is missing.", "d2a7452af200"));
                int variants = 0, segments = 0;
                bool expectVariant = false;
                foreach (var l in lines)
                {
                    if (l.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal)) { expectVariant=true; continue; }
                    if (l.StartsWith('#'))
                    {
                        if (l.StartsWith("#EXT-X-",StringComparison.Ordinal) && l.Contains("URI=",StringComparison.Ordinal))
                        {
                            var fields = Field.Matches(l).Cast<Match>().Where(m => m.Groups[1].Value == "URI").ToArray();
                            if (fields.Length != 1 || !SafeHls(fields[0].Groups[2].Value, source, allowHome))
                                throw new FormatException(I18n.Diagnostic("The HLS list contains an unauthorized media address.", "e6e2ccd736ce"));
                            if (l.StartsWith("#EXT-X-I-FRAME-STREAM-INF:",StringComparison.Ordinal)) variants++;
                            if (l.StartsWith("#EXT-X-PART:",StringComparison.Ordinal)) segments++;
                        }
                        continue;
                    }
                    if (!SafeHls(l,source,allowHome)) throw new FormatException(I18n.Diagnostic("The HLS list contains an inadmissible address.", "97b8838f52d6"));
                    if (expectVariant) variants++; else segments++;
                    expectVariant=false;
                }
                if (expectVariant || (variants==0)==(segments==0)) throw new FormatException(I18n.Diagnostic("Incomplete or mixed HLS list.", "0534b8316523"));
                string kind = variants > 0 ? "HLS-Master" : "HLS media";
                if(depth==0) list.Kind=kind;
                list.Variants+=variants;
                list.Segments+=segments;
                Add(new(){ Location=source, Info=new(kind,"HLS",Origin(source),"","","","","",false,false,0,
                    variants>0 ? $"{variants} Variants" : $"{segments} Segments") });
                return;
            }
            var attrs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            string title="", defaultGuide="";
            bool invalid=false,pendingInfo=false;
            foreach (var l in lines)
            {
                if (l.StartsWith("#EXTM3U",StringComparison.OrdinalIgnoreCase))
                {
                    var header=Attributes(l,out _);
                    defaultGuide=header.GetValueOrDefault("url-tvg") ?? header.GetValueOrDefault("x-tvg-url") ?? "";
                    continue;
                }
                if (l.StartsWith("#EXTINF:",StringComparison.OrdinalIgnoreCase))
                {
                    if(catalog && pendingInfo)throw new FormatException(I18n.Diagnostic("The sender list contains an incomplete entry.", "a0bf3885356a"));
                    pendingInfo=true;
                    attrs=Attributes(l,out title);
                    continue;
                }
                if (l.StartsWith("#EXTGRP:",StringComparison.OrdinalIgnoreCase)) { attrs["group-title"]=l[8..]; continue; }
                if (l.StartsWith('#'))
                {
                    // Ignore ordinary comments. Never turn player options into commands or headers.
                    if (l.StartsWith("#EXTVLCOPT",StringComparison.OrdinalIgnoreCase) ||
                        l.StartsWith("#KODIPROP",StringComparison.OrdinalIgnoreCase) ||
                        l.StartsWith("#EXTHTTP",StringComparison.OrdinalIgnoreCase)) invalid=true;
                    continue;
                }
                try
                {
                    if (invalid) { list.Blocked++; continue; }
                    if (kodi && catalog && l.StartsWith("plugin://",StringComparison.OrdinalIgnoreCase))
                    {
                        // Keep only the station label and EPG id. Never retain or run plugin arguments.
                        Add(new(){Info=Info(null,"About Kodi") with {Protocol="KODI",Source="Kodi"}});
                        continue;
                    }
                    if (!Resolve(l,source,allowHome,out var resolved))
                    {
                        if (source == null && IsRelative(l))
                            Add(new(){Info=Info(null,"Add a list address")});
                        else list.Blocked++;
                        continue;
                    }
                    var url=resolved!;
                    bool redirectFailed=false;
                    for(int hop=0;redirects!=null && redirects.TryGetValue(url.AbsoluteUri,out var dest);hop++)
                    {
                        if (hop>=MaxRedirects || !Resolve(dest,url,allowHome && IsHomeHost(url),out var next) ||
                            next!.Scheme is not ("http" or "https") || url.Scheme=="https" && next.Scheme!="https" ||
                            visited.Contains(next))
                        { redirectFailed=true; break; }
                        url=next;
                    }
                    if (redirectFailed || visited.Contains(url)) { list.Blocked++; continue; }
                    if (documents != null && documents.TryGetValue(url.AbsoluteUri,out var nested))
                    {
                        if (depth>=MaxDepth) { list.Blocked++; continue; }
                        Read(nested,url,depth+1,allowHome && IsHomeHost(url));
                        continue;
                    }
                    string? Resource(string? raw) => raw != null && Resolve(raw, source, allowHome, out var linked) &&
                        linked!.Scheme is "https" or "http" ? linked.AbsoluteUri : null;
                    var logo=Resource(attrs.GetValueOrDefault("tvg-logo"));
                    var guideValue=attrs.GetValueOrDefault("url-tvg") ?? attrs.GetValueOrDefault("x-tvg-url") ?? defaultGuide;
                    var candidates=guideValue.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                        .Take(64).Select(Resource).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                    var guide=candidates.FirstOrDefault();
                    foreach(var candidate in candidates)
                        if(list.GuideAddresses.Count<64)list.GuideAddresses.Add(candidate);
                    var extra=attrs.Where(kv=>!Known.Contains(kv.Key)).ToDictionary(kv=>kv.Key,kv=>kv.Value,StringComparer.OrdinalIgnoreCase);
                    Add(new(){Location=url,Logo=logo,Guide=guide,Extra=extra,
                        Info=Info(url,url.Scheme is "rtsp" or "udp" or "rtp" ? "Tuner" : "Preview") with
                            {HasLogo=logo!=null,HasGuide=guide!=null,OtherAttributes=extra.Count}});
                }
                finally { attrs=new(StringComparer.OrdinalIgnoreCase); title=""; invalid=false;pendingInfo=false; }
            }
            if(catalog && pendingInfo)throw new FormatException(I18n.Diagnostic("The sender list ends in the middle of an entry.", "95c397ff5646"));

            PlaylistChannel Info(Uri? url, string status)
            {
                string Value(string key)=>Clean(attrs.GetValueOrDefault(key));
                var name=title.Length>0 ? title : Value("tvg-name");
                var audio=Value("audio-track");
                if (audio=="") audio=Value("audio");
                if (audio=="" && Value("radio") is "1" or "true") audio="Radio";
                return new(name.Length>0 ? name : $"Entry {list.Entries.Count+1}",url?.Scheme.ToUpperInvariant() ?? "Relative",
                    Origin(url),Value("group-title"),Value("tvg-language"),Value("tvg-country"),Value("tvg-id"),audio,false,false,0,status);
            }
        }

        static string Origin(Uri? uri) => uri == null ? "List of lists" : uri.IsDefaultPort ? uri.IdnHost : uri.Authority;
        static bool IsRelative(string raw) => raw.Length is >0 and <=4096 && !raw.StartsWith("//",StringComparison.Ordinal) &&
            !raw.Any(c=>c is '\\' or '|' or ':' or '<' or '>' or '"' || char.IsControl(c)) &&
            !raw.Contains("%0a",StringComparison.OrdinalIgnoreCase) && !raw.Contains("%0d",StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(raw,UriKind.Relative,out _);
        static bool SafeHls(string raw,Uri? parent,bool home) => parent==null && IsRelative(raw) ||
            Resolve(raw,parent,home,out var address) && address!.Scheme is "http" or "https";
    }
}
