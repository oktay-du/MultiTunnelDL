using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record GnutellaSharingStatus(string Phase, string Detail, string? Route = null, string? Endpoint = null,
    int OfferedFiles = 0, int ConnectedUltrapeers = 0, long QueryHits = 0, int ActiveUploads = 0,
    long BytesSent = 0, string? LastFile = null)
{
    public bool Running => Phase is "preparing" or "serving" or "stopping";
    public string? PublicationRunId { get; init; }
    public DateTimeOffset? IngressConfirmedAt { get; init; }
    public long FileBytesSent { get; init; }
    public long ThexBytesSent { get; init; }
    public GnutellaUploadReceipt[] RecentUploads { get; init; } = [];
}

public sealed record GnutellaUploadPage(GnutellaUploadReceipt[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed);

public sealed partial class Engine
{
    private const int RetainedGnutellaUploads = 128;
    private bool gnutellaUploadHistoryWriteFailed;
    private sealed class GnutellaShareRun(string adapterId, int port, string observer, int uploadKiB,
        CancellationTokenSource stop, IPEndPoint[] peers, GnutellaShare[] files)
    {
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal string AdapterId { get; } = adapterId;
        internal int Port { get; } = port;
        internal string Observer { get; } = observer;
        internal int UploadKiB { get; } = uploadKiB;
        internal CancellationTokenSource Stop { get; } = stop;
        internal IPEndPoint[] Peers { get; } = peers;
        internal GnutellaShare[] Files { get; } = files;
        internal Gnutella.SharedFile[] Offered { get; set; } = [];
        internal IPEndPoint? Endpoint { get; set; }
        internal Task Worker { get; set; } = Task.CompletedTask;
    }

    private GnutellaShareRun? gnutellaSharing;
    private GnutellaSharingStatus gnutellaSharingStatus = new("idle", "Gnutella releases are off.");

    public GnutellaShare[] GnutellaShares()
    {
        lock (gate) return state.GnutellaShares.ToArray();
    }

    public static GnutellaShare[] GetSavedGnutellaShares() => Storage.Read().GnutellaShares.ToArray();

    public Task<GnutellaShareCheck> CheckGnutellaShare(string id, CancellationToken token)
    {
        GnutellaShare file;
        lock (gate) file = GetGnutellaShare(state, id);
        return CheckGnutellaShare(file, token);
    }

    internal static Task<GnutellaShareCheck> CheckSavedGnutellaShare(string id, CancellationToken token) =>
        CheckGnutellaShare(GetGnutellaShare(Storage.Read(), id), token);

    private static GnutellaShare GetGnutellaShare(State state, string id) => state.GnutellaShares.Find(file => file.Id == id)
        ?? throw new FileNotFoundException(I18n.Diagnostic("The Gnutella release is not stored.", "ead75dda3a43"));

    private static async Task<GnutellaShareCheck> CheckGnutellaShare(GnutellaShare file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var opened = await GnutellaShareFiles.Open(file, 1, token);
            return Result("verified", opened.File.Size, opened.File.Sha1, opened.HashTree.Root);
        }
        catch (GnutellaShareChangedException error) { return Result(error.Sha1 is null ? "size-changed" : "sha1-changed", error.Bytes, error.Sha1); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return Result("missing"); }
        catch (UnauthorizedAccessException) { return Result("unreadable"); }
        catch (IOException) { return Result("unavailable"); }

        GnutellaShareCheck Result(string outcome, long? bytes = null, string? sha = null, string? root = null) =>
            new(file.Id, file.Name, outcome, file.Size, bytes, file.Sha1, sha, root, DateTimeOffset.UtcNow);
    }

    public GnutellaSharingStatus GetGnutellaSharingStatus()
    {
        lock (gate) return gnutellaSharingStatus with { RecentUploads = [.. gnutellaSharingStatus.RecentUploads] };
    }

    public GnutellaUploadPage GnutellaUploads(int offset = 0, int limit = 50)
    {
        lock (gate) return ReadGnutellaUploads(state.GnutellaUploads, offset, limit, gnutellaUploadHistoryWriteFailed);
    }

    internal static GnutellaUploadPage SavedGnutellaUploads(int offset = 0, int limit = 50) =>
        ReadGnutellaUploads(Storage.Read().GnutellaUploads, offset, limit, false);

    public GnutellaUploadReceipt GnutellaUpload(string id)
    {
        lock (gate) return FindGnutellaUpload(state.GnutellaUploads, id);
    }

    internal static GnutellaUploadReceipt SavedGnutellaUpload(string id) => FindGnutellaUpload(Storage.Read().GnutellaUploads, id);

    private static GnutellaUploadReceipt FindGnutellaUpload(List<GnutellaUploadReceipt> history, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Provide the identifier of the Gnutella upload document.", "f910920d4e12"));
        return history.FindLast(receipt => receipt.Id == key.ToString("N")) ??
            throw new FileNotFoundException(I18n.Diagnostic("The Gnutella upload receipt was not found or fell out of course.", "266a526218c1"));
    }

    private static GnutellaUploadPage ReadGnutellaUploads(List<GnutellaUploadReceipt> receipts, int offset, int limit, bool failed)
    {
        if (offset < 0 || limit is < 1 or > RetainedGnutellaUploads)
            throw new FormatException($"{I18n.Diagnostic("Select a non-negative starting index and a limit of 1 to", "24ab535ab7dd")} {RetainedGnutellaUploads}.");
        return new(receipts.AsEnumerable().Reverse().Skip(offset).Take(limit).ToArray(), offset, limit, receipts.Count, failed);
    }

    public async Task<GnutellaShare[]> AddGnutellaShares(IEnumerable<string> paths, CancellationToken token,string? accepted=null)
    {
        var batch = paths.Take(GnutellaShareFiles.Maximum + 1).ToArray();
        if (batch.Length is < 1 or > GnutellaShareFiles.Maximum)
            throw new FormatException($"{I18n.Diagnostic("between 1 and", "dfbe8a6dc927")} {GnutellaShareFiles.Maximum} {I18n.Diagnostic("Select files.", "ea34e9a76ca2")}");
        var selected = batch.Select(LocalShareFiles.ValidatePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        using var review=await BeforeRelease(selected,accepted,token).ConfigureAwait(false);
        var prepared = new List<GnutellaShare>(selected.Length);
        foreach (string path in selected)
        {
            token.ThrowIfCancellationRequested();
            prepared.Add(await GnutellaShareFiles.Prepare(path, token).ConfigureAwait(false));
        }
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            RequireNetworkAction("gnutella","offer");
            ReviewSharePaths(review,"gnutella");
            EnforceRelease(review,accepted);
            var replace = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var updated = state.GnutellaShares.Where(file => !replace.Contains(file.Path)).Concat(prepared).ToList();
            if (updated.Count > GnutellaShareFiles.Maximum)
                throw new FormatException($"{I18n.Diagnostic("Up to", "644792099a94")} {GnutellaShareFiles.Maximum} {I18n.Diagnostic("Gnutella files are stored.", "65a94fe5360b")}");
            SaveGnutellaShares(updated);
        }
        return prepared.ToArray();
    }

    public bool RemoveGnutellaShare(string id)
    {
        lock (gate)
        {
            var updated = state.GnutellaShares.Where(file => file.Id != id).ToList();
            if (updated.Count == state.GnutellaShares.Count) return false;
            SaveGnutellaShares(updated);
            return true;
        }
    }

    private void SaveGnutellaShares(List<GnutellaShare> updated)
    {
        var previous = state.GnutellaShares;
        state.GnutellaShares = updated;
        try { Storage.Save(state); }
        catch { state.GnutellaShares = previous; throw; }
        _ = StopGnutellaSharing();
    }

    public GnutellaSharingStatus StartGnutellaSharing(int port, string observer, int uploadKiB, bool publish = true)
    {
        RequireNetworkAction("gnutella","offer");
        RequireNetworkAction("gnutella","receive");
        if (port is < 1 or > 65535 or 53 || uploadKiB is < 1 or > 100000)
            throw new FormatException(I18n.Diagnostic("Specify a forwarded TCP port and an upload limit of 1 to 100,000 KiB/s.", "0bf0ab47161c"));
        lock (gate)
        {
            if (gnutellaSharing is not null) return gnutellaSharingStatus;
            if (!state.Settings.GnutellaEnabled || state.GnutellaShares.Count == 0)
                throw new IOException(I18n.Diagnostic("Activate Gnutella and select files explicitly for sharing.", "ee541e15fed0"));
            if (GnutellaVpnCandidate()?.Id != LauncherWindowsVpn || hostNetwork?.AdapterId is not string adapter)
                throw new IOException(I18n.Diagnostic("For sharing, select the protected Windows VPN with existing TCP port forwarding.", "0e2922c11c32"));
            if (!state.Profiles.Exists(profile => profile.Id == observer && IsGnutellaObserverProfile(profile)))
                throw new IOException(I18n.Diagnostic("Select a second managed VPN route for the cross-check.", "5d89256e4766"));
            var peers = publish ? GnutellaEndpoints(state.Settings.GnutellaPeers) : [];
            if (publish && peers.Length == 0)
                throw new IOException(I18n.Diagnostic("Save at least one Ultrapeer for publication.", "fd93a5c0adb5"));
            var run = new GnutellaShareRun(adapter, port, observer, uploadKiB,
                CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token), peers, state.GnutellaShares.ToArray());
            gnutellaSharing = run;
            gnutellaSharingStatus = new("preparing", "Checks file hashes and the protected VPN input …",
                hostNetwork?.InterfaceName ?? windowsLauncher.Name) { PublicationRunId = run.Id };
            run.Worker = Task.Run(() => RunGnutellaSharing(run));
            return gnutellaSharingStatus;
        }
    }

    public Task StopGnutellaSharing()
    {
        lock (gate)
        {
            if (gnutellaSharing is not { } run) return Task.CompletedTask;
            gnutellaSharingStatus = gnutellaSharingStatus with { Phase = "stopping", Detail = "Gnutella releases will be terminated …", Endpoint = null };
            run.Stop.Cancel();
            return run.Worker;
        }
    }

    public string GnutellaShareLink(string id)
    {
        lock (gate)
        {
            if (gnutellaSharing is not { Endpoint: { } endpoint } run || gnutellaSharingStatus.Phase != "serving" || run.Stop.IsCancellationRequested)
                throw new IOException(I18n.Diagnostic("The direct link is available during an active Gnutella share.", "8dd28d7c37cc"));
            var entry = run.Offered.FirstOrDefault(share => share.File.Id == id) ??
                throw new FormatException(I18n.Diagnostic("The selected Gnutella release is missing.", "88714854208c"));
            return new Gnutella.FileLink(endpoint, entry.File.Name, entry.File.Size, entry.File.Sha1, entry.Index,
                TigerRoot: entry.TigerRoot).Link;
        }
    }

    private void MonitorGnutellaSharing()
    {
        if (gnutellaSharing is { } run && (!state.Settings.GnutellaEnabled || !GnutellaUsesHostVpn ||
            !GnutellaHostReady(hostNetwork) || hostNetwork!.AdapterId != run.AdapterId ||
            !state.Profiles.Exists(profile => profile.Id == run.Observer && IsGnutellaObserverProfile(profile))))
            _ = StopGnutellaSharing();
    }

    private async Task RunGnutellaSharing(GnutellaShareRun run)
    {
        var token = run.Stop.Token;
        List<OpenGnutellaShare> opened = [];
        var phase = "idle";
        var detail = "Gnutella releases are off.";
        try
        {
            foreach (var file in run.Files)
                opened.Add(await GnutellaShareFiles.Open(file, (uint)(opened.Count + 1), token));
            token.ThrowIfCancellationRequested();
            var advertised = opened.Select(share => Gnutella.ShareEntry(share.Index, share.File, share.HashTree.Root)).ToArray();
            using var route = Transport.OpenWindowsLauncher(run.AdapterId);
            using var listener = route.OpenWindowsVpnPeerListener(run.Port);
            IPEndPoint endpoint;
            using (var setup = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                setup.CancelAfter(TimeSpan.FromSeconds(35));
                endpoint = new IPEndPoint(await ForwardedPeerExit(route, setup.Token), run.Port);
                await ConfirmForwardedPeerIngress(listener, endpoint, run.Observer, setup.Token, requireManagedVpn: true);
            }
            lock (gate)
            {
                MonitorGnutellaSharing();
                token.ThrowIfCancellationRequested();
                run.Endpoint = endpoint;
                run.Offered = advertised;
                gnutellaSharingStatus = gnutellaSharingStatus with
                {
                    Phase = "serving", IngressConfirmedAt = DateTimeOffset.UtcNow, Detail = "VPN input confirmed.", Endpoint = endpoint.ToString(), OfferedFiles = opened.Count
                };
            }
            using var pacer = ServiceBudget(scheduledUploadPacer, "gnutella", run.AdapterId, run.Id);
            pacer.Set(run.UploadKiB);
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            var patch = Gnutella.ShareRoutingPatch(advertised);
            byte[] clientId = RandomNumberGenerator.GetBytes(16);
            string patchSha256 = Convert.ToHexStringLower(SHA256.HashData(patch));
            string catalogSha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(advertised.Select(file =>
                new { file.Index, file.File.Name, file.File.Size, file.File.Sha1, file.TigerRoot }), Storage.Json)));
            string? routeName;
            lock (gate) routeName = gnutellaSharingStatus.Route;
            var publications = run.Peers.Select(peer => PublishGnutellaFiles(run, route, routeName, peer, endpoint, clientId,
                advertised, patch, patchSha256, catalogSha256, session.Token)).ToArray();
            var incoming = ServeGnutellaUploads(listener, opened.ToArray(), pacer, session, run);
            var watch = MonitorGnutellaExit(route, endpoint.Address, session.Token);
            try { await await Task.WhenAny(incoming, watch); }
            finally
            {
                await session.CancelAsync();
                try { await Task.WhenAll(publications.Append(incoming).Append(watch)); }
                catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsGnutellaShareError(error))
        {
            phase = "failed";
            detail = error is OperationCanceledException ? "The protected Gnutella entrance could not be confirmed in time limit." :
                error is SocketException ? Outcome(error) : error.Message;
        }
        finally
        {
            foreach (var share in opened) await share.DisposeAsync();
            lock (gate)
            {
                gnutellaSharingStatus = gnutellaSharingStatus with
                {
                    Phase = phase, Detail = detail, Endpoint = null, OfferedFiles = 0, ActiveUploads = 0, ConnectedUltrapeers = 0
                };
                gnutellaSharing = null;
                run.Stop.Dispose();
            }
        }

        static async Task MonitorGnutellaExit(Transport route, IPAddress expected, CancellationToken cancellation)
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromMinutes(3), cancellation);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(TimeSpan.FromSeconds(12));
                if (!expected.Equals(await ForwardedPeerExit(route, limit.Token)))
                    throw new IOException(I18n.Diagnostic("The IPv4 output has changed and Gnutella releases have been terminated.", "4e3f29b6192f"));
            }
        }
    }

    private async Task PublishGnutellaFiles(GnutellaShareRun run, Transport route, string? routeName, IPEndPoint peer,
        IPEndPoint publicEndpoint, byte[] clientId, Gnutella.SharedFile[] entries, byte[] patch, string patchSha256,
        string catalogSha256, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            DateTimeOffset? announced = null;
            long queryHits = 0;
            string outcome = "session-ended";
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                await using var stream = await route.OpenPeer(peer, deadline.Token);
                await Gnutella.PublishShares(stream, publicEndpoint, clientId, entries, patch, run.UploadKiB,
                    () =>
                    {
                        announced = DateTimeOffset.UtcNow;
                        lock (gate) gnutellaSharingStatus = gnutellaSharingStatus with
                        { ConnectedUltrapeers = gnutellaSharingStatus.ConnectedUltrapeers + 1, Detail = "Files announced via Gnutella-QRP." };
                    },
                    hits =>
                    {
                        queryHits += hits;
                        lock (gate) gnutellaSharingStatus = gnutellaSharingStatus with { QueryHits = gnutellaSharingStatus.QueryHits + hits };
                    }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { outcome = "cancelled"; }
            catch (Exception error) when (IsGnutellaShareError(error))
            {
                outcome = error is OperationCanceledException ? "timed-out" : announced.HasValue ? "session-interrupted" : "announcement-failed";
                lock (gate) if (gnutellaSharingStatus.ConnectedUltrapeers == (announced.HasValue ? 1 : 0))
                    gnutellaSharingStatus = gnutellaSharingStatus with { Detail = $"{peer} · {Outcome(error)}" };
            }
            finally
            {
                if (announced.HasValue)
                    lock (gate) gnutellaSharingStatus = gnutellaSharingStatus with
                    { ConnectedUltrapeers = gnutellaSharingStatus.ConnectedUltrapeers - 1 };
                RecordGnutellaPublication(new(Guid.NewGuid().ToString("N"), run.Id, peer.ToString(), publicEndpoint.ToString(), routeName,
                    started, announced, DateTimeOffset.UtcNow, outcome, entries.Length, queryHits,
                    announced.HasValue ? patch.Length : 0, patchSha256, catalogSha256));
            }
            await Task.Delay(TimeSpan.FromSeconds(45), token);
        }
    }

    private async Task ServeGnutellaUploads(Socket listener, OpenGnutellaShare[] opened, DownloadPacer pacer,
        CancellationTokenSource session, GnutellaShareRun run)
    {
        var token = session.Token;
        var active = new Dictionary<IPAddress, Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var peer = await listener.AcceptAsync(token);
                foreach (var finished in active.Where(item => item.Value.IsCompleted).ToArray())
                {
                    active.Remove(finished.Key);
                    try { await finished.Value; }
                    catch { peer.Dispose(); throw; }
                }
                if (peer.RemoteEndPoint is not IPEndPoint address || !Gnutella.PublicPeer(address.Address, address.Port) ||
                    active.Count >= 4 || active.ContainsKey(address.Address))
                {
                    peer.Dispose();
                    continue;
                }
                active.Add(address.Address, Serve(peer));
            }
        }
        finally
        {
            await session.CancelAsync();
            try { await Task.WhenAll(active.Values); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        async Task Serve(Socket socket)
        {
            await using var stream = new NetworkStream(socket, ownsSocket: true);
            bool sending = false;
            try
            {
                await Gnutella.ServeShare(stream, opened, pacer, name =>
                {
                    sending = true;
                    lock (gate) gnutellaSharingStatus = gnutellaSharingStatus with
                    { LastFile = name, ActiveUploads = gnutellaSharingStatus.ActiveUploads + 1 };
                }, bytes =>
                {
                    lock (gate) gnutellaSharingStatus = gnutellaSharingStatus with { BytesSent = gnutellaSharingStatus.BytesSent + bytes };
                }, token, receipt =>
                {
                    lock (gate)
                    {
                        receipt = receipt with { Route = gnutellaSharingStatus.Route, AdapterId = run.AdapterId, PublicationRunId = run.Id };
                        if (receipt.Outcome == "range-rejected" && gnutellaSharingStatus.RecentUploads.Any(item =>
                            item.Outcome == receipt.Outcome && item.Sha1 == receipt.Sha1 && item.FinishedAt > receipt.FinishedAt.AddSeconds(-30))) return;
                        gnutellaUploadHistoryWriteFailed = !TrySaveBoundedHistory(state.GnutellaUploads, receipt, RetainedGnutellaUploads,
                            entries => state.GnutellaUploads = entries);
                        gnutellaSharingStatus = gnutellaSharingStatus with
                        {
                            FileBytesSent = gnutellaSharingStatus.FileBytesSent + (receipt.Kind == "thex" ? 0 : receipt.BytesSent),
                            ThexBytesSent = gnutellaSharingStatus.ThexBytesSent + (receipt.Kind == "thex" ? receipt.BytesSent : 0),
                            RecentUploads = [receipt, .. gnutellaSharingStatus.RecentUploads.Take(31)]
                        };
                    }
                });
            }
            catch (Exception error) when (IsGnutellaShareError(error)) { }
            finally
            {
                if (sending)
                    lock (gate) gnutellaSharingStatus = gnutellaSharingStatus with { ActiveUploads = gnutellaSharingStatus.ActiveUploads - 1 };
            }
        }
    }

    private static bool IsGnutellaShareError(Exception error) => error is IOException or SocketException or HttpRequestException or
        OperationCanceledException or UnauthorizedAccessException or FormatException;
}
