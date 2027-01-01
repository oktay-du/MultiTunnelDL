using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    private bool appRelayed;
    internal bool UsesAppVpnFallback => AppBootstrapAdapter is not null || relay?.AppBootstrapAdapter is not null || appRelayed;

    internal static bool CanRelayThroughAppVpn(Profile profile, Profile launcher)
    {
        try
        {
            return profile.Type is "http" or "https" or "socks5" ||
                (profile.Type == ChainProfileType || ChainStage(profile)) &&
                AppRelayStages(profile, launcher).All(stage => stage.Type.StartsWith("sing-box/", StringComparison.Ordinal));
        }
        catch (Exception error) when (error is FormatException or JsonException) { return false; }
    }

    internal static Profile[] AppRelayStages(Profile profile, Profile launcher)
    {
        var stages = profile.Type == ChainProfileType ? ReadChain(profile) : [profile];
        var parent = launcher.Type == ChainProfileType ? ReadChain(launcher) : [launcher];
        // A second copy of the same WireGuard peer can make the server switch between both tunnels.
        var remaining = stages.SkipWhile(AlreadyConnected).ToArray();
        if (remaining.Length == 0 || remaining.Any(AlreadyConnected))
            throw new FormatException(I18n.Diagnostic("The route would rebuild an active WireGuard stage of the app VPN.", "e732fda8bd2c"));
        return remaining;

        bool AlreadyConnected(Profile stage) => stage.Type == "sing-box/wireguard" &&
            parent.Any(hop => hop.Type == stage.Type && (hop.Id == stage.Id || hop.Data == stage.Data));
    }

    internal static async Task<Transport> OpenThroughAppVpn(Profile profile, Profile launcher, string core, Transport appVpn,
        IReadOnlyDictionary<string, string> endpoints, string dnsAddress, string dnsName, CancellationToken token,
        Action releaseAppVpn)
    {
        if (appVpn.AppBootstrapAdapter is not { Length: > 0 } adapter || !CanRelayThroughAppVpn(profile, launcher))
            throw new IOException(I18n.Diagnostic("This connection requires an app VPN replacement suitable for the profile.", "e3068d01e2c8"));
        CheckRelay();
        if (profile.Type is "http" or "https" or "socks5")
            return await Open(profile, core, endpoints, token, appVpn, releaseAppVpn, dnsAddress, dnsName);

        var stages = AppRelayStages(profile, launcher);
        bool datagrams = appVpn.nativeDatagramStream;
        if (!datagrams && NativeUdpNeedsDatagramUnderlay(stages[0]))
            throw new IOException(I18n.Diagnostic("The first stage requires UDP via the app VPN.", "d32a8c02aa19"));
        if (appVpn.proxy is not { } proxy || appVpn.proxyIp is not { } address || !IPAddress.IsLoopback(address) ||
            appVpn.credential is not { } credential)
            throw new IOException(I18n.Diagnostic("The app VPN does not report an authenticated local relay port.", "51e42ad96d18"));
        var relay = new UriBuilder("socks5", proxy.Host, proxy.Port)
            { UserName = credential.UserName, Password = credential.Password }.Uri;
        var transport = await OpenCore(CorePath(core), false,
            (port, password) => BuildChainCore(stages, relay, endpoints, dnsAddress, dnsName, port, password, datagrams),
            token, CheckRelay, releaseAppVpn, nativeDatagrams: NativeDatagramsAllowed(profile));
        transport.appRelayed = true;
        return transport;

        void CheckRelay()
        {
            if (!appVpn.LauncherTransportAvailable) throw new IOException(I18n.Diagnostic("The app VPN relay is no longer active.", "f9b61a83b19a"));
            RequireRecoveryAdapter(adapter, appBootstrap: true);
        }
    }
}
