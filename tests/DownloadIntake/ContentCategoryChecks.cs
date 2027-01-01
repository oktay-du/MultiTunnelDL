using System.Text;
using MultiTunnelDL.Core;

internal static class ContentCategoryChecks
{
    private static void CheckLibraryConstraints(string directory)
    {
        string folder = Path.Combine(directory, "Library");
        var date = DateTimeOffset.Parse("2026-03-18T08:00:00+01:00", System.Globalization.CultureInfo.InvariantCulture);
        var first = new DownloadItem("first", "https://library.fixture/1", "library.fixture")
        { File = Path.Combine(folder, "Files", "first.mkv"), Status = "Finished", CompletedAt = date, Bytes = 1024, ContentTags = ["HD", "German"] };
        DownloadItem[] rows = [first,
            first with { Id = "neighbor", File = Path.Combine(directory, "Library-old", "old.mkv") },
            first with { Id = "end", CompletedAt = date.AddDays(1) },
            first with { Id = "untagged", ContentTags = [], Bytes = 1025 },
            first with { Id = "one-tag", ContentTags = ["hd"] }];
        var filter = new LibraryConstraints(["HD", " German "], Folder: folder,
            CompletedFrom: date, CompletedBefore: date.AddDays(1), MinBytes: 1024, MaxBytes: 1024);
        var query = new LibraryQuery { Constraints = filter };
        if (Engine.FilterLibraryDownloads(rows, query).Single().Id != "first" ||
            !Engine.FilterLibraryDownloads(rows, query with { Constraints = filter with { TagMatch = "any" } })
                .Select(job => job.Id).SequenceEqual(["first", "one-tag"]) ||
            Engine.FilterLibraryDownloads(rows, query with { Constraints = new(OnlyWithoutTags: true) }).Single().Id != "untagged")
            throw new InvalidOperationException("Library filter must combine folder boundaries, dates, sizes and tag modes.");
    }

