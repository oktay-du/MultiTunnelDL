using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal static class ReaderGradientRaster
{
    internal static Bitmap Render(ReaderVectorGradient gradient,RectangleF area,double opacity)
    {
        int width=Math.Clamp((int)Math.Ceiling(area.Width),2,256),height=Math.Clamp((int)Math.Ceiling(area.Height),2,256);
        var result=new Bitmap(width,height,PixelFormat.Format32bppArgb);
        var coordinates=gradient.Coordinates;
        var transform=gradient.Transform??ReaderAffine.Identity;
        double determinant=transform.A*transform.D-transform.B*transform.C;
        double inverseA=0,inverseB=0,inverseC=0,inverseD=0;
        bool invertible=double.IsFinite(determinant)&&Math.Abs(determinant)>1e-12;
        if(invertible)
        {
            inverseA=transform.D/determinant;inverseB=-transform.B/determinant;
            inverseC=-transform.C/determinant;inverseD=transform.A/determinant;
        }
        bool radial=gradient.Kind=="radial";
        double x0=coordinates[0],y0=coordinates[1],x1=radial?coordinates[3]:coordinates[2],y1=radial?coordinates[4]:coordinates[3];
        double radius=radial?coordinates[2]:0,dx=x1-x0,dy=y1-y0;
        if(radial)
        {
            double distance=Math.Sqrt(dx*dx+dy*dy);
            if(distance>=radius&&distance>0)
            {
                double factor=radius*0.999999/distance;dx*=factor;dy*=factor;x1=x0+dx;y1=y0+dy;
            }
        }
        double length=dx*dx+dy*dy;
        uint[] pixels=new uint[width*height];
        for(int y=0;y<height;y++)
        for(int x=0;x<width;x++)
        {
            double px=(x+0.5)/width,py=(y+0.5)/height;
            if(gradient.UserSpace){px=area.X+px*area.Width;py=area.Y+py*area.Height;}
            px-=transform.X;py-=transform.Y;
            (px,py)=(inverseA*px+inverseC*py,inverseB*px+inverseD*py);
            double ratio=1;
            if(invertible)
            {
                if(radial)
                {
                    double qx=px-x1,qy=py-y1,a=qx*qx+qy*qy,dot=dx*qx+dy*qy;
                    double discriminant=dot*dot-a*(length-radius*radius);
                    if(a<=1e-14)ratio=0;
                    else if(discriminant>=0)
                    {
                        double ray=(-dot+Math.Sqrt(discriminant))/a;
                        if(ray>0)ratio=1/ray;
                    }
                }
                else if(length>1e-14)ratio=((px-x0)*dx+(py-y0)*dy)/length;
            }
            ratio=gradient.Spread switch
            {
                "repeat"=>ratio-Math.Floor(ratio),
                "reflect"=>1-Math.Abs((ratio-2*Math.Floor(ratio/2))-1),
                _=>Math.Clamp(ratio,0,1)
            };
            pixels[y*width+x]=Interpolate(gradient.Stops,ratio,opacity);
        }
        try
        {
            var data=result.LockBits(new Rectangle(0,0,width,height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try
            {
                int[] row=new int[width];
                for(int y=0;y<height;y++)
                {
                    for(int x=0;x<width;x++)row[x]=unchecked((int)pixels[y*width+x]);
                    Marshal.Copy(row,0,data.Scan0+y*data.Stride,width);
                }
            }
            finally{result.UnlockBits(data);}
            return result;
        }
        catch{result.Dispose();throw;}
    }
    private static uint Interpolate(ReaderGradientStop[] stops,double ratio,double opacity)
    {
        int lower=0,upper=stops.Length-1;
        while(upper-lower>1)
        {
            int mid=(lower+upper)/2;
            if(stops[mid].Offset<=ratio)lower=mid;else upper=mid;
        }
        uint a=stops[lower].Color,b=stops[upper].Color;
        double range=stops[upper].Offset-stops[lower].Offset;
        double t=range>0?Math.Clamp((ratio-stops[lower].Offset)/range,0,1):1;
        double alphaA=(a>>24)*(1-t),alphaB=(b>>24)*t,alpha=alphaA+alphaB;
        if(alpha<=0)return 0;
        uint result=(uint)Math.Clamp(Math.Round(alpha*opacity),0,255)<<24;
        for(int shift=0;shift<24;shift+=8)
        {
            double value=(((a>>shift)&255)*alphaA+((b>>shift)&255)*alphaB)/alpha;
            result|=(uint)Math.Clamp(Math.Round(value),0,255)<<shift;
        }
        return result;
    }
    internal static TextureBrush Brush(Bitmap bitmap,RectangleF area)
    {
        var brush=new TextureBrush(bitmap,WrapMode.Clamp);
        using var matrix=new Matrix(area.Width/bitmap.Width,0,0,area.Height/bitmap.Height,area.X,area.Y);
        brush.Transform=matrix;return brush;
    }
}