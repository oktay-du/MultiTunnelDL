using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public object PreviewWindowsAppTunnel()
    {
        lock (gate)
        {
            var routes = IndividualWindowsAppRoutes();
            return new
            {
                configuration = BuildWindowsAppTunnel(routes, routes.Where(route => AssignedUdpAvailable(route.ProfileId))
                    .Select(route => route.Id).ToHashSet(StringComparer.Ordinal), state.Settings.TunnelDnsAddress),
                adapterRoutingEnabled = false,
                windowsKillSwitchVerified = false,
                systemDnsPerExecutable = false,
                status = "Configuration Preview. The Windows adapter and firewall are not changed."
            };
        }
    }

    internal static JsonElement BuildWindowsAppTunnel(AppRoute[] assignments, IReadOnlySet<string>? udpRoutes = null,
        string? directDnsResolver = null)
    {
        const string inbound = "desktop-tun";
        List<object> rules = [];
        var outbounds = assignments.Select(assignment => new
        {
            type = "socks",
            tag = "app-" + assignment.Id,
            server = "127.0.0.1",
            server_port = assignment.Port,
            version = "5"
        }).ToArray();
        if (System.Net.IPAddress.TryParse(directDnsResolver, out var resolver))
        {
            for (int index = 0; index < assignments.Length; index++)
            {
                var assignment = assignments[index];
                rules.Add(new { inbound, process_path_regex = ProcessPath(assignment),
                    network = AllowedNetworks(assignment), port = 53, action = "route",
                    outbound = outbounds[index].tag, override_address = resolver.ToString() });
            }
        }
        rules.Add(new { inbound, port = new[] { 53, 853 }, action = "reject" });
        for (int index = 0; index < assignments.Length; index++)
        {
            var assignment = assignments[index];
            rules.Add(new { inbound, process_path_regex = ProcessPath(assignment), network = AllowedNetworks(assignment),
                action = "route", outbound = outbounds[index].tag });
        }
        rules.Add(new { inbound, action = "reject" });
        return JsonSerializer.SerializeToElement(new
        {
            inbounds = new[] { new
            {
                type = "tun",
                tag = inbound,
                interface_name = "MultiTunnelDL Apps",
                address = new[] { "198.18.247.1/30", "fd73:8cea:9981:247::1/126" },
                auto_route = false,
                dns_mode = "disabled"
            } },
            outbounds,
            route = new { find_process = true, rules }
        });

        static string ProcessPath(AppRoute assignment) => "(?i)^" + Regex.Escape(assignment.Executable) + "$";
        string[] AllowedNetworks(AppRoute assignment) => udpRoutes?.Contains(assignment.Id) == true ? ["tcp", "udp"] : ["tcp"];
    }

}
