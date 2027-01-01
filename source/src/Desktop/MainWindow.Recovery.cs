using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void EditBrowserRules() => Safe(() =>
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Browser routing rules", "68bf22fee49e"), new Size(665, 226));
        var rows = ServicesWindow.Grid(dialog, 5);
        var rules = engine.BrowserRules();
        var region = new CheckBox { Text = I18n.Get("Country domains of your own region via the protected system VPN", "17d84fdccd10"), AutoSize = true, Checked = rules.RegionalOnHostVpn };
        var microsoft = new CheckBox { Text = I18n.Get("Microsoft services via the protected system VPN", "4033ceb44c06"), AutoSize = true, Checked = rules.MicrosoftOnHostVpn };
        var ads = Button(I18n.Get("Configure DNS filters …", "06c01a14c354"));
        ads.Click += (_, _) => EditDomainFilters();
        ServicesWindow.Row(rows, "", ads, 0);
        ServicesWindow.Row(rows, "", region, 1);
        ServicesWindow.Row(rows, "", microsoft, 2);
        ServicesWindow.Row(rows, "", MakeLabel(I18n.Get("In Tor mode, all permitted destinations remain routed via Tor.", "c0334025e6d6"), Muted), 3);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        save.DialogResult = DialogResult.OK;
        ServicesWindow.Actions(dialog, rows, save, 4);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            engine.SaveBrowserRules(new(rules.BlockAds, region.Checked, microsoft.Checked));
    });

    private void OpenRecovery() => Safe(() =>
    {
        var list = engine.RecoveryAdapters().Select(adapter => new RouteServiceChoice(adapter.Id, adapter.Label)).ToArray();
        var byeDpi = new CheckBox { Text = I18n.Get("ByeDPI as a second attempt for Xray with TLS over TCP", "aebdfc596b1c"), AutoSize = true };
        ConnectionTestDialog(I18n.Get("Connection Fixer for the App VPN", "8563b01f878c"), I18n.Get("WLAN / Ethernet", "81d1984f21a5"), list, null,
            I18n.Get("The fixer checks encrypted Xray TCP and WireGuard profiles, including registered WARP.", "436ef4076098"),
            I18n.Get("Search for connection", "422960a24fff"), async (route, _, progress, token) =>
            {
                var result = await engine.RecoverLauncher(route, progress, token, allowByeDpi: byeDpi.Checked);
                return $"{result.Profile} · {result.Exit} · App tunnels ready{(result.ByeDpi ? " · ByeDPI" : "")}";
            }, byeDpi);
    });

    private void CheckRecoveryProfiles() => Safe(() =>
    {
        var list = engine.RecoveryAdapters().Select(adapter => new RouteServiceChoice(adapter.Id, adapter.Label)).ToArray();
        ConnectionTestDialog(I18n.Get("Checking more tunnels for sharing", "6bff23f11a71"), I18n.Get("WLAN / Ethernet", "81d1984f21a5"), list, null,
            I18n.Get("Check up to 32 active Xray or WireGuard profiles one after the other and note confirmed public outputs.", "b32df9e89c66"),
            I18n.Get("Checking profiles", "6d23533c2df8"), async (route, _, progress, token) =>
            {
                var result = await engine.RecoverLauncher(route, progress, token, adopt: false);
                return $"{result.Working}/{result.Tried} Recommendation attainable {result.Profile} · {result.Exit}";
            });
    });

    private void CheckIncomingPeers(IWin32Window? owner = null) => Safe(() =>
    {
        var list = engine.BrowserRoutes().Where(route => !route.Id.StartsWith("tor-", StringComparison.Ordinal)).ToArray();
        ConnectionTestDialog(I18n.Get("Checking incoming BitTorrent peers", "164a620f477a"), I18n.Get("Receipt profile", "5431f63ff701"), list,
            list.Prepend(new("", I18n.Get("No counter-test", "6927c8a3bb44"))).ToArray(),
            I18n.Get("A second public IP confirms receipt with a BitTorrent handshake and a verified data block.", "053a9fa418bb"),
            I18n.Get("Checking the bin", "e21373ed7cb2"), async (inbound, observer, _, token) =>
            {
                var result = await engine.CheckIncomingPeer(inbound, observer, token);
                return result.Status + (result.Port is int port ? $" · Port {port}" : "");
            }, owner: owner);
    });

    private void ConnectionTestDialog(string title, string label, RouteServiceChoice[] choices,
        RouteServiceChoice[]? observers, string description, string action,
        Func<string, string?, IProgress<string>, CancellationToken, Task<string>> test, CheckBox? option = null, IWin32Window? owner = null)
    {
        using var dialog = new Form();
        using var cancellation = new CancellationTokenSource();
        ServicesWindow.Style(dialog, title, new Size(720, option is null ? 225 : 260));
        var grid = ServicesWindow.Grid(dialog, option is null ? 5 : 6);
        var choice = Picker(choices);
        var observer = Picker(observers ?? []);
        ServicesWindow.Row(grid, label, choice, 0);
        if (observers is not null) ServicesWindow.Row(grid, I18n.Get("Counter-sample on", "b0679d828c38"), observer, 1);
        var hint = MakeLabel(description, Muted);
        hint.MaximumSize = new Size(500, 0);
        ServicesWindow.Row(grid, "", hint, 2);
        var status = MakeLabel(choices.Length == 0 ? I18n.Get("No suitable connection available.", "585d89862ef0") : "", Accent);
        status.MaximumSize = new Size(500, 0);
        ServicesWindow.Row(grid, "", status, 3);
        var run = Button(action, true);
        run.Enabled = choices.Length > 0;
        if (option is not null) ServicesWindow.Row(grid, "", option, 4);
        ServicesWindow.Actions(dialog, grid, run, option is null ? 4 : 5);
        dialog.FormClosing += (_, _) => cancellation.Cancel();
        run.Click += async (_, _) =>
        {
            if (choice.SelectedItem is not RouteServiceChoice selected) return;
            var second = (observer.SelectedItem as RouteServiceChoice)?.Id;
            run.Enabled = choice.Enabled = observer.Enabled = false;
            if (option is not null) option.Enabled = false;
            status.Text = I18n.Get("Test running …", "cc5636227b04");
            try
            {
                var progress = new Progress<string>(text => { if (!dialog.IsDisposed) status.Text = text; });
                var result = await test(selected.Id, string.IsNullOrEmpty(second) ? null : second, progress, cancellation.Token);
                if (!dialog.IsDisposed) status.Text = result;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!dialog.IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                if (!dialog.IsDisposed)
                {
                    run.Enabled = choice.Enabled = observer.Enabled = true;
                    if (option is not null) option.Enabled = true;
                }
            }
        };
        dialog.ShowDialog(owner ?? this);

        static ComboBox Picker(RouteServiceChoice[] values) => new()
        { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(RouteServiceChoice.Name), DataSource = values };
    }
}