    internal static (Service Indexer, SearchHit[] Hits, SearchMediaFilter Wanted) CheckClassification(string directory)
    {
        var firstTorrent = new SearchHit("Torrent", "Torrent index", "torrent", "https://torrent.fixture/file.torrent",
            Seeders: 10, InfoHash: new string('a', 40));
        var alternate = firstTorrent with { Source = "Alternate", Link = "https://alternate.fixture/file.torrent", Seeders = 2 };
        var nzb = new SearchHit("NZB", "NZB index", "nzb", "https://indexer.fixture/file.nzb");
        var grouped = Engine.MergeSearchHits([firstTorrent, alternate, nzb]);
        if (Engine.MergeSearchHits(grouped, 1, SearchHitOrder.Seeders, hit => hit.Kind == "nzb") is not [{ Kind: "nzb" }] ||
            Engine.MergeSearchHits(grouped, 1, SearchHitOrder.Automatic, hit => hit.Source == "Alternate") is not
                [{ Source: "Alternate", OtherSources: null }])
            throw new InvalidOperationException("Search views must filter individual sources before grouping, sorting and limiting results.");

        var endpoint = new Uri("https://indexer.fixture/api");
        var indexer = new Service("Category fixture", "newznab", endpoint.AbsoluteUri, "", "");
        var samples = new (string Title, string Code, string Label)[]
        {
            ("Movie.fixture", "<n:attr name='category' value='2040'/>", ContentCategories.Movies),
            ("Series.fixture", "<category>5040</category>", ContentCategories.Television),
            ("Anime.S01E02.720p", "<n:attr name='category' value='5000'/><n:attr name='category' value='5070'/>" +
                "<n:attr name='language' value='ja'/><n:attr name='language' value='de-DE'/><n:attr name='resolution' value='1920x1080'/>" +
                "<n:attr name='season' value='2'/><n:attr name='episode' value='3-5,9'/>" +
                "<n:attr name='year' value='2024'/><n:attr name='subs' value='English'/>", ContentCategories.Anime),
            ("Audio.fixture", "<category>3040</category>", ContentCategories.Music),
            ("Spoken.fixture", "<category>3030</category>", ContentCategories.Audiobooks),
            ("Podcast.fixture", "<category>3050</category>", ContentCategories.Podcasts),
            ("Documentary.fixture", "<category>5080</category>", ContentCategories.Documents),
            ("Software.fixture", "<category>4010</category>", ContentCategories.Software),
            ("Explicit-category.fixture", "<n:attr name='category' value='6000'/>", ContentCategories.Adult),
            ("Document.pdf", "<category>100001</category>", ContentCategories.Documents),
            ("Opaque.iso", "<category>7900</category>", ContentCategories.Unknown),
            ("Video.ts", "", ContentCategories.Unknown),
            ("Conflicting.fixture", "<category>2040</category><category> 5070 </category>", ContentCategories.Unknown)
        };
        var items = samples.Select((sample, index) =>
            $"<item><title>{sample.Title}</title><enclosure url='https://indexer.fixture/{index}.nzb'/>{sample.Code}</item>");
        byte[] xml = Encoding.UTF8.GetBytes("<rss xmlns:n='http://www.newznab.com/DTD/2010/feeds/attributes/'><channel>" +
            string.Concat(items) + "</channel></rss>");
        var hits = Services.ParseFeed(xml, indexer, endpoint);
        if (!hits.Select(hit => hit.Category).SequenceEqual(samples.Select(sample => sample.Label)) ||
            Services.ParseFeed(xml, indexer with { Kind = "torznab" }, endpoint)[2] is not { Kind: "torrent", Category: ContentCategories.Anime })
            throw new InvalidOperationException("Indexer or filename categories were not mapped correctly.");
        var media = hits[2].MediaDetails();
        var wanted = new SearchMediaFilter(Language: "German", Height: 1080, Season: 2, Episode: 4, Year: 2024,
            Subtitle: "English", Version: SearchMediaFilter.MultiAudio);
        if (!wanted.Matches(media) || !(wanted with { Episode = 9 }).Matches(media) || (wanted with { Episode = 6 }).Matches(media) ||
            (wanted with { Height = 720 }).Matches(media) || (wanted with { Season = 1 }).Matches(media))
            throw new InvalidOperationException("Source metadata must override title guesses and preserve disjoint episodes.");
        if (SearchMedia.FromRelease("Reihe.S02E03-E05E09.Japanese.GermanSubs.OV.4K.mkv") is not
                { Season: 2, Height: 2160, Languages: ["Japanese"], Subtitles: ["German"], OriginalAudio: true,
                    Episodes: [{ From: 3, To: 5 }, { From: 9, To: 9 }], Extension: ".mkv" } ||
            SearchMedia.FromRelease("Series Season 0 Episode 4").Episodes is not [{ From: 4, To: 4 }] ||
            SearchMedia.FromRelease("Reihe.2x04.1080i.mp4") is not { Season: 2, Height: 1080, Episodes: [{ From: 4, To: 4 }] } ||
            SearchMedia.FromRelease("Reihe.S03.1080p") is not { Season: 3, Episodes: null } ||
            SearchMedia.FromRelease("Werkzeug.Linux.aarch64.tar.gz") is not { Platform: "Linux", Architecture: "ARM64", Extension: ".tar.gz" } ||
            SearchMedia.FromRelease("Unknown.x264.mkv") is not { Height: null, Architecture: null })
            throw new InvalidOperationException("Title metadata, subtitle separation, platform or architecture detection failed.");

        CheckLibraryConstraints(directory);
        return (indexer, hits, wanted);
    }

