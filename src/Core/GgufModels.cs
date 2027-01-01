using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public static partial class GgufModels
{
    private static readonly SemaphoreSlim Slot = new(1,1);
    // The WinGet x64 Vulkan build b13171. The inventory includes the command,
    // loader, dynamic backends and all other DLLs in the application directory.
    private const string Inventory="8E3BB2E0422A5C87136CEF0C7FE1BB426DEC4995ABA12ADD3137516102EBC0F2";
    private static string WinGetRuntime=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft","WinGet","Packages","ggml.llamacpp_Microsoft.Winget.Source_8wekyb3d8bbwe");
    internal static string PrivateRuntime=>Path.Combine(Storage.Root,"llama-b13171-win-x64");
    private static string Runtime=>Directory.Exists(PrivateRuntime)?PrivateRuntime:WinGetRuntime;
    private const string Executable="llama-completion.exe";
    internal static string PathFor(ModelEdition edition,ModelPart part)=>
        Path.Combine(Storage.Root,"model-"+edition.Id+"-"+Path.GetFileName(part.File));
    internal static bool Present(ModelEdition edition)=>edition.Parts.All(p=>File.Exists(PathFor(edition,p)));
    private static FileStream Open(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("File link in the model package.");
        return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,256*1024,FileOptions.SequentialScan|FileOptions.Asynchronous);
    }

    internal static async Task Validate(ModelPart part,string path,CancellationToken token)
    {
        using var stream=Open(path);
        await Verify(stream,part,token).ConfigureAwait(false);
    }

    private static async Task Verify(FileStream stream,ModelPart part,CancellationToken token)
    {
        if(stream.Length!=part.Bytes ||
           Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false))!=part.Sha256)
            throw new InvalidDataException(I18n.Diagnostic("File does not match the selected model output.", "288688cb4376"));
    }

    private sealed class Files : IDisposable
    {
        private readonly List<FileStream> handles=[];
        internal FileStream Hold(string path)
        {
            var stream=Open(path);handles.Add(stream);return stream;
        }
        public void Dispose(){foreach(var stream in handles)stream.Dispose();}
    }

    private static Task RuntimeFiles(Files lease,CancellationToken token)=>VerifyRuntime(lease,Runtime,token);
    private static async Task VerifyRuntime(Files lease,string directory,CancellationToken token)
    {
        if(!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(directory,Executable)))
            throw new IOException(I18n.Diagnostic("llama.cpp with Vulkan is not installed.", "f2ab3c550c94"));
        var parts=new List<string>();
        var names=Directory.EnumerateFiles(directory).Select(f=>Path.GetFileName(f).ToLowerInvariant())
            .Where(n=>n.EndsWith(".dll",StringComparison.Ordinal) || n==Executable)
            .Order(StringComparer.Ordinal).Take(100);
        foreach(string name in names)
        {
            var file=lease.Hold(Path.Combine(directory,name));
            if(file.Length>512L*1024*1024)throw new InvalidDataException();
            parts.Add(name+" "+Convert.ToHexString(await SHA256.HashDataAsync(file,token).ConfigureAwait(false)));
        }
        if(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",parts))))!=Inventory)
            throw new InvalidDataException(I18n.Diagnostic("The installed runtime does not correspond to the supported output.", "9885db05edf2"));
    }

    internal static Task<TextModelOption[]> Describe(CancellationToken token)=>DescribeCatalog(Catalog,token);
    internal static Task<TextModelOption[]> DescribeSearch(CancellationToken token)=>DescribeCatalog(SearchEditions(),token);
    private static async Task<TextModelOption[]> DescribeCatalog(ModelEdition[] candidates,CancellationToken token)
    {
        string? runtime=null;
        bool studio=AiPreferences.Load().UseUnsloth;
        bool? studioConfigured=null;
        if(candidates.Any(m=>Present(m) && (!studio || m.Embedding || m.Parts.Length!=1)))
        {
            using var lease=new Files();
            try{await RuntimeFiles(lease,token).ConfigureAwait(false);}
            catch(Exception e) when(e is InvalidDataException or IOException or UnauthorizedAccessException)
            { runtime="llama.cpp b13171 for Windows x64 with Vulkan is required."; }
        }
        var rows=new List<TextModelOption>();
        foreach(var model in candidates)
        {
            token.ThrowIfCancellationRequested();
            bool exists=Present(model);
            bool useStudio=studio && !model.Embedding && model.Parts.Length==1;
            string? error=!exists?(model.LocalConversion?"Download and local conversion available":"Download available"):useStudio?((studioConfigured ??= HasStudio)?null:"Unsloth Desktop is missing."):runtime;
            if(error==null)
            {
                try
                {
                    foreach(var part in model.Parts)
                        await Validate(part,PathFor(model,part),token).ConfigureAwait(false);
                }
                catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
                {error="Package damaged or unreadable.";}
            }
            rows.Add(new(model.Id,model.Name,error==null,
                $"{model.Size} · {model.Publisher} · {error??(useStudio?"SHA-256 confirmed · Unsloth locally":"SHA-256 confirmed · Vulkan / CPU")}"+
                    (model.Turkish?" · Turkish · "+TextModels.BilgeNotice:""),!model.Embedding));
        }
        return rows.ToArray();
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);

    // The Vulkan number is assigned by the driver. On hybrid laptops Vulkan0 may be the iGPU.
    private static async Task<string?> DedicatedDevice(ProcessStartInfo start,long bytes,CancellationToken token)
    {
        start.ArgumentList.Add("--offline");
        start.ArgumentList.Add("--list-devices");
        OfflineTestGuard.RequireLive();
        using var probe=Process.Start(start)??throw new IOException(I18n.Diagnostic("Local device query failed.", "4b284d98defc"));
        start.ArgumentList.Clear();
        probe.StandardInput.Close();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var output=probe.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors=probe.StandardError.ReadToEndAsync(deadline.Token);
            await probe.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            string report=await output.ConfigureAwait(false)+"\n"+await errors.ConfigureAwait(false);
            if(probe.ExitCode!=0)return null;
            var rows=System.Text.RegularExpressions.Regex.Matches(report,
                @"(?im)^\s*(Vulkan[0-9]+):\s*([^\r\n]+?)\s*\([0-9]+ MiB,\s*([0-9]+) MiB free\)");
            return rows.Cast<System.Text.RegularExpressions.Match>()
                .Where(m=>System.Text.RegularExpressions.Regex.IsMatch(m.Groups[2].Value,@"(?i)\b(NVIDIA|Radeon\s+(?:RX|PRO)|Intel.*Arc)\b") &&
                    long.TryParse(m.Groups[3].Value,out long available) && available>=bytes/1048576+1024)
                .OrderByDescending(m=>long.Parse(m.Groups[3].Value,CultureInfo.InvariantCulture))
                .Select(m=>m.Groups[1].Value).FirstOrDefault();
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested){return null;}
        finally
        {
            if(!probe.HasExited)try{probe.Kill();await probe.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);}
                catch(InvalidOperationException){}
        }
    }

    internal static Task<string> ScheduledAnswer(ModelEdition edition,string text,bool generate,
        AiPreferences preferences,IProgress<string>? progress,CancellationToken token)
    {
        bool studio=preferences.UseUnsloth && edition.Parts.Length==1;
        var root=Storage.Root;
        var profile=Settings(edition,!generate);
        return JarvisGpu.Run(new(studio?"studio":"gguf",profile.Context,edition.Bytes),progress,ct=>
        {
            ct.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            var now=AiPreferences.Load();
            if(root!=Storage.Root || LocalUsers.Locked || now.TextModel!=preferences.TextModel ||
                now.UseUnsloth!=preferences.UseUnsloth || now.UsesScheduler!=preferences.UsesScheduler)
                throw new OperationCanceledException();
            return studio ? StudioAnswer(edition,text,generate,ct) : Ask(edition,text,generate,ct);
        },token);
    }

    internal static Task<string> Ask(ModelEdition model,string text,bool ask,CancellationToken token)=>
        PlaybackPriority.Run(token,ct=>Complete(model,text,ask,ct));

    private static async Task<string> Complete(ModelEdition model,string text,bool ask,CancellationToken token)
    {
        AiPreferences.RequireLocal();
        if(LocalUsers.Locked || OfflineTestGuard.IsSealed || !Present(model))
            throw new NotSupportedException(I18n.Diagnostic("Local language model not operational.", "0ac6ada16db6"));
        await Slot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var files=new Files();
            await RuntimeFiles(files,token).ConfigureAwait(false);
            foreach(var part in model.Parts)
                await Verify(files.Hold(PathFor(model,part)),part,token).ConfigureAwait(false);
            AiPreferences.RequireLocal();
            if(LocalUsers.Locked)throw new OperationCanceledException();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var ct=timeout.Token;
            var pipeName="mtdl-model-"+Guid.NewGuid().ToString("N");
            OfflineTestGuard.RequireLive();
            using var pipe=new NamedPipeServerStream(pipeName,PipeDirection.Out,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            string program=Path.Combine(Runtime,Executable);
            var start=new ProcessStartInfo(program){WorkingDirectory=Runtime,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardError=true,RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
            start.Environment.Clear();
            foreach(var key in new[]{"SystemRoot","TEMP","TMP","LOCALAPPDATA","USERPROFILE","WINDIR"})
                if(Environment.GetEnvironmentVariable(key) is string value)start.Environment[key]=value;
            start.Environment["PATH"]=Environment.SystemDirectory;
            start.Environment["LLAMA_OFFLINE"]="1";
            var profile=Settings(model,!ask || ((model.Id==TextModels.Bilge || model.LocalConversion) && text.Any(char.IsDigit)));
            if(await DedicatedDevice(start,model.Bytes,ct).ConfigureAwait(false) is {} device)
            {
                start.ArgumentList.Add("--device");start.ArgumentList.Add(device);
            }
            ct.ThrowIfCancellationRequested();
            // In b13171 --log-disable also suppresses the generated tokens on stdout.
            foreach(var arg in new[]{"--offline","--no-conversation","--no-display-prompt","--no-escape","--verbosity","1",
                "--simple-io","--color","off","-ngl","auto","-m",PathFor(model,model.Parts[0]),"-f",@"\\.\pipe\"+pipeName}
                .Concat(profile.Arguments))
                start.ArgumentList.Add(arg);
            byte[] prompt=Encoding.UTF8.GetBytes(Prompt(model,text,ask));
            ct.ThrowIfCancellationRequested();
            OfflineTestGuard.RequireLive();
            using var process=Process.Start(start)??throw new IOException(I18n.Diagnostic("The model could not be started.", "481bfb661563"));
            try
            {
                process.StandardInput.Close();
                var output=process.StandardOutput.ReadToEndAsync(ct);
                var log=process.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
                var exit=process.WaitForExitAsync(ct);
                var connected=pipe.WaitForConnectionAsync(ct);
                if(await Task.WhenAny(connected,exit).ConfigureAwait(false)!=connected)
                    throw new IOException(I18n.Diagnostic("The model runtime could not open the request.", "759a93499285"));
                await connected.ConfigureAwait(false);
                if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid) || pid!=process.Id)
                    throw new IOException(I18n.Diagnostic("Unknown recipient of the request.", "991b456c8f8d"));
                AiPreferences.RequireLocal();
                if(LocalUsers.Locked)throw new OperationCanceledException();
                await pipe.WriteAsync(prompt,ct).ConfigureAwait(false);
                pipe.Dispose();
                while(!exit.IsCompleted)
                {
                    await Task.WhenAny(exit,Task.Delay(350,ct)).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();AiPreferences.RequireLocal();
                    if(LocalUsers.Locked)throw new OperationCanceledException();
                }
                await Task.WhenAll(output,log,exit).ConfigureAwait(false);
                if(process.ExitCode!=0)throw new IOException($"{I18n.Diagnostic("llama.cpp could not run the model (code)", "4c0fe559699e")} {process.ExitCode}).");
                return CleanReply(model,ask,await output);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(prompt);
                if(!process.HasExited)try
                {
                    process.Kill();
                    await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch(InvalidOperationException){}
            }
        }
        finally{Slot.Release();}
    }

    private static string CleanReply(ModelEdition model,bool ask,string output)
    {
        var reply=output.Trim();
        const string endMarker="[end of text]";
        if(reply.EndsWith(endMarker,StringComparison.Ordinal))reply=reply[..^endMarker.Length].TrimEnd();
        if(reply.IndexOf("<|",StringComparison.Ordinal) is >=0 and var marker)
            reply=reply[..marker].TrimEnd();
        if(model.Id==TextModels.Bilge)
        {
            if(reply.StartsWith("Dem:",StringComparison.Ordinal))reply=reply[4..].TrimStart();
            else if(reply.StartsWith(":\n",StringComparison.Ordinal) || reply.StartsWith(":\r\n",StringComparison.Ordinal))
                reply=reply[1..].TrimStart();
        }
        int end=reply.LastIndexOf("</think>",StringComparison.OrdinalIgnoreCase);
        if(model.Template=="kts-reasoning" && ask && end<0)
            throw new IOException(I18n.Diagnostic("The model did not complete the answer, so please cut it short.", "a876baec9f66"));
        if(end>=0)reply=reply[(end+8)..].Trim();
        if(reply.Length is 0 or >16000 || reply.Contains("<think>") || reply.Contains('\0'))
            throw new IOException(I18n.Diagnostic("Not a complete answer. Check model and available memory.", "20afe967f0e7"));
        return reply;
    }
}
