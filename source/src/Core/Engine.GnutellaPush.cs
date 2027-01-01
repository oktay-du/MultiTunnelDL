using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record GnutellaPushOptions(bool Enabled, int Port = 0, string? ObserverRoute = null, bool UseSocksBind = false);
public sealed record GnutellaPushEvent(string Stage, string? Endpoint, string Status, DateTimeOffset At);

public sealed partial class Engine
{
    private readonly SemaphoreSlim gnutellaPushSlot = new(1, 1);
    private string? gnutellaBindRejectedRoute;
    private readonly Dictionary<(string ClientId, string Sha1, long Size, uint Index), (IPEndPoint[] Proxies, DateTimeOffset ExpiresAt)>
        gnutellaRecentProxies = [];

    public RouteServiceChoice[] GnutellaPushObserverRoutes()
    {
        lock (gate)
            return state.Profiles.Where(IsGnutellaObserverProfile).Select(profile =>
                new RouteServiceChoice(profile.Id, RouteDisplayName(profile.Type, profile.Name, profile.SourceName, CountryOf(profile))))
                .ToArray();
    }

    private bool IsGnutellaObserverProfile(Profile profile) =>
        profile.Enabled && (IsLauncherDownloadRoute(profile) || IsApplicationProfile(profile)) && IsLauncherProtocol(profile);

    private (string Key, Lease Lease) BorrowGnutellaObserver(string id)
    {
        lock (gate)
        {
            var profile = state.Profiles.Find(profile => profile.Id == id && IsGnutellaObserverProfile(profile)) ??
                throw new IOException(I18n.Diagnostic("The second managed VPN route for Gnutella is currently unavailable.", "834b8dddf69b"));
            var core = CoreFor(profile);
            string key = TransportKey(profile, core);
            return (key, Borrow(key, profile, core));
        }
    }

    public GnutellaSettings SetGnutellaPush(bool enabled, int? port = null, string? observerRoute = null, bool? useSocksBind = null)
    {
        lock (gate)
        {
            var current = GetGnutellaSettings();
            var previous = current.Push;
            return SetGnutellaSettings(current.Enabled, current.Peers,
                new(enabled, port ?? previous?.Port ?? 0, observerRoute ?? previous?.ObserverRoute,
                    useSocksBind ?? previous?.UseSocksBind ?? false));
        }
    }

