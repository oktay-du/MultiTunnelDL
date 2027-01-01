using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MultiTunnelDL.Core;

public sealed record HostVpnAdapter(string Name, string Id, bool Up, string Description, string? VpnHint, bool Physical = false)
{
    public string Label => $"{Name} · {VpnHint ?? Description}{(Up ? "" : " · Inactive")}";
}
public sealed record HostVpnView(bool ProtectionInstalled, string? InterfaceName, string? DefaultIpv4, string? DefaultIpv6,
    HostVpnAdapter[] Adapters, string? Mode, string? AdapterId, string[] ExcludedAdapters, bool AllowUnprotected, bool RoutesThroughSelection)
{
    public uint? Ipv6DisabledComponents { get; init; }
    public bool Ipv6DisabledOutsideLoopback => Ipv6DisabledByPolicy(Ipv6DisabledComponents);
    internal static bool Ipv6DisabledByPolicy(uint? components) => components is uint policy && (policy & 0x11) == 0x11;
}

public static partial class HostVpn
{
    private static readonly Guid AleConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid AleConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    private static readonly Guid AppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971");
    private static readonly Guid NextInterface = new("93ae8f5b-7f6f-4719-98c8-14e97429ef04");
    private static readonly Guid Flags = new("632ce23b-5167-435c-86d7-e903684aa80c");
    private static readonly Guid Policy = new(SHA256.HashData(Encoding.UTF8.GetBytes(
        "MultiTunnelDL Host-VPN " + AppContext.BaseDirectory.ToUpperInvariant())).AsSpan(0, 16));
    private const uint SublayerNotFound = 0x80320007;
    private const uint FilterNotFound = 0x80320003;
    private const uint WindowsAccessDenied = 5;
    private const uint Persistent = 1;
    private const uint Equal = 0, NotEqual = 10, FlagsNoneSet = 8;
    private const uint UInt32Type = 3, UInt64Type = 4, BlobType = 12;
    private const uint IsLoopback = 1, Block = 0x1001;
    private sealed record AdapterPolicy(string Mode, string Name, string Id, string[] Excluded, bool AllowUnprotected);

    private static readonly (string Name, string[] Aliases)[] VpnAdapters =
    [
        ("Surfshark", ["SurfsharkDausos", "Dausos Tunnel", "Offload for Surfshark", "Surfshark TOUR", "Surfshark TAP", "Surfshark WireGuard", "SurfsharkWireGuard"]),
        ("NordVPN", ["NordLynx", "NordVPN"]),
        ("Proton VPN", ["ProtonVPN", "Proton VPN"]),
        ("Cloudflare WARP", ["CloudflareWARP", "Cloudflare WARP"]),
        ("ExpressVPN", ["ExpressVPN Tunnel", "Offload for ExpressVPN"]),
        ("Private Internet Access", ["Private Internet Access", "PIA WireGuard"]),
        ("Windscribe", ["Windscribe VPN", "Windscribe WireGuard"]),
        ("Tailscale", ["Tailscale Tunnel"]),
        ("OpenVPN", ["TAP-Windows Adapter", "OpenVPN Data Channel Offload", "OpenVPN Connect"]),
        ("WireGuard", ["WireGuard Tunnel"]),
        ("Wintun", ["Wintun Userspace Tunnel"]),
        ("Cisco Secure Client", ["Cisco AnyConnect", "Cisco Secure Client"]),
        ("FortiClient", ["Fortinet SSL VPN"]),
        ("GlobalProtect", ["PANGP Virtual Ethernet"]),
        ("Mullvad", ["Mullvad Tunnel", "Mullvad VPN"]),
        ("AmneziaVPN", ["AmneziaWG", "AmneziaVPN"])
    ];