    internal static async Task Run(string directory)
    {
        var (indexer, hits, wanted) = CheckClassification(directory);
        var previous = Storage.Read();
        try
        {
            string jobId;
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
            {
                engine.SaveService(indexer.Name, indexer.Kind, indexer.Url, "fixture-key", "");
                var anime = (await engine.PrepareSearchHit(hits[2], default)).Single();
                if (anime.Category != ContentCategories.Anime || anime.Media is null || !wanted.Matches(anime.Media))
                    throw new InvalidOperationException("Search lost its category or media details in intake.");
                anime.SetClassification(null, [" Japanese ", "HD", "hd"]);
                var unknown = (await engine.PrepareSearchHit(hits[10], default)).Single();
                unknown.SetClassification("Linux images", ["Linux"]);
                engine.QueuePreparedDownloads([anime, unknown], [null, null], new(StartPaused: true));
                var tasks = engine.ListTasks("paused");
                var task = tasks.Single(item => item.Category == ContentCategories.Anime);
                jobId = task.Id;
                if (task is not { CategoryBasis: "search-result", Tags: ["Japanese", "HD"] } ||
                    !tasks.Any(item => item is { Category: "Linux images", CategoryBasis: "manual" }) ||
                    !engine.KnownContentCategories().Contains("Linux images"))
                    throw new InvalidOperationException("The queue lost classification or repeated equivalent tags.");
                var properties = engine.GetTaskProperties(jobId);
                engine.SaveTaskProperties(jobId, properties with { Comment = "fixture", Tags = null });
            }

            var saved = Storage.Read();
            var staged = saved.Jobs.Single(job => job.Id == jobId);
            staged.Status = "Conflict";
            staged.File = Path.Combine(directory, $".dna-{jobId}.part");
            staged.PendingOutputName = "classification-finished";
            Directory.CreateDirectory(staged.File);
            Directory.CreateDirectory(Path.Combine(directory, staged.PendingOutputName));
            File.WriteAllText(Path.Combine(staged.File, "test.txt"), "test");
            Storage.Save(saved);

            await using var reopened = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var finished = await reopened.ResolveDestinationConflict(jobId, "rename");
            if (finished.Task is not { Status: "finished", Category: ContentCategories.Anime, CategoryBasis: "search-result", Tags: ["Japanese", "HD"] } ||
                reopened.GetTaskProperties(jobId).Category != ContentCategories.Anime ||
                finished.Task.Media is null || !wanted.Matches(finished.Task.Media))
                throw new InvalidOperationException("A reopened and finished task lost its category or tags.");
            var view = reopened.SaveLibraryView(new("Anime in HD", new(Category: ContentCategories.Anime, Protocol: "usenet",
                Tag: " hd ", Media: wanted, GroupBy: "folder") { Order = "name" }));
            var compiled = await Commands.ReadSavedQuery(["library-views", "run", view.Id], default);
            var totalsBySource = reopened.LibraryDownloads(new(GroupBy: "source", Limit: 1));
            var without = reopened.LibraryDownloads(new(OnlyWithoutSearchProvider: true));
            if (totalsBySource.Groups.Sum(group => group.Count) != totalsBySource.Total || without.Total != totalsBySource.Facets.WithoutSearchProvider ||
                without.Items.Any(item => !string.IsNullOrEmpty(item.Task.SearchSource)))
                throw new InvalidOperationException("Library group counts must cover the filter beyond the displayed page.");
            var filteredBySource = reopened.LibraryDownloads(new(SearchProvider: indexer.Name, GroupBy: "source"));
            if (filteredBySource is not { Total: 1, Items: [{ Group.Kind: "source" }], Facets: { SearchProviders: [{ Count: 1 } provider],
                    Tags: [{ Count: 1, Value: "HD" }, { Count: 1, Value: "Japanese" }], WithoutTags: 0 } } ||
                provider.Value != indexer.Name || reopened.LibraryDownloads(new(SearchProvider: "missing-source")).Total != 0)
                throw new InvalidOperationException("Library source filtering, grouping or totals lost the supplying indexer.");
            if (compiled?.Result is not LibraryResult { Total: 1, Items: [{ Group.Kind: "folder" } item] } || item.Task.Id != jobId ||
                reopened.RunLibraryView(view.Id, new(Offset: 1)) is not { Total: 1, Items: [] })
                throw new InvalidOperationException("Saved library filters or pagination diverged from the active library.");
            if (view.Query.Order != "name" || Engine.SavedLibraryDownloads(view.Query).Revision ==
                Engine.SavedLibraryDownloads(view.Query with { Order = "oldest" }).Revision)
                throw new InvalidOperationException("A library order must survive saving and distinguish pagination revisions.");
            var renamed = reopened.SaveLibraryView(new("Anime in German", view.Query, view.Id));
            if (renamed.Id != view.Id || reopened.LibraryViews().Single(item => item.Id == view.Id).Name != renamed.Name)
                throw new InvalidOperationException("Updating a library view must keep its stable ID.");
            var preview = reopened.ClassifyLibraryDownloads(new([jobId, jobId], ContentCategories.Documents, [], "replace", Preview: true));
            if (preview is not { Selected: 1, Preview: true, Changes: [{ Category: ContentCategories.Documents, PreviousCategoryBasis: "search-result", CategoryBasis: "manual", Tags: [] }] } ||
                reopened.GetTaskProperties(jobId).Category != ContentCategories.Anime)
                throw new InvalidOperationException("Batch classification preview should deduplicate IDs and avoid writes.");
            try
            {
                reopened.ClassifyLibraryDownloads(new([jobId, "missing-finished-download"], ContentCategories.Documents));
                throw new InvalidOperationException("A missing download was accepted by batch classification.");
            }
            catch (FileNotFoundException) when (reopened.GetTaskProperties(jobId).Category == ContentCategories.Anime) { }
            var mergedTags = reopened.ClassifyLibraryDownloads(new([jobId], Tags: ["Japanese", "Custom tag"]));
            if (mergedTags.Changes.Single().Tags is not ["Japanese", "HD", "Custom tag"])
                throw new InvalidOperationException("Existing tags must be preserved and equivalent tags kept once.");
            try
            {
                reopened.ClassifyLibraryDownloads(new([jobId], ContentCategories.Documents, [], "replace", ExpectedRevision: preview.Revision));
                throw new InvalidOperationException("An outdated classification preview was committed.");
            }
            catch (LibraryClassificationConflictException) when (reopened.GetTaskProperties(jobId).Category == ContentCategories.Anime) { }
            var current = reopened.ClassifyLibraryDownloads(new([jobId], ContentCategories.Documents, [], "replace", Preview: true));
            reopened.ClassifyLibraryDownloads(new([jobId], ContentCategories.Documents, [], "replace", ExpectedRevision: current.Revision));
            var updated = Storage.Read().Jobs.Single(job => job.Id == jobId);
            if (updated.ContentCategory != ContentCategories.Documents || updated.ContentCategoryBasis != "manual" || updated.ContentTags is not [])
                throw new InvalidOperationException("A finished task could not be reclassified or clear its tags.");
            if (reopened.RunLibraryView(view.Id).Total != 0 || reopened.RemoveLibraryView(view.Id).Id != view.Id ||
                reopened.LibraryViews().Any(item => item.Id == view.Id) || !reopened.ListTasks().Any(item => item.Id == jobId))
                throw new InvalidOperationException("A view should follow current classifications and removal must preserve downloads.");

            reopened.SaveService("Film metadata", "radarr", "https://movies.fixture.invalid/", "", "");
            reopened.SaveService("Film-Streams", "stremio", "https://streams.fixture.invalid/manifest.json", "", "");
            reopened.SaveService("Catalogue of files", "torznab", "https://files.fixture.invalid/api", "", "");
            string[] mediaSources = ["service:Film metadata", "service:Film-Streams", "service:Catalogue of files"];
            var metadata = new Service("Film metadata", "radarr", "https://movies.fixture.invalid/", "", "");
            var unknownFilm = Services.MovieMetadata(metadata, "Film without IMDb", 2024, null, null)!;
            var differentFilm = Services.MovieMetadata(metadata, "Second film without IMDb", 2024, null, null)!;
            if (Engine.MergeSearchHits([unknownFilm, differentFilm]).Length != 2)
                throw new InvalidOperationException("Different films without an IMDb ID must stay distinct in results.");
            var followUp = reopened.PreviewMediaLookup(new(new("Film Fixture", "movie", 2024, "TT1234567"), mediaSources));
            if (followUp.Queries is not [
                    { Mode: "title", Search.Query: "Film Fixture 2024", Search.Sources: ["service:Catalogue of files"] },
                    { Mode: "imdb", Search.Query: "tt1234567", Search.Sources: ["service:Film-Streams"] } ] ||
                reopened.PreviewMediaLookup(new(new("Film Fixture", "movie"), mediaSources)).Queries.Length != 1)
                throw new InvalidOperationException("Metadata lookup must employ ID or text exactly on the reviewed file sources.");
            var combinedTerms = Engine.MediaLookupSourceQueries(followUp);
            if (combinedTerms.Values.Count(term => term.Mode == "imdb" && term.Query == "tt1234567") != 1 ||
                combinedTerms.Values.Count(term => term.Mode == "text" && term.Query == "Film Fixture 2024") != 1)
                throw new InvalidOperationException("A combined media lookup must preserve each provider type’s reviewed term.");
            if (followUp.Revision.Length != 64 || reopened.RequireMediaLookup(
                new(new("Film Fixture", "movie", 2024, "tt1234567"), mediaSources), followUp.Revision).Queries.Length != 2)
                throw new InvalidOperationException("A reviewed follow-up must retain its normalized title and IMDb queries.");
            try
            {
                reopened.RequireMediaLookup(new(new("Another Film", "movie", 2024, "tt1234567"), mediaSources), followUp.Revision);
                throw new InvalidOperationException("A changed media lookup was accepted under the prior revision.");
            }
            catch (MediaLookupChangedException) { }
            reopened.SetWinMxWpnSettings(true, "1.1.1.1:6699");
            var legacySource = new MediaLookupInput(new("Film Fixture", "movie"), ["network:winmx-wpn"]);
            var legacyPreview = reopened.PreviewMediaLookup(legacySource);
            reopened.SetWinMxWpnSettings(true, "1.1.1.2:6699");
            try
            {
                reopened.RequireMediaLookup(legacySource, legacyPreview.Revision);
                throw new InvalidOperationException("A changed legacy search endpoint must invalidate the reviewed follow-up.");
            }
            catch (MediaLookupChangedException) { }
            var sonarr = new Service("Serial metadata", "sonarr", "https://series.fixture.invalid/", "", "");
            using var seriesJson = System.Text.Json.JsonDocument.Parse("""{"title":"Series Fixture","year":2024,"imdbId":"tt5432100","tvdbId":4567,"seriesType":"anime"}""");
            if (Services.SeriesMetadata(sonarr, seriesJson.RootElement) is not
                { Category: ContentCategories.Anime, MediaIdentity: { Kind: "series", Imdb: "tt5432100", Tvdb: 4567 } series })
                throw new InvalidOperationException("Sonarr should preserve the series identity and anime category.");
            var titleScope = reopened.PreviewMediaLookup(new(series with { Season = 2 }, mediaSources));
            if (titleScope.Queries is not [{ Mode: "title", Search.Query: "Series Fixture 2024 S02" }] ||
                !titleScope.SkippedSources.Any(item => item.Reason == "episode-required"))
                throw new InvalidOperationException("A whole season should use title sources and explain the episode-only provider.");
            var episodeScope = reopened.PreviewMediaLookup(new(series with { Season = 2, Episode = 3 }, mediaSources));
            if (episodeScope.Queries is not [{ Search.Query: "Series Fixture 2024 S02E03" }, { Search.Query: "tt5432100:2:3" }] ||
                reopened.PreviewMediaLookup(new(series with { Imdb = "tt5432100:2:3" }, mediaSources)).Media.Episode != 3)
                throw new InvalidOperationException("Title and IMDb queries must preserve the same selected episode.");
            var knownSuffix = reopened.PreviewMediaLookup(new(series with { Title = "Series Fixture s02e03", Season = 2, Episode = 3 }, mediaSources));
            if (knownSuffix.Queries is not [{ Search.Query: "Series Fixture 2024 S02E03" }, { Search.Query: "tt5432100:2:3" }])
                throw new InvalidOperationException("The fallback query must keep the year before a single episode suffix.");
        }
        finally { Storage.Save(previous); }
        Console.WriteLine("Newznab and Torznab categories, advanced media filters, title fallbacks, category and metadata across intake, restart and completion verified.");
    }
}
