using System.Diagnostics;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim warpRegistration = new(1);

    public bool HasWarpRegistration()
    {
        lock (gate) return state.WarpAccount is not null;
    }

    public ImportResult AddPublicPsiphon(string region)
    {
        var config = Profiles.PublicPsiphonProfile(region);
        return Import([(config.ToJsonString(), "Psiphon.json")], enabled: false,
            layout: new(null, false, new() { ["Psiphon.json"] = true }));
    }

    public (string Option, bool Requested) JuicityUnderlay(string id)
    {
        lock (gate)
        {
            var profile = FindJuicity(id);
            var option = profile.JuicityUnderlayOverride switch { true => "on", false => "off", _ => "profile" };
            var requested = Transport.JuicityUnderlayRequested(profile);
            return (option, requested);
        }
    }

    public object SetJuicityUnderlay(string id, string? option = null)
    {
        lock (gate)
        {
            if (option is not null)
            {
                FindJuicity(id).JuicityUnderlayOverride = option switch
                {
                    "on" => true, "off" => false, "profile" => null,
                    _ => throw new FormatException(I18n.Diagnostic("Valid are on, off and profiles.", "247878332338"))
                };
                if (id == state.Settings.LauncherVpnProfile) ResetLauncher();
                Storage.Save(state);
            }
            var (selected, requested) = JuicityUnderlay(id);
            var available = File.Exists(Transport.JuicityUnderlayPath);
            return new { id, option = selected, requested, available, active = requested && available,
                transport = requested && available ? "juicity-udp-underlay" : "tcp" };
        }
    }

    private Profile FindJuicity(string id) =>
        state.Profiles.Find(item => item.Id == id && item.Type == "upstream/juicity")
            ?? throw new FormatException(I18n.Diagnostic("Select a Juicity profile.", "56b49eec8b67"));

    public async Task<ImportResult> RegisterWarp(CancellationToken token)
    {
        using var operation = UnmanagedNetworkOperation("The WARP registration cannot use the Launcher VPN.");
        await warpRegistration.WaitAsync(token);
        string? temporary = null;
        try
        {
            string directory;
            string? account;
            lock (gate)
            {
                directory = state.Settings.ProtocolToolsPath;
                account = state.WarpAccount;
            }
            if (directory.Length == 0) directory = Path.Combine(AppContext.BaseDirectory, "Protocols");
            var program = Path.Combine(directory, "wgcf.exe");
            if (!File.Exists(program)) throw new IOException("wgcf.exe is missing. Install-Cores.ps1 -Core protocols installs it.");
            temporary = Transport.CreatePrivateProtocolDirectory();
            var configPath = Path.Combine(temporary, "wgcf-account.toml");
            var profilePath = Path.Combine(temporary, "wgcf-profile.conf");
            if (account is null)
            {
                await RunWarpTool(program, temporary, ["register", "--accept-tos", "--name", "MultiTunnelDL"], token);
                account = await File.ReadAllTextAsync(configPath, token);
                if (string.IsNullOrWhiteSpace(account)) throw new IOException(I18n.Diagnostic("WGCF does not hold a WARP account.", "268d68a6e153"));
                lock (gate)
                {
                    state.WarpAccount = account;
                    Storage.Save(state);
                }
            }
            else await File.WriteAllTextAsync(configPath, account, token);

            await RunWarpTool(program, temporary, ["generate"], token);
            var config = await File.ReadAllTextAsync(profilePath, token);
            var result = Import([(config, "Cloudflare WARP.conf")], enabled: false,
                layout: new(null, false, new() { ["Cloudflare WARP.conf"] = true }));
            if (result.Errors.Count == 0 && config.Contains("engage.cloudflareclient.com:", StringComparison.OrdinalIgnoreCase))
            {
                lock (gate)
                {
                    if (state.Settings.EndpointAddresses.TryAdd("engage.cloudflareclient.com", "162.159.192.1"))
                    {
                        eligibility.Clear();
                        Storage.Save(state);
                    }
                }
            }
            return result;
        }
        finally
        {
            try
            {
                if (temporary is not null) Directory.Delete(temporary, recursive: true);
            }
            finally { warpRegistration.Release(); }
        }
    }

    private static async Task RunWarpTool(string program, string directory, string[] args, CancellationToken token)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = ManagedHelperProcess.Start(start, "WGCF could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
        await Task.WhenAll(output, errors);
        if (process.ExitCode != 0)
            throw new IOException($"{I18n.Diagnostic("WGCF could take the step", "834f2e832632")} {args[0]} {I18n.Diagnostic("Not completed (exit code)", "012ba5967eb8")} {process.ExitCode}).");
    }

    public object SetJuicityProxyPassword(string id, string? password)
    {
        if (password is { Length: > 0 } && (password.Length is < 8 or > 64 ||
            password.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.'))))
            throw new FormatException(I18n.Diagnostic("The local proxy password needs 8 to 64 letters, numbers, dots, strokes or underscores.", "a7e925e0b9b3"));
        lock (gate)
        {
            var profile = FindJuicity(id);
            profile.LocalProxyPassword = string.IsNullOrEmpty(password) ? null : password;
            profile.Health = "Unchecked";
            profile.Latency = null;
            profile.JitterMs = null;
            profile.ExitAddress = null;
            eligibility.Remove(id);
            if (id == state.Settings.LauncherVpnProfile) ResetLauncher();
            Storage.Save(state);
            return new { id, client = profile.LocalProxyPassword is null ? "rust" : "go" };
        }
    }
}
