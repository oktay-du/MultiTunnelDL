using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record MediaChapter(int Number,string Title,int StartMs,int? EndMs,string Source);
public sealed record MediaChapterIndex(string Id,string Name,int? DurationMs,MediaChapter[] Chapters,
    string? Title=null,string? Artist=null,string? Album=null,string? Genre=null,string? Year=null,string? Evidence=null,string? Status=null);
internal sealed record EmbeddedMediaChapters(int? DurationMs,MediaChapter[] Chapters,string? Title,string? Artist,string? Album,string? Genre,string? Year);

internal static partial class MediaMuxer
{
    internal static async Task<EmbeddedMediaChapters?> ReadMediaChapters(string? ffmpeg,string file,CancellationToken token)
    {
        string? probe=RecordingProbe(ffmpeg);
        if(probe==null)return null;
        using var document=await ProbeRecording(probe,file,false,token,detailed:true,chapters:true).ConfigureAwait(false);
        var root=document.RootElement;
        var format=root.TryGetProperty("format",out var found)?found:default;
        var tags=format.ValueKind==JsonValueKind.Object && format.TryGetProperty("tags",out var metadata)?metadata:default;
        int? duration=Duration(root) is {} seconds && seconds>0 && seconds<=604800?(int)Math.Round(seconds*1000):null;
        var chapters=new List<MediaChapter>();
        if(root.TryGetProperty("chapters",out var entries))
        {
            if(entries.ValueKind!=JsonValueKind.Array || entries.GetArrayLength()>4096)
                throw new FormatException(I18n.Diagnostic("Too many media chapters.", "9f9ab43fe1af"));
            foreach(var entry in entries.EnumerateArray())
            {
                int? start=Milliseconds(entry,"start_time"),end=Milliseconds(entry,"end_time");
                if(start==null || end<=start || duration.HasValue && start>=duration.Value)continue;
                string? name=entry.TryGetProperty("tags",out var chapterTags)?Tag(chapterTags,"title"):null;
                chapters.Add(new(chapters.Count+1,name??"Chapter 1 "+(chapters.Count+1),start.Value,
                    end.HasValue && duration.HasValue?Math.Min(end.Value,duration.Value):end,"container"));
            }
        }
        var ordered=chapters.OrderBy(chapter=>chapter.StartMs).DistinctBy(chapter=>chapter.StartMs).Select((chapter,index)=>
            chapter with{Number=index+1}).ToArray();
        return new(duration,ordered,Tag(tags,"title"),Tag(tags,"artist")??Tag(tags,"album_artist"),Tag(tags,"album"),
            Tag(tags,"genre"),Tag(tags,"date"));
    }
    private static int? Milliseconds(JsonElement item,string name)
    {
        if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty(name,out var field))return null;
        if(!double.TryParse(field.ValueKind==JsonValueKind.String?field.GetString():field.GetRawText(),
            NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds) || !double.IsFinite(seconds) || seconds<0 || seconds>604800)
            return null;
        return (int)Math.Round(seconds*1000);
    }
    private static string? Tag(JsonElement tags,string key)
    {
        if(tags.ValueKind!=JsonValueKind.Object)return null;
        foreach(var tag in tags.EnumerateObject())
            if(tag.Name.Equals(key,StringComparison.OrdinalIgnoreCase) && tag.Value.ValueKind==JsonValueKind.String &&
                TvLibrary.Title(tag.Value.GetString(),180) is {Length:>0} value)return value;
        return null;
    }
}

