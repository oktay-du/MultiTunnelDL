using System.Globalization;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed class WebDavLocks
{
    internal sealed record Lease(string Path,string Token,bool Deep,DateTimeOffset Until,XElement? Owner);
    internal sealed record Conditions(bool Valid,HashSet<string> Tokens);
    private readonly Dictionary<string,Lease> leases=new(StringComparer.Ordinal);
    private readonly object gate;
    private readonly Func<string,WebDavLocalEntry?> entry;
    private readonly Func<string,string> resource;
    private readonly DateTimeOffset until;
    private static readonly XNamespace D=WebDavProtocol.Dav;
    internal WebDavLocks(object gate,Func<string,WebDavLocalEntry?> entry,Func<string,string> resource,DateTimeOffset until)
    {this.gate=gate;this.entry=entry;this.resource=resource;this.until=until;}
    internal static bool AtOrBelow(string root,string name)=>name.Equals(root,StringComparison.OrdinalIgnoreCase)||
        name.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase);
    private static bool Covers(Lease lease,string path)=>lease.Path.Equals(path,StringComparison.OrdinalIgnoreCase)||lease.Deep&&AtOrBelow(lease.Path,path);
    private void Purge()
    {foreach(var expired in leases.Values.Where(value=>value.Until<=DateTimeOffset.UtcNow).Select(value=>value.Token).ToArray())leases.Remove(expired);}
    internal int Count{get{lock(gate){Purge();return leases.Count;}}}
    private static string Weak(string tag)=>tag.StartsWith("W/",StringComparison.Ordinal)?tag[2..]:tag;
    internal static bool HttpConditions(AirDropHttp.Head head,WebDavLocalEntry? current)
    {
        string? match=head.Header("If-Match"),none=head.Header("If-None-Match");
        if(match!=null&&(current==null||match!="*"&&!match.Split(',').Any(tag=>!tag.Trim().StartsWith("W/",StringComparison.Ordinal)&&
            !current.ETag.StartsWith("W/",StringComparison.Ordinal)&&tag.Trim()==current.ETag)))return false;
        if(none!=null&&current!=null&&(none=="*"||none.Split(',').Any(tag=>Weak(tag.Trim())==Weak(current.ETag))))return false;
        return true;
    }
    private sealed class Parser(string text)
    {
        private int position;
        internal bool End{get{Skip();return position==text.Length;}}
        private void Skip(){while(position<text.Length&&char.IsWhiteSpace(text[position]))position++;}
        internal char Next{get{Skip();return position<text.Length?text[position]:'\0';}}
        internal void Require(char value){if(Next!=value)throw new FormatException(I18n.Diagnostic("Invalid WebDAV-If-Header.", "626a875958ab"));position++;}
        internal bool Not()
        {
            Skip();if(position+3>=text.Length||!text.AsSpan(position,3).SequenceEqual("Not")||!char.IsWhiteSpace(text[position+3]))return false;
            position+=3;return true;
        }
        internal string Read(char first,char last)
        {
            Require(first);int end=text.IndexOf(last,position);
            if(end<=position||end-position>4096)throw new FormatException(I18n.Diagnostic("Invalid WebDAV Condition.", "2e1e43e7d462"));
            string value=text[position..end];position=end+1;return value;
        }
    }
    internal Conditions Evaluate(string path,string? header)
    {
        var tokens=new HashSet<string>(StringComparer.Ordinal);
        if(header==null)return new(true,tokens);
        if(header.Length is <1 or >8192)throw new FormatException(I18n.Diagnostic("Invalid WebDAV-If-Header.", "626a875958ab"));
        lock(gate)
        {
            Purge();var parser=new Parser(header);bool tagged=parser.Next=='<',result=false;int groups=0;
            while(!parser.End)
            {
                string subject=tagged?resource(parser.Read('<','>')):path;
                if(parser.Next!='(')throw new FormatException(I18n.Diagnostic("WebDAV-If-list is missing.", "37f427311ddc"));
                while(parser.Next=='(')
                {
                    if(++groups>64)throw new FormatException(I18n.Diagnostic("Too many WebDAV conditions.", "0a1c5e21ba1b"));
                    parser.Require('(');bool list=true;int count=0;
                    while(parser.Next!=')')
                    {
                        if(++count>64||parser.End)throw new FormatException(I18n.Diagnostic("Invalid WebDAV Condition List.", "37f15a39a8c3"));
                        bool negate=parser.Not(),matched;
                        if(parser.Next=='<')
                        {
                            string token=parser.Read('<','>');
                            if(!negate)tokens.Add(token);
                            matched=leases.TryGetValue(token,out var lease)&&Covers(lease,subject);
                        }
                        else if(parser.Next=='[')
                        {
                            string tag=parser.Read('[',']');var current=entry(subject);
                            matched=current!=null&&Weak(current.ETag)==Weak(tag);
                        }
                        else throw new FormatException(I18n.Diagnostic("Invalid WebDAV Condition.", "2e1e43e7d462"));
                        list&=negate?!matched:matched;
                    }
                    if(count==0)throw new FormatException(I18n.Diagnostic("Empty WebDAV Conditions List.", "27a42ba8a50f"));
                    parser.Require(')');result|=list;
                }
                if(!tagged&&!parser.End)throw new FormatException(I18n.Diagnostic("Invalid WebDAV-If-Header.", "626a875958ab"));
            }
            return new(result,tokens);
        }
    }
    internal bool Allows(string path,bool subtree,HashSet<string> tokens)
    {
        lock(gate)
        {
            Purge();
            return leases.Values.All(lease=>!(Covers(lease,path)||subtree&&AtOrBelow(path,lease.Path))||tokens.Contains(lease.Token));
        }
    }
    private DateTimeOffset Expiry(string? header)
    {
        int seconds=120;
        foreach(string item in (header??"").Split(',',StringSplitOptions.TrimEntries))
        {
            if(item.Equals("Infinite",StringComparison.OrdinalIgnoreCase)){seconds=600;break;}
            if(item.StartsWith("Second-",StringComparison.OrdinalIgnoreCase)&&int.TryParse(item[7..],NumberStyles.None,CultureInfo.InvariantCulture,out int value)&&value>0)
            {seconds=Math.Clamp(value,1,600);break;}
        }
        var expiry=DateTimeOffset.UtcNow.AddSeconds(seconds);return expiry<until?expiry:until;
    }
    internal Lease? Create(string path,bool deep,XElement? owner,string? timeout)
    {
        lock(gate)
        {
            Purge();
            if(leases.Count>=128||leases.Values.Any(lease=>Covers(lease,path)||deep&&AtOrBelow(path,lease.Path)))return null;
            var value=new Lease(path,"opaquelocktoken:"+Guid.NewGuid().ToString("D"),deep,Expiry(timeout),owner==null?null:new XElement(owner));
            leases.Add(value.Token,value);return value;
        }
    }
    internal Lease? Refresh(string path,HashSet<string> tokens,string? timeout)
    {
        lock(gate)
        {
            Purge();
            var matching=leases.Values.Where(value=>value.Path.Equals(path,StringComparison.OrdinalIgnoreCase)&&tokens.Contains(value.Token)).ToArray();
            if(matching.Length!=1)return null;
            var refreshed=matching[0] with{Until=Expiry(timeout)};leases[refreshed.Token]=refreshed;return refreshed;
        }
    }
    internal bool Unlock(string path,string? header)
    {
        if(header==null||header.Length<3||header[0]!='<'||header[^1]!='>')return false;
        string token=header[1..^1];
        lock(gate){Purge();return leases.TryGetValue(token,out var lease)&&Covers(lease,path)&&leases.Remove(token);}
    }
    internal void RemoveTree(string root)
    {
        lock(gate)foreach(var value in leases.Values.Where(value=>AtOrBelow(root,value.Path)).ToArray())leases.Remove(value.Token);
    }
    internal static XElement Supported()=>new(D+"supportedlock",new XElement(D+"lockentry",new XElement(D+"lockscope",new XElement(D+"exclusive")),
        new XElement(D+"locktype",new XElement(D+"write"))));
    private static XElement Active(Lease lease)=>new(D+"activelock",
        new XElement(D+"locktype",new XElement(D+"write")),new XElement(D+"lockscope",new XElement(D+"exclusive")),
        new XElement(D+"depth",lease.Deep?"infinity":"0"),lease.Owner==null?null:new XElement(lease.Owner),
        new XElement(D+"timeout","Second-"+Math.Max(0,(int)(lease.Until-DateTimeOffset.UtcNow).TotalSeconds)),
        new XElement(D+"locktoken",new XElement(D+"href",lease.Token)),
        new XElement(D+"lockroot",new XElement(D+"href",WebDavProtocol.Href(lease.Path,lease.Deep))));
    internal static byte[] Reply(Lease lease)=>WebDavProtocol.Encode(new XElement(D+"prop",new XElement(D+"lockdiscovery",Active(lease))));
    internal XElement Discovery(string path)
    {lock(gate){Purge();return new XElement(D+"lockdiscovery",leases.Values.Where(value=>Covers(value,path)).Select(Active));}}
}
