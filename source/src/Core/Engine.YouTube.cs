using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record YouTubeOptions(bool Enabled = false, string Executable = "", int MaximumHeight = 720, string DenoExecutable = "",
    string FfmpegExecutable = "");
public sealed record YouTubeStatus(YouTubeOptions Options, bool Protected, string? AdapterId);

public sealed partial class Engine
{
    public YouTubeOptions GetYouTubeOptions() { lock (gate) return state.YouTube; }

    public void SaveYouTubeOptions(YouTubeOptions options)
    {
        if (options.MaximumHeight is not (360 or 480 or 720 or 1080))
            throw new FormatException(I18n.Diagnostic("Select 360, 480, 720 or 1080 pixels.", "39ee27f4b837"));
        var executable = options.Executable.Trim();
        if (options.Enabled || executable.Length > 0) executable = YouTubeExecutable(executable);
        var deno = options.DenoExecutable.Trim();
        if (deno.Length > 0) deno = LocalHelperExecutable(deno, "deno.exe");
        var ffmpeg = MediaMuxer.LocalExecutable(options.FfmpegExecutable);
        lock (gate)
        {
            var previous = state.YouTube;
            state.YouTube = options with { Executable = executable, DenoExecutable = deno, FfmpegExecutable = ffmpeg };
            try { Storage.Save(state); }
            catch { state.YouTube = previous; throw; }
        }
    }

