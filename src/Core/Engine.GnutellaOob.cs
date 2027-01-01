using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record GnutellaOobOptions(bool Enabled, int Port = 0, string? ObserverRoute = null);
public sealed record GnutellaOobStatus(string Code, string Status, int Offers = 0, int Hits = 0, DateTimeOffset? At = null)
{
    public bool ForwardingConfirmed { get; init; }
    public bool QuerySent { get; init; }
    public int DatagramsRead { get; init; }
    public int DatagramsIgnored { get; init; }
    public int AcknowledgedOffers { get; init; }
    public int AcknowledgementFailures { get; init; }
    public int ReceiveDrops { get; init; }
    public int WrongInterfaceDatagrams { get; init; }
    public int? UsableUdpResults { get; init; }
}

public sealed partial class Engine
{
    private readonly SemaphoreSlim gnutellaOobSlot = new(1, 1);
    private GnutellaOobStatus? lastGnutellaOob;
    private sealed record GnutellaOobReception(Gnutella.FileLink[] Hits, string? Error, int Read, int Ignored,
        int Offers, int Acknowledged, int AcknowledgementFailures, int Drops, int WrongInterface);

    public GnutellaSettings SetGnutellaOob(bool enabled, int? port = null, string? observerRoute = null)
    {
        lock (gate)
        {
            var current = GetGnutellaSettings();
            return SetGnutellaSettings(current.Enabled, current.Peers, oob: new(enabled,
                port ?? current.Oob?.Port ?? 0, observerRoute ?? current.Oob?.ObserverRoute));
        }
    }

    private void ValidateGnutellaOobSettings(GnutellaOobOptions options)
    {
        if (options.Port is < 0 or > ushort.MaxValue or 53 ||
            options.ObserverRoute is { Length: > 160 } || options.ObserverRoute?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("For Gnutella out-of-band, specify a valid UDP port and a second VPN route.", "02964ff1a361"));
        if (options.Enabled && (options.Port == 0 ||
            !state.Profiles.Exists(profile => profile.Id == options.ObserverRoute && IsGnutellaObserverProfile(profile))))
            throw new FormatException(I18n.Diagnostic("For Gnutella Out-of-Band, choose the existing VPN UDP port and a second managed VPN route.", "965ae883adab"));
    }

    private static GnutellaOobStatus DescribeGnutellaOob(Settings settings, bool routeReady) => settings.GnutellaOob switch
    {
        not { Enabled: true } => new("disabled", "Out-of-band hits deactivated"),
        _ when !settings.GnutellaEnabled => new("gnutella-disabled", "Out-of-band hits await Gnutella"),
        _ when !settings.GnutellaUseHostVpn => new("windows-vpn-required", "Out-of-Band needs a protected Windows VPN"),
        _ when !routeReady => new("waiting-route", "Out-of-Band waiting for the protected Windows VPN"),
        _ => new("pending", "The app checks the existing UDP forwarding in a Gnutella search")
    };