internal static class CueChapters
{
    private static readonly Regex FileLine=new(@"\AFILE\s+(?:""(?<quoted>[^""]+)""|(?<plain>[^\s]+))\s+[A-Z0-9]+\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex TrackLine=new(@"\ATRACK\s+(?<number>[0-9]{1,4})\s+AUDIO\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex IndexLine=new(@"\AINDEX\s+01\s+(?<minutes>[0-9]{1,5}):(?<seconds>[0-9]{2}):(?<frames>[0-9]{2})\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly UTF8Encoding StrictUtf8=new(false,true);
    internal static EmbeddedMediaChapters? Read(string media,int? duration)
    {
        string cue=Path.ChangeExtension(media,".cue");
        if(!File.Exists(cue))return null;
        using var stream=LocalShareFiles.Open(cue,true);
        if(stream.Length is <1 or >1024*1024)throw new FormatException(I18n.Diagnostic("The CUE chapter file is too large or empty.", "a7de050b13e6"));
        byte[] bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
        string content;
        if(bytes.AsSpan().StartsWith("\uFEFF"u8))content=StrictUtf8.GetString(bytes,3,bytes.Length-3);
        else if(bytes.AsSpan().StartsWith(new byte[]{255,254}))content=new UnicodeEncoding(false,true,true).GetString(bytes,2,bytes.Length-2);
        else if(bytes.AsSpan().StartsWith(new byte[]{254,255}))content=new UnicodeEncoding(true,true,true).GetString(bytes,2,bytes.Length-2);
        else
        {
            try{content=StrictUtf8.GetString(bytes);}
            catch(DecoderFallbackException){content=Encoding.Latin1.GetString(bytes);}
        }
        var chapters=new List<MediaChapter>();
        bool selected=false,seenFile=false,inTrack=false;
        int number=0;
        string? title=null,artist=null,album=null,albumArtist=null;
        foreach(string raw in content.ReplaceLineEndings("\n").Split('\n'))
        {
            string line=raw.Trim();
            if(line.Length>4096)throw new FormatException(I18n.Diagnostic("Invalid CUE chapter line.", "18e1aea9255c"));
            var file=FileLine.Match(line);
            if(file.Success)
            {
                string name=file.Groups["quoted"].Success?file.Groups["quoted"].Value:file.Groups["plain"].Value;
                selected=!name.Contains(':') && !name.Contains('/') && !name.Contains('\\') &&
                    name.Equals(Path.GetFileName(media),StringComparison.OrdinalIgnoreCase);
                seenFile=true;inTrack=false;number=0;title=artist=null;
                continue;
            }
            if(line.StartsWith("FILE ",StringComparison.OrdinalIgnoreCase))throw new FormatException("Invalid CUE file allocation.");
            if(line.StartsWith("TRACK ",StringComparison.OrdinalIgnoreCase))
            {
                var track=TrackLine.Match(line);
                number=track.Success?int.Parse(track.Groups["number"].Value,CultureInfo.InvariantCulture):0;
                inTrack=number>0;title=artist=null;continue;
            }
            if(line.StartsWith("TITLE ",StringComparison.OrdinalIgnoreCase))
            {
                string? value=Clean(line[6..]);
                if(inTrack)title=value;else if(!seenFile)album=value;
            }
            else if(line.StartsWith("PERFORMER ",StringComparison.OrdinalIgnoreCase))
            {
                string? value=Clean(line[10..]);
                if(inTrack)artist=value;else if(!seenFile)albumArtist=value;
            }
            else if(selected && inTrack)
            {
                var index=IndexLine.Match(line);
                if(!index.Success)continue;
                long minute=int.Parse(index.Groups["minutes"].Value,CultureInfo.InvariantCulture);
                int seconds=int.Parse(index.Groups["seconds"].Value,CultureInfo.InvariantCulture);
                int frames=int.Parse(index.Groups["frames"].Value,CultureInfo.InvariantCulture);
                long position=minute*60000+seconds*1000+(long)Math.Round(frames*1000d/75d);
                if(seconds>=60 || frames>=75 || position>604800000 || duration.HasValue && position>=duration.Value ||
                    chapters.Count>0 && position<=chapters[^1].StartMs || chapters.Count>=4096)
                    throw new FormatException(I18n.Diagnostic("Invalid CUE chapter time.", "55c5305ec6f1"));
                string name=title??"Title "+number;
                if(artist!=null && artist!=albumArtist)name=artist+" · "+name;
                chapters.Add(new(number,name,(int)position,null,"cue"));
                inTrack=false;
            }
        }
        if(chapters.Count==0)return null;
        for(int index=0;index<chapters.Count;index++)
            chapters[index]=chapters[index] with{EndMs=index+1<chapters.Count?chapters[index+1].StartMs:duration};
        return new(duration,chapters.ToArray(),album,albumArtist,album,null,null);
    }
    private static string? Clean(string value)=>TvLibrary.Title(value.Trim().Trim('"'),180) is {Length:>0} text?text:null;
}
