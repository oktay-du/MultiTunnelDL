using MultiTunnelDL.Core;

// A narrowly scoped fallback for one line of printed IDs. Never infer missing
// characters from a known shipment, file name, example, or past results.
internal static class PrintedIdentifier
{
    private const int W=20,H=28;
    private sealed record Glyph(char Value,double Aspect,byte[] Cells);
    private static readonly Lazy<Glyph[]> templates=new(Prepare);
    private const string Hint="Select a single high-contrast line at a distance from the edge, supporting A–Z, 0–9 and hyphen.";

    private static Glyph[] Prepare()
    {
        var result=new List<Glyph>();
        using var bitmap=new Bitmap(96,96,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        foreach(string face in new[]{"Segoe UI","Consolas","Arial"})
        foreach(FontStyle style in new[]{FontStyle.Regular,FontStyle.Bold}){
            using var font=new Font(face,52,style,GraphicsUnit.Pixel);
            foreach(char value in "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-"){
                using(var canvas=Graphics.FromImage(bitmap)){
                    canvas.Clear(Color.White);
                    canvas.DrawString(value.ToString(),font,Brushes.Black,5,5);
                }
                var mask=Mask(VisionWindow.FromBitmap(bitmap),CancellationToken.None);
                var area=Bounds(mask,96,0,96);
                if(area.Width>0)result.Add(Measure(mask,96,area,value));
            }
        }
        return result.ToArray();
    }

    private static bool[] Mask(VisionFrame frame,CancellationToken ct)
    {
        int width=frame.Width,height=frame.Height;
        LocalVision.ValidateSize(width,height);
        if(frame.Bgra.Length!=width*height*4 || width<10 || height<12)throw new FormatException(Hint);
        var grey=new byte[width*height];
        int min=255,max=0;
        for(int k=0;k<grey.Length;k++){
            if(k%16384==0)ct.ThrowIfCancellationRequested();
            int i=k*4;
            var b=frame.Bgra;
            int luma=(b[i]*29+b[i+1]*150+b[i+2]*77)>>8;
            int visible=255-(255-luma)*b[i+3]/255;
            grey[k]=(byte)visible;
            min=Math.Min(min,visible);max=Math.Max(max,visible);
        }
        if(max-min<85)throw new FormatException(Hint);
        int threshold=(min+max)/2;
        bool darkBackground=grey.Take(width).Count(x=>x<=threshold)>width/2;
        var mask=new bool[grey.Length];
        for(int k=0;k<grey.Length;k++)mask[k]=(grey[k]<=threshold)!=darkBackground;
        return mask;
    }

    private static Rectangle Bounds(bool[] mask,int width,int start,int end){
        int l=end,r=-1,top=mask.Length/width,bottom=-1;
        for(int y=0;y<mask.Length/width;y++)
        for(int x=start;x<end;x++){
            if(!mask[y*width+x])continue;
            l=Math.Min(l,x);r=Math.Max(r,x);top=Math.Min(y,top);bottom=Math.Max(y,bottom);
        }
        return r<l?Rectangle.Empty:Rectangle.FromLTRB(l,top,r+1,bottom+1);
    }

    private static Glyph Measure(bool[] mask,int width,Rectangle area,char c){
        var cells=new byte[W*H];
        // Four samples on each axis. Retain the aspect ratio as a separate feature.
        for(int y=0;y<H*4;y++){
            int row=(area.Top+(2*y+1)*area.Height/(H*8))*width;
            for(int x=0;x<W*4;x++){
                int col=area.Left+(2*x+1)*area.Width/(W*8);
                if(mask[row+col])cells[y/4*W+x/4]++;
            }
        }
        return new(c,(double)area.Width/area.Height,cells);
    }
    private static char Identify(Glyph input){
        double best=double.MaxValue,next=double.MaxValue;
        char value='?';
        foreach(var match in templates.Value){
            int error=0;
            for(int i=0;i<input.Cells.Length;i++)error+=Math.Abs(input.Cells[i]-match.Cells[i]);
            double distance=error/(16d*W*H)+0.16*Math.Abs(Math.Log(input.Aspect/match.Aspect));
            if(distance<best){
                if(value!=match.Value)next=best;
                best=distance;value=match.Value;
            }else if(value!=match.Value)next=Math.Min(next,distance);
        }
        return best>0.2 || next-best<0.012?'?':value;
    }
    internal static string Read(VisionFrame frame,CancellationToken ct)
    {
        AiPreferences.RequireLocal();
        var mask=Mask(frame,ct);
        int w=frame.Width,h=frame.Height;
        var whole=Bounds(mask,w,0,w);
        if(whole.Height<10 || whole.Left==0 || whole.Top==0 || whole.Right==w || whole.Bottom==h)throw new FormatException(Hint);
        var chars=new List<char>();
        int left=-1;
        for(int x=whole.Left;x<=whole.Right;x++){
            ct.ThrowIfCancellationRequested();
            bool ink=false;
            for(int y=whole.Top;y<whole.Bottom;y++)if(mask[y*w+x]){ink=true;break;}
            if(ink){if(left<0)left=x;continue;}
            if(left<0)continue;
            if(chars.Count>=64)throw new FormatException(Hint);
            var box=Bounds(mask,w,left,x);
            char c=Identify(Measure(mask,w,box,'?'));
            double centre=(box.Top+box.Height/2d-whole.Top)/whole.Height;
            if(c=='-' ? centre is <0.3 or >0.75 : box.Height<whole.Height*0.72)c='?';
            chars.Add(c);
            left=-1;
        }
        if(chars.Count<3 || chars.Count(c=>c=='?')*3>chars.Count || !chars.Any(char.IsAsciiDigit))throw new FormatException(Hint);
        AiPreferences.RequireLocal();
        return new string(chars.ToArray());
    }
}
