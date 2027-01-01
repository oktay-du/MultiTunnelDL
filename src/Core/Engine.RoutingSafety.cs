namespace MultiTunnelDL.Core;

public sealed record RoutingSafetyView(bool Unsafe, bool RequireApplicationVpn, bool AllowPhysicalUnderlay);

public sealed partial class Engine
{
    public RoutingSafetyView RoutingSafety()
    {
        lock (gate)
        {
            var settings = state.Settings;
            return new(settings.UnsafeRouting, !settings.UnsafeRouting || settings.RequireApplicationVpn,
                settings.UnsafeRouting && settings.AllowPhysicalUnderlay);
        }
    }

    public RoutingSafetyView SetRoutingSafety(bool unsafeMode, bool requireApplicationVpn, bool allowPhysicalUnderlay)
    {
        lock (gate)
        {
            var settings = state.Settings;
            var next = new RoutingSafetyView(unsafeMode, !unsafeMode || requireApplicationVpn, unsafeMode && allowPhysicalUnderlay);
            var previous = RoutingSafety();
            if (next == previous) return previous;
            var oldServices = settings.DirectServices;
            settings.UnsafeRouting = next.Unsafe;
            settings.RequireApplicationVpn = next.RequireApplicationVpn;
            settings.AllowPhysicalUnderlay = next.AllowPhysicalUnderlay;
            if (!next.Unsafe || !previous.Unsafe) settings.DirectServices = [];
            try { Storage.Save(state); }
            catch
            {
                settings.UnsafeRouting = previous.Unsafe;
                settings.RequireApplicationVpn = previous.RequireApplicationVpn;
                settings.AllowPhysicalUnderlay = previous.AllowPhysicalUnderlay;
                settings.DirectServices = oldServices;
                throw;
            }
            foreach (var seed in torrentSeeds.Values) seed.Cancellation.Cancel();
            recoveredRoute = null;
            StopPortableTor();
            CancelAllRouteTraffic();
            ResetLauncher();
            return next;
        }
    }

    internal static bool UnderlayPermitted(HostVpnView? host, bool allowPhysical) => UnderlayAdapter(host, allowPhysical) is not null;

    private static string? UnderlayAdapter(HostVpnView? host, bool allowPhysical)
    {
        if (AppTunnelHostReady(host)) return host!.AdapterId;
        if (!allowPhysical || host is null) return null;
        var defaults = new[] { host.DefaultIpv4, host.DefaultIpv6 }
            .Select(name => host.Adapters.FirstOrDefault(adapter => adapter.Up && adapter.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .OfType<HostVpnAdapter>().ToArray();
        if (defaults.Any(adapter => adapter.VpnHint is not null)) return null;
        if (host.ProtectionInstalled)
            return host.AdapterId is { } id && !host.ExcludedAdapters.Contains(id, StringComparer.OrdinalIgnoreCase) &&
                host.RoutesThroughSelection && host.AllowUnprotected &&
                defaults.Any(adapter => adapter.Physical && adapter.Id == host.AdapterId) ? host.AdapterId : null;
        return defaults.FirstOrDefault(adapter => adapter.Physical && !host.ExcludedAdapters.Contains(adapter.Id, StringComparer.OrdinalIgnoreCase))?.Id;
    }

    private bool TunnelUnderlayReady() => WindowsDownloadAdapter() is not null;

    internal sealed class TunnelStartApproval
    {
        private readonly Engine engine;
        private readonly Profile profile;
        private readonly string adapter;

        private TunnelStartApproval(Engine engine, Profile profile, string adapter)
        {
            this.engine = engine;
            this.profile = profile;
            this.adapter = adapter;
        }

        internal static TunnelStartApproval Check(Engine engine, Profile profile) =>
            new(engine, profile, ReadApprovedAdapter(engine));

        internal void Recheck(Profile candidate)
        {
            if (!ReferenceEquals(profile, candidate) ||
                !string.Equals(adapter, ReadApprovedAdapter(engine), StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The tunnel profile or its tested Windows adapter was changed before launch.", "75254faab39c"));
        }

        private static string ReadApprovedAdapter(Engine engine)
        {
            lock (engine.gate)
            {
                if (!engine.BackgroundNetworkEnabled || engine.lifetime.IsCancellationRequested)
                    throw new IOException(I18n.Diagnostic("The tunnel core cannot be started without an active engine with adapter check.", "93b66356a292"));
                bool allowPhysical = engine.state.Settings.UnsafeRouting && engine.state.Settings.AllowPhysicalUnderlay;
                // Read the policy again without invoking the Engine's automatic filter rebind.
                return UnderlayAdapter(HostVpn.Status(), allowPhysical)
                    ?? throw new IOException(I18n.Diagnostic("The tunnel is waiting for the shared Windows adapter with active program filter.", "08ff792e31de"));
            }
        }
    }
}
