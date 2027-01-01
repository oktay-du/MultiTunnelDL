using System.Globalization;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed partial class DaapLibraryServer
{
    private sealed record SonicLyricLine(string Text,long? Start=null);
    private sealed record SonicLyricText(bool Synced,int Offset,SonicLyricLine[] Lines);
    private static readonly Regex LyricTime=new(@"^\[([0-9]{1,4}):([0-5][0-9])(?:\.([0-9]{1,3}))?\]",RegexOptions.CultureInvariant);
    private static readonly Regex LyricOffset=new(@"^\[offset:([+-]?[0-9]{1,9})\]$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    private static SonicLyricText DecodeLyrics(string source)
    {
        var original=source.Replace("\r\n","\n").Replace('\r','\n').Split('\n').Take(4096).ToArray();
        var timed=new List<SonicLyricLine>();int offset=0,total=0;
        foreach(string line in original)
        {
            var tag=LyricOffset.Match(line.Trim());
            if(tag.Success)
            {
                if(int.TryParse(tag.Groups[1].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))
                    offset=Math.Clamp(value,-604800000,604800000);
                continue;
            }
            string rest=line;var starts=new List<long>();
            for(int stamps=0;stamps<32;stamps++)
            {
                var timestamp=LyricTime.Match(rest);
                if(!timestamp.Success)break;
                int minutes=int.Parse(timestamp.Groups[1].Value,CultureInfo.InvariantCulture);
                int seconds=int.Parse(timestamp.Groups[2].Value,CultureInfo.InvariantCulture);
                string fraction=timestamp.Groups[3].Value.PadRight(3,'0');
                long position=minutes*60000L+seconds*1000L+int.Parse(fraction,CultureInfo.InvariantCulture);
                if(position<=604800000)starts.Add(position);
                rest=rest[timestamp.Length..];
            }
            if(rest.Length>4096)rest=rest[..4096];
            foreach(long start in starts)
            {
                if(timed.Count>=4096||total+rest.Length>65536)break;
                timed.Add(new(rest,start));total+=rest.Length;
            }
            if(timed.Count>=4096)break;
        }
        if(timed.Count>0)return new(true,offset,timed.OrderBy(line=>line.Start).ToArray());
        return new(false,0,original.Select(value=>new SonicLyricLine(value.Length>4096?value[..4096]:value)).ToArray());
    }
    private Dictionary<string,object?> SonicLyricsById(SonicCatalog catalog,string id)
    {
        var track=catalog.Track(id)??throw new SonicError(70,"Song not found");
        var asset=catalog.Source.Assets.FirstOrDefault(item=>item.Track.Id==track.Id);
        var result=Array.Empty<Dictionary<string,object?>>();
        if(review.SubsonicLyrics&&asset?.Lyrics is {Length:>0} sources)
        {
            result=sources.Select(source=>
            {
                var lyrics=DecodeLyrics(source.Text);
                return SonicMap(("displayTitle",track.Title),("displayArtist",track.Artist),("lang",source.Language),
                    ("offset",lyrics.Offset),("synced",lyrics.Synced),
                    ("line",lyrics.Lines.Select(line=>SonicMap(("start",line.Start),("value",line.Text))).ToArray()));
            }).ToArray();
        }
        return SonicMap(("lyricsList",SonicMap(("structuredLyrics",result))));
    }
    private Dictionary<string,object?> SonicLegacyLyrics(SonicCatalog catalog,Request request)
    {
        string artist=SonicRequired(request,"artist"),title=SonicRequired(request,"title");
        var asset=review.SubsonicLyrics?catalog.Source.Assets.FirstOrDefault(item=>
            item.Lyrics!=null&&string.Equals(item.Track.Artist??catalog.Artist(item.Track).Name,artist,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(item.Track.Title,title,StringComparison.OrdinalIgnoreCase)):null;
        if(asset?.Lyrics is not {Length:>0} sources)return SonicMap(("lyrics",SonicMap()));
        var lyrics=DecodeLyrics(sources[0].Text);
        return SonicMap(("lyrics",SonicMap(("artist",asset.Track.Artist??catalog.Artist(asset.Track).Name),("title",asset.Track.Title),
            ("value",string.Join("\n",lyrics.Lines.Select(line=>line.Text))))));
    }
}
