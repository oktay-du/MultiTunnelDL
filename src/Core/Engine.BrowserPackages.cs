using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record BrowserPackage(string Product, string Version, Uri Download, string? Digest);
public sealed record BrowserInstallation(string Product, string Version, string Executable, string? ProfileFolder = null);

public sealed partial class Engine
{
    public const string ChromiumPackage = "Ungoogled Chromium";
    public const string BravePackage = "Brave";
    public const string LibreWolfPackage = "LibreWolf (Firefox)";
    private readonly SemaphoreSlim browserPackageLock = new(1, 1);

    public BrowserInstallation? ReadBrowserInstallation(string mode)
    {
        var path = BrowserInstallationPath(mode);
        try
        {
            var installed = File.Exists(path) ? JsonSerializer.Deserialize<BrowserInstallation>(File.ReadAllText(path)) : null;
            return installed is not null && BrowserPackageId(installed.Product) is not null ? installed : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { return null; }
    }

    public BrowserInstallation SaveBrowserInstallation(string mode, BrowserPackage package, string executable)
    {
        var path = BrowserInstallationPath(mode);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        SafeRoot(directory);
        var id = BrowserPackageId(package.Product) ?? throw new FormatException(I18n.Diagnostic("Unknown browser package.", "acc5f25a72cd"));
        var previous = ReadBrowserInstallation(mode);
        var profile = previous?.Product == package.Product ? previous.ProfileFolder : "profile-" + id;
        var installed = new BrowserInstallation(package.Product, package.Version, executable, profile);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(installed));
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
        return installed;
    }

    private string BrowserInstallationPath(string mode) => mode is "persistent" or "temporary" or "tor" or "tor-temporary"
        ? Path.Combine(BrowserDataPath, mode, "installed.json")
        : throw new FormatException(I18n.Diagnostic("Unknown browser mode.", "dcff006d5614"));

    public int BrowserUpdateMinutes()
    { lock (gate) return state.BrowserUpdateMinutes; }

    public void SetBrowserUpdateMinutes(int minutes)
    {
        if (minutes != 0 && minutes is < 15 or > 10080)
            throw new FormatException(I18n.Diagnostic("For the update search, select 15 to 10080 minutes or 0 to turn off.", "361281000741"));
        lock (gate)
        {
            var previous = state.BrowserUpdateMinutes;
            state.BrowserUpdateMinutes = minutes;
            try { Storage.Save(state); }
            catch { state.BrowserUpdateMinutes = previous; throw; }
        }
    }