    private async Task<SearchResults> SearchGnutellaWithOob(Transport route, IPEndPoint[] peers, RouteServiceChoice choice,
        string query, CancellationToken token)
    {
        GnutellaOobOptions? settings;
        bool host;
        lock (gate) (settings, host) = (state.Settings.GnutellaOob, GnutellaUsesHostVpn);
        if (settings is not { Enabled: true }) return await SearchTcp(new("disabled", "Out-of-band hits deactivated"));
        if (!host) return await SearchTcp(new("windows-vpn-required", "Out-of-Band needs a protected Windows VPN"));
        if (!await gnutellaOobSlot.WaitAsync(0, token))
            return await SearchTcp(new("udp-busy", "UDP reception is part of a different search. TCP search active."));
        try
        {
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
            setup.CancelAfter(TimeSpan.FromSeconds(10));
            Socket? ingress = null;
            IPEndPoint endpoint;
            int interfaceIndex;
            try
            {
                (ingress, interfaceIndex) = route.OpenWindowsVpnPeerDatagramListener(settings.Port);
                endpoint = new(await ForwardedPeerExit(route, setup.Token), settings.Port);
                await ConfirmGnutellaOobRoute(ingress, interfaceIndex, endpoint,
                    settings.ObserverRoute ?? "", setup.Token);
            }
            catch (Exception error)
            {
                ingress?.Dispose();
                if (error is not (IOException or SocketException or HttpRequestException or OperationCanceledException))
                    throw;
                token.ThrowIfCancellationRequested();
                var evidence = new GnutellaOobStatus("udp-unavailable",
                    $"UDP forwarding not confirmed. TCP search active. {Outcome(error)}", At: DateTimeOffset.UtcNow);
                Record(evidence);
                return await SearchTcp(evidence);
            }
            using (ingress)
            using (var receive = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                receive.CancelAfter(TimeSpan.FromSeconds(32));
                var oob = new Gnutella.OobQuery(endpoint);
                var timedHits = ReadGnutellaOobHits(ingress, interfaceIndex, oob, receive.Token);
                GnutellaPeerSearch[] results;
                try { results = await SearchGnutellaPeers(route, peers, (stream, ct) => Gnutella.Search(stream, query, ct, oob), token); }
                catch
                {
                    await receive.CancelAsync();
                    await timedHits;
                    throw;
                }
                receive.CancelAfter(TimeSpan.FromSeconds(1));
                var received = await timedHits;
                token.ThrowIfCancellationRequested();
                var status = new GnutellaOobStatus(
                    received.Error is not null ? "receive-error" : !oob.QuerySent ? "query-not-sent" : received.Hits.Length == 0 ? "no-udp-hits" : "received",
                    received.Error is not null ? $"UDP reception is terminated. {received.Error}" : !oob.QuerySent
                        ? "UDP forwarding confirmed. The Ultrapeers did not accept a search."
                        : $"{received.Hits.Length} confirmed UDP sources · {received.Acknowledged}/{received.Offers} Offers answered · {received.Ignored} UDP packets discarded.",
                    received.Offers, received.Hits.Length, DateTimeOffset.UtcNow)
                {
                    ForwardingConfirmed = true, QuerySent = oob.QuerySent, DatagramsRead = received.Read,
                    DatagramsIgnored = received.Ignored, AcknowledgedOffers = received.Acknowledged,
                    AcknowledgementFailures = received.AcknowledgementFailures, ReceiveDrops = received.Drops, WrongInterfaceDatagrams = received.WrongInterface
                };
                var result = AssembleGnutellaSearch(route, choice, results, received.Hits, token, status);
                Record(result.Connection?.GnutellaOob ?? status);
                return result;
            }
        }
        finally { gnutellaOobSlot.Release(); }

        async Task<SearchResults> SearchTcp(GnutellaOobStatus evidence)
        {
            var results = await SearchGnutellaPeers(route, peers, (stream, ct) => Gnutella.Search(stream, query, ct), token);
            return AssembleGnutellaSearch(route, choice, results, [], token, evidence);
        }

        void Record(GnutellaOobStatus status)
        {
            lock (gate)
                if (!token.IsCancellationRequested) lastGnutellaOob = status;
        }
    }

