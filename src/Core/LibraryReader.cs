using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace MultiTunnelDL.Core;

public sealed record LibraryReaderPage(int Index,string Title,bool Image,string? Text=null,bool HasLayout=false);
public sealed record LibraryReaderInfo(string Id,string Format,int PageCount,LibraryReaderPage[] Pages,int Position,int? NextOffset=null);
public sealed record LibraryReaderText(string Id,int Index,string Title,string? Text,bool Image,int? NextOffset);
public sealed record DocumentMetadata(string Title="",string Creator="",string Description="",string Language="",string Publisher="",
    string Subject="",string Date="",string Series="",string Issue="",string Identifier="");
public sealed record LibraryDocumentInfo(string Id,string Format,int Pages,DocumentMetadata Metadata,bool CoverAvailable);
internal sealed record ReaderProgress(long Bytes,long Modified,int Position,int Zoom=100,bool Reverse=false,int PageCount=0,DateTimeOffset? Viewed=null);

// Local archive-backed document. Entries are read in place and never extracted.
internal sealed partial class LibraryReader:IDisposable
{
    private const int MaxPages=12000,MaxXml=4*1024*1024,MaxImage=24*1024*1024;
    private sealed record Chapter(string Title,string? Entry,string? Text,bool Image,ReaderLayoutPage? Layout=null);
    private readonly FileStream file;
    private readonly ZipArchive? archive;
    private readonly Dictionary<string,ZipArchiveEntry> entries=new(StringComparer.Ordinal);
    private readonly Dictionary<string,long> managedEntries=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(long Offset,int Length)> mobiImages=new(StringComparer.Ordinal);
    private readonly Chapter[] chapters;
    private readonly object sync=new();
    private string? coverEntry;
    private byte[]? fb2Cover;
    internal DocumentMetadata Metadata{get;private set;}=new();
    internal bool CoverAvailable=>coverEntry!=null || fb2Cover!=null || Format is "PDF" or "CBZ" or "CBR" or "CB7" ||
        mobiImages.Count>0&&chapters is {Length:>0}&&chapters[0].Image;
    internal string Format{get;}
    internal long Bytes{get;}
    internal long Modified{get;}
    internal int Count=>chapters.Length;
    internal static bool Supports(string path)=>Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" or ".epub" or ".cbz" or ".cbr" or ".cb7" or ".fb2" or ".txt" or ".md" or
        ".docx" or ".docm" or ".dotx" or ".dotm" or ".odt" or ".ott" or ".html" or ".htm" or ".xhtml" or ".rtf" or
        ".xlsx" or ".xlsm" or ".xltx" or ".xltm" or ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" or
        ".ods" or ".ots" or ".odp" or ".otp" or
        ".mobi" or ".azw" or ".azw3"=>true,
        ".prc" or ".pdb"=>IsPalmTextContainer(path),
        _=>false
    };
    internal LibraryReader(string path,CancellationToken token)
    {
        file=LocalShareFiles.Open(path,true);
        try
        {
            Bytes=file.Length;Modified=File.GetLastWriteTimeUtc(file.Name).Ticks;
            Format=Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant();
            if(Format=="PDF")
            {
                if(file.Length>1024L*1024*1024)throw new FormatException(I18n.Diagnostic("The PDF document is larger than 1 GiB.", "4a2c6a2875b0"));
                token.ThrowIfCancellationRequested();
                chapters=Enumerable.Range(0,LocalVision.PdfPages(file.Name))
                    .Select(index=>new Chapter("Side "+(index+1),null,null,true)).ToArray();
            }
            else if(Format is "EPUB" or "CBZ" or "DOCX" or "DOCM" or "DOTX" or "DOTM" or "ODT" or "OTT" or
                "XLSX" or "XLSM" or "XLTX" or "XLTM" or "PPTX" or "PPTM" or "PPSX" or "PPSM" or "POTX" or "POTM" or
                "ODS" or "OTS" or "ODP" or "OTP")
            {
                if(file.Length>8L*1024*1024*1024)throw new FormatException(I18n.Diagnostic("The local book archive is larger than 8 GiB.", "cfa47ee4f0b9"));
                archive=new ZipArchive(file,ZipArchiveMode.Read,leaveOpen:true);
                if(archive.Entries.Count>MaxPages+2000)throw new FormatException(I18n.Diagnostic("The book archive contains too many entries.", "a99b30910d09"));
                foreach(var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if(entry.Name=="" || !SafeEntry(entry.FullName))continue;
                    if(!entries.TryAdd(entry.FullName,entry))throw new FormatException(I18n.Diagnostic("Duplicate file names in the book archive.", "1c8184a4ae03"));
                }
                chapters=Format switch
                {
                    "CBZ"=>Comic(token),"EPUB"=>Epub(token),
                    "ODT" or "OTT"=>OpenDocument(token),
                    "XLSX" or "XLSM" or "XLTX" or "XLTM"=>SpreadsheetDocument(token),
                    "PPTX" or "PPTM" or "PPSX" or "PPSM" or "POTX" or "POTM"=>PresentationDocument(token),
                    "ODS" or "OTS"=>OdfSpreadsheet(token),"ODP" or "OTP"=>OdfPresentation(token),
                    _=>WordDocument(token)
                };
            }
            else if(Format is "CBR" or "CB7")
            {
                if(file.Length>8L*1024*1024*1024)throw new FormatException(I18n.Diagnostic("The local comic archive is larger than 8 GiB.", "1d744062f5f2"));
                using var source=OpenManaged();
                if(source.IsEncrypted)throw new ArchivePasswordException(I18n.Diagnostic("The comic archive is encrypted.", "020b13548781"));
                long expanded=0;
                int total=0;
                foreach(var entry in source.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if(++total>MaxPages+2000)throw new FormatException(I18n.Diagnostic("The comic archive contains too many entries.", "ff1980d19dfb"));
                    if(entry.IsEncrypted)throw new ArchivePasswordException(I18n.Diagnostic("The comic archive is encrypted.", "020b13548781"));
                    if(entry.Size<0 || entry.Size>2L*1024*1024*1024-expanded)
                        throw new FormatException(I18n.Diagnostic("The comic archive is too large for direct side viewing.", "0d8e6ead1921"));
                    expanded+=entry.Size;
                    if(entry.IsDirectory || entry.LinkTarget!=null || entry.Key is not {} name || !SafeEntry(name.Replace('\\','/')))continue;
                    if(!managedEntries.TryAdd(name,entry.Size))throw new FormatException(I18n.Diagnostic("Double page names in the comic archive.", "75e1fca97934"));
                }
                chapters=Comic(token);
            }
            else if(Format=="FB2")
            {
                if(file.Length>MaxXml)throw new FormatException(I18n.Diagnostic("The FB2 file is too large.", "058c8929139a"));
                var doc=Xml(file,MaxXml);
                ReadFb2Metadata(doc);
                chapters=doc.Elements().Where(e=>e.Name.LocalName=="body").SelectMany(body=>body.Elements())
                    .Where(e=>e.Name.LocalName=="section").Take(1000)
                    .Select((chapter,index)=>new Chapter(Heading(chapter,index),null,ReadableText(chapter),false)).ToArray();
            }
            else if(Format is "HTML" or "HTM" or "XHTML")
            {
                string html=ReadLocalText(token);
                chapters=HtmlDocument(html,token);
            }
            else if(Format is "MOBI" or "AZW" or "AZW3" or "PRC" or "PDB")
                chapters=MobiDocument(token);
            else if(Format=="RTF")chapters=RtfDocument(token);
            else if(Format is "TXT" or "MD")
            {
                var pages=new List<Chapter>();
                AppendTextPages(pages,ReadLocalText(token),"",token);
                chapters=pages.ToArray();
            }
            else throw new FormatException(I18n.Diagnostic("This format is not available in the internal document reader.", "277764a8b182"));
            if(chapters.Length is <1 or >MaxPages)throw new FormatException(I18n.Diagnostic("No readable pages found in the document.", "2417ab231725"));
        }
        catch{archive?.Dispose();file.Dispose();throw;}
    }

    private static bool SafeEntry(string name)=>name.Length is >0 and <=1024 &&
        !name.StartsWith('/') && !name.Contains('\\') && !name.Contains(':') && !name.Any(char.IsControl) &&
        name.Split('/').All(part=>part is not ("" or "." or ".."));

    private Chapter[] Comic(CancellationToken token)
    {
        static string SortName(string name)=>Regex.Replace(name,@"\d+",part=>part.Value.Length<=12?part.Value.PadLeft(12,'0'):part.Value);
        var pages=new List<Chapter>();
        var candidates=entries.Values.Select(e=>(Name:e.FullName,Length:e.Length))
            .Concat(managedEntries.Select(e=>(Name:e.Key,Length:e.Value)));
        var metadata=candidates.FirstOrDefault(entry=>Path.GetFileName(entry.Name).Equals("ComicInfo.xml",StringComparison.OrdinalIgnoreCase) &&
            entry.Length is >0 and <=MaxXml);
        if(metadata.Name!=null)
        {
            try
            {
                XElement xml;
                if(managedEntries.ContainsKey(metadata.Name))
                {
                    using var memory=new MemoryStream(ManagedImage(metadata.Name,metadata.Length,token),false);
                    xml=Xml(memory,MaxXml);
                }
                else xml=ReadXml(metadata.Name,MaxXml);
                string Get(string key,int max=180)=>TvLibrary.Title(xml.Elements().FirstOrDefault(field=>field.Name.LocalName.Equals(key,StringComparison.OrdinalIgnoreCase))?.Value,max);
                Metadata=new(Get("Title"),Get("Writer") is {Length:>0} writer?writer:Get("Penciller"),Get("Summary",1800),
                    Get("LanguageISO",30),Get("Publisher"),Get("Genre"),Get("Year",12),Get("Series"),Get("Number",40));
            }
            catch(Exception error)when(error is XmlException or IOException or FormatException or UnauthorizedAccessException){}
        }
        foreach(var entry in candidates.OrderBy(e=>SortName(e.Name),StringComparer.OrdinalIgnoreCase).ThenBy(e=>e.Name,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if(Path.GetExtension(entry.Name).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif"))continue;
            if(entry.Length is <=0 or >MaxImage)continue;
            pages.Add(new("Side "+(pages.Count+1),entry.Name,null,true));
        }
        return pages.ToArray();
    }
    private IArchive OpenManaged()
    {
        file.Position=0;
        var streams=new List<Stream>{file};
        var options=SharpCompress.Readers.ReaderOptions.ForExternalStream.WithPassword(null);
        return Format=="CBR"?SharpCompress.Archives.Rar.RarArchive.OpenArchive(streams,options):
            SharpCompress.Archives.SevenZip.SevenZipArchive.OpenArchive(streams,options);
    }

    private Chapter[] Epub(CancellationToken token)
    {
        var container=ReadXml("META-INF/container.xml",MaxXml);
        var rootfile=container.Descendants().FirstOrDefault(e=>e.Name.LocalName=="rootfile")?.Attribute("full-path")?.Value;
        if(rootfile==null || !SafeEntry(rootfile))throw new FormatException(I18n.Diagnostic("EPUB content directory is missing.", "f4444e74e94c"));
        var package=ReadXml(rootfile,MaxXml);
        var manifest=package.Elements().FirstOrDefault(e=>e.Name.LocalName=="manifest")?.Elements()
            .Where(e=>e.Name.LocalName=="item").Take(MaxPages+1).ToArray()??[];
        if(manifest.Length>MaxPages)throw new FormatException(I18n.Diagnostic("Too much EPUB content.", "9b5f942db9b8"));
        var metadata=package.Elements().FirstOrDefault(e=>e.Name.LocalName=="metadata");
        string Value(string key,int max=180)=>TvLibrary.Title(metadata?.Elements().FirstOrDefault(e=>e.Name.LocalName==key)?.Value,max);
        string Creators()=>TvLibrary.Title(string.Join(", ",metadata?.Elements().Where(e=>e.Name.LocalName=="creator").Select(e=>e.Value).Take(12)??[]),520);
        Metadata=new(Value("title"),Creators(),Value("description",1800),Value("language",30),Value("publisher"),Value("subject"),
            Value("date",40),Identifier:Value("identifier",120));
        string? coverId=metadata?.Elements().FirstOrDefault(e=>e.Name.LocalName=="meta" &&
            ((string?)e.Attribute("name"))=="cover")?.Attribute("content")?.Value;
        var cover=manifest.FirstOrDefault(item=>((string?)item.Attribute("properties")??"").Split(' ',StringSplitOptions.RemoveEmptyEntries)
            .Contains("cover-image",StringComparer.Ordinal))??
            manifest.FirstOrDefault(item=>coverId!=null && (string?)item.Attribute("id")==coverId);
        if((string?)cover?.Attribute("href") is {} coverHref &&
            (string?)cover?.Attribute("media-type") is ("image/jpeg" or "image/png" or "image/gif" or "image/bmp") &&
            Relative(rootfile,coverHref) is {} coverPath && entries.TryGetValue(coverPath,out var coverItem) &&
            coverItem.Length is >0 and <=MaxImage)
            coverEntry=coverPath;
        var byId=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var item in manifest)
        {
            string? id=(string?)item.Attribute("id"),href=(string?)item.Attribute("href");
            if(id==null || href==null || (string?)item.Attribute("media-type") is not ("application/xhtml+xml" or "text/html"))continue;
            string? entry=Relative(rootfile,href);
            if(entry!=null && entries.ContainsKey(entry))byId.TryAdd(id,entry);
        }
        var result=new List<Chapter>();
        var spine=package.Elements().FirstOrDefault(e=>e.Name.LocalName=="spine")?.Elements()??[];
        foreach(var item in spine)
        {
            token.ThrowIfCancellationRequested();
            if(item.Name.LocalName!="itemref" || (string?)item.Attribute("linear")=="no" ||
                (string?)item.Attribute("idref") is not {} id || !byId.TryGetValue(id,out var name))continue;
            result.Add(new("Chapter 1 "+(result.Count+1),name,null,false));
            if(result.Count>MaxPages)throw new FormatException(I18n.Diagnostic("Too many EPUB chapters.", "5d8b2c7261cf"));
        }
        return result.ToArray();
    }
    private void ReadFb2Metadata(XElement doc)
    {
        var title=doc.Descendants().FirstOrDefault(element=>element.Name.LocalName=="title-info");
        if(title==null)return;
        string Value(string key,int maximum=180)=>TvLibrary.Title(title.Elements().FirstOrDefault(element=>element.Name.LocalName==key)?.Value,maximum);
        string Creators()=>TvLibrary.Title(string.Join(", ",title.Elements().Where(element=>element.Name.LocalName=="author").Take(12)
            .Select(author=>string.Join(" ",author.Elements().Where(part=>part.Name.LocalName is "first-name" or "middle-name" or "last-name" or "nickname")
                .Select(part=>part.Value)))),520);
        var publication=doc.Descendants().FirstOrDefault(element=>element.Name.LocalName=="publish-info");
        string publisher=TvLibrary.Title(publication?.Elements().FirstOrDefault(item=>item.Name.LocalName=="publisher")?.Value,180);
        string? identifier=publication?.Elements().FirstOrDefault(item=>item.Name.LocalName=="isbn")?.Value;
        var sequence=title.Elements().FirstOrDefault(element=>element.Name.LocalName=="sequence");
        Metadata=new(Value("book-title"),Creators(),Value("annotation",1800),Value("lang",30),publisher,Value("genre"),
            Value("date",40),TvLibrary.Title((string?)sequence?.Attribute("name")),TvLibrary.Title((string?)sequence?.Attribute("number"),40),
            TvLibrary.Title(identifier,120));
        string? href=title.Elements().FirstOrDefault(element=>element.Name.LocalName=="coverpage")?.Descendants()
            .FirstOrDefault(element=>element.Name.LocalName=="image")?.Attributes().FirstOrDefault(attribute=>attribute.Name.LocalName=="href")?.Value;
        if(href is not {Length:>1} || href[0]!='#')return;
        var binary=doc.Elements().FirstOrDefault(element=>element.Name.LocalName=="binary" && (string?)element.Attribute("id")==href[1..]);
        if(binary!=null && binary.Value.Length<=MaxXml)
            try{fb2Cover=Convert.FromBase64String(binary.Value);}
            catch(FormatException){}
    }

    private static string? Relative(string parent,string href)
    {
        if(href.Length is 0 or >1024 || href.Contains(':') || href.Contains('\\') || href.StartsWith('/'))return null;
        string path;
        try{path=Uri.UnescapeDataString(href.Split('#')[0]);}
        catch(UriFormatException){return null;}
        if(path.Contains(':') || path.Contains('\\') || path.Contains('?') || path.StartsWith('/') || path.Any(char.IsControl))return null;
        var segments=parent.Split('/').SkipLast(1).ToList();
        foreach(string part in path.Split('/'))
        {
            if(part=="..")
            {
                if(segments.Count==0)return null;
                segments.RemoveAt(segments.Count-1);
            }
            else if(part is not ("" or "."))segments.Add(part);
        }
        string result=string.Join("/",segments);
        return SafeEntry(result)?result:null;
    }
    private XElement ReadXml(string entry,int maximum)
    {
        if(!entries.TryGetValue(entry,out var part) || part.Length is <=0 || part.Length>maximum)
            throw new FormatException(I18n.Diagnostic("A document section is missing or too large.", "2ee1f6b6c9f3"));
        try
        {
            using var input=part.Open();
            return Xml(input,maximum);
        }
        catch(XmlException) when(Path.GetExtension(entry).ToLowerInvariant() is ".xhtml" or ".html" or ".htm")
        {
            using var input=part.Open();
            using var reader=new StreamReader(input,new UTF8Encoding(false,true),true);
            char[] buffer=new char[8192];
            var body=new StringBuilder();
            int count;
            while((count=reader.Read(buffer,0,buffer.Length))>0)
            {
                if(body.Length+count>maximum)throw new FormatException(I18n.Diagnostic("The document section is too large.", "ce73a9d24f06"));
                body.Append(buffer,0,count);
            }
            string fixedEntities=Regex.Replace(body.ToString(),@"&[A-Za-z][A-Za-z0-9]{1,31};",match=>
            {
                if(match.Value is "&amp;" or "&lt;" or "&gt;" or "&apos;" or "&quot;")return match.Value;
                string decoded=System.Net.WebUtility.HtmlDecode(match.Value);
                if(decoded==match.Value)return "&amp;"+match.Value[1..];
                var escaped=new StringBuilder();
                foreach(var rune in decoded.EnumerateRunes())escaped.Append("&#").Append(rune.Value).Append(';');
                return escaped.ToString();
            });
            using var text=new StringReader(fixedEntities);
            using var xml=XmlReader.Create(text,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,
                MaxCharactersInDocument=maximum,MaxCharactersFromEntities=0});
            return XElement.Load(xml);
        }
    }
    private static XElement Xml(Stream input,int maximum)
    {
        using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,
            MaxCharactersInDocument=maximum,MaxCharactersFromEntities=0});
        return XElement.Load(reader);
    }
    private static string Heading(XElement section,int index)
    {
        var name=section.Elements().FirstOrDefault(e=>e.Name.LocalName=="title")?.Value;
        return string.IsNullOrWhiteSpace(name)?"Chapter 1 "+(index+1):TvLibrary.Title(name,180);
    }
    private static string ReadableText(XElement root)
    {
        var text=new StringBuilder();
        void Add(XNode node,int depth)
        {
            if(depth>100 || text.Length>MaxXml)throw new FormatException(I18n.Diagnostic("The document section is too complex.", "bf13a7b9e1e2"));
            if(node is XText value)
            {
                string clean=Regex.Replace(value.Value,@"\s+"," ");
                text.Append(clean);return;
            }
            if(node is not XElement element)return;
            string tag=element.Name.LocalName.ToLowerInvariant();
            if(tag is "script" or "style" or "head" or "iframe" or "object" or "svg" or "form" or "noscript")return;
            bool block=tag is "p" or "div" or "section" or "article" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or
                "title" or "br" or "li" or "blockquote" or "empty-line" or "subtitle" or "stanza" or "v";
            if(block && text.Length>0 && text[^1]!='\n')text.AppendLine();
            if(tag is "img" or "image")
            {
                var alt=(string?)element.Attribute("alt");
                if(!string.IsNullOrWhiteSpace(alt))text.Append('[').Append(alt).Append(']');
            }
            foreach(var child in element.Nodes())Add(child,depth+1);
            if(block && text.Length>0 && text[^1]!='\n')text.AppendLine();
        }
        Add(root,0);
        return Regex.Replace(text.ToString(),"(?m)^[ \t]+|[ \t]+$","").Trim();
    }

    internal LibraryReaderPage[] Pages(int offset=0,int limit=100)=>
        chapters.Skip(offset).Take(limit).Select((chapter,index)=>new LibraryReaderPage(index+offset,chapter.Title,chapter.Image,HasLayout:chapter.Layout!=null)).ToArray();
    internal LibraryReaderPage Text(int index,CancellationToken token)
    {
        lock(sync)
        {
            token.ThrowIfCancellationRequested();
            if(index<0 || index>=chapters.Length)throw new FormatException(I18n.Diagnostic("Page outside the document.", "dddbe2e5f928"));
            var chapter=chapters[index];
            if(chapter.Image)return new(index,chapter.Title,true,HasLayout:chapter.Layout!=null);
            if(chapter.Layout!=null)return new(index,chapter.Title,false,chapter.Layout.PlainText,true);
            if(chapter.Text!=null)return new(index,chapter.Title,false,chapter.Text);
            var doc=ReadXml(chapter.Entry!,MaxXml);
            var body=doc.Descendants().FirstOrDefault(e=>e.Name.LocalName=="body")??doc;
            var heading=body.Descendants().FirstOrDefault(e=>e.Name.LocalName is "h1" or "h2")?.Value;
            string title=TvLibrary.Title(heading,180);
            bool illustrated=body.Descendants().Where(x=>x.Name.LocalName is "img" or "image").Take(2).Count()==1 &&
                !body.DescendantNodes().OfType<XText>().Any(x=>!string.IsNullOrWhiteSpace(x.Value)) &&
                EpubImage(body,chapter.Entry!)!=null;
            return new(index,title==""?chapter.Title:title,illustrated,illustrated?null:ReadableText(body));
        }
    }
    internal ReaderLayoutPage? Layout(int index)
    {
        lock(sync)
        {
            if(index<0||index>=chapters.Length)throw new FormatException(I18n.Diagnostic("Page outside the document.", "dddbe2e5f928"));
            return chapters[index].Layout;
        }
    }
    internal byte[] Image(int index,CancellationToken token)
    {
        lock(sync)
        {
            if(index<0 || index>=chapters.Length)throw new FormatException(I18n.Diagnostic("No image page in the document.", "a99f4f629922"));
            var chapter=chapters[index];
            string? image=chapter.Image?chapter.Entry:null;
            if(image!=null&&mobiImages.TryGetValue(image,out var range))
            {
                token.ThrowIfCancellationRequested();
                var bytes=new byte[range.Length];file.Position=range.Offset;
                for(int offset=0;offset<bytes.Length;)
                {
                    token.ThrowIfCancellationRequested();
                    int count=file.Read(bytes,offset,Math.Min(65536,bytes.Length-offset));
                    if(count==0)throw new IOException(I18n.Diagnostic("Incomplete Kindle image page.", "06af90564bbc"));
                    offset+=count;
                }
                return bytes;
            }
            if(image!=null && managedEntries.TryGetValue(image,out long size))
                return ManagedImage(image,size,token);
            if(image==null && Format=="EPUB" && chapter.Entry!=null)
            {
                var doc=ReadXml(chapter.Entry,MaxXml);
                image=EpubImage(doc,chapter.Entry);
            }
            if(image==null || !entries.TryGetValue(image,out var entry) || entry.Length is <=0 or >MaxImage)
                throw new FormatException(I18n.Diagnostic("No image page in the document.", "a99f4f629922"));
            using var input=entry.Open();
            return ReadImage(input,entry.Length,null,token);
        }
    }
    internal byte[]? Cover(CancellationToken token)
    {
        lock(sync)
        {
            token.ThrowIfCancellationRequested();
            if(fb2Cover!=null)return fb2Cover.ToArray();
            if(coverEntry!=null && entries.TryGetValue(coverEntry,out var cover))
            {
                using var input=cover.Open();
                return ReadImage(input,cover.Length,null,token);
            }
            if(Format is "CBZ" or "CBR" or "CB7")return Image(0,token);
            if(mobiImages.Count>0&&chapters.Length>0&&chapters[0].Image)return Image(0,token);
            if(Format=="EPUB")
            {
                // Some EPUBs place a single illustrated cover in the spine.
                for(int index=0;index<Math.Min(3,Count);index++)
                    if(Text(index,token).Image)return Image(index,token);
            }
            return null;
        }
    }
    internal VisionFrame PdfImage(int index,CancellationToken token)
    {
        lock(sync)
        {
            if(Format!="PDF" || index<0 || index>=chapters.Length)throw new FormatException(I18n.Diagnostic("Invalid PDF page.", "fa53a78032da"));
            token.ThrowIfCancellationRequested();
            var result=LocalVision.PdfPage(file.Name,index);
            token.ThrowIfCancellationRequested();
            return result;
        }
    }
    private byte[] ManagedImage(string name,long length,CancellationToken token)
    {
        using var source=OpenManaged();
        if(source.IsSolid || source.Type==ArchiveType.SevenZip)
        {
            using var reader=source.ExtractAllEntries();
            while(reader.MoveToNextEntry())
            {
                token.ThrowIfCancellationRequested();
                if(reader.Entry.Key!=name)continue;
                using var input=reader.OpenEntryStream();
                return ReadImage(input,length,reader.Entry.Crc,token);
            }
        }
        else
        {
            var entry=source.Entries.FirstOrDefault(e=>e.Key==name)??throw new IOException(I18n.Diagnostic("The image is missing.", "0109e9b2e731"));
            using var input=entry.OpenEntryStream();
            return ReadImage(input,length,entry.Crc,token);
        }
        throw new IOException(I18n.Diagnostic("The image is missing.", "0109e9b2e731"));
    }
    private static byte[] ReadImage(Stream input,long length,long? crc,CancellationToken token)
    {
        if(length is <=0 or >MaxImage)throw new FormatException(I18n.Diagnostic("The image is too large.", "f5ec9edbc604"));
        var result=new byte[(int)length];
        int offset=0;
        while(offset<result.Length)
        {
            token.ThrowIfCancellationRequested();
            int count=input.Read(result,offset,Math.Min(65536,result.Length-offset));
            if(count==0)throw new IOException(I18n.Diagnostic("Incomplete image page.", "668c83e25316"));
            offset+=count;
        }
        if(input.ReadByte()!=-1)throw new IOException(I18n.Diagnostic("The image side exceeds its specified length.", "60ddccadd57c"));
        if(crc is >=0 and <=uint.MaxValue)
        {
            var checksum=new Crc32Accumulator();checksum.Append(result);
            if(checksum.Value!=(uint)crc.Value)throw new IOException(I18n.Diagnostic("The image page failed its integrity check.", "b275709a7942"));
        }
        return result;
    }
    private string? EpubImage(XElement doc,string parent)
    {
        var images=doc.Descendants().Where(x=>x.Name.LocalName is "img" or "image").Take(2).ToArray();
        if(images.Length!=1)return null;
        string? href=(string?)images[0].Attribute("src")??images[0].Attributes().FirstOrDefault(a=>a.Name.LocalName=="href")?.Value;
        string? entry=href==null?null:Relative(parent,href);
        return entry!=null && entries.ContainsKey(entry) && Path.GetExtension(entry).ToLowerInvariant() is
            (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")?entry:null;
    }
    public void Dispose()
    {
        lock(sync){archive?.Dispose();file.Dispose();}
    }
}
