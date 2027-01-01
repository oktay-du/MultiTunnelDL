using System.Diagnostics;
using Microsoft.Win32;

namespace MultiTunnelDL.Core;

public sealed record AppProtectionView(string Name, string Executable, bool IsSystemVpn, bool WindowsFilterIPv4,
    bool WindowsFilterIPv6, string DnsMode);
public sealed record AppWfpRelayView(string Id, string Executable, string ProfileId, int Pid, int Port,
    string Protocol = "TCP", string DnsMode = "Windows DNS remains outside of EXE forwarding");

public sealed partial class Engine
{
    public const string SystemAppVpn = "windows-system-vpn";
    private readonly Dictionary<string, AppGateway> gateways = [];
    private readonly List<Task> closedGateways = [];
    private readonly Dictionary<string, string> gatewayProblems = [];
    private readonly Dictionary<string, CancellationTokenSource> appWfpRelays = [];
    private bool serveApps;

    public void StartAppGateways(bool startup)
    {
        AppRoute[] launch;
        lock (gate)
        {
            serveApps = true;
            foreach (var entry in state.AppRoutes) OpenAppGateway(entry);
            launch = startup ? state.AppRoutes.Where(entry => entry.LaunchAtStartup).ToArray() : [];
        }
        foreach (var entry in launch)
        {
            try { LaunchApp(entry.Id); }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            { lock (gate) gatewayProblems[entry.Id] = error.Message; }
        }
    }

    public AppView[] Apps()
    {
        lock (gate)
            return state.AppRoutes.Select(entry =>
            {
                if (entry.ProfileId == SystemAppVpn)
                    return new AppView(entry, "Windows-System-VPN", AppTunnelHostReady(ReadHostNetwork()) ?
                        "Start checks EXE protection" : "Wait for protected system VPN", 0, 0);
                var profile = state.Profiles.Find(profile => profile.Id == entry.ProfileId);
                var label = profile?.Name ?? "Route missing";
                var (status, bytes, speed) = gateways.TryGetValue(entry.Id, out var gateway)
                    ? gateway.View() : ("Proxy stopped", 0, 0);
                if (IsApplicationProfile(profile)) status = "Profile reserved for internal app services";
                else if (!TunnelUnderlayReady()) status = "Wait for the Windows adapter";
                return new AppView(entry, label, gatewayProblems.GetValueOrDefault(entry.Id, status), speed, bytes);
            }).ToArray();
    }

    public AppProtectionView[] InspectAppProtection()
    {
        AppRoute[] assignments;
        lock (gate) assignments = state.AppRoutes.ToArray();
        var nativeApps = assignments.Where(route => route.ProfileId == SystemAppVpn).Select(route => route.Executable).ToArray();
        var filters = nativeApps.Length == 0 ? new Dictionary<string, (bool IPv4, bool IPv6)>(StringComparer.OrdinalIgnoreCase)
            : HostVpn.InspectSystemProgramProtection(nativeApps, HostVpn.Status());
        return assignments.Select(route =>
        {
            var system = route.ProfileId == SystemAppVpn;
            var rule = system ? filters.GetValueOrDefault(route.Executable) : default;
            return new AppProtectionView(route.Name, route.Executable, system, rule.IPv4, rule.IPv6,
                !system && route.UseRemoteSocksDns ? "SOCKS5h for compatible programs" : "Windows or program setting");
        }).ToArray();
    }

