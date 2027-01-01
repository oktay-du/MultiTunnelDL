using System.Numerics;
using System.Runtime.InteropServices;

// Fractional timeline. For 24 -> 60 the five instants across two source
// intervals are .4, .8, 1.2, 1.6, 2.0. No skipping a precomputed 100 fps queue.
internal sealed class WandCadence
{
    private double remaining;
    internal void Reset()=>remaining=0;
    internal int Next(double ratio,Span<double> fractions)
    {
        double before=remaining;
        double total=ratio+before;
        int count=(int)Math.Floor(total+1e-8);
        remaining=Math.Max(0,total-count);
        for(int i=0;i<count;i++)fractions[i]=Math.Min(1,(i+1-before)/ratio);
        return count;
    }
}

internal static class WandInterpolation
{
    // The renderer returns BGRA8 with a separate NVIDIA midpoint when available.
    // Search only within a half interval in that case. Avoid warping over cuts.
    internal static bool Cut(byte[] a,byte[] b,int length)
    {
        int sum=0,count=0;
        for(int i=1;i<length;i+=4076){sum+=Math.Abs(a[i]-b[i]);count++;}
        return sum>count*47;
    }
    private static int Score(byte[] a,byte[] b,int pos,int delta,int pitch)
    {
        int sum=0;
        for(int j=0;j<4;j++,pos+=4*pitch)
        {
            int q=pos+delta;
            sum+=Math.Abs(a[pos]-b[q])+Math.Abs(a[pos+16]-b[q+16])+
                 Math.Abs(a[pos+32]-b[q+32])+Math.Abs(a[pos+48]-b[q+48]);
        }
        return sum;
    }
    private static uint Mix(uint u,uint v,uint wb)
    {
        const uint mask=0x00ff00ff;
        uint wa=256-wb;
        uint rb=(((u&mask)*wa+(v&mask)*wb+0x00800080u)>>8)&mask;
        uint ga=(((u>>8&mask)*wa+(v>>8&mask)*wb+0x00800080u)&0xff00ff00u);
        return rb|ga;
    }
    private static readonly ParallelOptions workers=new(){MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount/3,1,6)};
    internal static void Render(byte[] a,byte[] b,byte[] dest,int w,int h,double t,bool motion)
        =>Transform(a,b,dest,w,h,t,motion,false);

    // Only take pixels from the last frame of the outgoing shot. A block
    // without a confident vector stays in place instead of crossing the cut.
    internal static bool Project(byte[] previous,byte[] last,byte[] dest,int w,int h,double fraction)
        =>Transform(previous,last,dest,w,h,fraction,true,true);

    private static bool Transform(byte[] a,byte[] b,byte[] dest,int w,int h,double t,bool motion,bool project)
    {
        int moving=0;
        const int block=32;
        int pitch=w*4;
        uint wb=(uint)Math.Round(256*t);
        Parallel.For(0,(h+block-1)/block,workers,row=>{
            var aa=MemoryMarshal.Cast<byte,uint>(a.AsSpan());
            var bb=MemoryMarshal.Cast<byte,uint>(b.AsSpan());
            var dd=MemoryMarshal.Cast<byte,uint>(dest.AsSpan());
            int y=row*block,ey=Math.Min(h,y+block);
            bool moved=false;
            for(int x=0;x<w;x+=block){
                int ex=Math.Min(w,x+block),dx=0,dy=0;
                bool search=motion && x>=16 && y>=16 && x+block+16<=w && y+block+16<=h;
                int pos=(y+8)*pitch+(x+8)*4+1;
                if(search){
                    int best=Score(a,b,pos,0,pitch);
                    if(best>42){
                        for(int step=8;step!=0;step>>=1){
                            int cx=dx,cy=dy;
                            for(int sx=-step;sx<=step;sx+=step)
                            for(int sy=-step;sy<=step;sy+=step){
                                if(sx==0 && sy==0)continue;
                                int vx=cx+sx,vy=cy+sy;
                                int score=Score(a,b,pos,vy*pitch+4*vx,pitch)+2*(Math.Abs(vx)+Math.Abs(vy));
                                if(score+7<best){dx=vx;dy=vy;best=score;}
                            }
                        }
                        if(best>360){dx=dy=0;}
                    }
                }
                int offA=-(int)Math.Round(dx*t)-(int)Math.Round(dy*t)*w;
                if(project){
                    // Keep sub-pixel motion. Rounding a one-pixel vector at
                    // 1/3 or 2/3 otherwise repeats a frame on a slow pan.
                    double vx=-dx*t,vy=-dy*t;
                    int ix=(int)Math.Floor(vx),iy=(int)Math.Floor(vy);
                    uint fx=(uint)Math.Round(256*(vx-ix)),fy=(uint)Math.Round(256*(vy-iy));
                    int offset=iy*w+ix;
                    for(int j=y;j<ey;j++){
                        int k=j*w+x;
                        if(dx==0 && dy==0){
                            bb.Slice(k,ex-x).CopyTo(dd.Slice(k,ex-x));
                            continue;
                        }
                        for(int end=j*w+ex;k<end;k++){
                            int z=k+offset;
                            uint upper=Mix(bb[z],bb[z+1],fx);
                            uint pixel=fy==0?upper:Mix(upper,Mix(bb[z+w],bb[z+w+1],fx),fy);
                            moved|=pixel!=bb[k];
                            dd[k]=pixel;
                        }
                    }
                    continue;
                }
                int offB=offA+dx+dy*w;
                for(int j=y;j<ey;j++){
                    int end=j*w+ex;
                    int k=j*w+x;
                    if (Vector.IsHardwareAccelerated)
                    {
                        var mask = new Vector<uint>(0x00ff00ffu);
                        var rounding = new Vector<uint>(0x00800080u);
                        int lanes = Vector<uint>.Count;
                        for (; k <= end - lanes; k += lanes)
                        {
                            var u = new Vector<uint>(aa.Slice(k + offA, lanes));
                            var v = new Vector<uint>(bb.Slice(k + offB, lanes));
                            var rb = (u & mask) * (256u - wb) + (v & mask) * wb + rounding;
                            var ga = ((u >> 8) & mask) * (256u - wb) + ((v >> 8) & mask) * wb + rounding;
                            ((rb >> 8 & mask) | (ga & ~mask)).CopyTo(dd.Slice(k, lanes));
                        }
                    }
                    // Scalar tail and portable fallback use the same 8-bit rounding.
                    for(;k<end;k++) dd[k]=Mix(aa[k+offA],bb[k+offB],wb);
                }
            }
            if(moved)Interlocked.Exchange(ref moving,1);
        });
        return moving!=0;
    }
}
