using System.Net;

namespace MultiTunnelDL.Core;

public sealed record GnutellaMojitoOptions(bool Enabled, string[] Nodes, bool LookupForDownloads = false);
public sealed record GnutellaMojitoAttempt(string Endpoint, string Route, string Status, double Milliseconds,
    string? Response, string? NodeId, string? Vendor, string? ObservedUdpEndpoint, int ReferredNodes = 0, int ValueRecords = 0,
    string? Code = null, int IgnoredPackets = 0);
public sealed record GnutellaMojitoSource(string Kind, string? ClientId, string? Endpoint, long? Bytes, bool? Firewalled,
    string? NodeId = null, long? AvailableBytes = null, string? DownloadLink = null, bool? NodeConfirmed = null);
public sealed record GnutellaMojitoLookup(string Kind, string Key, string Route, GnutellaMojitoSource[] Sources,
    GnutellaMojitoAttempt[] Requests, string? Input = null);
public sealed record GnutellaMojitoReceipt(string Kind, string Key, string Route, int Sources, GnutellaMojitoAttempt[] Requests,
    DateTimeOffset CheckedAt)
{
    public string? RunId { get; init; }
}

public sealed partial class Engine
{
    public GnutellaSettings SetGnutellaMojito(bool? enabled = null, string[]? nodes = null, bool? lookupForDownloads = null)
    {
        lock (gate)
        {
            var current = GetGnutellaSettings();
            var previous = current.Mojito;
            return SetGnutellaSettings(current.Enabled, current.Peers, mojito: new(enabled ?? previous?.Enabled ?? false,
                nodes ?? previous?.Nodes ?? [], lookupForDownloads ?? previous?.LookupForDownloads ?? false));
        }
    }

