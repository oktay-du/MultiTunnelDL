namespace MultiTunnelDL.Core;

// The caller must supply every pixel. The interface never reads a filename, a window,
// the clipboard or a remote address. Only positions are returned, just like text_find.
public sealed record OcrFindRequest(int Width,int Height,byte[] Gray8,string Query,string? Language=null);
public sealed record OcrFindResult(string Language,int Lines,int Characters,int[] MatchingLines);

public static class OcrSearch
{
    public const int MaxPixels=45000;
    static readonly SemaphoreSlim Slot=new(1,1);

    public static Task<string[]> Languages(CancellationToken token)=>
        Run<string[]>(()=>OperatingSystem.IsWindows()?LocalVision.InstalledLanguages():[],token);

    public static Task<OcrFindResult> Find(OcrFindRequest request,CancellationToken token)
    {
        AiPreferences.RequireLocal();
        if(request is not { Width:>=1 and <=4096, Height:>=1 and <=4096,Gray8.Length:>0 and <=MaxPixels }
           || request.Width*request.Height!=request.Gray8.Length)
            throw new FormatException(I18n.Diagnostic("Specify a grayscale image with one byte per pixel and a maximum of 45,000 pixels.", "d550238c9da6"));
        if(string.IsNullOrWhiteSpace(request.Query) || request.Query.Length>256 || request.Query.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Specify a single-line search text with a maximum of 256 characters.", "677b9a250d0b"));
        string tag=request.Language??"";
        if(tag.Length>85 || tag.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-'))
            throw new FormatException(I18n.Diagnostic("Invalid language abbreviation.", "e8199c063ed7"));
        return Run(()=>{
            if(tag.Length>0)
                tag=LocalVision.InstalledLanguages().FirstOrDefault(x=>string.Equals(x,tag,StringComparison.OrdinalIgnoreCase))
                    ??throw new FormatException(I18n.Diagnostic("The selected OCR language is not installed.", "163f2cd02aa4"));
            var pixels=new byte[request.Gray8.Length*4];
            try
            {
                for(int i=0;i<request.Gray8.Length;i++){
                    int start=i*4;
                    pixels[start]=pixels[start+1]=pixels[start+2]=request.Gray8[i];
                    pixels[start+3]=255;
                }
                token.ThrowIfCancellationRequested();
                string text=LocalVision.Recognize(new VisionFrame(request.Width,request.Height,pixels),tag);
                string[] lines=text.Length==0?[]:text.ReplaceLineEndings("\n").Split('\n');
                string term=request.Query.Trim();
                int[] matches=Enumerable.Range(0,lines.Length)
                    .Where(i=>lines[i].Contains(term,StringComparison.OrdinalIgnoreCase)).Select(i=>i+1).ToArray();
                return new OcrFindResult(tag.Length==0?"auto":tag,lines.Length,text.Length,matches);
            }
            finally {Array.Clear(pixels);}
        },token);
    }

    private static async Task<T> Run<T>(Func<T> work,CancellationToken token)
    {
        AiPreferences.RequireLocal();
        token.ThrowIfCancellationRequested();
        // Stdio clients may request the language list and search on the same turn.
        // Wait asynchronously, then recheck the local permission before touching pixels.
        await Slot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AiPreferences.RequireLocal();
            var result=await Task.Run(work,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            return result;
        }
        catch(NotSupportedException){throw new FormatException(I18n.Diagnostic("Windows OCR is not available here. Check installed languages with ocr-languages.", "f67a543db3f5"));}
        finally {Slot.Release();}
    }
}
