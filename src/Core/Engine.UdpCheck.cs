using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record TorrentDatagramCheck(string ProfileId, bool UdpReachable, double Milliseconds, string Probe);

public sealed partial class Engine
{
    public async Task<TorrentDatagramCheck> CheckTorrentUdp(string id, CancellationToken token, string probe = "dns",
        string host = "1.1.1.1", int port = 53)
    {
        if (port is < 1 or > 65535 || Uri.CheckHostName(host) == UriHostNameType.Unknown || IsOnion(host) ||
            probe is not ("dns" or "dht" or "tracker"))
            throw new FormatException(I18n.Diagnostic("UDP test requires a valid host, port and test type.", "460c8653087f"));
        Lease lease;
        string key;
        lock (gate)
        {
            var profile = DownloadCandidates().FirstOrDefault(item => item?.Id == id);
            if (id == DirectRoute)
            {
                if (!DirectAllowed("torrent") || !TunnelUnderlayReady())
                    throw new IOException(I18n.Diagnostic("The test without an app tunnel requires a confirmed direct torrent release and the active adapter filter.", "2e9bdc25eee8"));
            }
            else if (profile is null || !TorrentLayersAllowed(state.Settings, profile) ||
                profile.Id != LauncherWindowsVpn && !Transport.ProfileSupportsTrackerUdp(profile))
                throw new IOException(I18n.Diagnostic("This profile is not available as a UDP-enabled download route.", "f020b3168ef4"));
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            timeout.CancelAfter(TimeSpan.FromSeconds(85));
            var transport = await lease.Transport.WaitAsync(timeout.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var datagrams = await transport.OpenTrackerDatagrams(host, port, timeout.Token);
                var ok = probe switch
                {
                    "dht" => await Torrent.PingDht(datagrams, timeout.Token),
                    "tracker" => (await Torrent.ConnectUdpTracker(datagrams, timeout.Token)).Length >= 16,
                    _ => await ProbeUdpDns(datagrams, timeout.Token)
                };
                return new(id, ok, timer.Elapsed.TotalMilliseconds, probe);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
            { return new(id, false, timer.Elapsed.TotalMilliseconds, probe); }
        }
        finally { Return(key, lease); }
    }

    private static async Task<bool> ProbeUdpDns(Transport.ITrackerDatagrams datagrams, CancellationToken token)
    {
        byte[] packet = [0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, .. "example"u8, 3, .. "com"u8, 0, 0, 1, 0, 1];
        RandomNumberGenerator.Fill(packet.AsSpan(0, 2));
        var answer = await datagrams.Exchange(packet, null, token);
        return answer.Length >= 12 && packet.AsSpan(0, 2).SequenceEqual(answer.AsSpan(0, 2)) &&
            (answer[2] & 0x80) != 0 && (answer[3] & 0x0f) == 0 && BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(6)) > 0;
    }
}
