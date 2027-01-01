using System.Collections.Concurrent;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private Task? telegramWorksReview;
    private DateTimeOffset nextTelegramWorksScan;

    private void ScheduleTelegramWorksReview()
    {
        var now = DateTimeOffset.UtcNow;
        if (nextTelegramWorksScan > now || telegramWorksReview?.IsCompleted == false ||
            running.Count != 0 || torrentSeeds.Count != 0 || !TunnelUnderlayReady()) return;
        nextTelegramWorksScan = now.AddMinutes(5);
        telegramWorksReview = Task.Run(async () =>
        {
            try { await ReviewTelegramWorks(lifetime.Token); }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or
                JsonException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        });
    }

    private async Task ReviewTelegramWorks(CancellationToken token)
    {
        if (!await telegramCacheLock.WaitAsync(0, token)) return;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var review = TelegramChannels.Select(channel => (Channel: channel, Snapshot: ReadTelegramCache(channel)))
                .Select(source => (source.Channel, source.Snapshot, Due: source.Snapshot.Items.Where(item =>
                    item.Works && TelegramReviewDue(item) <= now).OrderBy(TelegramReviewDue).Take(4).ToArray()))
                .Where(source => source.Due.Length > 0).OrderBy(source => TelegramReviewDue(source.Due[0])).FirstOrDefault();
            if (review.Due is null) return;

            var ids = review.Due.SelectMany(item => item.Profiles ?? []).Distinct().ToArray();
            string[] eligible;
            lock (gate)
            {
                if (running.Count != 0 || torrentSeeds.Count != 0 || !TunnelUnderlayReady()) return;
                var profiles = state.Profiles.Where(item => ids.Contains(item.Id)).ToArray();
                ids = profiles.Select(item => item.Id).ToArray();
                eligible = profiles.Where(item => LauncherAllows(item) || IsLauncherDownloadRoute(item))
                    .Select(item => item.Id).Take(24).ToArray();
            }
            var result = new ConcurrentDictionary<string, bool>();
            if (eligible.Length > 0)
            {
                if (!await TelegramReviewConnectionReady(token)) return;
                await ProbeProfilesCore(eligible, speed: false, exitAddress: true,
                    activeOnly: false, token, result);
                if (result.Values.Contains(false) && !await TelegramReviewConnectionReady(token)) return;
            }
            var updated = ApplyTelegramReview(review.Snapshot, review.Due, ids.ToHashSet(), result, DateTimeOffset.UtcNow);
            Storage.WriteTelegramSnapshot(review.Channel.Handle, updated);
        }
        finally { telegramCacheLock.Release(); }
    }

    private Task<bool> TelegramReviewConnectionReady(CancellationToken token) => ThroughService(IpFour, async (client, _, ct) =>
    {
        using var response = await client.GetAsync(IpFour, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return false;
        await using var data = await response.Content.ReadAsStreamAsync(ct);
        var body = await Torrent.ReadBounded(data, 128, ct);
        return System.Net.IPAddress.TryParse(System.Text.Encoding.ASCII.GetString(body).Trim(), out var address) && address is not null;
    }, token, timeLimit: TimeSpan.FromSeconds(15));

    private static DateTimeOffset TelegramReviewDue(TelegramCapture item) =>
        item.NextReview ?? (item.LastVerified ?? item.PostedAt).AddHours(72);

    private static TelegramCapture RecordTelegramSuccess(TelegramCapture item, DateTimeOffset first, DateTimeOffset last)
    {
        var works = item.Works || last - first >= TimeSpan.FromHours(48);
        return item with { FirstVerified = first, LastVerified = last, Works = works,
            NextReview = !works ? null : item.Works ? TelegramReviewDue(item) : last.AddHours(72) };
    }

    private static TelegramSnapshot ApplyTelegramReview(TelegramSnapshot snapshot, IReadOnlyList<TelegramCapture> due,
        IReadOnlySet<string> savedProfiles, IReadOnlyDictionary<string, bool> results, DateTimeOffset now)
    {
        var reviewIds = due.Select(item => item.Id).ToHashSet();
        var rejected = (snapshot.Rejected ?? []).Where(pair => pair.Value > now).ToDictionary();
        List<TelegramCapture> items = [];
        foreach (var item in snapshot.Items)
        {
            if (!reviewIds.Contains(item.Id)) { items.Add(item); continue; }
            var profiles = (item.Profiles ?? []).Where(savedProfiles.Contains).ToArray();
            if (profiles.Any(id => results.GetValueOrDefault(id)))
                items.Add(item with { LastVerified = now, NextReview = now.AddHours(24) });
            else if (profiles.All(id => results.ContainsKey(id)))
                rejected[item.Id] = now.AddHours(48);
            else
                items.Add(item with { NextReview = now.AddHours(1) });
        }
        return snapshot with { Items = items.ToArray(), Rejected = rejected };
    }
}
