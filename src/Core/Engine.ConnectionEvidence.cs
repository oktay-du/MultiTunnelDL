using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static ConnectionSource ClassifyPort(ConnectionSource row)
    {
        if(row.Reference || row.Direction!="Output")return row;
        return row.Role switch
        {
            "Own search and chat server" or "Data transfer of own releases" or "Dateifreigabe" or
            "Push return channel" or "Out-of-Band-Suchtreffer" or "Push file source on the job" =>
                row with{Direction="Receipt",PortScope=row.Role=="Push file source on the job"?"Peer":"Own"},
            "HTTP-Proxy" or "SAM-Router" or "SAM datagrams for DHT" or "SOCKS5 helpers" =>
                row with{Direction="Local",PortScope="Supporting services"},
            _ when row.Address.Equals("localhost",StringComparison.OrdinalIgnoreCase) ||
                IPAddress.TryParse(row.Address,out var ip) && IPAddress.IsLoopback(ip)
                =>row with{Direction="Local",PortScope="Supporting services"},
            _=>row
        };
    }

    private void AddConnectionEvidence(List<ConnectionSource> rows)
    {
        foreach (var entry in PeerIngressStatus())
            rows.Add(new(entry.Network, "Share", "VPN input", "—", "TCP", "MultiTunnelDL · Current reception",
                entry.Status) { Direction = "Receipt", PortScope = "Own", ConfirmedAt = entry.ConfirmedAt,
                    Problem = entry.ReceivingAllowed && entry.ConfirmedAt == null ? entry.Requirement : null });
        // Only already recorded observations. Neither DNS nor connection tests are part of rendering.
        foreach(var job in state.Jobs)
        {
            foreach(var run in (job.TorrentVerificationRuns??[]).OrderByDescending(v=>v.StartedAt).Take(1))
            {
                foreach(var source in run.WebSeeds)
                {
                    var row=FromUrl("BitTorrent",source.HttpSeed?"HTTP-Seed":"Webseed",source.Address.Split(" · #")[0],
                        "Multitunnel dl · Unit testing",$"{source.Pieces:N0} pieces · {source.Bytes:N0} Bytes",ConnectionRouteName(source.Route));
                    rows.Add(row with{RecordedAt=run.FinishedAt??run.StartedAt,
                        Problem=source.HashFailures+source.ReadFailures==0?null:$"{source.HashFailures} Hashfehler · {source.ReadFailures} Reading error"});
                }
                foreach(var t in run.Trackers)
                {
                    var row=FromUrl("BitTorrent","Tracker in the last run",t.Address.Split(" · #")[0],"MultiTunnelDL · Tracker history",
                        t.Peers is int peers?$"{peers} Peers":t.Attempted?"Without documented peer count":"Skipped",ConnectionRouteName(t.Route));
                    rows.Add(row with{RecordedAt=run.FinishedAt??run.StartedAt,
                        Problem=t.HttpStatus>=400?$"HTTP {t.HttpStatus}":t.ServerRetryAt is {} until?$"Waiting time until {until.LocalDateTime:g}":null});
                }
            }
            foreach(var run in (job.Ed2kVerificationRuns??[]).OrderByDescending(r=>r.FinishedAt).Take(1))
            foreach(var endpoint in run.Endpoints)
            {
                var row=IPEndPoint.TryParse(endpoint.Endpoint,out var peer)?
                    new ConnectionSource("eD2k","File source",peer.Address.ToString(),peer.Port.ToString(),"TCP","MultitunnelDL · Parts testing",
                        $"{endpoint.VerifiedParts} Parts · {endpoint.VerifiedBytes:N0} Bytes",run.Route):
                    FromUrl("eD2k","Dateispiegel",endpoint.Endpoint,"MultitunnelDL · Parts testing",$"{endpoint.VerifiedBytes:N0} Bytes",run.Route);
                rows.Add(row with{RecordedAt=run.FinishedAt});
            }
        }
        foreach(var entry in torrentIngressResults.Values.SelectMany(r=>r).Concat(torrentSeeds.Values.SelectMany(r=>r.Ingress.Values)))
        {
            bool overlay=entry.I2pListening||entry.I2pDestination!=null;
            var port=entry.ListeningPort??entry.LastConfirmedPort;
            rows.Add(new(overlay?"I2P BitTorrent":"BitTorrent","Peer input",overlay?"SAM":"VPN input",
                port?.ToString()??"—",overlay?"SAM/TCP":"TCP","MultiTunnelDL · Seeding",
                entry.Handshakes>0?$"{entry.Handshakes} Handshakes":"No handshakes are used",ConnectionRouteName(entry.Route))
                {Direction="Receipt",PortScope="Own",ConfirmedAt=entry.LastConfirmedAt});
        }
        if(state.Settings.TorrentIncomingPeers)
            rows.Add(new("BitTorrent","Incoming peers","VPN input","—","TCP","MultiTunnelDL · Settings",
                "Configured · without proof of receipt",ConnectionRouteName(state.Settings.TorrentIncomingRoute))
                {Direction="Receipt",PortScope="Own"});
        foreach(var round in state.Ed2kPublications.OrderByDescending(p=>p.FinishedAt).Take(20))
            if(round.Target!=null && IPEndPoint.TryParse(round.Target,out var remote))
                rows.Add(new("eD2k","Publication",remote.Address.ToString(),remote.Port.ToString(),"TCP",
                    "MultiTunnelDL · Release history",round.Outcome,round.RouteName){RecordedAt=round.FinishedAt});

        AddHelper("Media","FFmpeg",state.Settings.HlsFfmpegPath);
        AddHelper("Tunnel","sing-box",state.Settings.CorePath);
        AddHelper("Tunnel","Xray",state.Settings.XrayPath);
        void AddHelper(string net,string role,string? configured)=>rows.Add(new(net,role,"—","—","Process",
            "MultiTunnelDL · Tools",string.IsNullOrWhiteSpace(configured)?"Standard search · unchecked":"Path predefined · unchecked")
            {Direction="Local",PortScope="No port"});
    }
}
