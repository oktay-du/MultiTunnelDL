using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public static string OnionShareDownloadLink(string address)
    {
        var url = WebUrl(address);
        if (!IsOnion(url.IdnHost) || !url.IsDefaultPort || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.AbsolutePath is not ("/" or "/download" or "/download/"))
            throw new FormatException(I18n.Diagnostic("Enter a public OnionShare address without access data, subfolders or query parameters.", "aa28f7a1612e"));
        return new Uri(url, "/download").AbsoluteUri;
    }

    private Process? ownedTor;
    private AppGateway? torUpstream;
    private int torBootstrap;
    private bool allowManagedTor;

    public string[] TorVpnOptions()
    {
        lock (gate) return state.Profiles.Where(profile => !IsApplicationProfile(profile) && IsTorVpnProtocol(profile))
            .Select(profile => profile.Id).ToArray();
    }

    private static bool IsTorVpnProtocol(Profile profile) => IsLauncherProtocol(profile) || profile.Type is "http" or "https" or "socks5";

    public TorView ConfigureTorLayers(TorSettings settings, TorLayers choice)
    {
        lock (gate)
        {
            if (choice.WarpFirst && choice.WarpProfile.Length > 0 && choice.PsiphonProfile.Length > 0)
                choice = choice with { BaseProfile = "", UdpBridge = "" };
            if (choice == state.Tor.Layers)
                return SaveTor(settings with { UpstreamRoute = state.Tor.UpstreamRoute, Layers = choice });
            if (ownedTor is { HasExited: false })
                throw new FormatException(I18n.Diagnostic("Stop the portable gate before any changes to the access route.", "7d4f7f5a3c4f"));
            if (choice.BaseProfile.Length > 0 && !state.Profiles.Any(profile => profile.Id == choice.BaseProfile && IsTorVpnProtocol(profile)))
                throw new FormatException(I18n.Diagnostic("Select an existing encrypted profile for Tor.", "ad8dd94feb15"));
            if (choice.WarpProfile.Length > 0 && !state.Profiles.Any(profile => profile.Id == choice.WarpProfile && IsWarpLayer(profile)))
                throw new FormatException(I18n.Diagnostic("Select an existing WARP profile.", "436ed01e0d67"));
            if (choice.PsiphonProfile.Length > 0 && !state.Profiles.Any(profile => profile.Id == choice.PsiphonProfile && profile.Type == "upstream/psiphon"))
                throw new FormatException(I18n.Diagnostic("Select an existing psiphon profile.", "ccf56b6f9b1b"));
            var first = choice.WarpFirst ? choice.WarpProfile : choice.PsiphonProfile;
            var next = choice.WarpFirst ? choice.PsiphonProfile : choice.WarpProfile;
            if (choice.UdpBridge.Length > 0 && (choice.WarpFirst || first.Length == 0 || next.Length == 0 ||
                !state.Profiles.Any(profile => profile.Id == choice.UdpBridge && IsLauncherProtocol(profile) && Transport.IsTcpXudpBridge(profile))))
                throw new FormatException(I18n.Diagnostic("The XUDP bridge is available for Psiphon before WARP.", "df8ecf792fa6"));
            var stages = new[] { first, choice.UdpBridge, next, choice.BaseProfile }.Where(id => id.Length > 0).ToArray();
            if (stages.Length == 0)
            {
                if (!DirectAllowed("tor")) throw new FormatException(I18n.Diagnostic("First, confirm direct release for Tor.", "c81064e65c18"));
                return SaveTor(settings with { UpstreamRoute = "", Layers = choice });
            }
            if (settings.BridgeMode != "none")
                throw new FormatException(I18n.Diagnostic("Set the Tor Bridge mode to “none” for an upstream VPN.", "b54e50c55bf0"));
            string id = stages.Length == 1 ? stages[0] : AddOrderedChain(stages).Id;
            var profileToUse = state.Profiles.Find(profile => profile.Id == id)!;
            if (Reason(profileToUse) is string error) throw new IOException(error);
            profileToUse.Enabled = true;
            return SaveTor(settings with { UpstreamRoute = id, Layers = choice });
        }
    }

    public TorView TorStatus()
    {
        lock (gate)
        {
            bool running = ownedTor is { HasExited: false };
            return new(state.Tor, File.Exists(PortableTor.TorExe), running, running ? Volatile.Read(ref torBootstrap) : 0,
                PortableTor.InstallDirectory);
        }
    }

    public TorView SaveTor(TorSettings settings)
    {
        if (settings.Port is < 1024 or > 65535 || settings.BridgeMode is not ("none" or "obfs4" or "snowflake" or "custom"))
            throw new FormatException(I18n.Diagnostic("Port between 1024 and 65535 and select a supported bridge mode.", "9a60cc4210dc"));
        lock (gate)
        {
            if (settings.UpstreamRoute.Length > 0 && (settings.BridgeMode != "none" ||
                !state.Profiles.Any(profile => profile.Id == settings.UpstreamRoute && IsTorVpnProtocol(profile))))
                throw new FormatException(I18n.Diagnostic("VPN in front of Tor requires an encrypted profile and the bridge mode “none”.", "e908bb1d9f14"));
            if (ownedTor is { HasExited: false } && settings != state.Tor)
                throw new FormatException(I18n.Diagnostic("Stop the portable gate before changes.", "f277965156d8"));
            state.Tor = settings;
            Storage.Save(state);
            return TorStatus();
        }
    }

    public void InitializeTorRuntime()
    {
        TorSettings settings;
        lock (gate) { allowManagedTor = true; settings = state.Tor; }
        if (settings.StartWithApp && File.Exists(PortableTor.TorExe))
        {
            try { StartPortableTor(); }
            catch (Exception error) when (error is IOException or SocketException or System.ComponentModel.Win32Exception or FormatException)
            { /* TorStatus remains available so the other downloads keep working. */ }
        }
    }

    public TorView StartPortableTor()
    {
        lock (gate)
        {
            if (!allowManagedTor) throw new IOException(I18n.Diagnostic("Please start the MultiTunnelDL interface for the Tor process.", "f8dbe74a2ed9"));
            if (ownedTor is { HasExited: false }) return TorStatus();
            var parent = state.Tor.UpstreamRoute;
            if (parent.Length == 0 && !DirectAllowed("tor"))
                throw new IOException(I18n.Diagnostic("Choose your own VPN profile in front of Tor or explicitly activate “Without additional VPN”.", "0b268c8dc292"));
            if (parent.Length == 0) RequireTorHostAdapter();
            else if (!TunnelRouteReady(TorVpnProfile(parent)))
                throw new IOException(I18n.Diagnostic("Tor is waiting for the protected connection of its upstream profile.", "2e7960e00208"));
            if (parent.Length > 0 && state.Tor.BridgeMode != "none")
                throw new IOException(I18n.Diagnostic("A VPN in front of Tor requires the bridge mode “none”.", "1b269a4e56ec"));
            if (!File.Exists(PortableTor.TorExe)) throw new IOException("The official Tor package is not yet installed.");
            managedTorShare?.Stop();
            ownedTor?.Dispose();
            ownedTor = null;
            OfflineTestGuard.RequireLive();
            using (var probe = new TcpListener(IPAddress.Loopback, state.Tor.Port)) probe.Start();
            CloseTorUpstream();
            NetworkCredential? upstreamCredential = null;
            if (parent.Length > 0)
            {
                _ = TorVpnProfile(parent);
                upstreamCredential = new("tor", Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
                torUpstream = new AppGateway(0, (host, port, token) => OpenTorVpnTarget(parent, host, port, token),
                    (_, _, _) => throw new IOException(I18n.Diagnostic("Tor needs TCP.", "c499a8bb3487")), () => false, lifetime.Token, upstreamCredential);
            }
            Process process;
            try
            {
                var torrc = PortableTor.WriteConfig(state.Tor with { UpstreamRoute = parent }, torUpstream?.Port,
                    upstreamCredential: upstreamCredential, shareController: true);
                var start = PortableTorProcess();
                start.ArgumentList.Add("-f");
                start.ArgumentList.Add(torrc);
                Volatile.Write(ref torBootstrap, 0);
                process = ManagedHelperProcess.Start(start, "Tor could not be started.");
            }
            catch { CloseTorUpstream(); throw; }
            process.OutputDataReceived += (_, line) =>
            {
                if (!ReferenceEquals(ownedTor, process)) return;
                var value = Regex.Match(line.Data ?? "", @"Bootstrapped\s+(\d{1,3})%");
                if (value.Success && int.TryParse(value.Groups[1].Value, out var level))
                    Volatile.Write(ref torBootstrap, level);
            };
            process.ErrorDataReceived += (_, _) => { };
            ownedTor = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var id = $"tor-managed-{state.Tor.Port}";
            var profile = state.Profiles.Find(profile => profile.Id == id);
            if (profile is null)
                state.Profiles.Add(new(id, $"Portable gate · {state.Tor.Port}", "tor", $"socks5://127.0.0.1:{state.Tor.Port}"));
            else { profile.Enabled = true; profile.Health = "Unchecked"; }
            foreach (var transfer in running.Values.Where(item => item.ProfileId.StartsWith("tor-managed-", StringComparison.Ordinal) &&
                item.ProfileId != id))
                transfer.Cancellation.Cancel();
            Storage.Save(state);
            return TorStatus();
        }
    }

    private void RequireTorHostAdapter()
    {
        if (!TunnelUnderlayReady())
            throw new IOException(I18n.Diagnostic("Tor is waiting for the selected Windows network card with active program filter.", "7f0f33b7242d"));
    }

    private Profile TorVpnProfile(string id)
    {
        var profile = state.Profiles.Find(item => item.Id == id);
        if (profile is null || IsApplicationProfile(profile) || !profile.Enabled || !IsTorVpnProtocol(profile) || Reason(profile) is not null)
            throw new IOException(I18n.Diagnostic("The selected own VPN profile in front of Tor is currently not usable.", "22e8afd7198f"));
        return profile;
    }

    private async Task<Stream> OpenTorVpnTarget(string id, string host, int port, CancellationToken token)
    {
        string key;
        Lease lease;
        lock (gate)
        {
            var profile = TorVpnProfile(id);
            if (!TunnelRouteReady(profile)) throw new IOException(I18n.Diagnostic("Protected VPN access in front of Tor is no longer ready.", "9ff16e0e1741"));
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
        }
        try
        {
            var transport = await lease.Transport.WaitAsync(token);
            return new LeasedAppStream(await transport.OpenTarget(host, port, token), () => Return(key, lease));
        }
        catch { Return(key, lease); throw; }
    }

    public TorView StopPortableTor()
    {
        lock (gate)
        {
            managedTorShare?.Stop();
            foreach (var transfer in running.Values.Where(item => item.ProfileId.StartsWith("tor-managed-", StringComparison.Ordinal)))
                transfer.Cancellation.Cancel();
            if (ownedTor is Process process)
            {
                ownedTor = null;
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                finally { process.Dispose(); }
            }
            Volatile.Write(ref torBootstrap, 0);
            CloseTorUpstream();
            return TorStatus();
        }
    }

    public async Task<object> VerifyPortableTor(CancellationToken token)
    {
        string config;
        lock (gate)
        {
            if (!File.Exists(PortableTor.TorExe)) throw new IOException("The official Tor package is not yet installed.");
            config = PortableTor.WriteConfig(state.Tor, torUpstream?.Port ?? 1, "torrc.verify");
        }
        var info = PortableTorProcess();
        foreach (var argument in new[] { "--verify-config", "-f", config }) info.ArgumentList.Add(argument);
        using var process = ManagedHelperProcess.Start(info, "Tor configuration check could not start.");
        try
        {
            var read = Task.WhenAll(process.StandardOutput.ReadToEndAsync(token), process.StandardError.ReadToEndAsync(token));
            await process.WaitForExitAsync(token);
            var output = await read;
            if (process.ExitCode != 0)
                throw new IOException(I18n.Diagnostic("Tor has rejected the configuration. check bridge lines and SOCKS port.", "5333e1d6ee0c"));
            return new { verified = true, version = PortableTor.Version, configuration = config };
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    private static ProcessStartInfo PortableTorProcess()
    {
        var info = new ProcessStartInfo(PortableTor.TorExe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(PortableTor.TorExe)!
        };
        foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("TOR_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        return info;
    }

    private bool ManagedTorReady(Profile profile) => !profile.Id.StartsWith("tor-managed-", StringComparison.Ordinal) ||
        (profile.Id == $"tor-managed-{state.Tor.Port}" && ownedTor is { HasExited: false } && Volatile.Read(ref torBootstrap) == 100);

    private void CloseTorUpstream()
    {
        if (torUpstream is null) return;
        closedGateways.Add(torUpstream.DisposeAsync().AsTask());
        torUpstream = null;
    }

    public async Task<TorView> InstallPortableTor(string? local, bool oneTimeDirect, CancellationToken token)
    {
        if (File.Exists(PortableTor.TorExe)) return TorStatus();
        if (local is not null)
        {
            await using var archive = File.OpenRead(local);
            await PortableTor.Install(archive, token);
        }
        else if (oneTimeDirect)
        {
            using var directBootstrap = UnmanagedNetworkOperation("Direct Tor retrieval is locked with Launcher VPN.");
            string? adapter;
            lock (gate) adapter = WindowsDownloadAdapter();
            if (adapter is null) throw new IOException(I18n.Diagnostic("For direct Tor retrieval, first share a Windows adapter.", "d2d2bb0001f1"));
            using var route = Transport.OpenWindowsAdapter(adapter, allowLoopback: false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            await FetchTor(route.Client, timeout.Token);
        }
        else
        {
            await ThroughService(PortableTor.OfficialUrl, async (http, _, ct) =>
            {
                await FetchTor(http, ct);
                return true;
            }, token, timeLimit: TimeSpan.FromMinutes(3));
        }
        return TorStatus();
    }

    private static async Task FetchTor(HttpClient http, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PortableTor.OfficialUrl);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(token);
        await PortableTor.Install(content, token);
    }
}
