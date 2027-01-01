using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public string ExportConnectionCatalog(string output)
    {
        string path = Path.GetFullPath(output);
        var rows = ConnectionSources();
        var privateHosts = rows.Where(row => row.Origin == "MultiTunnelDL · Profile")
            .Select(row => HostKey(row.Address)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (gate)
        {
            foreach (var profile in state.Profiles)
                if (profile.ExitAddress is { Length: > 0 } exitAddress)
                    privateHosts.Add(HostKey(exitAddress));
        }
        OfflineTestGuard.RequireLive();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                if (!IPAddress.IsLoopback(address.Address))
                    privateHosts.Add(HostKey(address.Address.ToString()));

        using var text = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(true));
        text.WriteLine("Network role Address Port Transport Origin Status Route towards Portart Data Status Confirmed Error");
        foreach (var row in rows.OrderBy(row => row.Network).ThenBy(row => row.Role).ThenBy(row => row.Address))
        {
            if (row.Origin is "MultiTunnelDL · Profile" or "MultiTunnelDL · Duration")
                continue;
            string address = HostKey(row.Address);
            if (privateHosts.Contains(address) ||
                row.Role is "Own search and chat server" or "Data transfer of own releases")
                address = "local or private endpoint";
            else
                address = row.Address;
            string[] columns = [row.Network, row.Role, address, row.Port, row.Transport, row.Origin, row.Status, "",
                row.Direction,row.PortScope,row.RecordedAt?.ToString("O")??"",row.ConfirmedAt?.ToString("O")??"",row.Problem??""];
            text.WriteLine(string.Join('\t', columns.Select(TsvCell)));
        }
        return path;

        static string HostKey(string value) => value.Trim('[', ']').Split('%')[0];

        static string TsvCell(string value)
        {
            string clean = value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            return clean.Length > 0 && clean[0] is '=' or '+' or '-' or '@' ? "'" + clean : clean;
        }
    }

    private void AddTransportSources(List<ConnectionSource> rows)
    {
        if (openNapServer?.Status() is { } openNap)
        {
            rows.Add(new("OpenNap / Napster", "Own search and chat server", openNap.Address, openNap.ServerPort.ToString(),
                "TCP", "MultiTunnelDL · OpenNap", "Listening"));
            rows.Add(new("OpenNap / Napster", "Data transfer of own releases", openNap.Address, openNap.DataPort.ToString(),
                "TCP", "MultiTunnelDL · OpenNap", $"{openNap.Shares.Length} Files released"));
        }
        if (state.Tor.StartWithApp || ownedTor is not null || state.Profiles.Any(profile => profile.Enabled && profile.Type == "tor"))
            rows.Add(new("Tor", "SOCKS5 helpers", "127.0.0.1", state.Tor.Port.ToString(),
                "TCP", "MultiTunnelDL · Tor", ownedTor is { HasExited: false } ? "Launched" : "Configured"));
        foreach (var profile in state.Profiles.Where(profile => profile.Enabled))
        {
            if (!profile.Type.Contains('/'))
            {
                rows.Add(FromUrl(profile.Type == "tor" ? "Tor" : "Proxy", "Profile end point", profile.Data,
                    "MultiTunnelDL · Profile", "Configured", profile.Name));
                continue;
            }
            try
            {
                if (profile.Type == Transport.ChainProfileType)
                {
                    foreach (var hop in Transport.ReadChain(profile)) AddProfile(hop, profile.Name + " → " + hop.Name);
                }
                else AddProfile(profile, profile.Name);
            }
            catch (Exception error) when (error is System.Text.Json.JsonException or FormatException or InvalidOperationException) { }
        }

        void AddProfile(Profile profile, string route)
        {
            if (!profile.Type.Contains('/'))
            {
                rows.Add(FromUrl("Proxy", "Chain end point", profile.Data, "MultiTunnelDL · Profile", "Configured", route));
                return;
            }
            var config = JsonNode.Parse(profile.Data);
            string type = profile.Type.Split('/')[^1];
            string transport = type is "wireguard" or "awg" or "hysteria2" or "hysteria" or "tuic" or "juicity" or "shadowquic"
                ? "UDP" : "Profile dependent";
            foreach (var node in Enumerate(config))
            {
                Add(node["server"], node["server_port"]);
                Add(node["address"], node["port"]);

                void Add(JsonNode? address, JsonNode? port)
                {
                    if (address is not JsonValue value || !value.TryGetValue<string>(out var host) ||
                        Uri.CheckHostName(host) == UriHostNameType.Unknown || port is not JsonValue number ||
                        !number.TryGetValue<int>(out var portNumber) || portNumber is < 1 or > 65535)
                        return;
                    rows.Add(new(profile.Type, "VPN-/Proxy-Server", host, portNumber.ToString(), transport,
                        "MultiTunnelDL · Profile", "Configured", route));
                }
            }
        }

        static IEnumerable<JsonObject> Enumerate(JsonNode? node)
        {
            if (node is JsonObject map)
            {
                yield return map;
                foreach (var property in map)
                    foreach (var child in Enumerate(property.Value)) yield return child;
            }
            else if (node is JsonArray list)
                foreach (var item in list)
                    foreach (var child in Enumerate(item)) yield return child;
        }
    }
}
