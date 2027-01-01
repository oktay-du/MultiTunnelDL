using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record WebDavEntry(string Path,string Name,bool Directory,long? Bytes,DateTimeOffset? Modified,string? ETag,string? ContentType);
internal sealed record WebDavLocalEntry(string Name,string? File,bool Directory,long Bytes,long Modified,string? Sample,string ETag)
{
    internal WebDavEntry View=>new(WebDavProtocol.Href(Name,Directory),Name.Length==0?"/":Name.Split('/')[^1],Directory,
        Directory?null:Bytes,Modified<=0?null:new DateTimeOffset(Modified,TimeSpan.Zero),ETag,
        Directory?null:LocalSendProtocol.FileType(Name));
}

internal static class WebDavProtocol
{
    internal static readonly XNamespace Dav="DAV:";
    internal const int MaximumXml=4*1024*1024;
    internal static string PathName(string raw)
    {
        if(raw.Length is <1 or >4096 || raw[0]!='/' || raw.StartsWith("//",StringComparison.Ordinal) ||
            raw.Contains('?') || raw.Contains('#') || raw.Contains('\\'))throw new FormatException("Invalid WebDAV resource path.");
        var parts=raw.TrimEnd('/').Split('/').Skip(1).ToArray();
        if(parts.Length==0)return "";
        if(parts.Length>16 || parts.Any(part=>part.Length==0))throw new FormatException(I18n.Diagnostic("Invalid WebDAV folder depth.", "38936a6e2893"));
        var names=new List<string>();
        foreach(string part in parts)
        {
            for(int i=0;i<part.Length;i++)
                if(part[i]=='%' && (i+2>=part.Length || !char.IsAsciiHexDigit(part[i+1]) || !char.IsAsciiHexDigit(part[i+2])))
                    throw new FormatException(I18n.Diagnostic("Invalid WebDAV URL code.", "9a0f2e0fa92e"));
                else if(part[i]=='%')i+=2;
            string name=Uri.UnescapeDataString(part);names.Add(LocalSendProtocol.FileName(name));
        }
        return LocalSendProtocol.RelativeName(string.Join("/",names));
    }
    internal static string Href(string name,bool directory=false)
        =>name.Length==0?"/":"/"+string.Join("/",name.Split('/').Select(Uri.EscapeDataString))+(directory?"/":"");
    internal static string Parent(string name)
    {int index=name.LastIndexOf('/');return index<0?"":name[..index];}
    internal static XDocument Xml(byte[] bytes)
    {
        if(bytes.Length>MaximumXml)throw new IOException(I18n.Diagnostic("WebDAV-XML is too big.", "74e947718337"));
        using var input=new MemoryStream(bytes,false);
        using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
            MaxCharactersInDocument=MaximumXml,MaxCharactersFromEntities=0});
        return XDocument.Load(reader,LoadOptions.None);
    }
    internal static byte[] Encode(XElement root)=>Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    internal static byte[] Propfind(byte[] request,IEnumerable<WebDavLocalEntry> entries,Func<WebDavLocalEntry,IEnumerable<XElement>>? extra=null)
    {
        bool names=false;XName[]? requested=null;
        if(request.Length>0)
        {
            var root=Xml(request).Root;
            if(root?.Name!=Dav+"propfind")throw new FormatException(I18n.Diagnostic("WebDAV-PROPFIND expects DAV:propfind.", "d71d6166e6e5"));
            var children=root.Elements().ToArray();
            var mode=children.Where(child=>child.Name==Dav+"prop" || child.Name==Dav+"allprop" || child.Name==Dav+"propname").ToArray();
            if(mode.Length!=1)throw new FormatException(I18n.Diagnostic("Invalid WebDAV property selection.", "0f1faab069d2"));
            names=mode[0].Name==Dav+"propname";
            if(mode[0].Name==Dav+"prop")
            {
                if(mode[0].Elements().Any(element=>element.HasElements || !string.IsNullOrWhiteSpace(element.Value)))
                    throw new FormatException(I18n.Diagnostic("WebDAV property names are invalid.", "182af20918db"));
                requested=mode[0].Elements().Select(item=>item.Name).Distinct().Take(129).ToArray();
                if(requested.Length>128)throw new FormatException(I18n.Diagnostic("Too many WebDAV properties.", "09826b85fb3e"));
            }
        }
        var result=new XElement(Dav+"multistatus",new XAttribute(XNamespace.Xmlns+"D",Dav.NamespaceName));
        foreach(var entry in entries)
        {
            var view=entry.View;
            var properties=new Dictionary<XName,XElement>
            {
                [Dav+"displayname"]=new(Dav+"displayname",view.Name),
                [Dav+"resourcetype"]=new(Dav+"resourcetype",entry.Directory?new XElement(Dav+"collection"):null),
                [Dav+"getetag"]=new(Dav+"getetag",entry.ETag),
                [Dav+"supportedlock"]=new(Dav+"supportedlock"),
                [Dav+"lockdiscovery"]=new(Dav+"lockdiscovery")
            };
            if(view.Modified.HasValue)properties[Dav+"getlastmodified"]=new(Dav+"getlastmodified",view.Modified.Value.UtcDateTime.ToString("R",CultureInfo.InvariantCulture));
            if(!entry.Directory)
            {
                properties[Dav+"getcontentlength"]=new(Dav+"getcontentlength",entry.Bytes.ToString(CultureInfo.InvariantCulture));
                properties[Dav+"getcontenttype"]=new(Dav+"getcontenttype",view.ContentType);
            }
            if(extra!=null)foreach(var property in extra(entry))properties[property.Name]=property;
            var selection=requested??properties.Keys.ToArray();
            var response=new XElement(Dav+"response",new XElement(Dav+"href",view.Path));
            var found=selection.Where(properties.ContainsKey).Select(key=>names?new XElement(key):properties[key]).ToArray();
            var missing=selection.Where(key=>!properties.ContainsKey(key)).Select(key=>new XElement(key)).ToArray();
            if(found.Length>0)response.Add(new XElement(Dav+"propstat",new XElement(Dav+"prop",found),new XElement(Dav+"status","HTTP/1.1 200 OK")));
            if(missing.Length>0)response.Add(new XElement(Dav+"propstat",new XElement(Dav+"prop",missing),new XElement(Dav+"status","HTTP/1.1 404 Not Found")));
            result.Add(response);
        }
        byte[] bytes=Encode(result);if(bytes.Length>MaximumXml)throw new IOException(I18n.Diagnostic("WebDAV property list is too large.", "46cdf4733610"));return bytes;
    }
    internal static bool ReadRange(string header,long size,out long from,out long to)
    {
        from=0;to=size-1;
        if(size==0 || !header.StartsWith("bytes=",StringComparison.OrdinalIgnoreCase) || header.Contains(','))return false;
        var limits=header[6..].Split('-',2);
        if(limits.Length!=2)return false;
        if(limits[0].Length==0)
        {
            if(!long.TryParse(limits[1],NumberStyles.None,CultureInfo.InvariantCulture,out long suffix) || suffix<=0)return false;
            from=Math.Max(0,size-suffix);return true;
        }
        if(!long.TryParse(limits[0],NumberStyles.None,CultureInfo.InvariantCulture,out from) || from<0 || from>=size)return false;
        if(limits[1].Length==0)return true;
        if(!long.TryParse(limits[1],NumberStyles.None,CultureInfo.InvariantCulture,out to) || to<from)return false;
        to=Math.Min(to,size-1);return true;
    }
    internal static string Reason(int code)=>code switch
    {
        100=>"Continue",200=>"OK",201=>"Created",204=>"No Content",206=>"Partial Content",207=>"Multi-Status",
        304=>"Not Modified",400=>"Bad Request",401=>"Unauthorized",403=>"Forbidden",404=>"Not Found",
        405=>"Method Not Allowed",409=>"Conflict",411=>"Length Required",412=>"Precondition Failed",413=>"Content Too Large",
        415=>"Unsupported Media Type",416=>"Range Not Satisfiable",423=>"Locked",424=>"Failed Dependency",429=>"Too Many Requests",
        500=>"Internal Server Error",507=>"Insufficient Storage",_=>"Error"
    };
}
