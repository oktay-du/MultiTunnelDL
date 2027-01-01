using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public async Task<object> ExportWindowsAppRouting(string path, CancellationToken token)
    {
        AppRoute[] assignments;
        lock (gate) assignments = IndividualWindowsAppRoutes();
        if (assignments.Any(entry => entry.Executable.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            entry.Executable.IndexOfAny(['?', '*']) >= 0))
            throw new IOException(I18n.Diagnostic("ProxiFyre requires a normal full Windows path without a placeholder.", "e445ad3f7d4a"));
        var configuration = new
        {
            logLevel = "Info",
            bypassLan = false,
            proxies = assignments.OrderByDescending(entry => entry.Executable.Length).Select(entry => new
            {
                appNames = new[] { entry.Executable },
                socks5ProxyEndpoint = $"127.0.0.1:{entry.Port}",
                socks5Transport = "TCP",
                supportedProtocols = new[] { "TCP", "UDP" },
                supportedAddressFamilies = new[] { "IPv4", "IPv6" }
            }).ToArray()
        };
        path = Path.GetFullPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true))
                await JsonSerializer.SerializeAsync(output, configuration, new JsonSerializerOptions { WriteIndented = true }, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: false);
        }
        finally { File.Delete(temporary); }
        return new { path, rules = assignments.Length };
    }

    private AppRoute[] IndividualWindowsAppRoutes()
    {
        var assignments = state.AppRoutes.Where(entry => entry.ProfileId != SystemAppVpn).ToArray();
        if (assignments.Length == 0) throw new IOException(I18n.Diagnostic("First, assign an EXE to its own tunnel.", "bd1c81fad412"));
        if (assignments.Any(entry => !Path.IsPathFullyQualified(entry.Executable) || !File.Exists(entry.Executable) ||
            entry.Port is < 1024 or > 65535 ||
            !state.Profiles.Any(profile => profile.Id == entry.ProfileId && !IsApplicationProfile(profile))))
            throw new IOException(I18n.Diagnostic("At least one EXE, its port or its order route is invalid.", "518ebcd6fcde"));
        return assignments;
    }
}