    public async Task<BrowserPackage> LatestBrowserPackage(string product, CancellationToken token)
    {
        var endpoint = product switch
        {
            ChromiumPackage => new Uri("https://api.github.com/repos/ungoogled-software/ungoogled-chromium-windows/releases/latest"),
            BravePackage => new Uri("https://api.github.com/repos/brave/brave-browser/releases/latest"),
            LibreWolfPackage => new Uri("https://librewolf.dev/api/v1/repos/librewolf/bsys6/releases/latest"),
            _ => throw new FormatException(I18n.Diagnostic("Choose a well-known browser package.", "a984faf37bc5"))
        };
        return await ThroughService(endpoint, async (http, _, ct) =>
        {
            using var request = DiagnosticRequest(endpoint);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var data = await response.Content.ReadAsStreamAsync(ct);
            using var json = JsonDocument.Parse(await Torrent.ReadBounded(data, 2 * 1024 * 1024, ct));
            var release = json.RootElement;
            var version = VersionLabel(release.GetProperty("tag_name").GetString());
            if (product == LibreWolfPackage)
            {
                var name = $"librewolf-{version}-windows-x86_64-portable.zip";
                Uri Asset(string filename)
                {
                    var item = release.GetProperty("assets").EnumerateArray()
                        .FirstOrDefault(asset => asset.GetProperty("name").GetString() == filename);
                    if (item.ValueKind != JsonValueKind.Object ||
                        !Uri.TryCreate(item.GetProperty("browser_download_url").GetString(), UriKind.Absolute, out var url) ||
                        !AllowedPackageHost(url, "librewolf", false))
                        throw new IOException($"{I18n.Diagnostic("LibreWolf to launch", "b017c07e239e")} {filename} {I18n.Diagnostic("Not ready on the expected server.", "b6dfaa5d9da9")}");
                    return url;
                }
                var archive = Asset(name);
                using var checksumRequest = DiagnosticRequest(Asset(name + ".sha256sum"));
                using var checksumResponse = await http.SendAsync(checksumRequest, HttpCompletionOption.ResponseHeadersRead, ct);
                checksumResponse.EnsureSuccessStatusCode();
                await using var checksumStream = await checksumResponse.Content.ReadAsStreamAsync(ct);
                var checksum = Encoding.ASCII.GetString(await Torrent.ReadBounded(checksumStream, 4096, ct));
                var match = Regex.Match(checksum.Trim(), @"^[a-fA-F0-9]{64}(?=\s|$)");
                if (!match.Success) throw new IOException(I18n.Diagnostic("LibreWolf does not publish a valid SHA-256 checksum.", "06c4c89f4c2e"));
                return new BrowserPackage(product, version, archive, match.Value);
            }
            var asset = release.GetProperty("assets").EnumerateArray().FirstOrDefault(item =>
            {
                var name = item.GetProperty("name").GetString() ?? "";
                return product == ChromiumPackage ? name.EndsWith("_windows_x64.zip", StringComparison.Ordinal)
                    : Regex.IsMatch(name, @"^brave-v[0-9.]+-win32-x64\.zip$", RegexOptions.CultureInvariant);
            });
            if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("digest", out var hash) ||
                hash.GetString() is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !digest.AsSpan(7).ToString().All(Uri.IsHexDigit)) throw new IOException(I18n.Diagnostic("The release does not provide a suitable ZIP with SHA-256.", "c527d6fbe53c"));
            return new BrowserPackage(product, version,
                new Uri(asset.GetProperty("browser_download_url").GetString()!), digest[7..]);
        }, token);
    }

    public async Task<string> InstallBrowserPackage(BrowserPackage package, CancellationToken token)
    {
        const long megabyte = 1024 * 1024;
        var id = BrowserPackageId(package.Product) ?? throw new FormatException(I18n.Diagnostic("Unknown browser package.", "acc5f25a72cd"));
        var version = VersionLabel(package.Version);
        var root = Path.Combine(Storage.Root, "browser-cache");
        var directory = Path.Combine(root, id + "-" + version);
        var binary = id switch { "brave" => "brave.exe", "librewolf" => "librewolf.exe", _ => "chrome.exe" };
        await browserPackageLock.WaitAsync(token);
        try
        {
            if (FindBinary(directory) is { } installed) return installed;
            if (!AllowedPackageHost(package.Download, id, false)) throw new FormatException(I18n.Diagnostic("Unknown browser package server.", "e399ea42a286"));
            if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < 1800 * megabyte)
                throw new IOException(I18n.Diagnostic("For download and unpacking, provide at least 1.8 GB of free storage.", "aaef583452ac"));
            Directory.CreateDirectory(root);
            SafeRoot(root);
            var zip = directory + ".zip";
            if (!File.Exists(zip) || package.Digest is not null && !await MatchHash(zip, package.Digest, token))
            {
                var partial = directory + ".part";
                try
                {
                    await ThroughService(package.Download, async (http, _, ct) =>
                    {
                        Uri uri = package.Download;
                        for (int index = 0; index < 4; index++)
                        {
                            using var request = DiagnosticRequest(uri);
                            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                            {
                                uri = new Uri(uri, location);
                                if (!AllowedPackageHost(uri, id, true)) throw new IOException(I18n.Diagnostic("The browser download was redirected to an unknown address.", "cffa5c90a3e7"));
                                continue;
                            }
                            response.EnsureSuccessStatusCode();
                            const long maximum = 600 * megabyte;
                            if (response.Content.Headers.ContentLength > maximum) throw new IOException(I18n.Diagnostic("Browser package exceeds 600 MiB.", "10d295b5d399"));
                            await using var source = await response.Content.ReadAsStreamAsync(ct);
                            await using var destination = File.Open(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                            byte[] buffer = new byte[65536];
                            long total = 0;
                            for (int read; (read = await source.ReadAsync(buffer, ct)) != 0;)
                            {
                                total += read;
                                if (total > maximum) throw new IOException(I18n.Diagnostic("Browser package exceeds 600 MiB.", "10d295b5d399"));
                                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                            }
                            return true;
                        }
                        throw new IOException(I18n.Diagnostic("Too many redirects when downloading browsers.", "be753dcf6888"));
                    }, token, timeLimit: TimeSpan.FromMinutes(12));
                    if (package.Digest is not null && !await MatchHash(partial, package.Digest, token))
                        throw new IOException(I18n.Diagnostic("The SHA-256 check of the browser package failed.", "0060cb640b05"));
                    File.Move(partial, zip, overwrite: true);
                }
                finally { File.Delete(partial); }
            }
            var temp = Path.Combine(root, Guid.NewGuid().ToString("N"));
            try
            {
                await Task.Run(() =>
                {
                    using var archive = ZipFile.OpenRead(zip);
                    if (archive.Entries.Count > 16000 || archive.Entries.Sum(entry => entry.Length) > 1200 * megabyte)
                        throw new IOException(I18n.Diagnostic("The unpacked browser package is too big.", "9518d6424eef"));
                    archive.ExtractToDirectory(temp);
                    token.ThrowIfCancellationRequested();
                    if (FindBinary(temp) is null) throw new IOException(I18n.Diagnostic("The browser program file is missing from the ZIP.", "101e4a8f3fb1"));
                    Directory.Move(temp, directory);
                }, token);
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
            return FindBinary(directory) ?? throw new IOException(I18n.Diagnostic("Browser package could not be installed.", "cde0886f6dd3"));
        }
        finally { browserPackageLock.Release(); }

        string? FindBinary(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, binary,
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).FirstOrDefault() : null;
    }

    private static bool AllowedPackageHost(Uri uri, string id, bool redirect)
    {
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return false;
        if (id == "librewolf")
            return uri.IdnHost == "dl.librewolf.net" && uri.AbsolutePath.StartsWith("/librewolf/", StringComparison.Ordinal) ||
                redirect && uri.IdnHost == "librewolf.dev" &&
                uri.AbsolutePath.StartsWith("/api/packages/librewolf/generic/librewolf/", StringComparison.Ordinal);
        return
            uri.IdnHost == "github.com" && uri.AbsolutePath.StartsWith(id == "brave" ? "/brave/brave-browser/releases/download/" :
                "/ungoogled-software/ungoogled-chromium-windows/releases/download/", StringComparison.Ordinal) ||
            redirect && uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
    }

    private static string? BrowserPackageId(string product) => product switch
    {
        ChromiumPackage => "chromium",
        BravePackage => "brave",
        LibreWolfPackage => "librewolf",
        _ => null
    };

    public static string BrowserProfileFolder(BrowserInstallation? installed) => installed?.ProfileFolder switch
    {
        "profile-chromium" => "profile-chromium",
        "profile-brave" => "profile-brave",
        "profile-librewolf" => "profile-librewolf",
        _ => "profile"
    };

    private static string VersionLabel(string? value) => !string.IsNullOrWhiteSpace(value) &&
        Regex.IsMatch(value, @"^v?[0-9]+(?:[.\-][0-9]+){1,8}$", RegexOptions.CultureInvariant)
        ? value : throw new FormatException(I18n.Diagnostic("Invalid browser version.", "2caacdd55801"));

    private static async Task<bool> MatchHash(string file, string expected, CancellationToken token)
    {
        await using var input = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static void SafeRoot(string directory)
    {
        for (DirectoryInfo? path = new(directory); path is not null; path = path.Parent)
            if ((path.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18n.Diagnostic("Browser files must be in a folder without redirects.", "40fb0ae71e3b"));
    }

    public void DeleteBrowserModeData(string directory, bool recycle)
    {
        directory = Path.GetFullPath(directory);
        var root = Path.GetFullPath(BrowserDataPath);
        var relative = Path.GetRelativePath(root, directory).Split(Path.DirectorySeparatorChar);
        if (relative.Length is < 1 or > 2 || relative[0] is not ("persistent" or "temporary" or "tor" or "tor-temporary") ||
            relative.Length == 2 && relative[1] is not ("profile" or "profile-chromium" or "profile-brave" or "profile-librewolf"))
            throw new FormatException(I18n.Diagnostic("Unknown browser profile.", "a07540d69b02"));
        if (!Directory.Exists(directory)) return;
        SafeRoot(directory);
        if (recycle)
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(directory, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else Directory.Delete(directory, recursive: true);
    }
}
