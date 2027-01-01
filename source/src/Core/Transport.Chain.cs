using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal const string ChainProfileType = "chain/ordered";

    internal static bool ChainStage(Profile profile) => profile.Type is "upstream/psiphon" or
        "sing-box/wireguard" or "sing-box/hysteria" or "sing-box/hysteria2" or "sing-box/tuic" or
        "sing-box/vless" or "sing-box/vmess" or "sing-box/trojan" or "sing-box/shadowsocks" or
        "sing-box/anytls" or "sing-box/ssh";

    private static bool NeedsUdpUnderlay(Profile profile) => profile.Type is
        "sing-box/wireguard" or "sing-box/hysteria" or "sing-box/hysteria2" or "sing-box/tuic";

    internal static Profile[] ReadChain(Profile chain)
    {
        var stages = JsonSerializer.Deserialize<Profile[]>(chain.Data, Storage.Json);
        if (stages is null) throw new FormatException(I18n.Diagnostic("Empty tunnel chain.", "245458dd28e4"));
        ValidateChain(stages);
        return stages;
    }

    internal static void ValidateChain(Profile[] stages)
    {
        if (stages.Length is < 2 or > 4 || stages.Select(stage => stage.Id).Distinct().Count() != stages.Length ||
            stages.Any(stage => !ChainStage(stage)))
            throw new FormatException(I18n.Diagnostic("The chain requires two to four different compatible profiles.", "96af8215ab92"));
        for (int index = 1; index < stages.Length; index++)
        {
            var previous = stages[index - 1];
            if (NeedsUdpUnderlay(stages[index]) && previous.Type is "upstream/psiphon" or "sing-box/ssh" or "sing-box/anytls")
                throw new FormatException($"{stages[index].Name} {I18n.Diagnostic("Between Psiphon and WireGuard-WARP can mediate a VLESS/VMess TCP profile with XUDP.", "e8b4ff7ec77c")}");
            if (NeedsUdpUnderlay(stages[index]) && index >= 2 && stages[index - 2].Type == "upstream/psiphon" && !IsTcpXudpBridge(previous))
                throw new FormatException($"{previous.Name} {I18n.Diagnostic("must be configured as a TCP proxy with XUDP to carry UDP through psiphon.", "cc77040c819e")}");
        }
    }

    internal static bool IsTcpXudpBridge(Profile profile)
    {
        if (profile.Type is not ("sing-box/vless" or "sing-box/vmess")) return false;
        try
        {
            var entry = JsonNode.Parse(profile.Data)?.AsObject();
            return entry?["packet_encoding"]?.ToString() == "xudp" &&
                entry["transport"]?["type"]?.ToString() is null or "ws" or "http" or "grpc" or "httpupgrade";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return false; }
    }

    internal static async Task<Transport> OpenChain(Profile chain, string corePath, string toolsPath,
        IReadOnlyDictionary<string, string> endpoints, string dnsAddress, string dnsName, CancellationToken token,
        Engine.TunnelStartApproval approval)
    {
        var checkStart = RequireTunnelStartApproval(chain, approval);
        var stages = ReadChain(chain);
        Transport? current = null;
        try
        {
            for (int index = 0; index < stages.Length;)
            {
                var previous = current;
                var previousProxy = previous?.LocalChainProxy();
                Action? cleanup = previous is null ? null : previous.Dispose;
                if (stages[index].Type == "upstream/psiphon")
                {
                    current = await OpenUpstream(stages[index++], toolsPath, endpoints, dnsAddress, dnsName, token,
                        checkStart, previousProxy, cleanup);
                    continue;
                }

                int start = index;
                while (index < stages.Length && stages[index].Type != "upstream/psiphon") index++;
                var group = stages[start..index];
                current = await OpenCore(CorePath(corePath), false,
                    (port, password) => BuildChainCore(group, previousProxy, endpoints, dnsAddress, dnsName, port, password),
                    token, checkStart, cleanup, nativeDatagrams: index == stages.Length && NativeDatagramsAllowed(chain));
            }
            return current ?? throw new IOException(I18n.Diagnostic("The tunnel chain is empty.", "3548d1073d36"));
        }
        catch { current?.Dispose(); throw; }
    }

    private Uri LocalChainProxy()
    {
        if (proxy is null || proxyIp is null || !IPAddress.IsLoopback(proxyIp))
            throw new IOException(I18n.Diagnostic("The previous stage does not have a local tunnel connection.", "40f0ecf72bde"));
        var address = new UriBuilder(proxy);
        if (credential is not null)
        {
            address.UserName = credential.UserName;
            address.Password = credential.Password;
        }
        return address.Uri;
    }

    internal static string BuildChainCore(Profile[] stages, Uri? relay, IReadOnlyDictionary<string, string> endpoints,
        string dnsAddress, string dnsName, int port, string password, bool relayDatagrams = false)
    {
        stages = [.. stages];
        LimitWireGuardPathMtu(stages, 0);
        JsonArray relayOutbounds = [], relayEndpoints = [];
        string? previous = null;
        if (relay is not null)
        {
            if (relay.Scheme != "socks5" || relay.Host != "127.0.0.1")
                throw new IOException(I18n.Diagnostic("sing-box requires a local SOCKS5 proxy for this chain.", "b65f27bbcb25"));
            previous = "prior-core";
            var outbound = new JsonObject { ["type"] = "socks", ["tag"] = previous,
                ["server"] = relay.Host, ["server_port"] = relay.Port, ["version"] = "5" };
            var login = relay.UserInfo.Split(':', 2);
            if (login.Length == 2)
            {
                outbound["username"] = Uri.UnescapeDataString(login[0]);
                outbound["password"] = Uri.UnescapeDataString(login[1]);
            }
            if (relayDatagrams) outbound["udp_over_tcp"] = true;
            else outbound["network"] = "tcp";
            relayOutbounds.Add(outbound);
        }
        for (int index = 0; index < stages.Length; index++)
        {
            var stage = stages[index];
            var config = PrepareCore(stage, endpoints);
            if (previous is not null) config["detour"] = previous;
            if (index == stages.Length - 1)
            {
                config["tag"] = "tunnel";
                return BuildConfig(stage, config, port, password, dnsAddress, dnsName, relayOutbounds, relayEndpoints);
            }
            previous = $"hop-{index + 1}";
            config["tag"] = previous;
            (IsEndpoint(stage) ? relayEndpoints : relayOutbounds).Add(config);
        }
        throw new IOException(I18n.Diagnostic("There is no sing-box level.", "937140409bee"));
    }
}
