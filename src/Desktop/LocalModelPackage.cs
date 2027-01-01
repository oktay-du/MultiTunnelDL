using System.Text.Json;
using MultiTunnelDL.Core;

// Preflight for our optional, package-signed CPU decoder layout. Never infer
// publisher trust from these checks. Only the package loader may choose a path.
internal static class LocalModelPackage
{
    private static bool Ordinary(string path, bool folder=false)
    {
        const FileAttributes invalid=FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline;
        var flags=File.GetAttributes(path);
        if((flags&invalid)!=0 || flags.HasFlag(FileAttributes.Directory)!=folder)return false;
        return folder || new FileInfo(path).Length>0;
    }

    internal static bool HasDecoder(string installation)
    {
        try
        {
            if(!Path.IsPathFullyQualified(installation) || installation.StartsWith(@"\\",StringComparison.Ordinal)
                || !Ordinary(installation,true))return false;
            string models=Path.Combine(installation,"Models");
            string dir=Path.Combine(models,"Phi3");
            if(!Ordinary(models,true) || !Ordinary(dir,true))return false;
            var file=Path.Combine(dir,"genai_config.json");
            if(!Ordinary(file) || !Ordinary(Path.Combine(dir,"tokenizer.json")))return false;
            using var stream=File.OpenRead(file);
            if(stream.Length>262144)return false;
            using var config=JsonDocument.Parse(stream,new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false});
            var root=config.RootElement;
            var model=root.GetProperty("model");
            if(model.GetProperty("type").GetString()!="phi3" ||
                model.GetProperty("context_length").GetInt32()<LocalDecoding.MaxInputTokens+LocalDecoding.MaxOutputTokens+1)
                return false;
            if(root.EnumerateObject().Any(field=>field.Name is not ("model" or "search")) ||
                model.EnumerateObject().Any(field=>field.Name is "encoder" or "vision" or "embedding" or "speech" or "encoder_decoder_init"))
                return false;
            var decoder=model.GetProperty("decoder");
            var name=decoder.GetProperty("filename").GetString();
            if(name is not {Length:>5 and <=128} || !name.EndsWith(".onnx",StringComparison.OrdinalIgnoreCase)
                || !char.IsAsciiLetterOrDigit(name[0]) || name.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
                || decoder.TryGetProperty("pipeline",out _))return false;
            if(decoder.TryGetProperty("session_options",out var opts)){
                foreach(var field in opts.EnumerateObject()){
                    if(field.Name=="provider_options"){
                        if(field.Value.ValueKind!=JsonValueKind.Array || field.Value.GetArrayLength()!=0)return false;
                    }
                    else if(field.Name is not ("log_id" or "intra_op_num_threads" or "inter_op_num_threads" or
                        "enable_cpu_mem_arena" or "enable_mem_pattern" or "log_severity_level" or "graph_optimization_level"))
                        return false;
                }
            }
            return Ordinary(Path.Combine(dir,name));
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){return false;}
    }
}
