using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TelegramChannel(string Handle, string? Page = null)
{
    public string Name => Page is null ? "Telegram/" + Handle : "Freedom Checker";
    public string Address => Page ?? "https://t.me/s/" + Handle;
}

public sealed record TelegramCapture(string Id, DateTimeOffset PostedAt, string Post, string Kind, string Name,
    string? Data = null, string? DirectUrl = null, string? Password = null, string[]? Profiles = null,
    DateTimeOffset? FirstVerified = null, DateTimeOffset? LastVerified = null, bool Works = false,
    DateTimeOffset? NextReview = null);

public sealed record TelegramSnapshot(DateTimeOffset? UpdatedAt, TelegramCapture[] Items,
    Dictionary<string, DateTimeOffset>? Rejected = null);
public sealed record TelegramUpdate(string Source, int Count, string? Issue = null);

public sealed partial class Engine
{
    public static IReadOnlyList<TelegramChannel> TelegramChannels { get; } = Array.AsReadOnly<TelegramChannel>(
        new[] { "ProxyMTProto", "iRoProxy", "iMTProto", "Myporoxy", "proxymtprotoir", "TelMTProto", "PinkProxy",
            "MTProxyStar", "TProxyRU", "mtpro_xyz", "NPROXY", "ProxyFree_Ru", "mt_proxi", "proxyy", "proxy4",
            "AzadNet", "V2rayBaaz", "VpnPlusProxy", "FlexEtesalGroup", "napsternetv", "Proxxiy", "Lent_Gc",
            "ProxySnipe", "iran_proxi", "mtpproxyirani" }
        .Select(handle => new TelegramChannel(handle))
        .Append(new("FreedomChecker", "https://freedomchecker.ateo.digital/en/proxy/")).ToArray());
    private readonly SemaphoreSlim telegramCacheLock = new(1);
    private Task? telegramBackgroundRefresh;
    private DateTimeOffset telegramBackgroundStarted;

    public void RefreshTelegramAfterPublicImport()
    {
        lock (gate)
        {
            if (telegramBackgroundRefresh?.IsCompleted == false || telegramBackgroundStarted > DateTimeOffset.UtcNow.AddHours(-1)) return;
            telegramBackgroundStarted = DateTimeOffset.UtcNow;
            telegramBackgroundRefresh = Task.Run(async () =>
            {
                try { await RefreshTelegramChannels(null, force: false, lifetime.Token); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException) { }
            });
        }
    }

    public TelegramSnapshot ReadTelegramCache(TelegramChannel channel)
    {
        CheckTelegramChannel(channel);
        return Storage.ReadTelegramSnapshot(channel.Handle);
    }

