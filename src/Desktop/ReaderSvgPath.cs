using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text.RegularExpressions;



// Bounded SVG geometry for the native book canvas. No SVG DOM, scripting,
// external paint resources or browser instance are involved.
internal static class ReaderSvgPath
{
    private static readonly Regex Tokens=new(@"[A-Za-z]|[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?",
        RegexOptions.Compiled,TimeSpan.FromMilliseconds(100));
    internal static GraphicsPath? Parse(string? source)
    {
        if(string.IsNullOrWhiteSpace(source)||source.Length>8192)return null;
        var path=new GraphicsPath(FillMode.Winding);
        try
        {
            var matches=Tokens.Matches(source);
            if(matches.Count>4096){path.Dispose();return null;}
            var values=matches.Select(match=>match.Value).ToArray();
            int index=0;
            char command='\0',previous='\0';PointF current=new(),start=new(),control=new();
            while(index<values.Length)
            {
                if(values[index].Length==1&&char.IsAsciiLetter(values[index][0]))
                    command=values[index++][0];
                if(command=='\0')throw new FormatException();
                char operation=char.ToUpperInvariant(command);
                bool relative=char.IsLower(command);
                if(operation=='Z')
                {
                    path.CloseFigure();current=start;previous='Z';command='\0';continue;
                }
                float Number()
                {
                    if(index>=values.Length||!float.TryParse(values[index++],NumberStyles.Float,CultureInfo.InvariantCulture,out float number)||
                        !float.IsFinite(number)||Math.Abs(number)>32768)throw new FormatException();
                    return number;
                }
                PointF Point()
                {
                    float x=Number(),y=Number();
                    return relative?new(current.X+x,current.Y+y):new(x,y);
                }
                PointF next;
                switch(operation)
                {
                    case 'M':
                        next=Point();path.StartFigure();current=start=next;command=relative?'l':'L';break;
                    case 'L':
                        next=Point();path.AddLine(current,next);current=next;break;
                    case 'H':
                        float x=Number();next=new(relative?current.X+x:x,current.Y);path.AddLine(current,next);current=next;break;
                    case 'V':
                        float y=Number();next=new(current.X,relative?current.Y+y:y);path.AddLine(current,next);current=next;break;
                    case 'C':
                        PointF c1=Point(),c2=Point();next=Point();path.AddBezier(current,c1,c2,next);control=c2;current=next;break;
                    case 'S':
                        PointF smooth=previous is 'C' or 'S'?Reflect(control,current):current;
                        PointF second=Point();next=Point();path.AddBezier(current,smooth,second,next);control=second;current=next;break;
                    case 'Q':
                        PointF q=Point();next=Point();Quadratic(path,current,q,next);control=q;current=next;break;
                    case 'T':
                        PointF reflected=previous is 'Q' or 'T'?Reflect(control,current):current;
                        next=Point();Quadratic(path,current,reflected,next);control=reflected;current=next;break;
                    case 'A':
                        double rx=Math.Abs(Number()),ry=Math.Abs(Number()),angle=Number();float large=Number(),sweep=Number();next=Point();
                        if(large is not (0 or 1)||sweep is not (0 or 1))throw new FormatException();
                        Arc(path,current,next,rx,ry,angle,large==1,sweep==1);current=next;break;
                    default:throw new FormatException();
                }
                previous=operation;
            }
            return path;
        }
        catch(Exception error)when(error is FormatException or ArgumentException or RegexMatchTimeoutException or OverflowException)
        {path.Dispose();return null;}
    }
    private static PointF Reflect(PointF control,PointF point)=>new(2*point.X-control.X,2*point.Y-control.Y);
    private static void Quadratic(GraphicsPath path,PointF start,PointF control,PointF end)
    {
        PointF first=new(start.X+(control.X-start.X)*2/3,start.Y+(control.Y-start.Y)*2/3);
        PointF second=new(end.X+(control.X-end.X)*2/3,end.Y+(control.Y-end.Y)*2/3);
        path.AddBezier(start,first,second,end);
    }
    private static void Arc(GraphicsPath path,PointF from,PointF to,double rx,double ry,double degrees,bool large,bool sweep)
    {
        if(from==to)return;
        if(rx==0||ry==0){path.AddLine(from,to);return;}
        double angle=degrees*Math.PI/180,cos=Math.Cos(angle),sin=Math.Sin(angle);
        double dx=(from.X-to.X)/2d,dy=(from.Y-to.Y)/2d;
        double x=cos*dx+sin*dy,y=-sin*dx+cos*dy;
        double scale=x*x/(rx*rx)+y*y/(ry*ry);
        if(scale>1){double factor=Math.Sqrt(scale);rx*=factor;ry*=factor;}
        double numerator=rx*rx*ry*ry-rx*rx*y*y-ry*ry*x*x,denominator=rx*rx*y*y+ry*ry*x*x;
        double centreFactor=(large==sweep?-1:1)*Math.Sqrt(Math.Max(0,numerator/denominator));
        double cx=centreFactor*rx*y/ry,cy=-centreFactor*ry*x/rx;
        double centreX=cos*cx-sin*cy+(from.X+to.X)/2d,centreY=sin*cx+cos*cy+(from.Y+to.Y)/2d;
        double begin=Math.Atan2((y-cy)/ry,(x-cx)/rx),end=Math.Atan2((-y-cy)/ry,(-x-cx)/rx);
        double delta=end-begin;
        if(sweep&&delta<0)delta+=2*Math.PI;else if(!sweep&&delta>0)delta-=2*Math.PI;
        int segments=Math.Max(1,(int)Math.Ceiling(Math.Abs(delta)/(Math.PI/2)));
        double step=delta/segments;
        PointF At(double t)=>new((float)(centreX+cos*rx*Math.Cos(t)-sin*ry*Math.Sin(t)),
            (float)(centreY+sin*rx*Math.Cos(t)+cos*ry*Math.Sin(t)));
        PointF Tangent(double t)=>new((float)(-cos*rx*Math.Sin(t)-sin*ry*Math.Cos(t)),
            (float)(-sin*rx*Math.Sin(t)+cos*ry*Math.Cos(t)));
        PointF first=from;
        for(int i=0;i<segments;i++)
        {
            double a=begin+i*step,b=a+step,k=4d/3*Math.Tan(step/4);
            PointF ta=Tangent(a),tb=Tangent(b),last=i==segments-1?to:At(b);
            path.AddBezier(first,new(first.X+(float)(k*ta.X),first.Y+(float)(k*ta.Y)),
                new(last.X-(float)(k*tb.X),last.Y-(float)(k*tb.Y)),last);
            first=last;
        }
    }
}
