using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record WinMxWsxRow(int Line, string Group, string Endpoint, bool Meta, bool Use100, string? Version,
    bool AlreadySaved = false)
{
    public string? SavedServerId { get; init; }
}
public sealed record WinMxWsxIssue(int Line, string Code, string Message);
public sealed record WinMxWsxPreview(string File, string Sha256, bool IncludeNumericAddresses,
    WinMxWsxRow[] Servers, WinMxWsxIssue[] Issues, int IssueCount)
{
    public string? Revision { get; init; }
}
public sealed record OpenNapServerProfile(string Id, string Group, string Endpoint, bool Meta, bool Use100,
    string? Version, string Source);
public sealed record WinMxWsxImport(OpenNapServerProfile[] Added, int AlreadySaved)
{
    public string? ReceiptId { get; init; }
    public WinMxWsxImportLine[] Lines { get; init; } = [];
}
public sealed record WinMxWsxImportRequest(string? Path, string? Sha256, int[]? Lines, bool IncludeNumericAddresses = false,
    string? ExpectedRevision = null);
public sealed record WinMxWsxImportLine(int Line, string Group, string Endpoint, string ServerId, string Outcome);
public sealed record WinMxWsxImportReceipt(string Id, string FileName, string Sha256, string Revision, bool IncludeNumericAddresses,
    DateTimeOffset ImportedAt, WinMxWsxImportLine[] Lines);
public sealed class WinMxWsxImportChangedException(string revision) : IOException(
    "The OpenNap catalog has changed after the WSX preview.")
{
    public string CurrentRevision { get; } = revision;
}
public sealed record OpenNapMetaTarget(string Id, string MetaServer, string Endpoint);
public sealed record WinMxWsxExportInput(string? Path = null, string[]? Ids = null, string? ExpectedSha256 = null);
public sealed record WinMxWsxExportPreview(int Servers, int Groups, int Bytes, string Sha256);
public sealed record WinMxWsxExport(string Path, WinMxWsxExportPreview Preview);
public sealed class WinMxWsxExportChangedException(string currentSha256) : IOException(I18n.Diagnostic("The servers stored have changed since the WSX export preview.", "41d7c3273f99"))
{
    public string CurrentSha256 { get; } = currentSha256;
}

internal static class WinMxWsx
{
    internal const int DefaultPort = 8888;
    private const int DefaultMetaPort = 8875;
    internal const int MaxFileBytes = 1024 * 1024;
    internal const int MaxServers = 1024;
    private const int MaxIssues = 100;

