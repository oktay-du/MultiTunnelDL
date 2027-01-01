using MultiTunnelDL.Core;

internal sealed class QbitWikiWindow : Form
{
    private readonly CancellationTokenSource lifetime = new();
    internal TorrentPluginSelection? Selection { get; private set; }

    internal QbitWikiWindow(Engine engine)
    {
        ServicesWindow.Style(this, "MultiTunnelDL · qBittorrent-Wiki-Suchplugins", new Size(950, 600));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 105));
        Controls.Add(layout);
        var toolbar = MainWindow.Toolbar();
        var filter = new TextBox { Width = 168, PlaceholderText = I18n.Get("Filter name or provider", "ef2ac97ca20e") };
        var routes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(RouteServiceChoice.Name), Width = 265 };
        routes.Items.AddRange(engine.GopeedPreviewRoutes().Cast<object>().ToArray());
        var load = MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
        var check = MainWindow.Button(I18n.Get("Checking the route", "e00ae353bdfe"));
        var select = MainWindow.Button(I18n.Get("Select for search", "eb431da3357a"), true);
        var install = MainWindow.Button(I18n.Get("Installing in qBittorrent", "9861c798dc26"));
        var copySource = MainWindow.Button(I18n.Get("Copying script link", "347c4c6c20fb"));
        var clients = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ServiceView.Name), Width = 175 };
        clients.AccessibleName = I18n.Get("qBittorrent client for plugin management", "d11f0f35d9b6");
        clients.Items.AddRange(engine.ListServices().Where(service => service.Kind == "qbittorrent").Cast<object>().ToArray());
        if (clients.Items.Count > 0) clients.SelectedIndex = 0;
        load.Enabled = routes.Items.Count > 0;
        check.Enabled = false;
        select.Enabled = false;
        toolbar.Controls.AddRange([filter, routes, load, check, select]);
        layout.Controls.Add(toolbar, 0, 0);
        var installBar = MainWindow.Toolbar();
        installBar.Controls.AddRange([clients, install, copySource]);
        layout.Controls.Add(installBar, 0, 1);
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
            MultiSelect = false, BackColor = BackColor, ForeColor = ForeColor };
        list.Columns.Add("Suchplugin", 260);
        list.Columns.Add("Version", 85);
        list.Columns.Add(I18n.Get("Author", "07280b6aeabd"), 150);
        list.Columns.Add(I18n.Get("Accessibility", "5184cdf332a9"), 110);
        list.Columns.Add(I18n.Get("Updated by Wiki", "e4e34bfb5ed3"), 145);
        list.Columns.Add(I18n.Get("Search / Installation", "bdfb0ad4e8f3"), 165);
        layout.Controls.Add(list, 0, 2);
        var detail = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Text = routes.Items.Count == 0 ? I18n.Get("Set up a protected app route for app search and catalog updates.", "295a471f53cf") : I18n.Get("Select search plugin.", "bd958e5fcfa5") };
        layout.Controls.Add(detail, 0, 3);
        var entries = engine.LocalQbitPluginCatalog();
        var installed = new Dictionary<string, TorrentClientPlugin>(StringComparer.Ordinal);
        bool busy = false;
        bool clientPluginsLoaded = false;
        QbitWikiPlugin? Selected() => list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as QbitWikiPlugin;
        TorrentClientPlugin? Installed(QbitWikiPlugin entry) => Engine.QbitCatalogPluginId(entry) is string id
            ? installed.GetValueOrDefault(id) : null;
        list.SelectedIndexChanged += (_, _) =>
        {
            var item = list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as QbitWikiPlugin;
            UpdateActions(item);
            if (item is not null) detail.Text = string.Join(Environment.NewLine,
                item.Website, item.Script ?? I18n.Get("The wiki does not mention a direct script link.", "06f35709b3a9"), item.Notes);
        };
        filter.TextChanged += (_, _) => Fill();
        copySource.Click += (_, _) =>
        {
            if (Selected()?.Script is { } link) Clipboard.SetText(link);
        };
        clients.SelectedIndexChanged += async (_, _) => await LoadInstalled();
        Shown += async (_, _) => await LoadInstalled();
        install.Click += async (_, _) =>
        {
            if (Selected() is not { } item || clients.SelectedItem is not ServiceView service) return;
            if (Installed(item) is { } plugin)
            {
                await Execute(async () =>
                {
                    var plugins = await engine.SetQbitPlugin(service.Name, plugin.Id, !plugin.Enabled, lifetime.Token);
                    if (IsDisposed) return;
                    SetInstalled(plugins);
                    detail.Text = $"{plugin.Name} · in {service.Name} {(plugin.Enabled ? "deaktiviert" : "aktiviert")}.";
                });
                return;
            }
            if (MessageBox.Show(this, $"{I18n.Get("The script is from", "255a5d876467")} {service.Name} loaded and executed there as Python code.\n\n{item.Script}\n\nInstall this plugin?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await Execute(async () =>
            {
                var added = await engine.InstallQbitCatalogPlugin(service.Name, item, lifetime.Token);
                if (IsDisposed) return;
                installed[added.Id] = added;
                Fill();
                detail.Text = $"{added.Name} · Installation in {service.Name} {I18n.Get("Confirmed.", "0744a04ac643")}";
            });
        };
        select.Click += (_, _) =>
        {
            if (routes.SelectedItem is not RouteServiceChoice route || list.SelectedItems.Count != 1 ||
                list.SelectedItems[0].Tag is not QbitWikiPlugin item || !Engine.QbitWikiSearchAvailable(item)) return;
            Selection = new("qBittorrent-Wiki", item.Id, "all", item.Name, route.Id, item.Website);
            DialogResult = DialogResult.OK;
        };
        load.Click += async (_, _) =>
        {
            if (routes.SelectedItem is not RouteServiceChoice route) return;
            await Execute(async () =>
            {
                var updated = await engine.QbitWikiCatalog(route.Id, lifetime.Token);
                if (IsDisposed) return;
                entries = engine.ApplyQbitPluginSources(Engine.OfficialQbitPlugins().Concat(updated));
                Fill();
                detail.Text = $"{entries.Length} Suchplugins · {updated.Length} {I18n.Get("from the wiki.", "6503ae502a2d")}";
            });
        };
        check.Click += async (_, _) =>
        {
            if (routes.SelectedItem is not RouteServiceChoice route || list.SelectedItems.Count != 1 ||
                list.SelectedItems[0].Tag is not QbitWikiPlugin item) return;
            await Execute(async () =>
            {
                var result = await engine.ProbeQbitWiki(route.Id, item.Id, lifetime.Token);
                if (IsDisposed) return;
                var probe = result.Results.Single();
                detail.Text = $"{item.Name} · {result.Protocol} · {result.Country ?? result.GeoStatus}" + Environment.NewLine +
                    $"{probe.Endpoint} · {probe.Outcome}" + (probe.HttpStatus is int status ? $" (HTTP {status})" : "") +
                    Environment.NewLine + "The HTTPS homepage of the provider was measured.";
            });
        };
        if (routes.Items.Count > 0) routes.SelectedIndex = 0;
        Fill();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();

        async Task LoadInstalled()
        {
            installed.Clear();
            clientPluginsLoaded = false;
            Fill();
            if (clients.SelectedItem is not ServiceView service) return;
            await Execute(async () =>
            {
                var plugins = await engine.TorrentPlugins(service.Name, lifetime.Token);
                if (!IsDisposed) SetInstalled(plugins);
            });
        }

        void SetInstalled(TorrentClientPlugin[] plugins)
        {
            installed.Clear();
            foreach (var plugin in plugins) installed[plugin.Id] = plugin;
            clientPluginsLoaded = true;
            Fill();
        }

        async Task Execute(Func<Task> action)
        {
            busy = true;
            load.Enabled = check.Enabled = select.Enabled = routes.Enabled = install.Enabled = clients.Enabled = filter.Enabled = false;
            try { await action(); }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or
                OperationCanceledException or System.Text.Json.JsonException)
            { if (!IsDisposed) detail.Text = I18n.Display(error.Message); }
            finally
            {
                if (!IsDisposed)
                {
                    busy = false;
                    load.Enabled = routes.Enabled = routes.Items.Count > 0;
                    clients.Enabled = filter.Enabled = true;
                    UpdateActions(list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as QbitWikiPlugin : null);
                }
            }
        }

        void UpdateActions(QbitWikiPlugin? item)
        {
            check.Enabled = !busy && item?.Public == true && !item.Id.StartsWith("official-", StringComparison.Ordinal) && routes.SelectedItem is not null;
            select.Enabled = !busy && routes.SelectedItem is not null && item is not null && Engine.QbitWikiSearchAvailable(item);
            var plugin = item is null ? null : Installed(item);
            install.Text = plugin is null ? I18n.Get("Installing in qBittorrent", "9861c798dc26") : plugin.Enabled ? I18n.Get("Deactivate", "7a86e994b5dd") : I18n.Get("Activation", "cfc694292805");
            install.Enabled = !busy && clientPluginsLoaded && clients.SelectedItem is not null && item is not null &&
                (plugin is not null || Engine.QbitPluginCanInstall(item));
            copySource.Enabled = item?.Script is not null;
        }

        void Fill()
        {
            var selectedId = Selected()?.Id;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var item in entries.Where(entry => (entry.Name + " " + entry.Website).Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                var scope = item.Id.StartsWith("official-", StringComparison.Ordinal) ? "Officially" : item.Public ? "Public" : "Private";
                var plugin = Installed(item);
                var availability = plugin is not null ? plugin.Enabled ? "Active" : I18n.Get("Installed, inactive", "c34b1626c5fb") :
                    Engine.QbitWikiSearchAvailable(item) ? I18n.Get("App search", "4e14ba7c87a3") :
                    Engine.QbitPluginCanInstall(item) ? I18n.Get("Installable in qBittorrent", "74afed9172df") : I18n.Get("Source link in detail", "aa43ea2890aa");
                var row = list.Items.Add(new ListViewItem([item.Name, item.Version, item.Author, scope, item.Updated, availability]) { Tag = item });
                row.Selected = item.Id == selectedId;
            }
            list.EndUpdate();
            UpdateActions(Selected());
        }
    }
}
