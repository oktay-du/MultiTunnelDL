// Standalone offline training. No media, network or third-party weights.
// The 1x1 MLP consumes four rotation-invariant features from a five-tap luminance cross.
using System;
using System.Globalization;
using System.Linq;
internal static class TrainWandDetail
{
    const int N=8;
    static readonly Random rng=new Random(260418);
    static readonly double[] w=new double[N*6],grad=new double[N*6],m=new double[N*6],v=new double[N*6];
    static double R()=>rng.NextDouble();
    static (double,double,double,double,double[]) Patch()
    {
        double t=R()*Math.PI,ct=Math.Cos(t),st=Math.Sin(t),bias=R()*3-1.5;
        double amplitude=(R()*.86+.06)*(R()<.5?-1:1),slope=.48+R()*1.5;
        double blur=R()*.48,noise=.016*R(),freq=.1+R()*2.25;
        int mode=rng.Next(6);
        double Scene(double x,double y)
        {
            double d=ct*x+st*y+bias;
            return .5+amplitude*(mode switch{0=>0,1=>.5*Math.Sin(freq*d),2=>.5-Math.Clamp(Math.Abs(d)*slope,0,1),
                _=>Math.Clamp(d*slope,-.5,.5)});
        }
        double Read(int x,int y)=>Math.Clamp((1-blur)*Scene(x,y)+blur*.25*(Scene(x-1,y)+Scene(x+1,y)+Scene(x,y-1)+Scene(x,y+1))+(2*R()-1)*noise,0,1);
        double c=Read(0,0),n=Read(0,-1)-c,s=Read(0,1)-c,e=Read(1,0)-c,a=Read(-1,0)-c;
        double target=Scene(0,0)-c,lo=Math.Min(0,Math.Min(Math.Min(n,s),Math.Min(e,a))),hi=Math.Max(0,Math.Max(Math.Max(n,s),Math.Max(e,a)));
        return (target,lo,hi,c,new double[]{2*(n+s+e+a),2*(Math.Abs(n)+Math.Abs(s)+Math.Abs(e)+Math.Abs(a)),
             4*(Math.Abs(n-s)+Math.Abs(e-a)),4*Math.Abs(n+s-e-a),1});
    }
    static double Score(bool train)
    {
        var (target,lo,hi,c,x)=Patch();
        double y=0;
        Span<double> h=stackalloc double[N];
        for(int j=0;j<N;j++)
        {
            int offset=6*j;
            double sum=0;
            for(int k=0;k<5;k++)sum+=w[offset+k]*x[k];
            h[j]=Math.Max(0,sum);
            y+=w[offset+5]*h[j];
        }
        double err=y-8*target;
        if(train)
        {
            for(int j=0;j<N;j++)if(h[j]>0)
            {
                int offset=6*j;
                grad[offset+5]+=h[j]*err;
                for(int k=0;k<5;k++)grad[offset+k]+=err*w[offset+5]*x[k];
            }
        }
        double delta= Math.Clamp(y/8,Math.Max(-.085,lo-.022),Math.Min(.085,hi+.022));
        double adjusted=Math.Clamp(c+delta,0,1)-c-target;
        if(!train){baseError+=target*target;resultError+=adjusted*adjusted;}
        return err;
    }
    static double baseError,resultError;
    static int Main()
    {
        if(Environment.UserName!="WDAGUtilityAccount")return 2;
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        for(int i=0;i<w.Length;i++)w[i]=(R()-.5)*.65;
        for(int epoch=1;epoch<=5200;epoch++)
        {
            Array.Clear(grad);
            for(int i=0;i<128;i++)Score(true);
            for(int j=0;j<w.Length;j++)
            {
                double g=grad[j]/128;
                m[j]=.9*m[j]+.1*g;
                v[j]=.999*v[j]+.001*g*g;
                w[j]-=(epoch>4200?.0007:.004)*m[j]/(Math.Sqrt(v[j])+1e-8);
            }
        }
        for(int i=0;i<30000;i++)Score(false);
        Console.WriteLine($"MSE {baseError/30000:F9} -> {resultError/30000:F9}");
        for(int i=0;i<N;i++)Console.WriteLine(string.Join(", ",w.Skip(i*6).Take(6).Select(x=>x.ToString("F8"))));
        return resultError<baseError?0:1;
    }
}