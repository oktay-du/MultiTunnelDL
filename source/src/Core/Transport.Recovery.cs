using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal static bool CanRecover(Profile profile) =>
        profile.Type is "xray/vless" or "xray/vmess" or "xray/trojan" or "xray/shadowsocks" or "sing-box/wireguard";

    internal static bool CanBootstrapAppVpn(Profile profile)
    {
        if (profile.Type == "sing-box/wireguard") return true;
        if (profile.Type != ChainProfileType) return false;
        try
        {
            var stages = ReadChain(profile);
            return stages[0].Type == "sing-box/wireguard" &&
                stages.All(stage => stage.Type.StartsWith("sing-box/", StringComparison.Ordinal));
        }
        catch (Exception error) when (error is FormatException or JsonException) { return false; }
    }

    internal static Task<Transport> OpenAppBootstrap(Profile profile, string core, string adapter,
        IReadOnlyDictionary<string, string> endpoints, string dnsAddress, string dnsName,
        CancellationToken owner, CancellationToken start)
    {
        if (!CanBootstrapAppVpn(profile)) throw new FormatException(I18n.Diagnostic("The app VPN replacement requires WireGuard as a first stage.", "4a0f299267dd"));
        RequireRecoveryAdapter(adapter, appBootstrap: true);
        return OpenWireGuardRecovery(profile, core, adapter, endpoints, owner, start, true, dnsAddress, dnsName);
    }

    internal static bool CanRecoverWithByeDpi(Profile profile)
    {
        if (!CanRecover(profile) || profile.Type == "sing-box/wireguard") return false;
        try
        {
            var stream = JsonNode.Parse(profile.Data)?["streamSettings"];
            return stream?["security"]?.ToString() == "tls" &&
                stream["network"]?.ToString() is null or "" or "tcp" or "raw" or "ws" or "grpc" or "httpupgrade";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return false; }
    }

    internal static async Task<Transport> OpenRecovery(Profile profile, string core, string adapter,
        IReadOnlyDictionary<string, string> endpointMap, CancellationToken owner, CancellationToken start, bool byeDpi = false)
    {
        RequireRecoveryAdapter(adapter, appBootstrap: false);
        if (byeDpi && !CanRecoverWithByeDpi(profile))
            throw new FormatException(I18n.Diagnostic("ByeDPI in the connection fixer requires an Xray profile with TLS over TCP.", "87e329759692"));
        if (profile.Type == "sing-box/wireguard")
            return await OpenWireGuardRecovery(profile, core, adapter, endpointMap, owner, start);
        if (!CanRecover(profile)) throw new FormatException(I18n.Diagnostic("The bound start supports encrypted TCP Xray profiles.", "877817ca1efa"));
        var input = JsonNode.Parse(profile.Data)!.AsObject();
        var protocol = input["protocol"]?.ToString();
        string list = protocol is "vless" or "vmess" ? "vnext" : "servers";
        if (input["settings"]?[list] is not JsonArray { Count: 1 } source || source[0] is not JsonObject original ||
            original["address"]?.GetValue<string>() is not { Length: > 0 } host ||
            !int.TryParse(original["port"]?.ToString(), out int remotePort) || remotePort is < 1 or > 65535)
            throw new FormatException(I18n.Diagnostic("The start profile needs exactly one valid server.", "ecd6c4a09a18"));
        var network = input["streamSettings"]?["network"]?.ToString();
        if (network is not (null or "" or "tcp" or "raw" or "ws" or "grpc" or "httpupgrade"))
            throw new FormatException(I18n.Diagnostic("The transport of the profile requires a different starting path.", "04444cae08b3"));
        var underlay = OpenWindowsAdapter(adapter, false, useAdapterDns: true);
        RecoveryBridge? bridge = null;
        try
        {
            IPAddress[] addresses;
            if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) addresses = [literal];
            else if (endpointMap.TryGetValue(host, out var stored) && IPAddress.TryParse(stored, out var mapped)) addresses = [mapped];
            else addresses = await underlay.windowsVpn!.Resolve(host, start);
            var target = underlay.windowsVpn!.SupportedAddresses(addresses).FirstOrDefault(Engine.IsPublicTrackerAddress) ??
                throw new IOException(I18n.Diagnostic("The reconnection endpoint needs a public IP that the selected adapter supports.", "4abdf18790bf"));
            var map = new Dictionary<string, string>(endpointMap, StringComparer.OrdinalIgnoreCase) { [host] = target.ToString() };
            var prepared = PrepareCore(profile, map);
            var server = prepared["settings"]![list]![0]!.AsObject();
            bridge = byeDpi
                ? await OpenByeDpiRecoveryBridge(ByeDpiBinary, underlay, target, remotePort, owner, start)
                : new RecoveryBridge(underlay, target, remotePort, owner);
            server["address"] = "127.0.0.1";
            server["port"] = bridge.Port;
            return await OpenCore(XrayPath(core), true, (port, password) => BuildXrayConfig(prepared, port, password),
                start, () => RequireRecoveryAdapter(adapter, appBootstrap: false), bridge.Dispose);
        }
        catch
        {
            if (bridge is not null) bridge.Dispose();
            else underlay.Dispose();
            throw;
        }
    }

    internal static async Task<RecoveryBridge> OpenByeDpiRecoveryBridge(string executable, Transport underlay,
        IPAddress target, int port, CancellationToken owner, CancellationToken start)
    {
        // The helper rewrites TLS records on loopback. Only the existing adapter-bound bridge dials the server.
        var network = new RecoveryBridge(underlay, target, port, owner);
        Transport? helper = null;
        try
        {
            helper = await OpenByeDpi(executable, IPAddress.Loopback, start, splitBeforeExtensions: true);
            return new RecoveryBridge(helper, IPAddress.Loopback, network.Port, owner, network.Dispose);
        }
        catch
        {
            try { helper?.Dispose(); }
            finally { network.Dispose(); }
            throw;
        }
    }

    private static async Task<Transport> OpenWireGuardRecovery(Profile profile, string core, string adapter,
        IReadOnlyDictionary<string, string> endpointMap, CancellationToken owner, CancellationToken start,
        bool pinnedOnly = false, string dnsAddress = "1.1.1.1", string dnsName = "")
    {
        var stages = profile.Type == ChainProfileType ? ReadChain(profile) : [profile];
        var first = stages[0];
        var input = JsonNode.Parse(first.Data)!.AsObject();
        if (input["system"]?.GetValue<bool>() == true || input["peers"] is not JsonArray { Count: 1 } source ||
            source[0] is not JsonObject peer || peer["address"]?.ToString() is not { Length: > 0 } host ||
            !int.TryParse(peer["port"]?.ToString(), out int remotePort) || remotePort is < 1 or > 65535)
            throw new FormatException(I18n.Diagnostic("WireGuard reconnection requires exactly one peer in the userspace.", "1292fc23b769"));
        using var underlay = OpenWindowsAdapter(adapter, false, useAdapterDns: !pinnedOnly);
        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) addresses = [literal];
        else if (endpointMap.TryGetValue(host, out var stored) && IPAddress.TryParse(stored, out var mapped)) addresses = [mapped];
        else if (pinnedOnly) throw new IOException(I18n.Diagnostic("For the app VPN replacement, the numerical IP of the first tunnel stage is missing.", "24f144589cd4"));
        else addresses = await underlay.windowsVpn!.Resolve(host, start);
        var target = underlay.windowsVpn!.SupportedAddresses(addresses).FirstOrDefault(Engine.IsPublicTrackerAddress) ??
            throw new IOException(I18n.Diagnostic("The WireGuard endpoint needs a public IP that the selected adapter supports.", "ff0364fa1570"));
        var map = new Dictionary<string, string>(endpointMap, StringComparer.OrdinalIgnoreCase) { [host] = target.ToString() };
        LimitWireGuardPathMtu(stages, underlay.windowsVpn.InterfaceMtu(target.AddressFamily));
        first = stages[0];
        var prepared = PrepareCore(first, map);
        var server = prepared["peers"]![0]!.AsObject();
        OfflineTestGuard.RequireLive();
        var remote = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            underlay.windowsVpn!.Bind(remote, target);
            remote.Connect(new IPEndPoint(target, remotePort));
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(start, owner);
            OfflineTestGuard.RequireLive();
            var local = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            local.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var life = CancellationTokenSource.CreateLinkedTokenSource(owner);
            int cleaned = 0;
            var loop = ForwardVpnPackets(local, remote, life);
            server["address"] = "127.0.0.1";
            server["port"] = ((IPEndPoint)local.LocalEndPoint!).Port;
            try
            {
                stages[0] = first with { Data = prepared.ToJsonString() };
                return await OpenCore(CorePath(core), false, (port, password) => stages.Length == 1
                    ? BuildConfig(first, prepared, port, password, dnsAddress, dnsName)
                    : BuildChainCore(stages, null, map, dnsAddress, dnsName, port, password),
                    startup.Token, () => RequireRecoveryAdapter(adapter, appBootstrap: pinnedOnly), Cleanup,
                    nativeDatagrams: NativeDatagramsAllowed(profile));
            }
            catch { Cleanup(); throw; }

            void Cleanup()
            {
                if (Interlocked.Exchange(ref cleaned, 1) != 0) return;
                life.Cancel();
                _ = loop.ContinueWith(_ => life.Dispose(), TaskScheduler.Default);
            }
        }
        catch { remote.Dispose(); throw; }
    }

    private static void RequireRecoveryAdapter(string adapter, bool appBootstrap)
    {
        bool available = appBootstrap
            ? string.Equals(Engine.SelectAppBootstrapAdapter(HostVpn.Status())?.Id, adapter, StringComparison.OrdinalIgnoreCase)
            : HostVpn.AvailableAdapters().Any(candidate => candidate.Id.Equals(adapter, StringComparison.OrdinalIgnoreCase) &&
                Engine.RecoveryAdapter(candidate));
        if (!available) throw new IOException(I18n.Diagnostic("The selected start adapter is no longer available.", "20d10395cf5e"));
    }

    internal static void LimitWireGuardPathMtu(Profile[] stages, int pathMtu)
    {
        const int defaultMtu = 1408;
        // Leave space for WireGuard, UDP and an outer IPv6 header at every nested hop.
        const int overhead = 80;
        for (int index = 0; index < stages.Length; index++)
        {
            var stage = stages[index];
            if (stage.Type != "sing-box/wireguard")
            {
                pathMtu = 0;
                continue;
            }
            var config = JsonNode.Parse(stage.Data)!.AsObject();
            int configured = config["mtu"]?.GetValue<int>() ?? 0;
            if (configured < 0) return;
            int current = configured == 0 ? defaultMtu : configured;
            int minimum = config["address"] is JsonArray addresses &&
                addresses.Any(address => address?.ToString().Contains(':') == true) ? 1280 : 576;
            int mtu = pathMtu > 0 ? Math.Min(current, Math.Max(minimum, pathMtu - overhead)) : current;
            if (mtu < current)
            {
                config["mtu"] = mtu;
                stages[index] = stage with { Data = config.ToJsonString() };
            }
            pathMtu = mtu;
        }
    }

    private static async Task ForwardVpnPackets(Socket local, Socket upstream, CancellationTokenSource life)
    {
        using (local)
        using (upstream)
        {
            var token = life.Token;
            try
            {
                byte[] request = new byte[65536], response = new byte[65536];
                var initial = await local.ReceiveFromAsync(request, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), token);
                await upstream.SendAsync(request.AsMemory(0, initial.ReceivedBytes), SocketFlags.None, token);
                await Task.WhenAll(Forward(), Receive());

                async Task Forward()
                {
                    try
                    {
                        while (!token.IsCancellationRequested)
                        {
                            var packet = await local.ReceiveFromAsync(request, SocketFlags.None, initial.RemoteEndPoint, token);
                            if (packet.RemoteEndPoint.Equals(initial.RemoteEndPoint))
                                await upstream.SendAsync(request.AsMemory(0, packet.ReceivedBytes), SocketFlags.None, token);
                        }
                    }
                    catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException) { life.Cancel(); }
                }
                async Task Receive()
                {
                    try
                    {
                        while (!token.IsCancellationRequested)
                        {
                            int length = await upstream.ReceiveAsync(response, SocketFlags.None, token);
                            await local.SendToAsync(response.AsMemory(0, length), SocketFlags.None, initial.RemoteEndPoint, token);
                        }
                    }
                    catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException) { life.Cancel(); }
                }
            }
            catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    internal sealed class RecoveryBridge : IDisposable
    {
        private readonly Transport adapter;
        private readonly TcpListener listener;
        private readonly CancellationTokenSource lifetime;
        private readonly IPAddress target;
        private readonly int targetPort;
        private readonly Action? releaseUpstream;
        private readonly Task loop;
        private int disposed;
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        internal RecoveryBridge(Transport adapter, IPAddress target, int port, CancellationToken owner, Action? releaseUpstream = null)
        {
            OfflineTestGuard.RequireLive();
            listener = new TcpListener(IPAddress.Loopback, 0);
            this.adapter = adapter;
            this.target = target;
            targetPort = port;
            this.releaseUpstream = releaseUpstream;
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(owner);
            listener.Server.ExclusiveAddressUse = true;
            listener.Start(16);
            loop = Listen(lifetime.Token);
        }

        private async Task Listen(CancellationToken token)
        {
            List<Task> active = [];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    active.RemoveAll(task => task.IsCompleted);
                    if (active.Count == 32) await Task.WhenAny(active).WaitAsync(token);
                    active.Add(Forward(await listener.AcceptTcpClientAsync(token), token));
                }
            }
            catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
            finally
            {
                try { await Task.WhenAll(active); }
                finally
                {
                    try { adapter.Dispose(); }
                    finally { releaseUpstream?.Invoke(); }
                }
            }
        }

        private async Task Forward(TcpClient client, CancellationToken token)
        {
            using (client)
            using (var pipe = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                try
                {
                    await using var upstream = await adapter.OpenTarget(target.ToString(), targetPort, pipe.Token);
                    var local = client.GetStream();
                    var upload = local.CopyToAsync(upstream, pipe.Token);
                    var download = upstream.CopyToAsync(local, pipe.Token);
                    await Task.WhenAny(upload, download);
                    pipe.Cancel();
                    await Task.WhenAll(upload, download);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lifetime.Cancel();
            listener.Stop();
            _ = loop.ContinueWith(_ => lifetime.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
