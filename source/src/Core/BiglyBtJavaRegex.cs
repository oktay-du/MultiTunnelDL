using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class BiglyBtJavaRegex
{
    private const int OutputLimit = 8 * 1024 * 1024;

    internal static string ValidatePath(string? value)
    {
        var path = value?.Trim() ?? "";
        if (path.Length == 0) return path;
        if (path.Length > 1024 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal) || !Path.GetFileName(path).Equals("java.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path))
            throw new FormatException(I18n.Diagnostic("For Java-RegEx, select an existing java.exe on a local drive.", "b858d4b0b3c1"));
        return Path.GetFullPath(path);
    }

    internal static async Task<int[]> Groups(string java, string[] patterns, CancellationToken token)
    {
        if (patterns.Length == 0) return [];
        var lines = await Run(java, [patterns.Length.ToString(CultureInfo.InvariantCulture), .. patterns.Select(Encode)], token);
        if (lines.Length != patterns.Length || lines.Any(line => !int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            throw new IOException(I18n.Diagnostic("The Java-RegEx help provided an invalid group list.", "df504b4ee1de"));
        return lines.Select(line => int.Parse(line, CultureInfo.InvariantCulture)).ToArray();
    }

    internal static async Task<string[][]> Matches(string java, string pattern, byte[] page, int[] groups, CancellationToken token)
    {
        var lines = await Run(java, ["0", Encode(pattern), string.Join(",", groups), Convert.ToBase64String(page)], token);
        if (lines.Length > 100) throw new IOException(I18n.Diagnostic("The Java-RegEx help provided too many lines.", "5b005a203872"));
        return lines.Select(line =>
        {
            var values = line.Split(',');
            if (values.Length != groups.Length || values.Any(value => !value.StartsWith(':')))
                throw new IOException(I18n.Diagnostic("The Java-RegEx help provided invalid hits.", "66a7f8e0ac8b"));
            return values.Select(value => Encoding.UTF8.GetString(Convert.FromBase64String(value[1..]))).ToArray();
        }).ToArray();
    }

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static async Task<string[]> Run(string java, string[] input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var folder = Directory.CreateTempSubdirectory("mtdl-regex-");
        var source = Path.Combine(folder.FullName, "BiglyBtRegex.java");
        try
        {
            await using (var embedded = typeof(BiglyBtJavaRegex).Assembly.GetManifestResourceStream("BiglyBtRegex.java")!)
            await using (var output = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await embedded.CopyToAsync(output, token);
            var info = new ProcessStartInfo(ValidatePath(java))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = Encoding.ASCII,
                WorkingDirectory = folder.FullName
            };
            foreach (var variable in new[] { "JAVA_TOOL_OPTIONS", "JDK_JAVA_OPTIONS", "_JAVA_OPTIONS", "CLASSPATH" })
                info.Environment.Remove(variable);
            foreach (var argument in new[] { "-Xmx64m", "--limit-modules", "java.base,jdk.compiler", "--source", "11", source })
                info.ArgumentList.Add(argument);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(7));
            using var process = new Process { StartInfo = info };
            OfflineTestGuard.RequireLive();
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception error)
            { throw new IOException(I18n.Diagnostic("The configured Java could not be started.", "1dca53b870ee"), error); }
            var stdout = Torrent.ReadBounded(process.StandardOutput.BaseStream, OutputLimit, timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            try
            {
                foreach (var line in input) await process.StandardInput.WriteLineAsync(line.AsMemory(), timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                process.StandardInput.Close();
                var result = await stdout;
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode != 0)
                    throw new IOException(I18n.Diagnostic("Java-RegEx could not be run. Select a full local JDK from version 11.", "cbd76a2d0b3c"));
                var lines = Encoding.ASCII.GetString(result).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (lines is ["group"]) throw new FormatException(I18n.Diagnostic("A BiglyBT field indicates a missing Java RegEx group.", "23b6efc4f505"));
                if (lines is [var error] && error.Split(':') is ["pattern", var template, var position])
                {
                    throw new FormatException(template == "0" ? $"{I18n.Diagnostic("The BiglyBT-RegEx is in position in Java", "af37ca678cd4")} {position} invalid." :
                        $"BiglyBT-RegEx {template} is in position in Java {position} invalid.");
                }
                if (lines.Length == 0 || lines[0] != "ok") throw new IOException(I18n.Diagnostic("Java-RegEx did not provide a readable answer.", "1b6aac097b71"));
                return lines[1..];
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException(I18n.Diagnostic("Java-RegEx has exceeded the time limit.", "87b98560a193")); }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                }
                await ((Task)stdout).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally
        {
            File.Delete(source);
            folder.Delete();
        }
    }
}
