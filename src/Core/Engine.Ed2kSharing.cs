using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record Ed2kPublicationReceipt(string File, string Digest, string Mode, string Phase,
    DateTimeOffset CheckedAt, string? Server = null, string? Endpoint = null, int? ConfirmingNodes = null);

public sealed record Ed2kSharingStatus(string Detail, string? Route = null, string? Endpoint = null,
    string? ActiveFile = null, long Uploaded = 0, bool Running = false, string? Server = null,
    uint? LowId = null, int Offered = 0, long CallbackConnections = 0, string[]? WaitingFiles = null,
    int KadVisibleFiles = 0, long IncomingPeerConnections = 0)
{
    public Ed2kUploadReceipt? LastUpload { get; init; }
    public bool HistoryWriteFailed { get; init; }
    public Ed2kQueuedUpload[] UploadQueue { get; init; } = [];
    public Ed2kPublicationReceipt[] Publications { get; init; } = [];
    public string? RunId { get; init; }
    public string? LastPublicationId { get; init; }
    public bool PublicationHistoryWriteFailed { get; init; }
    public DateTimeOffset? IngressConfirmedAt { get; init; }
    public long VerifiedPeerHandshakes { get; init; }
    public long VerifiedCallbackHandshakes { get; init; }
}

public sealed partial class Engine
{
    private sealed record KadSharePlan(int Port, string Observer);

