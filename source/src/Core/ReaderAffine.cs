using System.Globalization;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

// SVG's six-value affine matrix. Matrices are multiplied in authored
// order, so descendants inherit the complete viewport/group transform.
public sealed record ReaderAffine(double A,double B,double C,double D,double X,double Y)
{
    internal static ReaderAffine Identity=>new(1,0,0,1,0,0);
    internal static ReaderAffine Translation(double x,double y)=>new(1,0,0,1,x,y);
    internal static ReaderAffine Scale(double x,double y)=>new(x,0,0,y,0,0);
    internal ReaderAffine Compose(ReaderAffine local)
    {
        var result=new ReaderAffine(A*local.A+C*local.B,B*local.A+D*local.B,
            A*local.C+C*local.D,B*local.C+D*local.D,A*local.X+C*local.Y+X,B*local.X+D*local.Y+Y);
        if(!result.Valid)throw new FormatException(I18n.Diagnostic("The SVG transformation exceeds the character limit.", "f1c67ef6b56b"));
        return result;
    }
    private bool Valid=>new[]{A,B,C,D,X,Y}.All(value=>double.IsFinite(value)&&Math.Abs(value)<=1_000_000);
    private static ReaderAffine Rotate(double degrees)
    {
        double angle=degrees*Math.PI/180;
        return new(Math.Cos(angle),Math.Sin(angle),-Math.Sin(angle),Math.Cos(angle),0,0);
    }
    private static readonly Regex Function=new(@"([A-Za-z]+)\s*\(([^()]*)\)",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Argument=new(@"[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?(?:px|deg)?",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static ReaderAffine? Parse(string? input)
    {
        if(string.IsNullOrWhiteSpace(input)||input.Length>2048||input=="none")return null;
        int position=0,commands=0;var result=Identity;
        try
        {
            foreach(Match function in Function.Matches(input))
            {
                if(++commands>32||!Separator(input.AsSpan(position,function.Index-position)))return null;
                position=function.Index+function.Length;
                string name=function.Groups[1].Value.ToLowerInvariant(),raw=function.Groups[2].Value;
                var values=new List<double>();int cursor=0;
                foreach(Match argument in Argument.Matches(raw))
                {
                    if(values.Count>=6||!Separator(raw.AsSpan(cursor,argument.Index-cursor)))return null;
                    cursor=argument.Index+argument.Length;
                    string value=argument.Value;
                    if(value.EndsWith("deg",StringComparison.Ordinal))
                    {
                        if(name is not ("rotate" or "skewx" or "skewy" or "skew"))return null;
                        value=value[..^3];
                    }
                    else if(value.EndsWith("px",StringComparison.Ordinal))value=value[..^2];
                    if(!double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double number)||!double.IsFinite(number)||Math.Abs(number)>32768)
                        return null;
                    values.Add(number);
                }
                if(!Separator(raw.AsSpan(cursor)))return null;
                var v=values.ToArray();
                ReaderAffine? matrix=name switch
                {
                    "matrix" when v.Length==6=>new(v[0],v[1],v[2],v[3],v[4],v[5]),
                    "translate" when v.Length is 1 or 2=>Translation(v[0],v.Length==2?v[1]:0),
                    "translatex" when v.Length==1=>Translation(v[0],0),"translatey" when v.Length==1=>Translation(0,v[0]),
                    "scale" when v.Length is 1 or 2=>Scale(v[0],v.Length==2?v[1]:v[0]),
                    "scalex" when v.Length==1=>Scale(v[0],1),"scaley" when v.Length==1=>Scale(1,v[0]),
                    "rotate" when v.Length==1=>Rotate(v[0]),
                    "rotate" when v.Length==3=>Translation(v[1],v[2]).Compose(Rotate(v[0])).Compose(Translation(-v[1],-v[2])),
                    "skewx" when v.Length==1=>new(1,0,Math.Tan(v[0]*Math.PI/180),1,0,0),
                    "skewy" when v.Length==1=>new(1,Math.Tan(v[0]*Math.PI/180),0,1,0,0),
                    _=>null
                };
                if(matrix==null||!matrix.Valid)return null;
                result=result.Compose(matrix);
            }
            return commands>0&&Separator(input.AsSpan(position))?result:null;
        }
        catch(FormatException){return null;}
    }
    private static bool Separator(ReadOnlySpan<char> input)
    {
        foreach(char value in input)if(!char.IsWhiteSpace(value)&&value!=',')return false;
        return true;
    }
}