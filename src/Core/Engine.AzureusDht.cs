using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private const int AzureusDhtHistoryLimit = 64;
    private bool azureusDhtHistoryWriteFailed;

    public AzureusDhtHistory AzureusDhtReceipts(int offset = 0, int limit = 25) => AzureusDhtReceipts(new(offset, limit));

    public AzureusDhtHistory AzureusDhtReceipts(AzureusDhtHistoryQuery query)
    {
        lock (gate) return ReadAzureusDhtHistory(state.AzureusDhtHistory, query, azureusDhtHistoryWriteFailed);
    }

    internal static AzureusDhtHistory SavedAzureusDhtReceipts(int offset = 0, int limit = 25) => SavedAzureusDhtReceipts(new(offset, limit));

    internal static AzureusDhtHistory SavedAzureusDhtReceipts(AzureusDhtHistoryQuery query) =>
        ReadAzureusDhtHistory(Storage.Read().AzureusDhtHistory, query, false);

    public AzureusDhtReceipt AzureusDhtReceipt(string id)
    {
        lock (gate) return FindAzureusDhtReceipt(state.AzureusDhtHistory, id);
    }

    internal static AzureusDhtReceipt SavedAzureusDhtReceipt(string id) => FindAzureusDhtReceipt(Storage.Read().AzureusDhtHistory, id);

    internal static AzureusDhtReceipt FindAzureusDhtReceipt(IEnumerable<AzureusDhtReceipt> receipts, string id) =>
        CopyAzureusDhtReceipt(GetAzureusDhtReceipt(receipts, id));

    private static AzureusDhtReceipt GetAzureusDhtReceipt(IEnumerable<AzureusDhtReceipt> receipts, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed)) throw new FormatException(I18n.Diagnostic("Indicate a query identifier from the DHT history.", "236ff3ae7459"));
        string normalized = parsed.ToString("N");
        return receipts.FirstOrDefault(item => item.Id == normalized)
            ?? throw new FileNotFoundException(I18n.Diagnostic("This query is missing in the DHT history.", "5b40a186de36"));
    }

    private static AzureusDhtReceipt CopyAzureusDhtReceipt(AzureusDhtReceipt receipt) =>
        receipt with
        {
            Exchanges = [.. receipt.Exchanges], SuggestionRevisions = [.. receipt.SuggestionRevisions], OpenedPath = [.. receipt.OpenedPath],
            StoredSuggestions = null
        };

    public BiglyBtStoredSuggestionPage BiglyBtStoredSuggestions(BiglyBtStoredSuggestionQuery request)
    {
        lock (gate) return ReadBiglyBtStoredSuggestions(state.AzureusDhtHistory, request);
    }

    internal static BiglyBtStoredSuggestionPage SavedBiglyBtStoredSuggestions(BiglyBtStoredSuggestionQuery request) =>
        ReadBiglyBtStoredSuggestions(Storage.Read().AzureusDhtHistory, request);

    internal static BiglyBtStoredSuggestionPage ReadBiglyBtStoredSuggestions(IEnumerable<AzureusDhtReceipt> history,
        BiglyBtStoredSuggestionQuery request)
    {
        if (request.Offset < 0 || request.Limit is < 1 or > 50)
            throw new FormatException(I18n.Diagnostic("Specify a non-negative start index and a page size up to 50.", "d0682232f6cf"));
        var network = request.SwarmNetwork?.Trim().ToLowerInvariant() switch
        {
            null => null, "public" => "Public", "i2p" => "I2P",
            _ => throw new FormatException(I18n.Diagnostic("Select Public or I2P as a swarm net.", "e8433badf882"))
        };
        var receipt = GetAzureusDhtReceipt(history, request.Id ?? throw new FormatException(I18n.Diagnostic("Enter the DHT query identifier.", "feb48d170597")));
        if (receipt.Kind != "related") throw new FileNotFoundException(I18n.Diagnostic("This DHT document does not contain a swarm query.", "7820de8391d6"));
        if (receipt.StoredSuggestions is not { } stored) return new(receipt.Id, false, request.Offset, 0, null, []);
        var matches = stored.Where(item => network is null || item.Networks.Contains(network, StringComparer.Ordinal)).ToArray();
        var revisions = receipt.SuggestionRevisions.ToHashSet(StringComparer.Ordinal);
        var page = matches.Skip(request.Offset).Take(request.Limit).Select(item =>
        {
            var choices = item.Hash is not null ? item.Networks.Where(value => value is "Public" or "I2P")
                .Where(value => network is null || value == network)
                .Select(value => new BiglyBtSwarmSelection(item.Hash, value, item.Title, [.. item.Tags], SourceReceiptId: receipt.Id))
                .Select(choice => choice with { ExpectedRevision = BiglyBtSwarm.Preview(choice).Revision })
                .Where(choice => revisions.Contains(choice.ExpectedRevision!)).ToArray() : [];
            return new BiglyBtStoredSuggestion(BiglyBtSwarm.CopySuggestion(item), choices);
        }).ToArray();
        return new(receipt.Id, true, request.Offset, matches.Length,
            request.Offset < matches.Length - page.Length ? request.Offset + page.Length : null, page);
    }

    internal static AzureusDhtHistory ReadAzureusDhtHistory(IReadOnlyList<AzureusDhtReceipt> receipts, int offset, int limit, bool failed) =>
        ReadAzureusDhtHistory(receipts, new(offset, limit), failed);

    internal static AzureusDhtHistory ReadAzureusDhtHistory(IReadOnlyList<AzureusDhtReceipt> receipts, AzureusDhtHistoryQuery query, bool failed)
    {
        if (query.Offset < 0 || query.Limit is < 1 or > AzureusDhtHistoryLimit)
            throw new FormatException($"{I18n.Diagnostic("Select a non-negative starting index and a limit of 1 to", "24ab535ab7dd")} {AzureusDhtHistoryLimit}.");
        var network = query.Network is { } name ? AzureusDht.NetworkName(AzureusDht.Network(name)) : null;
        string? kind = query.Kind?.Trim().ToLowerInvariant(), outcome = query.Outcome?.Trim().ToLowerInvariant();
        if (kind is not (null or "check" or "lookup" or "related") ||
            outcome is { } code && (code.Length is < 1 or > 40 || code.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')))
            throw new FormatException(I18n.Diagnostic("The filter for DHT operation or result is invalid.", "a4153491bcb7"));
        if (query.ExpectedRevision is { } expected && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("The version of the DHT history requires 64 hex characters.", "c8cc436cea84"));
        var selected = receipts.Where(item => (network is null || network.Equals(item.Network, StringComparison.OrdinalIgnoreCase)) &&
            (kind is null || kind == item.Kind) && (outcome is null || outcome == item.Outcome))
            .OrderByDescending(item => item.FinishedAt).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
        string material = string.Join("\n", new[] { network ?? "", kind ?? "", outcome ?? "" }.Concat(selected.Select(item => item.Id)));
        string revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        if (query.ExpectedRevision is { } claimed && !claimed.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new AzureusDhtHistoryChangedException(revision);
        var page = selected.Skip(query.Offset).Take(query.Limit).Select(CopyAzureusDhtReceipt).ToArray();
        return new(page, query.Offset, query.Limit, selected.Length, failed)
        { Revision = revision, NextOffset = query.Offset < selected.Length - page.Length ? query.Offset + page.Length : null };
    }
    public RouteServiceChoice[] AzureusDhtRoutes()
    {
        lock (gate) return AzureusDhtProfiles().Select(profile => new RouteServiceChoice(profile.Id, profile.Name)).ToArray();
    }

    public Task<AzureusDhtResult> QueryAzureusDht(string network, string routeId, string node, string? infoHash, CancellationToken token) =>
        RunAzureusDht(network, routeId, node, infoHash is null ? null : AzureusDht.Key(infoHash), related: false, token);

    public Task<AzureusDhtResult> SuggestBiglyBtSwarms(string network, string routeId, string node, string infoHash, CancellationToken token) =>
        RunAzureusDht(network, routeId, node, BiglyBtSwarm.AssociationKey(infoHash), related: true, token);

    public static BiglyBtSwarmPreview PreviewBiglyBtSwarm(BiglyBtSwarmSelection selection) =>
        selection.SourceReceiptId is { } id ? ReviewBiglyBtSwarm(selection, SavedAzureusDhtReceipt(id)) : BiglyBtSwarm.Preview(selection);

    public BiglyBtSwarmPreview ReviewBiglyBtSwarm(BiglyBtSwarmSelection selection) =>
        selection.SourceReceiptId is { } id ? ReviewBiglyBtSwarm(selection, AzureusDhtReceipt(id)) : BiglyBtSwarm.Preview(selection);

    internal static BiglyBtSwarmPreview ReviewBiglyBtSwarm(BiglyBtSwarmSelection selection, AzureusDhtReceipt provenance)
    {
        var preview = BiglyBtSwarm.Preview(selection);
        if (provenance.Kind != "related" || !provenance.SuggestionRevisions.Contains(preview.Revision, StringComparer.Ordinal))
            throw new BiglyBtSwarmSourceException();
        return preview with
        {
            SourceReceiptId = provenance.Id,
            DhtEvidence = new(provenance.Network, provenance.RouteId, provenance.Route, provenance.FinishedAt)
        };
    }

    public BiglyBtSwarmBatchPreview ReviewBiglyBtSwarmBatch(BiglyBtSwarmBatchInput input)
    {
        lock (gate) return DescribeBiglyBtSwarmBatch(input, state.AzureusDhtHistory);
    }

    internal static BiglyBtSwarmBatchPreview PreviewSavedBiglyBtSwarmBatch(BiglyBtSwarmBatchInput input) =>
        DescribeBiglyBtSwarmBatch(input, input.Selections?.Any(selection => selection?.SourceReceiptId is not null) == true
            ? Storage.Read().AzureusDhtHistory : []);

    internal static BiglyBtSwarmBatchPreview DescribeBiglyBtSwarmBatch(BiglyBtSwarmBatchInput input, IReadOnlyList<AzureusDhtReceipt> history)
    {
        if (input.Selections is not { Length: >= 1 and <= 50 } selections || selections.Any(selection => selection is null))
            throw new FormatException(I18n.Diagnostic("Choose between one and 50 complete swarm suggestions.", "a4b7d34ff169"));
        var items = selections.Select(selection => selection.SourceReceiptId is { } id
            ? ReviewBiglyBtSwarm(selection, FindAzureusDhtReceipt(history, id))
            : BiglyBtSwarm.Preview(selection)).ToArray();
        var material = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(items.Select(item => new { item.Revision, item.SourceReceiptId }).ToArray(), Storage.Json);
        string revision = Convert.ToHexStringLower(SHA256.HashData(material));
        if (input.ExpectedRevision is { } expected && !expected.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtSwarmRevisionException();
        return new(items, revision);
    }

    public async Task<DownloadDraft[]> PrepareBiglyBtSwarmBatch(BiglyBtSwarmBatchInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var preview = ReviewBiglyBtSwarmBatch(input);
        var drafts = new List<DownloadDraft>(preview.Items.Length);
        foreach (var item in preview.Items)
        {
            token.ThrowIfCancellationRequested();
            drafts.Add(await PrepareBiglyBtSwarm(item, token));
        }
        return [.. drafts];
    }

    public async Task<object> QueueBiglyBtSwarmBatch(BiglyBtSwarmBatchInput input, CancellationToken token)
    {
        var drafts = await PrepareBiglyBtSwarmBatch(input, token);
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads(drafts, new string?[drafts.Length], new(StartPaused: true, UseRules: false));
    }

    public Task<DownloadDraft> PrepareBiglyBtSwarm(BiglyBtSwarmSelection selection, CancellationToken token) =>
        PrepareBiglyBtSwarm(ReviewBiglyBtSwarm(selection), token);

    private static async Task<DownloadDraft> PrepareBiglyBtSwarm(BiglyBtSwarmPreview preview, CancellationToken token)
    {
        var draft = await PrepareDownload(new(preview.Magnet, Kind: preview.Kind), token);
        draft.Job.SearchSource = "BiglyBT";
        if (preview.SourceReceiptId is { } id)
            draft.Job.BiglyBtSwarm = new BiglyBtSwarmOrigin(id, preview.Network, preview.Revision!) { DhtEvidence = preview.DhtEvidence };
        draft.SetClassification(null, preview.Tags);
        draft.ImportedOptions = new(StartPaused: true);
        return draft;
    }

    public async Task<object> QueueBiglyBtSwarm(BiglyBtSwarmSelection selection, CancellationToken token)
    {
        var draft = await PrepareBiglyBtSwarm(selection, token);
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads([draft], [null], new(StartPaused: true, UseRules: false));
    }

    private async Task<AzureusDhtResult> RunAzureusDht(string network, string routeId, string node, byte[]? key, bool related, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var endpoint = AzureusDht.PublicEndpoint(node.Trim());
        var started = DateTimeOffset.UtcNow;
        string id = Guid.NewGuid().ToString("N");
        string kind = related ? "related" : key is not null ? "lookup" : "check";
        int networkId = AzureusDht.Network(network);
        string transportKey;
        Lease lease;
        Profile profile;
        lock (gate)
        {
            profile = AzureusDhtProfiles().FirstOrDefault(item => item.Id == routeId) ??
                throw new IOException(I18n.Diagnostic("Select a protected, UDP-enabled route for Azureus DHT.", "e85f05acf366"));
            var core = CoreFor(profile);
            transportKey = TransportKey(profile, core);
            lease = Borrow(transportKey, profile, core);
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(32));
        var name = profile.Name;
        AzureusDhtResult? result = null;
        var exchanges = new List<AzureusDhtExchange>(4);
        bool recorded = false;
        DownloadTransportHop[] opened = [];
        DateTimeOffset? transportReadyAt = null;
        string phase = "waiting-for-transport";
        try
        {
            var route = await lease.Transport.WaitAsync(deadline.Token);
            opened = [.. route.OpenedPath];
            transportReadyAt = DateTimeOffset.UtcNow;
            phase = "transport-ready";
            if (!route.SupportsProtectedPeerUdp || !route.LauncherTransportAvailable)
                throw new IOException(I18n.Diagnostic("The selected tunnel does not currently offer a protected Azureus DHT UDP.", "49fd9d0ebd2c"));
            phase = "query";
            result = await AzureusDht.Query(endpoint, networkId, name, key, route.OpenProtectedPeerDatagrams, deadline.Token, related, exchange =>
            {
                phase = exchange.Phase;
                exchanges.Add(exchange);
            });
            deadline.Token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!AzureusDhtProfiles().Contains(profile) || transportKey != TransportKey(profile, CoreFor(profile)))
                {
                    SaveReceipt("route-changed");
                    throw new IOException(I18n.Diagnostic("The Azureus DHT route changed during the query.", "12ca94b8293e"));
                }
                return result with { ReceiptId = id, ReceiptSaved = SaveReceipt(result.Outcome ?? "finished") };
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        {
            SaveReceipt("timeout");
            throw new IOException(I18n.Diagnostic("The time limit of the Azureus DHT query has been reached.", "97b024ab84c8"));
        }
        catch (OperationCanceledException)
        {
            SaveReceipt("cancelled");
            throw;
        }
        catch (Exception error) when (!recorded && ProbeError(error))
        {
            SaveReceipt("failed");
            throw;
        }
        finally { Return(transportKey, lease, immediate: true); }

        bool SaveReceipt(string outcome)
        {
            var phases = exchanges.Select(exchange => exchange with { ReportedEndpoint = null }).ToArray();
            var storedSuggestions = related && outcome != "route-changed" && result?.Suggestions is { } suggestions
                ? suggestions.Select(BiglyBtSwarm.CopySuggestion).Take(50).ToArray() : null;
            var lastPing = exchanges.LastOrDefault(exchange => exchange.Phase is "ping" or "ping-retry");
            var receipt = new AzureusDhtReceipt(id, AzureusDht.NetworkName(networkId), kind, endpoint.ToString(), routeId, name, started, DateTimeOffset.UtcNow,
                outcome, result?.Pong ?? lastPing?.FinalReplyReceived == true, result?.Contacts.Length ?? 0, result?.Peers.Length ?? 0,
                result?.Suggestions?.Length ?? 0, phases)
            {
                OpenedPath = opened, TransportReadyAt = transportReadyAt, LastPhase = phase,
                SuggestionRevisions = storedSuggestions is null ? [] : BiglyBtSwarm.RetainSuggestionRevisions(storedSuggestions),
                StoredSuggestions = storedSuggestions, StoredSuggestionCount = storedSuggestions?.Length
            };
            lock (gate)
            {
                recorded = true;
                azureusDhtHistoryWriteFailed = !TrySaveBoundedHistory(state.AzureusDhtHistory, receipt, AzureusDhtHistoryLimit,
                    history => state.AzureusDhtHistory = history);
                return !azureusDhtHistoryWriteFailed;
            }
        }
    }

    private IEnumerable<Profile> AzureusDhtProfiles()
    {
        if (state.Settings.UnsafeRouting || state.Settings.AllowPhysicalUnderlay || !TunnelUnderlayReady()) return [];
        var appRoutes = DownloadCandidates().OfType<Profile>().Where(IsDhtAppRoute);
        return Ed2kVpnCandidate(useHostVpn: true) is { } windows
            ? appRoutes.Append(windows).DistinctBy(profile => profile.Id) : appRoutes.DistinctBy(profile => profile.Id);
    }
}
