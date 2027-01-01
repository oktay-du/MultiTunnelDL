namespace MultiTunnelDL.Core;

internal sealed partial class MpdLibraryServer
{
    // MPD's structured filters complement the older tag/value command syntax.
    // Only metadata and the virtual music URI are visible to predicates.
    private sealed class Expression(string value,bool ignoreCase)
    {
        private int cursor,nodes;
        internal Func<DaapLibraryTrack,bool> Read()
        {
            if(value.Length is <2 or >4096)throw Bad();
            var predicate=Predicate(0);Space();
            if(cursor!=value.Length)throw Bad();
            return predicate;
        }
        private void Space(){while(cursor<value.Length&&char.IsWhiteSpace(value[cursor]))cursor++;}
        private bool Accept(string text)
        {
            Space();
            if(!value.AsSpan(cursor).StartsWith(text,StringComparison.Ordinal))return false;
            cursor+=text.Length;return true;
        }
        private void Expect(string text){if(!Accept(text))throw Bad();}
        private string Word()
        {
            Space();int start=cursor;
            while(cursor<value.Length&&(char.IsAsciiLetterOrDigit(value[cursor])||value[cursor] is '_' or '-'))cursor++;
            return cursor>start?value[start..cursor]:throw Bad();
        }
        private string Quoted()
        {
            Space();
            if(cursor>=value.Length||value[cursor] is not ('\'' or '"'))throw Bad();
            char quote=value[cursor++];var text=new System.Text.StringBuilder();
            while(cursor<value.Length)
            {
                char item=value[cursor++];
                if(item==quote)return text.ToString();
                if(item=='\\')
                {
                    if(cursor==value.Length)throw Bad();
                    item=value[cursor++];
                }
                if(char.IsControl(item)||text.Length>=2048)throw Bad();
                text.Append(item);
            }
            throw Bad();
        }
        private Func<DaapLibraryTrack,bool> Predicate(int depth)
        {
            if(depth>8||++nodes>32)throw Bad();
            Expect("(");Space();
            Func<DaapLibraryTrack,bool> result;
            if(Accept("!"))
            {
                var child=Predicate(depth+1);result=track=>!child(track);
            }
            else if(cursor<value.Length&&value[cursor]=='(')
            {
                var children=new List<Func<DaapLibraryTrack,bool>>{Predicate(depth+1)};
                while(Accept("AND"))children.Add(Predicate(depth+1));
                result=track=>children.All(test=>test(track));
            }
            else
            {
                string tag=Word();
                if(tag=="base")
                {
                    string path=Quoted();
                    result=track=>path.Length==0||Uri(track)==path||Uri(track).StartsWith(path.TrimEnd('/')+"/",StringComparison.Ordinal);
                }
                else
                {
                    _=Values(new(0,"","","",0),tag);
                    Space();string op;
                    if(Accept("=="))op="==";
                    else if(Accept("!="))op="!=";
                    else
                    {
                        bool negated=Accept("!");
                        op=(negated?"!":"")+Word();
                    }
                    string match=Quoted();
                    bool negative=op.StartsWith('!');string comparison=op=="!="?"==":op.TrimStart('!');
                    if(comparison is not ("==" or "contains" or "starts_with" or "eq_cs" or "eq_ci" or
                        "contains_cs" or "contains_ci" or "starts_with_cs" or "starts_with_ci"))throw Bad();
                    var mode=comparison.EndsWith("_cs",StringComparison.Ordinal)?StringComparison.Ordinal:
                        comparison.EndsWith("_ci",StringComparison.Ordinal)||ignoreCase?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
                    result=track=>negative!=Values(track,tag).Any(field=>comparison switch
                    {
                        "contains" or "contains_cs" or "contains_ci"=>field.Contains(match,mode),
                        "starts_with" or "starts_with_cs" or "starts_with_ci"=>field.StartsWith(match,mode),
                        _=>field.Equals(match,mode)
                    });
                }
            }
            Expect(")");return result;
        }
    }
}
