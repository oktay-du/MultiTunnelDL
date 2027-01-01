using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class DlnaContentSearch
{
    internal const string Capabilities="dc:title,upnp:class,res@protocolInfo,res@size,dc:creator,upnp:artist,upnp:album,upnp:genre,dc:date,dc:description,upnp:director";
    private readonly string input;
    private int offset,terms;
    private DlnaContentSearch(string input)=>this.input=input;
    internal static Func<DlnaLibraryEntry,bool> Parse(string criteria)
    {
        if(criteria.Length>4096)throw Invalid();
        if(criteria.Trim()=="*")return _=>true;
        var parser=new DlnaContentSearch(criteria);
        var filter=parser.Or(0);parser.White();
        if(parser.offset!=criteria.Length)throw Invalid();
        return filter;
    }
    private static FormatException Invalid()=>new("Invalid DLNA search criteria.");
    private void White(){while(offset<input.Length&&char.IsWhiteSpace(input[offset]))offset++;}
    private bool Keyword(string word)
    {
        White();
        if(!input.AsSpan(offset).StartsWith(word,StringComparison.OrdinalIgnoreCase))return false;
        int end=offset+word.Length;
        if(end<input.Length&&(char.IsLetterOrDigit(input[end])||input[end] is '_' or ':'))return false;
        offset=end;return true;
    }
    private bool Character(char value)
    {
        White();if(offset>=input.Length||input[offset]!=value)return false;
        offset++;return true;
    }
    private Func<DlnaLibraryEntry,bool> Or(int depth)
    {
        var left=And(depth);
        while(Keyword("or"))
        {
            var first=left;var right=And(depth);left=value=>first(value)||right(value);
        }
        return left;
    }
    private Func<DlnaLibraryEntry,bool> And(int depth)
    {
        var left=Term(depth);
        while(Keyword("and"))
        {
            var first=left;var right=Term(depth);left=value=>first(value)&&right(value);
        }
        return left;
    }
    private Func<DlnaLibraryEntry,bool> Term(int depth)
    {
        if(depth>8||++terms>64)throw Invalid();
        if(Character('('))
        {
            var expression=Or(depth+1);
            if(!Character(')'))throw Invalid();
            return expression;
        }
        White();int start=offset;
        while(offset<input.Length&&(char.IsAsciiLetterOrDigit(input[offset])||input[offset] is ':' or '@' or '-' or '_'))offset++;
        string field=input[start..offset];
        if(!Capabilities.Split(',').Contains(field,StringComparer.Ordinal))throw Invalid();
        string? Metadata(DlnaLibraryEntry entry)=>field switch
        {
            "dc:creator" or "upnp:artist"=>entry.Metadata?.Artist,"upnp:album"=>entry.Metadata?.Album,
            "upnp:genre"=>entry.Metadata?.Genre,"dc:date"=>entry.Metadata?.Date,"dc:description"=>entry.Metadata?.Description,
            "upnp:director"=>entry.Metadata?.Director,_=>null
        };
        if(Keyword("exists"))
        {
            bool exists=Keyword("true");
            if(!exists&&!Keyword("false"))throw Invalid();
            if(field is "dc:title" or "upnp:class" or "res@protocolInfo" or "res@size")return _=>exists;
            return entry=>(!string.IsNullOrEmpty(Metadata(entry)))==exists;
        }
        string operation="";
        foreach(string candidate in new[]{"doesNotContain","contains","derivedfrom"})
            if(Keyword(candidate)){operation=candidate;break;}
        if(operation.Length==0)
        {
            White();
            foreach(string candidate in new[]{"!=","<=",">=","=","<",">"})
                if(input.AsSpan(offset).StartsWith(candidate,StringComparison.Ordinal))
                {offset+=candidate.Length;operation=candidate;break;}
        }
        if(operation.Length==0)throw Invalid();
        string operand=Quoted();
        if(field=="res@size")
        {
            if(!long.TryParse(operand,NumberStyles.None,CultureInfo.InvariantCulture,out long bytes)||bytes<0||
                operation is not ("=" or "!=" or "<" or "<=" or ">" or ">="))throw Invalid();
            return entry=>Compare(entry.Bytes.CompareTo(bytes),operation);
        }
        if(operation=="derivedfrom"&&field!="upnp:class")throw Invalid();
        bool Match(string value)
        {
            if(operation=="contains")return value.Contains(operand,StringComparison.OrdinalIgnoreCase);
            if(operation=="doesNotContain")return !value.Contains(operand,StringComparison.OrdinalIgnoreCase);
            if(operation=="derivedfrom")return value.Equals(operand,StringComparison.OrdinalIgnoreCase)||
                value.StartsWith(operand+".",StringComparison.OrdinalIgnoreCase);
            return Compare(StringComparer.OrdinalIgnoreCase.Compare(value,operand),operation);
        }
        return field switch
        {
            "dc:title"=>entry=>Match(entry.Name),
            "upnp:class"=>entry=>Match(DlnaLibraryDocuments.Class(entry.Mime)),
            "res@protocolInfo"=>entry=>
                operation is "!=" or "doesNotContain"?
                    Match(DlnaLibraryDocuments.ProtocolInfo(entry.Mime))&&(entry.Alternatives??[]).All(resource=>Match(resource.Protocol)):
                    Match(DlnaLibraryDocuments.ProtocolInfo(entry.Mime))||(entry.Alternatives??[]).Any(resource=>Match(resource.Protocol)),
            _=>entry=>Metadata(entry) is {} value&&Match(value)
        };
    }
    private string Quoted()
    {
        if(!Character('"'))throw Invalid();
        var text=new StringBuilder();
        while(offset<input.Length)
        {
            char value=input[offset++];
            if(value=='"')return text.ToString();
            if(value=='\\')
            {
                if(offset==input.Length||input[offset] is not ('"' or '\\'))throw Invalid();
                value=input[offset++];
            }
            if(char.IsControl(value)||text.Length>=1024)throw Invalid();
            text.Append(value);
        }
        throw Invalid();
    }
    private static bool Compare(int comparison,string operation)=>operation switch
    {
        "="=>comparison==0,"!="=>comparison!=0,"<"=>comparison<0,"<="=>comparison<=0,">"=>comparison>0,">="=>comparison>=0,
        _=>throw Invalid()
    };
}
