using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record BuiltinPluginEvidence(string Id, string Title, string Version, string CoreSha256, string RouteId,
    string FileId, string FileName, string SourceHost, long? Size, string RouteRevision);
public sealed record BuiltinPluginPreview(BuiltinPlugin Plugin, string CoreSha256, string Route, string PreviewId,
    DateTimeOffset ExpiresAt, bool Limited, ExtensionFilePreview[] Files);
public sealed record BuiltinPreviewInput(string Plugin, string Link, string Route);
public sealed record BuiltinQueueResult(string[] Added, int Duplicates, DownloadQueueItemReceipt[] Items);
public sealed record BuiltinQueueInput(string PreviewId, string[] Files);

public sealed partial class Engine
{
    private sealed record BuiltinReview(BuiltinQuery Query, string Route, string Revision, DateTimeOffset Until,
        Dictionary<string, BuiltinFile> Files);
    private readonly Dictionary<string, BuiltinReview> builtinReviews = new(StringComparer.Ordinal);
    private static readonly Lazy<string> BuiltinCoreSha = new(() =>
    {
        using var file = File.OpenRead(typeof(Engine).Assembly.Location);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    });

    private IEnumerable<Profile> BuiltinProfiles() => DownloadCandidates().OfType<Profile>().Where(p =>
        p.Enabled && p.Id is not (DirectRoute or NativeWindowsRoute or LauncherWindowsVpn or I2pRoute or I2pTorrentRoute)
        && p.Type is not ("tor" or "socks4" or "socks4a"));

    public RouteServiceChoice[] BuiltinRoutes()
    {
        lock (gate) return BuiltinProfiles().Select(p => new RouteServiceChoice(p.Id, p.Name)).ToArray();
    }

    private string BuiltinRevision(string route)
    {
        var profile = BuiltinProfiles().FirstOrDefault(p => p.Id == route) ??
            throw new IOException(I18n.Diagnostic("Select an available protected download route.", "429105200b83"));
        return LinkRouteRevision(profile, TransportKey(profile, CoreFor(profile)));
    }

    private void ExpireBuiltinReviews()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in builtinReviews.Where(r => r.Value.Until <= now).Select(r => r.Key).ToArray())
            builtinReviews.Remove(key);
    }

    public async Task<BuiltinPluginPreview> PreviewBuiltin(BuiltinPreviewInput input, CancellationToken token)
    {
        var query = ResolveBuiltinQuery(input.Plugin, input.Link);
        string revision;
        lock (gate) revision = BuiltinRevision(input.Route);
        var result = query.DirectFile is { } name
            ? (Files: new[] { new BuiltinFile(query.Metadata, name) }, Limited: false)
            : await ThroughService(query.Metadata, (client, _, ct) => ResolveBuiltinFiles(client, query, ct),
            token, requiredRoute: input.Route, jobRoute: true, timeLimit: TimeSpan.FromSeconds(18),
            captureConfiguration: (profile, key) =>
            {
                if (profile == null || LinkRouteRevision(profile, key) != revision)
                    throw new IOException(I18n.Diagnostic("The chosen route has changed.", "e82665ce8ff6"));
            });
        var hash = BuiltinCoreSha.Value;
        var review = new BuiltinReview(query, input.Route, revision, DateTimeOffset.UtcNow.AddMinutes(5),
            new(StringComparer.OrdinalIgnoreCase));
        string id = Guid.NewGuid().ToString("N");
        var files = result.Files.Select(file =>
        {
            string fileId = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                query.Plugin.Id, query.Plugin.Version, hash, origin = query.Page.AbsoluteUri, file.Url, file.Name, file.Size
            })));
            review.Files.Add(fileId, file);
            return new ExtensionFilePreview(fileId, file.Name, file.Url.IdnHost, file.Size, null, null, true, null);
        }).ToArray();
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (revision != BuiltinRevision(input.Route)) throw new IOException(I18n.Diagnostic("The chosen route has changed.", "e82665ce8ff6"));
            ExpireBuiltinReviews();
            while (builtinReviews.Count >= 24)
                builtinReviews.Remove(builtinReviews.MinBy(s => s.Value.Until).Key);
            builtinReviews.Add(id, review);
        }
        return new(query.Plugin, hash, input.Route, id, review.Until, result.Limited, files);
    }

    private BuiltinReview RequireBuiltinReview(string id)
    {
        ExpireBuiltinReviews();
        if (string.IsNullOrEmpty(id) || !builtinReviews.TryGetValue(id, out var review) ||
            BuiltinRevision(review.Route) != review.Revision)
            throw new FormatException(I18n.Diagnostic("Preview no longer valid. Check the files again.", "7c408427bef6"));
        return review;
    }

    public async Task<BuiltinQueueResult> QueueBuiltin(BuiltinQueueInput input, CancellationToken token)
    {
        var keys = input.Files?.ToArray() ?? [];
        if (keys.Length is < 1 or > BuiltinFileLimit || keys.Any(k => k is not { Length: 64 }) ||
            keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length)
            throw new FormatException(I18n.Diagnostic("Select 1 to 100 different files from the preview.", "5c2cc5a8fd84"));
        BuiltinReview review;
        lock (gate) review = RequireBuiltinReview(input.PreviewId);
        var plugin = review.Query.Plugin;
        List<DownloadDraft> drafts = [];
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            if (!review.Files.TryGetValue(key, out var file))
                throw new FormatException(I18n.Diagnostic("A file is not part of this preview.", "8e441bfe0336"));
            var draft = await PrepareDownload(new(file.Url.AbsoluteUri, Kind: "http"), token);
            if (draft.Kind != "http") throw new FormatException(I18n.Diagnostic("This selection requires a direct HTTPS file.", "c94d31353cd0"));
            var proof = new BuiltinPluginEvidence(plugin.Id, plugin.Title, plugin.Version, BuiltinCoreSha.Value,
                review.Route, key.ToLowerInvariant(), file.Name, review.Query.Page.IdnHost, file.Size, review.Revision);
            drafts.Add(new(draft.Job with { Builtin = proof, Total = file.Size, AutoAccountEligible = false }, draft.Key));
        }
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(review, RequireBuiltinReview(input.PreviewId))) throw new FormatException(I18n.Diagnostic("Preview open again.", "bc6fa1b390d0"));
            var result = PlanOrQueueDownloads([.. drafts], drafts.Select(_ => (string?)review.Route).ToArray(),
                new(Package: plugin.Title, StartPaused: true), confirmedServiceRoutesOnly: false, adaptiveRoutes: null, preview: false);
            builtinReviews.Remove(input.PreviewId);
            return new(result.Added, result.Duplicates, result.Receipts);
        }
    }
}
