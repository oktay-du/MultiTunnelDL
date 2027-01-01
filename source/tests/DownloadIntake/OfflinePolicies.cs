using MultiTunnelDL.Core;
using System.Text;

internal static class OfflinePolicies
{
    static void Assert(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    internal static void VerifyAdapterPolicy()
    {
        var vpn = new HostVpnAdapter("SurfsharkDausos", Guid.NewGuid().ToString(), true, "Dausos Tunnel", "Surfshark");
        var wlan = new HostVpnAdapter("WLAN", Guid.NewGuid().ToString(), true, "Wi-Fi", null, true);
        var lan = new HostVpnAdapter("Ethernet", Guid.NewGuid().ToString(), true, "Ethernet", null, true);
        var view = new HostVpnView(false, null, vpn.Name, wlan.Name, [vpn, wlan, lan], null, null, [], false, false);
        Assert(!view.Ipv6DisabledOutsideLoopback && !(view with { Ipv6DisabledComponents = 0x20 }).Ipv6DisabledOutsideLoopback &&
            !(view with { Ipv6DisabledComponents = 0x10 }).Ipv6DisabledOutsideLoopback &&
            (view with { Ipv6DisabledComponents = 0x11 }).Ipv6DisabledOutsideLoopback &&
            (view with { Ipv6DisabledComponents = 0xff }).Ipv6DisabledOutsideLoopback,
            "Windows diagnostics distinguish IPv4 preference and network-interface flags from IPv6 loopback-only mode.");
        var protectedVpn = view with { ProtectionInstalled = true, AdapterId = vpn.Id, RoutesThroughSelection = true };
        Assert(Engine.AppTunnelHostReady(protectedVpn), "App tunnel accepts an existing protected VPN path");
        Assert(!Engine.AppTunnelHostReady(null) && !Engine.AppTunnelHostReady(view) &&
            !Engine.AppTunnelHostReady(protectedVpn with { RoutesThroughSelection = false }) &&
            !Engine.AppTunnelHostReady(protectedVpn with { AllowUnprotected = true }),
            "App tunnel waits when the VPN or its program filter is missing and for explicitly unprotected paths");
        Assert(!Engine.AppTunnelHostReady(protectedVpn with { AdapterId = null }) &&
            !Engine.AppTunnelHostReady(protectedVpn with { Adapters = [vpn with { Up = false }] }) &&
            !Engine.AppTunnelHostReady(protectedVpn with { Adapters = [vpn with { VpnHint = null }] }) &&
            !Engine.AppTunnelHostReady(protectedVpn with { ExcludedAdapters = [vpn.Id.ToUpperInvariant()] }) &&
            !Engine.AppTunnelHostReady(protectedVpn with { DefaultIpv4 = wlan.Name }) &&
            !Engine.AppTunnelHostReady(protectedVpn with { DefaultIpv4 = wlan.Name, DefaultIpv6 = vpn.Name, Ipv6DisabledComponents = 0x11 }) &&
            Engine.AppTunnelHostReady(protectedVpn with { DefaultIpv4 = wlan.Name, DefaultIpv6 = vpn.Name }),
            "A stale route flag must not grant access through a missing, excluded or inactive adapter.");
        Assert(HostVpn.SelectAdapter(view, "auto", "", [wlan.Id, lan.Id], false) == vpn, "Auto chooses the routed VPN");
        Assert(HostVpn.SelectAdapter(view, "manual", wlan.Id, [lan.Id], true) == wlan, "Confirmed physical adapter can be selected");
        Reject(() => HostVpn.SelectAdapter(view, "manual", wlan.Id, [], false));
        Reject(() => HostVpn.SelectAdapter(view, "manual", wlan.Id, [wlan.Id, lan.Id], true));
        Reject(() => HostVpn.SelectAdapter(view, "auto", "", [], true));
        Assert(HostVpn.SelectAdapter(view, "auto", "", [vpn.Id], false) is null, "A blocked VPN leaves auto waiting");
        Assert(HostVpn.SelectAdapter(view with { DefaultIpv4 = wlan.Name }, "auto", "", [], false) is null, "Auto waits when only WLAN is routed");
        Assert(HostVpn.SelectAdapter(view with { DefaultIpv4 = vpn.Name.ToUpperInvariant(), DefaultIpv6 = null,
            Ipv6DisabledComponents = 0x11 }, "auto", "", [], false) == vpn,
            "The already routed IPv4 VPN is recognized even with IPv6 disabled and a differently cased name.");
        Assert(HostVpn.SelectAdapter(view with { DefaultIpv4 = wlan.Name, DefaultIpv6 = vpn.Name,
            Ipv6DisabledComponents = 0x11 }, "auto", "", [], false) is null,
            "The routed IPv6 candidate is ignored when system policy disables it outside loopback.");
        var wireguard = new HostVpnAdapter("SurfsharkWireGuard", Guid.NewGuid().ToString(), true, "WireGuard Tunnel", "Surfshark");
        var automatic = protectedVpn with { Mode = "auto", Adapters = [vpn, wireguard, wlan, lan] };
        Assert(!HostVpn.TryPlanAutomaticRebind(automatic, out _), "A stable automatic binding is left in place");
        var switched = automatic with { DefaultIpv4 = wireguard.Name, RoutesThroughSelection = false };
        Assert(HostVpn.TryPlanAutomaticRebind(switched, out var next) && next == wireguard,
            "Automatic protection follows the routed WireGuard adapter after leaving Dausos");
        Assert(!HostVpn.TryPlanAutomaticRebind(switched with { Mode = "manual" }, out _) &&
            !HostVpn.TryPlanAutomaticRebind(switched with { ProtectionInstalled = false }, out _),
            "A manual or absent Windows policy is never replaced by monitoring");
        Assert(HostVpn.TryPlanAutomaticRebind(switched with { ExcludedAdapters = [wireguard.Id] }, out var excludedRoute) &&
            excludedRoute is null, "An excluded adapter leads to a block-all policy instead of using WLAN");
        var disconnected = automatic with { DefaultIpv4 = wlan.Name, RoutesThroughSelection = false };
        Assert(HostVpn.TryPlanAutomaticRebind(disconnected, out var lostRoute) && lostRoute is null &&
            !HostVpn.TryPlanAutomaticRebind(disconnected with { AdapterId = null }, out _),
            "Disconnecting blocks external traffic and does not repeatedly rebuild the waiting policy");
        Assert(HostVpn.TryPlanAutomaticRebind(switched with { AdapterId = null }, out var recovered) && recovered == wireguard,
            "The block-all policy follows the VPN when it becomes active again");
        var physical = protectedVpn with { DefaultIpv4 = wlan.Name, DefaultIpv6 = null, AdapterId = wlan.Id, AllowUnprotected = true };
        Assert(Engine.SelectAppBootstrapAdapter(protectedVpn) is null, "The guarded Windows VPN retains priority");
        Assert(Engine.SelectAppBootstrapAdapter(view) == vpn, "A detected but unguarded VPN can carry only the bound encrypted bootstrap");
        var wlanOnly = view with { DefaultIpv4 = wlan.Name, DefaultIpv6 = null };
        Assert(Engine.SelectAppBootstrapAdapter(wlanOnly) == wlan &&
            Engine.SelectAppBootstrapAdapter(wlanOnly with { ExcludedAdapters = [wlan.Id] }) is null,
            "The physical interface is used only for the encrypted bootstrap when no routed VPN exists and the interface is allowed");
        Assert(Engine.UnderlayPermitted(protectedVpn, false) && Engine.UnderlayPermitted(physical, true) &&
            !Engine.UnderlayPermitted(physical, false) && Engine.UnderlayPermitted(physical with { ProtectionInstalled = false }, true) &&
            !Engine.UnderlayPermitted(physical with { DefaultIpv6 = vpn.Name }, true),
            "Physical underlay requires explicit consent and yields to a routed VPN");

        Assert(!Engine.UnderlayPermitted(physical with { ExcludedAdapters = [wlan.Id.ToUpperInvariant()] }, true) &&
            !Engine.UnderlayPermitted(physical with { DefaultIpv6 = vpn.Name.ToUpperInvariant() }, true) &&
            Engine.SelectAppBootstrapAdapter(wlanOnly with { DefaultIpv4 = "wlan" }) == wlan &&
            Engine.SelectAppBootstrapAdapter(wlanOnly with { ExcludedAdapters = [wlan.Id.ToUpperInvariant()] }) is null,
            "Adapter exclusions and routed VPN precedence must survive casing differences.");

        static void Reject(Func<HostVpnAdapter?> choose)
        {
            try { choose(); }
            catch (Exception error) when (error is IOException or FormatException) { return; }
            throw new InvalidOperationException("The adapter policy accepted a route it must reject.");
        }
    }

    internal static void VerifyTelegram()
    {
        var now = DateTimeOffset.Parse("2026-12-10T14:00:00Z");
        var html = """
            <div data-post="Lent_Gc/9">
            <div class="tgme_widget_message_forwarded_from">Forwarded from another channel</div>
            <div class="tgme_widget_message_text">
            A VPN profile<br>client<br>remote vpn.example 1194<br>&lt;ca&gt;<br>certificate<br>&lt;/ca&gt;
            <blockquote expandable><b>[Interface]</b><br>PrivateKey = fixture<br><br>[Peer]<br>Endpoint = vpn.example:51820</blockquote>
            <a href="https://raw.githubusercontent.com/example/vpn/main/profiles.npvs">profiles.npvs</a>
            </div>
            <div class="tgme_widget_message_text js-message_reply_text"><code>NPVT1:fixture,data,end</code></div>
            <div class="tgme_widget_message_document_title">Profiles <i class="emoji"><b>🇩🇪</b></i>.ovpn</div>
            <div class="tgme_widget_message_document_title">Published.txt</div>
            <time datetime="2026-12-10T13:00:00Z"></time>
            </div>
            """;
        var channel = Engine.TelegramChannels.Single(source => source.Handle == "Lent_Gc");
        var (items, _, _) = Engine.ParseTelegramChannelPage(html, channel.Handle, now.AddHours(-48), now);
        if (items.Length != 6 ||
            !items.Any(item => item.Name == "OpenVPN.ovpn" && item.Data == "client\nremote vpn.example 1194\n<ca>\ncertificate\n</ca>") ||
            !items.Any(item => item.Name == "WireGuard.conf" && item.Data?.Contains("\n\n[Peer]\n") == true) ||
            !items.Any(item => item.Name == "NPV.npvt" && item.Data == "NPVT1:fixture,data,end") ||
            !items.Any(item => item.Name == "Profiles 🇩🇪.ovpn" && item.Kind == "Telegram Annex") ||
            !items.Any(item => item.Name == "Published.txt" && item.Kind == "Telegram Annex") ||
            !items.Any(item => item.Name == "profiles.npvs" && item.DirectUrl is not null))
            throw new InvalidOperationException("Telegram capture fixture did not return all six configurations and attachments.");
        Console.WriteLine("Telegram capture checks passed.");
    }

    // Exercise the production parser and pin comparison without creating a TLS context, key or endpoint.
    internal static async Task PassiveFtp()
    {
        foreach (var (response, command, port) in new[]
        {
            ("229 Passive (|||50001|)\r\n", "EPSV\r\n", 50001),
            ("500 EPSV unsupported\r\n227 Passive (203,0,113,8,195,81)\r\n", "EPSV\r\nPASV\r\n", 50001),
            ("229 Passive (|||0|)\r\n", "EPSV\r\n", 0),
            ("229 Passive (|||65536|)\r\n", "EPSV\r\n", 0)
        })
        {
            using var reply = new MemoryStream(Encoding.ASCII.GetBytes(response));
            using var sent = new MemoryStream();
            using var stream = new FeatureBatchChecks.DuplexFixture(reply, sent);
            try
            {
                int result = await Ftp.PassivePort(stream, default);
                Assert(port != 0 && result == port, "Invalid passive port.");
            }
            catch (IOException) when (port == 0) { }
            Assert(Encoding.ASCII.GetString(sent.ToArray()) == command, "Wrong passive command.");
        }
        var pin = new byte[32];
        byte[] changed = (byte[])pin.Clone();
        changed[31] = 1;
        var now = DateTime.UnixEpoch;
        Assert(Ftp.PinnedIdentityError(pin, pin, now, now, now) is null &&
            Ftp.PinnedIdentityError(pin, changed, now, now, now) is not null &&
            Ftp.PinnedIdentityError([], [], now, now, now) is not null &&
            Ftp.PinnedIdentityError(pin, pin, now, now, now.AddSeconds(1)) is not null &&
            Ftp.PinnedIdentityError(pin, pin, now, now, now.AddSeconds(-1)) is not null,
            "Wrong FTPS certificate decision.");
    }

    internal static async Task SavedStatus(string folder)
    {
        var state = new State
        {
            NewsServer = new("news.invalid", 563, "user", "never-print-this", "fixture")
        };
        Storage.Save(state);
        var path = Path.Combine(folder, "state.bin");
        var before = File.ReadAllBytes(path);
        foreach (string command in new[] { "status", "services", "usenet-status", "usenet-sessions" })
        {
            var response = await Commands.ReadSavedQuery([command], default);
            Assert(response is { Ok: true }, command + " would fall through to a running engine.");
            if (command == "usenet-status")
                Assert(response!.Result is NewsServerView { Host: "news.invalid", Configured: true, RouteId: "fixture" },
                    "The saved NNTP status lost its selected route.");
            Assert(!System.Text.Json.JsonSerializer.Serialize(response).Contains("never-print-this"),
                "A status response contained a password.");
        }
        Assert(File.ReadAllBytes(path).SequenceEqual(before), "A read-only query rewrote the state.");
    }

    internal static async Task Bandwidth(string _)
    {
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await BandwidthChecks.Run(engine, deadline.Token);
    }

    internal static void DnsBoundary()
    {
        foreach (var name in new[] { "", ".", "localhost", "host.LOCALHOST.", "hidden.ONION", " abc.i2p. ", "sub.a.I2P.." })
        {
            try { Transport.ValidateWindowsResolverHost(name); }
            catch (IOException) { continue; }
            throw new InvalidOperationException("A private name reached the Windows resolver boundary.");
        }
        Assert(Transport.ValidateWindowsResolverHost("sample.invalid.") == "sample.invalid" &&
            Transport.ValidateWindowsResolverHost("[2001:db8::1]") == "2001:db8::1", "Resolver normalization failed.");
    }

    internal static void TunnelRules()
    {
        var a = new AppRoute("a", "A", @"C:\fixture\App.exe", "route", 34567, false);
        var b = a with { Id = "b", Port = 34568, Executable = @"C:\fixture\B.exe" };
        var config = Engine.BuildWindowsAppTunnel([a, b], new HashSet<string> { "b" }, "192.0.2.53");
        var inbound = config.GetProperty("inbounds")[0];
        var rules = config.GetProperty("route").GetProperty("rules").EnumerateArray().ToArray();
        Assert(inbound.GetProperty("dns_mode").GetString() == "disabled" &&
            !inbound.GetProperty("auto_route").GetBoolean(), "The generated configuration may not set system routes or DNS.");
        Assert(rules.Length == 6 && rules[2].GetProperty("action").GetString() == "reject" &&
            rules[2].GetProperty("port").EnumerateArray().Select(p => p.GetInt32()).SequenceEqual([53, 853]) &&
            rules[^1].GetProperty("action").GetString() == "reject", "Unassigned traffic must be rejected.");
        for (var i = 0; i < 2; i++)
        {
            var rule = rules[i];
            Assert(rule.GetProperty("port").GetInt32() == 53 &&
                rule.GetProperty("override_address").GetString() == "192.0.2.53" &&
                rule.GetProperty("network").GetArrayLength() == i + 1 &&
                rule.GetProperty("outbound").GetString() == (i == 0 ? "app-a" : "app-b"),
                "DNS assignment or UDP capability crossed an application boundary.");
        }
        var noResolver = Engine.BuildWindowsAppTunnel([a], null, "invalid.example");
        Assert(noResolver.GetProperty("route").GetProperty("rules")[0].GetProperty("action").GetString() == "reject",
            "A non-numeric resolver must not enable DNS forwarding.");
    }
}
