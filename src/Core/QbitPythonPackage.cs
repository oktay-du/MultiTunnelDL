using System.IO.Compression;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record QbitScriptPreview(string Id, int Bytes, string Sha256);
public sealed record QbitPackagePreview(string File, int Bytes, string Sha256, bool? ExpectedHashMatched,
    QbitScriptPreview[] Scripts);
public sealed record QbitPackageImportResult(TorrentClientPlugin[] Installed, string[] Issues)
{
    public string? VerifiedPackageSha256 { get; init; }
}

internal sealed class QbitPythonPackage : IDisposable
{
    private const int ScriptLimit = 1024 * 1024;
    private const int TotalLimit = 4 * 1024 * 1024;
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("mtdl-qbit-");
    private readonly List<string> files = [];

    private sealed record Script(QbitScriptPreview Overview, byte[] Content);
    private sealed record Package(QbitPackagePreview Preview, Script[] Scripts);

    internal IReadOnlyList<string> Files => files;
    internal QbitPackagePreview Preview { get; }

    private QbitPythonPackage(QbitPackagePreview preview) => Preview = preview;

    internal static async Task<QbitPackagePreview> Inspect(string path, string? expectedSha256, CancellationToken token) =>
        (await ReadPackage(path, expectedSha256, token)).Preview;

    internal static async Task<QbitPythonPackage> Open(string path, CancellationToken token, string? expectedSha256 = null)
    {
        var package = await ReadPackage(path, expectedSha256, token);
        var result = new QbitPythonPackage(package.Preview);
        try
        {
            foreach (var script in package.Scripts)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(result.temporary.FullName, script.Overview.Id + ".py");
                result.files.Add(target);
                await File.WriteAllBytesAsync(target, script.Content, token);
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static async Task<Package> ReadPackage(string path, string? expectedSha256, CancellationToken token)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".py" or ".zip"))
            throw new FormatException(I18n.Diagnostic("Select a local .py or .zip file with qBittorrent search plugins.", "e8e7751e9b14"));
        if (expectedSha256 is not null && (expectedSha256.Trim().Length != 64 || !expectedSha256.Trim().All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("For SHA-256, specify exactly 64 hexadecimal characters.", "6c5210b86506"));

        await using var input = LocalShareFiles.Open(path);
        var packageBytes = await Torrent.ReadBounded(input, extension == ".py" ? ScriptLimit : 8 * 1024 * 1024, token,
            "The Python file or ZIP package exceeds the size limit.");
        var digest = Convert.ToHexStringLower(SHA256.HashData(packageBytes));
        if (expectedSha256 is not null && !digest.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The SHA-256 checksum of the plugin package deviates from the expected value.", "e241cf5ac32a"));

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scripts = new List<Script>();
        int remaining = TotalLimit;
        if (extension == ".py")
            Add(Path.GetFileName(path), packageBytes);
        else
        {
            using var buffer = new MemoryStream(packageBytes, writable: false);
            using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
            var entries = zip.Entries.Where(entry => entry.Name.EndsWith(".py", StringComparison.OrdinalIgnoreCase) &&
                !entry.Name.Equals("__init__.py", StringComparison.OrdinalIgnoreCase)).Take(13).ToArray();
            if (entries.Length is < 1 or > 12 || zip.Entries.Count > 1000)
                throw new FormatException(I18n.Diagnostic("A qBittorrent package needs 1 to 12 python scripts.", "f472583e201a"));
            foreach (var entry in entries)
            {
                if (entry.Length is < 1 or > ScriptLimit ||
                    entry.FullName.Replace('\\', '/').Split('/').Any(part => part is "" or "." or ".." || part.Contains(':')) ||
                    ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                    (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new FormatException(I18n.Diagnostic("The package contains an invalid Python entry.", "440f72c3cd37"));
                await using var script = entry.Open();
                Add(entry.Name, await Torrent.ReadBounded(script, Math.Min(remaining, ScriptLimit), token, "The unpacked Python scripts exceed the size limit."));
            }
        }
        return new(new(Path.GetFileName(path), packageBytes.Length, digest, expectedSha256 is null ? null : true,
            scripts.Select(script => script.Overview).ToArray()), scripts.ToArray());

        void Add(string filename, byte[] bytes)
        {
            token.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(filename);
            if (id.Length is < 1 or > 80 || !char.IsAsciiLetter(id[0]) && id[0] != '_' ||
                !id.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') || id.Equals("__init__", StringComparison.OrdinalIgnoreCase) || !names.Add(id))
                throw new FormatException(I18n.Diagnostic("Each Python search plugin needs a unique module name, such as .py.", "680edbd76bc0"));
            if (bytes.Length == 0 || bytes.Contains((byte)0))
                throw new FormatException(I18n.Diagnostic("A Python search plugin must be a non-empty text file.", "29229e8caac2"));
            remaining -= bytes.Length;
            scripts.Add(new(new(id, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))), bytes));
        }
    }

    public void Dispose()
    {
        foreach (var file in files) File.Delete(file);
        if (temporary.Exists) temporary.Delete();
    }
}
