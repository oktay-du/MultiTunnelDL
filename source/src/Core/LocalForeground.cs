namespace MultiTunnelDL.Core;

// A deterministic option for logos, covers and illustrations on a mostly solid backdrop.
// Only colour-connected pixels reachable from the frame border are removed. It is not
// object recognition and the result must be reviewed before exporting a separate PNG.
public static class LocalForeground
{
    public static VisionFrame Separate(VisionFrame input,int tolerance,CancellationToken ct)
    {
        AiPreferences.RequireLocal();
        int width=input.Width,height=input.Height;
        LocalVision.ValidateSize(width,height);
        int size=width*height;
        if(input.Bgra.Length!=size*4 || tolerance is <0 or >96 || width<3 || height<3)
            throw new FormatException(I18n.Diagnostic("The blanking shall be done by means of an image of at least 3 × 3 pixels.", "f40362b71784"));
        ct.ThrowIfCancellationRequested();
        byte[] source=input.Bgra;
        var corners=new[]{0,width-1,width*(height-1),size-1};
        bool Near(int a,int b)
        {
            int i=a*4,j=b*4;
            if(source[i+3]<8 || source[j+3]<8)return source[i+3]<8 && source[j+3]<8;
            int r=source[i+2]-source[j+2],g=source[i+1]-source[j+1],blue=source[i]-source[j];
            return r*r+g*g+blue*blue<=3*tolerance*tolerance;
        }
        int anchor=corners.FirstOrDefault(i=>source[i*4+3]>=8 && corners.Count(j=>Near(i,j))>=3,-1);
        if(anchor<0)throw new FormatException(I18n.Diagnostic("The corners do not show a uniform background. Choose another image.", "26d438fac07d"));
        var result=source.ToArray();
        var pending=new int[size];
        int count=0;
        void Visit(int i)
        {
            int offset=i*4;
            if(result[offset+3]==0 || !Near(i,anchor))return;
            result.AsSpan(offset,4).Clear();
            pending[count++]=i;
        }
        for(int x=0;x<width;x++){Visit(x);Visit(size-width+x);}
        for(int y=0;y<height;y++){Visit(y*width);Visit((y+1)*width-1);}
        for(int n=0;n<count;n++)
        {
            if((n&4095)==0)ct.ThrowIfCancellationRequested();
            int i=pending[n];
            if(i%width>0)Visit(i-1);
            if(i%width+1<width)Visit(i+1);
            if(i>=width)Visit(i-width);
            if(i+width<size)Visit(i+width);
        }
        if(count==0 || count==size || !Enumerable.Range(0,size).Any(i=>result[4*i+3]>0))
            throw new FormatException(I18n.Diagnostic("No separate foreground found. The original remains.", "b69fcce545b0"));
        return new(width,height,result);
    }
}
