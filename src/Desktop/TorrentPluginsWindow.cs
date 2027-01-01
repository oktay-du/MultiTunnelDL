using MultiTunnelDL.Core;
using System.Text.Json;

internal sealed class TorrentPluginsWindow : Form
{
    private readonly Engine engine;
    private readonly ComboBox client = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly ComboBox plugin = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, FormattingEnabled = true };
    private readonly ComboBox category = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly Label info = MainWindow.MakeLabel("", Color.Silver);
    private readonly Button apply = MainWindow.Button(I18n.Get("Use for search", "e5155d80b928"), true);
    private readonly CancellationTokenSource lifetime = new();

    internal TorrentPluginSelection? Selection { get; private set; }

    internal TorrentPluginsWindow(Engine engine, bool inline = false)
    {
        this.engine = engine;
        ServicesWindow.Style(this, "MultiTunnelDL · Torrent-Plugins", new Size(620, 250));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), ColumnCount = 2, RowCount = 5 };
        grid.ColumnStyles.Add(new(SizeType.Absolute, 168));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.Absolute, 39));
        grid.RowStyles.Add(new(inline ? SizeType.Percent : SizeType.Absolute, inline ? 100 : 39));
        grid.RowStyles.Add(new(SizeType.Absolute, inline ? 0 : 39));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        client.DisplayMember = nameof(ServiceView.Name);
        plugin.Format += (_, change) =>
        {
            if (change.ListItem is TorrentClientPlugin item)
                change.Value = item.Name + (item.Scope == "qBittorrent" ? "" : $" · {item.Scope}") +
                    (item.Version.Length > 0 ? $" · {item.Version}" : "") + (item.Enabled ? "" : " · Deactivated");
        };
        category.DisplayMember = nameof(TorrentPluginCategory.Name);
        ServicesWindow.Row(grid, "Torrent-Client", client, 0);
        var activePlugins = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
            AccessibleName = I18n.Get("Active plugins in the torrent client", "39a21573e0e2"), FormattingEnabled = true,
            BackColor = DesktopAppearance.Current.Surface, ForeColor = ForeColor };
        if (inline)
        {
            activePlugins.Format += (_, change) =>
            {
                if (change.ListItem is TorrentClientPlugin item)
                    change.Value = item.Name + (item.Scope == "WebUI" ? " · WebUI" : "") +
                        (item.Version.Length > 0 ? $" · {item.Version}" : "");
            };
            ServicesWindow.Row(grid, I18n.Get("Installed plugins", "b3f989d899df"), activePlugins, 1);
        }
        else
        {
            ServicesWindow.Row(grid, I18n.Get("Installed plugin", "2eefe90d322f"), plugin, 1);
            ServicesWindow.Row(grid, I18n.Get("Category", "52f2a87a419c"), category, 2);
            activePlugins.Dispose();
        }
        grid.Controls.Add(info, 0, 3);
        grid.SetColumnSpan(info, 2);
        var actions = MainWindow.Toolbar();
        var toggle = MainWindow.Button(I18n.Get("Activation", "cfc694292805"));
        var install = MainWindow.Button(I18n.Get("Install the package …", "86eeb79e8ed1"));
        int changed = 0;
        bool loadingPlugins = false;
        bool updatingPlugin = false;
        var portable = MainWindow.Button("Plugin-Status ▾");
        var portableMenu = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        var writeStates = portableMenu.Items.Add(I18n.Get("Export status …", "dc436409f72b"), null, (_, _) => ExportPluginStates());
        portableMenu.Items.Add(I18n.Get("Take status from file …", "bcf9edf1785e"), null, async (_, _) => await ImportPluginStates());
        portable.Click += (_, _) =>
        {
            writeStates.Enabled = activePlugins.Items.Count > 0;
            portableMenu.Show(portable, new Point(0, portable.Height));
        };
        Disposed += (_, _) => portableMenu.Dispose();
        toggle.Enabled = false;
        if (!inline) actions.Controls.AddRange([apply, toggle]);
        actions.Controls.Add(install);
        if (inline) actions.Controls.Add(portable);
        portable.Enabled = false;
        grid.Controls.Add(actions, 0, 4);
        grid.SetColumnSpan(actions, 2);
        info.AutoSize = true;
        apply.Enabled = false;
        client.SelectedIndexChanged += async (_, _) =>
        {
            int request = ++changed;
            FillPlugins([]);
            category.Items.Clear();
            apply.Enabled = false;
            toggle.Enabled = false;
            install.Enabled = client.SelectedItem is ServiceView;
            portable.Enabled = client.SelectedItem is ServiceView { Kind: "qbittorrent" };
            if (client.SelectedItem is not ServiceView service) return;
            info.Text = I18n.Get("Plugin list is loaded …", "8d4bb42e1649");
            try
            {
                var list = await engine.TorrentPlugins(service.Name, lifetime.Token);
                if (IsDisposed || request != changed) return;
                FillPlugins(list);
                info.Text = service.Kind == "deluge" ? I18n.Get("Deluge · WebUI and connected daemon", "3bb2a7b456bb") :
                    list.Length == 0 ? I18n.Get("No search plugins are installed in this qBittorrent.", "0c50f6556d09") :
                    $"{list.Length} {I18n.Get("Installed plugins · Multiple plugins can be active at the same time.", "6c5e94a31d50")}";
            }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or
                OperationCanceledException or System.Text.Json.JsonException)
            {
                if (!IsDisposed && request == changed) info.Text = I18n.Display(error.Message);
            }
        };
        plugin.SelectedIndexChanged += (_, _) =>
        {
            category.Items.Clear();
            UpdateActions();
            if (plugin.SelectedItem is not TorrentClientPlugin item || !apply.Enabled) return;
            category.Items.Add(new TorrentPluginCategory("all", I18n.Get("All categories", "5ed9ab4be78f")));
            category.Items.AddRange(item.Categories.Where(entry => entry.Id != "all").Cast<object>().ToArray());
            category.SelectedIndex = 0;
        };
        if (inline)
            activePlugins.ItemCheck += (_, args) =>
            {
                if (loadingPlugins) return;
                bool enabled = args.NewValue == CheckState.Checked;
                args.NewValue = args.CurrentValue;
                if (updatingPlugin || client.SelectedItem is not ServiceView service ||
                    activePlugins.Items[args.Index] is not TorrentClientPlugin { Scope: "Daemon" or "qBittorrent" } item ||
                    item.Enabled == enabled)
                    return;
                updatingPlugin = true;
                activePlugins.Enabled = client.Enabled = install.Enabled = portable.Enabled = false;
                BeginInvoke(async () => await SetActive(service, item, enabled));
            };
        toggle.Click += async (_, _) =>
        {
            if (client.SelectedItem is ServiceView service &&
                plugin.SelectedItem is TorrentClientPlugin { Scope: "Daemon" or "qBittorrent" } item)
                await SetActive(service, item, !item.Enabled);
        };
        apply.Click += (_, _) =>
        {
            if (client.SelectedItem is not ServiceView { Kind: "qbittorrent" } service ||
                plugin.SelectedItem is not TorrentClientPlugin { Enabled: true } item) return;
            Selection = new(service.Name, item.Id, (category.SelectedItem as TorrentPluginCategory)?.Id ?? "all", item.Name);
            DialogResult = DialogResult.OK;
        };
        install.Click += async (_, _) =>
        {
            if (client.SelectedItem is not ServiceView service) return;
            var source = Source(service.Kind);
            if (source is null) return;
            bool localQbit = service.Kind == "qbittorrent" && Path.IsPathFullyQualified(source);
            if (!localQbit && MessageBox.Show(this, $"{I18n.Get("This package in", "b0fc2c5ef5e8")} {service.Name} {I18n.Get("The torrent client runs its Python code.", "3634d7887974")}",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            client.Enabled = plugin.Enabled = install.Enabled = toggle.Enabled = apply.Enabled = portable.Enabled = false;
            if (inline) activePlugins.Enabled = false;
            try
            {
                TorrentClientPlugin? installed;
                string outcome;
                if (localQbit)
                {
                    var package = await Engine.PreviewQbitPythonPackage(source, null, lifetime.Token);
                    if (IsDisposed || !ConfirmQbitPackage(service.Name, package, out string? expected)) return;
                    var result = await engine.InstallQbitPythonPackage(service.Name, source, lifetime.Token, expected);
                    installed = result.Installed.FirstOrDefault();
                    outcome = $"{result.Installed.Length} Plugins in {service.Name} {I18n.Get("Confirmed.", "0744a04ac643")}" +
                        (result.VerifiedPackageSha256 is not null ? (" " + I18n.Get("SHA-256 is consistent with the target.", "c4a0f2b83e2e")) : "") +
                        (result.Issues.Length == 0 ? "" : " " + string.Join(" · ", result.Issues));
                }
                else
                {
                    installed = service.Kind == "deluge"
                        ? await engine.InstallDelugePlugin(service.Name, source, lifetime.Token)
                        : await engine.InstallQbitSourcePlugin(service.Name, source, lifetime.Token);
                    outcome = $"{installed.Name} in {service.Name} {I18n.Get("Confirmed.", "0744a04ac643")}";
                }
                var items = await engine.TorrentPlugins(service.Name, lifetime.Token);
                if (IsDisposed) return;
                FillPlugins(items, installed);
                info.Text = outcome;
            }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or OperationCanceledException or
                System.Text.Json.JsonException or UnauthorizedAccessException)
            { if (!IsDisposed) info.Text = I18n.Display(error.Message); }
            finally
            {
                if (!IsDisposed)
                {
                    client.Enabled = plugin.Enabled = install.Enabled = true;
                    portable.Enabled = service.Kind == "qbittorrent";
                    if (inline) activePlugins.Enabled = true;
                    UpdateActions();
                }
            }
        };
        install.Enabled = false;
        void LoadClients()
        {
            var selected = (client.SelectedItem as ServiceView)?.Name;
            var available = engine.ListServices().Where(item => item.Kind is "qbittorrent" or "deluge").ToArray();
            if (client.Items.Cast<ServiceView>().SequenceEqual(available)) return;
            client.Items.Clear();
            client.Items.AddRange(available);
            if (available.Length > 0)
                client.SelectedIndex = Math.Max(0, Array.FindIndex(available, item => item.Name == selected));
        }
        if (inline) client.DropDown += (_, _) => LoadClients();
        LoadClients();
        if (client.Items.Count == 0) info.Text = I18n.Get("Under Search Services, add a local qBittorrent or Deluge client.", "88c5215f8901");
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };

        void ExportPluginStates()
        {
            var states = activePlugins.Items.OfType<TorrentClientPlugin>()
                .Select(item => new QbitPluginState(item.Id, item.Enabled)).ToArray();
            if (states.Length == 0) return;
            using var picker = new SaveFileDialog { FileName = "qbittorrent-plugin-status.json", Filter = "Plugin-Status|*.json" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllBytes(picker.FileName, JsonSerializer.SerializeToUtf8Bytes(states, Storage.Json));
                info.Text = I18n.Get("Activation status of the search plugins is stored.", "ac963154c3fe");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { info.Text = I18n.Display(error.Message); }
        }

        async Task ImportPluginStates()
        {
            if (client.SelectedItem is not ServiceView { Kind: "qbittorrent" } service || updatingPlugin) return;
            using var picker = new OpenFileDialog { Filter = "Plugin-Status|*.json", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            updatingPlugin = true;
            activePlugins.Enabled = client.Enabled = install.Enabled = portable.Enabled = false;
            try
            {
                await using var file = File.OpenRead(picker.FileName);
                if (file.Length > 64 * 1024) throw new FormatException(I18n.Get("The plugin status file is larger than 64 KiB.", "747893b5a219"));
                var bytes = new byte[file.Length];
                await file.ReadExactlyAsync(bytes, lifetime.Token);
                var states = Engine.ReadQbitPluginStates(bytes);
                if (IsDisposed || MessageBox.Show(this,
                    $"{I18n.Get("The activation status of", "2dbfe742bc9e")} {states.Length} Suchplugins in {service.Name} {I18n.Get("take over?", "dbd83043d571")}",
                    "qBittorrent-Plugin-Status", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                changed++;
                var result = await engine.ApplyQbitPluginStates(service.Name, states, lifetime.Token);
                if (IsDisposed) return;
                FillPlugins(result.Plugins);
                info.Text = $"{result.Changed.Length} {I18n.Get("modified ·", "cf0ecc8e3114")} {result.Missing.Length} {I18n.Get("Missing ·", "86954af5f104")} {result.Unconfirmed.Length} {I18n.Get("unconfirmed.", "9bb6c124f4a6")}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or
                HttpRequestException or JsonException or OperationCanceledException)
            { if (!IsDisposed) info.Text = I18n.Display(error.Message); }
            finally
            {
                updatingPlugin = false;
                if (!IsDisposed) activePlugins.Enabled = client.Enabled = install.Enabled = portable.Enabled = true;
            }
        }

        string? Source(string kind)
        {
            if (kind == "deluge")
            {
                using var picker = new OpenFileDialog { Filter = "Deluge-Python-Paket|*.egg", CheckFileExists = true };
                return picker.ShowDialog(this) == DialogResult.OK ? picker.FileName : null;
            }
            using var dialog = new Form();
            ServicesWindow.Style(dialog, I18n.Get("qBittorrent · Python source", "4f8498fc6883"), new Size(650, 135));
            var fields = ServicesWindow.Grid(dialog, 2);
            var address = MainWindow.Editor("");
            address.PlaceholderText = "https://…/plugin.py";
            var local = MainWindow.Button(I18n.Get("Local file …", "8d9aad97c685"));
            var sourceFields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new(0) };
            sourceFields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sourceFields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            sourceFields.Controls.Add(address, 0, 0);
            sourceFields.Controls.Add(local, 1, 0);
            ServicesWindow.Row(fields, I18n.Get("Python source", "771697f2fab9"), sourceFields, 0);
            local.Click += (_, _) =>
            {
                using var picker = new OpenFileDialog { Filter = "Python-Suchplugins|*.py;*.zip", CheckFileExists = true };
                if (picker.ShowDialog(dialog) != DialogResult.OK) return;
                address.Text = picker.FileName;
                dialog.DialogResult = DialogResult.OK;
            };
            var next = MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b"), true);
            next.DialogResult = DialogResult.OK;
            ServicesWindow.Actions(dialog, fields, next, 1);
            return dialog.ShowDialog(this) == DialogResult.OK ? address.Text : null;
        }

        async Task SetActive(ServiceView service, TorrentClientPlugin item, bool enabled)
        {
            if (IsDisposed) return;
            client.Enabled = plugin.Enabled = toggle.Enabled = apply.Enabled = false;
            try
            {
                var results = service.Kind == "deluge"
                    ? await engine.SetDelugePlugin(service.Name, item.Id, enabled, lifetime.Token)
                    : await engine.SetQbitPlugin(service.Name, item.Id, enabled, lifetime.Token);
                if (IsDisposed) return;
                plugin.Enabled = true;
                FillPlugins(results, item);
                info.Text = $"{item.Name} · Plugin-Status in {service.Name} {I18n.Get("Confirmed.", "0744a04ac643")}";
            }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or
                OperationCanceledException or System.Text.Json.JsonException)
            { if (!IsDisposed) info.Text = I18n.Display(error.Message); }
            finally
            {
                updatingPlugin = false;
                if (!IsDisposed)
                {
                    client.Enabled = plugin.Enabled = install.Enabled = true;
                    portable.Enabled = service.Kind == "qbittorrent";
                    if (inline) activePlugins.Enabled = true;
                    UpdateActions();
                }
            }
        }

        void FillPlugins(TorrentClientPlugin[] items, TorrentClientPlugin? current = null)
        {
            if (!inline)
            {
                plugin.Items.Clear();
                plugin.Items.AddRange(items);
                if (items.Length > 0)
                    plugin.SelectedIndex = Math.Max(0, Array.FindIndex(items, item => item.Id == current?.Id && item.Scope == current.Scope));
                return;
            }
            loadingPlugins = true;
            activePlugins.BeginUpdate();
            try
            {
                activePlugins.Items.Clear();
                foreach (var item in items) activePlugins.Items.Add(item, item.Enabled);
            }
            finally
            {
                activePlugins.EndUpdate();
                loadingPlugins = false;
            }
        }

        void UpdateActions()
        {
            apply.Enabled = plugin.Enabled && plugin.SelectedItem is TorrentClientPlugin { Scope: "qBittorrent", Enabled: true };
            toggle.Enabled = plugin.Enabled && plugin.SelectedItem is TorrentClientPlugin { Scope: "Daemon" or "qBittorrent" };
            toggle.Text = plugin.SelectedItem is TorrentClientPlugin { Enabled: true } ? I18n.Get("Deactivate", "7a86e994b5dd") : I18n.Get("Activation", "cfc694292805");
        }
    }

    private bool ConfirmQbitPackage(string service, QbitPackagePreview package, out string? expected)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("qInstalling the Bittorrent plugin", "0b0fb4d45fda"), new Size(670, 223));
        var grid = ServicesWindow.Grid(dialog, 4);
        var digest = MainWindow.Editor(package.Sha256);
        digest.ReadOnly = true;
        var input = MainWindow.Editor("");
        input.MaxLength = 64;
        input.PlaceholderText = I18n.Get("Insert optional SHA-256 value from the package source", "e143fe5ccb8f");
        ServicesWindow.Row(grid, "Paketskripte", MainWindow.MakeLabel(string.Join(", ", package.Scripts.Select(script => script.Id)), dialog.ForeColor), 0);
        ServicesWindow.Row(grid, I18n.Get("Calculated SHA-256", "d373e1a3043c"), digest, 1);
        ServicesWindow.Row(grid, I18n.Get("Expected SHA-256", "3f22e4f61bca"), input, 2);
        var apply = MainWindow.Button($"In {service} installieren", true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        apply.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([apply, cancel]);
        grid.Controls.Add(actions, 1, 3);
        dialog.CancelButton = cancel;
        bool confirmed = dialog.ShowDialog(this) == DialogResult.OK;
        expected = input.Text.Trim() is { Length: > 0 } value ? value : null;
        return confirmed;
    }
}
