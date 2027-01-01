using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public static partial class TvLibrary
{
    internal static IEnumerable<string> ProgrammeTitles(TvProgramme programme)=>
        new[]{programme.Title}.Concat((programme.AlternateTitles??"").Split('\n',StringSplitOptions.RemoveEmptyEntries))
            .Where(title=>!string.IsNullOrWhiteSpace(title)).Distinct(StringComparer.OrdinalIgnoreCase);

    // Only recognize identifiers whose namespace and scope are documented.
    // An identifier from an arbitrary list must not silently merge two events.
    private static string? ProgrammeIdentifier(string system,string value)
    {
        string key=system.Trim().ToLowerInvariant();
        value=value.Trim();
        return key switch
        {
            "dd_progid" when Regex.IsMatch(value,@"^(EP|MV|SP)\d{8,12}(?:\.\d{4})?$",RegexOptions.CultureInvariant)=>
                "dd:"+value.Replace(".",""),
            "themoviedb.org" when Regex.IsMatch(value,@"^movie/[1-9]\d{0,11}$",RegexOptions.CultureInvariant)=>"tmdb:"+value,
            "thetvdb.com" when Regex.IsMatch(value,@"^episode/[1-9]\d{0,11}$",RegexOptions.CultureInvariant)=>"tvdb:"+value,
            "imdb.com" when Regex.IsMatch(value,@"^title/tt\d{5,12}$",RegexOptions.CultureInvariant)=>"imdb:"+value,
            _=>null
        };
    }
    private static IEnumerable<string> ProgrammeKeys(TvProgramme programme)
    {
        foreach(string key in (programme.ProgrammeIdentifiers??"").Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            // IMDb may identify a whole series. Only a feature-length movie may
            // use it on its own for exact programme identity.
            if(key.StartsWith("imdb:",StringComparison.Ordinal) &&
                (programme.Episode!=null || !Regex.IsMatch(programme.Category,@"(?i)\b(?:movie|film\w*|spielfilm|kino|cinema)\b")))
                continue;
            if(key.StartsWith("dd:",StringComparison.Ordinal) || key.StartsWith("tvdb:",StringComparison.Ordinal) ||
                key.StartsWith("tmdb:",StringComparison.Ordinal) || key.StartsWith("imdb:",StringComparison.Ordinal))
                yield return key;
        }
    }
    private static string TeamName(string value)
    {
        value=Regex.Replace(value,@"(?i)\b(?:live|hd|uhd|direkt|canlı|en vivo|en direct)\b","");
        var normalized=new StringBuilder();
        foreach(char character in value.Normalize(NormalizationForm.FormD))
            if(CharUnicodeInfo.GetUnicodeCategory(character)!=UnicodeCategory.NonSpacingMark)
                normalized.Append(character=='ı'?'i':character);
        return Words(normalized.ToString());
    }
    internal static string[] EventKeys(TvStation station,TvProgramme programme,IReadOnlyDictionary<string,string>? groups=null)
    {
        var keys=new HashSet<string>(StringComparer.Ordinal){EventName(station,programme)};
        foreach(string identifier in ProgrammeKeys(programme))keys.Add("id:"+identifier);
        if(groups is {Count:>0} && groups.TryGetValue(EventFingerprint(new(station,programme)),out var group))
            keys.Add("manual:"+group);
        foreach(string title in ProgrammeTitles(programme).Skip(1))
        {
            var translated=programme with{Title=title,AlternateTitles=null};
            keys.Add(EventName(station,translated));
        }
        return keys.ToArray();
    }
    private static bool DifferentProgrammeIds(TvProgramme first,TvProgramme second)
        =>DifferentProgrammeIds(ProgrammeKeys(first).ToArray(),ProgrammeKeys(second).ToArray());
    private static bool DifferentProgrammeIds(string[] left,string[] right)
    {
        foreach(string key in left)
        {
            string prefix=key[..(key.IndexOf(':')+1)];
            var comparable=right.Where(x=>x.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
            if(comparable.Length>0 && !left.Any(x=>x.StartsWith(prefix,StringComparison.Ordinal) && comparable.Contains(x)))return true;
        }
        return false;
    }
}
