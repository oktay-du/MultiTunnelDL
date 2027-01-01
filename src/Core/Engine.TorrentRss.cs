using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record TorrentRssRule(string Source, string Include, string Exclude, string Route, int Minutes, bool Enabled,
    DateTimeOffset? Checked = null, int Queued = 0, string? Problem = null, string Name = "")
{
    internal string StorageKey => Key(Source, Name);
    internal static string Key(string source, string name) => name.Length == 0 ? source : source + "\0" + name;

    internal bool Matches(string title) => Terms(Include).All(term => title.Contains(term, StringComparison.OrdinalIgnoreCase)) &&
        !Terms(Exclude).Any(term => title.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static string[] Terms(string text) => text.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

public sealed partial class Engine
{
    private readonly HashSet<string> refreshingTorrentRss = new(StringComparer.OrdinalIgnoreCase);
    private Task? rssTick;

    public TorrentRssRule[] TorrentRssRules()
    {
        lock (gate) return state.TorrentRssRules.ToArray();
    }

    public ServiceView SaveTorrentRssSource(string name, string address)
    {
        var uri = Services.Url(address);
        if (!PublicTorrentRssAddress(uri) || !uri.IsDefaultPort)
            throw new FormatException(I18n.Diagnostic("Specify a public HTTPS address of an RSS or Atom feed.", "84153a342eac"));
        name = name.Trim();
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Provide a name for the RSS source.", "8823f100238c"));
        lock (gate)
        {
            var existing = state.Services.FirstOrDefault(feed => feed.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && (existing.Kind != "torrent-rss" || existing.Url != uri.AbsoluteUri))
                throw new FormatException(I18n.Diagnostic("This name is already assigned. Select a new name for a new address.", "b56d65f91036"));
            if (existing is not null) return new(existing.Name, existing.Kind, existing.Url, existing.Secret.Length > 0);
            if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
                throw new FormatException(I18n.Diagnostic("Specify the feed address without parameters or fragments.", "0d391413baab"));
            var feed = new Service(name, "torrent-rss", uri.AbsoluteUri, "", "");
            state.Services.Add(feed);
            try { Storage.Save(state); }
            catch { state.Services.Remove(feed); throw; }
            return new(feed.Name, feed.Kind, feed.Url, false);
        }
    }

    public async Task<SearchHit[]> PreviewTorrentRss(string source, string route, string include, string exclude, CancellationToken token)
    {
        Service feed;
        lock (gate)
        {
            feed = GetTorrentRssSource(source);
            ValidateTorrentRssRoute(route);
        }
        var rule = new TorrentRssRule(feed.Name, include.Trim(), exclude.Trim(), route, 30, false);
        if (rule.Include.Length > 240 || rule.Exclude.Length > 240 || rule.Include.Any(char.IsControl) || rule.Exclude.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Search words must be shorter than 241 characters.", "48a2685d90ec"));
        var hits = await ReadTorrentRss(feed, rule, token);
        return hits.Take(24).ToArray();
    }

    public TorrentRssRule SaveTorrentRssRule(string source, string include, string exclude, string route, int minutes, bool enabled,
        string name = "")
    {
        include = include.Trim();
        exclude = exclude.Trim();
        name = name.Trim();
        if (name.Length > 80 || name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The RSS rule name shall contain a maximum of 80 characters.", "b43037b36b59"));
        if (include.Length is < 1 or > 240 || exclude.Length > 240 || include.Any(char.IsControl) ||
            exclude.Any(char.IsControl) || minutes is < 5 or > 1440)
            throw new FormatException(I18n.Diagnostic("Specify search words and a call-up interval of 5 to 1440 minutes.", "8bb49f7a38ce"));
        lock (gate)
        {
            var feed = GetTorrentRssSource(source);
            ValidateTorrentRssRoute(route);
            var previous = state.TorrentRssRules;
            string key = TorrentRssRule.Key(feed.Name, name);
            int index = previous.FindIndex(rule => rule.StorageKey.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (previous.Count >= 32 && index < 0)
                throw new FormatException(I18n.Diagnostic("Up to 32 RSS rules are possible.", "564523300be2"));
            var existing = index < 0 ? null : previous[index];
            var next = new TorrentRssRule(feed.Name, include, exclude, route, minutes, enabled, Name: existing?.Name ?? name);
            state.TorrentRssRules = [.. previous];
            if (index < 0) state.TorrentRssRules.Add(next);
            else state.TorrentRssRules[index] = next;
            try { Storage.Save(state); }
            catch { state.TorrentRssRules = previous; throw; }
            return next;
        }
    }

    public bool RemoveTorrentRssRule(string source, string name = "")
    {
        lock (gate)
        {
            string key = TorrentRssRule.Key(source, name.Trim());
            int index = state.TorrentRssRules.FindIndex(rule => rule.StorageKey.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return false;
            var rule = state.TorrentRssRules[index];
            var found = state.TorrentRssHistory.Remove(rule.StorageKey, out var history);
            state.TorrentRssRules.RemoveAt(index);
            try { Storage.Save(state); }
            catch
            {
                state.TorrentRssRules.Insert(index, rule);
                if (found) state.TorrentRssHistory[rule.StorageKey] = history!;
                throw;
            }
            return true;
        }
    }

    public Task<TorrentRssRule> RefreshTorrentRssRule(string source, CancellationToken token, string name = "") =>
        RefreshTorrentRssRule(source, token, name, scheduled: null);

    private async Task<TorrentRssRule> RefreshTorrentRssRule(string source, CancellationToken token, string name, TorrentRssRule? scheduled)
    {
        TorrentRssRule rule;
        Service feed;
        lock (gate)
        {
            string key = TorrentRssRule.Key(source, name.Trim());
            rule = state.TorrentRssRules.Find(item => item.StorageKey.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException(I18n.Diagnostic("RSS rule not found.", "405d72f4dab6"));
            if (scheduled is not null && !ReferenceEquals(scheduled, rule)) return rule;
            if (refreshingTorrentRss.Contains(rule.StorageKey)) return rule;
            feed = GetTorrentRssSource(rule.Source);
            refreshingTorrentRss.Add(rule.StorageKey);
        }
        try
        {
            SearchHit[] hits = [];
            DownloadImportAnalysis? prepared = null;
            string[] processed = [];
            string? problem = null;
            try
            {
                hits = await ReadTorrentRss(feed, rule, token);
                string[] seen;
                lock (gate) seen = state.TorrentRssHistory.GetValueOrDefault(rule.StorageKey) ?? [];
                var previous = seen.ToHashSet(StringComparer.Ordinal);
                var pending = hits.Where(hit => !previous.Contains(RssKey(hit.Link)))
                    .DistinctBy(hit => RssKey(hit.Link)).Take(24).ToArray();
                if (pending.Length > 0)
                {
                    prepared = await AnalyzeDownloads(pending.Select(hit => new DownloadInput(hit.Link, Kind: "torrent")), token);
                    var rejected = prepared.Issues.Where(issue => !issue.Reason.Contains("bereits", StringComparison.OrdinalIgnoreCase))
                        .Select(issue => issue.Position).ToHashSet();
                    processed = pending.Where((_, index) => !rejected.Contains(index + 1))
                        .Select(hit => RssKey(hit.Link)).ToArray();
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested &&
                error is IOException or FormatException or HttpRequestException or OperationCanceledException or System.Xml.XmlException)
            { problem = error is OperationCanceledException ? "Time limit for RSS retrieval." : Outcome(error); }

            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                var index = state.TorrentRssRules.IndexOf(rule);
                if (index < 0 || !ReferenceEquals(state.TorrentRssRules[index], rule) ||
                    !state.Services.Contains(feed)) return rule;
                int queued = 0;
                if (problem is null && prepared is { Downloads.Length: > 0 })
                {
                    try
                    {
                        var before = state.Jobs.Count;
                        QueuePreparedDownloads(prepared.Downloads, prepared.Downloads.Select(_ => (string?)rule.Route).ToArray(),
                            new(Package: rule.Source, UseRules: false));
                        queued = state.Jobs.Count - before;
                    }
                    catch (Exception error) when (error is IOException or FormatException) { problem = Outcome(error); }
                }
                var current = rule with { Checked = DateTimeOffset.UtcNow, Queued = queued, Problem = problem };
                var existing = state.TorrentRssHistory.GetValueOrDefault(rule.StorageKey);
                state.TorrentRssRules[index] = current;
                if (problem is null && processed.Length > 0)
                    state.TorrentRssHistory[rule.StorageKey] = processed.Concat(existing ?? []).Distinct(StringComparer.Ordinal).Take(1000).ToArray();
                try { Storage.Save(state); }
                catch
                {
                    state.TorrentRssRules[index] = rule;
                    if (existing is null) state.TorrentRssHistory.Remove(rule.StorageKey);
                    else state.TorrentRssHistory[rule.StorageKey] = existing;
                    throw;
                }
                return current;
            }
        }
        finally { lock (gate) refreshingTorrentRss.Remove(rule.StorageKey); }
    }

    private Service GetTorrentRssSource(string source)
    {
        var feed = GetService(source);
        var uri = Services.Url(feed.Url);
        if (feed.Kind != "torrent-rss" || !PublicTorrentRssAddress(uri))
            throw new FormatException(I18n.Diagnostic("Select an external HTTPS RSS source from the search services.", "2b30406f56b5"));
        return feed;
    }

    private void ValidateTorrentRssRoute(string id)
    {
        if (!state.Profiles.Any(profile => profile.Id == id && profile.Type != "tor"))
            throw new FormatException(I18n.Diagnostic("For automatic retrievals, select a saved VPN or proxy profile.", "7ebf9b97c56e"));
    }

    private Task<SearchHit[]> ReadTorrentRss(Service feed, TorrentRssRule rule, CancellationToken token) =>
        ThroughService(Services.Url(feed.Url), async (http, _, ct) =>
        {
            using var filter = UseDomainFilter(DomainFilterUse.Torrent);
            var hits = await Services.Search(feed, http, rule.Include, ct);
            return hits.Where(hit => rule.Matches(hit.Title) && (hit.Link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                Uri.TryCreate(hit.Link, UriKind.Absolute, out var link) && PublicTorrentRssAddress(link)))
                .DistinctBy(hit => RssKey(hit.Link)).ToArray();
        }, token, rule.Route, jobRoute: true);

    private static bool PublicTorrentRssAddress(Uri uri) => uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.HostNameType == UriHostNameType.Dns && uri.IdnHost.Contains('.') &&
        !uri.IdnHost.TrimEnd('.').EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !uri.IdnHost.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) && !IsOnion(uri.IdnHost);

    private static string RssKey(string link)
    {
        var key = link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
            ? "magnet:" + Torrent.MagnetId(link) : link;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    private void ScheduleTorrentRss()
    {
        if (rssTick?.IsCompleted == false) return;
        var now = DateTimeOffset.UtcNow;
        var rule = state.TorrentRssRules.FirstOrDefault(item => item.Enabled && !refreshingTorrentRss.Contains(item.StorageKey) &&
            (item.Checked is null || now - item.Checked >= TimeSpan.FromMinutes(item.Minutes)) &&
            state.Services.Any(feed => feed.Kind == "torrent-rss" && feed.Name.Equals(item.Source, StringComparison.OrdinalIgnoreCase)));
        if (rule is null) return;
        rssTick = Task.Run(async () =>
        {
            try { await RefreshTorrentRssRule(rule.Source, lifetime.Token, rule.Name, scheduled: rule); }
            catch (Exception error) when (error is IOException or OperationCanceledException or FormatException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine(error.Message);
                if (!lifetime.IsCancellationRequested)
                    await Task.Delay(TimeSpan.FromMinutes(1), lifetime.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        });
    }
}
