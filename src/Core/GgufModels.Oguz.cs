using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public static partial class GgufModels
{
    // Conversion recipe is pinned to this release only. Every tensor comes from the
    // published Oguz shards. No Python dependencies, third-party templates or remote code.
    internal static ModelPart[] OguzSources()=>[
        new("chat_template.jinja",361L,"89580CE397993E2BFF782AF044345715358118A115D9C791318023D10C9EC125"),
        new("config.json",1582L,"E59C0E3F0E354AB6D1F8BFFB8E7AAF833063B7AC69426E7BFBA35716E2DB93E6"),
        new("generation_config.json",251L,"7C574E9ED4F0BE4D13C29DB4FAE144039F9C521D9873D90DE8D0A6B3535552DA"),
        new("model.safetensors.index.json",32914L,"7780770A2E3B73E8239E621E452E7DA1134118337BA0AF2556AE4D4CE547149C"),
        new("tokenizer.json",10857496L,"AA44864E75F7B605F52C15EB1BA40CCFA836D854B2E6517333B406B6A19A9C72"),
        new("tokenizer_config.json",363L,"20FD6FF27B5667667E91C1E42D9E107D2F34C9287E7FD4FB4DB3C820A034CEDB"),
        new("model-00001-of-00004.safetensors",4976659192L,"448D1130E53CE2C8259E08664653E831D45CF9B0F77DF1DB5C05FA626762F5E3"),
        new("model-00002-of-00004.safetensors",4915924216L,"72E58B3F24B5BAD88B2BAB0AF2ADDEE8653FADD830DEA23B30DA9612953546CB"),
        new("model-00003-of-00004.safetensors",4915924272L,"3BC785C9F82A46C3507AFED78FB7C9B99E03B67A0A0A409438BF6E933B00B7E8"),
        new("model-00004-of-00004.safetensors",3254925000L,"B039135C8F1D922F4F65CC6F56F1676BD84A2DDDCE5F5037D54CAE28BDEC997B")
    ];

    internal static string SourcePath(string root,ModelPart part)
    {
        int pos=Array.FindIndex(OguzSources(),p=>p==part);
        if(pos<0)throw new InvalidDataException();
        return Path.Combine(root,"mtdl-oguz-1c1df4b7-"+(pos<6?part.File:
            (pos-5).ToString(System.Globalization.CultureInfo.InvariantCulture)+".safetensors.part"));
    }

    private sealed record Tensor(string Name,long[] Dims,int Type,FileStream Source,long Offset)
    {
        public long Bytes=>Dims.Length==1?4*Dims[0]:Dims[0]*Dims[1]/256*(Type==12?144:210);
    }
    private static List<Tensor> ReadOguzTensors(FileStream[] sources,JsonElement index)
    {
        var map=new Dictionary<string,(FileStream Source,JsonElement Tensor,long Start)>();
        var files=OguzSources();
        for(int i=6;i<10;i++)
        {
            var stream=sources[i];
            stream.Position=0;
            using var reader=new BinaryReader(stream,Encoding.UTF8,true);
            long n=reader.ReadInt64();
            if(n<1 || n>500000)throw new InvalidDataException();
            using var doc=JsonDocument.Parse(reader.ReadBytes((int)n));
            foreach(var pair in doc.RootElement.EnumerateObject())
            {
                if(pair.Name=="__metadata__")continue;
                if(index.GetProperty(pair.Name).GetString()!=files[i].File)throw new InvalidDataException();
                map.Add(pair.Name,(stream,pair.Value.Clone(),8+n));
            }
        }
        List<Tensor> plan=[];
        void Add(string name,string key,int type,params long[] dims)
        {
            if(!map.Remove(key+".weight",out var item))throw new InvalidDataException();
            var t=item.Tensor;
            var offsets=t.GetProperty("data_offsets");
            long begin=offsets[0].GetInt64(),end=offsets[1].GetInt64();
            if(t.GetProperty("dtype").GetString()!="BF16" ||
               !t.GetProperty("shape").EnumerateArray().Select(x=>x.GetInt64()).SequenceEqual(dims.Reverse()) ||
               begin<0 || end-begin!=dims.Aggregate(2L,(a,b)=>a*b) || end>item.Source.Length-item.Start)
                throw new InvalidDataException();
            plan.Add(new(name+".weight",dims,type,item.Source,item.Start+begin));
        }
        Add("output","lm_head",14,4096,144000);
        Add("output_norm","model.norm",0,4096);
        Add("token_embd","model.embed_tokens",12,4096,144000);
        for(int i=0;i<36;i++)
        {
            string block=FormattableString.Invariant($"blk.{i}."),layer=FormattableString.Invariant($"model.layers.{i}.");
            int split=i<=3 || i>=30 || i%3==0?14:12;
            Add(block+"attn_k",layer+"self_attn.k_proj",12,4096,1024);
            Add(block+"attn_k_norm",layer+"self_attn.k_norm",0,128);
            Add(block+"attn_norm",layer+"input_layernorm",0,4096);
            Add(block+"attn_output",layer+"self_attn.o_proj",12,4096,4096);
            Add(block+"attn_q",layer+"self_attn.q_proj",12,4096,4096);
            Add(block+"attn_q_norm",layer+"self_attn.q_norm",0,128);
            Add(block+"attn_v",layer+"self_attn.v_proj",split,4096,1024);
            Add(block+"ffn_down",layer+"mlp.down_proj",split,14336,4096);
            Add(block+"ffn_gate",layer+"mlp.gate_proj",12,4096,14336);
            Add(block+"ffn_norm",layer+"post_attention_layernorm",0,4096);
            Add(block+"ffn_up",layer+"mlp.up_proj",12,4096,14336);
        }
        if(map.Count!=0 || plan.Count!=399)throw new InvalidDataException();
        return plan;
    }

    private static void OguzHeader(BinaryWriter w,ModelEdition model,FileStream[] sources,List<Tensor> tensors)
    {
        JsonElement Data(int i){sources[i].Position=0;using var d=JsonDocument.Parse(sources[i]);return d.RootElement.Clone();}
        var config=Data(1);
        var sampling=Data(2);
        var tokenizer=Data(4);
        var tokenizerConfig=Data(5);
        sources[0].Position=0;
        using var text=new StreamReader(sources[0],Encoding.UTF8,false,1024,true);
        string template=text.ReadToEnd().Replace("{%- generation -%}","").Replace("{%- endgeneration -%}","");
        if(config.GetProperty("model_type").GetString()!="qwen3" ||
           config.GetProperty("vocab_size").GetInt32()!=144000 ||
           tokenizerConfig.GetProperty("eos_token").GetString()!="<|im_end|>")throw new InvalidDataException();
        var bpe=tokenizer.GetProperty("model");
        var vocab=new string[144000];
        int[] types=Enumerable.Repeat(1,vocab.Length).ToArray();
        foreach(var pair in bpe.GetProperty("vocab").EnumerateObject())vocab[pair.Value.GetInt32()]=pair.Name;
        foreach(var item in tokenizer.GetProperty("added_tokens").EnumerateArray())
        {
            int id=item.GetProperty("id").GetInt32();
            vocab[id]=item.GetProperty("content").GetString()!;
            types[id]=3;
        }
        var merges=bpe.GetProperty("merges");
        void Str(string s){var bytes=Encoding.UTF8.GetBytes(s);w.Write((long)bytes.Length);w.Write(bytes);}
        void Tag(string key,string value){Str(key);w.Write(8);Str(value);}
        void Int(string key,int value){Str(key);w.Write(4);w.Write(value);}
        void Float(string key,float value){Str(key);w.Write(6);w.Write(value);}
        void Arr(string key,int type,int n){Str(key);w.Write(9);w.Write(type);w.Write((long)n);}
        w.Write("GGUF"u8);w.Write(3);w.Write((long)tensors.Count);w.Write(40L);
        Tag("general.architecture","qwen3");Tag("general.type","model");
        Float("general.sampling.top_p",sampling.GetProperty("top_p").GetSingle());
        Float("general.sampling.temp",sampling.GetProperty("temperature").GetSingle());
        Float("general.sampling.penalty_repeat",sampling.GetProperty("repetition_penalty").GetSingle());
        Tag("general.size_label","9B");
        Int("qwen3.block_count",config.GetProperty("num_hidden_layers").GetInt32());
        Int("qwen3.context_length",config.GetProperty("max_position_embeddings").GetInt32());
        Int("qwen3.embedding_length",config.GetProperty("hidden_size").GetInt32());
        Int("qwen3.feed_forward_length",config.GetProperty("intermediate_size").GetInt32());
        Int("qwen3.attention.head_count",config.GetProperty("num_attention_heads").GetInt32());
        Int("qwen3.attention.head_count_kv",config.GetProperty("num_key_value_heads").GetInt32());
        Float("qwen3.rope.freq_base",config.GetProperty("rope_parameters").GetProperty("rope_theta").GetSingle());
        Float("qwen3.attention.layer_norm_rms_epsilon",config.GetProperty("rms_norm_eps").GetSingle());
        Int("qwen3.attention.key_length",128);Int("qwen3.attention.value_length",128);
        const string prefix="tokenizer.ggml.";
        Tag(prefix+"model","gpt2");Tag(prefix+"pre","llama-bpe");
        Arr(prefix+"tokens",8,vocab.Length);
        foreach(var word in vocab)Str(word);
        Arr(prefix+"token_type",5,types.Length);
        foreach(int type in types)w.Write(type);
        Arr(prefix+"merges",8,merges.GetArrayLength());
        foreach(var merge in merges.EnumerateArray())
            Str(merge.ValueKind==JsonValueKind.Array?merge[0].GetString()+" "+merge[1].GetString():merge.GetString()!);
        Int(prefix+"bos_token_id",0);Int(prefix+"eos_token_id",1);Int(prefix+"padding_token_id",2);
        foreach(string key in new[]{"add_bos_token","add_eos_token","add_sep_token","clean_spaces"})
        {Str(prefix+key);w.Write(7);w.Write(false);}
        Int("general.quantization_version",2);Int("general.file_type",15);
        Tag("general.license","bilge-community-1.0");Tag("general.license.link","https://bilge.gov.tr/license");
        Tag("general.name",model.Repository.Split('/')[1]);Tag("general.author",model.Publisher);
        Tag("general.description","Built with Bilge. Local Q4_K_M conversion of "+model.Repository+" at "+model.Revision);
        Tag("general.url","https://huggingface.co/"+model.Repository);
        Tag("general.base_model.0.name","KTS-Bilge-9B-Sohbet");
        Tag("general.base_model.0.repo_url","https://huggingface.co/AlperKTS/KTS-Bilge-9B-Sohbet");
        Tag("tokenizer.chat_template",template);
        Int("general.base_model.count",1);
        long offset=0;
        foreach(var t in tensors)
        {
            Str(t.Name);w.Write(t.Dims.Length);
            foreach(long dim in t.Dims)w.Write(dim);
            w.Write(t.Type);w.Write(offset);offset+=t.Bytes;
        }
        while(w.BaseStream.Position%32!=0)w.Write((byte)0);
        if(offset+w.BaseStream.Position!=model.Bytes)throw new InvalidDataException(I18n.Diagnostic("Deviating GGUF head size.", "8325d5487608"));
    }

    private delegate void ExpandBf16(byte[] src,[Out] float[] dst,long count);
    private delegate nuint QuantizeChunk(int type,float[] src,[Out]byte[] dst,long start,long rows,long columns,nint imatrix);
    private delegate void QuantizeInit(int type);

    // Stream bounded groups of rows. No second 18 GB model and no dependence on an existing Dem installation.
    private static void WriteOguz(ModelEdition model,FileStream[] sources,Stream output,
        IProgress<ModelProgress>? progress,CancellationToken ct)
    {
        if(RuntimeInformation.ProcessArchitecture!=Architecture.X64)throw new PlatformNotSupportedException();
        sources[3].Position=0;
        using var index=JsonDocument.Parse(sources[3]);
        var plan=ReadOguzTensors(sources,index.RootElement.GetProperty("weight_map"));
        using var w=new BinaryWriter(output,Encoding.UTF8,true);
        OguzHeader(w,model,sources,plan);
        nint lib=LoadLibraryExW(Path.Combine(Runtime,"ggml-base.dll"),0,0x900);
        if(lib==0)throw new DllNotFoundException();
        try
        {
            T Symbol<T>(string key) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(lib,key));
            var expand=Symbol<ExpandBf16>("ggml_bf16_to_fp32_row");
            var convert=Symbol<QuantizeChunk>("ggml_quantize_chunk");
            var init=Symbol<QuantizeInit>("ggml_quantize_init");
            init(12);init(14);
            const int block=1<<20;
            int workers=Math.Clamp(Environment.ProcessorCount/2,1,5);
            var slots=Enumerable.Range(0,workers).Select(_=>(Source:new byte[2*block],Floats:new float[block],
                Packed:new byte[block])).ToArray();
            int completed=0;
            foreach(var tensor in plan)
            {
                ct.ThrowIfCancellationRequested();
                AiPreferences.RequireLocal();
                if(LocalUsers.Locked)throw new OperationCanceledException();
                int cols=checked((int)tensor.Dims[0]);
                int rows=tensor.Dims.Length==1?1:checked((int)tensor.Dims[1]);
                int partRows=block/cols;
                long before=output.Position;
                int[] sizes=new int[workers];
                for(int first=0;first<rows;first+=workers*partRows)
                {
                    int jobs=Math.Min(workers,(rows-first+partRows-1)/partRows);
                    Parallel.For(0,jobs,new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=workers},slot=>
                    {
                        var buffers=slots[slot];
                        int start=first+slot*partRows;
                        int count=Math.Min(rows-start,partRows);
                        int num=checked(count*cols);
                        var span=buffers.Source.AsSpan(0,num*2);
                        long offset=tensor.Offset+2L*start*cols;
                        while(span.Length>0)
                        {
                            int read=RandomAccess.Read(tensor.Source.SafeFileHandle,span,offset);
                            if(read==0)throw new EndOfStreamException();
                            span=span[read..];offset+=read;
                        }
                        expand(buffers.Source,buffers.Floats,num);
                        if(tensor.Type==0)
                        {
                            sizes[slot]=4*num;
                            Buffer.BlockCopy(buffers.Floats,0,buffers.Packed,0,sizes[slot]);
                        }
                        else
                        {
                            int expected=num/256*(tensor.Type==12?144:210);
                            if(convert(tensor.Type,buffers.Floats,buffers.Packed,0,count,cols,0)!=(nuint)expected)
                                throw new InvalidDataException(I18n.Diagnostic("Quantization failed.", "073e57a10e23"));
                            sizes[slot]=expected;
                        }
                    });
                    for(int j=0;j<jobs;j++)output.Write(slots[j].Packed,0,sizes[j]);
                }
                if(output.Position-before!=tensor.Bytes)throw new InvalidDataException();
                progress?.Report(new(output.Position,model.Bytes,$"Q4_K_M · {++completed} von {plan.Count} Tensors"));
            }
            if(output.Position!=model.Bytes)throw new InvalidDataException();
        }
        finally{NativeLibrary.Free(lib);}
    }

    internal static async Task ConvertOguz(string root,IProgress<ModelProgress>? progress,CancellationToken token,bool verifyOnly=false)
    {
        var model=Catalog.Single(m=>m.LocalConversion);
        string path=PathFor(model,model.Parts[0]);
        if(root!=Storage.Root || LocalUsers.Locked || OfflineTestGuard.IsSealed)throw new OperationCanceledException();
        AiPreferences.RequireLocal();
        await Slot.WaitAsync(token).ConfigureAwait(false);
        string staged=path+".converting";
        bool created=false;
        try
        {
            using var lease=new Files();
            await RuntimeFiles(lease,token).ConfigureAwait(false);
            var parts=OguzSources();
            var streams=new List<FileStream>();
            foreach(var part in parts)
            {
                token.ThrowIfCancellationRequested();
                var stream=lease.Hold(SourcePath(root,part));
                streams.Add(stream);
                progress?.Report(new(streams.Count,parts.Length,"Check original files before conversion"));
                await Verify(stream,part,token).ConfigureAwait(false);
            }
            if(verifyOnly)
            {
                // Offline verification hashes the real conversion without retaining a duplicate model.
                using var sink=new CheckOutput();
                await Task.Run(()=>WriteOguz(model,streams.ToArray(),sink,progress,token),token).ConfigureAwait(false);
                if(!sink.Matches(model.Parts[0]))throw new InvalidDataException(I18n.Diagnostic("Deviating GGUF content.", "54a9849d03be"));
                return;
            }
            if(File.Exists(path))throw new IOException("The model file is already available.");
            await using(var output=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None,1024*1024))
            {
                created=true;
                await Task.Run(()=>WriteOguz(model,streams.ToArray(),output,progress,token),token).ConfigureAwait(false);
                output.Flush(true);
            }
            progress?.Report(new(0,model.Bytes,"Test results"));
            await Validate(model.Parts[0],staged,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            if(LocalUsers.Locked || root!=Storage.Root)throw new OperationCanceledException();
            File.Move(staged,path,false);
            created=false;
        }
        finally
        {
            Slot.Release();
            if(created)try{File.Delete(staged);}catch(IOException){}
        }
    }

    private sealed class CheckOutput:Stream
    {
        private readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long count;
        public override long Position{get=>count;set=>throw new NotSupportedException();}
        public override long Length=>count;
        public bool Matches(ModelPart p)=>Length==p.Bytes && Convert.ToHexString(hash.GetHashAndReset())==p.Sha256;
        public override void Write(byte[] b,int start,int length)=>Write(b.AsSpan(start,length));
        public override void Write(ReadOnlySpan<byte> b){hash.AppendData(b);count+=b.Length;}
        public override void Flush(){}
        public override bool CanWrite=>true;
        public override bool CanRead=>false;
        public override bool CanSeek=>false;
        public override int Read(byte[] b,int i,int n)=>throw new NotSupportedException();
        public override long Seek(long i,SeekOrigin o)=>throw new NotSupportedException();
        public override void SetLength(long length)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing)hash.Dispose();base.Dispose(disposing);}
    }
}