    private sealed class Ed2kShareRun(Profile profile, string key, CancellationTokenSource stop, string? servers, string? kadNodes)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public Profile Profile { get; } = profile;
        public string Key { get; } = key;
        public CancellationTokenSource Stop { get; } = stop;
        public string? Servers { get; } = servers;
        public string? KadNodes { get; } = kadNodes;
        public Ed2kUploadQueue Queue { get; } = new();
        public Task Work { get; set; } = Task.CompletedTask;
    }

    private Ed2kShareRun? ed2kShareRun;
    private Ed2kSharingStatus ed2kShareStatus = new("Reception off-set");

    public Ed2kShare[] Ed2kShares()
    {
        lock (gate) return state.Ed2kShares.ToArray();
    }

    internal static Ed2kShare[] SavedEd2kShares() => Storage.Read().Ed2kShares.ToArray();

    internal static Ed2kSharingStatus SavedEd2kShareStatus()
    {
        var saved = Storage.Read();
        return new("Reception off-set")
        { LastUpload = saved.Ed2kUploads.LastOrDefault(), WaitingFiles = [], LastPublicationId = saved.Ed2kPublications.LastOrDefault()?.Id };
    }

    internal static string SavedEd2kShareLink(string path) => FindSavedShare(Storage.Read(), path).Link;

    public Ed2kSharingStatus Ed2kShareStatus()
    {
        lock (gate)
        {
            var queue = ed2kShareRun?.Queue.Snapshot() ?? [];
            return ed2kShareStatus with
            {
                WaitingFiles = queue.Where(item => item.Position > 0).Select(item => item.File).ToArray(),
                UploadQueue = queue,
                Publications = [.. ed2kShareStatus.Publications],
                LastUpload = ed2kShareStatus.LastUpload ?? state.Ed2kUploads.LastOrDefault(),
                HistoryWriteFailed = ed2kUploadHistoryWriteFailed, PublicationHistoryWriteFailed = ed2kPublicationHistoryWriteFailed,
                LastPublicationId = ed2kShareStatus.LastPublicationId ?? state.Ed2kPublications.LastOrDefault()?.Id
            };
        }
    }

    public Task<Ed2kShareVerification> VerifyEd2kShare(string path, CancellationToken token)
    {
        Ed2kShare share;
        lock (gate) share = FindSavedShare(state, path);
        return Ed2kShareFiles.Verify(share, token);
    }

    internal static Task<Ed2kShareVerification> VerifySavedEd2kShare(string path, CancellationToken token) =>
        Ed2kShareFiles.Verify(FindSavedShare(Storage.Read(), path), token);

    public bool CancelWaitingEd2kUpload(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var queueId))
            throw new FormatException(I18n.Diagnostic("Provide the identifier of a waiting eD2k upload.", "30a7f63a51e8"));
        lock (gate) return ed2kShareRun?.Queue.CancelWaiting(queueId.ToString("N")) ?? false;
    }

    public async Task<Ed2kShare[]> AddEd2kShares(IEnumerable<string> paths, CancellationToken token,string? accepted=null)
    {
        var selected = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(Ed2kShareFiles.Maximum + 1).ToArray();
        if (selected.Length is < 1 or > Ed2kShareFiles.Maximum)
            throw new FormatException($"{I18n.Diagnostic("between 1 and", "dfbe8a6dc927")} {Ed2kShareFiles.Maximum} {I18n.Diagnostic("Select files.", "ea34e9a76ca2")}");
        using var review=await BeforeRelease(selected,accepted,token).ConfigureAwait(false);
        var prepared = new List<Ed2kShare>();
        foreach (var path in selected)
        {
            token.ThrowIfCancellationRequested();
            prepared.Add(await Ed2kShareFiles.Prepare(path, token).ConfigureAwait(false));
        }
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            RequireNetworkAction("ed2k","offer");
            ReviewSharePaths(review,"ed2k");
            EnforceRelease(review,accepted);
            var replace = prepared.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var updated = state.Ed2kShares.Where(entry => !replace.Contains(entry.Path)).Concat(prepared).ToList();
            if (updated.Count > Ed2kShareFiles.Maximum)
                throw new FormatException($"{I18n.Diagnostic("The maximum number of", "a76d066fbeab")} {Ed2kShareFiles.Maximum} {I18n.Diagnostic("releases are stored.", "77348c55e83a")}");
            SaveEd2kShares(updated);
            return [.. prepared];
        }
    }

    public void RemoveEd2kShare(string path)
    {
        lock (gate)
        {
            SaveEd2kShares(state.Ed2kShares.Where(entry => !entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList());
            if (state.Ed2kShares.Count == 0) ed2kShareRun?.Stop.Cancel();
        }
    }

    private void SaveEd2kShares(List<Ed2kShare> shares)
    {
        var previous = state.Ed2kShares;
        state.Ed2kShares = shares;
        try { Storage.Save(state); }
        catch { state.Ed2kShares = previous; throw; }
        if (ed2kShareRun is { } run)
        {
            run.Queue.RevokeUnshared(shares.ToHashSet());
            if (run.Servers is not null || run.KadNodes is not null) run.Stop.Cancel();
        }
    }

    public void StartEd2kSharing(int uploadKiB, bool publishOnServer = false) =>
        StartEd2kSharing(uploadKiB, publishOnServer, kad: null);

    public void StartEd2kKadSharing(int uploadKiB, int forwardedPort, string observer)
    {
        if (forwardedPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(observer))
            throw new FormatException(I18n.Diagnostic("Specify the forwarded TCP port and a second protected route.", "a8d0ea080529"));
        StartEd2kSharing(uploadKiB, publishOnServer: false, new(forwardedPort, observer));
    }

    private void StartEd2kSharing(int uploadKiB, bool publishOnServer, KadSharePlan? kad)
    {
        RequireNetworkAction("ed2k","offer");
        RequireNetworkAction("ed2k","receive");
        if (uploadKiB is < 1 or > 100000) throw new FormatException(I18n.Diagnostic("Select an upload limit between 1 and 100,000 KiB/s.", "ea08fbe766d0"));
        lock (gate)
        {
            if (ed2kShareRun is not null) return;
            if (!Ed2kAccess.CanReceive(state.Settings) || state.Ed2kShares.Count == 0)
                throw new IOException(I18n.Diagnostic("Activate eD2k and select at least one file for sharing.", "71f0b42b9c69"));
            string? serverList = publishOnServer ? state.Settings.Ed2kServers : null;
            var servers = Ed2kDiscovery.Endpoints(serverList, "eD2k-Server");
            if (publishOnServer && servers.Length == 0)
                throw new IOException(I18n.Diagnostic("Under Settings › eD2k, first enter the servers for publication.", "7c6a33fa3951"));
            string? nodeList = kad is null ? null : state.Settings.Ed2kKadNodes;
            var nodes = Ed2kDiscovery.Endpoints(nodeList, "Kad-Startknoten");
            if (kad is not null && nodes.Length == 0)
                throw new IOException(I18n.Diagnostic("Under Settings › eD2k, enter Kad starting nodes first.", "9c49ddaefd52"));
            var profile = RequireEd2kVpn(kad: kad is not null,Ed2kAccess.ReceiveViaHost(state.Settings));
            if (kad is not null && (profile.Id != LauncherWindowsVpn || kad.Observer == profile.Id))
                throw new IOException(I18n.Diagnostic("Kad shares need the protected Windows VPN with existing port forwarding and a second route.", "805fb4600efb"));
            var core = CoreFor(profile);
            string key = TransportKey(profile, core);
            var lease = Borrow(key, profile, core);
            var run = new Ed2kShareRun(profile, key, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token), serverList, nodeList);
            ed2kShareRun = run;
            ed2kShareStatus = new("Check the protected eD2k route …", profile.Name, Running: true) { RunId = run.Id };
            var shares = state.Ed2kShares.ToArray();
            run.Work = Task.Run(() => RunEd2kSharing(run, lease, uploadKiB, servers, shares, kad, nodes));
        }
    }

    public Task StopEd2kSharing()
    {
        lock (gate)
        {
            if (ed2kShareRun is not { } run) return Task.CompletedTask;
            run.Stop.Cancel();
            ed2kShareStatus = ed2kShareStatus with { Detail = "Reception is ended …", Endpoint = null };
            return run.Work;
        }
    }

    public string Ed2kShareLink(string path)
    {
        lock (gate)
        {
            var entry = FindSavedShare(state, path);
            if (ed2kShareStatus.Endpoint is not { } endpoint) return entry.Link;
            return entry.Link + $"|sources,{endpoint}|/";
        }
    }

    private static Ed2kShare FindSavedShare(State state, string path) =>
        state.Ed2kShares.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
            ?? throw new FormatException(I18n.Diagnostic("The selected eD2k release is missing.", "780b86189188"));

    private void MonitorEd2kSharing()
    {
        if (ed2kShareRun is { } run && (!Ed2kAccess.CanReceive(state.Settings) ||
            Ed2kVpnCandidate(Ed2kAccess.ReceiveViaHost(state.Settings))?.Id!=run.Profile.Id ||
            TransportKey(run.Profile, CoreFor(run.Profile)) != run.Key ||
            run.Servers is not null && run.Servers != state.Settings.Ed2kServers ||
            run.KadNodes is not null && run.KadNodes != state.Settings.Ed2kKadNodes))
            run.Stop.Cancel();
    }

    private async Task RunEd2kSharing(Ed2kShareRun run, Lease lease, int uploadKiB, IPEndPoint[] servers, Ed2kShare[] shares,
        KadSharePlan? kad, IPEndPoint[] nodes)
    {
        var token = run.Stop.Token;
        string detail = "Reception off-set";
        try
        {
            using var filter = UseDomainFilter(DomainFilterUse.Torrent);
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
            setup.CancelAfter(TimeSpan.FromSeconds(45));
            var route = await lease.Transport.WaitAsync(setup.Token);
            using var pacer = ServiceBudget(scheduledUploadPacer, "ed2k", run.Profile.Id, run.Id);
            pacer.Set(uploadKiB);
            byte[] user = RandomNumberGenerator.GetBytes(16);
            if (servers.Length > 0 || kad is not null)
            {
                var available = await VerifyEd2kShares(shares, run.Queue, token);
                if (kad is null) await PublishEd2kShares(run, route, pacer, user, servers, available, token);
                else await RunKadSharing(run, route, pacer, user, kad, nodes, available, token);
                return;
            }
            if (!IPAddress.TryParse(await ReadIntakeExit(route, setup.Token), out var address) ||
                address.AddressFamily != AddressFamily.InterNetwork || !IsPublicTrackerAddress(address))
                throw new IOException(I18n.Diagnostic("The public IPv4 output of the eD2k route could not be confirmed.", "4b67f2bb2577"));
            while (!token.IsCancellationRequested)
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
                connect.CancelAfter(TimeSpan.FromSeconds(15));
                await using var binding = await route.BindTorrentPeer(address, connect.Token)
                    ?? throw new IOException(I18n.Diagnostic("The selected VPN route does not have SOCKS5 BIND reception for eD2k.", "9b5f82b40316"));
                lock (gate)
                {
                    MonitorEd2kSharing();
                    token.ThrowIfCancellationRequested();
                    ed2kShareStatus = ed2kShareStatus with { Detail = "Waiting for an eD2k peer",
                        Endpoint = binding.PublicEndPoint.ToString(), ActiveFile = null };
                }
                await binding.AcceptPeer(token);
                lock (gate)
                {
                    MonitorEd2kSharing();
                    token.ThrowIfCancellationRequested();
                    ed2kShareStatus = ed2kShareStatus with
                    {
                        Detail = "Checks the peer request", Endpoint = null,
                        IncomingPeerConnections = ed2kShareStatus.IncomingPeerConnections + 1
                    };
                }
                try
                {
                    await Ed2kTransfer.Serve(binding.Stream, user, binding.PublicEndPoint.Port, FindEd2kShare, pacer, name =>
                    {
                        lock (gate) ed2kShareStatus = ed2kShareStatus with { Detail = "Transfers shared file", ActiveFile = name };
                    }, bytes =>
                    {
                        lock (gate) ed2kShareStatus = ed2kShareStatus with { Uploaded = ed2kShareStatus.Uploaded + bytes };
                    }, token, queue: run.Queue, receipt: report => RecordEd2kUpload(run, "direct-bind", report),
                        handshakeVerified: () => RecordEd2kHandshake(callback: false));
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is IOException or UnauthorizedAccessException or FormatException or SocketException or OperationCanceledException) { }
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && IsEd2kShareError(error))
        { detail = error is OperationCanceledException ? "Time limit when opening the eD2k reception" : Outcome(error); }
        catch (Exception error) when (token.IsCancellationRequested && IsEd2kShareError(error)) { }
        finally
        {
            Return(run.Key, lease);
            lock (gate)
            {
                ed2kShareStatus = ed2kShareStatus with
                {
                    Detail = detail, Endpoint = null, ActiveFile = null, Running = false, LowId = null, Offered = 0
                };
                ed2kShareRun = null;
                run.Stop.Dispose();
            }
        }

    }

    private Ed2kShare? FindEd2kShare(string digest)
    {
        lock (gate) return state.Ed2kShares.FirstOrDefault(share => share.Digest == digest);
    }

    private Ed2kShare? FindPublishedEd2kShare(Ed2kShare[] published, string digest, CancellationToken token)
    {
        if (token.IsCancellationRequested) return null;
        var share = Array.Find(published, candidate => candidate.Digest == digest);
        lock (gate) return share is not null && !token.IsCancellationRequested && state.Ed2kShares.Contains(share) ? share : null;
    }

    private void RecordEd2kHandshake(bool callback)
    {
        lock (gate) ed2kShareStatus = callback
            ? ed2kShareStatus with { VerifiedCallbackHandshakes = ed2kShareStatus.VerifiedCallbackHandshakes + 1 }
            : ed2kShareStatus with { IngressConfirmedAt = DateTimeOffset.UtcNow, VerifiedPeerHandshakes = ed2kShareStatus.VerifiedPeerHandshakes + 1 };
    }

    private static bool IsEd2kShareError(Exception error) => error is IOException or HttpRequestException or SocketException
        or FormatException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException
        or InvalidDataException;

    private static async Task<Ed2kShare[]> VerifyEd2kShares(Ed2kShare[] shares, Ed2kUploadQueue queue, CancellationToken token)
    {
        var available = new List<Ed2kShare>();
        foreach (var group in shares.GroupBy(item => item.Digest))
        {
            foreach (var share in group)
            {
                try
                {
                    Ed2kPartProof? proof = null;
                    var current = await Ed2kShareFiles.Prepare(share.Path, token, checkedParts => proof = checkedParts);
                    if (current != share) continue;
                    queue.RememberParts(share, proof!);
                    available.Add(share);
                    break;
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is IOException or UnauthorizedAccessException or FormatException) { }
            }
        }
        if (available.Count == 0)
            throw new IOException(I18n.Diagnostic("No selected eD2k file matches the stored size and checksum.", "5aecb432d159"));
        return [.. available];
    }

    private async Task PublishEd2kShares(Ed2kShareRun run, Transport route, DownloadPacer pacer, byte[] user,
        IPEndPoint[] servers, Ed2kShare[] available, CancellationToken token)
    {
        Exception? problem = null;
        foreach (var server in servers)
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            var peers = new Dictionary<IPAddress, Task>();
            var recent = new Dictionary<IPAddress, long>();
            uint assignedId = 0;
            var started = DateTimeOffset.UtcNow;
            bool offered = false;
            lock (gate)
            {
                MonitorEd2kSharing();
                token.ThrowIfCancellationRequested();
                ed2kShareStatus = ed2kShareStatus with
                {
                    Detail = "Reports eD2k release", Server = server.ToString(), LowId = null, Offered = 0,
                    Publications = []
                };
            }
            try
            {
                await Ed2kDiscovery.PublishLowId(server, user, available, Dial, id =>
                {
                    assignedId = id;
                    offered = true;
                    var checkedAt = DateTimeOffset.UtcNow;
                    var receipts = available.Select(share => new Ed2kPublicationReceipt(share.Name, share.Digest,
                        "server-lowid", "offer-sent", checkedAt, Server: server.ToString())).ToArray();
                    lock (gate)
                    {
                        ed2kShareStatus = ed2kShareStatus with
                        {
                            Detail = "File lists sent to eD2k server · waiting for callback",
                            LowId = id, Offered = available.Length, Publications = receipts
                        };
                        RecordEd2kPublication(run, "server-lowid", started, "offer-sent", available.Length, receipts, server.ToString(), id);
                    }
                }, StartCallback, session.Token);
                return;
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsEd2kShareError(error)) { problem = error; }
            finally
            {
                if (!offered)
                    RecordEd2kPublication(run, "server-lowid", started, token.IsCancellationRequested ? "cancelled" : "offer-unconfirmed",
                        available.Length, [], server.ToString());
                await session.CancelAsync();
                await Task.WhenAll(peers.Values);
            }

            void StartCallback(IPEndPoint peer, byte[]? peerHash)
            {
                foreach (var address in peers.Keys.Where(address => peers[address].IsCompletedSuccessfully).ToArray())
                    peers.Remove(address);
                long now = Environment.TickCount64;
                foreach (var address in recent.Keys.Where(address => now - recent[address] >= 5000).ToArray())
                    recent.Remove(address);
                if (peers.Count >= 8 || recent.Count >= 32 || peers.ContainsKey(peer.Address) ||
                    !recent.TryAdd(peer.Address, now)) return;
                peers.Add(peer.Address, ServeCallback(peer, peerHash));
            }

            async Task ServeCallback(IPEndPoint peer, byte[]? peerHash)
            {
                try
                {
                    using var connect = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                    connect.CancelAfter(TimeSpan.FromSeconds(12));
                    await using var wire = await Dial(peer, connect.Token);
                    lock (gate) ed2kShareStatus = ed2kShareStatus with
                    {
                        CallbackConnections = ed2kShareStatus.CallbackConnections + 1
                    };
                    await Ed2kTransfer.Serve(wire, user, 0, FindOffered, pacer, name =>
                    {
                        lock (gate) ed2kShareStatus = ed2kShareStatus with { ActiveFile = name };
                    }, bytes =>
                    {
                        lock (gate) ed2kShareStatus = ed2kShareStatus with { Uploaded = ed2kShareStatus.Uploaded + bytes };
                    }, session.Token, new(server, assignedId, peerHash), run.Queue,
                        report => RecordEd2kUpload(run, "server-lowid", report),
                        handshakeVerified: () => RecordEd2kHandshake(callback: true));
                }
                catch (Exception error) when (IsEd2kShareError(error)) { }
            }
        }
        token.ThrowIfCancellationRequested();
        if (problem is not null) throw problem;

        Ed2kShare? FindOffered(string digest) => FindPublishedEd2kShare(available, digest, token);

        Task<Stream> Dial(IPEndPoint peer, CancellationToken cancellation)
        {
            lock (gate)
            {
                MonitorEd2kSharing();
                cancellation.ThrowIfCancellationRequested();
                return route.OpenPeer(peer, cancellation);
            }
        }
    }
}