    internal static async Task<WinMxWsxPreview> ReadFile(string path, bool includeNumericAddresses, CancellationToken token)
    {
        if (!Path.GetExtension(path).Equals(".wsx", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a local WinMX server list with the .wsx extension.", "41abfd19d954"));
        path = LocalShareFiles.ValidatePath(path);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > MaxFileBytes) throw new FormatException(I18n.Diagnostic("A WinMX server list can be up to 1 MiB in size.", "c09fb335a348"));
        return Read(Path.GetFileName(path), await Torrent.ReadBounded(file, MaxFileBytes, token), includeNumericAddresses);
    }

    internal static WinMxWsxPreview Read(string file, byte[] bytes, bool includeNumericAddresses)
    {
        if (bytes.Length > MaxFileBytes) throw new FormatException(I18n.Diagnostic("A WinMX server list can be up to 1 MiB in size.", "c09fb335a348"));
        string text = LegacyText.Decode(bytes);
        if (text.Contains('\0')) throw new FormatException("The file contains binary data and is not a WinMX server list.");
        List<WinMxWsxRow> rows = [];
        List<WinMxWsxIssue> issues = [];
        HashSet<(string Group, string Endpoint, bool Meta, bool Use100)> found = [];
        string group = "OpenNap";
        int lineNumber = 0, issueCount = 0;
        int? pendingPort = null;
        string? version = null;
        bool meta = false, use100 = false, supported = true;
        bool hasRecords = false;
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            lineNumber++;
            line = line.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line.Length < 2 || line[1] != ':')
            {
                Issue("unknown-line", "This line is not a WSX field.");
                continue;
            }

            string value = line[2..].Trim();
            switch (char.ToUpperInvariant(line[0]))
            {
                case 'N':
                    ResetServerFields();
                    group = SafeLabel(value, 160) ?? "OpenNap";
                    if (group == "OpenNap" && value != "OpenNap") Issue("invalid-group", "For this group title, OpenNap is used.");
                    break;
                case 'T':
                    ReadMode(value);
                    break;
                case 'V':
                    version = SafeLabel(value, 100);
                    break;
                case 'P':
                    if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) &&
                        port is > 0 and <= ushort.MaxValue)
                        pendingPort = port;
                    else
                    {
                        Issue("invalid-port", "The specified standard port is invalid.");
                        pendingPort = 0;
                    }
                    break;
                case 'A':
                    hasRecords = true;
                    ReadAddress(value);
                    ResetServerFields();
                    break;
                default:
                    break;
            }
        }
        if (!hasRecords) throw new FormatException(I18n.Diagnostic("The WinMX server list does not contain A fields with server addresses.", "3c372589b687"));
        return new(file, Convert.ToHexStringLower(SHA256.HashData(bytes)), includeNumericAddresses,
            [.. rows], [.. issues], issueCount);

        void ReadAddress(string value)
        {
            if (!supported) { Issue("unsupported-mode", "The server uses an unknown WSX connection mode."); return; }
            // Some hand-edited lists use a blank instead of a colon between host and port.
            var fields = value.Split(' ', 3, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (fields is [var host, var port]) value = host + ":" + port;
            if (!OpenNapEndpoint.TryParse(value, pendingPort ?? (meta ? DefaultMetaPort : DefaultPort), out var address))
            { Issue("invalid-address", "The server address or port is invalid."); return; }
            if (address.Address is not null && !includeNumericAddresses)
            { Issue("numeric-address-skipped", "The list contains a numeric address, which is previewed."); return; }
            if (!found.Add((group.ToUpperInvariant(), address.Text, meta, use100)))
            { Issue("duplicate", "The same server is already in this group."); return; }
            if (rows.Count >= MaxServers) throw new FormatException($"{I18n.Diagnostic("The WinMX server list may be up to", "6a039491b981")} {MaxServers} {I18n.Diagnostic("servers included.", "2f1224642a96")}");
            rows.Add(new(lineNumber, group, address.Text, meta, use100, version));
        }

        void ReadMode(string value)
        {
            var modes = value.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            supported = modes.Length > 0 && modes.All(mode => mode is "NORMAL" or "META" or "USE_100_COMMAND");
            meta = modes.Contains("META");
            use100 = modes.Contains("USE_100_COMMAND");
        }

        void ResetServerFields()
        {
            pendingPort = null;
            meta = use100 = false;
            supported = true;
            version = null;
        }

        void Issue(string code, string message)
        {
            issueCount++;
            if (issues.Count < MaxIssues) issues.Add(new(lineNumber, code, message));
        }
    }

    internal static (WinMxWsxExportPreview Preview, byte[] Content) PrepareExport(OpenNapServerProfile[] saved, string[]? ids)
    {
        if (ids is { Length: < 1 or > MaxServers } || ids?.Any(string.IsNullOrWhiteSpace) == true)
            throw new FormatException(I18n.Diagnostic("Select at least one valid OpenNap server identifier for export.", "7974ba77f498"));
        var selected = ids is null ? null : ids.ToHashSet(StringComparer.Ordinal);
        var servers = saved.Where(server => selected is null || selected.Contains(server.Id)).ToArray();
        if (selected is not null && servers.Length != selected.Count)
            throw new FileNotFoundException(I18n.Diagnostic("A selected OpenNap server was not found.", "8e20ea1c7ba0"));
        if (servers.Length == 0) throw new InvalidOperationException(I18n.Diagnostic("No OpenNap servers are stored for export.", "ac84fdd620ac"));
        var output = new StringBuilder();
        string? lastGroup = null;
        foreach (var server in servers)
        {
            if (SafeLabel(server.Group, 160) is null || server.Version is { } version && SafeLabel(version, 100) is null ||
                !OpenNapEndpoint.TryParse(server.Endpoint, 0, out var endpoint))
                throw new FormatException(I18n.Diagnostic("A stored OpenNap record contains invalid WSX data.", "b590b3550349"));
            if (!server.Group.Equals(lastGroup, StringComparison.Ordinal))
            {
                output.Append("N: ").Append(server.Group).Append("\r\n");
                lastGroup = server.Group;
            }
            if (server.Meta || server.Use100)
            {
                output.Append("T: ").Append(server.Meta ? "META" : "NORMAL");
                if (server.Use100) output.Append(" USE_100_COMMAND");
                output.Append("\r\n");
            }
            if (server.Version is not null) output.Append("V: ").Append(server.Version).Append("\r\n");
            output.Append("A: ").Append(endpoint.Text).Append("\r\n");
        }
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(output.ToString())];
        if (bytes.Length > MaxFileBytes) throw new FormatException(I18n.Diagnostic("The WSX export can be up to 1 MiB in size.", "8af9d9dd8425"));
        var preview = new WinMxWsxExportPreview(servers.Length, servers.Select(server => server.Group).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        return (preview, bytes);
    }

    internal static async Task<WinMxWsxExport> Export(OpenNapServerProfile[] saved, WinMxWsxExportInput input, CancellationToken token)
    {
        if (input.Path is not { } selected || !Path.GetExtension(selected).Equals(".wsx", StringComparison.OrdinalIgnoreCase) ||
            !ArchiveExtraction.IsSafeFileName(Path.GetFileName(selected)))
            throw new FormatException(I18n.Diagnostic("Select a new local output file with the .wsx extension.", "888a79ef3c75"));
        var target = LocalShareFiles.ValidateVolumePath(selected);
        var folder = LocalShareFiles.ValidatePath(Path.GetDirectoryName(target)!);
        if (!Directory.Exists(folder) || Path.Exists(target)) throw new IOException("The export requires a new file in an existing folder.");
        var (preview, bytes) = PrepareExport(saved, input.Ids);
        if (input.ExpectedSha256 is { } expected && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter the checksum from the WSX export preview.", "6f1cbf9043a2"));
        if (input.ExpectedSha256 is { } sha && !preview.Sha256.Equals(sha, StringComparison.OrdinalIgnoreCase))
            throw new WinMxWsxExportChangedException(preview.Sha256);
        string temporary = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            token.ThrowIfCancellationRequested();
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16384, useAsync: true))
            {
                created = true;
                await file.WriteAsync(bytes, token);
            }
            token.ThrowIfCancellationRequested();
            _ = LocalShareFiles.ValidatePath(folder);
            File.Move(temporary, target, overwrite: false);
            created = false;
            return new(target, preview);
        }
        finally { if (created) File.Delete(temporary); }
    }

    private static string? SafeLabel(string value, int limit) =>
        value.Length > 0 && value.Length <= limit && !value.Any(char.IsControl) ? value : null;

}