    private static GnutellaMojitoOptions NormalizeMojitoOptions(GnutellaMojitoOptions options, GnutellaMojitoOptions? previous)
    {
        if (options.Nodes is null || options.Nodes.Length > 4 ||
            options.Nodes.Any(node => string.IsNullOrWhiteSpace(node) || node.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Specify up to four Mojito startup nodes as a public IPv4 address with UDP port.", "34cdc08cce54"));
        var nodes = MojitoEndpoints(options.Nodes);
        if (options.Enabled && nodes.Length == 0)
            throw new FormatException(I18n.Diagnostic("Enter at least one known starting node for Mojito.", "df3a004ebf37"));
        var normalized = nodes.Select(node => node.ToString()).ToArray();
        return previous is not null && previous.Enabled == options.Enabled &&
            previous.LookupForDownloads == options.LookupForDownloads && (previous.Nodes ?? []).SequenceEqual(normalized, StringComparer.Ordinal)
            ? previous : options with { Nodes = normalized };
    }

    private static IPEndPoint[] MojitoEndpoints(string[]? values)
    {
        var nodes = Ed2kDiscovery.Endpoints(string.Join('\n', values ?? []), "Mojito-Startknoten");
        if (nodes.Length > 4 || nodes.Any(node => !Mojito.IsPublicEndpoint(node)))
            throw new FormatException(I18n.Diagnostic("Specify up to four public IPv4 boot nodes with Mojito UDP port.", "e0e019195607"));
        return nodes;
    }

    public Task<GnutellaMojitoAttempt[]> CheckGnutellaMojito(CancellationToken token)
    {
        _ = ConfiguredMojitoNodes();
        return UseGnutellaRoute(async (route, _, choice, ct) =>
        {
            RequireMojitoUdp(route);
            var responses = await Mojito.Check(ConfiguredMojitoNodes(), route.OpenProtectedPeerDatagrams, ct);
            return responses.Select(response => MojitoAttempt(response, choice.Name)).ToArray();
        }, token, requireUltrapeers: false);
    }

    public Task<GnutellaMojitoLookup> LookupGnutellaMojito(string kind, string identity, CancellationToken token, string? fileName = null)
    {
        uint type = kind switch
        {
            "file" => Mojito.AlternateLocation,
            "push" => Mojito.PushProxies,
            "node" => 0u,
            _ => throw new FormatException(I18n.Diagnostic("Select Mojito file (SHA-1), push (Gnutella client ID) or node (node ID).", "df23c680640b"))
        };
        string lookup = identity.Trim();
        fileName = string.IsNullOrWhiteSpace(fileName) ? null : fileName.Trim();
        if (fileName is not null && (type != Mojito.AlternateLocation || !Gnutella.ValidName(fileName)))
            throw new FormatException(I18n.Diagnostic("When searching for a Mojito file, specify a valid filename without a directory path.", "b7f040d59ee1"));
        byte[] key = type == 0 ? ParseMojitoNodeId(lookup) : Mojito.LookupKey(type, lookup);
        _ = ConfiguredMojitoNodes();
        return UseGnutellaRoute(async (route, _, choice, ct) =>
        {
            RequireMojitoUdp(route);
            var nodes = ConfiguredMojitoNodes();
            if (type == 0)
            {
                var lookupNodes = await Mojito.FindNodes(key, nodes, route.OpenProtectedPeerDatagrams, ct);
                var replies = lookupNodes.Requests.Select(request => request.Reply).OfType<Mojito.Reply>().ToArray();
                var respondents = replies.Select(reply => reply.Sender).ToArray();
                var confirmed = respondents.Select(ContactKey).ToHashSet();
                var closest = Mojito.ClosestContacts(respondents.Concat(replies.SelectMany(reply => reply.Neighbors)), key);
                var neighbors = closest.Select(contact =>
                    new GnutellaMojitoSource("NODE", null, contact.Endpoint.ToString(), null, null, Convert.ToHexString(contact.Id),
                        NodeConfirmed: confirmed.Contains(ContactKey(contact))));
                return new GnutellaMojitoLookup(kind, Convert.ToHexString(key), choice.Name, neighbors.ToArray(),
                    lookupNodes.Requests.Select(result => MojitoAttempt(result, choice.Name)).ToArray(), lookup);

                static (IPEndPoint Endpoint, string Id) ContactKey(Mojito.Contact contact) =>
                    (contact.Endpoint, Convert.ToHexString(contact.Id));
            }
            var result = await Mojito.Find(key, type, nodes, route.OpenProtectedPeerDatagrams, ct);
            bool canPreparePush;
            lock (gate) canPreparePush = GnutellaPushUsable(GnutellaRouteId) && GnutellaPushDiscoveryConfigured(route) &&
                gnutellaBindRejectedRoute != GnutellaRouteId &&
                (state.Settings.GnutellaPush?.UseSocksBind != true || route.SupportsManagedPeerBind);
            string? sha1 = type == Mojito.AlternateLocation ? Gnutella.EncodeSha1(key) : null;
            var sources = type == Mojito.AlternateLocation
                ? result.Values.Select(Mojito.ReadFileLocation).OfType<Mojito.FileLocation>()
                    .Select(file => DescribeMojitoFile(file, fileName, sha1!, canPreparePush))
                : MojitoProxies(result, lookup).Select(proxy =>
                    new GnutellaMojitoSource(proxy.Kind, lookup.ToUpperInvariant(), proxy.Endpoint.ToString(), null, null));
            return new GnutellaMojitoLookup(kind, Convert.ToHexString(key), choice.Name, sources.Distinct().ToArray(),
                result.Requests.Select(response => MojitoAttempt(response, choice.Name)).ToArray(), lookup);
        }, token, requireUltrapeers: false);
    }

    private static GnutellaMojitoSource DescribeMojitoFile(Mojito.FileLocation file, string? name, string sha1, bool canPreparePush)
    {
        string? link = null;
        if (name is not null && file.Size is long bytes && (file.AvailableBytes is null || file.AvailableBytes == bytes) &&
            (!file.Firewalled || canPreparePush))
            link = new Gnutella.FileLink(file.Endpoint, name, bytes, sha1, Index: file.Firewalled ? 0u : null,
                PushId: file.Firewalled ? file.ClientId : null).Link;
        return new("ALOC", file.ClientId, file.Endpoint?.ToString(), file.Size, file.Firewalled,
            AvailableBytes: file.AvailableBytes, DownloadLink: link);
    }

    private static byte[] ParseMojitoNodeId(string value) => value.Length == 40 && value.All(Uri.IsHexDigit)
        ? Convert.FromHexString(value)
        : throw new FormatException(I18n.Diagnostic("Enter exactly 40 hex characters for the Mojito node ID.", "2a85a3f31868"));

    private IPEndPoint[] ConfiguredMojitoNodes()
    {
        lock (gate)
        {
            if (state.Settings.GnutellaMojito is not { Enabled: true, Nodes.Length: > 0 } options)
                throw new IOException(I18n.Diagnostic("Mojito under Settings › Activate Gnutella and save a starting node.", "4478573bde1f"));
            return MojitoEndpoints(options.Nodes);
        }
    }

    private IPEndPoint[] MojitoDownloadNodes(Transport transport, string routeId)
    {
        lock (gate)
            return state.Settings.GnutellaMojito is { Enabled: true, LookupForDownloads: true } options &&
                transport.LauncherTransportAvailable && transport.SupportsProtectedPeerUdp &&
                GnutellaVpnCandidate()?.Id == routeId ? MojitoEndpoints(options.Nodes) : [];
    }

    private static void RequireMojitoUdp(Transport route)
    {
        if (!route.LauncherTransportAvailable || !route.SupportsProtectedPeerUdp)
            throw new IOException(I18n.Diagnostic("Mojito needs protected UDP via the selected VPN route.", "d98ad934f668"));
    }

    private static GnutellaMojitoAttempt MojitoAttempt(Mojito.ExchangeResult result, string route)
    {
        var reply = result.Reply;
        return new(result.Endpoint.ToString(), route, result.Status, result.Milliseconds, reply?.Type.ToString(),
            reply is null ? null : Convert.ToHexString(reply.Sender.Id), reply?.Sender.Vendor, reply?.Observed?.ToString(),
            reply?.Neighbors.Length ?? 0, reply?.Values.Length ?? 0, result.Code, result.IgnoredPackets);
    }

    private static async Task<Gnutella.FileLink[]> FindMojitoFileSources(Transport route, IPEndPoint[] nodes,
        Gnutella.FileLink file, bool includePush, string routeName, Action<GnutellaMojitoReceipt> record, CancellationToken token)
    {
        var key = Convert.FromHexString(file.Digest);
        var results = await Mojito.Find(key, Mojito.AlternateLocation, nodes, route.OpenProtectedPeerDatagrams, token);
        var sources = results.Values.Select(Mojito.ReadFileLocation).OfType<Mojito.FileLocation>()
            .Where(location => (location.Size is null || location.Size == file.Size) &&
                (location.AvailableBytes is null || location.AvailableBytes == file.Size) && (includePush || !location.Firewalled))
            .Select(location => file with { Peer = location.Endpoint, Index = location.Firewalled ? 0u : null,
                PushId = location.Firewalled ? location.ClientId : null, PushProxies = null })
            .OrderBy(source => source.PushId is not null).DistinctBy(source => source.Identity).Take(4).ToArray();
        record(MojitoReceipt("ALOC", key, routeName, sources.Length, results));
        return sources;
    }

    private static GnutellaMojitoReceipt MojitoReceipt(string kind, byte[] key, string route, int sources, Mojito.LookupResult result) =>
        new(kind, Convert.ToHexString(key), route, sources, result.Requests.Select(attempt => MojitoAttempt(attempt, route)).ToArray(),
            DateTimeOffset.UtcNow);

    private static (IPEndPoint Endpoint, string Kind)[] MojitoProxies(Mojito.LookupResult result, string clientId)
    {
        byte[] client = Convert.FromHexString(clientId);
        return result.Values.OrderBy(value => value.Type != Mojito.PushProxies)
            .SelectMany(value => Mojito.ReadProxyLocations(value, client)
                .Select(endpoint => (Endpoint: endpoint, Kind: value.Type == Mojito.PushProxies ? "PROX" : "NOPE")))
            .DistinctBy(proxy => proxy.Endpoint).Take(4).ToArray();
    }
}
