using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private static void AppendTextPages(List<Chapter> pages,string text,string heading,CancellationToken token)
    {
        int part=0;
        for(int offset=0;offset<text.Length;)
        {
            token.ThrowIfCancellationRequested();
            if(pages.Count>=MaxPages)throw new FormatException(I18n.Diagnostic("The document contains too many paragraphs of text.", "01e36955c2ed"));
            int count=Math.Min(16000,text.Length-offset);
            if(offset+count<text.Length)
            {
                int end=text.LastIndexOf('\n',offset+count-1,count);
                if(end>=offset+count/2)count=end-offset+1;
                else if(char.IsHighSurrogate(text[offset+count-1]))count--;
            }
            string title=heading.Length==0?"Section 1 "+(pages.Count+1):heading+(part==0?"":" · "+(part+1));
            pages.Add(new(title,null,text.Substring(offset,count),false));
            part++;offset+=count;
        }
    }
    private string ReadLocalText(CancellationToken token)
    {
        if(file.Length>MaxXml)throw new FormatException(I18n.Diagnostic("The text document is too large for the integrated reader.", "2aac251fda7c"));
        string Read(Encoding encoding)
        {
            file.Position=0;
            using var reader=new StreamReader(file,encoding,true,8192,leaveOpen:true);
            var result=new StringBuilder();
            char[] buffer=new char[8192];
            int count;
            while((count=reader.Read(buffer,0,buffer.Length))>0)
            {
                token.ThrowIfCancellationRequested();
                if(result.Length+count>MaxXml)throw new FormatException(I18n.Diagnostic("The text document is too large.", "0d180d4a6684"));
                result.Append(buffer,0,count);
            }
            return result.ToString();
        }
        try{return Read(new UTF8Encoding(false,true));}
        catch(DecoderFallbackException){return Read(Encoding.Latin1);}
    }

    private sealed class TextSections(CancellationToken token)
    {
        private readonly List<Chapter> pages=[];
        private readonly StringBuilder section=new();
        private string heading="";
        private int total;
        internal void Add(string value,bool isHeading=false)
        {
            token.ThrowIfCancellationRequested();
            value=value.Trim();
            if(value.Length==0)return;
            if(isHeading)
            {
                Flush();
                heading=TvLibrary.Title(value,180);
            }
            total=checked(total+value.Length+1);
            if(total>MaxXml)throw new FormatException(I18n.Diagnostic("The extracted document text is too extensive.", "4c89e8e1cb9f"));
            section.AppendLine(value);
        }
        private void Flush()
        {
            if(section.Length==0)return;
            AppendTextPages(pages,section.ToString().Trim(),heading,token);
            section.Clear();
        }
        internal Chapter[] Finish(){Flush();return pages.ToArray();}
    }

    private string OfficeMainPart(string conventionalPart)
    {
        if(entries.ContainsKey("_rels/.rels"))
        {
            var relationships=ReadXml("_rels/.rels",MaxXml);
            var candidates=relationships.Elements().Where(e=>e.Name.LocalName=="Relationship"&&
                ((string?)e.Attribute("Type")) is
                ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" or
                 "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument")).ToArray();
            if(candidates.Length!=1||(string?)candidates[0].Attribute("TargetMode")=="External")
                throw new FormatException(I18n.Diagnostic("No clear local main document relationship found.", "f4b36a06a052"));
            var target=(string?)candidates[0].Attribute("Target");
            if(target==null||target.StartsWith("//")||target.Contains('#')||target.Contains('?'))
                throw new FormatException(I18n.Diagnostic("Invalid main document address.", "2729dd427b31"));
            string path=Uri.UnescapeDataString(target.TrimStart('/'));
            if(!SafeEntry(path)||!entries.ContainsKey(path))throw new FormatException(I18n.Diagnostic("Main document missing.", "4e8ec25bdb49"));
            return path;
        }
        if(entries.ContainsKey(conventionalPart))return conventionalPart;
        throw new FormatException(I18n.Diagnostic("The Office package does not have a readable main document.", "1d88fc31d070"));
    }

    private Chapter[] WordDocument(CancellationToken token)
    {
        string part=OfficeMainPart("word/document.xml");
        var xml=ReadXml(part,MaxXml);
        XNamespace w=xml.Name.Namespace;
        if(xml.Name.LocalName!="document"||w.NamespaceName is not
            ("http://schemas.openxmlformats.org/wordprocessingml/2006/main" or "http://purl.oclc.org/ooxml/wordprocessingml/main"))
            throw new FormatException(I18n.Diagnostic("Invalid WordprocessingML document.", "cd8d402fc054"));
        var body=xml.Element(w+"body")??throw new FormatException(I18n.Diagnostic("Document content is missing.", "96b4ec584106"));
        var styleIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string styles=part.Contains('/')?part[..(part.LastIndexOf('/')+1)]+"styles.xml":"styles.xml";
        if(entries.ContainsKey(styles))
        {
            var definitions=ReadXml(styles,MaxXml);
            foreach(var style in definitions.Elements(w+"style"))
            {
                string? id=(string?)style.Attribute(w+"styleId");
                string? name=(string?)style.Element(w+"name")?.Attribute(w+"val");
                if(id!=null&&(HeadingStyle(id)||HeadingStyle(name)||style.Element(w+"pPr")?.Element(w+"outlineLvl")!=null))
                    styleIds.Add(id);
            }
        }
        if(entries.ContainsKey("docProps/core.xml"))Metadata=OfficeMetadata(ReadXml("docProps/core.xml",MaxXml));
        var sections=new TextSections(token);
        foreach(var paragraph in body.Descendants(w+"p"))
        {
            token.ThrowIfCancellationRequested();
            if(paragraph.Ancestors().Any(a=>a.Name==w+"p"||a.Name==w+"del"||a.Name==w+"moveFrom"))continue;
            var text=new StringBuilder();
            foreach(var node in paragraph.Descendants())
            {
                if(node.Ancestors().TakeWhile(a=>a!=paragraph).Any(a=>a.Name==w+"del"||a.Name==w+"moveFrom"||
                    a.Name==w+"p"||a.Name==w+"rPr"||a.Name==w+"pPr"))continue;
                if(node.Name==w+"t")text.Append(node.Value);
                else if(node.Name==w+"tab")text.Append('\t');
                else if(node.Name==w+"br"||node.Name==w+"cr")text.AppendLine();
                if(text.Length>MaxXml)throw new FormatException(I18n.Diagnostic("A word paragraph is too extensive.", "460be9b35c40"));
            }
            var properties=paragraph.Element(w+"pPr");
            string? style=(string?)properties?.Element(w+"pStyle")?.Attribute(w+"val");
            bool heading=properties?.Element(w+"outlineLvl")!=null||HeadingStyle(style)||style!=null&&styleIds.Contains(style);
            sections.Add(text.ToString(),heading);
        }
        return sections.Finish();
    }
    private static bool HeadingStyle(string? name)=>name!=null&&
        (name.StartsWith("Heading",StringComparison.OrdinalIgnoreCase)||name.StartsWith("Title",StringComparison.OrdinalIgnoreCase)||
         name.StartsWith("Titre",StringComparison.OrdinalIgnoreCase)||name.Equals("Title",StringComparison.OrdinalIgnoreCase));
    private static DocumentMetadata OfficeMetadata(XElement root)
    {
        string Get(string key,int limit=180)=>TvLibrary.Title(root.Descendants().FirstOrDefault(x=>x.Name.LocalName==key)?.Value,limit);
        return new(Get("title"),Get("creator") is {Length:>0} creator?creator:Get("initial-creator"),
            Get("description",1800),Get("language",30),Get("publisher"),Get("subject"),
            Get("created",64) is {Length:>0} date?date:Get("creation-date",64),Identifier:Get("identifier",128));
    }
    private XElement OdfBody(string part)
    {
        XNamespace office="urn:oasis:names:tc:opendocument:xmlns:office:1.0";
        XNamespace manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";
        if(entries.ContainsKey("META-INF/manifest.xml"))
        {
            var package=ReadXml("META-INF/manifest.xml",MaxXml);
            if(package.Descendants(manifest+"file-entry").Any(entry=>(string?)entry.Attribute(manifest+"full-path")=="content.xml"&&
                entry.Element(manifest+"encryption-data")!=null))
                throw new ArchivePasswordException(I18n.Diagnostic("The OpenDocument document is encrypted.", "a8fbbdf02b03"));
        }
        var xml=ReadXml("content.xml",MaxXml);
        var body=xml.Element(office+"body")?.Element(office+part)??throw new FormatException(I18n.Diagnostic("No corresponding OpenDocument content.", "e3bdcc1eeb34"));
        if(entries.ContainsKey("meta.xml"))Metadata=OfficeMetadata(ReadXml("meta.xml",MaxXml));
        return body;
    }
    private Chapter[] OpenDocument(CancellationToken token)
    {
        XNamespace t="urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        var body=OdfBody("text");
        var sections=new TextSections(token);
        foreach(var paragraph in body.Descendants().Where(e=>e.Name==t+"p"||e.Name==t+"h"))
        {
            token.ThrowIfCancellationRequested();
            if(paragraph.Ancestors().Any(a=>a.Name==t+"p"||a.Name==t+"h"||
                a.Name.LocalName is "annotation" or "tracked-changes" or "deletion" or "hidden-text"))continue;
            sections.Add(OdfParagraph(paragraph),paragraph.Name==t+"h");
        }
        return sections.Finish();
    }
    private static string OdfParagraph(XElement paragraph)
    {
        XNamespace t="urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        var text=new StringBuilder();
        void Add(XNode node,int depth)
        {
            if(depth>64||text.Length>MaxXml)throw new FormatException(I18n.Diagnostic("An OpenDocument paragraph is too complex.", "1a7093df48db"));
            if(node is XText value){text.Append(value.Value);return;}
            if(node is not XElement element)return;
            if(element.Name.LocalName is "annotation" or "tracked-changes" or "deletion" or "binary-data" or "hidden-text" or "script")return;
            if(element.Name==t+"s")
            {
                int repeat=int.TryParse((string?)element.Attribute(t+"c"),out int count)?Math.Clamp(count,1,256):1;
                text.Append(' ',repeat);return;
            }
            if(element.Name==t+"tab"){text.Append('\t');return;}
            if(element.Name==t+"line-break"){text.AppendLine();return;}
            foreach(var child in element.Nodes())Add(child,depth+1);
        }
        Add(paragraph,0);return text.ToString();
    }
}