    public async Task<TelegramUpdate[]> RefreshTelegramChannels(TelegramChannel? only, bool force, CancellationToken token)
    {
        if (only is not null) CheckTelegramChannel(only);
        await telegramCacheLock.WaitAsync(token);
        try
        {
            var selected = only is null ? TelegramChannels.ToArray() : new[] { only };
            var results = new TelegramUpdate[selected.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, selected.Length),
                new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token }, async (i, ct) =>
                {
                    var channel = selected[i];
                    var previous = ReadTelegramCache(channel);
                    var now = DateTimeOffset.UtcNow;
                    if (!force && previous.UpdatedAt >= now.AddHours(-1))
                    {
                        results[i] = new(channel.Name, previous.Items.Length);
                        return;
                    }
                    try
                    {
                        var origin = new Uri(channel.Address);
                        var since = previous.UpdatedAt >= now.AddHours(-24) ? now.AddHours(-24) : now.AddHours(-48);
                        var incoming = await ThroughService(origin,
                            (client, _, cancel) => FetchTelegramCaptures(client, channel, since, cancel),
                            ct, timeLimit: TimeSpan.FromSeconds(80));
                        var merged = MergeTelegramCache(ObserveTelegramChecks(previous), incoming, now);
                        Storage.WriteTelegramSnapshot(channel.Handle, merged);
                        results[i] = new(channel.Name, merged.Items.Length);
                    }
                    catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or HttpRequestException or
                        FormatException or OperationCanceledException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                    {
                        results[i] = new(channel.Name, previous.Items.Length, error is OperationCanceledException
                            ? "Time limit on retrieval. Last state is maintained." : error.Message);
                    }
                });
            return results;
        }
        finally { telegramCacheLock.Release(); }
    }

    private static TelegramSnapshot MergeTelegramCache(TelegramSnapshot previous, IEnumerable<TelegramCapture> incoming, DateTimeOffset now)
    {
        var rejected = (previous.Rejected ?? []).Where(pair => pair.Value > now).ToDictionary();
        var merged = previous.Items.ToDictionary(item => item.Id);
        foreach (var item in incoming)
        {
            if (rejected.ContainsKey(item.Id)) continue;
            if (merged.TryGetValue(item.Id, out var old))
            {
                var latest = item.PostedAt >= old.PostedAt ? item : old;
                merged[item.Id] = latest with { Data = item.Data ?? old.Data, Password = latest.Password ?? old.Password,
                    Profiles = old.Profiles, FirstVerified = old.FirstVerified, LastVerified = old.LastVerified, Works = old.Works,
                    NextReview = old.NextReview };
            }
            else merged[item.Id] = item;
        }
        return new(now, merged.Values.Where(item => item.Works || item.PostedAt >= now.AddHours(-48) ||
            item.LastVerified >= now.AddHours(-72))
            .OrderByDescending(item => item.Works).ThenByDescending(item => item.PostedAt).Take(1000).ToArray(), rejected);
    }

    private TelegramSnapshot ObserveTelegramChecks(TelegramSnapshot snapshot)
    {
        lock (gate)
        {
            var checks = state.Profiles.Where(profile => profile.ExitAddress is not null && profile.ExitCheckedAt.HasValue)
                .ToDictionary(profile => profile.Id, profile => profile.ExitCheckedAt);
            return snapshot with { Items = snapshot.Items.Select(item =>
            {
                var latest = item.Profiles?.Select(id => checks.GetValueOrDefault(id)).Max();
                if (latest is not { } at || item.LastVerified >= at || at < item.PostedAt) return item;
                var first = item.FirstVerified ?? at;
                return RecordTelegramSuccess(item, first, at);
            }).ToArray() };
        }
    }

    public async Task<ImportResult> ImportTelegramCaptures(TelegramChannel channel, string[] ids, CancellationToken token)
    {
        await telegramCacheLock.WaitAsync(token);
        try
        {
            var snapshot = ReadTelegramCache(channel);
            var selected = ids.ToHashSet(StringComparer.Ordinal);
            var items = snapshot.Items.Where(item => selected.Contains(item.Id) && item.Kind is not ("Telegram-Proxy" or "NetMod-Text") &&
                item.Data is not null).ToArray();
            var results = new List<(TelegramCapture Item, ImportResult Result)>();
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                var data = item.Data!;
                try
                {
                    if (data.StartsWith("base64:", StringComparison.Ordinal))
                    {
                        if (!data.StartsWith("base64:TlBWUw", StringComparison.Ordinal))
                            throw new FormatException(I18n.Diagnostic("For this file type, only the export of the original attachment is available.", "b0180bb0b373"));
                        data = await Task.Run(() => Npvs.Open(Convert.FromBase64String(data[7..]), item.Password), token);
                    }
                    results.Add((item, Import([(data, item.Name)], enabled: false, sourceName: channel.Name, npvPassword: item.Password)));
                }
                catch (FormatException error) { results.Add((item, new(0, 0, [$"{item.Name}: {error.Message}"]))); }
            }
            if (items.Length == 0) return new(0, 0, ["This selection does not contain any locally available, importable configuration data."]);
            var imported = results.Where(item => item.Result.Added > 0).ToDictionary(item => item.Item.Id, item => item.Result.AddedProfileIds);
            if (imported.Count != 0)
                Storage.WriteTelegramSnapshot(channel.Handle, snapshot with
                {
                    Items = snapshot.Items.Select(item => imported.TryGetValue(item.Id, out var profiles)
                        ? item with { Profiles = [.. item.Profiles ?? [], .. profiles] } : item).ToArray()
                });
            return new(results.Sum(item => item.Result.Added), results.Sum(item => item.Result.Duplicates),
                results.SelectMany(item => item.Result.Errors).ToList());
        }
        finally { telegramCacheLock.Release(); }
    }

    public async Task CheckTelegramCaptures(TelegramChannel channel, string[] ids, CancellationToken token)
    {
        await telegramCacheLock.WaitAsync(token);
        try
        {
            var snapshot = ReadTelegramCache(channel);
            var selected = ids.ToHashSet(StringComparer.Ordinal);
            var profiles = snapshot.Items.Where(item => selected.Contains(item.Id)).SelectMany(item => item.Profiles ?? []).Distinct().ToArray();
            lock (gate) profiles = profiles.Where(id => state.Profiles.Any(profile => profile.Id == id)).ToArray();
            if (profiles.Length == 0) throw new FormatException(I18n.Diagnostic("First import supported profiles from the selection.", "d34c25e6abf2"));
            var started = DateTimeOffset.UtcNow;
            await ProbeProfiles(profiles, exitAddress: true, cancellation: token);
            HashSet<string> verified;
            lock (gate) verified = state.Profiles.Where(profile => profile.ExitCheckedAt >= started && profile.ExitAddress is not null)
                .Select(profile => profile.Id).ToHashSet();
            var now = DateTimeOffset.UtcNow;
            Storage.WriteTelegramSnapshot(channel.Handle, snapshot with { Items = snapshot.Items.Select(item =>
            {
                if (!selected.Contains(item.Id) || item.Profiles?.Any(profiles.Contains) != true) return item;
                if (!item.Profiles.Any(verified.Contains)) return item.Works ? item :
                    item with { FirstVerified = null, LastVerified = null };
                return RecordTelegramSuccess(item, item.FirstVerified ?? now, now);
            }).ToArray() });
        }
        finally { telegramCacheLock.Release(); }
    }

    private static void CheckTelegramChannel(TelegramChannel channel)
    {
        if (!TelegramChannels.Contains(channel)) throw new FormatException("This source is unknown.");
    }

    private static string TelegramId(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
