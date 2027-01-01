using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Imaging;
using Microsoft.Windows.AI.Video;

// Fixed protocol, one scaler per preview. No file names, URLs or models are accepted.
if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
try
{
    using var input = new BinaryReader(Console.OpenStandardInput());
    using var output = new BinaryWriter(Console.OpenStandardOutput());
    int w=input.ReadInt32(), h=input.ReadInt32(), count=input.ReadInt32();
    if(w is <1 or >480 || h is <1 or >270 || count is <1 or >8) return 3;
    var state=VideoScaler.GetReadyState();
    Console.Error.WriteLine(state);
    using var scaler = await VideoScaler.CreateAsync();
    byte[] raw=new byte[w*h*3], dst=new byte[w*h*12];
    using var source=ImageBuffer.CreateForBuffer(raw.AsBuffer(),ImageBufferPixelFormat.Bgr8,w,h,w*3);
    using var target=ImageBuffer.CreateForBuffer(dst.AsBuffer(),ImageBufferPixelFormat.Bgr8,w*2,h*2,w*6);
    var options=new VideoScalerOptions();
    for(int frame=0;frame<count;frame++)
    {
        input.BaseStream.ReadExactly(raw);
        var result=scaler.ScaleImageBuffer(source,target,options);
        if(result.Status!=VideoScalerStatus.Success)return 10+(int)result.Status;
        target.CopyToByteArray(dst);
        output.Write(dst);
        output.Flush();
    }
    return 0;
}
catch(Exception error) { Console.Error.WriteLine($"{error.GetType().Name} {error.HResult:X8} {error.StackTrace}");return error.HResult; }
