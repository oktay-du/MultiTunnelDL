using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed class SyncthingIgnore
{
    internal sealed record Decision(bool Ignored=false,bool Deletable=false);
    private sealed record Rule(Regex Pattern,Decision Result);
    private sealed record Stamp(string Path,long Bytes,long Modified,bool Missing=false);
    private readonly List<Rule> rules=[];
    private readonly List<Stamp> stamps=[];
    private readonly string root;
    private readonly HashSet<string> visited=new(StringComparer.OrdinalIgnoreCase);
    private int totalBytes;
    internal string Revision{get;private set;}="";
    internal int Count=>rules.Count;
    internal bool HasIncludes=>rules.Any(rule=>!rule.Result.Ignored);
    private SyncthingIgnore(string root)=>this.root=root;
    internal static SyncthingIgnore Load(string root)
    {
        var result=new SyncthingIgnore(root);
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        result.Read(Path.Combine(root,".stignore"),digest,0,true);
        result.Revision=Convert.ToHexStringLower(digest.GetHashAndReset());return result;
    }
    private void Read(string file,IncrementalHash digest,int depth,bool optional)
    {
        string absolute=Path.GetFullPath(file);
        if(!absolute.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
            depth>8||visited.Count>=32||!visited.Add(absolute))
            throw new FormatException(I18n.Diagnostic("Invalid or repeated syncthing exclusion file.", "f1be5c767ef9"));
        if(!File.Exists(absolute))
        {
            if(!optional||Directory.Exists(absolute))throw new IOException(I18n.Diagnostic("An integrated syncthing exclusion file is missing.", "0eeba975a0e1"));
            stamps.Add(new(absolute,0,0,true));return;
        }
        using var input=LocalShareFiles.Open(absolute,true);
        if(input.Length>65536||totalBytes+input.Length>262144)throw new IOException(I18n.Diagnostic("Syncthing exclusion files are too large.", "59595c5b7f85"));
        long modified=File.GetLastWriteTimeUtc(input.Name).Ticks;
        byte[] data=new byte[(int)input.Length];input.ReadExactly(data);
        stamps.Add(new(absolute,data.Length,modified));
        totalBytes+=data.Length;
        digest.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root,absolute)+"\0"));
        digest.AppendData(SHA256.HashData(data));
        string text;
        try{text=new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF');}
        catch(DecoderFallbackException error){throw new FormatException(I18n.Diagnostic("Syncthing exclusion file is not a valid UTF-8.", "f8832282a2c1"),error);}
        char escape='|';bool escapeSpecified=false,patternsSeen=false;
        foreach(string raw in text.Split('\n'))
        {
            string line=raw.Trim().Normalize(NormalizationForm.FormC);
            if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal))continue;
            if(line.StartsWith("#escape",StringComparison.Ordinal))
            {
                var definition=line[7..].Trim();
                string character=definition.StartsWith('=')?definition[1..].Trim():"";
                if(escapeSpecified||patternsSeen||character.Length!=1)
                    throw new FormatException(I18n.Diagnostic("Invalid #escape rule in Syncthing exclusion file.", "56b543cee3e0"));
                escape=character[0];escapeSpecified=true;continue;
            }
            if(line.StartsWith("#include ",StringComparison.Ordinal))
            {
                string relative=line[9..].Trim();
                if(relative.Length==0||Path.IsPathRooted(relative)||relative.Any(char.IsControl))
                    throw new FormatException(I18n.Diagnostic("Syncthing exclusion files must be in the selected folder.", "2220eb9b24d4"));
                Read(Path.Combine(Path.GetDirectoryName(absolute)!,relative),digest,depth+1,false);continue;
            }
            if(line.Length>1024||line.Any(char.IsControl)||rules.Count>=1024)
                throw new FormatException(I18n.Diagnostic("Too many or too long syncthing exclusion rules.", "38d36412e4ed"));
            patternsSeen=true;
            if(escape!='\\')line=line.Replace('\\','/');
            bool ignored=true,deletable=false,negationSeen=false,deleteSeen=false,caseSeen=false;
            while(true)
            {
                if(line.StartsWith('!')&&!negationSeen){ignored=false;negationSeen=true;line=line[1..];}
                else if(line.StartsWith("(?i)",StringComparison.Ordinal)&&!caseSeen){caseSeen=true;line=line[4..];}
                else if(line.StartsWith("(?d)",StringComparison.Ordinal)&&!deleteSeen){deletable=true;deleteSeen=true;line=line[4..];}
                else break;
            }
            if(line.Length==0)throw new FormatException(I18n.Diagnostic("Syncthing exclusion pattern is missing.", "ada972af2146"));
            bool rooted=line.StartsWith('/');
            if(rooted)line=line[1..];
            if(line.Length==0)throw new FormatException(I18n.Diagnostic("Invalid syncthing exclusion pattern.", "828c00fc8c83"));
            var decision=new Decision(ignored,deletable&&ignored);
            if(line.EndsWith("/**",StringComparison.Ordinal))Add(line,rooted,escape,decision);
            else if(line.EndsWith('/'))Add(line+"**",rooted,escape,decision);
            else{Add(line,rooted,escape,decision);Add(line+"/**",rooted,escape,decision);}
        }
    }
    private void Add(string glob,bool rooted,char escape,Decision decision)
    {
        string body=Glob(glob,escape);
        string expression=rooted?"\\A"+body+"\\z":"\\A(?:.*/)?"+body+"\\z";
        if(!rooted&&glob.StartsWith("**/",StringComparison.Ordinal)&&glob.Length>3)
            expression="\\A(?:"+body+"|"+Glob(glob[3..],escape)+")\\z";
        try{rules.Add(new(new Regex(expression,RegexOptions.CultureInvariant|RegexOptions.IgnoreCase|RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(100)),decision));}
        catch(Exception error)when(error is ArgumentException or NotSupportedException){throw new FormatException(I18n.Diagnostic("Invalid syncthing exclusion pattern.", "828c00fc8c83"),error);}
    }
    private static string Glob(string glob,char escape)
    {
        var regex=new StringBuilder();int depth=0;
        for(int index=0;index<glob.Length;index++)
        {
            char value=glob[index];
            if(value==escape)
            {
                if(++index>=glob.Length)throw new FormatException(I18n.Diagnostic("Incomplete syncthing escape sign.", "4bc18abd6c89"));
                regex.Append(Regex.Escape(glob[index].ToString()));continue;
            }
            switch(value)
            {
                case '*':
                    if(index+1<glob.Length&&glob[index+1]=='*'){regex.Append(".*");index++;}
                    else regex.Append("[^/]*");
                    break;
                case '?':regex.Append("[^/]");break;
                case '{':
                    if(++depth>8)throw new FormatException(I18n.Diagnostic("Syncthing pattern is too deeply nested.", "3d7ed660f08f"));
                    regex.Append("(?:");break;
                case '}':
                    if(depth--<=0)throw new FormatException(I18n.Diagnostic("Invalid Syncthing pattern alternative.", "506f4b3ac650"));
                    regex.Append(')');break;
                case ',' when depth>0:regex.Append('|');break;
                case '[':
                    int close=index+1;while(close<glob.Length&&glob[close]!=']')close++;
                    if(close>=glob.Length||close==index+1)throw new FormatException(I18n.Diagnostic("Invalid Syncthing character class.", "29719fa42c54"));
                    string chars=glob[(index+1)..close];bool negated=chars.StartsWith('!');
                    if(negated)chars=chars[1..];
                    if(chars.Length==0||chars.Any(c=>c=='/'||c=='['||c==escape||c=='^'))
                        throw new FormatException(I18n.Diagnostic("Invalid Syncthing character class.", "29719fa42c54"));
                    regex.Append(negated?"[^/":"[");
                    foreach(char c in chars)regex.Append(c=='\\'?"\\\\":c.ToString());
                    regex.Append(']');index=close;break;
                case ']':throw new FormatException("Invalid Syncthing character class.");
                default:regex.Append(Regex.Escape(value.ToString()));break;
            }
        }
        if(depth!=0)throw new FormatException(I18n.Diagnostic("Incomplete syncthing pattern alternative.", "020e39f034e9"));
        return regex.ToString();
    }
    internal Decision Match(string relative)
    {
        relative=relative.Replace('\\','/').Normalize(NormalizationForm.FormC);
        if(relative.Split('/').Any(SyncthingContinuous.Reserved))return new(true,false);
        foreach(var rule in rules)if(rule.Pattern.IsMatch(relative))return rule.Result;
        return new();
    }
    internal bool Current()
    {
        foreach(var stamp in stamps)
        {
            try
            {
                if(stamp.Missing){if(File.Exists(stamp.Path)||Directory.Exists(stamp.Path))return false;continue;}
                var file=new FileInfo(stamp.Path);
                if(!file.Exists||file.Length!=stamp.Bytes||file.LastWriteTimeUtc.Ticks!=stamp.Modified||
                    (file.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){return false;}
        }
        return true;
    }
}
