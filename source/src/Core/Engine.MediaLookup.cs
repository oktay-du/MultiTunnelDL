using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record MediaIdentity(string Title, string Kind, int? Year = null, string? Imdb = null, long? Tmdb = null,
    int? Season = null, int? Episode = null, long? Tvdb = null);
public sealed record MediaLookupInput(MediaIdentity? Media, string[]? Sources = null);
public sealed record MediaLookupStart(MediaIdentity? Media, string[]? Sources, string? Mode, string? ExpectedRevision);
public sealed record MediaLookupQuery(string Mode, SearchQuery Search, SearchSourceOption[] Sources);
public sealed record MediaLookupSourceQuery(string Query, string Mode, string? SourceRevision);
public sealed record MediaLookupSkippedSource(SearchSourceOption Source, string Reason);
public sealed record MediaLookupPreview(MediaIdentity Media, MediaLookupQuery[] Queries, MediaLookupSkippedSource[] SkippedSources)
{
    public string Revision { get; init; } = "";
}

public sealed class MediaLookupChangedException() : IOException(I18n.Diagnostic("Search scope or sources have changed since the media preview.", "c29a61fca4e0"));

public sealed partial class Engine
{
    private static readonly Regex ImdbMovieId = new(@"\Att[0-9]{5,12}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ImdbEpisodeId = new(@"\Att[0-9]{5,12}:[0-9]{1,3}:[0-9]{1,4}\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public MediaLookupPreview PreviewMediaLookup(MediaLookupInput input, TorrentPluginSelection? plugin = null) =>
        BuildMediaLookup(input, SearchSources(plugin));

    public SearchRunStatus StartMediaLookup(MediaLookupStart request)
    {
        if (request.Mode is not ("all" or "title" or "imdb")) throw new FormatException(I18n.Diagnostic("Select the search mode all, title or imdb.", "d9e181e31bec"));
        var reviewed = RequireMediaLookup(new(request.Media, request.Sources), request.ExpectedRevision);
        var sources = MediaLookupSourceQueries(reviewed, request.Mode);
        if (sources.Count == 0) throw new FormatException(I18n.Diagnostic("This search mode has no available sources when selecting.", "0aa3017b8c8e"));
        string title = request.Mode == "all" ? MediaLookupTitleQuery(reviewed) : sources.Values.First().Query;
        var search = PrepareFilteredSearch(new(title, sources.Keys.ToArray()));
        return StartSearchRun(search with { SourceQueries = sources });
    }

    public static string MediaLookupTitleQuery(MediaLookupPreview reviewed) =>
        reviewed.Queries.FirstOrDefault(query => query.Mode == "title")?.Search.Query ?? reviewed.Queries.FirstOrDefault()?.Search.Query ?? reviewed.Media.Title;

    public static IReadOnlyDictionary<string, MediaLookupSourceQuery> MediaLookupSourceQueries(MediaLookupPreview reviewed, string mode = "all") =>
        reviewed.Queries.Where(query => mode == "all" || query.Mode == mode)
            .SelectMany(query => query.Sources.Select(source => (Id: source.Id,
                Value: new MediaLookupSourceQuery(query.Search.Query, source.QueryMode, source.Revision))))
            .ToDictionary(item => item.Id, item => item.Value, StringComparer.OrdinalIgnoreCase);

    public MediaLookupPreview RequireMediaLookup(MediaLookupInput input, string? expected, TorrentPluginSelection? plugin = null)
    {
        if (expected is not { Length: 64 } || !expected.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the revision from the media preview.", "2f66cec8feb4"));
        MediaLookupPreview preview;
        try { preview = PreviewMediaLookup(input, plugin); }
        catch (FileNotFoundException) { throw new MediaLookupChangedException(); }
        if (!preview.Revision.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new MediaLookupChangedException();
        return preview;
    }

    internal static MediaLookupPreview PreviewSavedMediaLookup(MediaLookupInput input) =>
        BuildMediaLookup(input, GetSavedSearchSources());

    internal static string? MediaImdbId(string? value, string kind)
    {
        var id = value?.Trim();
        if (id is null || id.Length > 25) return null;
        return (kind == "series" ? ImdbEpisodeId : ImdbMovieId).IsMatch(id) ? id.ToLowerInvariant() : null;
    }

    private static MediaLookupPreview BuildMediaLookup(MediaLookupInput input, SearchSourceOption[] available)
    {
        if (input.Media is not { } media || media.Kind is not ("movie" or "series") || string.IsNullOrWhiteSpace(media.Title))
            throw new FormatException(I18n.Diagnostic("Enter a title and movie or series for media search.", "97514fa5929b"));
        var title = NormalizeSearchTerm(media.Title);
        if (media.Year is < 1800 or > 2200 || media.Tmdb is <= 0 || media.Tvdb is <= 0 ||
            media.Season is < 0 or > 999 || media.Episode is < 0 or > 9999)
            throw new FormatException(I18n.Diagnostic("Year, media identifier, squadron or episode are invalid.", "3411bde82c18"));
        if (media.Kind == "movie" && (media.Season is not null || media.Episode is not null))
            throw new FormatException(I18n.Diagnostic("The season and episode are part of a series.", "d3332e1d7844"));
        var imdb = MediaImdbId(media.Imdb, "movie");
        int? season = media.Season, episode = media.Episode;
        if (media.Kind == "series" && MediaImdbId(media.Imdb, "series") is { } qualified)
        {
            var parts = qualified.Split(':');
            int suppliedSeason = int.Parse(parts[1], CultureInfo.InvariantCulture);
            int suppliedEpisode = int.Parse(parts[2], CultureInfo.InvariantCulture);
            if ((season is not null && season != suppliedSeason) || (episode is not null && episode != suppliedEpisode))
                throw new FormatException(I18n.Diagnostic("The squadron and episode do not match the IMDb episomy.", "03b9ea828c3d"));
            (imdb, season, episode) = (parts[0], suppliedSeason, suppliedEpisode);
        }
        if (!string.IsNullOrWhiteSpace(media.Imdb) && imdb is null)
            throw new FormatException(I18n.Diagnostic("Provide a valid IMDb identifier.", "923c01780c11"));
        if (episode is not null && season is null) throw new FormatException(I18n.Diagnostic("Choose a squadron as well.", "555ac5269439"));
        string? lookupId = media.Kind == "movie" ? imdb :
            imdb is not null && season is int sn && episode is int ep ? FormattableString.Invariant($"{imdb}:{sn}:{ep}") : null;

        var byId = available.ToDictionary(source => source.Id, StringComparer.OrdinalIgnoreCase);
        var selected = input.Sources is { } requested
            ? NormalizeSearchSources(requested).Select(id => byId.TryGetValue(id, out var source) ? source :
                throw new FileNotFoundException($"{I18n.Diagnostic("The search source", "621e5d51c3e5")} {id} {I18n.Diagnostic("is not available.", "5c717cf38a36")}")).ToArray()
            : available;

        List<MediaLookupQuery> queries = [];
        List<MediaLookupSkippedSource> skipped = [];
        var titleSources = selected.Where(source => source.QueryMode == "text").ToArray();
        var identifierSources = selected.Where(source => source.QueryMode == "imdb").ToArray();
        if (titleSources.Length > 0)
        {
            var yearSuffix = media.Year is int year ? " " + year.ToString(CultureInfo.InvariantCulture) : "";
            string episodeSuffix = season is not int number ? "" : episode is int episodeNumber
                ? FormattableString.Invariant($" S{number:D2}E{episodeNumber:D2}") : FormattableString.Invariant($" S{number:D2}");
            var termTitle = episodeSuffix.Length > 0 && title.EndsWith(episodeSuffix, StringComparison.OrdinalIgnoreCase)
                ? title[..^episodeSuffix.Length].TrimEnd() : title;
            if (yearSuffix.Length > 0 && termTitle.Length + yearSuffix.Length + episodeSuffix.Length <= 200 &&
                !termTitle.EndsWith(yearSuffix, StringComparison.Ordinal) && !termTitle.EndsWith("(" + yearSuffix.Trim() + ")", StringComparison.Ordinal))
                termTitle += yearSuffix;
            int cutoff = Math.Min(termTitle.Length, 200 - episodeSuffix.Length);
            if (cutoff < termTitle.Length && char.IsHighSurrogate(termTitle[cutoff - 1])) cutoff--;
            string term = termTitle[..cutoff].TrimEnd() + episodeSuffix;
            queries.Add(new("title", new(term, titleSources.Select(source => source.Id).ToArray()), titleSources));
        }
        if (lookupId is not null && identifierSources.Length > 0)
            queries.Add(new("imdb", new(lookupId, identifierSources.Select(source => source.Id).ToArray()), identifierSources));
        else
            skipped.AddRange(identifierSources.Select(source => new MediaLookupSkippedSource(source, imdb is null ? "imdb-required" : "episode-required")));
        skipped.AddRange(selected.Where(source => source.QueryMode == "metadata")
            .Select(source => new MediaLookupSkippedSource(source, "metadata-source")));
        var normalized = media with { Title = title, Imdb = lookupId ?? imdb, Season = season, Episode = episode };
        var material = JsonSerializer.SerializeToUtf8Bytes(new { media = normalized, queries, skipped }, Storage.Json);
        return new(normalized, [.. queries], [.. skipped]) { Revision = Convert.ToHexStringLower(SHA256.HashData(material)) };
    }
}
