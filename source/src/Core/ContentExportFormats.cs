using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

// Output is generated from explicitly allowed fields. Never serialize a task, a saved search,
// an indexer's original XML, or the top-level dictionary of a torrent.
internal sealed class ContentExportFormats
{
    private readonly ContentIdentity identity;
    private readonly Dictionary<string,byte[]> files=new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyDictionary<string,byte[]> Files=>files;
    internal static readonly string[] Networks=["torrent","ed2k","gnutella","opennap","winmx","ares","fasttrack","usenet"];
    internal ContentExportFormats(ContentIdentity identity,IEnumerable<string> origin)
    {
        this.identity=identity;
        foreach(var file in identity.Files) ValidateName(file.Name);
        var manifest=new {
            schema="MultiTunnelDL.Content",version=1,identity=identity.Key,package=identity.Package,
            bytes=identity.Length,origin=origin.Distinct().Order(StringComparer.Ordinal).ToArray(),
            files=identity.Files.Select(f=>new{name=f.Name,length=f.Length,sha256=f.Sha256})
        };
        files.Add("manifest.json",JsonSerializer.SerializeToUtf8Bytes(manifest,new JsonSerializerOptions{WriteIndented=true}));
        Lines("checksums.sha256",identity.Files.Select(f=>$"{f.Sha256}  {f.Name}"));
    }

