using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record UsenetArticleSource(string Host, string RouteId, bool Fill, int Verified)
{
    public int Selected { get; init; }
    public int Requested { get; init; }
    public int Missing { get; init; }
    public int Rejected { get; init; }
    public bool SessionOpened { get; init; }
    public int Unconfirmed => Math.Max(0, Selected - Verified - Missing);
}

public sealed record UsenetArticleSampleAttempt(string Host, string RouteId, bool Fill, string Outcome,
    int? ReplyCode = null, string? FailureCode = null);

public sealed record UsenetArticleSample(int FileNumber, int SegmentNumber, int SegmentCount, string Outcome,
    UsenetArticleSampleAttempt[] Attempts);

public sealed record UsenetArticleCheck(int Total, int Sampled, int Missing, int Unconfirmed,
    UsenetArticleSource[] Sources, string? Note)
{
    public string? MetadataSha256 { get; init; }
    public UsenetArticleSample[] Segments { get; init; } = [];
    public int MissingOnPrimary => Sources.FirstOrDefault(source => !source.Fill)?.Missing ?? 0;
    public string Status => Missing > 0 ? "article-missing" : Unconfirmed > 0 ? "unknown" : "article-sample";

    public string Detail
    {
        get
        {
            var verified = Sources.Sum(source => source.Verified);
            var rejected = Sources.Sum(source => source.Rejected);
            var sources = string.Join(", ", Sources.Where(source => source.Verified > 0)
                .Select(source => $"{source.Host} {source.Verified}"));
            return $"Sample {Sampled} von {Total} Articles. {verified} checked, {Missing} missing, {Unconfirmed} unconfirmed." +
                (MissingOnPrimary == 0 ? "" : $" Main server reported {MissingOnPrimary} Missing articles.") +
                (rejected == 0 ? "" : $" {rejected} yEnc responses were rejected.") +
                (sources.Length == 0 ? "" : $" Delivered by {sources}.") +
                (Note is null ? "" : $" {Note}");
        }
    }
}

internal static partial class Usenet
{
    internal sealed record ArticleSource(string Host, string RouteId, Func<CancellationToken, Task<Session>> Open);
    private sealed record SampleArticle(string Id, int FileNumber, int Number, int Parts)
    {
        internal List<UsenetArticleSampleAttempt> Attempts { get; } = [];
        internal bool Verified => Attempts.Any(attempt => attempt.Outcome == "verified");
        internal bool EligibleForFill => Attempts[0].Outcome is "missing" or "rejected";
        internal UsenetArticleSample Result() => new(FileNumber, Number, Parts, Verified ? "verified" :
            Attempts.All(attempt => attempt.Outcome == "missing") ? "missing" : "unconfirmed", [.. Attempts]);
    }
    private const int MaxSampledArticles = 4;
    private const long MaxSampleArticleBytes = 2 * 1024 * 1024;

    internal static async Task<UsenetArticleCheck> CheckArticleBodies(byte[] metadata, ArticleSource primary,
        IReadOnlyList<ArticleSource> fills, CancellationToken token)
    {
        var articles = Parse(metadata).SelectMany((file, number) =>
                file.Articles.Select((id, index) => new SampleArticle(id, number + 1, index + 1, file.Articles.Length)))
            .DistinctBy(article => article.Id).ToArray();
        int limit = Math.Min(articles.Length, MaxSampledArticles);
        var sample = limit == 1 ? [articles[0]] : Enumerable.Range(0, limit)
            .Select(index => articles[index * (articles.Length - 1) / (limit - 1)]).ToArray();
        var sources = new List<UsenetArticleSource>();
        string? note = null;
        await ProbeSource(primary, sample, fill: false);
        foreach (var fill in fills)
        {
            var remaining = sample.Where(article => article.EligibleForFill && !article.Verified).ToArray();
            if (remaining.Length == 0) break;
            await ProbeSource(fill, remaining, fill: true);
        }
        var results = sample.Select(article => article.Result()).ToArray();
        return new(articles.Length, sample.Length, results.Count(result => result.Outcome == "missing"),
            results.Count(result => result.Outcome == "unconfirmed"), sources.ToArray(), note)
        { MetadataSha256 = Convert.ToHexStringLower(SHA256.HashData(metadata)), Segments = results };

        async Task ProbeSource(ArticleSource source, SampleArticle[] selected, bool fill)
        {
            bool opened = false;
            int index = 0, requested = 0, verified = 0, missing = 0, rejected = 0;
            try
            {
                await using var session = await source.Open(token);
                opened = true;
                for (; index < selected.Length; index++)
                {
                    requested++;
                    var article = selected[index];
                    var (outcome, reply) = await CheckArticleBody(session, article, token);
                    article.Attempts.Add(new(source.Host, source.RouteId, fill, outcome, reply,
                        outcome == "rejected" ? "nntp-yenc-checksum" : null));
                    if (outcome == "verified") verified++;
                    if (outcome == "missing") missing++;
                    if (outcome == "rejected") rejected++;
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested && (opened || fill) &&
                error is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
            {
                var (code, reply) = ServerFailure(error);
                note ??= $"{source.Host} · " + (error is IOException ? error.Message : "Connection or time limit.");
                if (opened && index < selected.Length)
                    selected[index++].Attempts.Add(new(source.Host, source.RouteId, fill, "unconfirmed", reply, code));
                for (; index < selected.Length; index++)
                    selected[index].Attempts.Add(new(source.Host, source.RouteId, fill, "not-requested", FailureCode: code));
            }
            sources.Add(new(source.Host, source.RouteId, fill, verified)
            {
                Selected = selected.Length, Requested = requested, Missing = missing, Rejected = rejected, SessionOpened = opened
            });
        }
    }

    private static async Task<(string Outcome, int Reply)> CheckArticleBody(Session session, SampleArticle article, CancellationToken token)
    {
        var status = await session.Command("BODY <" + article.Id + ">", token);
        if (status is 423 or 430) return ("missing", status);
        if (status is 480 or 481 or 482) throw new NewsLoginException(status);
        if (status != 222) throw new NewsResponseException("body-response", status, $"{I18n.Diagnostic("Item verification not confirmed (NNTP)", "4a204cfe44d4")} {status}).");

        var part = await session.Begin(article.Parts > 1, token);
        if (part.First <= 0 || part.Last < part.First || part.Last > part.Total || part.Last - part.First >= MaxSampleArticleBytes ||
            article.Number == 1 && part.First != 1 || article.Number == article.Parts && part.Last != part.Total)
            throw new ArticlePayloadException("nntp-yenc-metadata", I18n.Diagnostic("Segment range invalid or greater than the 2 MiB sample limit.", "1de0584ab0d9"));
        try
        {
            var decoded = await session.Decode(Stream.Null, part.Last - part.First + 1, uint.MaxValue, token, _ => { },
                fullFile: part.First == 1 && part.Last == part.Total);
            if (article.Parts == 1 && decoded.ExpectedFileCrc is uint crc && ~decoded.FileCrc != crc)
                return ("rejected", status);
            return ("verified", status);
        }
        catch (ArticleChecksumException)
        {
            return ("rejected", status);
        }
    }
}
