using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly Dictionary<string, PluginFileReview> pluginFileReviews = new(StringComparer.Ordinal);

    private sealed record PluginReviewRoute(Profile Profile, string Key);

    private sealed record PluginFileReview(string Id, DateTimeOffset ExpiresAt, string Archive, string Source,
        PluginReviewRoute? Route, string SettingsHash, PluginScriptResult Result);

    public async Task<GopeedFileReview> ReviewGopeedFiles(string archive, string source, string? route, CancellationToken token)
    {
        var (result, review) = await ReviewPluginFiles(Path.GetFullPath(archive), source, route, requireInstalled: false,
            hold: route is not null, token);
        return new(result.Files, review?.Id);
    }

    private async Task<(PluginScriptResult Result, PluginFileReview? Review)> ReviewPluginFiles(string archive,
        string source, string? route, bool requireInstalled, bool hold, CancellationToken token)
    {
        PluginReviewRoute? routeAtStart = null;
        if (hold && route is not null)
        {
            lock (gate) routeAtStart = CurrentPluginReviewRoute(route);
            if (routeAtStart is null) throw PluginReviewExpired();
        }

        string? settingsHash = null;
        var result = WithPluginSelectionIds(await ResolvePlugin(archive, source, route, requireInstalled, token, manifest =>
        {
            var settings = PluginSettings(manifest);
            if (hold) settingsHash = PluginSettingsHash(settings);
            return settings;
        }));
        if (!hold || result.PackageKey is null || settingsHash is null) return (result, null);

        // Blobs are saved by the caller. Keep only bounded transfer data in this process.
        var reviewedFiles = result.Files.Where(file => PluginTransferIssue(file) is null).ToArray();
        if (reviewedFiles.Length == 0 || reviewedFiles.Sum(PluginReviewLength) > 1_048_576) return (result, null);
        var retained = result with { Files = reviewedFiles.Select(file => file with
        {
            Labels = file.Labels is null ? null : new(file.Labels, file.Labels.Comparer)
        }).ToArray() };

        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var review = new PluginFileReview(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddMinutes(3),
                archive, source, routeAtStart, settingsHash, retained);
            CheckPluginReview(review, archive, source, route);
            RemoveExpiredPluginReviews();
            if (pluginFileReviews.Count >= 4)
                pluginFileReviews.Remove(pluginFileReviews.Values.MinBy(item => item.ExpiresAt)!.Id);
            pluginFileReviews.Add(review.Id, review);
            return (result, review);
        }
    }

    private static int PluginReviewLength(GopeedResolvedFile file) => file.Url.Length + (file.Name?.Length ?? 0) +
        (file.RelativeFolder?.Length ?? 0) + (file.FolderIssue?.Length ?? 0) +
        (file.Labels?.Sum(pair => pair.Key.Length + pair.Value.Length) ?? 0) +
        (file.DownloadHeaders?.Sum(pair => pair.Key.Length + pair.Value.Length) ?? 0);

    private PluginReviewRoute? CurrentPluginReviewRoute(string id)
    {
        var profile = Candidates().OfType<Profile>().FirstOrDefault(item => item.Id == id && IsGopeedRoute(item));
        return profile is null ? null : new(profile, TransportKey(profile, CoreFor(profile)));
    }

    private void CheckPluginReview(PluginFileReview review, string archive, string source, string? route)
    {
        if (review.ExpiresAt <= DateTimeOffset.UtcNow || !string.Equals(review.Archive, archive, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(review.Source, source, StringComparison.Ordinal) ||
            review.Route is not null && (route is null || CurrentPluginReviewRoute(route) != review.Route))
            throw PluginReviewExpired();
        var current = state.GopeedManifests.FirstOrDefault(item => item.Enabled && item.Id == review.Result.RegistryId &&
            item.Sha256 == review.Result.ManifestHash && item.PackageKey == review.Result.PackageKey);
        if (current is null || PluginSettingsHash(SavedGopeedSettings(current)) != review.SettingsHash)
            throw PluginReviewExpired();
    }

    private void RemoveExpiredPluginReviews()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in pluginFileReviews.Values.Where(item => item.ExpiresAt <= now).ToArray())
            pluginFileReviews.Remove(item.Id);
    }

    private static string PluginSettingsHash(Dictionary<string, JsonElement> settings) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(settings.OrderBy(pair => pair.Key, StringComparer.Ordinal))));

    private static FormatException PluginReviewExpired() =>
        new("Extension preview has expired or route, source, package or settings have been changed.");
}
