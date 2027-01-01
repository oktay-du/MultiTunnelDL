using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

// Text-only IMSC / EBU-TT-D. TTML media times are evaluated on the
// sample timeline and clipped to the sample's active interval.
internal static class TtmlText
{
    private static readonly XNamespace Tt="http://www.w3.org/ns/ttml";
    private static readonly XNamespace Parameter="http://www.w3.org/ns/ttml#parameter";
    private static readonly XNamespace Style="http://www.w3.org/ns/ttml#styling";
    private static readonly Regex Clock=new(@"\A(?<h>[0-9]{2,}):(?<m>[0-9]{2}):(?<s>[0-9]{2})(?:(?<part>\.[0-9]+)|:(?<f>[0-9]{2,})(?:\.(?<sub>[0-9]+))?)?\z",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Offset=new(@"\A(?<n>[0-9]+(?:\.[0-9]+)?)(?<u>ms|h|m|s|f|t)\z",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Whitespace=new(@"[ \t\r\n]+",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private sealed record Interval(long Start,long End);
    private sealed record TextPart(Interval Time,string Text,bool LineBreak);
    private static FormatException Invalid()=>new("The TTML subtitles contain an unsupported text or time mode.");

    internal static BroadcastCaptionCue[] Read(byte[] data,int offset,int count,long sampleStart,long sampleEnd,long presentationOffset,
        long clipStart,long clipEnd,long playbackStart,IReadOnlyList<byte[]>? images=null)
    {
        using var stream=new MemoryStream(data,offset,count,false);
        using var reader=XmlReader.Create(stream,new XmlReaderSettings
        {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=6*1024*1024,IgnoreComments=true
        });
        var root=XDocument.Load(reader,LoadOptions.PreserveWhitespace).Root;
        if(root?.Name!=Tt+"tt" || ((string?)root.Attribute(Parameter+"timeBase")??"media")!="media")throw Invalid();
        if(root.Descendants().Take(4097).Count()>4096 || root.Descendants().Any(el=>el.Ancestors().Take(33).Count()>32 ||
            el.Name.LocalName is "audio" or "animate" or "set"))throw Invalid();
        var resources=new TtmlResources(root,images);
        decimal nominalRate=Positive(root.Attribute(Parameter+"frameRate")?.Value,30);
        decimal subFrameRate=Positive(root.Attribute(Parameter+"subFrameRate")?.Value,1);
        decimal effectiveRate=nominalRate;
        if(root.Attribute(Parameter+"frameRateMultiplier") is {} multiplier)
        {
            var parts=multiplier.Value.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=2)throw Invalid();
            effectiveRate=nominalRate*Positive(parts[0],1)/Positive(parts[1],1);
        }
        decimal ticks=Positive(root.Attribute(Parameter+"tickRate")?.Value,1);
        var cues=new List<BroadcastCaptionCue>();
        long lower=Math.Max(sampleStart,checked(clipStart+presentationOffset));
        long upper=Math.Min(sampleEnd,checked(clipEnd+presentationOffset));
        if(lower>=upper)return [];
        foreach(var body in root.Elements(Tt+"body"))Walk(body,new(0,long.MaxValue),0,0);
        return cues.Distinct().ToArray();

        void Walk(XElement element,Interval parent,long syncBase,int depth)
        {
            if(depth>32)throw Invalid();
            if(resources.Hidden(element))return;
            var interval=Resolve(element,parent,syncBase);
            if(interval.Start>=interval.End || interval.End<=lower || interval.Start>=upper)return;
            if(resources.Image(element) is {} bitmap)
            {
                long start=(Math.Max(interval.Start,lower)-presentationOffset-playbackStart)/TimeSpan.TicksPerMillisecond;
                long end=(Math.Min(interval.End,upper)-presentationOffset-playbackStart)/TimeSpan.TicksPerMillisecond;
                if(end>start)cues.Add(new(start,end,resources.Alternative(element),bitmap));
                if(cues.Count>20000)throw Invalid();
                return;
            }
            if(element.Name==Tt+"p")
            {
                List<TextPart> parts=[];
                Gather(element,interval,parts,depth);
                var boundaries=parts.SelectMany(part=>new[]{Math.Max(lower,part.Time.Start),Math.Min(upper,part.Time.End)})
                    .Where(time=>time>=lower && time<=upper).Distinct().Order().ToArray();
                if(boundaries.Length>1024)throw Invalid();
                for(int i=1;i<boundaries.Length;i++)
                {
                    long start=boundaries[i-1],end=boundaries[i];
                    string value=Render(parts.Where(part=>part.Time.Start<=start && part.Time.End>=end));
                    if(value.Length==0)continue;
                    long cueStart=(start-presentationOffset-playbackStart)/TimeSpan.TicksPerMillisecond;
                    long cueEnd=(end-presentationOffset-playbackStart)/TimeSpan.TicksPerMillisecond;
                    if(cueEnd>cueStart)cues.Add(new(cueStart,cueEnd,value,Layout:resources.TextLayout(element)));
                    if(cues.Count>20000)throw Invalid();
                }
                return;
            }
            if(element.Name!=Tt+"body" && element.Name!=Tt+"div")throw Invalid();
            bool sequential=Sequential(element);
            long next=interval.Start;
            foreach(var child in element.Elements())
            {
                if(child.Name!=Tt+"div" && child.Name!=Tt+"p"&&child.Name!=Tt+"image")continue;
                Walk(child,interval,sequential?next:interval.Start,depth+1);
                if(sequential)next=Resolve(child,interval,next).End;
            }
        }
        void Gather(XElement element,Interval interval,List<TextPart> parts,int depth)
        {
            if(depth>32)throw Invalid();
            bool sequential=Sequential(element);
            long next=interval.Start;
            foreach(var node in element.Nodes())
            {
                if(node is XText text)
                {
                    if(!string.IsNullOrWhiteSpace(text.Value) || text.Value.Length!=0)
                        parts.Add(new(interval,Whitespace.Replace(text.Value," "),false));
                    continue;
                }
                if(node is not XElement child || resources.Hidden(child))continue;
                if(child.Name!=Tt+"span" && child.Name!=Tt+"br")throw Invalid();
                var range=Resolve(child,interval,sequential?next:interval.Start);
                if(range.Start<range.End)
                {
                    if(child.Name==Tt+"br")parts.Add(new(range,"",true));
                    else Gather(child,range,parts,depth+1);
                }
                if(sequential)next=range.End;
            }
        }
        Interval Resolve(XElement element,Interval parent,long syncBase)
        {
            long start=element.Attribute("begin") is {} begin?Add(syncBase,Time(begin.Value)):syncBase;
            long end=element.Attribute("end") is {} finish?Add(syncBase,Time(finish.Value)):parent.End;
            if(element.Attribute("dur") is {} duration)end=Math.Min(end,Add(start,Time(duration.Value)));
            return new(Math.Max(parent.Start,start),Math.Min(parent.End,end));
        }
        long Time(string value)
        {
            decimal seconds;
            var clock=Clock.Match(value);
            if(clock.Success)
            {
                decimal hours=Number(clock.Groups["h"].Value),minutes=Number(clock.Groups["m"].Value),secs=Number(clock.Groups["s"].Value);
                if(minutes>=60 || secs>=60)throw Invalid();
                seconds=hours*3600+minutes*60+secs;
                if(clock.Groups["part"].Success)seconds+=Number("0"+clock.Groups["part"].Value);
                if(clock.Groups["f"].Success)
                {
                    decimal frames=Number(clock.Groups["f"].Value);
                    decimal sub=clock.Groups["sub"].Success?Number(clock.Groups["sub"].Value):0;
                    if(frames>=nominalRate || sub>=subFrameRate)throw Invalid();
                    seconds+=(frames+sub/subFrameRate)/effectiveRate;
                }
            }
            else
            {
                var expression=Offset.Match(value);
                if(!expression.Success)throw Invalid();
                decimal amount=Number(expression.Groups["n"].Value);
                seconds=expression.Groups["u"].Value switch
                {
                    "h"=>amount*3600,"m"=>amount*60,"s"=>amount,"ms"=>amount/1000,
                    "f"=>amount/effectiveRate,"t"=>amount/ticks,_=>throw Invalid()
                };
            }
            return checked((long)decimal.Round(seconds*TimeSpan.TicksPerSecond));
        }
    }
    private static bool Sequential(XElement element)=>((string?)element.Attribute("timeContainer")) switch
    {
        null or "par"=>false,"seq"=>true,_=>throw Invalid()
    };
    private static bool Hidden(XElement element)=>(string?)element.Attribute(Style+"display")=="none" ||
        (string?)element.Attribute(Style+"visibility")=="hidden";
    private static long Add(long start,long offset)=>start==long.MaxValue?long.MaxValue:checked(start+offset);
    private static decimal Number(string value)=>decimal.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var result)
        && result>=0?result:throw Invalid();
    private static decimal Positive(string? value,decimal fallback)=>value==null?fallback:Number(value) is >0 and <=1000000000?
        Number(value):throw Invalid();
    private static string Render(IEnumerable<TextPart> parts)
    {
        var result=new StringBuilder();
        foreach(var part in parts)
        {
            if(part.LineBreak)result.Append('\n');
            else result.Append(part.Text);
            if(result.Length>8192)throw Invalid();
        }
        return string.Join('\n',result.ToString().Split('\n').Select(line=>line.Trim()).Where(line=>line.Length!=0));
    }
}
