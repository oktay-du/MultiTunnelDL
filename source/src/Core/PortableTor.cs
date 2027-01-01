using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TorLayers(string BaseProfile, string WarpProfile, string PsiphonProfile, bool WarpFirst, string UdpBridge = "");
public sealed record TorSettings(int Port = 9060, string BridgeMode = "none", string Bridges = "", bool StartWithApp = false,
    string UpstreamRoute = "", TorLayers? Layers = null);
public sealed record TorView(TorSettings Settings, bool Installed, bool Running, int Bootstrap, string InstallDirectory);

public static class PortableTor
{
    public const string Version = "16.0.3";
    public const string ArchiveName = "tor-expert-bundle-windows-x86_64-" + Version + ".tar.gz";
    public const string Sha256 = "b70cabe2b93b5b1fd144466e42afaabe7a1a470228912657b3b5776e9cb7a9f1";
    public static Uri OfficialUrl { get; } = new($"https://dist.torproject.org/torbrowser/{Version}/{ArchiveName}");
    public static string InstallRoot => Path.Combine(AppContext.BaseDirectory, "Tor");
    public static string InstallDirectory => Path.Combine(InstallRoot, Version);
    internal static string TorExe => Path.Combine(InstallDirectory, "tor", "tor.exe");

    public static async Task Install(Stream archive, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture !=
            System.Runtime.InteropServices.Architecture.X64) throw new IOException(I18n.Diagnostic("The Tor package provided requires Windows x64.", "27d105955955"));
        if (File.Exists(TorExe)) return;
        var volume = new DriveInfo(Path.GetPathRoot(InstallRoot)!);
        if (volume.AvailableFreeSpace < 150 * 1024 * 1024)
            throw new IOException(I18n.Diagnostic("The portable Tor package requires at least 150 MiB of free memory.", "bbf8430210a0"));
        Directory.CreateDirectory(InstallRoot);
        string temporary = Path.Combine(InstallRoot, ".stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var cached = Path.Combine(temporary, ArchiveName);
            byte[] buffer = new byte[65536];
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var output = new FileStream(cached, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                long bytes = 0;
                while (true)
                {
                    int read = await archive.ReadAsync(buffer, token);
                    if (read == 0) break;
                    if ((bytes += read) > 64 * 1024 * 1024) throw new IOException(I18n.Diagnostic("The Tor archive is larger than expected.", "3417f59e6195"));
                    hash.AppendData(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(Sha256)))
                    throw new IOException(I18n.Diagnostic("The SHA-256 value of the Tor file does not match the shared version.", "9e5640312331"));
            }
            var extracted = Path.Combine(temporary, "payload");
            Directory.CreateDirectory(extracted);
            await using (var source = File.OpenRead(cached))
            await using (var gzip = new GZipStream(source, CompressionMode.Decompress))
            using (var tar = new TarReader(gzip))
            {
                var prefix = extracted + Path.DirectorySeparatorChar;
                var expanded = 0L;
                int entries = 0;
                while (await tar.GetNextEntryAsync(cancellationToken: token) is TarEntry entry)
                {
                    if (++entries > 128 || (expanded += entry.Length) > 110 * 1024 * 1024)
                        throw new IOException(I18n.Diagnostic("The unpacked Tor archive is larger than expected.", "7ab5dbb7d908"));
                    var target = Path.GetFullPath(Path.Combine(extracted, entry.Name));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || entry.Name.Contains(':') ||
                        entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                        throw new IOException(I18n.Diagnostic("Unexpected entry in the Tor package.", "6afdccc6c018"));
                    if (entry.EntryType == TarEntryType.Directory) Directory.CreateDirectory(target);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                            FileOptions.Asynchronous);
                        await entry.DataStream!.CopyToAsync(output, token);
                    }
                }
            }
            if (!File.Exists(Path.Combine(extracted, "tor", "tor.exe")))
                throw new IOException(I18n.Diagnostic("The archive does not contain a Tor client.", "793eb7cf0fa6"));
            Directory.Move(extracted, InstallDirectory);
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }

    internal static string ControlEndpoint => Path.Combine(Storage.Root, "PortableTor", "mtdl-control.endpoint");
    internal static string ControlCookie => Path.Combine(Storage.Root, "PortableTor", "mtdl-control.cookie");

    internal static string WriteConfig(TorSettings settings, int? upstreamPort = null, string filename = "torrc",
        System.Net.NetworkCredential? upstreamCredential = null, bool shareController = false)
    {
        var data = Path.Combine(Storage.Root, "PortableTor");
        Directory.CreateDirectory(data);
        var path = Path.Combine(data, filename);
        static string Quote(string value) => "\"" + value.Replace('\\', '/').Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        var tor = Path.Combine(InstallDirectory, "tor");
        var distributionData = Path.Combine(InstallDirectory, "data");
        var lyrebird = Path.Combine(tor, "pluggable_transports", "lyrebird.exe");
        List<string> lines = [
            "ClientOnly 1", $"SocksPort 127.0.0.1:{settings.Port}", "SocksPolicy accept 127.0.0.1", "SocksPolicy reject *",
            shareController ? "ControlPort auto" : "ControlPort 0", "Log notice stdout", "SafeLogging 1", "AvoidDiskWrites 1",
            "DataDirectory " + Quote(data),
            "GeoIPFile " + Quote(Path.Combine(distributionData, "geoip")),
            "GeoIPv6File " + Quote(Path.Combine(distributionData, "geoip6"))
        ];
        if (shareController)
        {
            File.Delete(ControlEndpoint);
            File.Delete(ControlCookie);
            lines.Add("CookieAuthentication 1");
            lines.Add("CookieAuthFile " + Quote(ControlCookie));
            lines.Add("ControlPortWriteToFile " + Quote(ControlEndpoint));
        }
        if (settings.UpstreamRoute.Length > 0)
        {
            lines.Add($"Socks5Proxy 127.0.0.1:{upstreamPort ?? throw new IOException(I18n.Diagnostic("Local Tor VPN proxy is missing.", "59bb55adea59"))}");
            if (upstreamCredential is not null)
            {
                lines.Add("Socks5ProxyUsername " + Quote(upstreamCredential.UserName));
                lines.Add("Socks5ProxyPassword " + Quote(upstreamCredential.Password));
            }
        }
        if (settings.BridgeMode != "none")
        {
            if (!File.Exists(lyrebird)) throw new IOException("The Tor package is missing Lyrebird.");
            string[] bridges;
            if (settings.BridgeMode == "custom")
                bridges = settings.Bridges.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(bridge => bridge.StartsWith("Bridge ", StringComparison.OrdinalIgnoreCase) ? bridge[7..].Trim() : bridge).ToArray();
            else
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(tor, "pluggable_transports", "pt_config.json")));
                bridges = json.RootElement.GetProperty("bridges").GetProperty(settings.BridgeMode).EnumerateArray()
                    .Select(line => line.GetString()!).ToArray();
            }
            if (bridges.Length == 0 || bridges.Length > 24 || bridges.Any(bridge => bridge.Length > 4096 ||
                bridge.Any(char.IsControl) || bridge.Contains('\\') || bridge.Contains('"') || bridge.Contains('#') ||
                bridge.Split(' ', 2)[0] is not ("obfs4" or "snowflake" or "webtunnel")))
                throw new FormatException(I18n.Diagnostic("Invalid Bridge lines. Supported are obfs4, Snowflake and WebTunnel.", "74913da6085e"));
            lines.Add("UseBridges 1");
            lines.Add("ClientTransportPlugin obfs4,snowflake,webtunnel exec " + Quote(lyrebird));
            lines.AddRange(bridges.Select(bridge => "Bridge " + bridge));
        }
        File.WriteAllLines(path, lines);
        return path;
    }
}
