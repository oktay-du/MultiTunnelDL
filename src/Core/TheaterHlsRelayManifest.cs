using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static class TheaterHlsRelayManifest
{
    internal const int MaximumBytes=2*1024*1024;
    private static readonly Regex Attribute=new("(?:^|,)([A-Z0-9-]+)=(?:\"([^\"]*)\"|([^,]+))",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    private static readonly HashSet<string> NumericTags=new(StringComparer.Ordinal)
    {
        "#EXT-X-VERSION","#EXT-X-TARGETDURATION","#EXT-X-MEDIA-SEQUENCE","#EXT-X-DISCONTINUITY-SEQUENCE",
        "#EXT-X-BYTERANGE","#EXT-X-BITRATE"
    };
    private static readonly HashSet<string> SignalTags=new(StringComparer.Ordinal)
    {
        "#EXT-X-DISCONTINUITY","#EXT-X-ENDLIST","#EXT-X-INDEPENDENT-SEGMENTS","#EXT-X-I-FRAMES-ONLY","#EXT-X-GAP"
    };
    private static readonly HashSet<string> AttributeTags=new(StringComparer.Ordinal)
    {
        "#EXT-X-STREAM-INF","#EXT-X-MEDIA","#EXT-X-I-FRAME-STREAM-INF","#EXT-X-KEY","#EXT-X-SESSION-KEY",
        "#EXT-X-MAP","#EXT-X-START","#EXT-X-PART-INF","#EXT-X-PART","#EXT-X-PRELOAD-HINT","#EXT-X-RENDITION-REPORT"
    };
    internal static byte[] Rewrite(byte[] bytes,Uri origin,Func<Uri,string,string> register,int maximumHeight=1080,
        string? audioLanguage=null,IReadOnlyList<string>? preferredLanguages=null,bool preferAudioDescription=false,bool preferEnhancedSpeech=false)
    {
        if(bytes.Length>MaximumBytes)throw new IOException(I18n.Diagnostic("HLS list is too big.", "ef069fcc65bc"));
        string value=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
        var lines=value.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length is <2 or >20000 || lines[0]!="#EXTM3U" || !PlaylistReader.IsHls(lines))
            throw new IOException(I18n.Diagnostic("No valid HLS playlist.", "827878fa7499"));
        var result=new StringBuilder("#EXTM3U\n",Math.Min(value.Length,MaximumBytes));
        var preferredAudio=new Dictionary<string,string>(StringComparer.Ordinal);
        var languages=audioLanguage!=null?new[]{TvLibrary.Code(audioLanguage)}:preferredLanguages?.Select(TvLibrary.Code).ToArray()??[];
        if(languages.Length>0)
        {
            var ranks=new Dictionary<string,(int Language,int Description,int Speech,int Default)>(StringComparer.Ordinal);
            foreach(var line in lines.Where(line=>line.StartsWith("#EXT-X-MEDIA:",StringComparison.Ordinal)))
            {
                var attributes=ReadAttributes(line[(line.IndexOf(':')+1)..]);
                string? group=Get(attributes,"GROUP-ID"),name=Get(attributes,"NAME");
                int rank=Array.IndexOf(languages,TvLibrary.Code(Get(attributes,"LANGUAGE")));
                string characteristics=Get(attributes,"CHARACTERISTICS")??"";
                var score=(Language:rank,Description:preferAudioDescription && !characteristics.Contains("public.accessibility.describes-video",StringComparison.Ordinal)?1:0,
                    Speech:preferEnhancedSpeech && !characteristics.Contains("public.accessibility.enhances-speech-intelligibility",StringComparison.Ordinal)?1:0,
                    Default:Get(attributes,"DEFAULT")=="YES"?0:1);
                if(Get(attributes,"TYPE")=="AUDIO" && group!=null && name!=null && rank>=0 &&
                    (!ranks.TryGetValue(group,out var known) || score.CompareTo(known)<0))
                {preferredAudio[group]=name;ranks[group]=score;}
            }
            if(audioLanguage!=null && lines.Any(line=>line.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal)) &&
                lines.Any(line=>line.StartsWith("#EXT-X-MEDIA:",StringComparison.Ordinal) && line.Contains("TYPE=AUDIO",StringComparison.Ordinal)) &&
                preferredAudio.Count==0)throw new FormatException(I18n.Diagnostic("The language chosen is not available in the HLS audio track selection.", "16a3bc16a598"));
        }
        bool AudioIncluded(string line)
        {
            if(audioLanguage==null || preferredAudio.Count==0 || !line.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal))return true;
            var group=Get(ReadAttributes(line[(line.IndexOf(':')+1)..]),"AUDIO");
            return group!=null && preferredAudio.ContainsKey(group);
        }
        var variants=lines.Where(line=>line.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal) && AudioIncluded(line)).ToArray();
        int[] heights=variants.Select(Height).Where(height=>height>0).ToArray();
        int? ceiling=maximumHeight>0 && heights.Length>0?
            heights.Any(height=>height<=maximumHeight)?maximumHeight:heights.Min():null;
        bool Included(string line)=>AudioIncluded(line) && (ceiling==null || Height(line) is int height && height>0 && height<=ceiling);
        if(lines.Any(line=>line.StartsWith("#EXT-X-STREAM-INF:",StringComparison.Ordinal)) && variants.Length==0)
            throw new FormatException(I18n.Diagnostic("The HLS variants do not contain a suitable soundtrack.", "cd9410b55b3e"));
        bool variant=false,skipVariant=false;
        foreach(string line in lines.Skip(1))
        {
            if(line.Length>16384 || line.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Invalid HLS list entry.", "ef6ebce59d0d"));
            if(!line.StartsWith('#'))
            {
                if(!skipVariant)result.Append(Location(line,origin,variant?"manifest":"media",register)).Append('\n');
                variant=false;skipVariant=false;continue;
            }
            int colon=line.IndexOf(':');
            string tag=colon<0?line:line[..colon];
            string body=colon<0?"":line[(colon+1)..];
            if(tag is "#EXT-X-DEFINE" or "#EXT-X-CONTENT-STEERING" or "#EXT-X-SKIP")
                throw new IOException(I18n.Diagnostic("The HLS list uses a not yet supported dynamic address format.", "6df912561a68"));
            if(tag=="#EXT-X-STREAM-INF")
            {
                if(variant)throw new IOException(I18n.Diagnostic("Incomplete HLS variant list.", "e9de9b585a63"));
                variant=true;skipVariant=!Included(line);
                if(skipVariant)continue;
            }
            if(tag=="#EXT-X-I-FRAME-STREAM-INF" && !Included(line))continue;
            if(tag=="#EXT-X-RENDITION-REPORT")continue;
            if(AttributeTags.Contains(tag))
            {
                result.Append(tag).Append(':').Append(RewriteAttributes(tag,body,origin,register,preferredAudio)).Append('\n');
            }
            else if(tag=="#EXTINF")
            {
                string duration=body.Split(',',2)[0];
                if(!double.TryParse(duration,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double seconds) ||
                    !double.IsFinite(seconds) || seconds<0 || seconds>86400)throw new IOException(I18n.Diagnostic("Invalid HLS segment duration.", "5146f0eac4e0"));
                result.Append(tag).Append(':').Append(duration).Append(",\n");
            }
            else if(NumericTags.Contains(tag))
            {
                if(body.Length is <1 or >80 || !body.All(c=>char.IsAsciiDigit(c) || c=='@'))
                    throw new IOException(I18n.Diagnostic("Invalid HLS time or range.", "ccf592990fb1"));
                result.Append(line).Append('\n');
            }
            else if(SignalTags.Contains(tag) && body=="")result.Append(tag).Append('\n');
            else if(tag=="#EXT-X-PROGRAM-DATE-TIME")
            {
                if(!DateTimeOffset.TryParse(body,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                    throw new IOException(I18n.Diagnostic("Invalid HLS program time.", "41371488a210"));
                result.Append(tag).Append(':').Append(time.ToString("O",CultureInfo.InvariantCulture)).Append('\n');
            }
            else if(tag=="#EXT-X-PLAYLIST-TYPE" && body is ("VOD" or "EVENT"))result.Append(line).Append('\n');
            // Comments, externally referenced session metadata and unsupported optional hints
            // are omitted; no input URI is returned in the resulting playlist.
            if(result.Length>MaximumBytes)throw new IOException(I18n.Diagnostic("The local HLS list is too large.", "a18e1da2d8ba"));
        }
        if(variant)throw new IOException(I18n.Diagnostic("Incomplete HLS variant list.", "e9de9b585a63"));
        return Encoding.UTF8.GetBytes(result.ToString());
    }
    private static int Height(string line)
    {
        var attrs=ReadAttributes(line[(line.IndexOf(':')+1)..]);
        var resolution=Get(attrs,"RESOLUTION")?.Split('x');
        return resolution is {Length:2} && int.TryParse(resolution[1],NumberStyles.None,CultureInfo.InvariantCulture,out int height)?
            height:0;
    }
    private static string? Get(List<(string Name,string Value,bool Quoted)> attributes,string name)=>
        attributes.FirstOrDefault(x=>x.Name==name).Value;
    private static List<(string Name,string Value,bool Quoted)> ReadAttributes(string text)
    {
        var parsed=new List<(string Name,string Value,bool Quoted)>();
        var unique=new HashSet<string>(StringComparer.Ordinal);
        int consumed=0;
        foreach(Match match in Attribute.Matches(text))
        {
            string name=match.Groups[1].Value;
            bool quoted=match.Groups[2].Success;
            string value=quoted?match.Groups[2].Value:match.Groups[3].Value;
            if(match.Index!=consumed || !unique.Add(name) || value.Length>8192)
                throw new IOException(I18n.Diagnostic("Invalid HLS attributes.", "8701eceac0be"));
            parsed.Add((name,value,quoted));consumed+=match.Length;
        }
        if(consumed!=text.Length || parsed.Count==0)throw new IOException(I18n.Diagnostic("Invalid HLS attributes.", "8701eceac0be"));
        return parsed;
    }
    private static string RewriteAttributes(string tag,string text,Uri origin,Func<Uri,string,string> register,
        IReadOnlyDictionary<string,string> preferredAudio)
    {
        var parsed=ReadAttributes(text);
        string? Value(string name)=>Get(parsed,name);
        bool key=tag is "#EXT-X-KEY" or "#EXT-X-SESSION-KEY";
        if(key && (Value("METHOD") is not ("NONE" or "AES-128") ||
            Value("KEYFORMAT") is not (null or "identity") || Value("METHOD")=="AES-128" && Value("URI")==null))
            throw new IOException(I18n.Diagnostic("This HLS key method cannot be transferred to the local recipient.", "861f9063c368"));
        string kind=tag switch
        {
            "#EXT-X-MEDIA" or "#EXT-X-I-FRAME-STREAM-INF" or "#EXT-X-RENDITION-REPORT"=>"manifest",
            "#EXT-X-KEY" or "#EXT-X-SESSION-KEY"=>"key",
            _=>"media"
        };
        var output=new List<string>();
        bool? audioDefault=tag=="#EXT-X-MEDIA" && Value("TYPE")=="AUDIO" && Value("GROUP-ID") is {} group &&
            preferredAudio.TryGetValue(group,out var preferred)?preferred==Value("NAME"):null;
        foreach(var attribute in parsed)
        {
            if(audioDefault.HasValue && attribute.Name=="DEFAULT")continue;
            if(audioDefault==true && attribute.Name=="AUTOSELECT")continue;
            if(attribute.Name=="URI")
            {
                if(!attribute.Quoted)throw new IOException(I18n.Diagnostic("Invalid HLS reference.", "b64645834e4b"));
                output.Add("URI=\""+Location(attribute.Value,origin,kind,register)+"\"");continue;
            }
            if(attribute.Name.EndsWith("URI",StringComparison.Ordinal) || attribute.Value.Contains("://",StringComparison.Ordinal) ||
                attribute.Value.Contains("{$",StringComparison.Ordinal))
                throw new IOException(I18n.Diagnostic("Unsupported HLS address.", "2b4d69420514"));
            output.Add(attribute.Name+"="+(attribute.Quoted?"\""+attribute.Value+"\"":attribute.Value));
        }
        if(audioDefault.HasValue)output.Add("DEFAULT="+(audioDefault.Value?"YES":"NO"));
        if(audioDefault==true)output.Add("AUTOSELECT=YES");
        return string.Join(',',output);
    }
    private static string Location(string value,Uri origin,string kind,Func<Uri,string,string> register)
    {
        if(value.Contains("{$",StringComparison.Ordinal) || !Uri.TryCreate(origin,value,out var target) ||
            !TvLibrary.PublicMedia(target.AbsoluteUri,out var address) || origin.Scheme=="https" && address.Scheme!="https")
            throw new IOException(I18n.Diagnostic("The HLS reference requires a permissible Internet address.", "6420609787d6"));
        return register(address,kind);
    }
}
