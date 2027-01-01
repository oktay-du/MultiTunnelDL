using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record IndexerNzbReview(string Id, DateTimeOffset ExpiresAt);
internal sealed record IndexerNzbApproval(Service Provider, string RouteRevision, DateTimeOffset ExpiresAt, IndexerNzbReview? Review);

public sealed class IndexerNzbReviewException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

public sealed class NzbMetadataTimeoutException(bool responseStarted, Exception inner) :
    IOException(responseStarted ? I18n.Diagnostic("The transfer of NZB data from the local indexer has reached the time limit.", "779541a8e34c") :
        "The local indexer did not respond to the HTTP request for the NCB file in time.", inner)
{
    public const string Code = "nzb_metadata_timeout";
    public string Phase { get; } = responseStarted ? "response-body" : "response-headers";
}

public sealed partial class Engine
{
    private sealed record HeldIndexerNzb(IndexerNzbReview Review, Service Provider, string LinkHash,
        byte[] Data, string Name, NzbMetadataAcquisition Metadata, string RouteRevision);

    private readonly Dictionary<string, HeldIndexerNzb> indexerNzbReviews = new(StringComparer.Ordinal);

    private async Task<DownloadDraft[]> PrepareReviewedIndexerNzb(string link, string source, CancellationToken token,
        string? expectedSha256 = null, string? title = null, bool hold = false, string? reviewId = null)
    {
        ValidateNzbDigest(expectedSha256);
        if (reviewId is not null)
        {
            var stored = ReadHeldIndexerNzb(link, source, reviewId, expectedSha256, token);
            return [CreateReviewedNzbDraft(stored.Data, stored.Name, stored.Metadata with { ReusedReview = true },
                stored.Provider, stored.RouteRevision, stored.Review.ExpiresAt, stored.Review)];
        }
        var service = GetService(source);
        if (!Services.SearchKinds.Contains(service.Kind)) throw new FormatException("Service is not a search provider.");
        var uri = WebUrl(AutomationSearchLinks.Resolve(link, source, "nzb"));
        if (Services.Local(uri)) RequireLocalSource(uri, service);

        string? routeRevision = null;
        var (data, metadata) = await AcquireLinkedNzb(uri, service.Name, token,
            (profile, key) => routeRevision = LinkRouteRevision(profile, key));
        RequireNzbDigest(data, expectedSha256);
        var name = Services.NzbFileName(Usenet.UncompressedName(title ?? Path.GetFileName(uri.AbsolutePath)));
        var expiresAt = metadata.At.AddMinutes(10);
        IndexerNzbReview? review = hold ? new(Guid.NewGuid().ToString("N"), expiresAt) : null;
        var draft = CreateReviewedNzbDraft(data, name, metadata, service, routeRevision!, expiresAt, review);
        lock (gate)
        {
            RequireIndexerNzbAcquisition(service, metadata.RouteId, routeRevision);
            if (review is not null)
            {
                foreach (var expired in indexerNzbReviews.Where(item => item.Value.Review.ExpiresAt <= DateTimeOffset.UtcNow).Select(item => item.Key).ToArray())
                    indexerNzbReviews.Remove(expired);
                if (indexerNzbReviews.Count >= 8)
                    indexerNzbReviews.Remove(indexerNzbReviews.MinBy(item => item.Value.Review.ExpiresAt).Key);
                indexerNzbReviews.Add(review.Id, new(review, service, IndexerNzbLinkHash(uri), data, name, metadata, routeRevision!));
            }
            return [draft];
        }
    }

    private HeldIndexerNzb ReadHeldIndexerNzb(string link, string source, string reviewId, string? expectedSha256, CancellationToken token)
    {
        if (!Guid.TryParseExact(reviewId, "N", out var id))
            throw new FormatException(I18n.Diagnostic("Enter the NZB preview identifier.", "c197af4f5db4"));
        string linkHash = IndexerNzbLinkHash(WebUrl(AutomationSearchLinks.Resolve(link, source, "nzb")));
        HeldIndexerNzb stored;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!indexerNzbReviews.TryGetValue(id.ToString("N"), out var selected))
                throw new IndexerNzbReviewException("nzb_review_expired", I18n.Diagnostic("The NZB’s preview has expired and reopened.", "57a369a59d44"));
            if (selected.LinkHash != linkHash || !selected.Provider.Name.Equals(source, StringComparison.OrdinalIgnoreCase))
                throw new IndexerNzbReviewException("nzb_review_selection_changed", I18n.Diagnostic("The NZB preview is part of a different selection.", "273eb51d29b3"));
            RequireHeldIndexerNzb(selected);
            stored = selected;
        }
        RequireNzbDigest(stored.Data, expectedSha256);
        return stored;
    }

    private void RequireHeldIndexerNzb(HeldIndexerNzb selected)
    {
        RequireIndexerNzbFresh(selected.Review.ExpiresAt);
        RequireIndexerNzbAcquisition(selected.Provider, selected.Metadata.RouteId, selected.RouteRevision);
    }

    private static void RequireIndexerNzbFresh(DateTimeOffset expiresAt)
    {
        if (expiresAt <= DateTimeOffset.UtcNow)
            throw new IndexerNzbReviewException("nzb_review_expired", I18n.Diagnostic("The NZB’s preview has expired and reopened.", "57a369a59d44"));
    }

    private static string IndexerNzbLinkHash(Uri uri) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));

    private static DownloadDraft CreateReviewedNzbDraft(byte[] data, string name, NzbMetadataAcquisition metadata,
        Service provider, string routeRevision, DateTimeOffset expiresAt, IndexerNzbReview? review)
    {
        var draft = PrepareMetadata(data, name, torrent: false);
        draft.Job.NzbMetadata = metadata;
        draft.IndexerNzbApproval = new(provider, routeRevision, expiresAt, review);
        return draft;
    }

    private void RequireIndexerNzbAcquisition(Service service, string routeId, string? revision)
    {
        if (!state.Services.Contains(service) && !PublicNzb.Active(state).Contains(service))
            throw new IndexerNzbReviewException("nzb_review_provider_changed", I18n.Diagnostic("The search provider has been changed since the NZB preview.", "b60d1f2ec683"));
        if (revision is null || !string.Equals(CurrentLinkRouteRevision(routeId), revision, StringComparison.Ordinal))
            throw new IndexerNzbReviewException("nzb_review_route_changed", I18n.Diagnostic("The metadata route has been changed since the NZB preview.", "05a3222be6a7"));
    }
}
