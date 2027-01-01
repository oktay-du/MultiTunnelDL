namespace MultiTunnelDL.Core;

// A disposable in-memory index for the user's selection only. Describes colour layout, not
// objects or identity. Never used to merge jobs, publish files or authorise a download.
public sealed class ImageComparison
{
    private const int Grid=8;
    private readonly double[] cells=new double[Grid*Grid*4];
    public string Description{get;}
    public ImageComparison(VisionFrame image)
    {
        AiPreferences.RequireLocal();
        int w=image.Width,h=image.Height;
        LocalVision.ValidateSize(w,h);
        if(image.Bgra.Length!=w*h*4)throw new FormatException(I18n.Diagnostic("Invalid pixel data.", "aa9e46626d0c"));
        double r=0,g=0,b=0,alpha=0;
        // Area averaging with repeated samples for icons smaller than the grid.
        for(int y=0;y<Grid;y++)
        for(int x=0;x<Grid;x++)
        {
            int startY=y*h/Grid,endY=Math.Max(startY+1,(y+1)*h/Grid);
            int startX=x*w/Grid,endX=Math.Max(startX+1,(x+1)*w/Grid);
            int dst=(y*Grid+x)*4;
            double count=(endY-startY)*(endX-startX);
            for(int j=startY;j<endY;j++)
            for(int i=startX;i<endX;i++)
            {
                int src=(j*w+i)*4;
                double opacity=image.Bgra[src+3]/255d;
                for(int k=0;k<3;k++)cells[dst+k]+=image.Bgra[src+k]*opacity;
                cells[dst+3]+=opacity*255;
            }
            for(int k=0;k<4;k++)cells[dst+k]/=count;
            b+=cells[dst];g+=cells[dst+1];r+=cells[dst+2];alpha+=cells[dst+3]/255;
        }
        string shape=w==h?"Square":w>h?"Transparent format":"Portrayal format";
        if(alpha<=0){Description=shape+" · Fully transparent";return;}
        r/=alpha;g/=alpha;b/=alpha;
        double light=.2126*r+.7152*g+.0722*b;
        string brightness=light<80?"dunkel":light>180?"hell":"Medium brightness";
        string colour=Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<18?"neutral":
            r>=g && r>=b?"Red":g>=b?"Green":"Blue";
        Description=$"{shape} · {brightness} · strongest color channel {colour}";
    }

    public string ReadColours()
    {
        AiPreferences.RequireLocal();
        var lines=new List<string>{
            Description,"",
            "Medium colors of the visible parts of the image: top, bottom, left and right, the edge covers one quarter of the image each, the center covers half the width and height.",
            "The overview describes color values. Objects and writing are not recognized.",""
        };
        int[] limits=[0,2,6,8];
        string[] names=["Top left","Top center","Top right","Centre left","Center of the image","Center right","Lower left","Lower center","Bottom right"];
        for(int y=0;y<3;y++)for(int x=0;x<3;x++){
            double b=0,g=0,r=0,opacity=0;
            int count=0;
            for(int i=limits[y];i<limits[y+1];i++)
            for(int j=limits[x];j<limits[x+1];j++){
                int offset=4*(i*Grid+j);
                b+=cells[offset];g+=cells[offset+1];r+=cells[offset+2];opacity+=cells[offset+3]/255;
                count++;
            }
            string region=names[3*y+x];
            if(opacity==0){lines.Add(region+" · transparent");continue;}
            b/=opacity;g/=opacity;r/=opacity;
            double light=.2126*r+.7152*g+.0722*b;
            string brightness=light<80?"dunkel":light>180?"hell":"Medium brightness";
            double high=Math.Max(r,Math.Max(g,b)),low=Math.Min(r,Math.Min(g,b));
            string colour=high-low<18?(light>239?"White":light<16?"Black":"Grey"):
                high==r && g-low>(high-low)*.7?"Yellow":
                high==r && g-low>(high-low)*.3?"Orange":
                high==g && r-low>(high-low)*.7?"Yellow-green":
                high==b && g-low>(high-low)*.6 || high==g && b-low>(high-low)*.6?"Turquoise":
                high==r && b-low>(high-low)*.55 || high==b && r-low>(high-low)*.5?"Violet":
                high==r?"Red":high==g?"Green":"Blue";
            string coverage=opacity>=count?"opaque":$"opacity {(opacity/count):P1}";
            lines.Add($"{region} · {colour} · {brightness} · {coverage} · RGB {r:0}, {g:0}, {b:0}");
        }
        return string.Join(Environment.NewLine,lines);
    }

    public int Similarity(ImageComparison other)
    {
        double error=0;
        for(int i=0;i<cells.Length;i++){
            double d=cells[i]-other.cells[i];
            error+=d*d;
        }
        return Math.Clamp((int)Math.Round(100*(1-Math.Sqrt(error/cells.Length)/255)),0,100);
    }

    public static VisualMatch[] Rank(VisionFrame original,IReadOnlyList<string> selection,Func<string,VisionFrame> read,CancellationToken token)
    {
        if(selection.Count is <1 or >32)throw new FormatException(I18n.Diagnostic("Please select 1 to 32 images.", "5352213ef84a"));
        token.ThrowIfCancellationRequested();
        var reference=new ImageComparison(original);
        var result=new List<VisualMatch>();
        foreach(string path in selection)
        {
            token.ThrowIfCancellationRequested();
            string name=Path.GetFileName(path);
            try{
                var descriptor=new ImageComparison(read(path));
                result.Add(new(name,reference.Similarity(descriptor),descriptor.Description));
            }
            catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidDataException){
                result.Add(new(name,null,"The picture could not be read."));
            }
        }
        return result.OrderByDescending(x=>x.Score).ToArray();
    }
}

public sealed record VisualMatch(string Name,int? Score,string Detail)
{
    public override string ToString()=> $"{(Score is int score?score+"/100":"–")} · {Name} · {Detail}";
}
