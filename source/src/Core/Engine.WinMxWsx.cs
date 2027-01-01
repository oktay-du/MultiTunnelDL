using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public OpenNapServerProfile[] OpenNapServers()
    {
        lock (gate) return state.OpenNapServers.ToArray();
    }

    public static OpenNapServerProfile[] GetSavedOpenNapServers() => Storage.Read().OpenNapServers.ToArray();

    public WinMxWsxExportPreview PreviewWinMxWsxExport(WinMxWsxExportInput request) =>
        WinMxWsx.PrepareExport(OpenNapServers(), request.Ids).Preview;

    internal static WinMxWsxExportPreview PreviewSavedWinMxWsxExport(WinMxWsxExportInput request) =>
        WinMxWsx.PrepareExport(GetSavedOpenNapServers(), request.Ids).Preview;

    public Task<WinMxWsxExport> ExportWinMxWsx(WinMxWsxExportInput request, CancellationToken token) =>
        WinMxWsx.Export(OpenNapServers(), request, token);

    internal static Task<WinMxWsxExport> ExportSavedWinMxWsx(WinMxWsxExportInput request, CancellationToken token) =>
        WinMxWsx.Export(GetSavedOpenNapServers(), request, token);

    public async Task<WinMxWsxPreview> PreviewWinMxWsx(string path, bool includeNumericAddresses, CancellationToken token)
    {
        var preview = await WinMxWsx.ReadFile(path, includeNumericAddresses, token);
        return DescribeSavedServers(preview, OpenNapServers());
    }

    public static async Task<WinMxWsxPreview> PreviewSavedWinMxWsx(string path, bool includeNumericAddresses, CancellationToken token)
    {
        var preview = await WinMxWsx.ReadFile(path, includeNumericAddresses, token);
        return DescribeSavedServers(preview, GetSavedOpenNapServers());
    }

    public Task<WinMxWsxImport> ImportWinMxWsx(WinMxWsxImportRequest request, CancellationToken token) =>
        ImportWinMxWsx(request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local WSX file.", "de7f9c3383cf")), request.Sha256 ?? "",
            request.Lines ?? [], request.IncludeNumericAddresses, token, request.ExpectedRevision);

    public async Task<WinMxWsxImport> ImportWinMxWsx(string path, string expectedSha256, int[] lines,
        bool includeNumericAddresses, CancellationToken token, string? expectedRevision = null)
    {
        if (expectedRevision is { } revision && (revision.Length != 64 || !revision.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("Specify the version of the server catalog from the WSX preview.", "c25960f39ff6"));
        if (expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Specify the SHA-256 checksum from the WSX preview.", "9b88900363e1"));
        if (lines.Length is < 1 or > WinMxWsx.MaxServers || lines.Any(line => line < 1))
            throw new FormatException(I18n.Diagnostic("Select at least one valid server line from the WSX preview.", "1393f6212334"));
        var preview = await WinMxWsx.ReadFile(path, includeNumericAddresses, token);
        if (!preview.Sha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The server list was changed after the preview.", "36959bfffa2b"));
        var selected = lines.ToHashSet();
        var records = preview.Servers.Where(row => selected.Contains(row.Line)).ToArray();
        if (records.Length != selected.Count)
            throw new FormatException(I18n.Diagnostic("At least one selected server line is missing from this WSX preview.", "220e941d9f9c"));
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var reviewed = DescribeSavedServers(preview, state.OpenNapServers.ToArray());
            if (expectedRevision is not null && !string.Equals(expectedRevision, reviewed.Revision, StringComparison.OrdinalIgnoreCase))
                throw new WinMxWsxImportChangedException(reviewed.Revision!);
            var known = state.OpenNapServers.GroupBy(Identity).ToDictionary(group => group.Key, group => group.First().Id);
            var added = new List<OpenNapServerProfile>();
            var outcomes = new List<WinMxWsxImportLine>();
            foreach (var row in records)
            {
                var identity = Identity(row);
                if (known.TryGetValue(identity, out var existing))
                {
                    outcomes.Add(new(row.Line, row.Group, row.Endpoint, existing, "already-saved"));
                    continue;
                }
                var profile = new OpenNapServerProfile(Guid.NewGuid().ToString("N"), row.Group, row.Endpoint,
                    row.Meta, row.Use100, row.Version, preview.File);
                added.Add(profile);
                known.Add(identity, profile.Id);
                outcomes.Add(new(row.Line, row.Group, row.Endpoint, profile.Id, "added"));
            }
            if (state.OpenNapServers.Count + added.Count > WinMxWsx.MaxServers)
                throw new IOException($"{I18n.Diagnostic("Up to", "644792099a94")} {WinMxWsx.MaxServers} {I18n.Diagnostic("OpenNap servers are stored.", "a59f00cb3aca")}");
            var receipt = new WinMxWsxImportReceipt(Guid.NewGuid().ToString("N"), preview.File, preview.Sha256,
                reviewed.Revision!, includeNumericAddresses, DateTimeOffset.UtcNow, [.. outcomes]);
            SaveOpenNapServers([.. state.OpenNapServers, .. added], receipt);
            return new([.. added], records.Length - added.Count) { ReceiptId = receipt.Id, Lines = [.. outcomes] };
        }
    }

    public bool RemoveOpenNapServer(string id)
    {
        lock (gate)
        {
            var updated = state.OpenNapServers.Where(server => server.Id != id).ToList();
            if (updated.Count == state.OpenNapServers.Count) return false;
            SaveOpenNapServers(updated);
            return true;
        }
    }

    public async Task<OpenNapMetaTarget> ResolveOpenNapMetaServer(string id, CancellationToken token)
    {
        OpenNapServerProfile selected;
        lock (gate)
            selected = state.OpenNapServers.Find(server => server.Id == id && server.Meta) ??
                throw new FormatException(I18n.Diagnostic("Select a stored OpenNap META entry.", "b8961ed0c812"));
        if (!OpenNapEndpoint.TryParse(selected.Endpoint, 0, out var meta))
            throw new FormatException(I18n.Diagnostic("The stored META address is invalid.", "da5450e85e24"));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(12));
        return await UseProtectedLegacyTransport(async transport =>
        {
            await using var stream = await transport.OpenTarget(meta.Host, meta.Port, operation.Token);
            string endpoint = await ReadOpenNapMetaTarget(stream, operation.Token);
            return new OpenNapMetaTarget(selected.Id, meta.Text, endpoint);
        }, operation.Token);
    }

    internal static async Task<string> ReadOpenNapMetaTarget(Stream stream, CancellationToken token)
    {
        var bytes = new byte[320];
        for (int length = 0; length < bytes.Length; length++)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(length, 1), token);
            if (read == 0 || bytes[length] is 0 or (byte)'\n')
            {
                string value = System.Text.Encoding.ASCII.GetString(bytes, 0, length).TrimEnd('\r');
                if (OpenNapEndpoint.TryParse(value, 0, out var endpoint) &&
                    (endpoint.Address is null || Gnutella.PublicPeer(endpoint.Address, endpoint.Port)) &&
                    !endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                    !endpoint.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
                    return endpoint.Text;
                break;
            }
            if (bytes[length] > 127) break;
        }
        throw new IOException(I18n.Diagnostic("The OpenNap META server does not report a valid public destination.", "5cd6f932c0e8"));
    }

    public WinMxWsxImportReceipt[] WinMxWsxImports()
    {
        lock (gate) return ReadWinMxWsxImports(state);
    }

    internal static WinMxWsxImportReceipt[] SavedWinMxWsxImports() => ReadWinMxWsxImports(Storage.Read());

    private static WinMxWsxImportReceipt[] ReadWinMxWsxImports(State snapshot) =>
        snapshot.WinMxWsxImports.AsEnumerable().Reverse().Select(item => item with { Lines = [.. item.Lines] }).ToArray();

    private void SaveOpenNapServers(List<OpenNapServerProfile> updated, WinMxWsxImportReceipt? imported = null)
    {
        var previous = state.OpenNapServers;
        var previousImports = state.WinMxWsxImports;
        state.OpenNapServers = updated;
        if (imported is not null) state.WinMxWsxImports = [.. previousImports.TakeLast(23), imported];
        try { Storage.Save(state); }
        catch { state.OpenNapServers = previous; state.WinMxWsxImports = previousImports; throw; }
    }

    private static WinMxWsxPreview DescribeSavedServers(WinMxWsxPreview preview, OpenNapServerProfile[] saved)
    {
        var identities = saved.GroupBy(Identity).ToDictionary(group => group.Key, group => group.First().Id);
        var annotated = preview.Servers.Select(row =>
        {
            var id = identities.GetValueOrDefault(Identity(row));
            return row with { AlreadySaved = id is not null, SavedServerId = id };
        }).ToArray();
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        { preview.Sha256, preview.IncludeNumericAddresses, Servers = annotated.Select(row => new { row.Line, row.SavedServerId }) }, Storage.Json);
        return preview with { Servers = annotated, Revision = Convert.ToHexStringLower(SHA256.HashData(data)) };
    }

    private static (string Group, string Endpoint, bool Meta, bool Use100) Identity(OpenNapServerProfile profile) =>
        (profile.Group.ToUpperInvariant(), profile.Endpoint, profile.Meta, profile.Use100);

    private static (string Group, string Endpoint, bool Meta, bool Use100) Identity(WinMxWsxRow row) =>
        (row.Group.ToUpperInvariant(), row.Endpoint, row.Meta, row.Use100);
}
