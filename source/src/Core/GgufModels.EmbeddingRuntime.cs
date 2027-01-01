using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

public static partial class GgufModels
{
    // b13171 Windows x64 llama.h only. RuntimeFiles verifies and holds the complete DLL inventory
    // before the ABI is used. All native state belongs to a single short-lived CLI process.
    [StructLayout(LayoutKind.Explicit,Size=80)]
    private struct ModelParams
    {
        [FieldOffset(0)]public nint Devices;
        [FieldOffset(16)]public int GpuLayers;
    }
    [StructLayout(LayoutKind.Explicit,Size=176)]
    private struct ContextParams
    {
        [FieldOffset(0)]public uint Context;
        [FieldOffset(4)]public uint Batch;
        [FieldOffset(8)]public uint MicroBatch;
        [FieldOffset(12)]public uint Sequences;
        [FieldOffset(28)]public int Threads;
        [FieldOffset(32)]public int BatchThreads;
        [FieldOffset(44)]public int Pooling;
        [FieldOffset(48)]public int Attention;
        [FieldOffset(144)]public byte Embeddings;
        [FieldOffset(145)]public byte Offload;
        [FieldOffset(147)]public byte OpOffload;
    }
    [StructLayout(LayoutKind.Explicit,Size=56)]
    private struct EmbeddingBatch
    {
        [FieldOffset(0)]public int Count;
        [FieldOffset(8)]public nint Tokens;
        [FieldOffset(48)]public nint Outputs;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint LoadLibraryExW(string path,nint file,uint flags);
    private delegate ModelParams ModelDefaults();
    private delegate ContextParams ContextDefaults();
    private delegate nint LoadModel([MarshalAs(UnmanagedType.LPUTF8Str)] string path,ModelParams args);
    private delegate nint LoadContext(nint model,ContextParams args);
    private delegate void BackendLoad([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    private delegate nint DeviceByName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    private delegate void MemoryInfo(nint device,out nuint free,out nuint total);
    private delegate nint NativePtr(nint target);
    private delegate int NativeInt(nint target);
    private delegate void NativeFree(nint target);
    private delegate void NativeInit();
    private delegate void MemoryClear(nint memory,byte data);
    private delegate int Tokenize(nint vocab,byte[] text,int length,[Out]int[] tokens,int max,byte special,byte parse);
    private delegate int Evaluate(nint ctx,EmbeddingBatch batch);
    private delegate nint ReadVector(nint ctx,int seq);
    private delegate void NativeLog(int level,nint line,nint user);
    private delegate void SetNativeLog(NativeLog callback,nint user);
    private static readonly NativeLog Silent=(_,_,_)=>{};

    private static string[] RankLocal(string path,string lang,string query,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows() || IntPtr.Size!=8)throw new PlatformNotSupportedException();
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        var backend=LoadLibraryExW(Path.Combine(Runtime,"ggml-base.dll"),0,0x900);
        var ggml=LoadLibraryExW(Path.Combine(Runtime,"ggml.dll"),0,0x900);
        var llama=LoadLibraryExW(Path.Combine(Runtime,"llama.dll"),0,0x900);
        if(backend==0 || ggml==0 || llama==0)throw new DllNotFoundException();
        T Api<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(
            NativeLibrary.GetExport(name is "ggml_backend_dev_memory" or "ggml_backend_dev_description"?backend:
                name.StartsWith("ggml_",StringComparison.Ordinal)?ggml:llama,name));
        Api<SetNativeLog>("llama_log_set")(Silent,0);
        Api<BackendLoad>("ggml_backend_load_all_from_path")(Runtime);
        Api<NativeInit>("llama_backend_init")();
        var mp=Api<ModelDefaults>("llama_model_default_params")();
        var cp=Api<ContextDefaults>("llama_context_default_params")();
        var dev=Api<DeviceByName>("ggml_backend_dev_by_name");
        var memory=Api<MemoryInfo>("ggml_backend_dev_memory");
        var describe=Api<NativePtr>("ggml_backend_dev_description");
        nint best=0;
        nuint available=0;
        for(int i=0;i<12;i++)
        {
            var device=dev("Volcano"+i);
            if(device==0)continue;
            var name=Marshal.PtrToStringUTF8(describe(device))??"";
            if(!name.Contains("NVIDIA") && !name.Contains("Radeon RX") && !name.Contains("Intel Arc"))continue;
            memory(device,out var free,out _);
            if(free<1_850_000_000 || free<=available)continue;
            available=free;best=device;
        }
        var devices=GCHandle.Alloc(new nint[]{best,0},GCHandleType.Pinned);
        nint model=0,context=0;
        try
        {
            bool tr=lang=="tr";
            mp.GpuLayers=best==0?0:999;
            if(best!=0)mp.Devices=devices.AddrOfPinnedObject();
            model=Api<LoadModel>("llama_model_load_from_file")(path,mp);
            if(model==0)throw new InvalidDataException();
            var vocab=Api<NativePtr>("llama_model_get_vocab")(model);
            int width=Api<NativeInt>("llama_model_n_embd_out")(model);
            if(vocab==0 || width!=(tr?2048:1024))throw new InvalidDataException();
            cp.Context=cp.Batch=cp.MicroBatch=512;
            cp.Sequences=1;
            cp.Threads=cp.BatchThreads=Math.Clamp(Environment.ProcessorCount/2,1,8);
            cp.Pooling=tr?1:3; // mean vs last
            cp.Attention=tr?1:0; // bidirectional vs causal
            cp.Embeddings=1;
            if(best==0)cp.Offload=cp.OpOffload=0;
            context=Api<LoadContext>("llama_init_from_model")(model,cp);
            if(context==0 || Api<NativeInt>("llama_pooling_type")(context)!=cp.Pooling)throw new InvalidDataException();
            var mem=Api<NativePtr>("llama_get_memory")(context);
            var reset=Api<MemoryClear>("llama_memory_clear");
            var tokenize=Api<Tokenize>("llama_tokenize");
            var decode=Api<Evaluate>("llama_decode");
            var embedding=Api<ReadVector>("llama_get_embeddings_seq");
            var tokens=new int[512];
            var flags=Enumerable.Repeat((byte)1,512).ToArray();
            float[] Encode(string text)
            {
                token.ThrowIfCancellationRequested();
                if(mem!=0)reset(mem,1);
                var bytes=Encoding.UTF8.GetBytes(text);
                int n=tokenize(vocab,bytes,bytes.Length,tokens,tokens.Length,1,0);
                if(n<=0 || n>tokens.Length)throw new InvalidDataException();
                var tok=GCHandle.Alloc(tokens,GCHandleType.Pinned);
                var mask=GCHandle.Alloc(flags,GCHandleType.Pinned);
                try
                {
                    var batch=new EmbeddingBatch{Count=n,Tokens=tok.AddrOfPinnedObject(),Outputs=mask.AddrOfPinnedObject()};
                    if(decode(context,batch)!=0)throw new InvalidDataException();
                    var ptr=embedding(context,0);
                    if(ptr==0)throw new InvalidDataException();
                    float[] vector=new float[width];
                    Marshal.Copy(ptr,vector,0,width);
                    var norm=Math.Sqrt(vector.Sum(x=>(double)x*x));
                    if(!double.IsFinite(norm) || norm<=1e-12)throw new InvalidDataException();
                    for(int i=0;i<width;i++)vector[i]=(float)(vector[i]/norm);
                    return vector;
                }
                finally{mask.Free();tok.Free();}
            }
            var instruction=tr?"Yönerge: Bir soru verildiğinde, soruyu yanıtlayan pasajları getirin\nSorgu: ":
                "Instruct: Given a user request, retrieve the matching download manager action\nQuery: ";
            var question=Encode(instruction+query);
            // Combine semantic similarity with exact matches for distinctive words. Common
            // terms such as "download" and short function words should not dominate the search.
            var culture=System.Globalization.CultureInfo.GetCultureInfo(lang);
            HashSet<string> Words(string value)=>System.Text.RegularExpressions.Regex
                .Matches(value.ToLower(culture).Normalize(),@"[\p{L}\p{N}]+")
                .Select(x=>x.Value).Where(w=>(w.Length>=4 || w is "zip" or "rar" or "vpn" or "nzb" or "ocr") &&
                    w is not ("dosyasını" or "dosya" or "dosyaları" or "nasıl" or "kann" or "file" or "datei")).ToHashSet(StringComparer.Ordinal);
            var terms=Words(query);
            var actions=Engine.SearchableActions().Select(a=>(a.Id,Text:Passage(a,lang)))
                .Select(a=>(a.Id,a.Text,Terms:Words(a.Text))).ToArray();
            var frequency=actions.SelectMany(a=>a.Terms).CountBy(word=>word).ToDictionary();
            var scores=new List<(string Id,double Score)>();
            foreach(var item in actions)
            {
                // No instruction on documents. No padding or truncation. Never combine two vector spaces.
                var vector=Encode(item.Text);
                double dot=0;
                for(int i=0;i<width;i++)dot+=question[i]*vector[i];
                double exact=item.Terms.Where(terms.Contains)
                    .Sum(word=>Math.Min(0.32,0.032*word.Length)/frequency[word]);
                scores.Add((item.Id,dot+Math.Min(0.4,exact)));
            }
            AiPreferences.RequireLocal();
            return scores.OrderByDescending(x=>x.Score).Select(x=>x.Id).ToArray();
        }
        finally
        {
            if(context!=0)Api<NativeFree>("llama_free")(context);
            if(model!=0)Api<NativeFree>("llama_model_free")(model);
            devices.Free();
            Api<NativeInit>("llama_backend_free")();
        }
    }
}
