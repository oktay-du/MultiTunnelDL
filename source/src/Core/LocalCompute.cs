using System.Diagnostics;

namespace MultiTunnelDL.Core;

public sealed record ComputeRequest(string Device);
public sealed record ComputeResult(string Device,int Width,int Height,double CpuMs,double? ModelMs,
    int? ChangedPixels,int? MaxChannelDelta,string Status)
{
    // Only a class from the device of this evaluation. No identifiers or driver details.
    public string Adapter { get; init; }="unknown";
}

// Only the synthetic pattern below is accepted. The caller cannot pass a model, a path or a URL.
public static class LocalCompute
{
    private static readonly SemaphoreSlim Slot=new(1,1);
    public static Task<ComputeResult> Compare(ComputeRequest request,CancellationToken token)=>Compare(request,token,null);
    public static async Task<ComputeResult> Compare(ComputeRequest request,CancellationToken token,IProgress<string>? progress)
    {
        AiPreferences.RequireLocal();
        if(request?.Device is not ("winml" or "directx"))
            throw new FormatException(I18n.Diagnostic("Select Windows ML with CPU or DirectX.", "68848394fec5"));
        token.ThrowIfCancellationRequested();
        if(!Slot.Wait(0))throw new FormatException(I18n.Diagnostic("An image comparison is already underway.", "227d915c194d"));
        try{
            Task<ComputeResult> Start(CancellationToken ct)=>Task.Run(()=>Measure(request.Device,ct),ct);
            var result=await (request.Device=="directx" && !OfflineTestGuard.IsSealed
                ? JarvisGpu.Run(new("benchmark"),progress,Start,token) : Start(token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            return result;
        }finally{Slot.Release();}
    }

    private static ComputeResult Measure(string device,CancellationToken token)
    {
        const int width=144,height=96;
        var pixels=new byte[width*height*4];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){
            int p=4*(y*width+x);
            pixels[p]=(byte)(x*255/(width-1));
            pixels[p+1]=(byte)((x/6+y/6)%2==0?249:34);
            pixels[p+2]=(byte)(y*255/(height-1));
            pixels[p+3]=255;
        }
        var image=new VisionFrame(width,height,pixels);
        static double Ms(long start)=>Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds,3);
        long begin=Stopwatch.GetTimestamp();
        var reference=LocalVision.Enhance(image,"cpu",token).Frame;
        double cpu=Ms(begin);
        if(device=="directx" && OfflineTestGuard.IsSealed)
            return new(device,reference.Width,reference.Height,cpu,null,null,null,"unavailable");
        try{
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            begin=Stopwatch.GetTimestamp();
            var output=LocalVision.Enhance(image,device,token);
            double model=Ms(begin);
            if(output.Backend!=device || output.Frame.Width!=reference.Width || output.Frame.Height!=reference.Height ||
                output.Frame.Bgra.Length!=reference.Bgra.Length)throw new InvalidDataException(I18n.Diagnostic("The computation path or data format differs.", "60535b8e065f"));
            int changed=0,delta=0;
            for(int i=0;i<reference.Bgra.Length;i+=4){
                int diff=0;
                for(int c=0;c<4;c++)diff=Math.Max(diff,Math.Abs(output.Frame.Bgra[i+c]-reference.Bgra[i+c]));
                if(diff>0)changed++;
                delta=Math.Max(delta,diff);
            }
            return new(device,reference.Width,reference.Height,cpu,model,changed,delta,"measured"){Adapter=output.Adapter};
        }
        catch(Exception e) when(e is NotSupportedException or DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(device,reference.Width,reference.Height,cpu,null,null,null,
                e is InvalidDataException?"invalid-output":"unavailable");
        }
    }
}
