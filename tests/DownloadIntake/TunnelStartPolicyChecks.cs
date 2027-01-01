using MultiTunnelDL.Core;
using System.Text.Json;

internal static class TunnelStartPolicyChecks
{
    internal static async Task Run()
    {
        string absentCore = Path.Combine(Storage.Root, "unused-core.exe");
        var endpoints = new Dictionary<string, string>();
        var warp = new Profile("warp-fixture", "WARP fixture", "sing-box/wireguard", """{"type":"wireguard"}""");
        var surfshark = warp with { Id = "surfshark-fixture", Name = "Surfshark fixture" };
        var chain = new Profile("chain-fixture", "Ordered fixture", Transport.ChainProfileType,
            JsonSerializer.Serialize(new[] { warp, surfshark }, Storage.Json));

        await Reject(() => Transport.OpenChain(chain, absentCore, "", endpoints, "1.1.1.1", "", CancellationToken.None, null!),
            "check the Windows adapter");
        await Reject(() => Transport.Open(warp, absentCore, endpoints, CancellationToken.None), "check the Windows adapter");
        var upstream = new Profile("upstream-fixture", "Upstream fixture", "upstream/shadowquic",
            """{"type":"shadowquic","server":"192.0.2.1"}""");
        await Reject(() => Transport.Open(upstream, Storage.Root, endpoints, CancellationToken.None), "check the Windows adapter");

        await using var offline = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        await Reject(() => Task.FromResult(Engine.TunnelStartApproval.Check(offline, chain)), "active engine");
        await using var localTests = new Engine(false, allowLocalTestProxy: true, offlineFixture: true);
        await Reject(() => Task.FromResult(Engine.TunnelStartApproval.Check(localTests, chain)), "active engine");
        await Reject(() => Transport.OpenLoopbackFixture(upstream, Storage.Root, CancellationToken.None), "loopback address");

        var loopback = upstream with { Data = """{"type":"shadowquic","server":"127.0.0.1"}""" };
        Transport.CheckLoopbackFixture(loopback);
        await Reject(() => Transport.OpenLoopbackFixture(
            loopback with { Data = """{"type":"shadowquic","server":"localhost"}""" }, Storage.Root, CancellationToken.None),
            "loopback address");
        await Reject(() => Transport.OpenLoopbackFixture(chain, absentCore, CancellationToken.None), "loopback address");

        using var plainHttp = Transport.OpenLocalHttp();
        await Reject(() => Transport.OpenThroughAppVpn(chain, warp, absentCore, plainHttp, endpoints, "1.1.1.1", "",
            CancellationToken.None, () => throw new InvalidOperationException("There was no relay to release.")), "app VPN replacement");

        Console.WriteLine("Unprotected launch paths denied, pure loopback fixture detected. No sockets or auxiliary processes started.");
    }

    private static async Task Reject(Func<Task> action, string expectedMessage)
    {
        try { await action(); }
        catch (IOException error) when (error.Message.Contains(expectedMessage, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected a start policy rejection containing '{expectedMessage}'.");
    }
}
