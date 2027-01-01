using System.IO.Compression;
using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

public static partial class GgufModels
{
    internal static readonly ModelPart WindowsRuntime=new("llama-b13171-bin-win-vulkan-x64.zip",
        39010051L,"71436F810FCE3195CE5F90603184CC14DA31F5401C60D1624EF8C723FF74A0CD");
    internal const string RuntimeSource="https://github.com/ggml-org/llama.cpp/releases/download/b13171/";
    internal static async Task<bool> RuntimeReady(CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new NotSupportedException(I18n.Diagnostic("This local output requires Windows x64.", "5e9c106cb2f7"));
        using var lease=new Files();
        try{await RuntimeFiles(lease,ct).ConfigureAwait(false);return true;}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if(Directory.Exists(PrivateRuntime))throw new FormatException(
                "The private llama.cpp runtime is incomplete or modified, so check the profile of the llama-b13171-win-x64 folder.");
            return false;
        }
    }

    internal static async Task SetupRuntime(string archive,CancellationToken ct)
    {
        using var files=new Files();
        var input=files.Hold(archive);
        await Verify(input,WindowsRuntime,ct).ConfigureAwait(false);
        input.Position=0;
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        var items=zip.Entries.Where(e=>e.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) ||
            e.Name==Executable || e.Name.StartsWith("LICENSE",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(items.Length is <31 or >36 || items.Any(e=>e.FullName!=e.Name ||
            e.Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || e.Length<1) ||
            items.DistinctBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).Count()!=items.Length ||
            items.Sum(x=>x.Length)>135_000_000L)throw new InvalidDataException(I18n.Diagnostic("Invalid term package.", "9407953ddc46"));
        string destination=PrivateRuntime;
        string work=destination+".install";
        if(Directory.Exists(destination) || Directory.Exists(work))throw new IOException(I18n.Diagnostic("The time folder is already occupied.", "f6a335cfadb5"));
        Directory.CreateDirectory(work);
        var created=new List<string>();
        try
        {
            foreach(var entry in items)
            {
                ct.ThrowIfCancellationRequested();
                if((File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                string target=Path.Combine(work,entry.Name);
                await using var src=entry.Open();
                await using var dst=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
                created.Add(target);
                await src.CopyToAsync(dst,ct).ConfigureAwait(false);
                if(dst.Length!=entry.Length)throw new InvalidDataException();
            }
            using(var check=new Files())await VerifyRuntime(check,work,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            if(LocalUsers.Locked || PrivateRuntime!=destination)throw new OperationCanceledException();
            Directory.Move(work,destination);
        }
        catch
        {
            if(Directory.Exists(work) && (File.GetAttributes(work)&FileAttributes.ReparsePoint)==0)
            {
                foreach(string item in created)try{File.Delete(item);}catch(IOException){}
                try{Directory.Delete(work,false);}catch(IOException){}
            }
            throw;
        }
    }

    internal static string SetupDetails(ModelEdition model)
    {
        var total=model.LocalConversion?OguzSources().Sum(x=>x.Bytes):model.Bytes;
        var needed=total+(model.LocalConversion?model.Bytes:0)+2L*1024*1024*1024+180_000_000;
        return (model.LocalConversion?
            $"Original of {model.Publisher} · {total/1e9:N2} GB with configuration. Local conversion to Q4_K_M · {model.Bytes/1e9:N2} GB. Original parts are removed after successful testing.":
            $"Finished GGUF · {model.Bytes/1e9:N2} GB. The app takes over the built-in tokenizer and the appropriate profile.")+
            $"\nFor example, the first device {needed/1073741824d:N1} Allow GiB free space, including 2 GiB reserve."+
            "\nIf the tested Windows runtime is missing, the app also loads llama.cpp b13171 from GitHub (39 MB) into the profile.";
    }
}
