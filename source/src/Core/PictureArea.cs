namespace MultiTunnelDL.Core;

public sealed record PixelBox(int X,int Y,int Width,int Height);
public static class PictureArea
{
    public static VisionFrame Apply(VisionFrame input,PixelBox box,string action,int tolerance,CancellationToken ct)
    {
        AiPreferences.RequireLocal();
        ct.ThrowIfCancellationRequested();
        int w=input.Width,h=input.Height;
        LocalVision.ValidateSize(w,h);
        if(input.Bgra.Length!=w*h*4 || box.X<0 || box.Y<0 || box.Width<1 || box.Height<1 ||
            box.X>w-box.Width || box.Y>h-box.Height || tolerance is <0 or >96)
            throw new FormatException(I18n.Diagnostic("Check the cutout and tolerance.", "daef2e411877"));
        if(action=="crop"){
            var copy=new byte[box.Width*box.Height*4];
            for(int y=0;y<box.Height;y++){
                ct.ThrowIfCancellationRequested();
                Array.Copy(input.Bgra,((box.Y+y)*w+box.X)*4,copy,y*box.Width*4,box.Width*4);
            }
            return new(box.Width,box.Height,copy);
        }
        if(action=="cover"){
            var data=input.Bgra.ToArray();
            for(int y=box.Y;y<box.Y+box.Height;y++){
                ct.ThrowIfCancellationRequested();
                int offset=(y*w+box.X)*4;
                for(int end=offset+box.Width*4;offset<end;offset+=4){
                    data[offset]=data[offset+1]=data[offset+2]=0;
                    data[offset+3]=255;
                }
            }
            return new(w,h,data);
        }
        if(action!="isolate")throw new FormatException(I18n.Diagnostic("Unknown image selection.", "ef802b2e9b70"));
        // Connected colour selection in the requested rectangle. No semantic recognition.
        var result=new byte[w*h*4];
        var source=input.Bgra;
        int first=(box.Y+(box.Height-1)/2)*w+box.X+(box.Width-1)/2;
        if(source[first*4+3]==0)throw new FormatException(I18n.Diagnostic("The middle is transparent. Choose a point in the subject.", "8fcc32494cc6"));
        var stack=new int[box.Width*box.Height];
        int count=0;
        void Accept(int i){
            int p=i*4;
            if(result[p+3]!=0 || source[p+3]==0)return;
            int r=source[p+2]-source[first*4+2],g=source[p+1]-source[first*4+1],b=source[p]-source[first*4];
            if(r*r+g*g+b*b>3*tolerance*tolerance)return;
            source.AsSpan(p,4).CopyTo(result.AsSpan(p,4));
            stack[count++]=i;
        }
        Accept(first);
        for(int pos=0;pos<count;pos++){
            if(pos%2048==0)ct.ThrowIfCancellationRequested();
            int i=stack[pos],x=i%w,y=i/w;
            if(x>box.X)Accept(i-1);
            if(x+1<box.X+box.Width)Accept(i+1);
            if(y>box.Y)Accept(i-w);
            if(y+1<box.Y+box.Height)Accept(i+w);
        }
        return new(w,h,result);
    }
}
