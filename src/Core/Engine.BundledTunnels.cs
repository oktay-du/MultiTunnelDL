using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record BundledTunnelList(string Name, string Landing, string[] Nodes, string? Audience = null);

    public int ImportBundledTunnels(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 384 * 1024) return 0;
        var payload = File.ReadAllBytes(path);
        var fingerprint = "all-audiences:" + Convert.ToHexString(SHA256.HashData(payload));
        lock (gate)
        {
            if (state.BundledTunnelFingerprint == fingerprint) return 0;
            var feeds = JsonSerializer.Deserialize<BundledTunnelList[]>(payload, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            int added = 0;
            foreach (var feed in (feeds ?? []).Take(20))
            {
                if (feed.Name is not { Length: > 0 and <= 80 } || feed.Nodes is null) continue;
                var audience = feed.Audience ?? (feed.Name.StartsWith("MahsaNet · Iran", StringComparison.Ordinal) ? "ir" : null);
                added += Import([(string.Join('\n', feed.Nodes.Take(20)), "release.txt")], enabled: true,
                    sourceName: feed.Name, sourceRegion: audience).Added;
                foreach (var profile in state.Profiles.Where(profile => profile.SourceName == feed.Name))
                {
                    profile.SourceRegion ??= audience;
                    if (!RegionAllows(profile) && (profile.Enabled || profile.TorrentOnly))
                    {
                        profile.Enabled = false;
                        profile.TorrentOnly = false;
                        profile.DisabledByRegion = true;
                        StopProfileTraffic(profile);
                        if (profile.Id == state.Settings.LauncherVpnProfile) ResetLauncher();
                    }
                }
            }
            state.BundledTunnelFingerprint = fingerprint;
            Storage.Save(state);
            return added;
        }
    }
}