    internal static HostVpnAdapter[] AvailableAdapters()
    {
        var native = NativeWindowsVpn.ActiveConnections();
        OfflineTestGuard.RequireLive();
        return NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
            Guid.TryParse(adapter.Id, out _) &&
            !adapter.Name.StartsWith("MultiTunnelDL", StringComparison.OrdinalIgnoreCase) &&
            !adapter.Description.StartsWith("MultiTunnelDL", StringComparison.OrdinalIgnoreCase) &&
            !adapter.Description.Contains("Native WiFi Filter", StringComparison.OrdinalIgnoreCase) &&
            !adapter.Description.Contains("WFP 802.3", StringComparison.OrdinalIgnoreCase) &&
            !adapter.Description.Contains("WFP Native MAC", StringComparison.OrdinalIgnoreCase) &&
            !adapter.Description.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase) &&
            (adapter.Supports(NetworkInterfaceComponent.IPv4) || adapter.Supports(NetworkInterfaceComponent.IPv6)))
        .Select(adapter => new HostVpnAdapter(adapter.Name, Guid.Parse(adapter.Id).ToString(),
            adapter.OperationalStatus == OperationalStatus.Up, adapter.Description,
            NativeHint(adapter, native) ?? VpnAdapters.FirstOrDefault(entry => entry.Aliases.Any(alias =>
                adapter.Name.Contains(alias, StringComparison.OrdinalIgnoreCase) ||
                adapter.Description.Contains(alias, StringComparison.OrdinalIgnoreCase))).Name,
            adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211))
        .OrderByDescending(adapter => adapter.Up).ThenBy(adapter => adapter.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string? NativeHint(NetworkInterface adapter, NativeWindowsVpn.ActiveConnection[] connections)
    {
        if (connections.Length == 0) return null;
        var id = Guid.Parse(adapter.Id);
        OfflineTestGuard.RequireLive();
        bool mapped = ConvertInterfaceGuidToLuid(ref id, out var luid) == 0;
        var vpn = connections.FirstOrDefault(connection => mapped && connection.InterfaceLuid != 0 && connection.InterfaceLuid == luid ||
            adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp && adapter.Name.Equals(connection.Name, StringComparison.OrdinalIgnoreCase));
        return vpn is null ? null : NativeVpnHint;
    }

    internal const string NativeVpnHint = "Windows-RAS-VPN";

    public static HostVpnView Status()
    {
        using var engine = OpenEngine();
        return ReadStatus(engine.Handle);
    }

    private static HostVpnView ReadStatus(IntPtr engine)
    {
        var adapters = AvailableAdapters();
        var ipv6Policy = ReadIpv6DisabledComponents();
        var ipv4 = BestInterface(IPAddress.Parse("1.1.1.1"));
        var ipv6 = HostVpnView.Ipv6DisabledByPolicy(ipv6Policy) ? null : BestInterface(IPAddress.Parse("2606:4700:4700::1111"));
        var metadata = ReadPolicy(engine);
        var policy = metadata is null ? null : metadata.StartsWith('{') ? JsonSerializer.Deserialize<AdapterPolicy>(metadata) :
            new AdapterPolicy("manual", metadata, adapters.FirstOrDefault(adapter => adapter.Name == metadata)?.Id ?? "", [], false);
        var selected = adapters.FirstOrDefault(adapter => adapter.Id == policy?.Id);
        return new(policy is not null, selected?.Name ?? (policy?.Name.Length > 0 ? policy.Name : null), ipv4, ipv6, adapters,
            policy?.Mode, policy?.Id, policy?.Excluded ?? [], policy?.AllowUnprotected ?? false,
            selected is { Up: true } && (selected.Name.Equals(ipv4, StringComparison.OrdinalIgnoreCase) ||
                selected.Name.Equals(ipv6, StringComparison.OrdinalIgnoreCase)))
        { Ipv6DisabledComponents = ipv6Policy };
    }

    private static uint? ReadIpv6DisabledComponents()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            OfflineTestGuard.RequireLive();
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters");
            return key?.GetValue("DisabledComponents") is int policy ? unchecked((uint)policy) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    public static object Enable(string interfaceName, string[] extraPrograms) =>
        Configure("manual", interfaceName, [], false, extraPrograms);

    public static HostVpnAdapter? SelectAdapter(HostVpnView host, string mode, string selection, string[] excluded, bool allowUnprotected)
    {
        if (mode is not ("auto" or "manual") || mode == "auto" && allowUnprotected)
            throw new FormatException(I18n.Diagnostic("For Internet without VPN, select an adapter.", "7b3fefee29fc"));
        var adapter = mode == "auto"
            ? new[] { host.DefaultIpv4, host.Ipv6DisabledOutsideLoopback ? null : host.DefaultIpv6 }
                .Select(name => host.Adapters.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    item.Up && item.VpnHint is not null && !excluded.Contains(item.Id, StringComparer.OrdinalIgnoreCase)))
                .FirstOrDefault(item => item is not null)
            : host.Adapters.FirstOrDefault(item => item.Name.Equals(selection, StringComparison.OrdinalIgnoreCase) ||
                item.Id.Equals(selection.Trim('{', '}'), StringComparison.OrdinalIgnoreCase));
        if (adapter is null && mode == "auto") return null;
        if (adapter is null) throw new IOException(I18n.Diagnostic("The selected Windows network adapter is not available.", "4a72530549d9"));
        if (excluded.Contains(adapter.Id, StringComparer.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The selected Internet adapter is also in the block list.", "58b289f3a7f4"));
        if (adapter.VpnHint is null && !allowUnprotected)
            throw new FormatException(I18n.Diagnostic("VPN not recognized for this adapter. For a direct connection confirm the warning.", "7096b119440e"));
        return adapter;
    }

    public static object Configure(string mode, string selection, string[] excluded, bool allowUnprotected, string[]? extraPrograms = null) =>
        ConfigurePolicy(mode, selection, excluded, allowUnprotected, extraPrograms, expectedAdapter: null);

    internal static bool TryPlanAutomaticRebind(HostVpnView host, out HostVpnAdapter? adapter)
    {
        adapter = null;
        if (host is not { ProtectionInstalled: true, Mode: "auto", AllowUnprotected: false }) return false;
        adapter = SelectAdapter(host, "auto", "", host.ExcludedAdapters, false);
        return !string.Equals(adapter?.Id ?? "", host.AdapterId ?? "", StringComparison.OrdinalIgnoreCase);
    }

    internal static HostVpnView RefreshAutomaticBinding(HostVpnView observed)
    {
        if (!TryPlanAutomaticRebind(observed, out _) || !IsAdministrator()) return observed;

        using var engine = OpenEngine();
        Transaction(engine.Handle, () =>
        {
            // A manual change or another adapter transition may have occurred since the last poll.
            var current = ReadStatus(engine.Handle);
            if (!TryPlanAutomaticRebind(current, out var adapter)) return;
            var programs = PolicyFilters(engine.Handle).Where(filter => filter.BlocksOutsideAdapter)
                .Select(filter => filter.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (programs.Length == 0) throw new IOException(I18n.Diagnostic("The automatic adapter binding has not found any protected programs.", "245591cc8730"));
            WritePolicy(engine.Handle, current, "auto", adapter, current.ExcludedAdapters, false, programs);
        });
        return ReadStatus(engine.Handle);
    }

    public static object ProtectCurrent(string expectedAdapter)
    {
        if (!Guid.TryParse(expectedAdapter, out var adapter)) throw new FormatException(I18n.Diagnostic("Invalid Windows Adapter ID.", "84bcc55275e6"));
        return ConfigurePolicy("auto", "", Status().ExcludedAdapters, false, null, adapter.ToString());
    }

    private static object ConfigurePolicy(string mode, string selection, string[] excluded, bool allowUnprotected,
        string[]? extraPrograms, string? expectedAdapter)
    {
        RequireAdministrator();
        var host = Status();
        excluded = excluded.Select(id => Guid.Parse(id).ToString()).Distinct().ToArray();
        var adapter = SelectAdapter(host, mode, selection, excluded, allowUnprotected);
        if (expectedAdapter is not null && adapter?.Id != expectedAdapter)
            throw new IOException(I18n.Diagnostic("The active VPN adapter has changed. Please check the current adapter again.", "73988dfc2e4d"));
        var programs = Programs(extraPrograms ?? []);
        using var engine = OpenEngine();
        Transaction(engine.Handle, () => WritePolicy(engine.Handle, host, mode, adapter, excluded, allowUnprotected, programs));
        return new { enabled = true, interfaceName = adapter?.Name, mode, excluded, allowUnprotected, programs };
    }

    private static void WritePolicy(IntPtr engine, HostVpnView host, string mode, HostVpnAdapter? adapter,
        string[] excluded, bool allowUnprotected, string[] programs)
    {
        ulong? luid = adapter is null ? null : InterfaceLuid(Guid.Parse(adapter.Id));
        var deny = excluded.Where(id => host.Adapters.Any(item => item.Id == id)).Select(Guid.Parse)
            .Select(InterfaceLuid).ToArray();
        var metadata = JsonSerializer.Serialize(new AdapterPolicy(mode, adapter?.Name ?? "", adapter?.Id ?? "", excluded, allowUnprotected));
        RemovePolicy(engine);
        var sublayer = new Sublayer { Key = Policy, Display = new("MultiTunnelDL Host-VPN", metadata), Flags = Persistent, Weight = ushort.MaxValue };
        var pinned = PinUserReadableDescriptor();
        try
        {
            var security = pinned.AddrOfPinnedObject();
            Check(FwpmSubLayerAdd0(engine, ref sublayer, security));
            foreach (var program in programs)
            {
                AddProgramFilters(engine, program, luid, NotEqual, security);
                foreach (var blocked in deny) AddProgramFilters(engine, program, blocked, Equal, security);
            }
        }
        finally { pinned.Free(); }
    }

    private static ulong InterfaceLuid(Guid id)
    {
        OfflineTestGuard.RequireLive();
        Check(ConvertInterfaceGuidToLuid(ref id, out var luid));
        return luid;
    }

    public static object Disable()
    {
        RequireAdministrator();
        using var engine = OpenEngine();
        Transaction(engine.Handle, () => RemovePolicy(engine.Handle));
        return new { enabled = false };
    }

    public static async Task<object> CheckBlockedInterface(string name, CancellationToken token, bool ipv6 = false, bool udp = false)
    {
        var state = Status();
        if (!state.ProtectionInstalled) throw new IOException(I18n.Diagnostic("No host VPN filter installed.", "5f2cfb96ecb9"));
        if (string.Equals(state.InterfaceName, name, StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select WLAN or Ethernet for the lock check.", "057405e8d3ae"));
        OfflineTestGuard.RequireLive();
        var adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item =>
            item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && item.OperationalStatus == OperationalStatus.Up)
            ?? throw new FormatException(I18n.Diagnostic("The network adapter to be tested is not active.", "4536a22bd917"));
        var properties = adapter.GetIPProperties();
        var family = ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
        var gateway = properties.GatewayAddresses.Select(item => item.Address).FirstOrDefault(address =>
            address.AddressFamily == family && !address.Equals(ipv6 ? IPAddress.IPv6Any : IPAddress.Any) &&
            BestInterface(address) == adapter.Name)
            ?? throw new IOException($"{I18n.Diagnostic("Windows does not have a suitable IPv for the local gateway of this adapter", "65d2d23dae40")}{(ipv6 ? 6 : 4)}-Route.");
        var local = properties.UnicastAddresses.Select(item => item.Address).FirstOrDefault(address =>
            address.AddressFamily == family && (!ipv6 || address.IsIPv6LinkLocal == gateway.IsIPv6LinkLocal))
            ?? throw new IOException($"{I18n.Diagnostic("This adapter does not have a suitable local IPv", "eba58368f26f")}{(ipv6 ? 6 : 4)}{I18n.Diagnostic("-Address.", "7364447566ba")}");
        OfflineTestGuard.RequireLive();
        using var socket = new Socket(family, udp ? SocketType.Dgram : SocketType.Stream,
            udp ? ProtocolType.Udp : ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(local, 0));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await socket.ConnectAsync(new IPEndPoint(gateway, 9), timeout.Token);
            if (udp)
            {
                await socket.SendAsync(new byte[1], SocketFlags.None, timeout.Token);
                return new { blocked = (bool?)null, interfaceName = adapter.Name,
                    result = "Windows accepted the UDP send call, and whether the packet reached the adapter is unconfirmed." };
            }
            return new { blocked = false, interfaceName = adapter.Name, result = "Connection to the local gateway is possible." };
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AccessDenied)
        {
            return new { blocked = true, interfaceName = adapter.Name, result = "Windows has blocked the connection on this adapter." };
        }
        catch (SocketException error)
        {
            return new { blocked = false, interfaceName = adapter.Name, result = $"Not confirmed (block){error.SocketErrorCode})." };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new { blocked = false, interfaceName = adapter.Name, result = "No response from the local gateway. Lock not confirmed." };
        }
    }

    private static string? BestInterface(IPAddress destination)
    {
        var address = new IPEndPoint(destination, 0).Serialize().Buffer.ToArray();
        OfflineTestGuard.RequireLive();
        if (GetBestInterfaceEx(address, out uint index) != 0 || index == 0) return null;
        Check(ConvertInterfaceIndexToLuid(index, out var luid));
        Check(ConvertInterfaceLuidToGuid(ref luid, out var id));
        OfflineTestGuard.RequireLive();
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item => Guid.TryParse(item.Id, out var value) && value == id)?.Name;
    }

    private static string[] Programs(string[] extraPrograms)
    {
        var saved = Storage.Read();
        var settings = saved.Settings;
        string[] names = ["MultiTunnelDL.exe", "multitunneldl-cli.exe", "multitunneldl-api.exe", "multitunneldl-recovery.exe",
            Path.Combine("Api", "multitunneldl-api.exe"), "sing-box.exe", "xray.exe"];
        string protocolFolder = string.IsNullOrEmpty(settings.ProtocolToolsPath)
            ? Path.Combine(AppContext.BaseDirectory, "Protocols") : settings.ProtocolToolsPath;
        var extras = extraPrograms.Select(Path.GetFullPath).ToArray();
        if (extras.Any(path => !File.Exists(path) || !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("Additional programs must be specified as existing EXE files.", "214751daefe5"));
        // Include configured engines as well as installed portable defaults.
        return names.Select(name => Path.Combine(AppContext.BaseDirectory, name))
            .Concat([Transport.CorePath(settings.CorePath), Transport.XrayPath(settings.XrayPath)])
            .Concat(new[] { protocolFolder, Path.Combine(AppContext.BaseDirectory, "Protocols"), PortableTor.InstallDirectory }
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).SelectMany(folder =>
                    Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions
                    {
                        RecurseSubdirectories = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint
                    })))
            .Where(File.Exists).Concat(extras).Concat(saved.AppRoutes.Where(entry => entry.ProfileId == Engine.SystemAppVpn)
                .Select(entry => entry.Executable).Where(File.Exists))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void RequireAdministrator()
    {
        OfflineTestGuard.RequireLive();
        if (!IsAdministrator())
            throw new UnauthorizedAccessException(I18n.Diagnostic("The Windows filter rules require administrative rights.", "4681841d2444"));
    }

    private static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        OfflineTestGuard.RequireLive();
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static GCHandle PinUserReadableDescriptor()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        OfflineTestGuard.RequireLive();
        using var identity = WindowsIdentity.GetCurrent();
        var descriptor = new RawSecurityDescriptor($"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x80;;;{identity.User!.Value})");
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return GCHandle.Alloc(bytes, GCHandleType.Pinned);
    }

    private static void AddProgramFilters(IntPtr engine, string program, ulong? luid, uint match, IntPtr security,
        Guid? appTunnelPolicy = null)
    {
        Check(FwpmGetAppIdFromFileName0(program, out var app));
        var adapter = Marshal.AllocHGlobal(sizeof(ulong));
        int conditionSize = Marshal.SizeOf<Condition>();
        var conditions = Marshal.AllocHGlobal(3 * conditionSize);
        try
        {
            Marshal.StructureToPtr(new Condition(AppId, Equal, new(BlobType, app)), conditions, false);
            int count = 1;
            if (luid is { } value)
            {
                Marshal.WriteInt64(adapter, unchecked((long)value));
                Marshal.StructureToPtr(new Condition(NextInterface, match, new(UInt64Type, adapter)), conditions + count++ * conditionSize, false);
            }
            if (appTunnelPolicy is null)
                Marshal.StructureToPtr(new Condition(Flags, FlagsNoneSet, new(UInt32Type, (IntPtr)IsLoopback)), conditions + count++ * conditionSize, false);
            foreach (Guid layer in new[] { AleConnectV4, AleConnectV6 })
            {
                var filter = new Filter
                {
                    Key = FilterKey(program, layer, luid, match, appTunnelPolicy),
                    Display = new(appTunnelPolicy is null ? "MultiTunnelDL Host-VPN" : "MultiTunnelDL App-Tunnel", program),
                    Flags = Persistent, Layer = layer, Sublayer = appTunnelPolicy ?? Policy, ConditionCount = (uint)count,
                    Conditions = conditions, Action = new() { Type = Block }
                };
                Check(FwpmFilterAdd0(engine, ref filter, security, out _));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(conditions);
            Marshal.FreeHGlobal(adapter);
            FwpmFreeMemory0(ref app);
        }
    }

    private static string? ReadPolicy(IntPtr engine, Guid? appTunnelPolicy = null)
    {
        var key = appTunnelPolicy ?? Policy;
        uint result = FwpmSubLayerGetByKey0(engine, ref key, out var entry);
        if (result == SublayerNotFound) return null;
        Check(result);
        try { return Marshal.PtrToStructure<Sublayer>(entry).Display.Description; }
        finally { FwpmFreeMemory0(ref entry); }
    }

    public static object AuditPrograms()
    {
        var host = Status();
        var selected = Guid.TryParse(host.AdapterId, out var id) ? InterfaceLuid(id) : (ulong?)null;
        using var engine = OpenEngine();
        var legacy = IsAdministrator() ? PolicyFilters(engine.Handle) : [];
        return Programs([]).Select(path => new
        {
            path,
            ipv4 = host.ProtectionInstalled && CheckProgramRule(engine.Handle, path, AleConnectV4, selected, legacy),
            ipv6 = host.ProtectionInstalled && CheckProgramRule(engine.Handle, path, AleConnectV6, selected, legacy)
        }).ToArray();
    }

    internal static Dictionary<string, (bool IPv4, bool IPv6)> InspectSystemProgramProtection(
        IEnumerable<string> executables, HostVpnView host)
    {
        if (!Engine.AppTunnelHostReady(host) || !Guid.TryParse(host.AdapterId, out var id))
            return new(StringComparer.OrdinalIgnoreCase);
        var adapter = InterfaceLuid(id);
        using var engine = OpenEngine();
        var legacy = IsAdministrator() ? PolicyFilters(engine.Handle) : [];
        return executables.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(path => path, path => (
            CheckProgramRule(engine.Handle, path, AleConnectV4, adapter, legacy),
            CheckProgramRule(engine.Handle, path, AleConnectV6, adapter, legacy)), StringComparer.OrdinalIgnoreCase);
    }

    internal static bool ByeDpiProtected(HostVpnView host) =>
        InspectSystemProgramProtection([Transport.ByeDpiBinary], host).TryGetValue(Transport.ByeDpiBinary, out var filter) &&
        filter.IPv4 && filter.IPv6;

    public static object ProtectYouTube(string expectedAdapter, string executable)
    {
        RequireAdministrator();
        var path = Engine.YouTubeExecutable(executable);
        var host = Status();
        if (!Guid.TryParse(expectedAdapter, out var expected) || !Guid.TryParse(host.AdapterId, out var selected) ||
            selected != expected || !EnsureSystemProgramProtection(path, host))
            throw new IOException(I18n.Diagnostic("The protected host VPN adapter is no longer active.", "486566dfcd3c"));
        return new { adapterId = host.AdapterId, executable = path };
    }

    public static async Task<object> ProtectByeDpi(string expectedAdapter, CancellationToken token)
    {
        RequireAdministrator();
        await Transport.VerifyByeDpiBinary(Transport.ByeDpiBinary, token);
        token.ThrowIfCancellationRequested();
        var host = Status();
        if (!Guid.TryParse(expectedAdapter, out var expected) || !Guid.TryParse(host.AdapterId, out var selected) ||
            selected != expected || !EnsureSystemProgramProtection(Transport.ByeDpiBinary, host))
            throw new IOException(I18n.Diagnostic("The protected host VPN adapter is no longer active.", "486566dfcd3c"));
        return new { adapterId = host.AdapterId, executable = "ciadpi.exe" };
    }

    internal static bool EnsureSystemProgramProtection(string executable, HostVpnView host)
    {
        executable = Path.GetFullPath(executable);
        if (!Engine.AppTunnelHostReady(host) || !Guid.TryParse(host.AdapterId, out var id)) return false;
        var selected = InterfaceLuid(id);
        using var engine = OpenEngine();
        bool administrator = IsAdministrator();
        var legacy = administrator ? PolicyFilters(engine.Handle) : [];
        if (CheckProgramRule(engine.Handle, executable, AleConnectV4, selected, legacy) &&
            CheckProgramRule(engine.Handle, executable, AleConnectV6, selected, legacy)) return true;
        if (!administrator) return false;
        var pinned = PinUserReadableDescriptor();
        try
        {
            Transaction(engine.Handle, () =>
            {
                var metadata = ReadPolicy(engine.Handle);
                var sameAdapter = metadata?.StartsWith('{') == true
                    ? JsonSerializer.Deserialize<AdapterPolicy>(metadata) is { AllowUnprotected: false } policy &&
                        Guid.TryParse(policy.Id, out var current) && current == id
                    : metadata is not null && metadata == host.InterfaceName;
                if (!sameAdapter) throw new IOException(I18n.Diagnostic("Host VPN protection was changed during setup.", "4ba1a35267eb"));

                foreach (var layer in new[] { AleConnectV4, AleConnectV6 })
                {
                    var key = FilterKey(executable, layer, selected, NotEqual);
                    var result = FwpmFilterDeleteByKey0(engine.Handle, ref key);
                    if (result != FilterNotFound) Check(result);
                }
                AddProgramFilters(engine.Handle, executable, selected, NotEqual, pinned.AddrOfPinnedObject());
            });
        }
        finally { pinned.Free(); }
        return true;
    }

    private static Guid FilterKey(string executable, Guid layer, ulong? luid, uint comparison, Guid? appTunnelPolicy = null) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{appTunnelPolicy ?? Policy:D}|{layer:D}|{luid:X16}|{comparison}|{executable.ToUpperInvariant()}")))[..16]);

    private static bool CheckProgramRule(IntPtr engine, string path, Guid layer, ulong? selected, List<ProgramFilter> legacy)
    {
        var key = FilterKey(path, layer, selected, NotEqual);
        uint status = FwpmFilterGetByKey0(engine, ref key, out var entry);
        if (status is FilterNotFound or WindowsAccessDenied or 0x80070005)
            return legacy.Any(candidate => candidate.Layer == layer && candidate.BlocksOutsideAdapter &&
                candidate.AdapterLuid == selected && string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase));
        Check(status);
        try
        {
            var candidate = ReadProgramRule(Marshal.PtrToStructure<Filter>(entry));
            return candidate.Layer == layer && candidate.BlocksOutsideAdapter && candidate.AdapterLuid == selected &&
                string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase);
        }
        finally { FwpmFreeMemory0(ref entry); }
    }

    private sealed record ProgramFilter(Guid Key, Guid Layer, string Path, bool BlocksOutsideAdapter, ulong? AdapterLuid);

    private static ProgramFilter ReadProgramRule(Filter filter)
    {
        var size = Marshal.SizeOf<Condition>();
        bool hasApp = false, permitsLoopback = false;
        ulong? adapter = null;
        for (int i = 0; i < filter.ConditionCount; i++)
        {
            var condition = Marshal.PtrToStructure<Condition>(filter.Conditions + i * size);
            hasApp |= condition.Field == AppId && condition.Comparison == Equal && condition.Value.Type == BlobType;
            permitsLoopback |= condition.Field == Flags && condition.Comparison == FlagsNoneSet &&
                condition.Value.Type == UInt32Type && unchecked((uint)condition.Value.Data.ToInt64()) == IsLoopback;
            if (condition.Field == NextInterface && condition.Comparison == NotEqual && condition.Value.Type == UInt64Type &&
                condition.Value.Data != IntPtr.Zero) adapter = unchecked((ulong)Marshal.ReadInt64(condition.Value.Data));
        }
        bool blocks = filter.Sublayer == Policy && filter.Action.Type == Block && (filter.Flags & Persistent) != 0 &&
            hasApp && permitsLoopback && filter.ConditionCount == (adapter is null ? 2 : 3);
        return new(filter.Key, filter.Layer, filter.Display.Description, blocks, adapter);
    }

    private static List<ProgramFilter> PolicyFilters(IntPtr engine, Guid? appTunnelPolicy = null)
    {
        var filters = new List<ProgramFilter>();
        if (ReadPolicy(engine, appTunnelPolicy) is null) return filters;
        Check(FwpmFilterCreateEnumHandle0(engine, IntPtr.Zero, out var enumeration));
        try
        {
            while (true)
            {
                Check(FwpmFilterEnum0(engine, enumeration, 128, out var entries, out uint count));
                try
                {
                    if (count == 0) break;
                    for (int i = 0; i < count; ++i)
                    {
                        var filter = Marshal.PtrToStructure<Filter>(Marshal.ReadIntPtr(entries, i * IntPtr.Size));
                        if (filter.Sublayer != (appTunnelPolicy ?? Policy)) continue;
                        filters.Add(ReadProgramRule(filter));
                    }
                }
                finally { if (entries != IntPtr.Zero) FwpmFreeMemory0(ref entries); }
            }
        }
        finally { FwpmFilterDestroyEnumHandle0(engine, enumeration); }
        return filters;
    }

    private static void RemovePolicy(IntPtr engine, Guid? appTunnelPolicy = null)
    {
        if (ReadPolicy(engine, appTunnelPolicy) is null) return;
        foreach (var filter in PolicyFilters(engine, appTunnelPolicy))
        {
            var key = filter.Key;
            Check(FwpmFilterDeleteByKey0(engine, ref key));
        }
        var policy = appTunnelPolicy ?? Policy;
        Check(FwpmSubLayerDeleteByKey0(engine, ref policy));
    }

    private static void Transaction(IntPtr engine, System.Action changes)
    {
        OfflineTestGuard.RequireLive();
        Check(FwpmTransactionBegin0(engine, 0));
        try
        {
            changes();
            Check(FwpmTransactionCommit0(engine));
        }
        catch { FwpmTransactionAbort0(engine); throw; }
    }

    private static EngineHandle OpenEngine()
    {
        OfflineTestGuard.RequireLive();
        if (DesktopPlatform.Wine) throw new IOException(I18n.Get("Windows network filters and VPN drivers are unavailable on Linux. No Windows VPN protection is active.", "5e71cb9bcdf3"));
        Check(FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, IntPtr.Zero, out var engine));
        return new(engine);
    }

    private static void Check(uint code)
    {
        if (code != 0) throw new Win32Exception(unchecked((int)code),
            $"Windows network filter reports 0x{code:X8}. {new Win32Exception(unchecked((int)code)).Message}");
    }

    private sealed class EngineHandle(IntPtr handle) : IDisposable
    {
        public IntPtr Handle => handle;
        public void Dispose() => FwpmEngineClose0(handle);
    }
}
