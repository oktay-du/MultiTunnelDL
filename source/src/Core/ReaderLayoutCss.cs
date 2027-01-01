using System.Globalization;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

// A restricted CSS cascade for local reading. Only layout and typography
// properties used by the native reader are interpreted. URL resolution is
// handled separately and accepts only embedded records/flows.
internal sealed class ReaderLayoutCss
{
    internal sealed record Element(string Tag,string Id,string[] Classes);
    private sealed record Selector(string? Tag,string? Id,string[] Classes)
    {
        internal bool Matches(Element value)=>(Tag==null||Tag==value.Tag)&&(Id==null||Id==value.Id)&&
            Classes.All(name=>value.Classes.Contains(name,StringComparer.Ordinal));
        internal int Specificity=>(Id==null?0:100)+Classes.Length*10+(Tag==null?0:1);
    }
    private sealed record Rule(Selector[] Chain,Dictionary<string,string> Values,int Order,int Specificity);
    internal sealed record Result(ReaderLayoutStyle Style,bool Hidden,string? BackgroundImage,IReadOnlyDictionary<string,string> Values);
    internal sealed record FontFace(string Family,bool Bold,bool Italic,string Source);
    private readonly List<FontFace> fontFaces=[];
    internal IReadOnlyList<FontFace> FontFaces=>fontFaces;
    private readonly List<Rule> rules=[];
    private readonly HashSet<string> imported=new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string,string?> flow;
    private static readonly Regex Comments=new(@"/\*.*?\*/",RegexOptions.Singleline,TimeSpan.FromMilliseconds(250));

    internal ReaderLayoutCss(Func<string,string?> flow)=>this.flow=flow;

