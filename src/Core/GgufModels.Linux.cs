using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public static partial class GgufModels
{
    // b13171 Ubuntu x64 CPU archive. The installer materializes aliases as regular files.
    private const string LinuxInventory = "C8BB87F35CDDAC457A82D3F0B865B9AF758D4E8F886209936D3CEFE27A28AA1B";
    private static string LinuxDirectory => Path.Combine(Storage.Root, "llama-b13171-linux-x64");
    private static ModelEdition LinuxPhi => Catalog.Single(m => m.Id == "phi3-gguf");

    private static async Task VerifyLinux(Files files, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !Directory.Exists(LinuxDirectory) || (File.GetAttributes(LinuxDirectory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("llama.cpp b13171 for Linux x64 is missing.", "6502dc0520f4"));
        var parts = new List<string>();
        foreach (var path in Directory.EnumerateFileSystemEntries(LinuxDirectory).Order(StringComparer.Ordinal).Take(100))
        {
            var stream = files.Hold(path);
            if (stream.Length > 64L * 1024 * 1024) throw new InvalidDataException();
            parts.Add(Path.GetFileName(path) + " " + Convert.ToHexString(await SHA256.HashDataAsync(stream,token)));
        }
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",parts)))) != LinuxInventory)
            throw new InvalidDataException(I18n.Diagnostic("Unknown llama.cpp runtime.", "cfa1320c48b4"));
        var part = LinuxPhi.Parts.Single();
        await Verify(files.Hold(PathFor(LinuxPhi,part)),part,token);
    }

    internal static async Task<TextModelReport> LinuxReport(CancellationToken token)
    {
        var model = LinuxPhi;
        string? issue = null;
        if (AiPreferences.Load().UseUnsloth)
            issue = "Unsloth is not available in the Linux preview.";
        try { using var files = new Files(); await VerifyLinux(files,token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { issue = "Checked Phi-3 or llama.cpp package is missing."; }
        return new(AiPreferences.Load().TextModel,issue == null ? model.Id : null,15,"Unavailable",
            [new(model.Id,model.Name,issue == null,issue ?? "SHA-256 confirmed · Linux CPU",true)]);
    }

    internal static async Task<string> LinuxAnswer(string text, bool generate, CancellationToken token)
    {
        var model = LinuxPhi;
        var preference = AiPreferences.Load();
        if (preference.UseUnsloth || preference.TextModel is not ("auto" or "phi3-gguf"))
            throw new NotSupportedException(I18n.Diagnostic("Linux currently supports Phi-3 Mini GGUF on the CPU.", "8879f608bb51"));
        await Slot.WaitAsync(token);
        try
        {
            using var files = new Files();
            await VerifyLinux(files,token);
            var start = new ProcessStartInfo(Path.Combine(LinuxDirectory,"llama-completion"))
            {
                WorkingDirectory = LinuxDirectory, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            };
            start.Environment.Clear();
            start.Environment["LLAMA_OFFLINE"] = "1";
            foreach (var arg in new[]{"--offline","--no-conversation","--no-display-prompt","--no-escape",
                "--verbosity","1","--simple-io","--color","off","-ngl","0","-t",
                Math.Clamp(Environment.ProcessorCount,1,4).ToString(),"-m",PathFor(model,model.Parts[0]),"-f","/dev/stdin"}
                .Concat(Settings(model,!generate).Arguments)) start.ArgumentList.Add(arg);
            var prompt = Prompt(model,text,generate);
            void Check()
            {
                token.ThrowIfCancellationRequested();
                AiPreferences.RequireLocal();
                if (LocalUsers.Locked || OfflineTestGuard.IsSealed || AiPreferences.Load().TextModel != preference.TextModel)
                    throw new OperationCanceledException();
            }
            Check();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var ct = timeout.Token;
            OfflineTestGuard.RequireLive();
            using var process = Process.Start(start) ?? throw new IOException(I18n.Diagnostic("Model start failed.", "05ab43e61763"));
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(ct);
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null,ct);
                await process.StandardInput.WriteAsync(prompt.AsMemory(),ct);
                process.StandardInput.Close();
                var exit = process.WaitForExitAsync(ct);
                while (!exit.IsCompleted)
                {
                    await Task.WhenAny(exit,Task.Delay(350,ct));
                    Check();
                }
                await Task.WhenAll(exit,output,errors);
                Check();
                if (process.ExitCode != 0) throw new IOException(I18n.Diagnostic("Local model call failed.", "9a75c3c7e6fe"));
                return CleanReply(model,generate,await output);
            }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree:true); } catch (InvalidOperationException) { }
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally { Slot.Release(); }
    }
}
