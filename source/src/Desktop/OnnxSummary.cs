using MultiTunnelDL.Core;
#if MTDL_GENAI
using Microsoft.ML.OnnxRuntimeGenAI;
using Windows.ApplicationModel;
#endif

// Explicit packaging option. Only a Phi-3 Mini 4K Instruct CPU model included and signed
// with the app package is eligible. No runtime model paths, custom operators or remote fetch.
internal sealed class OnnxSummary:ILocalSummarizer
{
#if MTDL_GENAI
    private static readonly SemaphoreSlim Slot=new(1,1);
    private static string? ModelFolder()
    {
        if(OfflineTestGuard.IsSealed)return null;
        try{
            var app=Package.Current;
            if(app.SignatureKind is not (PackageSignatureKind.Store or PackageSignatureKind.Enterprise))return null;
            string root=app.InstalledLocation.Path;
            if(string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\",StringComparison.Ordinal))return null;
            string folder=Path.Combine(root,"Models","Phi3");
            return LocalModelPackage.HasDecoder(root)?folder:null;
        }catch(Exception e) when(e is not OutOfMemoryException){return null;}
    }
    internal static bool Included=>true;
    public bool IsReady()=>ModelFolder()!=null;
    public Task<string?> Summarize(string text,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        string path=ModelFolder()??throw new NotSupportedException();
        if(!Slot.Wait(0))throw new NotSupportedException();
        try{
            using var env=new OgaHandle();
            using var model=new Model(path);
            token.ThrowIfCancellationRequested();
            using var tokenizer=new Tokenizer(model);
            using var input=tokenizer.Encode(LocalDecoding.Prompt(text));
            if(input.NumSequences!=1 || input[0].Length>LocalDecoding.MaxInputTokens)return Task.FromResult<string?>(null);
            using var settings=new GeneratorParams(model);
            settings.SetSearchOption("max_length",input[0].Length+LocalDecoding.MaxOutputTokens+1);
            settings.SetSearchOption("do_sample",false);
            using var stream=tokenizer.CreateStream();
            using var generator=new Generator(model,settings);
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            generator.AppendTokenSequences(input);
            string Next(){
                generator.GenerateNextToken();
                return stream.Decode(generator.GetSequence(0)[^1]);
            }
            return Task.FromResult(LocalDecoding.Read(generator.IsDone,Next,token));
        }finally{Slot.Release();}
    }
#else
    // Folder build: only the fixed, project-signed pack beside this app.
    private readonly SignedPhi3 local=new();
    internal static bool Included=>SignedPhi3.Installed;
    public bool IsReady()=>local.IsReady();
    public Task<string?> Summarize(string text,CancellationToken token)=>local.Summarize(text,token);
#endif
}