    public AppRoute AssignApp(string executable, string profileId, int port = 0, bool autolaunch = false,
        bool useRemoteSocksDns = false)
    {
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable) || !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select an existing Windows EXE.", "e3c298d8d369"));
        if (port != 0 && port is < 1024 or > 65535) throw new FormatException(I18n.Diagnostic("The port must be between 1024 and 65535.", "2acfc4b2737e"));
        lock (gate)
        {
            var profile = state.Profiles.Find(route => route.Id == profileId);
            bool system = profileId == SystemAppVpn;
            if (!system && (profile is null || IsApplicationProfile(profile) || profile.Type is "socks4" or "socks4a"))
                throw new FormatException(I18n.Diagnostic("Select a TCP-enabled VPN, Tor or Proxy output.", "f6fdee3d3666"));
            var old = state.AppRoutes.Find(entry => entry.Executable.Equals(executable, StringComparison.OrdinalIgnoreCase));
            var id = old?.Id ?? Guid.NewGuid().ToString("N")[..12];
            if (port != 0 && state.AppRoutes.Any(entry => entry.Port == port && entry.Id != id))
                throw new FormatException(I18n.Diagnostic("This local app proxy port is already in use.", "e7711e2e01ea"));
            if (port == 0 && !system)
            {
                OfflineTestGuard.RequireLive();
                var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                try { socket.Start(); port = ((System.Net.IPEndPoint)socket.LocalEndpoint).Port; }
                finally { socket.Stop(); }
            }
            var route = new AppRoute(id, Path.GetFileNameWithoutExtension(executable), executable, profileId, system ? 0 : port,
                autolaunch, !system && useRemoteSocksDns);
            CommitAppRoutes(state.AppRoutes.Where(entry => entry.Id != id).Append(route).ToList());
            if (old is not null) CloseAssignedApp(id);
            if (serveApps) OpenAppGateway(route);
            return route;
        }
    }

    public object RemoveApp(string id)
    {
        lock (gate)
        {
            if (!state.AppRoutes.Any(entry => entry.Id == id)) return new { removed = 0 };
            CommitAppRoutes(state.AppRoutes.Where(entry => entry.Id != id).ToList());
            CloseAssignedApp(id);
            return new { removed = 1 };
        }
    }

    private void CommitAppRoutes(List<AppRoute> routes)
    {
        var previous = state.AppRoutes;
        state.AppRoutes = routes;
        try { Storage.Save(state); }
        catch { state.AppRoutes = previous; throw; }
    }

    private void CloseAssignedApp(string id)
    {
        CloseAppGateway(id);
        CancelAppWfpRelay(id);
    }

    private void CancelAppWfpRelay(string id)
    { if (appWfpRelays.TryGetValue(id, out var operation)) _ = operation.CancelAsync(); }

    public object LaunchApp(string id)
    {
        lock (gate)
        {
            var entry = state.AppRoutes.Find(route => route.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown app allocation.", "792c6ff4eb31"));
            if (entry.ProfileId == SystemAppVpn)
            {
                if (!HostVpn.EnsureSystemProgramProtection(entry.Executable, HostVpn.Status()))
                    throw new IOException(I18n.Diagnostic("For this EXE under Host-VPN, adopt the protection rules for the active Windows VPN adapter as administrator.", "549e12d74fdc"));
                var native = new ProcessStartInfo(entry.Executable)
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(entry.Executable)! };
                foreach (var name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
                    native.Environment.Remove(name);
                OfflineTestGuard.RequireLive();
                using var application = Process.Start(native) ?? throw new IOException(I18n.Diagnostic("The app could not be started.", "4b92318e563e"));
                gatewayProblems.Remove(id);
                return new { process = application.Id, systemVpn = true };
            }
            if (!TunnelUnderlayReady() || !DownloadCandidates().Any(profile => profile?.Id == entry.ProfileId && profile.Enabled))
                throw new IOException(I18n.Diagnostic("The assigned route for this program is currently not available.", "a52f97a0327c"));
            if (!gateways.ContainsKey(id)) throw new IOException(I18n.Diagnostic("The Windows interface must provide the app proxy.", "e1d628ac513f"));
            var start = new ProcessStartInfo(entry.Executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(entry.Executable)! };
            var target = ConfigureAppProxyEnvironment(start, entry);
            OfflineTestGuard.RequireLive();
            using var process = Process.Start(start);
            if (process is null) throw new IOException(I18n.Diagnostic("The app could not be started.", "4b92318e563e"));
            gatewayProblems.Remove(id);
            return new { process = process.Id, proxy = target };
        }
    }

    internal static string ConfigureAppProxyEnvironment(ProcessStartInfo start, AppRoute entry)
    {
        var target = $"{(entry.UseRemoteSocksDns ? "socks5h" : "http")}://127.0.0.1:{entry.Port}";
        foreach (var variable in new[] { "HTTP_PROXY", "HTTPS_PROXY", "http_proxy", "https_proxy" })
        {
            if (entry.UseRemoteSocksDns) start.Environment.Remove(variable);
            else start.Environment[variable] = target;
        }
        foreach (var variable in new[] { "ALL_PROXY", "all_proxy" }) start.Environment[variable] = target;
        foreach (var variable in new[] { "NO_PROXY", "no_proxy" }) start.Environment[variable] = "";
        return target;
    }

    private void OpenAppGateway(AppRoute entry)
    {
        if (entry.ProfileId == SystemAppVpn || gateways.ContainsKey(entry.Id)) return;
        try
        {
            gateways.Add(entry.Id, new AppGateway(entry.Port,
                (host, port, token) => OpenAssignedTarget(entry.ProfileId, host, port, token),
                (host, port, token) => OpenAssignedDatagrams(entry.ProfileId, host, port, token),
                () => AssignedUdpAvailable(entry.ProfileId), lifetime.Token));
            gatewayProblems.Remove(entry.Id);
        }
        catch (System.Net.Sockets.SocketException)
        { gatewayProblems[entry.Id] = "Local port is occupied"; }
    }

    private void CloseAppGateway(string id)
    {
        if (gateways.Remove(id, out var gateway)) closedGateways.Add(gateway.DisposeAsync().AsTask());
        gatewayProblems.Remove(id);
        closedGateways.RemoveAll(task => task.IsCompletedSuccessfully);
    }

    public async Task RunAppWfpRelay(string id, Action<AppWfpRelayView> ready, CancellationToken token, int port = 0)
    {
        if (port != 0 && port is < 1024 or > 65535)
            throw new FormatException(I18n.Diagnostic("The relay port must be between 1024 and 65535.", "1553d7a626d1"));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        AppRoute entry;
        lock (gate)
        {
            entry = state.AppRoutes.Find(route => route.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown app allocation.", "792c6ff4eb31"));
            if (entry.ProfileId == SystemAppVpn || !File.Exists(entry.Executable) ||
                !TunnelUnderlayReady() || !DownloadCandidates().Any(profile => profile?.Id == entry.ProfileId && profile.Enabled))
                throw new IOException(I18n.Diagnostic("For the WFP test, the EXE needs an available, protected tunnel allocation.", "92745af824a2"));
            if (!appWfpRelays.TryAdd(id, operation))
                throw new IOException(I18n.Diagnostic("For this EXE, a WFP relay is already running.", "4bfafd613f65"));
        }
        try
        {
            await using var relay = new WfpAppRelay(Forward, operation.Token, port: port);
            operation.Token.ThrowIfCancellationRequested();
            ready(new(id, entry.Executable, entry.ProfileId, Environment.ProcessId, relay.Port));
            await Task.Delay(Timeout.Infinite, operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        finally
        {
            lock (gate)
                if (appWfpRelays.GetValueOrDefault(id) == operation) appWfpRelays.Remove(id);
        }

        Task<Stream> Forward(WfpRedirect redirect, CancellationToken session)
        {
            lock (gate)
                if (operation.IsCancellationRequested || !state.AppRoutes.Any(route => ReferenceEquals(route, entry)) ||
                    !TunnelUnderlayReady())
                    throw new IOException(I18n.Diagnostic("The EXE assignment or its protected output is no longer available.", "be219c61c4ae"));
            return OpenAssignedTarget(entry.ProfileId, redirect.Destination.Address.ToString(),
                redirect.Destination.Port, session, redirect);
        }
    }

    private async Task<Stream> OpenAssignedTarget(string profileId, string host, int port, CancellationToken token,
        WfpRedirect? redirect = null, DomainFilterUse use = DomainFilterUse.DesktopApps)
    {
        using var domainFilter = UseDomainFilter(use);
        CheckFilteredDomain(host);
        var (key, lease) = BorrowAssignedRoute(profileId, token);
        try
        {
            var transport = await lease.Transport.WaitAsync(token);
            return new LeasedAppStream(await transport.OpenTarget(host, port, token, redirect), () => Return(key, lease));
        }
        catch { Return(key, lease); throw; }
    }

    private bool AssignedUdpAvailable(string profileId)
    {
        lock (gate)
            return DownloadCandidates().Any(profile => profile?.Id == profileId && profile.Enabled &&
                Transport.ProfileSupportsTrackerUdp(profile));
    }

    private async Task<Transport.IProxyDatagrams> OpenAssignedDatagrams(string profileId, string host, int port, CancellationToken token)
    {
        using var domainFilter = UseDomainFilter(DomainFilterUse.DesktopApps);
        CheckFilteredDomain(host);
        var (key, lease) = BorrowAssignedRoute(profileId, token);
        try
        {
            var transport = await lease.Transport.WaitAsync(token);
            var channel = await transport.OpenAppDatagrams(host, port, token);
            return new LeasedAppDatagrams(channel, () => Return(key, lease));
        }
        catch { Return(key, lease); throw; }
    }

    private sealed class LeasedAppDatagrams(Transport.IProxyDatagrams channel, Action release) : Transport.IProxyDatagrams
    {
        private int disposed;
        public Task SendPacket(byte[] packet, CancellationToken token) => channel.SendPacket(packet, token);
        public Task<byte[]> ReceivePacket(CancellationToken token) => channel.ReceivePacket(token);
        public Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token) => channel.Exchange(packet, transaction, token);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { channel.Dispose(); }
            finally { release(); }
        }
    }

    private (string Key, Lease Lease) BorrowAssignedRoute(string profileId, CancellationToken token = default)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var profile = DownloadCandidates().FirstOrDefault(profile => profile?.Id == profileId && profile.Enabled);
            if (profile is null) throw new IOException(I18n.Diagnostic("App route not available.", "356e311826d9"));
            var core = CoreFor(profile);
            var key = TransportKey(profile, core);
            return (key, Borrow(key, profile, core));
        }
    }

    private sealed class LeasedAppStream(Stream stream, Action release) : Stream, IWfpRelayWriteShutdown
    {
        private int disposed;
        public override bool CanRead => stream.CanRead;
        public override bool CanWrite => stream.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);
        public override void Flush() => stream.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => stream.ReadAsync(buffer, token);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => stream.WriteAsync(buffer, token);
        public Task<bool> ShutdownWriteAsync(CancellationToken token) => WfpAppRelay.ShutdownWrite(stream, token);
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref disposed, 1) == 0)
            {
                try { stream.Dispose(); }
                finally { release(); }
            }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                try { await stream.DisposeAsync(); }
                finally { release(); }
            }
            GC.SuppressFinalize(this);
        }
    }

    public static bool StartsWithWindows()
    {
        if (!OperatingSystem.IsWindows() || !LocalUsers.Standard) return false;
        OfflineTestGuard.RequireLive();
        using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return run?.GetValue(StartupName) is string;
    }

    public static void SetWindowsStartup(string executable, bool enable)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if(!LocalUsers.Standard)throw new InvalidOperationException(I18n.Diagnostic("Autostart is reserved for the standard profile.", "1d5bd9dbd7cc"));
        OfflineTestGuard.RequireLive();
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        var name = StartupName;
        if (enable) run.SetValue(name, $"\"{executable}\" --startup", RegistryValueKind.String);
        else run.DeleteValue(name, false);
    }

    private static string StartupName => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA"))
        ? "MultiTunnelDL" : "MultiTunnelDL-" + Storage.Instance;
}
