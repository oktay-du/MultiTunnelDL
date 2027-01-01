using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private async Task RunKadSharing(Ed2kShareRun run, Transport route, DownloadPacer pacer, byte[] user, KadSharePlan plan,
        IPEndPoint[] nodes, Ed2kShare[] shares, CancellationToken token)
    {
        if (!route.SupportsProtectedPeerUdp)
            throw new IOException(I18n.Diagnostic("For Kad releases, protected UDP is required on the receiving route.", "c3eb240fadd1"));
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(60));
        var exit = await ForwardedPeerExit(route, setup.Token);
        var publicEndpoint = new IPEndPoint(exit, plan.Port);
        using var listener = route.OpenWindowsVpnPeerListener(plan.Port);
        await ConfirmForwardedPeerIngress(listener, publicEndpoint, plan.Observer, setup.Token);
        lock (gate)
        {
            MonitorEd2kSharing();
            token.ThrowIfCancellationRequested();
            ed2kShareStatus = ed2kShareStatus with
            {
                Detail = "Kad source reporting is ongoing", IngressConfirmedAt = DateTimeOffset.UtcNow, Endpoint = publicEndpoint.ToString()
            };
        }

        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var accept = AcceptPeers();
        var publish = Publish();
        try { await await Task.WhenAny(accept, publish); }
        finally
        {
            await session.CancelAsync();
            try { await Task.WhenAll(accept, publish); }
            catch (Exception error) when (IsEd2kShareError(error)) { }
        }

        async Task Publish()
        {
            while (true)
            {
                int visible = 0;
                var started = DateTimeOffset.UtcNow;
                var receipts = new List<Ed2kPublicationReceipt>();
                string outcome = "source-unconfirmed";
                try
                {
                    foreach (var share in shares)
                    {
                        lock (gate) MonitorEd2kSharing();
                        session.Token.ThrowIfCancellationRequested();
                        int confirmations = await Ed2kDiscovery.PublishKadFile(share, user, publicEndpoint, nodes,
                            route.OpenProtectedPeerDatagrams, session.Token);
                        if (confirmations > 0) visible++;
                        var receipt = new Ed2kPublicationReceipt(share.Name, share.Digest, "kad-forwarded",
                            confirmations > 0 ? "source-observed" : "source-unconfirmed", DateTimeOffset.UtcNow,
                            Endpoint: publicEndpoint.ToString(), ConfirmingNodes: confirmations);
                        receipts.Add(receipt);
                        lock (gate) ed2kShareStatus = ed2kShareStatus with
                        {
                            Publications = [.. ed2kShareStatus.Publications.Where(item => item.Digest != share.Digest), receipt],
                            KadVisibleFiles = visible, Detail = "Kad source reporting is ongoing"
                        };
                    }
                    outcome = visible > 0 ? "source-observed" : "source-unconfirmed";
                    lock (gate) ed2kShareStatus = ed2kShareStatus with
                    {
                        Detail = visible > 0 ? "Kad node delivers our reception port as a source" : "No Kad node reported our reception port"
                    };
                }
                catch
                {
                    outcome = session.IsCancellationRequested ? "cancelled" : "publication-failed";
                    throw;
                }
                finally
                {
                    RecordEd2kPublication(run, "kad-forwarded", started, outcome, shares.Length, receipts.ToArray(), publicEndpoint.ToString());
                }
                await Task.Delay(visible > 0 ? TimeSpan.FromHours(4) : TimeSpan.FromMinutes(15), session.Token);
                using var verify = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                verify.CancelAfter(TimeSpan.FromSeconds(25));
                if (!exit.Equals(await ForwardedPeerExit(route, verify.Token)))
                    throw new IOException(I18n.Diagnostic("The VPN output IP has changed. Restart Kad shares.", "2371fde6399e"));
            }
        }

        async Task AcceptPeers()
        {
            var active = new Dictionary<IPAddress, Task>();
            try
            {
                while (true)
                {
                    var socket = await listener.AcceptAsync(session.Token);
                    var peer = (socket.RemoteEndPoint as IPEndPoint)?.Address;
                    foreach (var finished in active.Where(entry => entry.Value.IsCompletedSuccessfully).Select(entry => entry.Key).ToArray())
                        active.Remove(finished);
                    if (peer is null || !IsPublicTrackerAddress(peer) || active.Count >= 8 || active.ContainsKey(peer))
                    {
                        socket.Dispose();
                        continue;
                    }
                    active.Add(peer, Serve(socket));
                }
            }
            finally
            {
                await session.CancelAsync();
                await Task.WhenAll(active.Values);
            }
        }

        async Task Serve(Socket socket)
        {
            using (socket)
            {
                try
                {
                    lock (gate)
                    {
                        MonitorEd2kSharing();
                        session.Token.ThrowIfCancellationRequested();
                        ed2kShareStatus = ed2kShareStatus with
                        {
                            IncomingPeerConnections = ed2kShareStatus.IncomingPeerConnections + 1
                        };
                    }
                    await using var wire = new NetworkStream(socket);
                    await Ed2kTransfer.Serve(wire, user, plan.Port,
                        digest => FindPublishedEd2kShare(shares, digest, session.Token),
                        pacer, name =>
                        {
                            lock (gate) ed2kShareStatus = ed2kShareStatus with { ActiveFile = name };
                        }, bytes =>
                        {
                            lock (gate) ed2kShareStatus = ed2kShareStatus with { Uploaded = ed2kShareStatus.Uploaded + bytes };
                        }, session.Token, queue: run.Queue, receipt: report => RecordEd2kUpload(run, "kad-forwarded", report),
                            handshakeVerified: () => RecordEd2kHandshake(callback: false));
                }
                catch (Exception error) when (IsEd2kShareError(error)) { }
            }
        }
    }

    private static async Task<IPAddress> ForwardedPeerExit(Transport route, CancellationToken token)
    {
        if (IPAddress.TryParse(await ReadIntakeExit(route, token), out var exit) &&
            exit.AddressFamily == AddressFamily.InterNetwork && IsPublicTrackerAddress(exit)) return exit;
        throw new IOException(I18n.Diagnostic("No public IPv4 output could be confirmed for the peer input.", "4e9dcaf106be"));
    }

    private async Task ConfirmForwardedPeerIngress(Socket listener, IPEndPoint endpoint, string observer,
        CancellationToken token, bool requireManagedVpn = false)
    {
        var (key, lease) = requireManagedVpn ? BorrowGnutellaObserver(observer) : BorrowAssignedRoute(observer);
        try
        {
            var route = await lease.Transport.WaitAsync(token);
            if (requireManagedVpn && !route.LauncherTransportAvailable)
                throw new IOException(I18n.Diagnostic("The cross-check requires an active, managed VPN route.", "bbec8ac76889"));
            var exit = await ForwardedPeerExit(route, token);
            if (exit.Equals(endpoint.Address))
                throw new IOException(I18n.Diagnostic("The counter-sample requires a different public IPv4 address.", "dd40600c874a"));
            await using var outbound = await route.OpenPeer(endpoint, token);
            byte[] challenge = RandomNumberGenerator.GetBytes(32);
            await outbound.WriteAsync(challenge, token);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                using var accepted = await listener.AcceptAsync(token);
                if (accepted.RemoteEndPoint is not IPEndPoint peer || !peer.Address.Equals(exit)) continue;
                await using var inbound = new NetworkStream(accepted);
                byte[] answer = new byte[challenge.Length];
                await inbound.ReadExactlyAsync(answer, token);
                if (CryptographicOperations.FixedTimeEquals(challenge, answer)) return;
            }
            throw new IOException(I18n.Diagnostic("The forwarded TCP port could not be confirmed via the second route.", "982d2f7ffa75"));
        }
        finally { Return(key, lease); }
    }
}
