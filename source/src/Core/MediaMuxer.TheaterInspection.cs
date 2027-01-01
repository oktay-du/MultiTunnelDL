using System.Text.Json;
using System.Globalization;

namespace MultiTunnelDL.Core;

internal static partial class MediaMuxer
{
    internal sealed record EmbeddedLyric(string Language,string Text,bool SyncedTag);
    internal sealed record TheaterProbe(string? Container,double? Seconds,TheaterMediaStream[] Streams,bool CanConvert,
        long? Bitrate=null,Dictionary<string,string>? Tags=null,EmbeddedLyric[]? Lyrics=null);
    internal static async Task<TheaterProbe?> InspectTheaterFile(string? ffmpeg,string file,CancellationToken token,bool includeLyrics=false)
    {
        string? probe=RecordingProbe(ffmpeg);
        if(probe==null)return null;
        using var document=await ProbeRecording(probe,file,false,token,detailed:true,lyrics:includeLyrics).ConfigureAwait(false);
        var root=document.RootElement;
        if(!root.TryGetProperty("streams",out var rows) || rows.ValueKind!=JsonValueKind.Array || rows.GetArrayLength()>256)
            throw new IOException(I18n.Diagnostic("The media traces could not be fully checked.", "dbb34b5d3779"));
        var streams=new List<TheaterMediaStream>();
        foreach(var row in rows.EnumerateArray())
        {
            if(!row.TryGetProperty("index",out var index) || !index.TryGetInt32(out int id) || id is <0 or >4096 ||
                !row.TryGetProperty("codec_name",out var codec) || codec.ValueKind!=JsonValueKind.String ||
                TrackType(row) is not ("video" or "audio" or "subtitle") || streams.Any(stream=>stream.Index==id))continue;
            string kind=TrackType(row)!;
            string name=TvLibrary.Title(codec.GetString(),80).ToLowerInvariant();
            if(name=="")continue;
            streams.Add(new(id,kind,name,
                Number(row,"width",32768),Number(row,"height",32768),Number(row,"channels",128),
                TrackLanguage(row) is {Length:>0} language?language:null,TrackDisposition(row,"default"),
                TrackDisposition(row,"attached_pic"),TrackDisposition(row,"hearing_impaired"),
                TrackDisposition(row,"visual_impaired") || TrackDisposition(row,"descriptions"),TrackDisposition(row,"forced"),
                FieldText(row,"color_transfer"),FieldText(row,"color_primaries"),FieldText(row,"pix_fmt"),
                Rate(row), (int?)PositiveNumber(row,"sample_rate",768000),PositiveNumber(row,"bit_rate",10_000_000_000),
                FieldText(row,"channel_layout"),FieldText(row,"profile"),
                (int?)(PositiveNumber(row,"bits_per_raw_sample",128)??PositiveNumber(row,"bits_per_sample",128)),
                row.TryGetProperty("tags",out var trackTags)?FieldText(trackTags,"title"):null));
        }
        if(streams.Count==0)throw new IOException(I18n.Diagnostic("No supported media or image track found.", "e0bcb905746e"));
        string? container=root.TryGetProperty("format",out var format) && format.TryGetProperty("format_name",out var field)?
            TvLibrary.Title(field.GetString(),100):null;
        bool convert=false;
        try{convert=LocalExecutable(ffmpeg).Length!=0;}
        catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){}
        var tags=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var lyrics=new Dictionary<string,EmbeddedLyric>(StringComparer.Ordinal);
        if(format.ValueKind==JsonValueKind.Object&&format.TryGetProperty("tags",out var fields)&&fields.ValueKind==JsonValueKind.Object)
            foreach(var property in fields.EnumerateObject())
            {
                if(includeLyrics&&ReadLyricTag(property,lyrics))continue;
                if(property.Name.ToLowerInvariant() is not ("title" or "album" or "artist" or "album_artist" or "genre" or "date" or "track" or "disc" or "composer")||
                    property.Value.ValueKind!=JsonValueKind.String)continue;
                string value=TvLibrary.Title(property.Value.GetString(),240);
                if(value!="")tags[property.Name.ToLowerInvariant()]=value;
            }
        if(includeLyrics)
            foreach(var row in rows.EnumerateArray())
                if(FieldText(row,"codec_type")=="audio"&&row.TryGetProperty("tags",out var audioTags)&&audioTags.ValueKind==JsonValueKind.Object)
                    foreach(var property in audioTags.EnumerateObject())ReadLyricTag(property,lyrics);
        return new(container,Duration(root),streams.ToArray(),convert,
            format.ValueKind==JsonValueKind.Object?PositiveNumber(format,"bit_rate",10_000_000_000):null,tags,
            lyrics.Count==0?null:lyrics.Values.ToArray());
    }
    private static bool ReadLyricTag(JsonProperty property,Dictionary<string,EmbeddedLyric> lyrics)
    {
        string[] parts=property.Name.ToLowerInvariant().Split('-',2);
        string tag=parts[0];
        if(tag is not ("lyrics" or "unsyncedlyrics" or "unsynced_lyrics" or "syncedlyrics" or "synced_lyrics"))
            return false;
        if(property.Value.ValueKind!=JsonValueKind.String||property.Value.GetString() is not {Length:>0 and <=65536} text)
            return true;
        string language="xxx";
        if(parts.Length==2&&parts[1].All(char.IsAsciiLetter))
        {
            if(parts[1].Length==3)language=parts[1];
            else if(parts[1].Length==2)
                try{language=CultureInfo.GetCultureInfo(parts[1]).ThreeLetterISOLanguageName;}
                catch(CultureNotFoundException){}
        }
        string clean=new(text.Where(ch=>!char.IsControl(ch)||ch is '\r' or '\n' or '\t').ToArray());
        bool synced=tag.StartsWith("synced",StringComparison.Ordinal);
        if(!string.IsNullOrWhiteSpace(clean))
        {
            if(lyrics.TryGetValue(language,out var existing))
            {
                if(synced&&!existing.SyncedTag)lyrics[language]=new(language,clean,true);
            }
            else if(lyrics.Count<8)lyrics.Add(language,new(language,clean,synced));
        }
        return true;
    }
    private static long? PositiveNumber(JsonElement row,string key,long maximum)
    {
        if(!row.TryGetProperty(key,out var field))return null;
        long value;
        bool valid=field.ValueKind==JsonValueKind.Number?field.TryGetInt64(out value):
            long.TryParse(field.ValueKind==JsonValueKind.String?field.GetString():null,NumberStyles.Integer,CultureInfo.InvariantCulture,out value);
        return valid&&value>0&&value<=maximum?value:null;
    }
    private static double? Rate(JsonElement row)
    {
        var parts=FieldText(row,"avg_frame_rate")?.Split('/');
        if(parts is not [var numerator,var denominator]||
            !double.TryParse(numerator,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)||
            !double.TryParse(denominator,NumberStyles.Float,CultureInfo.InvariantCulture,out double d)||d<=0)return null;
        double rate=n/d;
        return double.IsFinite(rate)&&rate>0&&rate<=1000?rate:null;
    }
    private static int? Number(JsonElement row,string name,int maximum)=>
        row.TryGetProperty(name,out var field) && field.ValueKind==JsonValueKind.Number && field.TryGetInt32(out int value) &&
        value>0 && value<=maximum?value:null;
    private static string? FieldText(JsonElement row,string name)=>
        row.TryGetProperty(name,out var field) && field.ValueKind==JsonValueKind.String &&
        TvLibrary.Title(field.GetString(),80) is {Length:>0} text?text:null;
}
