using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed record TheaterReleaseInfo(string Family,string Version,string VersionKey,string Audio);

internal static class TheaterRelease
{
    private static readonly Regex VersionPattern=new(@"(?i)(?:^|[\s_.(\-])(?:v(?:ersion)?[\s._-]*|release[\s._-]*|build[\s._-]*)?(?<v>\d{1,6}(?:\.\d{1,6}){1,5}|(?:19|20)\d\d)(?=$|[^\d])");
    internal static readonly Regex Tail=new(@"(?i)(?<![\p{L}\p{N}])(?:4k|8k|uhd|[1-9]\d{2,3}[pi]|full[ ._-]?hd|blu[ ._-]?ray|x26[45]|h[ ._-]?26[45]|hevc|av1|web[ ._-]?(?:dl|rip)|b[dr]rip|hdtv|remux|aac|dts|ddp|dolby|atmos|german|ger|deutsch|english|eng|turkish|multi|dual|hdr10?|x64|x86|amd64|arm64|windows|win64|s\d{1,3}e\d+)(?![\p{L}\p{N}])");
    private static readonly Regex AudioPattern=new(@"(?i)(?<![a-z])(?:dolby[ ._-]*(?:digital(?:[ ._-]*plus)?|atmos)|atmos|truehd|dts(?:[ ._-]?(?:hd(?:[ ._-]?ma)?|x))?|ddp?|aac|e[ ._-]?ac[ ._-]?3|ac[ ._-]?3|flac|opus|mp3)(?:[ ._-]?[257]\.[01])?(?![a-z])");

    internal static TheaterReleaseInfo Describe(string name,string title,string category,string kind,SearchMedia format,
        string? productVersion=null)
    {
        var clean=Regex.Replace(name,@"(?i)\.(?:mkv|mp4|avi|m4v|mp3|flac|zip|7z|rar|exe|msi|iso|epub|pdf|torrent|nzb|cbz|apk)$","");
        bool versioned=category is ContentCategories.Games or ContentCategories.Mods or ContentCategories.Software or ContentCategories.SourceCode;
        Match versionMatch=VersionPattern.Match(clean);
        if(versioned && !versionMatch.Success)
            versionMatch=Regex.Match(clean,@"(?i)(?:^|[\s_.-])(?:v|version |build )(?<v>\d{1,8})\b");
        var cut=Tail.Match(clean);
        int stop=cut.Success?cut.Index:clean.Length;
        if(versioned && versionMatch.Success)stop=Math.Min(stop,versionMatch.Index);
        if(!versioned && format.Year is int year && clean.IndexOf(year.ToString(),StringComparison.Ordinal) is >0 and var at)
            stop=Math.Min(stop,at);
        string label=Regex.Replace(clean[..stop].ToLowerInvariant(),@"[^\p{L}\p{N}]+"," ").Trim();
        if(label.Length<2)label=title.ToLowerInvariant();
        string version=versioned?versionMatch.Groups["v"].Value:"";
        string numeric=version;
        if(versioned && !string.IsNullOrWhiteSpace(productVersion))
        {
            string supplied=TvLibrary.Title(productVersion,100);
            var number=Regex.Match(supplied,@"(?<!\d)\d{1,8}(?:\.\d{1,8}){0,5}(?!\d)");
            if(supplied!=""){version=supplied;if(number.Success)numeric=number.Value;}
        }
        string key=numeric==""?"":string.Join(".",numeric.Split('.').Take(6).Concat(Enumerable.Repeat("0",6)).Take(6).Select(x=>x.PadLeft(9,'0')))+
            (Regex.IsMatch(version,@"(?i)(?:alpha|beta|preview|nightly|rc\d*|pre-release)")?".0":".1");
        string episode=format.Season?.ToString()+"/"+string.Join(",",(format.Episodes??[]).Select(e=>$"{e.From}-{e.To}"));
        if(!versioned && format.Year!=null)label+=" "+format.Year;
        string section=category switch
        {
            ContentCategories.Unknown or ContentCategories.Movies or ContentCategories.Television=>"media",
            _ when !ContentCategories.Restricted(category) && kind is "movie" or "episode"=>"media",
            _=>category
        };
        string audio=string.Join(" ",AudioPattern.Matches(name).Select(x=>x.Value.ToUpperInvariant()).Distinct().Take(3));
        return new(section+"|"+label+"|"+episode,version,key,audio);
    }
}
