using System.Globalization;
using System.Net;
using System.Text;


namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private sealed class Kf8Node(string tag,string attributes,Dictionary<string,Kf8Node> scope)
    {
        internal string Tag{get;}=tag;
        internal Dictionary<string,Kf8Node> Scope{get;}=scope;
        internal readonly List<object> Children=[];
        internal string Attr(string name,int limit=4096)=>TitleAttribute(attributes,name,limit);
    }
    private sealed class Kf8LayoutBuilder(Func<string,string?> flow,Func<string,string,string,ReaderLayoutResource?> resource,
        CancellationToken token)
    {
        private readonly ReaderLayoutCss css=new(flow);
        private readonly List<ReaderLayoutBlock> blocks=[];
        private readonly List<ReaderTextRun> runs=[];
        private readonly List<ReaderLayoutCss.Element> ancestry=[];
        private ReaderLayoutStyle blockStyle=new();
        private double width=960,height=1280;
        private bool fixedLayout;
        private int nodes,flowDepth,totalText,visitedNodes;
        private readonly HashSet<Kf8Node> activeUses=[];
        private static readonly HashSet<string> EmptyTags=new(StringComparer.Ordinal)
        {"area","base","br","col","embed","hr","img","input","link","meta","param","source","track","wbr","mbp:pagebreak","image",
            "rect","circle","ellipse","line","polyline","polygon","path","use"};
        private static readonly HashSet<string> BlockTags=new(StringComparer.Ordinal)
        {"p","div","section","article","main","aside","blockquote","li","ul","ol","tr","table","dl","dt","dd","pre","h1","h2","h3",
            "h4","h5","h6","header","footer","figure","figcaption","address","text","tspan"};

        internal ReaderLayoutPage[] Build(string html,double? originalWidth=null,double? originalHeight=null)
        {
            if(originalWidth is >=32 and <=16384&&originalHeight is >=32 and <=16384)
            {width=originalWidth.Value;height=originalHeight.Value;fixedLayout=true;}
            var root=ReadNodes(html,true);
            Walk(root,new(),false);
            Flush();
            if(blocks.Count==0)return [];
            if(fixedLayout)
            {
                var positioned=blocks.Where(block=>block.Kind!="pagebreak").ToArray();
                return positioned.Length==0?[]:[new(true,width,height,positioned,FontsFor(positioned))];
            }
            var pages=new List<ReaderLayoutPage>();var current=new List<ReaderLayoutBlock>();int characters=0;
            foreach(var block in blocks)
            {
                int count=block.Runs.Sum(run=>run.Text.Length);
                if(block.Kind=="pagebreak"||current.Count>=100||characters+count>48_000&&current.Count>0)
                {
                    if(current.Count>0)pages.Add(new(false,width,height,current.ToArray(),FontsFor(current)));
                    current.Clear();characters=0;
                    if(block.Kind=="pagebreak")continue;
                }
                current.Add(block);characters+=count;
            }
            if(current.Count>0)pages.Add(new(false,width,height,current.ToArray(),FontsFor(current)));
            return pages.ToArray();
        }
        private ReaderLayoutFont[] FontsFor(IEnumerable<ReaderLayoutBlock> pageBlocks)
        {
            var families=pageBlocks.SelectMany(block=>block.Runs.Select(run=>run.Style.FontFamily).Append(block.Style.FontFamily))
                .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result=new List<ReaderLayoutFont>();
            long bytes=0;
            foreach(var face in css.FontFaces.Where(face=>families.Contains(face.Family)).Take(32))
            {
                if(resource(face.Source,"font",face.Family) is not {} found||bytes+found.Bytes>32*1024*1024)continue;
                var item=new ReaderLayoutFont(face.Family,face.Bold,face.Italic,found);
                if(result.Contains(item))continue;
                result.Add(item);bytes+=found.Bytes;
            }
            return result.ToArray();
        }
        private Kf8Node ReadNodes(string html,bool viewport)
        {
            var scope=new Dictionary<string,Kf8Node>(StringComparer.Ordinal);var root=new Kf8Node("root","",scope);var stack=new List<Kf8Node>{root};
            int position=0;
            while(position<html.Length)
            {
                token.ThrowIfCancellationRequested();
                int open=html.IndexOf('<',position);
                if(open<0){AddText(html[position..]);break;}
                if(open>position)AddText(html[position..open]);
                if(html.AsSpan(open).StartsWith("<!--",StringComparison.Ordinal))
                {
                    int end=html.IndexOf("-->",open+4,StringComparison.Ordinal);
                    if(end<0)break;position=end+3;continue;
                }
                if(!HtmlTag(html,open,out int close,out string tag,out bool closing,out string attributes))
                {AddText("<");position=open+1;continue;}
                position=close+1;
                if(closing)
                {
                    int match=stack.FindLastIndex(item=>item.Tag==tag);
                    if(match>0)stack.RemoveRange(match,stack.Count-match);
                    continue;
                }
                var node=new Kf8Node(tag,attributes,scope);
                if(tag is "script" or "iframe" or "object" or "template" or "noscript" or "form" or "title" or "style")
                {
                    if(attributes.TrimEnd().EndsWith('/'))continue;
                    int end=FindClosingTag(html,position,tag,token);
                    if(end<0)break;
                    if(tag=="style"&&end-position<=1024*1024)css.Add(html[position..end]);
                    position=HtmlTag(html,end,out int after,out _,out _,out _)?after+1:end+2;continue;
                }
                if(tag=="link"&&node.Attr("rel",80).Equals("stylesheet",StringComparison.OrdinalIgnoreCase))
                {
                    if(flow(node.Attr("href",512)) is {} sheet)css.Add(sheet);
                    continue;
                }
                if(viewport&&tag=="meta"&&node.Attr("name",80).Equals("viewport",StringComparison.OrdinalIgnoreCase))
                {
                    ReadViewport(node.Attr("content",512));continue;
                }
                if(tag is "!" or "?" or "meta" or "link" or "base")continue;
                if(++nodes>30000||stack.Count>96)throw new FormatException(I18n.Diagnostic("The Kindle side structure is too complex.", "a59d5070a2f8"));
                // Common omitted end tags must not accidentally nest every
                // following paragraph or table cell.
                if((tag=="p"&&stack[^1].Tag=="p")||(tag=="li"&&stack[^1].Tag=="li")||
                    ((tag is "td" or "th")&&(stack[^1].Tag is "td" or "th"))||tag=="tr"&&stack[^1].Tag=="tr")
                    stack.RemoveAt(stack.Count-1);
                if(node.Attr("id",128) is {Length:>0} id)scope.TryAdd(id,node);
                stack[^1].Children.Add(node);
                if(!EmptyTags.Contains(tag)&&!attributes.TrimEnd().EndsWith('/'))stack.Add(node);
            }
            return root;
            void AddText(string value)
            {
                if(value.Length==0)return;
                if(++nodes>30000)throw new FormatException(I18n.Diagnostic("Too many Kindle text elements.", "7808b2e6f644"));
                stack[^1].Children.Add(value);
            }
        }
        private void ReadViewport(string text)
        {
            double? w=null,h=null;
            foreach(string item in text.Split([',',';'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
            {
                var pair=item.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2)continue;
                if(pair[0].Equals("width",StringComparison.OrdinalIgnoreCase))w=ReaderLayoutCss.Length(pair[1],960,18);
                if(pair[0].Equals("height",StringComparison.OrdinalIgnoreCase))h=ReaderLayoutCss.Length(pair[1],1280,18);
            }
            if(w is >=32 and <=16384&&h is >=32 and <=16384){width=w.Value;height=h.Value;fixedLayout=true;}
        }
        private void Walk(Kf8Node node,ReaderLayoutStyle parent,bool hidden,bool symbolReference=false)
        {
            token.ThrowIfCancellationRequested();
            if(++visitedNodes>100000)throw new FormatException(I18n.Diagnostic("Too many Kindle layout nodes resolved.", "7b98be71be34"));
            if(hidden||node.Tag is "head" or "metadata" or "defs" or "foreignobject" or "clippath"||node.Tag=="symbol"&&!symbolReference)return;
            var element=new ReaderLayoutCss.Element(node.Tag,node.Attr("id",128),
                node.Attr("class",512).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
            var resolved=css.Resolve(element,ancestry,parent,node.Attr("style",8192),node.Attr("dir",8).ToLowerInvariant(),width,height);
            if(resolved.Hidden)return;
            var style=resolved.Style;
            if(node.Tag is "svg" or "symbol" or "g" or "use" or "img" or "image" or "video" or "audio" or "text" or "tspan" or
                "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "path")
                style=SvgStyle(node,style,resolved.Values);
            if((node.Tag is "svg" or "symbol")&&Numbers(node.Attr("viewbox",128),4) is {Length:4} box&&
                box[2] is >0 and <=16384&&box[3] is >0 and <=16384)
            {
                double viewportWidth=style.Width??(fixedLayout?width:box[2]),viewportHeight=style.Height??(fixedLayout?height:box[3]);
                if(viewportWidth<=0||viewportHeight<=0)return;
                if(!fixedLayout&&blocks.Count==0&&runs.Count==0&&ancestry.All(item=>item.Tag is "root" or "html" or "body"))
                {
                    width=Math.Clamp(viewportWidth,32,16384);height=Math.Clamp(viewportHeight,32,16384);fixedLayout=true;
                }
                var matrix=ViewBox(box,viewportWidth,viewportHeight,node.Attr("preserveaspectratio",92),style.Left??0,style.Top??0);
                style=style with{Positioned=true,Left=0,Top=0,Width=box[2],Height=box[3],
                    Transform=(style.Transform??ReaderAffine.Identity).Compose(matrix)};
            }
            string? clipValue=resolved.Values.GetValueOrDefault("clip-path")??node.Attr("clip-path",512);
            if(Clip(node,clipValue,style) is {} clip)
            {
                if((style.Clips?.Length??0)>=12)throw new FormatException(I18n.Diagnostic("Too many nested SVG cut surfaces.", "897e69905721"));
                style=style with{Clips=[..(style.Clips??[]),clip]};
            }
            bool block=BlockTags.Contains(node.Tag)||style.Positioned&&!parent.Positioned;
            if(block){Flush();blockStyle=style;}
            if(resolved.BackgroundImage is {} background&&resource(background,"image","Background image") is {} backgroundImage)
            {Flush();Emit(new("image",style,[],backgroundImage,backgroundImage.Label));}
            switch(node.Tag)
            {
                case "br":AppendRun("\n",style,true);break;
                case "hr":Flush();Emit(new("rule",style,[]));break;
                case "mbp:pagebreak":Flush();Emit(new("pagebreak",style,[]));break;
                case "img":case "image":case "embed":
                    Image(node,style);break;
                case "use":Use(node,style);break;
                case "video":case "audio":
                    Media(node,style);break;
                case "rect":case "circle":case "ellipse":case "line":case "polygon":case "polyline":case "path":
                    Shape(node,style);break;
                case "li":
                    AppendRun("• ",style,false);Children();break;
                case "td":case "th":
                    if(runs.Count>0)AppendRun("  |  ",style,true);
                    Children();break;
                default:Children();break;
            }
            if(block){Flush();blockStyle=parent;}
            void Children()
            {
                ancestry.Add(element);
                foreach(var child in node.Children)
                {
                    if(child is string text)AppendRun(text,style,false);
                    else Walk((Kf8Node)child,style,false);
                }
                ancestry.RemoveAt(ancestry.Count-1);
            }
        }
        private ReaderLayoutStyle SvgStyle(Kf8Node node,ReaderLayoutStyle style,IReadOnlyDictionary<string,string> cssValues)
        {
            double? x=ReaderLayoutCss.Length(node.Attr("x",80),width,style.FontSize),
                y=ReaderLayoutCss.Length(node.Attr("y",80),height,style.FontSize),
                w=ReaderLayoutCss.Length(node.Attr("width",80),width,style.FontSize),
                h=ReaderLayoutCss.Length(node.Attr("height",80),height,style.FontSize);
            if(w.HasValue||h.HasValue)style=style with{Width=w??style.Width,Height=h??style.Height};
            if(x.HasValue||y.HasValue)
                style=style with{Positioned=true,Left=(style.Left??0)+(x??0),Top=(style.Top??0)+(y??0)};
            if(ReaderLayoutCss.Length(node.Attr("font-size",80),style.FontSize,style.FontSize) is double font)
                style=style with{FontSize=Math.Clamp(font,6,192)};
            if(!cssValues.ContainsKey("transform")&&ReaderAffine.Parse(node.Attr("transform",2048)) is {} matrix)
                style=style with{Transform=(style.Transform??ReaderAffine.Identity).Compose(matrix)};
            string? PaintAttribute(string name)
            {
                if(cssValues.ContainsKey(name))return null;
                string raw=node.Attr(name,80);
                return raw=="currentColor"?style.Color??"black":raw.Length==0?null:raw;
            }
            var paint=ReaderLayoutCss.ApplyPaint(style.VectorPaint??new(),PaintAttribute,width,style.FontSize);
            style=style with{VectorPaint=paint};
            if((node.Tag is "text" or "tspan")&&paint.Fill!="none")style=style with{Color=paint.Fill};
            if(node.Attr("text-anchor",16) is "middle")style=style with{Align="center"};
            if(node.Attr("text-anchor",16) is "end")style=style with{Align="right"};
            return style;
        }
        private static ReaderAffine ViewBox(double[] box,double viewportWidth,double viewportHeight,string fit,double x,double y)
        {
            double sx=viewportWidth/box[2],sy=viewportHeight/box[3],dx=0,dy=0;
            string[] modes=fit.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            string alignment=modes.FirstOrDefault(item=>item!="defer")??"xMidYMid";
            if(alignment!="none")
            {
                double scale=modes.Contains("slice")?Math.Max(sx,sy):Math.Min(sx,sy);
                dx=(viewportWidth-box[2]*scale)*(alignment.StartsWith("xMin",StringComparison.Ordinal)?0:
                    alignment.StartsWith("xMax",StringComparison.Ordinal)?1:0.5);
                dy=(viewportHeight-box[3]*scale)*(alignment.Contains("YMin",StringComparison.Ordinal)?0:
                    alignment.Contains("YMax",StringComparison.Ordinal)?1:0.5);
                sx=sy=scale;
            }
            return ReaderAffine.Translation(x+dx,y+dy).Compose(ReaderAffine.Scale(sx,sy))
                .Compose(ReaderAffine.Translation(-box[0],-box[1]));
        }
        private void Use(Kf8Node node,ReaderLayoutStyle style)
        {
            string reference=node.Attr("href",512);
            if(reference.Length==0)reference=node.Attr("xlink:href",512);
            if(!reference.StartsWith('#')||!node.Scope.TryGetValue(reference[1..],out var target)||
                activeUses.Count>=16||!activeUses.Add(target))return;
            try
            {
                var translation=ReaderAffine.Translation(style.Left??0,style.Top??0);
                Walk(target,style with{Left=0,Top=0,Transform=(style.Transform??ReaderAffine.Identity).Compose(translation)},false,true);
            }
            finally{activeUses.Remove(target);}
        }
        private void Image(Kf8Node node,ReaderLayoutStyle style)
        {
            string reference=node.Attr("src",512);
            if(reference.Length==0)reference=node.Attr("xlink:href",512);
            if(reference.Length==0)reference=node.Attr("href",512);
            if(reference.Length==0&&node.Attr("recindex",32) is {Length:>0} rec)reference="mobi:record:"+rec;
            string alt=node.Attr("alt",300);
            if(reference.StartsWith("kindle:flow:",StringComparison.OrdinalIgnoreCase)&&flowDepth<4&&flow(reference) is {} svg&&
                svg.TrimStart().StartsWith("<",StringComparison.Ordinal))
            {
                Flush();flowDepth++;
                try{Walk(ReadNodes(svg,false),style,false);}
                finally{flowDepth--;}
                return;
            }
            var image=resource(reference,"image",alt);
            if(image==null){if(alt.Length>0)AppendRun("["+alt+"]",style,false);return;}
            Flush();Emit(new("image",style,[],image,alt.Length==0?image.Label:alt));
        }
        private void Media(Kf8Node node,ReaderLayoutStyle style)
        {
            string kind=node.Tag,reference=node.Attr("src",512),label=node.Attr("title",300);
            if(reference.Length==0&&node.Attr("mediarecindex",32) is {Length:>0} rec)reference="mobi:record:"+rec;
            if(reference.Length==0&&node.Children.OfType<Kf8Node>().FirstOrDefault(item=>item.Tag=="source") is {} source)
                reference=source.Attr("src",512);
            var media=resource(reference,kind,label);
            if(media==null){AppendRun(kind=="audio"?"[Ton]":"[Video]",style,false);return;}
            Flush();
            if(kind=="video"&&resource(node.Attr("poster",512),"image",label) is {} poster)
                Emit(new("image",style,[],poster,poster.Label));
            Emit(new(kind,style,[],media,media.Label));
        }
        private void Shape(Kf8Node node,ReaderLayoutStyle style)
        {
            double Number(string name,double basis,double fallback=0)=>ReaderLayoutCss.Length(node.Attr(name,80),basis,style.FontSize)??fallback;
            double[] values=node.Tag switch
            {
                "rect"=>[0,0,Number("width",width),Number("height",height),Number("rx",width),Number("ry",height)],
                "circle"=>[Number("cx",width),Number("cy",height),Number("r",Math.Min(width,height))],
                "ellipse"=>[Number("cx",width),Number("cy",height),Number("rx",width),Number("ry",height)],
                "line"=>[Number("x1",width),Number("y1",height),Number("x2",width),Number("y2",height)],
                "polygon" or "polyline"=>Numbers(node.Attr("points",8192),1024)??[],
                _=>[]
            };
            string? path=node.Tag=="path"?node.Attr("d",8192):null;
            if(node.Tag=="path"&&(path==null||path.Length==0||path.Any(c=>!(char.IsAsciiDigit(c)||char.IsWhiteSpace(c)||
                "MmLlHhVvCcSsQqTtAaZzEe+-., ".Contains(c)))))return;
            if(node.Tag!="path"&&values.Length==0)return;
            var paint=style.VectorPaint??new();
            string? fill=paint.Fill=="none"?null:paint.Fill,stroke=paint.Stroke=="none"?null:paint.Stroke;
            var fillGradient=Gradient(node,fill,style);var strokeGradient=Gradient(node,stroke,style);
            if(fill?.StartsWith("url(",StringComparison.OrdinalIgnoreCase)==true)fill=null;
            if(stroke?.StartsWith("url(",StringComparison.OrdinalIgnoreCase)==true)stroke=null;
            Flush();Emit(new("shape",style,[],Shape:new(node.Tag,values,fill,stroke,paint.StrokeWidth,path,paint,fillGradient,strokeGradient)));
        }
        private ReaderVectorClip? Clip(Kf8Node owner,string? value,ReaderLayoutStyle style)
        {
            if(ReaderLayoutCss.Url(value) is not {Length:>1} reference||!reference.StartsWith('#')||
                !owner.Scope.TryGetValue(reference[1..],out var definition)||definition.Tag!="clippath")return null;
            bool bounds=definition.Attr("clippathunits",40)=="objectBoundingBox";
            // Bounding boxes of group elements require a layout pass over
            // their descendants. Apply that unit only to individual objects.
            if(bounds&&owner.Tag is not ("rect" or "circle" or "ellipse" or "polygon" or "polyline" or "path" or "image" or "img"))return null;
            double xBasis=bounds?1:width,yBasis=bounds?1:height;
            var shapes=new List<ReaderClipShape>();var active=new HashSet<Kf8Node>();
            int count=0;
            var outer=bounds?ReaderAffine.Identity:style.Transform??ReaderAffine.Identity;
            var transform=outer.Compose(ReaderAffine.Parse(definition.Attr("transform",2048))??ReaderAffine.Identity);
            bool Read(Kf8Node node,ReaderAffine parent,string rule,int depth)
            {
                token.ThrowIfCancellationRequested();
                if(depth>16||++count>256||!active.Add(node))return false;
                try
                {
                    var values=ReaderLayoutCss.Declarations(node.Attr("style",8192));
                    string Attr(string name,int size=128)=>values.GetValueOrDefault(name)??node.Attr(name,size);
                    if(Attr("display")=="none"||Attr("visibility")=="hidden")return true;
                    string specified=Attr("clip-rule");if(specified is "evenodd" or "nonzero")rule=specified;
                    var matrix=parent.Compose(ReaderAffine.Parse(Attr("transform",2048))??ReaderAffine.Identity);
                    double Number(string name,double basis)=>ReaderLayoutCss.Length(Attr(name),basis,style.FontSize)??0;
                    if(node.Tag=="use")
                    {
                        string href=node.Attr("href",512);if(href.Length==0)href=node.Attr("xlink:href",512);
                        return href.StartsWith('#')&&node.Scope.TryGetValue(href[1..],out var target)&&
                            Read(target,matrix.Compose(ReaderAffine.Translation(Number("x",xBasis),Number("y",yBasis))),rule,depth+1);
                    }
                    if(node.Tag is "g" or "clippath" or "symbol")
                    {
                        foreach(var child in node.Children.OfType<Kf8Node>())
                            if(!Read(child,matrix,rule,depth+1))return false;
                        return true;
                    }
                    double[]? coordinates=node.Tag switch
                    {
                        "rect"=>[Number("x",xBasis),Number("y",yBasis),Number("width",xBasis),Number("height",yBasis),Number("rx",xBasis),Number("ry",yBasis)],
                        "circle"=>[Number("cx",xBasis),Number("cy",yBasis),Number("r",Math.Sqrt((xBasis*xBasis+yBasis*yBasis)/2))],
                        "ellipse"=>[Number("cx",xBasis),Number("cy",yBasis),Number("rx",xBasis),Number("ry",yBasis)],
                        "polygon" or "polyline"=>Numbers(node.Attr("points",8192),1024),
                        "path"=>[],
                        _=>null
                    };
                    if(coordinates==null)return false;
                    string? path=node.Tag=="path"?node.Attr("d",8192):null;
                    if(path!=null&&(path.Length==0||path.Any(c=>!(char.IsAsciiDigit(c)||char.IsWhiteSpace(c)||
                        "MmLlHhVvCcSsQqTtAaZzEe+-., ".Contains(c)))))return false;
                    if(shapes.Count>=128)return false;
                    shapes.Add(new(node.Tag,coordinates,path,rule,matrix));return true;
                }
                finally{active.Remove(node);}
            }
            string defaultRule=definition.Attr("clip-rule",32)=="evenodd"?"evenodd":"nonzero";
            foreach(var child in definition.Children.OfType<Kf8Node>())
                if(!Read(child,ReaderAffine.Identity,defaultRule,0))return null;
            return new(bounds,transform,shapes.ToArray());
        }
        private ReaderVectorGradient? Gradient(Kf8Node owner,string? paint,ReaderLayoutStyle style)
        {
            if(paint?.StartsWith("url(",StringComparison.OrdinalIgnoreCase)!=true||ReaderLayoutCss.Url(paint) is not {Length:>1} reference||
                !reference.StartsWith('#')||!owner.Scope.TryGetValue(reference[1..],out var first)||
                first.Tag is not ("lineargradient" or "radialgradient"))return null;
            var chain=new List<Kf8Node>();Kf8Node? current=first;
            while(current!=null)
            {
                if(chain.Count>=8||chain.Contains(current)||current.Tag is not ("lineargradient" or "radialgradient"))return null;
                chain.Add(current);
                string link=current.Attr("href",512);
                if(link.Length==0)link=current.Attr("xlink:href",512);
                if(link.Length==0)break;
                if(!link.StartsWith('#')||!current.Scope.TryGetValue(link[1..],out current))return null;
            }
            string? Attribute(string key)=>chain.Select(node=>node.Attr(key,2048)).FirstOrDefault(value=>value.Length>0);
            bool userSpace=Attribute("gradientunits")=="userSpaceOnUse";
            double xBasis=userSpace?width:1,yBasis=userSpace?height:1;
            double radialBasis=userSpace?Math.Sqrt((width*width+height*height)/2):1;
            double Coord(string key,double basis,double fallback)=>ReaderLayoutCss.Length(Attribute(key),basis,style.FontSize)??fallback;
            bool radial=first.Tag=="radialgradient";double[] coordinates;
            if(radial)
            {
                double x=Coord("cx",xBasis,xBasis/2),y=Coord("cy",yBasis,yBasis/2),r=Coord("r",radialBasis,radialBasis/2);
                if(r<=0)return null;
                coordinates=[x,y,r,Coord("fx",xBasis,x),Coord("fy",yBasis,y)];
            }
            else coordinates=[Coord("x1",xBasis,0),Coord("y1",yBasis,0),Coord("x2",xBasis,xBasis),Coord("y2",yBasis,0)];
            var stopOwner=chain.FirstOrDefault(node=>node.Children.OfType<Kf8Node>().Any(child=>child.Tag=="stop"));
            if(stopOwner==null)return null;
            var stops=new List<ReaderGradientStop>();
            foreach(var stop in stopOwner.Children.OfType<Kf8Node>().Where(child=>child.Tag=="stop").Take(64))
            {
                var cssValues=ReaderLayoutCss.Declarations(stop.Attr("style",8192));
                string Value(string key)=>cssValues.TryGetValue(key,out var declared)?declared:stop.Attr(key,128);
                double offset=Math.Clamp(ReaderLayoutCss.Length(Value("offset"),1,style.FontSize)??0,0,1);
                if(stops.Count>0)offset=Math.Max(offset,stops[^1].Offset);
                string raw=Value("stop-color");if(raw=="currentColor")raw=style.Color??"black";
                uint color=CaptionTextStyle.ParseColor(ReaderLayoutCss.Color(raw)??raw)??0xff000000;
                double alpha=Math.Clamp(ReaderLayoutCss.Length(Value("stop-opacity"),1,style.FontSize)??1,0,1);
                color=(color&0xffffff)|((uint)Math.Round((color>>24)*alpha)<<24);
                stops.Add(new(offset,color));
            }
            if(stops.Count==0)return null;
            if(stops[0].Offset>0)stops.Insert(0,stops[0] with{Offset=0});
            if(stops[^1].Offset<1)stops.Add(stops[^1] with{Offset=1});
            return new(radial?"radial":"linear",userSpace,coordinates,stops.ToArray(),
                Attribute("spreadmethod") is "reflect"?"reflect":Attribute("spreadmethod")=="repeat"?"repeat":"pad",
                ReaderAffine.Parse(Attribute("gradienttransform")));
        }
        private static double[]? Numbers(string input,int limit)
        {
            if(input.Length==0)return null;
            var parts=input.Split([',',' ','\t','\r','\n'],StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length==0||parts.Length>limit)return null;
            var values=new double[parts.Length];
            for(int i=0;i<parts.Length;i++)
                if(!double.TryParse(parts[i],NumberStyles.Float,CultureInfo.InvariantCulture,out values[i])||
                    !double.IsFinite(values[i])||Math.Abs(values[i])>32768)return null;
            return values;
        }
        private void AppendRun(string source,ReaderLayoutStyle style,bool literal)
        {
            if(source.Length==0)return;
            string decoded=literal?source:WebUtility.HtmlDecode(source);
            var value=new StringBuilder();
            bool spaced=runs.Count==0||char.IsWhiteSpace(runs[^1].Text[^1]);
            foreach(char ch in decoded)
            {
                if(style.Preformatted||literal)
                {if(!char.IsControl(ch)||ch is '\r' or '\n' or '\t')value.Append(ch);}
                else if(char.IsWhiteSpace(ch)){if(!spaced)value.Append(' ');spaced=true;}
                else if(!char.IsControl(ch)){value.Append(ch);spaced=false;}
            }
            if(value.Length==0)return;
            totalText=checked(totalText+value.Length);
            if(totalText>MaxXml)throw new FormatException(I18n.Diagnostic("The Kindle layout page contains too much text.", "9581cb18e70a"));
            if(runs.Count==0)blockStyle=style;
            if(runs.Count>0&&runs[^1].Style==style&&runs[^1].Text.Length+value.Length<=24000)
                runs[^1]=runs[^1] with{Text=runs[^1].Text+value};
            else
            {
                string text=value.ToString();
                for(int i=0;i<text.Length;)
                {
                    int take=Math.Min(24000,text.Length-i);
                    if(i+take<text.Length&&char.IsHighSurrogate(text[i+take-1]))take--;
                    runs.Add(new(text.Substring(i,take),style));i+=take;
                }
            }
            if(!fixedLayout&&runs.Sum(run=>run.Text.Length)>48_000)Flush();
        }
        private void Flush()
        {
            if(runs.Count==0)return;
            if(runs.Any(run=>!string.IsNullOrWhiteSpace(run.Text)))Emit(new("text",blockStyle,runs.ToArray()));
            runs.Clear();
        }
        private void Emit(ReaderLayoutBlock block)
        {
            if(blocks.Count>=12000)throw new FormatException(I18n.Diagnostic("The Kindle layout page contains too many elements.", "25cc1e054d9e"));
            blocks.Add(block);
        }
    }
}
