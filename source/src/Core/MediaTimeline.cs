using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record MediaLine(long StartMs, long EndMs, string Text);

public sealed class MediaTimeline
{
    private readonly MediaLine[] cues;
    private readonly long[] latestEnd;
    public IReadOnlyList<MediaLine> Lines { get; }
    public IReadOnlyDictionary<string,string> Tags { get; }
    public long LengthMs => latestEnd[^1];

    private MediaTimeline(MediaLine[] lines, Dictionary<string,string> tags)
    {
        cues = lines;
        Lines = Array.AsReadOnly(cues);
        Tags = tags.AsReadOnly();
        latestEnd = new long[cues.Length];
        for (int i = 0; i < cues.Length; ++i)
            latestEnd[i] = Math.Max(i == 0 ? 0 : latestEnd[i - 1], cues[i].EndMs);
    }

    public string At(long positionMs, int delayMs = 0)
    {
        if (positionMs < 0 || positionMs > int.MaxValue || delayMs is < -600000 or > 600000)
            throw new FormatException(I18n.Diagnostic("Invalid position or displacement.", "bdc3e94e84af"));
        long at = positionMs - delayMs;
        int from = 0, to = cues.Length;
        while (from < to)
        {
            int mid = (from + to) / 2;
            if (cues[mid].StartMs > at) to = mid;
            else from = mid + 1;
        }
        var visible = new List<string>();
        for (int i = from - 1; i >= 0 && latestEnd[i] > at && visible.Count < 8; --i)
            if (cues[i].EndMs > at && cues[i].Text.Length != 0) visible.Add(cues[i].Text);
        visible.Reverse();
        return string.Join(Environment.NewLine, visible);
    }

    public static MediaTimeline Load(string path, string charset = "utf-8")
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".srt" or ".vtt" or ".lrc")) throw new FormatException(I18n.Diagnostic("For the time view, select SRT, WebVTT or LRC.", "7ce1cecbbd1b"));
        using var stream = LocalShareFiles.Open(path);
        if (stream.Length is <= 0 or > 2 * 1024 * 1024) throw new IOException(I18n.Diagnostic("Text tracks must be between 1 byte and 2 MiB in size.", "1bfe990cfa4c"));
        Encoding encoding = charset.ToLowerInvariant() switch
        {
            "utf-8" => new UTF8Encoding(false,true),
            "latin1" => Encoding.Latin1,
            "utf-16" => new UnicodeEncoding(false,true,true),
            _ => throw new FormatException(I18n.Diagnostic("Allowed character sets are UTF-8, UTF-16 and Latin1.", "2ba5563b00f0"))
        };
        using var reader = new StreamReader(stream,encoding,true);
        try { return Parse(reader.ReadToEnd(),ext); }
        catch (DecoderFallbackException) { throw new FormatException(I18n.Diagnostic("The text track does not match the character set.", "95d87b8f30a0")); }
    }

    private static readonly Regex Timestamp = new(@"^(?:(\d{1,3}):)?(\d{1,2}):([0-5]\d)[,.](\d{1,3})$", RegexOptions.CultureInvariant);
    private static readonly Regex Lyric = new(@"\G\[(\d{1,4}):([0-5]\d)(?:[.:](\d{1,3}))?\]", RegexOptions.CultureInvariant);
    private static int Num(string value) => int.Parse(value, CultureInfo.InvariantCulture);
    private static long Ms(Match m,int minute) =>
        (Num(m.Groups[minute].Value)*60L + Num(m.Groups[minute+1].Value))*1000 + Num(m.Groups[minute+2].Value.PadRight(3,'0'));
    private static long Time(string text)
    {
        var m=Timestamp.Match(text);
        if (!m.Success || Num(m.Groups[2].Value) > 59) throw new FormatException(I18n.Diagnostic("Invalid time stamp in the text track.", "4840eccd7464"));
        return Ms(m,2)+(m.Groups[1].Success ? Num(m.Groups[1].Value)*3600000L : 0);
    }

    internal static MediaTimeline Parse(string raw, string ext)
    {
        var lines=raw.ReplaceLineEndings("\n").Split('\n');
        if (raw.Contains('\0') || lines.Length>120000 || lines.Any(x=>x.Length>8192))
            throw new FormatException(I18n.Diagnostic("Inadmissible content of the text track.", "4abf20925d7e"));
        var tags=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        List<MediaLine> entries=[];
        int offset=0;
        for(int i=0;i<lines.Length;++i)
        {
            var line=lines[i].Trim();
            if (line.Length==0) continue;
            if(ext==".lrc")
            {
                var first=Lyric.Match(line);
                if(!first.Success)
                {
                    if(line.StartsWith('[') && line.EndsWith(']') && line.IndexOf(':') is > 1 and < 12)
                    {
                        var pair=line[1..^1].Split(':',2);
                        tags[pair[0]]=pair[1].Trim();
                    }
                    continue;
                }
                List<long> points=[];
                int end=0;
                for(var m=first;m.Success;m=m.NextMatch())
                {
                    if(points.Count>=32) throw new FormatException(I18n.Diagnostic("Too many time marks per song line.", "0871c8f2f2e3"));
                    points.Add(Ms(m,1));
                    end=m.Index+m.Length;
                }
                string value=line[end..].Trim();
                foreach(long start in points) entries.Add(new(start,0,value));
            }
            else
            {
                if(line.StartsWith("NOTE ",StringComparison.Ordinal) || line is "NOTE" or "STYLE" or "REGION")
                {
                    while(i+1<lines.Length && !string.IsNullOrWhiteSpace(lines[i+1])) ++i;
                    continue;
                }
                int arrow=line.IndexOf("-->",StringComparison.Ordinal);
                if(arrow<0) continue;
                long start=Time(line[..arrow].Trim());
                long end=Time(line[(arrow+3)..].Trim().Split(' ','\t')[0]);
                if(end<=start || end>604800000) throw new FormatException(I18n.Diagnostic("The end of the line must be after the beginning.", "1e3b726d6546"));
                int text=i+1;
                while(i+1<lines.Length && !string.IsNullOrWhiteSpace(lines[i+1])) ++i;
                if(i>=text)
                {
                    string value=string.Join('\n',lines[text..(i+1)]);
                    if(value.Length>8192 || value.Contains("-->")) throw new FormatException("Invalid subtitle block.");
                    entries.Add(new(start,end,value));
                }
            }
            if(entries.Count>30000) throw new FormatException(I18n.Diagnostic("More than 30,000 time stamps.", "419486596a98"));
        }
        if(entries.Count==0 || entries.All(x=>x.Text.Length==0)) throw new FormatException(I18n.Diagnostic("No readable time stamps found.", "54ce2a400708"));
        var sorted=entries.OrderBy(x=>x.StartMs).ToArray();
        if(ext==".lrc")
        {
            if(tags.TryGetValue("offset",out var value) && (!int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out offset) || offset is < -600000 or > 600000))
                throw new FormatException(I18n.Diagnostic("Invalid LRC offset.", "2558f11cc489"));
            long end=sorted[^1].StartMs+10000;
            for(int i=sorted.Length-1;i>=0;--i)
            {
                var item=sorted[i];
                sorted[i]=item with {StartMs=item.StartMs-offset,EndMs=end-offset};
                if(i>0 && sorted[i-1].StartMs!=item.StartMs) end=item.StartMs;
            }
        }
        return new(sorted,tags);
    }
}
