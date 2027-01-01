using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record VisionFrame(int Width,int Height,byte[] Bgra);
public sealed record VisionResult(VisionFrame Frame,string Backend,string? Notice)
{
    public string Adapter { get; init; }="unknown";
}

public static class LocalVision
{
    internal const string NativeHash="6505E191AB54BE84CDAC80DF5C070498F02C44A958103B03BE0EACC7604F2903";
    private static readonly Lazy<IntPtr> Module=new(Load);
    private static IntPtr Load()
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new PlatformNotSupportedException(I18n.Diagnostic("Windows image processing requires Windows x64.", "88480824ce7c"));
        string path=Path.Combine(AppContext.BaseDirectory,"MultiTunnelDL.Vision.dll");
        using var file=LocalShareFiles.Open(path);
        if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file),Convert.FromHexString(NativeHash)))
            throw new InvalidDataException(I18n.Diagnostic("The image library does not fit this build.", "73feff446297"));
        return NativeLibrary.Load(path,typeof(LocalVision).Assembly,DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Compute([In] byte[] model,int n,[In] float[] input,int count,[Out] float[] output,int capacity,int w,int h,int device,out int adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Languages([Out] StringBuilder text,int capacity);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Recognise([In] byte[] pixels,int n,int w,int h,string tag,[Out] StringBuilder text,int capacity);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Frame(string filename,int ms,[Out] byte[] pixels,int capacity,out int width,out int height);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int PdfCount(string filename,out int count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DecodeImage([In] byte[] encoded,int length,[Out] byte[] pixels,int capacity,out int width,out int height);

    internal static T Function<T>(string name) where T:Delegate=>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Module.Value,name));

    private static void Check(int result,string operation)
    {
        if(result==unchecked((int)0x80070032) && operation=="Windows Local Text Recognition")
            throw new NotSupportedException(I18n.Diagnostic("Windows does not provide text recognition. Use \"Identification ...\" for individual printed numbers.", "544b16f432d0"));
        if(result<0)throw new NotSupportedException($"{operation} {I18n.Diagnostic("Not available here (0x)", "f44df67358d2")}{result:X8}).");
    }

    public static void ValidateSize(int width,int height)
    {
        if(width is <1 or >4096 || height is <1 or >4096 || (long)width*height>2073600)
            throw new FormatException(I18n.Diagnostic("Please select an image up to 2,073,600 pixels and a maximum of 4096 pixels per page.", "ff6cc7189dff"));
    }
    private static void Validate(VisionFrame frame)
    {
        ValidateSize(frame.Width,frame.Height);
        if(frame.Bgra.Length!=frame.Width*frame.Height*4)throw new FormatException(I18n.Diagnostic("Invalid pixel data.", "aa9e46626d0c"));
    }

    public static FileStream OpenImage(string path)
    {
        if(Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp"))
            throw new FormatException(I18n.Diagnostic("Please select a local PNG, JPEG or BMP file.", "e86424cc85fa"));
        var file=LocalShareFiles.Open(path);
        if(file.Length is >0 and <=33554432)return file;
        file.Dispose();
        throw new FormatException(I18n.Diagnostic("Empty file or image larger than 32 MiB.", "55ac3fc5bde6"));
    }

    public static void SaveCopy(MemoryStream png,string file)
    {
        if(!Path.GetExtension(file).Equals(".png",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Please select a new PNG file.", "85629ce6f6a2"));
        string target=LocalShareFiles.ValidateVolumePath(file);
        LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);
        using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        png.CopyTo(output);
        output.Flush(true);
    }

    public static VisionFrame ReadStill(string path,int positionMs)
    {
        if(Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".mov" or ".m4v" or ".avi" or ".wmv" or ".mkv" or ".webm")
            || positionMs<0)throw new FormatException(I18n.Diagnostic("Select a local video and a valid position.", "ba29052dddd5"));
        using var input=LocalShareFiles.Open(path);
        var pixels=new byte[1920*1080*4];
        Check(Function<Frame>("VideoStill")(input.Name,positionMs,pixels,pixels.Length,out int w,out int h),"Video image");
        ValidateSize(w,h);
        Array.Resize(ref pixels,w*h*4);
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        return new(w,h,pixels);
    }
    internal static int PdfPages(string path)
    {
        if(!Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a PDF file.", "1c83f520e236"));
        using var input=LocalShareFiles.Open(path,true);
        Check(Function<PdfCount>("LocalPdfPageCount")(input.Name,out int count),"Local PDF reader");
        if(count is <1 or >12000)throw new FormatException(I18n.Diagnostic("Invalid PDF page number.", "dd8bfface737"));
        return count;
    }
    internal static VisionFrame PdfPage(string path,int index)
    {
        if(index<0 || !Path.GetExtension(path).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a PDF page.", "bb308f424203"));
        using var input=LocalShareFiles.Open(path,true);
        var pixels=new byte[1920*1080*4];
        Check(Function<Frame>("LocalPdfPage")(input.Name,index,pixels,pixels.Length,out int w,out int h),"Local PDF reader");
        ValidateSize(w,h);
        Array.Resize(ref pixels,w*h*4);
        return new(w,h,pixels);
    }
    internal static VisionFrame DecodeLocalImage(byte[] encoded)
    {
        if(encoded.Length is <1 or >24*1024*1024)throw new FormatException(I18n.Diagnostic("Check image data for local text recognition.", "d97e35db72c2"));
        var pixels=new byte[1920*1080*4];
        Check(Function<DecodeImage>("LocalDecodeImage")(encoded,encoded.Length,pixels,pixels.Length,out int w,out int h),"Local document image");
        ValidateSize(w,h);Array.Resize(ref pixels,w*h*4);
        return new(w,h,pixels);
    }

    public static string[] InstalledLanguages()
    {
        AiPreferences.RequireLocal();
        var list=new StringBuilder(8192);
        Check(Function<Languages>("InstalledOcrLanguages")(list,list.Capacity),"Windows Local Text Recognition");
        return list.ToString().Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Where(tag=>tag.Length<=85 && tag.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string Recognize(VisionFrame frame)=>Recognize(frame,"");

    public static string Recognize(VisionFrame frame,string tag)
    {
        if(tag.Length>85 || tag.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-'))throw new FormatException(I18n.Diagnostic("Invalid OCR language.", "472286391744"));
        AiPreferences.RequireLocal();
        Validate(frame);
        var text=new StringBuilder(32768);
        Check(Function<Recognise>("ReadImageTextForLanguage")(frame.Bgra,frame.Bgra.Length,frame.Width,frame.Height,tag,text,text.Capacity),"Windows Local Text Recognition");
        AiPreferences.RequireLocal();
        return text.ToString();
    }


    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OpenBatch([In] byte[] model,int count,int width,int height,int device,out nint session);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Predict(nint session,[In] float[] input,int n,[Out] float[] output,int size,out int adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EndBatch(nint session);

    // Only for the synchronous loop in MotionPreview, never across an await.
    internal sealed class Batch:IDisposable
    {
        private readonly int thread=Environment.CurrentManagedThreadId;
        private nint handle;
        private (int Width,int Height,int Device) shape;
        private void VerifyThread(){
            if(Environment.CurrentManagedThreadId!=thread)throw new InvalidOperationException("Wrong preview thread.");
        }
        internal int Sessions {get;private set;}
        internal int Evaluate(float[] input,float[] output,int w,int h,int device,out int kind)
        {
            VerifyThread();
            if(handle!=0 && shape!=(w,h,device))Dispose();
            if(handle==0){
                var data=LocalVisionModel.Onnx(w,h);
                Check(Function<OpenBatch>("OpenPreviewSession")(data,data.Length,w,h,device,out handle),"Windows ML");
                if(handle==0)throw new InvalidDataException(I18n.Diagnostic("No model session.", "fbb4c59d3b52"));
                shape=(w,h,device);
                Sessions++;
            }
            return Function<Predict>("RunPreviewFrame")(handle,input,input.Length,output,output.Length,out kind);
        }
        public void Dispose(){
            VerifyThread();
            if(handle==0)return;
            Check(Function<EndBatch>("ClosePreviewSession")(handle),"Windows ML");
            handle=0;
        }
    }
    public static VisionResult Enhance(VisionFrame frame,string mode,CancellationToken token)=>Enhance(frame,mode,token,null);

    internal static VisionResult Enhance(VisionFrame frame,string mode,CancellationToken token,Batch? batch)
    {
        AiPreferences.RequireLocal();
        Validate(frame);
        if(mode is not ("cpu" or "winml" or "directx" or "auto"))throw new FormatException(I18n.Diagnostic("Unknown image mode.", "e4f5ec17690b"));
        token.ThrowIfCancellationRequested();
        int w=frame.Width,h=frame.Height,stride=w+2;
        var input=new float[3*(w+2)*(h+2)];
        var output=new float[12*w*h];
        for(int y=0;y<h+2;y++)
        {
            token.ThrowIfCancellationRequested();
            int row=Math.Clamp(y-1,0,h-1)*w;
            for(int x=0;x<w+2;x++)
            {
                int i=(row+Math.Clamp(x-1,0,w-1))*4;
                for(int c=0;c<3;c++)
                    input[c*stride*(h+2)+y*stride+x]=frame.Bgra[i+c]*(frame.Bgra[i+3]/255f);
            }
        }
        string actual=mode,reason="",adapter="unknown";
        if(mode!="cpu")
        {
            try
            {
                int device=mode=="winml"?1:3;
                int status,kind;
                if(batch!=null)status=batch.Evaluate(input,output,w,h,device,out kind);
                else{
                    var run=Function<Compute>("RunTileInfo");
                    var data=LocalVisionModel.Onnx(w,h);
                    status=run(data,data.Length,input,input.Length,output,output.Length,w,h,device,out kind);
                }
                Check(status,"Windows ML");
                actual=mode=="winml"?"winml":"directx";
                adapter=kind switch{
                    1 when actual=="winml"=>"cpu",
                    2 when actual=="directx"=>"hardware",
                    3 when actual=="directx"=>"software",
                    4 when actual=="directx"=>"remote",
                    _=>"unknown"
                };
            }
            catch(Exception e) when(mode=="auto" && e is (NotSupportedException or DllNotFoundException or FileNotFoundException))
            {
                actual="cpu";
                reason="Windows ML with DirectX not available. The CPU processed the image.";
            }
        }
        if(actual=="cpu")LocalVisionModel.Cpu(input,output,w,h,token);
        var bytes=new byte[16*w*h];
        for(int y=0;y<h;y++)
        {
            token.ThrowIfCancellationRequested();
            for(int x=0;x<w;x++)
                for(int k=0;k<4;k++)
                {
                    int i=((2*y+k/2)*2*w+2*x+k%2)*4;
                    int alpha=frame.Bgra[(y*w+x)*4+3];
                    bytes[i+3]=(byte)alpha;
                    for(int c=0;c<3;c++)
                    {
                        float value=output[(4*c+k)*w*h+y*w+x];
                        if(!float.IsFinite(value))throw new InvalidDataException(I18n.Diagnostic("Invalid calculation result.", "fa71d1bda236"));
                        bytes[i+c]=alpha==0?(byte)0:(byte)Math.Clamp(MathF.Round(value*255f/alpha),0f,255f);
                    }
                }
        }
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        return new(new(w*2,h*2,bytes),actual,reason.Length==0?null:reason){Adapter=actual=="cpu"?"cpu":adapter};
    }
}