    private void ValidateGnutellaPushSettings(GnutellaPushOptions options)
    {
        if (options.Port is < 0 or > ushort.MaxValue or 53 ||
            options.ObserverRoute is { Length: > 160 } || options.ObserverRoute?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Gnutella Push requires a valid TCP port and a stored second route.", "7abbf62d18f8"));
        if (options.Enabled && !options.UseSocksBind &&
            (options.Port == 0 || !GnutellaPushObserverRoutes().Any(route => route.Id == options.ObserverRoute)))
            throw new FormatException(I18n.Diagnostic("For Gnutella Push, select the forwarded VPN port and a second managed VPN route.", "22754328eb42"));
    }

    private static bool SupportsGnutellaPushRoute(GnutellaPushOptions push, string profileId) =>
        push.UseSocksBind ? profileId != LauncherWindowsVpn : profileId == LauncherWindowsVpn;

    private bool GnutellaPushUsable(string profileId) =>
        state.Settings.GnutellaPush is { Enabled: true } options && SupportsGnutellaPushRoute(options, profileId) &&
        (options.UseSocksBind ? !state.Settings.UnsafeRouting && !state.Settings.AllowPhysicalUnderlay :
            options.Port is > 0 and <= ushort.MaxValue and not 53 &&
            state.Profiles.Exists(profile => profile.Id == options.ObserverRoute && IsGnutellaObserverProfile(profile)));

    private bool GnutellaPushDiscoveryConfigured(Transport? transport = null) =>
        !string.IsNullOrWhiteSpace(state.Settings.GnutellaPeers) ||
        state.Settings.GnutellaMojito is { Enabled: true, LookupForDownloads: true, Nodes.Length: > 0 } &&
        transport?.SupportsProtectedPeerUdp != false;

    private void RememberGnutellaPushProxies(IEnumerable<Gnutella.FileLink> files)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var file in files)
            if (file is { PushId: string client, Index: uint index, PushProxies.Length: > 0 })
                gnutellaRecentProxies[(client, file.Sha1, file.Size, index)] = (file.PushProxies, now.AddMinutes(5));
        foreach (var entry in gnutellaRecentProxies.OrderByDescending(item => item.Value.ExpiresAt)
            .Skip(128).Concat(gnutellaRecentProxies.Where(item => item.Value.ExpiresAt <= now))
            .Select(item => item.Key).Distinct().ToArray())
            gnutellaRecentProxies.Remove(entry);
    }

    private async Task SaveGnutellaPush(Transport route, Transfer transfer, Gnutella.FileLink source, string staging,
        Action<long, long?> progress, Action<GnutellaPushEvent> events, Action<long, int> payload, string routeName,
        Action<GnutellaMojitoReceipt> recordMojito, Action<GnutellaThexStatus> recordThex, GnutellaThexCache thexCache,
        Action<int> skipVerifiedPrefix, CancellationToken token, RangeDonor? donor)
    {
        bool sharedPort = transfer.ProfileId == LauncherWindowsVpn;
        if (sharedPort) await gnutellaPushSlot.WaitAsync(token);
        try
        {
            GnutellaPushOptions options;
            IPEndPoint[] peers;
            lock (gate)
            {
                if (state.Settings.GnutellaPush is not { Enabled: true } saved)
                    throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("Gnutella Push is deactivated.", "c5e29387676c"), code: "push-disabled");
                if (!GnutellaPushUsable(transfer.ProfileId) || GnutellaVpnCandidate()?.Id != transfer.ProfileId)
                    throw new GnutellaDownload.PeerTransferException(
                        "The Gnutella return channel is not available on the active protected VPN route.");
                options = saved;
                peers = GnutellaEndpoints(state.Settings.GnutellaPeers);
                if (source is { PushId: string client, Index: uint index, PushProxies: null } &&
                    gnutellaRecentProxies.TryGetValue((client, source.Sha1, source.Size, index), out var recent) &&
                    recent.ExpiresAt > DateTimeOffset.UtcNow)
                    source = source with { PushProxies = recent.Proxies };
            }
            var mojito = MojitoDownloadNodes(route, transfer.ProfileId);
            if (peers.Length == 0 && mojito.Length == 0 && source.PushProxies is not { Length: > 0 })
                throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("Save for Gnutella Push Ultrapeers or a Mojito startup node.", "db91bf4740da"));
            if (options.UseSocksBind && !route.SupportsManagedPeerBind)
                throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("The selected app VPN does not provide a managed SOCKS5 return channel.", "3ca9b7547956"));

            using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
            setup.CancelAfter(TimeSpan.FromSeconds(30));
            IPAddress exit;
            try
            {
                exit = await ForwardedPeerExit(route, setup.Token);
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsGnutellaPushTransportError(error))
            {
                throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("The protected IPv4 output for Gnutella Push is missing.", "01512cb5b828"), error);
            }
            token.ThrowIfCancellationRequested();
            var endpoint = new IPEndPoint(exit, options.Port);
            using var listener = options.UseSocksBind ? null : OpenForwardedListener(route, options.Port);
            if (listener is not null)
            {
                try { await ConfirmForwardedPeerIngress(listener, endpoint, options.ObserverRoute!, setup.Token, requireManagedVpn: true); }
                catch (Exception error) when (!token.IsCancellationRequested && IsGnutellaPushTransportError(error))
                {
                    throw new GnutellaDownload.PeerTransferException(
                        "The VPN TCP port for Gnutella Push could not be confirmed from the second route.", error);
                }
                Record("ingress-confirmed", endpoint, "VPN back channel confirmed");
            }
            setup.CancelAfter(Timeout.InfiniteTimeSpan);

            bool? alternatePath = null;
            while (true)
            {
                var callback = await GetGnutellaCallback(route, ReserveReceiver, peers, mojito, source, Record, routeName, recordMojito, token);
                await using var stream = callback.Incoming.Stream;
                using var client = GnutellaDownload.UseCallback(stream);
                var giv = callback.Incoming.Greeting;
                var request = callback.File with
                {
                    Index = giv.Index == 0 ? callback.File.Index : giv.Index,
                    Name = giv.LegacyName ?? callback.File.Name,
                    TigerRoot = source.TigerRoot ?? callback.File.TigerRoot
                };
                bool preferIndexed = alternatePath ?? (giv.LegacyName is not null);
                if (preferIndexed && request.Index.GetValueOrDefault() == 0)
                    throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("The new Gnutella return channel does not report a legacy file index.", "0555f71a9341"));
                try
                {
                    await GnutellaDownload.Save(client, request, staging, progress, transfer.Pacer, token, payload,
                        preferIndexed, allowAlternatePath: alternatePath is null, reportThex: recordThex, thexCache: thexCache,
                        skipVerifiedPrefix: skipVerifiedPrefix, donor: donor);
                    return;
                }
                catch (GnutellaDownload.CallbackPathRetry retry) when (alternatePath is null)
                {
                    alternatePath = retry.PreferIndexed;
                    Record("callback-retry", null, "New GIV required for the alternative path.");
                }
            }

            async Task<GnutellaCallbackReceiver> ReserveReceiver(CancellationToken cancellation)
            {
                if (listener is not null) return new(endpoint, listener);
                if (!route.SupportsManagedPeerBind)
                    throw new GnutellaPushUnavailable(I18n.Diagnostic("The app VPN is no longer ready for the Gnutella return channel.", "8c3bdd78e77a"));
                var binding = await route.BindTorrentPeer(exit, cancellation);
                if (binding is null)
                {
                    lock (gate)
                    {
                        token.ThrowIfCancellationRequested();
                        gnutellaBindRejectedRoute = transfer.ProfileId;
                    }
                    throw new GnutellaPushUnavailable(I18n.Diagnostic("The app VPN endpoint does not offer a SOCKS5 BIND for Gnutella Push.", "7354149c4f4f"));
                }
                if (Gnutella.PublicPeer(binding.PublicEndPoint.Address, binding.PublicEndPoint.Port))
                {
                    Record("bind-ready", binding.PublicEndPoint, "SOCKS5 BIND reserved for public VPN IP");
                    return new(binding);
                }
                await binding.DisposeAsync();
                throw new GnutellaPushUnavailable(I18n.Diagnostic("SOCKS5-BIND does not report an allowed Gnutella reception sport.", "200b27d8ba59"));
            }
        }
        catch (GnutellaPushUnavailable error) { throw new GnutellaDownload.PeerTransferException(error.Message, error); }
        finally { if (sharedPort) gnutellaPushSlot.Release(); }

        void Record(string stage, IPEndPoint? endpoint, string status)
        {
            events(new(stage, endpoint?.ToString(), status, DateTimeOffset.UtcNow));
        }
    }

    private static Socket OpenForwardedListener(Transport route, int port)
    {
        try { return route.OpenWindowsVpnPeerListener(port); }
        catch (Exception error) when (error is IOException or SocketException)
        { throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("The Gnutella return channel cannot be opened on the VPN adapter.", "89042e7c4be1"), error); }
    }

    private delegate Task<GnutellaCallbackReceiver> ReserveGnutellaCallback(CancellationToken token);
    private sealed class GnutellaPushUnavailable(string message) : IOException(message);
    private sealed record GnutellaCallback(Stream Stream, Gnutella.GivReply Greeting);

    private sealed class GnutellaCallbackReceiver : IAsyncDisposable
    {
        private readonly Socket? listener;
        private Transport.TorrentBinding? binding;
        internal IPEndPoint Endpoint { get; }

        internal GnutellaCallbackReceiver(IPEndPoint endpoint, Socket listener)
        {
            Endpoint = endpoint;
            this.listener = listener;
        }

        internal GnutellaCallbackReceiver(Transport.TorrentBinding binding)
        {
            Endpoint = binding.PublicEndPoint;
            this.binding = binding;
        }

        internal async Task<GnutellaCallback> Accept(string clientId, uint index, Action<string, IPEndPoint?, string> record, CancellationToken token)
        {
            if (listener is not null) return await AcceptGnutellaCallback(listener, clientId, index, record, token);
            var reserved = binding ?? throw new IOException(I18n.Diagnostic("The one-time app VPN return channel is over.", "1f31fc2356f2"));
            var peer = await reserved.AcceptPeer(token);
            if (!Gnutella.PublicPeer(peer.Address, peer.Port) ||
                await Gnutella.ReadGiv(reserved.Stream, clientId, index, token) is not { } greeting)
                throw new IOException(I18n.Diagnostic("The app VPN back channel reports an inappropriate GIV.", "dd80b8d0d941"));
            binding = null; // Ownership transfers to the file download.
            record("giv-confirmed", peer, "GIV confirmed with matching client ID and valid file index");
            return new(reserved.Stream, greeting);
        }

        public ValueTask DisposeAsync() => binding?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private static async Task<(GnutellaCallback Incoming, Gnutella.FileLink File)> GetGnutellaCallback(Transport route, ReserveGnutellaCallback reserve,
        IPEndPoint[] peers, IPEndPoint[] mojito, Gnutella.FileLink source, Action<string, IPEndPoint?, string> record,
        string routeName, Action<GnutellaMojitoReceipt> recordMojito, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        HashSet<IPEndPoint> proxyAttempts = [];
        var proxySource = source;
        if (source is { PushId: string knownClient, Index: uint knownIndex, PushProxies: { Length: > 0 } knownProxies })
        {
            foreach (var proxy in knownProxies.Take(2))
            {
                if (!proxyAttempts.Add(proxy)) continue;
                record("known-proxy", proxy, "Push proxy from a current Gnutella hit");
                if (await TryGnutellaPushProxy(route, reserve, proxy, knownClient, knownIndex, record, deadline.Token) is { } callback)
                    return (callback, source);
            }
        }
        foreach (var ultrapeer in peers)
        {
            if (deadline.IsCancellationRequested) break;
            try
            {
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                connection.CancelAfter(TimeSpan.FromSeconds(10));
                await using var wire = await route.OpenPeer(ultrapeer, connection.Token);
                var hits = await Gnutella.SearchByHash(wire, source, deadline.Token, exactPushSource: true);
                if (hits.FirstOrDefault() is not { PushId: { } client, Index: uint index } fresh)
                {
                    record("source-unavailable", ultrapeer, "File and client ID not confirmed again");
                    continue;
                }

                if (await TryGnutellaNetworkPush(wire, reserve, fresh, ultrapeer, record, deadline.Token) is { } inbound)
                    return (inbound, fresh);

                proxySource = fresh;
                foreach (var proxy in fresh.PushProxies ?? [])
                {
                    if (proxyAttempts.Count >= 4 || !proxyAttempts.Add(proxy)) continue;
                    if (await TryGnutellaPushProxy(route, reserve, proxy, client, index, record, deadline.Token) is { } proxied)
                        return (proxied, fresh);
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsGnutellaPushTransportError(error))
            { record("ultrapeer-error", ultrapeer, Outcome(error)); }
        }
        token.ThrowIfCancellationRequested();
        if (mojito.Length > 0 && source.PushId is { } pushId)
        {
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
            lookup.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                byte[] key = Mojito.LookupKey(Mojito.PushProxies, pushId);
                var result = await Mojito.Find(key, Mojito.PushProxies,
                    mojito, route.OpenProtectedPeerDatagrams, lookup.Token);
                var proxies = MojitoProxies(result, pushId);
                recordMojito(MojitoReceipt("PROX/NOPE", key, routeName, proxies.Length, result));
                record("mojito-proxies", null, $"Mojito announces {proxies.Length} Push proxy to client ID.");
                foreach (var proxy in proxies.Where(proxy => !proxyAttempts.Contains(proxy.Endpoint)).Take(2))
                    if (await TryGnutellaPushProxy(route, reserve, proxy.Endpoint, pushId, proxySource.Index ?? 0,
                        record, lookup.Token) is { } proxied)
                        return (proxied, proxySource);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { record("mojito-timeout", null, "Time limit for Mojito-Push proxyes reached"); }
        }
        throw new GnutellaDownload.PeerTransferException(I18n.Diagnostic("No matching GIV return connection was received for the Gnutella hit.", "53fed6b63bb3"),
            code: "push-connection-missing");
    }

    private static async Task<GnutellaCallback?> TryGnutellaNetworkPush(Stream wire, ReserveGnutellaCallback reserve,
        Gnutella.FileLink file, IPEndPoint ultrapeer, Action<string, IPEndPoint?, string> record, CancellationToken token)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await using var reserved = await reserve(attempt.Token);
            await Gnutella.SendPush(wire, file.PushId!, file.Index!.Value, reserved.Endpoint, attempt.Token);
            record("push-sent", ultrapeer, "Push sent over the Ultrapeer");
            return await reserved.Accept(file.PushId!, file.Index.Value, record, attempt.Token);
        }
        catch (Exception error) when (!token.IsCancellationRequested && IsGnutellaPushTransportError(error))
        {
            record("push-no-callback", ultrapeer, "No confirmed GIV about Gnutella Push");
            return null;
        }
    }

    private static async Task<GnutellaCallback?> TryGnutellaPushProxy(Transport route, ReserveGnutellaCallback reserve, IPEndPoint proxy,
        string client, uint index, Action<string, IPEndPoint?, string> record, CancellationToken token)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await using var reserved = await reserve(attempt.Token);
            if (proxy.Equals(reserved.Endpoint)) return null;
            using var http = Transport.Http(connect: (context, ct) =>
            {
                if (context.DnsEndPoint.Host != proxy.Address.ToString() || context.DnsEndPoint.Port != proxy.Port)
                    throw new IOException(I18n.Diagnostic("The HTTP request does not belong to the reported push proxy.", "7db2d3b3df42"));
                return new(route.OpenPeer(proxy, ct));
            });
            var status = await Request(legacy: false);
            if (status is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
                status = await Request(legacy: true);
            if (!Gnutella.ProxyAccepted(status))
            {
                record("proxy-refused", proxy, $"Push proxy reports HTTP {(int)status}");
                return null;
            }
            record("proxy-accepted", proxy, $"Push proxy reports HTTP {(int)status}");
            return await reserved.Accept(client, index, record, attempt.Token);

            async Task<HttpStatusCode> Request(bool legacy)
            {
                using var request = Gnutella.PushProxyRequest(proxy, client, reserved.Endpoint, legacy, index);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                return response.StatusCode;
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && IsGnutellaPushTransportError(error))
        {
            record("proxy-no-callback", proxy, "No confirmed GIV over the push proxy");
            return null;
        }
    }

    private static async Task<GnutellaCallback> AcceptGnutellaCallback(Socket listener, string client, uint index,
        Action<string, IPEndPoint?, string> record, CancellationToken token)
    {
        for (int received = 0; received < 8; received++)
        {
            var socket = await listener.AcceptAsync(token);
            if (socket.RemoteEndPoint is not IPEndPoint peer || !IsPublicTrackerAddress(peer.Address))
            {
                socket.Dispose();
                continue;
            }
            var stream = new NetworkStream(socket, ownsSocket: true);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            bool matched = false;
            try
            {
                var reply = await Gnutella.ReadGiv(stream, client, index, deadline.Token);
                matched = reply is not null;
                if (reply is null) continue;
                record("giv-confirmed", peer, "GIV confirmed with matching client ID and valid file index");
                return new(stream, reply);
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsGnutellaPushTransportError(error)) { }
            finally { if (!matched) await stream.DisposeAsync(); }
        }
        throw new IOException(I18n.Diagnostic("Too many inappropriate Gnutella back connections.", "bd71da7de1af"));
    }

    private static bool IsGnutellaPushTransportError(Exception error) => error is not GnutellaPushUnavailable &&
        error is IOException or SocketException or HttpRequestException or InvalidDataException or OperationCanceledException;
}
