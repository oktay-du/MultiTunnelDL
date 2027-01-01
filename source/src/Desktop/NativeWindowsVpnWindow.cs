using System.Diagnostics;
using System.Text.Json;
using MultiTunnelDL.Core;

internal sealed class NativeWindowsVpnWindow : Form
{
    internal sealed record SavedVpn(string Name, string Protocol, string Status, bool Machine)
    {
        public string Caption => $"{Name}  ·  {Protocol}  ·  {Status}" + (Machine ? ("  " + I18n.Get("· All users", "c82adb3f3ad4")) : "");
    }

    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ComboBox profiles = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(SavedVpn.Caption), AccessibleName = I18n.Get("Windows VPN Profile", "bcdac84559ad") };
    private readonly Label status = MainWindow.MakeLabel("", Color.Silver);
    private readonly Button dial = MainWindow.Button(I18n.Get("Connecting in Windows …", "cfceb9c901ec"), true);
    private readonly Button allow = MainWindow.Button(I18n.Get("Release as an HTTP download route", "4a74e992e649"));

    internal NativeWindowsVpnWindow(Engine engine, Action openHostProtection)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("Windows VPN for downloads", "95061a1270c6"), new Size(740, 266));
        var grid = ServicesWindow.Grid(this, 5);
        ServicesWindow.Row(grid, I18n.Get("Windows VPN Profile", "bcdac84559ad"), profiles, 0);
        var heading = MainWindow.MakeLabel(I18n.Get("L2TP/IPsec and SSTP are connected by Windows. Access data remains in the Windows dialog.", "8dc1c06dca3a"), Color.WhiteSmoke);
        ServicesWindow.Row(grid, "", heading, 1);
        var browser = MainWindow.Button(I18n.Get("Setting up Windows VPN …", "6ca623c49efe"));
        var host = MainWindow.Button(I18n.Get("Host VPN protection …", "b8e9ed251128"));
        var reload = MainWindow.Button(I18n.Get("Update status", "c761bfb1ec27"));
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([dial, browser, reload, host]);
        ServicesWindow.Row(grid, "", actions, 2);
        status.MaximumSize = new Size(550, 0);
        ServicesWindow.Row(grid, "", status, 3);
        var bottom = MainWindow.Toolbar();
        bottom.Controls.Add(allow);
        ServicesWindow.Row(grid, "", bottom, 4);
        dial.Enabled = allow.Enabled = false;
        profiles.SelectedIndexChanged += (_, _) => dial.Enabled = profiles.SelectedItem is SavedVpn;
        dial.Click += (_, _) => RunUiAction(() =>
        {
            if (profiles.SelectedItem is not SavedVpn selected) return;
            var book = Path.Combine(Environment.GetFolderPath(selected.Machine ?
                Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk");
            if (!File.Exists(book)) { OpenSettings(); return; }
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "rasphone.exe")) { UseShellExecute = true };
            foreach (var argument in new[] { "-f", book, "-d", selected.Name }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            status.Text = I18n.Get("Windows connection dialog opens, then updates the status.", "55aabf124230");
        });
        browser.Click += (_, _) => RunUiAction(OpenSettings);
        reload.Click += async (_, _) => await LoadProfiles();
        host.Click += (_, _) => RunUiAction(() => { openHostProtection(); UpdateProtection(); });
        allow.Click += (_, _) => RunUiAction(() => { engine.AllowNativeWindowsDownloads(!engine.NativeDownloadAllowed()); UpdateProtection(); });
        Shown += async (_, _) => await LoadProfiles();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
    }

    private async Task LoadProfiles()
    {
        status.Text = I18n.Get("Windows VPN profiles are read …", "c4cafe5b575a");
        try
        {
            var selected = profiles.SelectedItem as SavedVpn;
            var entries = await ReadWindowsProfiles(lifetime.Token);
            if (IsDisposed) return;
            profiles.DataSource = entries;
            if (selected is not null)
                profiles.SelectedItem = entries.FirstOrDefault(item => item.Name == selected.Name && item.Machine == selected.Machine);
            dial.Enabled = profiles.SelectedItem is SavedVpn;
            UpdateProtection();
            if (entries.Length == 0) status.Text = I18n.Get("Windows does not store a native VPN profile. Select Set up Windows VPN.", "38936c996769");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
    }

    internal static async Task<SavedVpn[]> ReadWindowsProfiles(CancellationToken token)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8 };
        const string command = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $items = @(Get-VpnConnection) + @(Get-VpnConnection -AllUserConnection)
            $records = @($items | ForEach-Object {
                [pscustomobject]@{ Name=$_.Name; Protocol=[string]$_.TunnelType
                    Status=[string]$_.ConnectionStatus; Machine=[bool]$_.AllUserConnection }
            })
            ConvertTo-Json -InputObject $records -Compress
            """;
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", command })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException(I18n.Get("Windows VPN profiles could not be read.", "d40f1d3e1800"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            await errors;
            if (process.ExitCode != 0) throw new IOException(I18n.Get("Windows could not read the VPN profile list.", "a70eee4dd7de"));
            return JsonSerializer.Deserialize<SavedVpn[]>(await output) ?? [];
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            token.ThrowIfCancellationRequested();
            throw new IOException(I18n.Get("Windows does not respond to the VPN profile query.", "924d65af4843"));
        }
    }

    private void UpdateProtection()
    {
        engine.RefreshHostNetwork();
        var adapter = engine.NativeDownloadAdapter();
        bool enabled = engine.NativeDownloadAllowed();
        allow.Enabled = adapter is not null;
        allow.Text = enabled ? I18n.Get("Blocking the HTTP download route", "6ddb81d6768d") : I18n.Get("Release as an HTTP download route", "4a74e992e649");
        status.Text = adapter is null ? I18n.Get("For downloads, protect a connected Windows VPN under Host VPN.", "f0abe6df4487") :
            enabled ? $"{adapter.Name} {I18n.Get("· Select the route Windows-VPN in the download.", "bdf3f6ed05f7")}" :
            $"{adapter.Name} {I18n.Get("· Connected protected. The HTTP download route can now be shared.", "1547307ee1e5")}";
    }

    private void RunUiAction(Action action)
    {
        try { action(); }
        catch (Exception error) { status.Text = I18n.Display(error.Message); }
    }

    private static void OpenSettings()
    {
        using var process = Process.Start(new ProcessStartInfo("ms-settings:network-vpn") { UseShellExecute = true });
    }
}
