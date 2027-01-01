using System.Globalization;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed class TtmlResources
{
    private static readonly XNamespace Tt="http://www.w3.org/ns/ttml",Style="http://www.w3.org/ns/ttml#styling";
    private readonly Dictionary<string,XElement> ids=new(StringComparer.Ordinal);
    private readonly IReadOnlyList<byte[]> resources;
    private readonly Dictionary<(string? Source,XElement? Inline),(string Png,string Fingerprint,int Width,int Height)> imageCache=new();
    private readonly int width,height;
    internal TtmlResources(XElement root,IReadOnlyList<byte[]>? resources)
    {
        this.resources=resources??[];
        foreach(var element in root.DescendantsAndSelf())
            if((string?)element.Attribute(XNamespace.Xml+"id") is {Length:>0} id)
            {
                if(id.Length>128||!ids.TryAdd(id,element))throw new FormatException(I18n.Diagnostic("Duplicate TTML resource identifier.", "84093f5a725f"));
            }
        var extent=Pair((string?)root.Attribute(Style+"extent"),1920,1080);
        width=extent is {} dimensions?(int)Math.Round(dimensions.X):1920;height=extent is {} size?(int)Math.Round(size.Y):1080;
        if(width is <1 or >4096||height is <1 or >4096||(long)width*height>8388608)throw new FormatException(I18n.Diagnostic("Invalid TTML screen.", "2df19542fee5"));
    }
    private static string? Direct(XElement element,string key)=>(string?)element.Attribute(Style+key);
    private string? StyleValue(XElement element,string key,HashSet<string>? visited=null,int depth=0)
    {
        if(depth>16)throw new FormatException(I18n.Diagnostic("TTML style reference is too deep.", "51a941b72de9"));
        if(Direct(element,key) is {} local)return local;
        string? result=null;
        foreach(string id in ((string?)element.Attribute("style")??"").Split(' ',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!ids.TryGetValue(id,out var style)||style.Name!=Tt+"style")continue;
            visited??=new(StringComparer.Ordinal);
            if(!visited.Add(id))throw new FormatException(I18n.Diagnostic("Cyclical TTML style reference.", "d0d926036b63"));
            string? inherited=StyleValue(style,key,visited,depth+1);
            visited.Remove(id);if(inherited!=null)result=inherited;
        }
        return result;
    }
    private XElement? Region(XElement element)
    {
        string? id=element.AncestorsAndSelf().Select(node=>(string?)node.Attribute("region")).FirstOrDefault(value=>!string.IsNullOrEmpty(value));
        return id!=null&&ids.TryGetValue(id,out var region)&&region.Name==Tt+"region"?region:null;
    }
    internal string? Value(XElement element,string key,bool inherit=true)
    {
        foreach(var ancestor in inherit?element.AncestorsAndSelf():new[]{element})
            if(StyleValue(ancestor,key) is {} value)return value;
        return Region(element) is {} region?StyleValue(region,key):null;
    }
    internal bool Hidden(XElement element)=>Value(element,"display")=="none"||Value(element,"visibility")=="hidden";
    private static (double X,double Y)? Pair(string? value,int width,int height)
    {
        if(string.IsNullOrWhiteSpace(value)||value=="auto")return null;
        string[] fields=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length!=2)throw new FormatException(I18n.Diagnostic("Invalid TTML region.", "7d0ede22e86b"));
        static double Number(string raw,int dimension)
        {
            bool percent=raw.EndsWith('%'),pixel=raw.EndsWith("px",StringComparison.Ordinal);
            if(!percent&&!pixel||!double.TryParse(raw[..(raw.Length-(percent?1:2))],NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out double value)||
                !double.IsFinite(value))throw new FormatException(I18n.Diagnostic("TTML region requires percentage or pixel values.", "6e19541b7503"));
            return percent?value*dimension/100:value;
        }
        return (Number(fields[0],width),Number(fields[1],height));
    }
    internal CaptionTextStyle TextLayout(XElement element)
    {
        var region=Region(element);
        var extent=Pair(region==null?null:StyleValue(region,"extent"),width,height)??(width*0.9,height*0.9);
        var origin=Pair(region==null?null:StyleValue(region,"origin"),width,height)??(width*0.05,height*0.05);
        double x=Math.Clamp(origin.X/width*100,0,99),y=Math.Clamp(origin.Y/height*100,0,99);
        double w=Math.Clamp(extent.X/width*100,1,100-x),h=Math.Clamp(extent.Y/height*100,1,100-y);
        string? rawFont=Value(element,"fontSize")?.Split(' ',StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        double font=FontSize(rawFont,4.5);
        string family=(Value(element,"fontFamily")??"default").Split(',')[0].Trim().Trim('"','\'');
        family=family switch{"default" or "proportionalSansSerif" or "sansSerif"=>"Segoe UI","monospace" or "monospaceSansSerif"=>"Consolas",
            "monospaceSerif"=>"Courier New","proportionalSerif" or "serif"=>"Georgia",_=>family};
        if(family.Length is 0 or >80)family="Segoe UI";
        string alignment=Value(element,"textAlign") switch{"left"=>"left","right"=>"right","start"=>"start","end"=>"end",_=>"center"};
        string vertical=Value(element,"displayAlign") switch{"before"=>"before","center"=>"center",_=>"after"};
        string decoration=Value(element,"textDecoration")??"";
        uint foreground=CaptionTextStyle.ParseColor(Value(element,"color"))??0xffffffff;
        uint background=CaptionTextStyle.ParseColor(Value(element,"backgroundColor"))??0;
        double outline=0;uint outlineColor=0xff000000;
        if(Value(element,"textOutline") is {Length:>0} textOutline&&textOutline!="none")
        {
            string[] parts=textOutline.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length>0&&CaptionTextStyle.ParseColor(parts[0]) is uint color){outlineColor=color;parts=parts.Skip(1).ToArray();}
            if(parts.Length>0)outline=Math.Clamp(FontSize(parts[0],0.2),0,3);
        }
        return new(x,y,w,h,font,family,alignment,vertical,
            Value(element,"fontWeight")=="bold",Value(element,"fontStyle") is "italic" or "oblique",
            decoration.Split(' ').Contains("underline"),Value(element,"direction")=="rtl",
            foreground,background,outlineColor,outline);
    }
    private double FontSize(string? value,double fallback)
    {
        if(string.IsNullOrEmpty(value))return fallback;
        string unit=value.EndsWith("px",StringComparison.Ordinal)?"px":value.EndsWith("c",StringComparison.Ordinal)?"c":
            value.EndsWith("%",StringComparison.Ordinal)?"%":value.EndsWith("em",StringComparison.Ordinal)?"em":"";
        if(unit==""||!double.TryParse(value[..^unit.Length],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double number)||
            !double.IsFinite(number)||number<0)return fallback;
        double percent=unit switch{"px"=>number/height*100,"c"=>number/15*100,"%"=>number/100*fallback,"em"=>number*fallback,_=>fallback};
        return Math.Clamp(percent,0,40);
    }
    private static string? Source(XElement element)
    {
        string? background=element.Attributes().FirstOrDefault(attribute=>attribute.Name.LocalName=="backgroundImage"&&
            attribute.Name.NamespaceName.StartsWith("http://www.smpte-ra.org/schemas/2052-1/",StringComparison.Ordinal))?.Value;
        if(background!=null&&background!="none")return background;
        if(element.Name!=Tt+"image")return null;
        return (string?)element.Attribute("src")??(string?)element.Elements(Tt+"source").FirstOrDefault()?.Attribute("src");
    }
    internal CaptionBitmap? Image(XElement element)
    {
        string? source=Source(element);
        if(source==null&&element.Name!=Tt+"image")return null;
        var key=(source,source==null?element:null);
        if(!imageCache.TryGetValue(key,out var cached))
        {
            byte[] png=source==null?Embedded(element):Resolve(source,0);
            var dimensions=CaptionPng.Dimensions(png);
            cached=(Convert.ToBase64String(png),Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(png)),dimensions.Width,dimensions.Height);imageCache.Add(key,cached);
        }
        var region=Region(element);
        var extent=Pair(StyleValue(element,"extent")??(region==null?null:StyleValue(region,"extent")),width,height);
        var origin=Pair(StyleValue(element,"origin")??(region==null?null:StyleValue(region,"origin")),width,height);
        int w=(int)Math.Round(extent?.X??cached.Width),h=(int)Math.Round(extent?.Y??cached.Height);
        int x=(int)Math.Round(origin?.X??(width-w)/2d),y=(int)Math.Round(origin?.Y??height-h);
        if(w<=0||h<=0||x<0||y<0||x>width-w||y>height-h)throw new FormatException(I18n.Diagnostic("TTML image is outside the image area.", "c2c1ea16b3eb"));
        return new(cached.Png,cached.Fingerprint,width,height,x,y,w,h,Value(element,"forcedDisplay")=="true");
    }
    internal string Alternative(XElement element)
    {
        var value=element.Descendants().FirstOrDefault(node=>(node.Name.LocalName is "altText" or "desc")&&
            node.Ancestors().Any(ancestor=>ancestor.Name.LocalName=="metadata"))?.Value;
        return TvLibrary.Title(value,8192);
    }
    private byte[] Resolve(string source,int depth)
    {
        if(depth>8||source.Length>6*1024*1024)throw new FormatException(I18n.Diagnostic("Invalid TTML image reference.", "8fcc54c5bbe1"));
        const string data="data:image/png;base64,",subsample="urn:mpeg:14496-30:subs:";
        if(source.StartsWith(data,StringComparison.OrdinalIgnoreCase))return Base64(source[data.Length..]);
        if(source.StartsWith(subsample,StringComparison.Ordinal))
        {
            if(!int.TryParse(source[subsample.Length..],NumberStyles.None,CultureInfo.InvariantCulture,out int index)||index<1||index>resources.Count)
                throw new FormatException(I18n.Diagnostic("The TTML image resource is missing in the media fragment.", "5911153126ab"));
            return resources[index-1];
        }
        if(source.StartsWith('#')&&ids.TryGetValue(source[1..],out var resource)&&resource.Name.LocalName=="image")
        {
            string? reference=Source(resource);
            return reference==null?Embedded(resource):Resolve(reference,depth+1);
        }
        throw new FormatException(I18n.Diagnostic("The TTML image resource is not in the received subtitle package.", "75e26c9bca5c"));
    }
    private static byte[] Embedded(XElement resource)
    {
        var data=resource.DescendantsAndSelf().FirstOrDefault(element=>element.Name==Tt+"data");
        string? type=(string?)data?.Attribute("type")??resource.Attributes().FirstOrDefault(attribute=>attribute.Name.LocalName.Equals("imageType",StringComparison.OrdinalIgnoreCase))?.Value;
        if(type!=null&&type.ToLowerInvariant() is not ("png" or "image/png"))throw new FormatException(I18n.Diagnostic("TTML image format is not supported.", "f482dcfff5b6"));
        string? encoding=(string?)data?.Attribute("encoding")??(string?)resource.Attribute("encoding");
        if(encoding!=null&&!encoding.Equals("base64",StringComparison.OrdinalIgnoreCase))throw new FormatException("TTML image encoding is not supported.");
        return Base64(data?.Value??resource.Value);
    }
    private static byte[] Base64(string value)
    {
        if(value.Length>6*1024*1024)throw new FormatException(I18n.Diagnostic("TTML image is too big.", "85a24123ce21"));
        byte[] bytes=Convert.FromBase64String(value);
        if(bytes.Length>4*1024*1024)throw new FormatException(I18n.Diagnostic("TTML image is too big.", "85a24123ce21"));
        return bytes;
    }
}
