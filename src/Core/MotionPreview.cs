namespace MultiTunnelDL.Core;

public sealed record PreviewPair(int RequestedMs,VisionFrame Before,VisionFrame After);
public sealed record PreviewSequence(PreviewPair[] Frames,string Backend,bool EndedEarly)
{
    public string Adapter {get;init;}="unknown";
    public int Sessions {get;init;}
}
public static class MotionPreview
{
    public const int Step=250;
    public const int Count=8;

    // One bounded, muted comparison. The timestamps are requests, not exact codec timestamps.
    public static PreviewSequence Compute(string? path,int startMs,string backend,CancellationToken token)
        =>Compute(path,startMs,backend,token,null);

    public static PreviewSequence Compute(string? path,int startMs,string backend,CancellationToken token,IProgress<string>? progress)
    {
        AiPreferences.RequireLocal();
        token.ThrowIfCancellationRequested();
        if(startMs<0 || startMs>int.MaxValue-Step*Count || backend is not ("cpu" or "winml" or "directx" or "auto" or "vsr"))
            throw new FormatException(I18n.Diagnostic("Invalid position or unknown path of calculation.", "173389dcbc7e"));
        if(backend is "cpu" or "winml" || !AiPreferences.Load().UsesScheduler)return ComputeFrames(path,startMs,backend,token);
        return JarvisGpu.Run(new("video-preview"),progress,
            ct=>Task.Run(()=>ComputeFrames(path,startMs,backend,ct),ct),token).GetAwaiter().GetResult();
    }

    private static PreviewSequence ComputeFrames(string? path,int startMs,string backend,CancellationToken token)
    {
        AiPreferences.RequireLocal();
        bool syntheticCpu=path==null && backend=="cpu" && OfflineTestGuard.IsSealed;
        using var priority=syntheticCpu ? null : PlaybackPriority.StartVideo(enhancement:true);
        long deadline=Environment.TickCount64+15000;
        while(!syntheticCpu && PlaybackPriority.Draining){
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            if(Environment.TickCount64>=deadline)throw new NotSupportedException("Local AI is still being released. Please try again.");
            token.WaitHandle.WaitOne(60);
        }
        var originals=new List<(int,VisionFrame)>();
        var frames=new List<PreviewPair>(Count);
        using var batch=new LocalVision.Batch();
        string used=backend,adapter="unknown";
        for(int i=0;i<Count;i++){
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            int ms=startMs+i*Step;
            VisionFrame still;
            try{still=path==null?Pattern(i):LocalVision.ReadStill(path,ms);}
            catch(NotSupportedException) when(i>0){break;}
            token.ThrowIfCancellationRequested();
            var small=Reduce(still);
            if(backend=="vsr"){originals.Add((ms,small));continue;}
            var computed=LocalVision.Enhance(small,used,token,batch);
            adapter=computed.Adapter;
            used=computed.Backend;
            frames.Add(new(ms,small,computed.Frame));
        }
        AiPreferences.RequireLocal();
        token.ThrowIfCancellationRequested();
        if(backend=="vsr")return LocalAiBridge.Video(originals,token);
        return new(frames.ToArray(),used,frames.Count!=Count){Adapter=adapter,Sessions=batch.Sessions};
    }

    private static VisionFrame Pattern(int i)
    {
        const int w=240,h=135;
        var bytes=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int p=4*(y*w+x);
            int dx=x-(36+i*23),dy=y-66;
            bool disc=dx*dx+dy*dy<28*28;
            bool grid=(x+y)%11==0;
            bytes[p]=(byte)(disc?52:grid?128:70);
            bytes[p+1]=(byte)(disc?184:grid?98:32);
            bytes[p+2]=(byte)(disc?248:grid?55:26);
            bytes[p+3]=255;
        }
        return new(w,h,bytes);
    }

    private static VisionFrame Reduce(VisionFrame input)
    {
        double scale=Math.Min(1,Math.Min(480d/input.Width,270d/input.Height));
        if(scale==1)return input;
        int w=Math.Max(1,(int)(input.Width*scale)),h=Math.Max(1,(int)(input.Height*scale));
        var data=new byte[w*h*4];
        for(int y=0;y<h;y++)for(int x=0;x<w;x++){
            int srcX=(2*x+1)*input.Width/(2*w),srcY=(2*y+1)*input.Height/(2*h);
            input.Bgra.AsSpan(4*(srcY*input.Width+srcX),4).CopyTo(data.AsSpan(4*(y*w+x)));
        }
        return new(w,h,data);
    }
}