    // Change only the selected tools. A stale path in a different row must not
    // prevent repair, and saving paths must never enable capture or VPN rules.
    public void SetVideoTools(string? ytDlp, string? ffmpeg, string? deno, bool useForStreams)
    {
        if (ytDlp == null && ffmpeg == null && deno == null) throw new FormatException(I18n.Diagnostic("Select at least one utility.", "0cd1c58cdde9"));
        string? Resolve(string? value, string name)
        {
            if (value is null) return null;
            string path = value.Trim();
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
                path[2] != '\\' || new DriveInfo(path[..3]).DriveType != DriveType.Fixed)
                throw new FormatException($"Selection {name} {I18n.Diagnostic("on a local drive.", "c1039b271fea")}");
            return LocalHelperExecutable(path, name);
        }
        ytDlp = Resolve(ytDlp, "yt-dlp.exe");
        deno = Resolve(deno, "deno.exe");
        ffmpeg = Resolve(ffmpeg, "ffmpeg.exe");
        if (ffmpeg != null) ffmpeg = MediaMuxer.LocalExecutable(ffmpeg);
        lock (gate)
        {
            var old = state.YouTube;
            var oldMux = state.Settings.HlsFfmpegPath;
            state.YouTube = old with { Executable = ytDlp ?? old.Executable, DenoExecutable = deno ?? old.DenoExecutable,
                FfmpegExecutable = ffmpeg ?? old.FfmpegExecutable };
            if (useForStreams && ffmpeg != null) state.Settings.HlsFfmpegPath = ffmpeg;
            try { Storage.Save(state); }
            catch { state.YouTube = old; state.Settings.HlsFfmpegPath = oldMux; throw; }
        }
    }

    public YouTubeStatus YouTubeProtection()
    {
        var options = GetYouTubeOptions();
        if (!BackgroundNetworkEnabled) return new(options, false, null);
        var host = HostVpn.Status();
        var protectedProgram = options.Executable.Length > 0 && File.Exists(options.Executable) &&
            HostVpn.InspectSystemProgramProtection([YouTubeExecutable(options.Executable)], host).Values
                .Any(filter => filter.IPv4 && filter.IPv6);
        return new(options, protectedProgram, host.AdapterId);
    }

    internal static string YouTubeExecutable(string executable) => LocalHelperExecutable(executable, "yt-dlp.exe");

    private static string LocalHelperExecutable(string executable, string name)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new FormatException($"{I18n.Diagnostic("An existing local", "fa60b98e21dd")} {name} {I18n.Diagnostic("Selection.", "a08a364037a2")}");
        var path = new FileInfo(executable);
        var full = path.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path.FullName;
        if (!Path.GetFileName(full).Equals(name, StringComparison.OrdinalIgnoreCase) ||
            Uri.TryCreate(full, UriKind.Absolute, out var uri) && uri.IsUnc || !File.Exists(full))
            throw new FormatException($"{I18n.Diagnostic("A local", "d41fcc856654")} {name} {I18n.Diagnostic("Selection.", "a08a364037a2")}");
        return full;
    }

    private async Task<YouTubeMedia> ResolveYouTubeMedia(string source, Transport transport, CancellationToken token)
    {
        var config = YouTubeProtection();
        if (!config.Options.Enabled || !config.Protected || !TunnelUnderlayReady())
            throw new IOException(I18n.Diagnostic("The YouTube helper needs the active Windows VPN protection for yt-dlp.exe. Check Settings → Plugins.", "5889c5451a3b"));
        var credential = new NetworkCredential("mtdl", Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        await using var relay = new AppGateway(0, (host, port, ct) =>
        {
            if (port != 443 || !YouTubeMedia.AllowedHost(host) || !TunnelUnderlayReady())
                throw new IOException(I18n.Diagnostic("Target blocked for YouTube access.", "270f660b9fcb"));
            CheckFilteredDomain(host);
            return transport.OpenTarget(host, port, ct);
        }, (_, _, _) => throw new IOException(I18n.Diagnostic("YouTube resolution uses TCP.", "ae64e164a352")), () => false, token, credential);

        var start = new ProcessStartInfo(config.Options.Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var name in start.Environment.Keys.Where(name => name.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("YTDLP_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("DENO_", StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(name);
        start.Environment["DENO_NO_UPDATE_CHECK"] = "1";
        start.Environment["DENO_NO_PROMPT"] = "1";
        start.ArgumentList.Add("--no-js-runtimes");
        if (config.Options.DenoExecutable.Length > 0)
        {
            start.ArgumentList.Add("--js-runtimes");
            start.ArgumentList.Add("deno:" + LocalHelperExecutable(config.Options.DenoExecutable, "deno.exe"));
        }
        var height = config.Options.MaximumHeight;
        string format = $"best[protocol=https][height<={height}][ext=mp4]/best[protocol=https][height<={height}]";
        if (!string.IsNullOrEmpty(config.Options.FfmpegExecutable))
            format = $"bestvideo[protocol=https][height<={height}][ext=mp4]+bestaudio[protocol=https][ext=m4a]/" +
                $"bestvideo[protocol=https][height<={height}]+bestaudio[protocol=https]/" + format;
        foreach (var argument in new[] { "--ignore-config", "--no-plugin-dirs", "--no-remote-components",
            "--no-cache-dir", "--no-cookies", "--no-cookies-from-browser", "--no-playlist", "--no-warnings",
            "--socket-timeout", "12", "--retries", "0", "--extractor-retries", "0", "--simulate", "--dump-single-json",
            "--format", format,
            "--proxy", $"socks5h://{credential.UserName}:{credential.Password}@127.0.0.1:{relay.Port}", "--", source })
            start.ArgumentList.Add(argument);
        OfflineTestGuard.RequireLive();
        using var process = Process.Start(start) ?? throw new IOException(I18n.Diagnostic("YT-DLP could not be started.", "8e5af509a0e6"));
        using var stop = token.Register(Stop);
        var output = Torrent.ReadBounded(process.StandardOutput.BaseStream, 8 * 1024 * 1024, token);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            var json = await output;
            await Task.WhenAll(process.WaitForExitAsync(token), errors);
            if (process.ExitCode != 0)
                throw new IOException(I18n.Diagnostic("yt-dlp has not found a suitable video stream. Check the route, yt-dlp and the Deno path under plugins.", "1bacccccf9bc"));
            try { return YouTubeMedia.Parse(json, source, config.Options.FfmpegExecutable); }
            catch (System.Text.Json.JsonException error) { throw new FormatException(I18n.Diagnostic("yt-dlp did not provide valid video data.", "58c2ec24a79d"), error); }
        }
        finally
        {
            Stop();
            try { await errors; }
            catch (Exception error) when (error is IOException or OperationCanceledException) { }
        }

        void Stop()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }
}