    internal void Add(string css,int depth=0)
    {
        if(depth>8||css.Length>1024*1024||rules.Count>=2048)return;
        string text;
        try{text=Comments.Replace(css,"");}
        catch(RegexMatchTimeoutException){return;}
        int position=0;
        while(position<text.Length&&rules.Count<2048)
        {
            while(position<text.Length&&char.IsWhiteSpace(text[position]))position++;
            if(position==text.Length)break;
            int brace=FindOutside(text,position,'{'),semicolon=FindOutside(text,position,';');
            if(semicolon>=0&&(brace<0||semicolon<brace))
            {
                var instruction=text[position..semicolon].Trim();
                if(instruction.StartsWith("@import",StringComparison.OrdinalIgnoreCase))
                {
                    string reference=Url(instruction[7..])??"";
                    if(reference.Length>0&&imported.Add(reference)&&flow(reference) is {} source)Add(source,depth+1);
                }
                position=semicolon+1;continue;
            }
            if(brace<0)break;
            int close=ClosingBrace(text,brace);
            if(close<0)break;
            string selector=text[position..brace].Trim(),body=text[(brace+1)..close];position=close+1;
            if(selector.StartsWith("@media",StringComparison.OrdinalIgnoreCase))
            {
                if(selector.Contains("amzn-kf8",StringComparison.OrdinalIgnoreCase)||
                    selector.Equals("@media screen",StringComparison.OrdinalIgnoreCase)||selector.Equals("@media all",StringComparison.OrdinalIgnoreCase))
                    Add(body,depth+1);
                continue;
            }
            if(selector.Equals("@font-face",StringComparison.OrdinalIgnoreCase))
            {
                AddFontFace(body);continue;
            }
            if(selector.StartsWith('@')||selector.Length>1024)continue;
            var declarations=Declarations(body);
            foreach(string candidate in selector.Split(',').Take(16))
            {
                if(!ParseSelector(candidate,out var chain))continue;
                rules.Add(new(chain,declarations,rules.Count,chain.Sum(item=>item.Specificity)));
            }
        }
    }
    private void AddFontFace(string body)
    {
        if(fontFaces.Count>=64)return;
        var values=Declarations(body);
        if(!values.TryGetValue("font-family",out string? family)||!values.TryGetValue("src",out string? src))return;
        family=family.Trim(' ','\'','"');
        if(family.Length is <1 or >80||!family.All(ch=>char.IsLetterOrDigit(ch)||ch is ' ' or '-' or '_'))return;
        string? reference=Url(src);
        if(reference==null||!reference.StartsWith("kindle:embed:",StringComparison.OrdinalIgnoreCase))return;
        string weight=values.GetValueOrDefault("font-weight","normal");
        bool bold=weight is "bold" or "bolder"||int.TryParse(weight,NumberStyles.None,CultureInfo.InvariantCulture,out int numeric)&&numeric>=600;
        bool italic=values.GetValueOrDefault("font-style","normal") is "italic" or "oblique";
        var face=new FontFace(family,bold,italic,reference);
        if(!fontFaces.Contains(face))fontFaces.Add(face);
    }
    private static bool ParseSelector(string text,out Selector[] result)
    {
        result=[];
        var parts=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length is <1 or >8)return false;
        var chain=new List<Selector>();
        foreach(string part in parts)
        {
            string? tag=null,id=null;var classes=new List<string>();
            int position=0;
            if(part[0]=='*')position++;
            else if(char.IsAsciiLetter(part[0]))
            {
                while(position<part.Length&&(char.IsAsciiLetterOrDigit(part[position])||part[position] is '-' or '_'))position++;
                tag=part[..position].ToLowerInvariant();
            }
            while(position<part.Length)
            {
                char type=part[position++];if(type is not ('.' or '#'))return false;
                int start=position;
                while(position<part.Length&&(char.IsAsciiLetterOrDigit(part[position])||part[position] is '-' or '_'))position++;
                if(start==position)return false;
                if(type=='#'){if(id!=null)return false;id=part[start..position];}
                else classes.Add(part[start..position]);
            }
            if(tag==null&&id==null&&classes.Count==0&&part!="*")return false;
            chain.Add(new(tag,id,classes.ToArray()));
        }
        result=chain.ToArray();return true;
    }
    private static bool Matches(Rule rule,IReadOnlyList<Element> ancestry,Element element)
    {
        if(!rule.Chain[^1].Matches(element))return false;
        int index=ancestry.Count-1;
        for(int i=rule.Chain.Length-2;i>=0;i--)
        {
            while(index>=0&&!rule.Chain[i].Matches(ancestry[index]))index--;
            if(index<0)return false;index--;
        }
        return true;
    }

    internal Result Resolve(Element element,IReadOnlyList<Element> ancestry,ReaderLayoutStyle parent,string inline,
        string direction,double viewportWidth,double viewportHeight)
    {
        var style=parent with{MarginTop=0,MarginBottom=0,Indent=0,Background=null};
        if(element.Tag is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
            style=style with{FontSize=Math.Clamp(parent.FontSize*(1.7-0.1*(element.Tag[1]-'1')),8,96),Bold=true,MarginTop=12,MarginBottom=6};
        if(element.Tag is "b" or "strong" or "th")style=style with{Bold=true};
        if(element.Tag is "i" or "em" or "cite")style=style with{Italic=true};
        if(element.Tag is "u")style=style with{Underline=true};
        if(element.Tag=="center")style=style with{Align="center"};
        if(element.Tag is "pre" or "code")style=style with{Preformatted=element.Tag=="pre",FontFamily="Consolas"};
        if(element.Tag is "p" or "blockquote" or "li")style=style with{MarginBottom=6};
        if(element.Tag is "blockquote")style=style with{Indent=24};
        if(direction is "rtl" or "ltr")style=style with{RightToLeft=direction=="rtl"};
        var declarations=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var rule in rules.Where(rule=>Matches(rule,ancestry,element)).OrderBy(rule=>rule.Specificity).ThenBy(rule=>rule.Order))
            foreach(var value in rule.Values)declarations[value.Key]=value.Value;
        foreach(var value in Declarations(inline))declarations[value.Key]=value.Value;
        string? Get(string key)=>declarations.GetValueOrDefault(key)?.Trim();
        double? Size(string key,double basis)=>Length(Get(key),basis,style.FontSize);
        bool positioned=Get("position") is "absolute" or "fixed" or "relative";
        double? left=Size("left",viewportWidth),top=Size("top",viewportHeight);
        double? width=Size("width",viewportWidth),height=Size("height",viewportHeight);
        if(positioned||left.HasValue||top.HasValue)
            style=style with{Positioned=true,Left=(parent.Positioned?parent.Left??0:0)+(left??0),
                Top=(parent.Positioned?parent.Top??0:0)+(top??0),Width=width??parent.Width,Height=height??parent.Height};
        else if(width.HasValue||height.HasValue)style=style with{Width=width??style.Width,Height=height??style.Height};
        if(Size("font-size",parent.FontSize) is double fontSize)style=style with{FontSize=Math.Clamp(fontSize,6,192)};
        if(Get("font-weight") is {} weight)
            style=style with{Bold=weight.Equals("bold",StringComparison.OrdinalIgnoreCase)||
                weight.Equals("bolder",StringComparison.OrdinalIgnoreCase)||
                int.TryParse(weight,NumberStyles.None,CultureInfo.InvariantCulture,out int numeric)&&numeric>=600};
        if(Get("font-style") is {} fontStyle)style=style with{Italic=fontStyle is "italic" or "oblique"};
        if(Get("text-decoration") is {} decoration)style=style with{Underline=decoration.Contains("underline",StringComparison.OrdinalIgnoreCase)};
        if(Get("font-family") is {} family)
        {
            family=family.Split(',')[0].Trim(' ','\'','"');
            if(family.Length is >0 and <=80&&family.All(ch=>char.IsLetterOrDigit(ch)||ch is ' ' or '-' or '_'))
                style=style with{FontFamily=family};
        }
        if(Get("text-align") is "left" or "right" or "center" or "justify" or "start" or "end")
            style=style with{Align=Get("text-align")!};
        if(Get("direction") is "rtl" or "ltr")style=style with{RightToLeft=Get("direction")=="rtl"};
        if(Get("white-space") is "pre" or "pre-wrap" or "normal")
            style=style with{Preformatted=Get("white-space")!="normal"};
        if(Color(Get("color")) is {} color)style=style with{Color=color};
        if(Color(Get("background-color")??Get("background")) is {} background)style=style with{Background=background};
        if(Size("margin-top",viewportHeight) is double marginTop)style=style with{MarginTop=Math.Clamp(marginTop,0,400)};
        if(Size("margin-bottom",viewportHeight) is double marginBottom)style=style with{MarginBottom=Math.Clamp(marginBottom,0,400)};
        if(Size("text-indent",viewportWidth) is double indent)style=style with{Indent=Math.Clamp(indent,0,400)};
        bool hidden=Get("display")=="none"||Get("visibility") is "hidden" or "collapse";
        string? image=Url(Get("background-image")??Get("background"));
        if(ReaderAffine.Parse(Get("transform")) is {} transform)
            style=style with{Transform=(style.Transform??ReaderAffine.Identity).Compose(transform)};
        style=style with{VectorPaint=ApplyPaint(style.VectorPaint??new(),key=>Get(key)=="currentColor"?style.Color??"black":Get(key),viewportWidth,style.FontSize)};
        return new(style,hidden,image,declarations);
    }

    internal static ReaderVectorPaint ApplyPaint(ReaderVectorPaint previous,Func<string,string?> get,double basis,double font)
    {
        static string? Paint(string? raw)
        {
            if(raw=="none")return "none";
            if(raw?.StartsWith("url(",StringComparison.OrdinalIgnoreCase)==true&&Url(raw) is {Length:>1} reference&&reference.StartsWith('#'))
                return "url("+reference+")";
            return Color(raw);
        }
        static double? Fraction(string? raw)
        {
            if(raw==null)return null;
            bool percent=raw.EndsWith('%');
            return double.TryParse(percent?raw[..^1]:raw,NumberStyles.Float,CultureInfo.InvariantCulture,out double value)&&double.IsFinite(value)
                ?Math.Clamp(percent?value/100:value,0,1):null;
        }
        return previous with
        {
            Fill=Paint(get("fill"))??previous.Fill,Stroke=Paint(get("stroke"))??previous.Stroke,
            StrokeWidth=Math.Clamp(Length(get("stroke-width"),basis,font)??previous.StrokeWidth,0,100),
            Opacity=previous.Opacity*(Fraction(get("opacity"))??1),
            FillOpacity=Fraction(get("fill-opacity"))??previous.FillOpacity,
            StrokeOpacity=Fraction(get("stroke-opacity"))??previous.StrokeOpacity,
            Rule=get("fill-rule") is "evenodd"?"evenodd":get("fill-rule")=="nonzero"?"nonzero":previous.Rule,
            Cap=get("stroke-linecap") is "round" or "square" or "butt"?get("stroke-linecap")!:previous.Cap,
            Join=get("stroke-linejoin") is "round" or "bevel" or "miter"?get("stroke-linejoin")!:previous.Join
        };
    }
    internal static double? Length(string? input,double basis,double font)
    {
        string text=input?.Trim().ToLowerInvariant()??"";
        if(text.Length==0||text.Length>48)return null;
        string suffix="";
        foreach(string unit in new[]{"rem","px","pt","em","%","cm","mm","in"})
            if(text.EndsWith(unit,StringComparison.Ordinal)){suffix=unit;text=text[..^unit.Length];break;}
        if(!double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out double value)||!double.IsFinite(value))return null;
        value*=suffix switch{"pt"=>96d/72,"em"=>font,"rem"=>18,"%"=>basis/100,"cm"=>96/2.54,"mm"=>96/25.4,"in"=>96,_=>1};
        return Math.Abs(value)<=32768?value:null;
    }
    internal static string? Color(string? input)
    {
        string color=input?.Trim().ToLowerInvariant()??"";
        if(color.Length is 4 or 7&&color[0]=='#'&&color.AsSpan(1).ToArray().All(Uri.IsHexDigit))return color;
        return color is "black" or "white" or "gray" or "grey" or "red" or "green" or "blue" or "yellow" or "navy" or "maroon" or
            "silver" or "purple" or "teal" or "olive" or "aqua" or "orange" or "transparent"?color:null;
    }
    internal static string? Url(string? text)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>8192)return null;
        int open=text.IndexOf("url(",StringComparison.OrdinalIgnoreCase);
        if(open<0)
        {
            string literal=text.Trim();
            return literal.Length>=2&&literal[0] is '\'' or '"'&&literal[^1]==literal[0]?literal[1..^1]:null;
        }
        int close=text.IndexOf(')',open+4);
        if(close<0)return null;
        string value=text[(open+4)..close].Trim().Trim('\'','"');
        return value.Length is >0 and <=512?value:null;
    }
    internal static Dictionary<string,string> Declarations(string text)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int position=0;
        while(position<text.Length&&result.Count<80)
        {
            int end=FindOutside(text,position,';');if(end<0)end=text.Length;
            string field=text[position..end];position=end+1;
            int colon=FindOutside(field,0,':');if(colon<=0)continue;
            string key=field[..colon].Trim().ToLowerInvariant();
            string value=field[(colon+1)..].Trim();
            if(value.EndsWith("!important",StringComparison.OrdinalIgnoreCase))value=value[..^10].Trim();
            if(key.Length is >0 and <=64&&key.All(c=>char.IsAsciiLetter(c)||c=='-')&&value.Length<=8192)
                result[key]=value;
        }
        return result;
    }
    private static int FindOutside(string text,int start,char needle)
    {
        char quote='\0';int parentheses=0;
        for(int i=start;i<text.Length;i++)
        {
            char c=text[i];
            if(quote!='\0')
            {
                if(c=='\\'&&i+1<text.Length)i++;
                else if(c==quote)quote='\0';
                continue;
            }
            if(c is '\'' or '"'){quote=c;continue;}
            if(c=='(')parentheses++;
            else if(c==')'&&parentheses>0)parentheses--;
            else if(parentheses==0&&c==needle)return i;
        }
        return -1;
    }
    private static int ClosingBrace(string text,int open)
    {
        int depth=1;char quote='\0';
        for(int i=open+1;i<text.Length;i++)
        {
            char c=text[i];
            if(quote!='\0'){if(c=='\\'&&i+1<text.Length)i++;else if(c==quote)quote='\0';continue;}
            if(c is '\'' or '"'){quote=c;continue;}
            if(c=='{')depth++;else if(c=='}'&&--depth==0)return i;
        }
        return -1;
    }
}
