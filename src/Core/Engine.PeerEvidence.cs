namespace MultiTunnelDL.Core;

// Snapshot only. No adapter enumeration, socket, VPN probe or reading saved routes from disk.
public sealed record PeerIngress(string Network, bool DownloadAllowed, bool ReceivingAllowed,
    bool Transferring, bool Listening, bool CallbackVerified, DateTimeOffset? ConfirmedAt,
    string Status, string Requirement)
{
    internal static PeerIngress Assess(string network, bool download, bool receive, bool activeDownload,
        bool listening, bool callback, DateTimeOffset? proof, string requirement)
    {
        bool active = download && activeDownload;
        listening &= receive;
        callback &= listening;
        if (!listening) proof=null;
        var outgoing = !download ? "Download blocked" : active ? "Download possible" : "Download allowed, unchecked";
        var incoming = !receive ? "Reception blocked" : proof != null ? "Receipt confirmed" :
            callback ? "Reconnection confirmed, direct entrance open" :
            listening ? "Entrance unchecked" : "Entrance missing";
        return new(network, download, receive, active, listening, callback, proof,
            outgoing + " · " + incoming, requirement);
    }
}

public sealed partial class Engine
{
    public PeerIngress[] PeerIngressStatus()
    {
        lock (gate)
        {
            var s = state.Settings;
            bool Active(string kind) => state.Jobs.Any(j => j.Kind == kind && j.Status == "Downloading" &&
                j.Bytes > 0 && j.BytesPerSecond > 0 && running.TryGetValue(j.Id, out var transfer) && !transfer.Cancellation.IsCancellationRequested);
            var ed = ed2kShareStatus;
            bool eLive = ed2kShareRun is { Stop.IsCancellationRequested:false } && ed.Running;
            bool kad = eLive && ed2kShareRun?.KadNodes != null;
            bool callback = eLive && ed2kShareRun?.Servers != null;
            var gn = gnutellaSharingStatus;
            var incoming = Ed2kAccess.CanReceive(s);
            bool downloading = Active("ed2k");
            return [
                PeerIngress.Assess("eD2k", Ed2kAccess.CanDownload(s), incoming, downloading,
                    eLive && !kad && (ed.Endpoint != null || ed.VerifiedPeerHandshakes > 0 || ed.LowId != null),
                    callback && ed.VerifiedCallbackHandshakes > 0, !kad && !callback ? ed.IngressConfirmedAt : null,
                    "An incoming peer must complete the handshake. LowID allows separate back connections."),
                PeerIngress.Assess("Kad", Ed2kAccess.CanDownload(s), incoming, downloading,
                    kad && ed.Endpoint != null, false, ed.IngressConfirmedAt,
                    "eD2k file retrieval and Kad message are separate. Kad requires Windows VPN, protected UDP, a forwarded TCP port, and a second check route."),
                PeerIngress.Assess("Gnutella", s.GnutellaEnabled, s.GnutellaEnabled, Active("gnutella"),
                    gnutellaSharing is {Stop.IsCancellationRequested:false} && gn.Phase == "serving" && gn.Endpoint != null,
                    false, gn.IngressConfirmedAt,
                    "Sharing requires a forwarded Windows VPN port and an independent counter-test.")
            ];
        }
    }
}