    internal static void ValidateName(string name)
    {
        if(string.IsNullOrEmpty(name) || name.Length>2048 || name.IndexOfAny([':', '"', '*', '?', '<', '>', '|'])>=0 || name.Contains('\\') || name.Any(c=>char.IsControl(c) ||
            char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or
            System.Globalization.UnicodeCategory.ParagraphSeparator) || name.Split('/').Any(p=>p is "" or ".." or "." ||
                p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            throw new FormatException(I18n.Diagnostic("The relative filename is not allowed for export.", "dec8e6dd4f8f"));
    }

    private void Lines(string name,IEnumerable<string> lines)=>files.Add(name,Encoding.UTF8.GetBytes(string.Join('\n',lines)+"\n"));
    internal void Ids(bool ed2k,bool gnutella)
    {
        Lines("netzkennungen.txt",new[]{"Local identifiers · no proof of accessibility",identity.Key}
            .Concat(identity.Files.Select(f=>f.Name+"\tSHA-256 "+f.Sha256+(ed2k?"\teD2k "+f.Ed2k:"")+
                (gnutella?"\turn:sha1:"+Sha1(f):""))));
    }
    private static string Sha1(ContentMember f)=>Gnutella.EncodeSha1(Convert.FromHexString(f.Sha1));

    internal bool Links(string network)
    {
        var payload=identity.Files.Where(f=>f.Length>0).ToArray();
        if(payload.Length==0)return false;
        switch(network)
        {
            case "ed2k":
                var links=payload.Select(f=>new Ed2kFileHash(Path.GetFileName(f.Name),f.Length,f.Ed2k,null,null).Link).ToArray();
                foreach(var link in links)_=Ed2kFile.Parse(link);
                Lines("ed2k.txt",links);
                return true;
            case "gnutella":
                Lines("gnutella.txt",payload.Select(f=>"magnet:?xt=urn:sha1:"+Sha1(f)+"&xl="+
                    f.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+"&dn="+Uri.EscapeDataString(Path.GetFileName(f.Name))));
                return true;
            case "opennap" or "winmx" or "fasttrack" or "ares":
                Lines(network+".txt",new[]{"Search information for: "+network+" · No direct links or confirmed sources","Filename\tBytes\tSHA-256"}
                    .Concat(payload.Select(f=>$"{f.Name}\t{f.Length}\t{f.Sha256}")));
                return true;
            default:return false;
        }
    }

    internal void Magnet(string magnet)=>Lines("magnet.txt",[magnet]);
    internal bool TorrentFile(byte[] raw,string verifiedHash)
    {
        // 'info' is hash-bound. Refuse to forward unknown fields in it instead of editing it.
        var root=Bencode.Parse(raw,maxNodes:300000).Map;
        var info=root["info"];
        var map=info.Map;
        if(map.Keys.Any(k=>k is not ("name" or "length" or "piece length" or "pieces" or "files" or "file tree" or
            "meta version" or "private")) || map.TryGetValue("private",out var priv) && priv.Number!=0)return false;
        string name=map["name"].Text;
        ValidateName(name);
        if(name.Contains('/')|| !identity.Package && name!=identity.Files[0].Name)return false;
        var allowed=identity.Files.Select(f=>f.Name).ToHashSet(StringComparer.Ordinal);
        if(map.TryGetValue("files",out var entries))
        {
            foreach(var entry in entries.Items)
            {
                if(entry.Map.Keys.Any(k=>k is not ("length" or "path")))return false;
                string rel=string.Join('/',entry.Map["path"].Items.Select(s=>s.Text));
                ValidateName(rel);
                if(!allowed.Contains(rel))return false;
            }
        }
        bool Tree(Bencode branch,string prefix)
        {
            foreach(var (part,node) in branch.Map)
            {
                if(part.Length==0)
                {
                    if(!allowed.Contains(prefix) || node.Map.Keys.Any(k=>k is not ("length" or "pieces root")))return false;
                }
                else
                {
                    ValidateName(part);
                    if(part.Contains('/') || !Tree(node,prefix==""?part:prefix+"/"+part))return false;
                }
            }
            return true;
        }
        if(map.TryGetValue("file tree",out var tree) && !Tree(tree,""))return false;
        using var slim=new MemoryStream();
        slim.Write("d4:info"u8);
        slim.Write(raw.AsSpan(info.Start,info.End-info.Start));
        if(map.ContainsKey("file tree") && root.TryGetValue("piece layers",out var layers))
        {
            if(layers.Map.Values.Any(v=>v.Bytes.Length%32!=0))return false;
            slim.Write("12:piece layers"u8);
            slim.Write(raw.AsSpan(layers.Start,layers.End-layers.Start));
        }
        slim.WriteByte((byte)'e');
        var result=slim.ToArray();
        if(Torrent.LocalMetadata(result,verifiedHash.Length==64).FileList.InfoHash!=verifiedHash)return false;
        files.Add("Contents.torrent",result);
        return true;
    }

    internal bool NewsIndex(byte[] raw,UsenetTransferMetrics metrics)
    {
        if(raw.Length>Usenet.MaxNzb || metrics.UnavailableArticles!=0 || metrics.RejectedArticles!=0 || metrics.RepairedFiles!=0 ||
            metrics.Files!=identity.Files.Length)return false;
        var items=Usenet.Parse(raw);
        if(items.Length!=metrics.Files || items.Sum(f=>f.Articles.Length)!=metrics.ExpectedArticles)return false;
        using var input=new MemoryStream(raw,false);
        using var xml=XmlReader.Create(input,new XmlReaderSettings { DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=Usenet.MaxNzb });
        var original=XElement.Load(xml);
        XNamespace old=original.Name.Namespace,ns="http://www.newzbin.com/DTD/2003/nzb";
        var clean=new XElement(ns+"nzb");
        var remaining=identity.Files.Select(f=>f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        int index=0;
        foreach(var source in original.Elements(old+"file"))
        {
            var part=items[index++];
            var name=part.Name;
            if(name==null || !remaining.Remove(name) || name.Contains('/') || name.Contains('"'))return false;
            var groups=source.Element(old+"groups")?.Elements(old+"group").Select(g=>g.Value.Trim()).Distinct().ToArray()??[];
            if(groups.Length is 0 or >64 || groups.Any(g=>g.Length is 0 or >160 || g.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or '+'))))return false;
            var segments=new XElement(ns+"segments");
            foreach(var segment in source.Element(old+"segments")!.Elements(old+"segment").OrderBy(e=>(int)e.Attribute("number")!))
            {
                int n=(int)segment.Attribute("number")!;
                if(!long.TryParse((string?)segment.Attribute("bytes"),out long length) || length<=0)return false;
                string id=part.Articles[n-1];
                if(!seen.Add(id) || id.Contains("://",StringComparison.Ordinal) || id.Contains('?') || id.Contains('\\'))return false;
                segments.Add(new XElement(ns+"segment",new XAttribute("bytes",length),new XAttribute("number",n),id));
            }
            var date=long.TryParse((string?)source.Attribute("date"),out long time) && time is >0 and <=253402300799 ? time : 0;
            clean.Add(new XElement(ns+"file",new XAttribute("poster",""),new XAttribute("date",date),
                new XAttribute("subject","\""+name+"\" yEnc"),new XElement(ns+"groups",groups.Select(g=>new XElement(ns+"group",g))),segments));
        }
        var result=Encoding.UTF8.GetBytes(clean.ToString(SaveOptions.DisableFormatting));
        if(result.Length>Usenet.MaxNzb || Engine.ArticleIdentity(raw)!=Engine.ArticleIdentity(result))return false;
        files.Add("Contents.nzb",result);
        return true;
    }
}
