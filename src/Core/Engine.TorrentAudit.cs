using System.Diagnostics;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record TorrentRouteProbe(string Outcome, double Milliseconds);

public sealed record TorrentRouteAudit(string Id, string Name, string Type, string? Source, bool Enabled,
    TorrentRouteProbe Https, TorrentRouteProbe HttpTracker, TorrentRouteProbe Dht, TorrentRouteProbe UdpTracker);

public sealed partial class Engine
{
    public async Task AuditTorrentRoutes(string[] ids, Func<TorrentRouteAudit, ValueTask> write, CancellationToken token, bool udpOnly = false)
    {
        using var network = UnmanagedNetworkOperation("For the profile test, use the protected Windows adapter as a basis.", useWindowsLauncher: udpOnly);
        Profile[] profiles;
        lock (gate)
        {
            RequireProtectedAdapter();
            profiles = state.Profiles.Where(profile => ids.Length == 0 ? profile.Enabled :
                ids.Contains(profile.Id, StringComparer.Ordinal)).ToArray();
            if (profiles.Length == 0 || ids.Except(profiles.Select(profile => profile.Id)).Any())
                throw new FormatException(I18n.Diagnostic("At least one profile ID was not found.", "a2d5fcc425ad"));
        }
        using var writer = new SemaphoreSlim(1);
        await Parallel.ForEachAsync(profiles, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token },
            async (profile, ct) =>
            {
                var result = await Audit(profile, ct);
                await writer.WaitAsync(ct);
                try { await write(result); }
                finally { writer.Release(); }
            });

        TorrentRouteAudit Result(Profile profile, TorrentRouteProbe https, TorrentRouteProbe httpTracker,
            TorrentRouteProbe dht, TorrentRouteProbe udpTracker) =>
            new(profile.Id, profile.Name, profile.Type, profile.SourceName, profile.Enabled, https, httpTracker, dht, udpTracker);

        async Task<TorrentRouteAudit> Audit(Profile profile, CancellationToken ct)
        {
            var unavailable = new TorrentRouteProbe("Not tested", 0);
            if (profile.Type == "tor")
                return Result(profile, new("Only for gate", 0), unavailable, unavailable, unavailable);
            // Open the configured route even if it was imported disabled. The live selection is left intact.
            Lease lease;
            string key;
            lock (gate)
            {
                RequireProtectedAdapter();
                var core = CoreFor(profile);
                bool throughWindows = udpOnly && LauncherEnabled && launcherReady &&
                    state.Settings.LauncherVpnProfile == LauncherWindowsVpn;
                key = throughWindows ? $"torrent-audit:{launcherGeneration}|{profile.Id}" : TransportKey(profile, core);
                lease = Borrow(key, profile, core, torParent: throughWindows);
            }
            try
            {
                var timeout = profile.Type is Transport.ChainProfileType or "upstream/psiphon" ? 35 : 7;
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
                startup.CancelAfter(TimeSpan.FromSeconds(timeout));
                Transport transport;
                try { transport = await lease.Transport.WaitAsync(startup.Token); }
                catch (Exception error) when (!ct.IsCancellationRequested && ProbeError(error))
                { return Result(profile, new("Start: " + Outcome(error), 0), unavailable, unavailable, unavailable); }

                var https = udpOnly ? Task.FromResult(unavailable) : Probe(async deadline =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Head, "https://example.com/");
                    request.Options.Set(Transport.NoRedirect, true);
                    using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline);
                    return response.IsSuccessStatusCode ? "ok" : $"HTTP {(int)response.StatusCode}";
                }, ct);
                var httpTracker = udpOnly ? Task.FromResult(unavailable) : Probe(async deadline =>
                {
                    // An empty request carries no infohash, peer ID or announce parameters.
                    using var request = new HttpRequestMessage(HttpMethod.Get, "http://tracker.opentrackr.org:1337/announce");
                    request.Options.Set(Transport.NoRedirect, true);
                    using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline);
                    return (int)response.StatusCode is 200 or 400 ? "ok" : $"HTTP {(int)response.StatusCode}";
                }, ct);
                var unsupported = new TorrentRouteProbe(profile.Type.StartsWith("xray/", StringComparison.Ordinal)
                    ? "UDP not supported by the app adapter" : "No UDP path", 0);
                var dht = !transport.SupportsTrackerUdp ? Task.FromResult(unsupported) : Probe(async deadline =>
                {
                    using var channel = await transport.OpenTrackerDatagrams("dht.transmissionbt.com", 6881, deadline);
                    return await Torrent.PingDht(channel, deadline) ? "ok" : "Invalid reply";
                }, ct);
                var udpTracker = !transport.SupportsTrackerUdp ? Task.FromResult(unsupported) : Probe(async deadline =>
                {
                    using var channel = await transport.OpenTrackerDatagrams("tracker.opentrackr.org", 1337, deadline);
                    _ = await Torrent.ConnectUdpTracker(channel, deadline);
                    return "ok";
                }, ct);
                await Task.WhenAll(https, httpTracker, dht, udpTracker);
                return Result(profile, https.Result, httpTracker.Result, dht.Result, udpTracker.Result);
            }
            finally { Return(key, lease, immediate: true); }
        }
    }

    public int AdoptTorrentChecks(IEnumerable<TorrentRouteAudit> audits)
    {
        lock (gate)
        {
            var successful = audits.Where(result => result.Dht.Outcome == "ok" && result.UdpTracker.Outcome == "ok")
                .GroupBy(result => result.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            int count = 0;
            foreach (var profile in state.Profiles)
            {
                if (!successful.TryGetValue(profile.Id, out var measured) || profile.Name != measured.Name ||
                    profile.Type != measured.Type || !Transport.ProfileSupportsTrackerUdp(profile)) continue;
                profile.TorrentVerifiedAt = DateTimeOffset.UtcNow;
                if (!profile.Enabled) profile.TorrentOnly = true;
                count++;
            }
            if (count > 0) Storage.Save(state);
            return count;
        }
    }

    private void RequireProtectedAdapter()
    {
        if (!AppTunnelHostReady(ReadHostNetwork()))
            throw new IOException(I18n.Diagnostic("Profile verification requires an active, filtered Windows VPN adapter.", "3ab96a39cf7c"));
    }

    private static async Task<TorrentRouteProbe> Probe(Func<CancellationToken, Task<string>> run, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var clock = Stopwatch.StartNew();
        try { return new(await run(timeout.Token), clock.Elapsed.TotalMilliseconds); }
        catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error))
        { return new(Outcome(error), clock.Elapsed.TotalMilliseconds); }
    }

    private static bool ProbeError(Exception error) => error is IOException or SocketException or HttpRequestException or
        OperationCanceledException or FormatException or System.Text.Json.JsonException or InvalidOperationException;

    private static string Outcome(Exception error) => error switch
    {
        OperationCanceledException => "Timeout",
        EndOfStreamException => "Tunnel closed the connection",
        HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        HttpRequestException => "HTTP connection failed",
        System.Security.Authentication.AuthenticationException => "TLS connection or certificate could not be checked",
        SocketException socket => socket.SocketErrorCode.ToString(),
        FormatException or System.Text.Json.JsonException => "Configuration or response invalid",
        IOException io when io.Message.StartsWith("The server name lacks an endpoint IP.", StringComparison.Ordinal)
            => "Endpoint IP missing",
        IOException io when io.Message.Contains("Encrypted transport", StringComparison.Ordinal)
            => "No encrypted transport",
        IOException { InnerException: System.Security.Authentication.AuthenticationException or SocketException } io => Outcome(io.InnerException!),
        _ => "Transportfehler"
    };
}
