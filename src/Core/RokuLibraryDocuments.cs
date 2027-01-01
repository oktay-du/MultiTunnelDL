using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed record RokuAudioRepresentation(DaapLibraryTrack Track,string? OriginalCodec=null,bool Disabled=false);
// Roku SoundBridge RSP library documents. Only the explicitly shared
// DAAP catalog is exposed; no paths from the local disk are put in XML.
internal static class RokuLibraryDocuments
{
    private static XElement Element(string name,string? value)=>new(name,new string((value??"").Where(XmlConvert.IsXmlChar).ToArray()));
    private static byte[] Document(int records,int total,XElement? content,string? error=null)
    {
        var response=new XElement("response",new XElement("status",new XElement("errorcode",error==null?0:1),
            new XElement("errorstring",error??""),new XElement("records",records),new XElement("totalrecords",total)),content);
        return Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"+response.ToString(SaveOptions.DisableFormatting));
    }
    internal static byte[] Error(string message)=>Document(0,0,null,message);
    internal static byte[] Info(string name,int count)=>Document(0,0,new XElement("info",new XElement("count",count),
        new XElement("rsp-version","1.0"),new XElement("server-version","MultiTunnelDL"),Element("name",name)));
    internal static byte[] Databases(DaapLibraryPlaylist[] playlists)=>Document(playlists.Length,playlists.Length,
        Collection("playlists",playlists.Select(item=>new XElement("playlist",new XElement("id",item.Id),
            Element("title",item.Name),new XElement("items",item.Tracks.Length))).ToArray()));
    internal static byte[] Items(DaapLibraryTrack[] items,string? query,string? offset,string? limit,string? mode,
        Func<DaapLibraryTrack,RokuAudioRepresentation>? representation=null)
    {
        var filtered=items.Where(Filter(query)).ToArray();var page=Page(filtered,offset,limit);
        return Document(page.Length,filtered.Length,Collection("items",page.Select(track=>
            Track(representation?.Invoke(track)??new(track),mode?.ToLowerInvariant())).ToArray()));
    }
    internal static byte[] Browse(DaapLibraryTrack[] items,string category,string? query,string? offset,string? limit)
    {
        Func<DaapLibraryTrack,string?> select=Field(category);
        var values=items.Where(Filter(query)).Select(select).Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>value!)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value=>value,StringComparer.CurrentCultureIgnoreCase).ToArray();
        var page=Page(values,offset,limit);
        return Document(page.Length,values.Length,Collection("items",page.Select(value=>Element("item",value)).ToArray()));
    }
    private static XElement Collection(string name,XElement[] items)=>items.Length==0?new(name,""):new(name,items);
    private static XElement Track(RokuAudioRepresentation representation,string? mode)
    {
        var item=representation.Track;
        string codec=RokuAudioTranscode.NativeCodec(item);
        var result=new XElement("item",new XElement("id",item.Id),Element("title",item.Title),
            Element("type",item.Format),Element("codectype",codec),new XElement("disabled",representation.Disabled?1:0));
        if(representation.OriginalCodec!=null)result.Add(Element("original_codec",representation.OriginalCodec));
        if(mode=="id")return result;
        result.Add(Element("artist",item.Artist),Element("album",item.Album),new XElement("track",item.Track??0),new XElement("disc",item.Disc??0));
        if(mode=="browse")return result;
        result.Add(Element("genre",item.Genre),Element("composer",item.Composer),new XElement("year",item.Year??0),
            new XElement("song_length",item.DurationMs??0),new XElement("file_size",item.Bytes),new XElement("bitrate",item.BitrateKbps??0),
            new XElement("samplerate",item.SampleRate??0));
        return result;
    }
    private static T[] Page<T>(T[] items,string? offset,string? limit)
    {
        int start=Number(offset),count=Number(limit);
        return items.Skip(start).Take(count==0?items.Length:Math.Min(count,items.Length)).ToArray();
        static int Number(string? value)
        {
            if(string.IsNullOrEmpty(value))return 0;
            if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int number)||number<0)
                throw new FormatException(I18n.Diagnostic("Invalid RSP page area.", "d7b95459266f"));
            return number;
        }
    }
    private static Func<DaapLibraryTrack,string?> Field(string name)=>name.ToLowerInvariant() switch
    {
        "id"=>track=>track.Id.ToString(CultureInfo.InvariantCulture),"title"=>track=>track.Title,
        "artist"=>track=>track.Artist,"album"=>track=>track.Album,"genre"=>track=>track.Genre,
        "composer"=>track=>track.Composer,"year"=>track=>track.Year?.ToString(CultureInfo.InvariantCulture),
        "type"=>track=>track.Format,_=>throw new FormatException(I18n.Diagnostic("This RSP search field is not supported.", "92a59b8a919b"))
    };
    private static readonly Regex Predicate=new("\\G\\s*(?<field>[a-z_]+)\\s*(?<operator>!=|=|includes\\b)\\s*(?:\"(?<text>(?:\\\\.|[^\"\\\\])*)\"|(?<number>[0-9]+))\\s*",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static readonly Regex Connector=new("\\G\\s*(?<operator>and|or)\\b\\s*",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static Func<DaapLibraryTrack,bool> Filter(string? query)
    {
        if(string.IsNullOrWhiteSpace(query))return _=>true;
        if(query.Length>2048)throw new FormatException(I18n.Diagnostic("RSP searches too long.", "0951acf63801"));
        var groups=new List<List<Func<DaapLibraryTrack,bool>>>{new()};int position=0;
        while(position<query.Length)
        {
            var match=Predicate.Match(query,position);
            if(!match.Success)throw new FormatException(I18n.Diagnostic("Invalid RSP search expression.", "82b254585fc4"));
            var select=Field(match.Groups["field"].Value);string op=match.Groups["operator"].Value.ToLowerInvariant();
            string value=match.Groups["text"].Success?match.Groups["text"].Value.Replace("\\\"","\"",StringComparison.Ordinal)
                .Replace("\\\\","\\",StringComparison.Ordinal):match.Groups["number"].Value;
            groups[^1].Add(track=>op switch
            {
                "="=>string.Equals(select(track),value,StringComparison.OrdinalIgnoreCase),
                "!="=>!string.Equals(select(track),value,StringComparison.OrdinalIgnoreCase),
                _=>select(track)?.Contains(value,StringComparison.OrdinalIgnoreCase)==true
            });
            position+=match.Length;if(position==query.Length)break;
            var connector=Connector.Match(query,position);
            if(!connector.Success||position+connector.Length>=query.Length)throw new FormatException(I18n.Diagnostic("Invalid RSP search link.", "b8b3985b29a5"));
            if(connector.Groups["operator"].Value.Equals("or",StringComparison.OrdinalIgnoreCase))groups.Add(new());
            position+=connector.Length;
        }
        return track=>groups.Any(group=>group.All(test=>test(track)));
    }
}
