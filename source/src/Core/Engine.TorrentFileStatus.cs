using System.Net;

namespace MultiTunnelDL.Core;

public sealed record TorrentFileStatus(string Path, long Size, long Verified, string Status, string? Peer, string? Route);
public sealed record TorrentPeerStatus(string Endpoint, string Route, long VerifiedBytes, DateTimeOffset LastSeen,
    string? PeerId = null, bool Connected = false, bool Choked = false, bool SupportsExtensions = false, bool PeerExchange = false,
    string? RouteId = null, string Transport = "TCP", int VerifiedPieces = 0, string? Discovery = null);

public sealed partial class Engine
{
    public TorrentPeerStatus[] TorrentPeerStatuses(string id)
    {
        lock (gate)
        {
            _ = TorrentInspectionTask(id);
            if (!running.TryGetValue(id, out var transfer)) return [];
            return transfer.TorrentPeers.Values.Select(entry => entry with
                { Route = TorrentRouteName(entry.RouteId ?? entry.Route) })
                .OrderByDescending(entry => entry.Connected).ThenByDescending(entry => entry.VerifiedBytes).ToArray();
        }
    }

    private static string TorrentPeerRoute(Transfer transfer, bool primary) =>
        (primary ? transfer.LogProfileId ?? transfer.ProfileId : transfer.SecondaryProfileId) ?? "";

    private DownloadItem TorrentInspectionTask(string id) =>
        state.Jobs.Find(job => job.Id == id && job.Kind is ("torrent" or I2pTorrentKind))
            ?? throw new FormatException(I18n.Diagnostic("Torrent order is missing.", "0105ecda2210"));

    private static void RecordTorrentPeer(Transfer transfer, IPEndPoint endpoint, string route, int bytes,
        Torrent.PeerConnection? connection = null, bool verifiedPiece = false) =>
        RecordTorrentPeer(transfer, endpoint.ToString(), route, bytes, connection, verifiedPiece);

    private static void RecordTorrentPeer(Transfer transfer, string address, string route, int bytes,
        Torrent.PeerConnection? connection = null, bool verifiedPiece = false, bool sam = false)
    {
        var key = (address, route);
        if (!transfer.TorrentPeers.TryGetValue(key, out var entry))
        {
            if (transfer.TorrentPeers.Count >= 512) return;
            entry = new(address, route, 0, DateTimeOffset.UtcNow, RouteId: route);
        }
        transfer.TorrentPeers[key] = entry with
        {
            VerifiedBytes = entry.VerifiedBytes + bytes,
            VerifiedPieces = entry.VerifiedPieces + (verifiedPiece ? 1 : 0),
            LastSeen = DateTimeOffset.UtcNow,
            PeerId = connection?.Id ?? entry.PeerId,
            Connected = connection?.Connected ?? entry.Connected,
            Choked = connection?.Choked ?? entry.Choked,
            SupportsExtensions = connection?.ExtensionProtocol ?? entry.SupportsExtensions,
            PeerExchange = connection?.PeerExchange ?? entry.PeerExchange,
            Discovery = connection?.Discovery ?? entry.Discovery,
            Transport = sam ? "SAM" : connection is { } value ? value.Utp ? "µTP" : "TCP" : entry.Transport
        };
    }

    private void RecordTorrentFile(Transfer transfer, string file, int bytes, bool primary, string peer)
    {
        lock (gate)
        {
            long previous = transfer.TorrentFiles.GetValueOrDefault(file).Bytes;
            string route = peer == Torrent.LocalPieceSource ? "" : TorrentPeerRoute(transfer, primary);
            transfer.TorrentFiles[file] = (previous + bytes, peer, route);
            if (transfer.ProfileId == I2pTorrentRoute && peer == Torrent.LocalPieceSource)
                transfer.TorrentDiagnostics.I2pReusedBytes += bytes;
            if (route == I2pTorrentRoute)
                RecordTorrentPeer(transfer, peer, route, bytes, sam: true);
            else if (IPEndPoint.TryParse(peer, out var address))
                RecordTorrentPeer(transfer, address, route, bytes);
        }
    }

    public TorrentFileStatus[] TorrentFileStatuses(string id)
    {
        lock (gate)
        {
            var job = TorrentInspectionTask(id);
            var metadata = job.KnownTorrentFiles;
            if (metadata is null && TorrentBytes(job) is { } bytes)
                metadata = job.KnownTorrentFiles = Torrent.LocalMetadata(bytes, job.TorrentPreferV2 || Torrent.PrefersV2(job.Url)).FileList;
            if (metadata is null) return [];
            var transfer = running.GetValueOrDefault(id);
            var selection = job.TorrentSelection?.Indices.ToHashSet();
            return metadata.Files.Select(file =>
            {
                var live = transfer?.TorrentFiles.GetValueOrDefault(file.Path);
                bool included = selection is null || selection.Contains(file.Index);
                long verified = included && job.Status == "Finished" ? file.Length : live?.Bytes ?? 0;
                var status = !included ? "Voted out of vote" : job.Status == "Finished" || verified > 0 && verified >= file.Length ? "Finished" :
                    verified > 0 ? "Parts tested" : "Waiting";
                string? route = live?.Route is { Length: > 0 } routeId ? TorrentRouteName(routeId) : null;
                return new TorrentFileStatus(file.Path, file.Length, verified, status, live?.Peer, route);
            }).ToArray();
        }
    }
}
