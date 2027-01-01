using System.Text;

namespace MultiTunnelDL.Core;

// A small, deterministic, four-output regression model for half-pixel reconstruction.
// Training uses synthetic anti-aliased edges and gradients only, never user files.
// Weight order is ONNX Conv [4,1,3,3]. CPU and WinML use identical coefficients.
internal static class LocalVisionModel
{
    private static readonly float[] Weights=ModelTrust.VisionWeights();
    internal static bool CheckTraining()=>Weights.AsSpan().SequenceEqual(Learn());

    private static float[] Learn()
    {
        var normal=new double[9,13];
        double[] patch=new double[9],target=new double[4];
        for(int a=0;a<32;a++)
        {
            double dx=Math.Cos(a*Math.PI/16),dy=Math.Sin(a*Math.PI/16);
            for(int i=-24;i<=24;i++)
            {
                double Edge(double x,double y)=>Math.Clamp(.5+(x*dx+y*dy+i/16.0)*1.8,0,1);
                for(int row=0;row<9;row++)
                {
                    double x=row%3-1,y=row/3-1;
                    double sum=0;
                    for(int k=0;k<4;k++)
                    {
                        double value=Edge(x+(k%2-.5)*.5,y+(k/2-.5)*.5);
                        if(row==4)target[k]=value;
                        sum+=value;
                    }
                    patch[row]=sum/4;
                }
                for(int r=0;r<9;r++)
                    for(int c=0;c<13;c++)normal[r,c]+=patch[r]*(c<9?patch[c]:target[c-9]);
            }
        }
        // Ridge regularisation keeps the normal matrix positive definite.
        for(int k=0;k<9;k++)normal[k,k]+=2;
        for(int k=0;k<9;k++)
        {
            double pivot=normal[k,k];
            for(int j=k;j<13;j++)normal[k,j]/=pivot;
            for(int i=0;i<9;i++)
            {
                if(i==k)continue;
                double factor=normal[i,k];
                for(int j=k;j<13;j++)normal[i,j]-=factor*normal[k,j];
            }
        }
        var weights=new float[36];
        for(int k=0;k<4;k++)
        {
            double sum=0;
            for(int i=0;i<9;i++)sum+=normal[i,9+k];
            for(int i=0;i<9;i++)weights[k*9+i]=(float)(normal[i,9+k]/sum);
        }
        return weights;
    }

    // Build just the fixed in-memory graph. No user model, operator list, external weights or file path.
    internal static byte[] Onnx(int width,int height)=>Graph(width,height,Weights);
    internal static byte[] Graph(int width,int height,float[] weights)
    {
        static byte[] V(int n)
        {
            var result=new List<byte>();
            while(n>=128){result.Add((byte)((n&127)|128));n>>=7;}
            result.Add((byte)n);
            return result.ToArray();
        }
        static byte[] Int(int id,int value)=>[..V(id*8),..V(value)];
        static byte[] Blob(int id,byte[] data)=>[..V(id*8+2),..V(data.Length),..data];
        static byte[] Text(int id,string value)=>Blob(id,Encoding.ASCII.GetBytes(value));
        static byte[] Shape(string name,params int[] dimensions)
        {
            byte[] shape=dimensions.SelectMany(d=>Blob(1,Int(1,d))).ToArray();
            byte[] tensor=[..Int(1,1),..Blob(2,shape)];
            return [..Text(1,name),..Blob(2,Blob(1,tensor))];
        }
        byte[] kernel=[..Text(1,"kernel_shape"),..Int(8,3),..Int(8,3),..Int(20,7)];
        byte[] node=[..Text(1,"x"),..Text(1,"w"),..Text(2,"y"),..Text(4,"Conv"),..Blob(5,kernel)];
        var raw=new byte[weights.Length*4];
        Buffer.BlockCopy(weights,0,raw,0,raw.Length);
        byte[] tensor=[..Int(1,4),..Int(1,1),..Int(1,3),..Int(1,3),..Int(2,1),..Text(8,"w"),..Blob(9,raw)];
        byte[] graph=[..Blob(1,node),..Text(2,"Local2x"),..Blob(5,tensor),
            ..Blob(11,Shape("x",3,1,height+2,width+2)),..Blob(12,Shape("y",3,4,height,width))];
        return [..Int(1,6),..Text(2,"MultiTunnelDL"),..Blob(7,graph),..Blob(8,Int(2,11))];
    }

    internal static void Cpu(float[] input,float[] output,int w,int h,CancellationToken token)
    {
        int stride=w+2;
        Parallel.For(0,3*h,new ParallelOptions{MaxDegreeOfParallelism=Math.Min(4,Environment.ProcessorCount),
            CancellationToken=token},line=>{
            int channel=line/h, y=line%h;
            int start=channel*stride*(h+2)+y*stride;
            for(int x=0;x<w;x++)
                for(int pos=0;pos<4;pos++)
                {
                    float sum=0;
                    for(int k=0;k<9;k++)
                        sum+=Weights[9*pos+k]*input[start+x+(k/3)*stride+k%3];
                    output[(channel*4+pos)*w*h+y*w+x]=sum;
                }
        });
    }
}
