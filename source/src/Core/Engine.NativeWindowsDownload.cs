namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public const string NativeWindowsRoute = "windows-ras-download";
    private readonly Profile nativeWindowsRoute = new(NativeWindowsRoute, "Windows VPN as a download route", "windows/ras", "");

    public HostVpnAdapter? NativeDownloadAdapter()
    {
        lock (gate) return AvailableNativeDownloadAdapter(ReadHostNetwork());
    }

    public bool NativeDownloadAllowed()
    {
        lock (gate) return state.Settings.NativeWindowsDownloadAdapter.Length != 0 && NativeDownloadAdapter() is { } adapter &&
            state.Settings.NativeWindowsDownloadAdapter.Equals(adapter.Id, StringComparison.OrdinalIgnoreCase);
    }

    public void AllowNativeWindowsDownloads(bool allow)
    {
        lock (gate)
        {
            var previous = state.Settings.NativeWindowsDownloadAdapter;
            var adapter = allow ? NativeDownloadAdapter() ??
                throw new IOException(I18n.Diagnostic("A connected Windows RAS VPN with active MultiTunnelDL host VPN protection is required.", "8cd369a46284")) : null;
            state.Settings.NativeWindowsDownloadAdapter = adapter?.Id ?? "";
            try { Storage.Save(state); }
            catch { state.Settings.NativeWindowsDownloadAdapter = previous; throw; }
            if (!allow)
                foreach (var transfer in running.Values.Where(item => item.ProfileId == NativeWindowsRoute))
                    transfer.Cancellation.Cancel();
        }
    }

    private static HostVpnAdapter? AvailableNativeDownloadAdapter(HostVpnView? host) =>
        AppTunnelHostReady(host) ? host!.Adapters.FirstOrDefault(adapter =>
            adapter.Id == host.AdapterId && adapter.VpnHint == HostVpn.NativeVpnHint && adapter.Up) : null;

    private Transport OpenNativeDownload(string adapterId)
    {
        lock (gate)
        {
            var current = AvailableNativeDownloadAdapter(HostVpn.Status());
            if (current?.Id != adapterId || state.Settings.NativeWindowsDownloadAdapter != adapterId)
                throw new IOException(I18n.Diagnostic("The selected Windows VPN is no longer protected connected.", "a6755119927f"));
        }
        return Transport.OpenWindowsAdapter(adapterId, allowLoopback: false, useAdapterDns: true);
    }
}
