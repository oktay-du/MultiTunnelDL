namespace MultiTunnelDL.Core;

public sealed record NzbLocalClients(bool NzbGetInstalled, bool SabnzbdInstalled);

public sealed partial class Engine
{
    public const string AutoNzbClient = "@nzb-auto";

    public static NzbLocalClients LocalNzbClients() => new(
        FindInstalledNzbClient("NZBGet", "nzbget.exe") is not null,
        FindInstalledNzbClient("SABnzbd", "SABnzbd.exe") is not null);

    public static ServiceView[] InstalledNzbBridges()
    {
        List<ServiceView> clients = [];
        if (FindInstalledNzbClient("NZBGet", "nzbget.exe") is not null)
            clients.Add(new(VpnNzbGet, "nzbget", "", false));
        if (FindInstalledNzbClient("SABnzbd", "SABnzbd-console.exe") is not null)
            clients.Add(new(VpnSabnzbd, "sabnzbd", "", false));
        return clients.ToArray();
    }

    public string? PreferredExternalNzbClient()
    {
        lock (gate)
        {
            var choices = state.Services.Where(item => item.Kind is "nzbget" or "sabnzbd").ToArray();
            var preference = state.Settings.DefaultNzbClient;
            if (BridgeTarget(preference) is not null) return preference;
            if (preference.Length != 0 && preference != AutoNzbClient)
            {
                var name = FindAccount(preference) is { Provider: "usenet" } account ? account.Client : preference;
                if (choices.FirstOrDefault(service => service.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } chosen)
                    return chosen.Name;
            }
            if (LauncherEnabled || preference == AutoNzbClient && state.NewsServer is { RouteId: not DirectRoute })
            {
                var bridge = InstalledNzbBridges().FirstOrDefault();
                if (bridge != null) return bridge.Name;
            }
            return PickExternalNzbClient(choices, LocalNzbClients())?.Name;
        }
    }

    internal static Service? PickExternalNzbClient(IEnumerable<Service> choices, NzbLocalClients installed) =>
        choices.OrderBy(service => (service.Kind, installed) switch
        {
            ("nzbget", { NzbGetInstalled: true }) => 0,
            ("sabnzbd", { SabnzbdInstalled: true }) => 1,
            ("nzbget", _) => 2,
            _ => 3
        }).FirstOrDefault();

    private static string? FindInstalledNzbClient(string directory, string executable) =>
        new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") }
            .Where(path => path.Length > 0).Select(path => Path.Combine(path, directory, executable)).FirstOrDefault(File.Exists);
}
