using MultiTunnelDL.Core;

internal sealed class TorrentSearchProvidersWindow : Form
{
    internal TorrentSearchProvidersWindow(Engine engine, bool inline = false)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Torrent search provider", "f9fd86f53a92"), new Size(1040, 590));
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
            BackColor = BackColor, ForeColor = ForeColor, ShowItemToolTips = true };
        list.Columns.Add(I18n.Get("Search providers", "26ac2e8ec10a"), 240);
        list.Columns.Add(I18n.Get("Origin", "514fce97d257"), 200);
        list.Columns.Add(I18n.Get("Type", "1b024183cb33"), 150);
        list.Columns.Add(I18n.Get("Address", "79e5cf20de0b"), 245);
        list.Columns.Add(I18n.Get("Route connection", "0599f657bf41"), 130);
        var filter = MainWindow.Editor("");
        filter.Width = 260;
        filter.PlaceholderText = I18n.Get("Search for name, website or plugin", "415799b9e53d");
        filter.AccessibleName = I18n.Get("Filter search providers", "7ea312f67eb6");
        var group = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 215, AccessibleName = I18n.Get("Origin", "514fce97d257") };
        group.Items.Add(I18n.Get("All sources", "755f2a2054a7"));
        group.Items.AddRange(engine.TorrentSearchProviders().Select(p => p.Origin).Distinct().Order().ToArray());
        group.SelectedIndex = 0;
        var active = new CheckBox { Text = I18n.Get("Only selected", "c01aa26f23e4"), AutoSize = true, Padding = new(0,4,0,0) };
        var count = new Label { AutoSize = true, Padding = new(4,6,0,0) };
        var info = new Label { AutoSize = true, MaximumSize = new(910,0), Padding = new(0,5,0,5), UseMnemonic = false };
        var buttons = MainWindow.Toolbar();
        var catalog = MainWindow.Button(I18n.Get("qBittorrent catalogue …", "5b78b4431b97"));
        catalog.Click += async (_, _) => { using var dialog = new QbitWikiWindow(engine); await SettingsNavigator.Edit(this,dialog); if(!IsDisposed)Fill(); };
        var plugins = MainWindow.Button(I18n.Get("Installed plugins …", "234326261a32"));
        plugins.Click += (_, _) => { if(MainWindow.OpenSection(this,"Torrent-Plugins"))return;using var dialog = new TorrentPluginsWindow(engine); dialog.ShowDialog(this); Fill(); };
        var classic = MainWindow.Button("Name|Import URL …");
        classic.Click += async (_, _) =>
        {
            using var dialog = new Form();
            ServicesWindow.Style(dialog, I18n.Get("Import search providers", "0246366cc399"), new Size(600, 124));
            var grid = ServicesWindow.Grid(dialog, 2);
            var entry = MainWindow.Editor("");
            entry.Dock = DockStyle.Fill;
            entry.PlaceholderText = "Name|https://anbieter.example/?q=%s";
            ServicesWindow.Row(grid, I18n.Get("Search template", "b6955b6b0774"), entry, 0);
            var save = MainWindow.Button(I18n.Get("Import", "b0b045d64b41"), true);
            ServicesWindow.Actions(dialog, grid, save, 1);
            save.Click += (_, _) =>
            {
                try { engine.ImportClassicSearchEngine(entry.Text); dialog.DialogResult = DialogResult.OK; }
                catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
                { MessageBox.Show(dialog, error.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            if (await SettingsNavigator.Edit(this,dialog) == DialogResult.OK && !IsDisposed) Fill();
        };
        buttons.Controls.Add(catalog);
        if (!inline) buttons.Controls.Add(plugins);
        else plugins.Dispose();
        buttons.Controls.Add(classic);
        var top = MainWindow.Toolbar();
        top.Controls.AddRange([filter, group, active, count]);
        list.AccessibleName = I18n.Get("Search provider · Spacebar to select", "8774b51fc708");
        list.HideSelection = false;
        list.MultiSelect = false;
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(info, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        filter.TextChanged += (_,_) => Fill();
        group.SelectedIndexChanged += (_,_) => Fill();
        active.CheckedChanged += (_,_) => Fill();
        list.SelectedIndexChanged += (_,_) => Explain();
        bool filling = false;
        list.ItemCheck += (_, args) =>
        {
            if (filling || list.Items[args.Index].Tag is not TorrentSearchProvider provider) return;
            try
            {
                var changed = engine.SetTorrentSearchProvider(provider.Id, args.NewValue == CheckState.Checked);
                list.Items[args.Index].Tag = changed;
                if (IsHandleCreated) BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || Disposing) return;
                    if (active.Checked) Fill();
                    else { Counts(); Explain(); }
                }));
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                args.NewValue = args.CurrentValue;
                MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        Fill();

        void Explain()
        {
            info.Text = list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is TorrentSearchProvider { Requirement: { } req }
                ? req : I18n.Get("New catalog entries are off. Selection does not install plugins. Selected qBittorrent plugins replace the general plugin search.", "8216656f71bb");
        }

        void Counts() => count.Text = $"{list.Items.Count} {I18n.Get("displayed ·", "1342de475924")} {list.CheckedItems.Count} {I18n.Get("Selected", "a5534a65429f")}";

        void Fill()
        {
            filling = true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                string needle = filter.Text.Trim();
                foreach (var provider in engine.TorrentSearchProviders().Where(p =>
                    (!active.Checked || p.Enabled) && (group.SelectedIndex == 0 || p.Origin == group.Text) &&
                    $"{p.Name} {p.Origin} {p.Address} {p.Format} {p.Plugin}".Contains(needle, StringComparison.CurrentCultureIgnoreCase)))
                    list.Items.Add(new ListViewItem([provider.Name, provider.Origin, provider.Format, provider.Address, provider.BtSearch?.RouteId ?? "—"])
                    {
                        Tag = provider, Checked = provider.Enabled,
                        ToolTipText = provider.BtSearch is { } proof ? $"SHA-256 {proof.Sha256}" : provider.Requirement ?? provider.Address
                    });
            }
            finally { list.EndUpdate(); filling = false; }
            Counts();
            Explain();
        }
    }
}
