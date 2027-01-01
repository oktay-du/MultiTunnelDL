using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    // Each instance belongs to one engine route. Rebuild the same protected
    // handler chain for another identity, including its DNS and socket policy.
    private sealed class RoutedHttpClient(HttpMessageHandler handler, Func<HttpClient> create) : HttpClient(handler)
    {
        public HttpClient Separate() => create();
    }

    private sealed class Pool(HttpClient client)
    {
        public HttpClient Client { get; } = client;
        public int Users;
        public long LastUse;
    }

    private readonly Dictionary<string, Pool> downloadPools = new();
    private long useNumber;

    internal sealed class DownloadLease(HttpClient client, Action? release) : IDisposable
    {
        public HttpClient Client { get; } = client;
        private Action? onDispose = release;
        public void Dispose() => Interlocked.Exchange(ref onDispose, null)?.Invoke();
    }

    internal DownloadLease DownloadClient(HttpRequestMessage request, string? account, string? plugin)
    {
        if (Client is not RoutedHttpClient route) return new(Client, null); // fixture or specialized host
        if (account is null && plugin is null && request.Headers.Authorization is null &&
            !request.Headers.Contains("Cookie") && !request.Headers.Contains("X-Api-Key"))
            return new(Client, null);

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            digest.AppendData(BitConverter.GetBytes(bytes.Length));
            digest.AppendData(bytes);
            CryptographicOperations.ZeroMemory(bytes);
        }
        Add(request.RequestUri!.GetLeftPart(UriPartial.Authority));
        Add(account ?? "");
        Add(plugin ?? "");
        foreach (var header in request.Headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (header.Key is "Range" or "If-Range") continue;
            Add(header.Key);
            foreach (var value in header.Value) Add(value);
        }
        var key = Convert.ToHexString(digest.GetHashAndReset());
        lock (downloadPools)
        {
            ObjectDisposedException.ThrowIf(closing != 0, this);
            if (!downloadPools.TryGetValue(key, out var pool))
            {
                if (downloadPools.Count >= 16)
                {
                    var idle = downloadPools.Where(p => p.Value.Users == 0).MinBy(p => p.Value.LastUse);
                    if (idle.Value is null)
                    {
                        var dedicated = route.Separate();
                        return new(dedicated, dedicated.Dispose);
                    }
                    downloadPools.Remove(idle.Key);
                    idle.Value.Client.Dispose();
                }
                downloadPools.Add(key, pool = new(route.Separate()));
            }
            pool.Users++;
            return new(pool.Client, () =>
            {
                lock (downloadPools)
                {
                    pool.Users--;
                    pool.LastUse = ++useNumber;
                }
            });
        }
    }

    private void CloseDownloadClients()
    {
        lock (downloadPools)
        {
            foreach (var pool in downloadPools.Values) pool.Client.Dispose();
            downloadPools.Clear();
        }
    }
}

internal sealed class RangeBudget : IDisposable
{
    private static readonly ConditionalWeakTable<HttpClient, SemaphoreSlim> Limits = new();
    private readonly SemaphoreSlim limit;
    private int held;
    private RangeBudget(SemaphoreSlim limit) => this.limit = limit;

    internal static RangeBudget? TryEnter(HttpClient http, int count)
    {
        var slots = new RangeBudget(Limits.GetValue(http, _ => new(8, 8)));
        while (slots.held < count)
        {
            if (!slots.limit.Wait(0))
            {
                slots.Dispose();
                return null;
            }
            slots.held++;
        }
        return slots;
    }

    public void Dispose()
    {
        var count = Interlocked.Exchange(ref held, 0);
        if (count > 0) limit.Release(count);
    }
}