    private async Task ConfirmGnutellaOobRoute(Socket socket, int interfaceIndex, IPEndPoint endpoint,
        string observer, CancellationToken token)
    {
        var (key, lease) = BorrowGnutellaObserver(observer);
        try
        {
            var route = await lease.Transport.WaitAsync(token);
            if (!route.LauncherTransportAvailable || !route.SupportsProtectedPeerUdp)
                throw new IOException(I18n.Diagnostic("The second VPN route does not provide a protected UDP.", "4b1ab3d88050"));
            var exit = await ForwardedPeerExit(route, token);
            if (exit.Equals(endpoint.Address))
                throw new IOException(I18n.Diagnostic("The UDP counter-sample requires a different public IPv4 address.", "f470711dc8dd"));
            using var outbound = await route.OpenProtectedPeerDatagrams(endpoint, token);
            byte[] challenge = RandomNumberGenerator.GetBytes(32);
            await outbound.SendPacket(challenge, token);
            var packet = new byte[Gnutella.OobDatagramSize];
            for (int attempt = 0; attempt < 16; attempt++)
            {
                var inbound = await ReadGnutellaDatagram(socket, packet, token);
                if (!OnGnutellaVpn(inbound, interfaceIndex) || inbound.RemoteEndPoint is not IPEndPoint peer ||
                    !peer.Address.Equals(exit) || !CryptographicOperations.FixedTimeEquals(challenge, packet.AsSpan(0, inbound.ReceivedBytes)))
                    continue;
                await socket.SendToAsync(challenge.AsMemory(), SocketFlags.None, peer, token);
                byte[] echo = await outbound.ReceivePacket(token);
                if (CryptographicOperations.FixedTimeEquals(challenge, echo)) return;
                break;
            }
            throw new IOException(I18n.Diagnostic("The UDP port forwarding could not be confirmed in either direction.", "99dcf6e19ad1"));
        }
        finally { Return(key, lease); }
    }

    private static async Task<GnutellaOobReception> ReadGnutellaOobHits(Socket socket, int interfaceIndex,
        Gnutella.OobQuery query, CancellationToken token)
    {
        var hits = new Dictionary<string, Gnutella.FileLink>(StringComparer.Ordinal);
        var packet = new byte[Gnutella.OobDatagramSize];
        string? error = null;
        int read = 0, ignored = 0, offers = 0, acknowledged = 0, acknowledgementFailures = 0, drops = 0, wrongInterface = 0;
        try
        {
            for (int count = 0; count < 256; count++)
            {
                SocketReceiveMessageFromResult received;
                try { received = await ReadGnutellaDatagram(socket, packet, token); }
                catch (SocketException dropped) when (dropped.SocketErrorCode is SocketError.MessageSize or SocketError.ConnectionReset)
                {
                    drops++;
                    continue;
                }
                read++;
                if (!OnGnutellaVpn(received, interfaceIndex) || received.RemoteEndPoint is not IPEndPoint from)
                {
                    if (received.PacketInformation.Interface != interfaceIndex) wrongInterface++;
                    ignored++;
                    continue;
                }
                var data = packet.AsMemory(0, received.ReceivedBytes);
                if (query.AcceptOffer(from, data.Span) is { } reply)
                {
                    offers++;
                    try
                    {
                        int sent = await socket.SendToAsync(reply.AsMemory(), SocketFlags.None, from, token);
                        if (sent == reply.Length) { acknowledged++; continue; }
                    }
                    catch (SocketException failure) when (failure.SocketErrorCode is SocketError.HostUnreachable or
                        SocketError.NetworkUnreachable or SocketError.ConnectionReset or SocketError.MessageSize) { }
                    acknowledgementFailures++;
                    query.ForgetUnacknowledgedOffer(from);
                    continue;
                }
                var accepted = query.AcceptHits(from, data.Span);
                if (accepted.Length == 0) ignored++;
                foreach (var hit in accepted) hits.TryAdd(hit.Key + "|" + hit.Identity, hit);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException failure) { error = Outcome(failure); }
        return new([.. hits.Values], error, read, ignored, offers, acknowledged, acknowledgementFailures, drops, wrongInterface);
    }

    private static ValueTask<SocketReceiveMessageFromResult> ReadGnutellaDatagram(Socket socket, byte[] packet,
        CancellationToken token) => socket.ReceiveMessageFromAsync(packet.AsMemory(), SocketFlags.None,
            new IPEndPoint(IPAddress.Any, 0), token);

    private static bool OnGnutellaVpn(SocketReceiveMessageFromResult received, int interfaceIndex) =>
        received.PacketInformation.Interface == interfaceIndex &&
        (received.SocketFlags & (SocketFlags.Truncated | SocketFlags.ControlDataTruncated)) == 0;
}
