using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record CaptionTextStyle(double X,double Y,double Width,double Height,double FontPercent,
    string Font,string Align,string DisplayAlign,bool Bold,bool Italic,bool Underline,bool RightToLeft,
    uint Foreground,uint Background,uint Outline,double OutlinePercent)
{
    internal static uint? ParseColor(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        value=value.Trim().ToLowerInvariant();
        if(value.StartsWith('#')&&uint.TryParse(value.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint hex))
            return value.Length switch{7=>hex|0xff000000,9=>(hex>>8)|(hex<<24),_=>null};
        if(value.StartsWith("rgb(",StringComparison.Ordinal)||value.StartsWith("rgba(",StringComparison.Ordinal))
        {
            bool alpha=value.StartsWith("rgba(",StringComparison.Ordinal);
            if(!value.EndsWith(')'))return null;
            string[] parts=value[(alpha?5:4)..^1].Split(',');
            if(parts.Length!=(alpha?4:3))return null;
            byte[] channels=new byte[4];channels[3]=255;
            for(int index=0;index<parts.Length;index++)
                if(!byte.TryParse(parts[index].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out channels[index]))return null;
            return (uint)(channels[3]<<24|channels[0]<<16|channels[1]<<8|channels[2]);
        }
        return value switch
        {
            "transparent"=>0,"white"=>0xffffffff,"black"=>0xff000000,"red"=>0xffff0000,"green"=>0xff008000,
            "lime"=>0xff00ff00,"blue"=>0xff0000ff,"yellow"=>0xffffff00,"cyan" or "aqua"=>0xff00ffff,
            "magenta" or "fuchsia"=>0xffff00ff,"silver"=>0xffc0c0c0,"gray" or "grey"=>0xff808080,
            "maroon"=>0xff800000,"purple"=>0xff800080,"navy"=>0xff000080,"teal"=>0xff008080,"olive"=>0xff808000,_=>null
        };
    }
}
internal static class CaptionTextVtt
{
    private static string Escape(string value)=>value.Replace("&","&amp;",StringComparison.Ordinal)
        .Replace("<","&lt;",StringComparison.Ordinal).Replace(">","&gt;",StringComparison.Ordinal).Replace("\r","",StringComparison.Ordinal);
    private static string Class(uint foreground,uint background)=>$"mtdl-{foreground:x8}-{background:x8}";
    private static string Css(uint argb)=>FormattableString.Invariant($"rgba({(argb>>16)&255},{(argb>>8)&255},{argb&255},{(argb>>24)/255d:0.###})");
    internal static void Header(StringBuilder output,IEnumerable<BroadcastCaptionCue> cues)
    {
        output.Append("WEBVTT\n\n");
        var colors=cues.Where(cue=>cue.Layout!=null).Select(cue=>(cue.Layout!.Foreground,cue.Layout.Background)).Distinct().Take(512).ToArray();
        if(colors.Length==0)return;
        output.Append("STYLE\n");
        foreach(var color in colors)output.Append("::cue(.").Append(Class(color.Foreground,color.Background)).Append(") { color: ")
            .Append(Css(color.Foreground)).Append("; background-color: ").Append(Css(color.Background)).Append("; }\n");
        output.Append('\n');
    }
    internal static void Write(StringBuilder output,BroadcastCaptionCue cue)
    {
        if(cue.Layout is not {} style){output.Append('\n').Append(Escape(cue.Text)).Append("\n\n");return;}
        string align=style.Align switch{"left" or "start"=>"start","right" or "end"=>"end",_=>"center"};
        double x=align=="start"?style.X:align=="end"?style.X+style.Width:style.X+style.Width/2;
        double y=style.DisplayAlign=="after"?style.Y+style.Height:style.DisplayAlign=="center"?style.Y+style.Height/2:style.Y;
        string lineAlign=style.DisplayAlign=="after"?"end":style.DisplayAlign=="center"?"center":"start";
        output.Append(FormattableString.Invariant($" line:{y:0.##}%,{lineAlign} position:{x:0.##}% size:{style.Width:0.##}% align:{align}\n"));
        output.Append("<c.").Append(Class(style.Foreground,style.Background)).Append('>');
        if(style.Bold)output.Append("<b>");if(style.Italic)output.Append("<i>");if(style.Underline)output.Append("<u>");
        output.Append(Escape(cue.Text));
        if(style.Underline)output.Append("</u>");if(style.Italic)output.Append("</i>");if(style.Bold)output.Append("</b>");
        output.Append("</c>\n\n");
    }
}