using MultiTunnelDL.Core;

internal sealed class TorrentTrackerSourcesWindow : Form
{
    private readonly ListView list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, ShowItemToolTips = true,
        BackColor = Color.FromArgb(19, 31, 44), ForeColor = Color.FromArgb(235, 242, 246)
    };
    private readonly CancellationTokenSource lifetime = new();

    internal static Form Library(Engine engine)
    {
        var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("MultiTunnelDL · Saved Tracker", "20186928c234"), new Size(900, 460));
        var lifetime = new CancellationTokenSource();
        dialog.Disposed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        dialog.Controls.Add(layout);
        var toolbar = MainWindow.Toolbar();
        var import = MainWindow.Button(I18n.Get("Importing trackers from torrent files …", "a418d47a9468"), primary: true);
        var copy = MainWindow.Button(I18n.Get("Copying addresses", "76f021eeda9d"));
        var textList = MainWindow.Button(I18n.Get("Local tracker list …", "29485f2b6eff"));
        var presets=MainWindow.Button("Quellenlisten …");
        toolbar.WrapContents=true;
        toolbar.Controls.AddRange([import, textList, presets, copy]);
        layout.Controls.Add(toolbar, 0, 0);
        var status = MainWindow.MakeLabel("", Color.Silver);
        status.AutoSize = true;
        layout.Controls.Add(status, 0, 2);
        var entries = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            BackColor = Color.FromArgb(19, 31, 44), ForeColor = Color.FromArgb(235, 242, 246)
        };
        entries.Columns.Add("Tracker", 480);
        entries.Columns.Add(I18n.Get("Source", "0378894a522e"), 180);
        entries.Columns.Add(I18n.Get("Last seen", "32522f222b66"), 165);
        layout.Controls.Add(entries, 0, 1);
        copy.Click += (_, _) =>
        {
            var rows = (entries.SelectedItems.Count > 0 ? entries.SelectedItems.Cast<ListViewItem>() :
                entries.Items.Cast<ListViewItem>()).ToArray();
            if (rows.Length > 0) Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(item => item.Text)));
        };
        import.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Torrent-Metadaten (*.torrent)|*.torrent", Multiselect = true };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            import.Enabled = false;
            try
            {
                var reports = await engine.ImportTorrentTrackers(picker.FileNames, lifetime.Token);
                if (dialog.IsDisposed) return;
                Fill();
                status.Text = $"{reports.Length} {I18n.Get("Files ·", "ecc4b8a1c48d")} {reports.Sum(item => item.NewTrackers)} {I18n.Get("New public trackers ·", "668f888bc08a")} " +
                    $"{reports.Count(item => item.Private)} {I18n.Get("Private torrents are omitted.", "2eacdb57de72")}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or OperationCanceledException)
            {
                if (!dialog.IsDisposed) status.Text = I18n.Display(error.Message);
            }
            finally { if (!dialog.IsDisposed) import.Enabled = true; }
        };
        textList.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Öffentliche Tracker (*.txt)|*.txt", CheckFileExists = true };
            if (picker.ShowDialog(dialog) != DialogResult.OK) return;
            textList.Enabled = false;
            try
            {
                if (!Path.GetExtension(picker.FileName).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    throw new FormatException(I18n.Get("Please select a text list with one tracker per line.", "2296fadb14a3"));
                var review = await Engine.ReviewLocalSourceFile(picker.FileName, lifetime.Token);
                if (dialog.IsDisposed) return;
                var selected = LocalSourceReviewWindow.Choose(dialog, review, true);
                if (dialog.IsDisposed || selected is not { Length: > 0 }) return;
                var added = engine.KeepLocalTrackerCandidates(selected);
                Fill();
                status.Text = $"{added} {I18n.Get("newly earmarked ·", "7a03eabe7f4b")} {selected.Length - added} {I18n.Get("available or no space · no network test", "377e5b7dd32d")}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or OperationCanceledException)
            {
                if (!dialog.IsDisposed) status.Text = I18n.Display(error.Message);
            }
            finally { if (!dialog.IsDisposed) textList.Enabled = true; }
        };
        presets.Click += async (_,_) =>
        {
            var addresses=await LocalSourceLibraryWindow.ShowSources(dialog,engine,"Tracker");
            if(dialog.IsDisposed || addresses is not { Length: >0 })return;
            try
            {
                var inserted=engine.KeepLocalTrackerCandidates(addresses);
                Fill();
                status.Text=$"{inserted} {I18n.Get("New trackers noted. Still unchecked.", "7180ddc303e5")}";
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or FormatException)
            { status.Text=I18n.Display(ex.Message); }
        };
        dialog.FormClosing += (_, _) => lifetime.Cancel();
        Fill();
        dialog.VisibleChanged+=(_,_)=>{if(dialog.Visible)Fill();};
        return dialog;

        void Fill()
        {
            var trackers = engine.TorrentTrackerLibrary();
            entries.Items.Clear();
            entries.Items.AddRange(trackers.Select(tracker => new ListViewItem(
                [tracker.Address, tracker.Source, tracker.LastSeen.ToLocalTime().ToString("g")])).ToArray());
            status.Text = $"{trackers.Length} {I18n.Get("Stored trackers", "0acf5a380b39")}";
        }
    }

    internal TorrentTrackerSourcesWindow(Engine engine)
    {
        ServicesWindow.Style(this, "MultiTunnelDL · Torrent-Trackerlisten", new Size(920, 430));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 3 };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        var bar = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("Adding Source", "e445ae5e29e2"), true);
        var refresh = MainWindow.Button(I18n.Get("Update the selection", "5e9892a3be0c"));
        var refreshAll = MainWindow.Button(I18n.Get("All updates", "d8d1dc562d4a"));
        var remove = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        bar.Controls.AddRange([add, refresh, refreshAll, remove]);
        grid.Controls.Add(bar, 0, 0);
        list.Columns.Add(I18n.Get("Source", "0378894a522e"), 375);
        list.Columns.Add("Route", 155);
        list.Columns.Add("Tracker", 70);
        list.Columns.Add(I18n.Get("Latest update", "2e9547909468"), 155);
        list.Columns.Add(I18n.Get("Automatic", "2fb4dbdd0eaa"), 80);
        grid.Controls.Add(list, 0, 1);
        var status = MainWindow.MakeLabel(I18n.Get("Additional trackers are only used for torrents that are recognized as public.", "7ef795d3096a"), Color.Silver);
        status.AutoSize = true;
        grid.Controls.Add(status, 0, 2);
        bool running = false;
        list.SelectedIndexChanged += (_, _) => UpdateActions();
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        add.Click += async (_, _) =>
        {
            using var prompt = new Form();
            ServicesWindow.Style(prompt, I18n.Get("Adding tracker list", "05cebf9f2fc5"), new Size(650, 205));
            var fields = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), RowCount = 4, ColumnCount = 2 };
            fields.ColumnStyles.Add(new(SizeType.Absolute, 120));
            fields.ColumnStyles.Add(new(SizeType.Percent, 100));
            for (int index = 0; index < 4; index++) fields.RowStyles.Add(new(SizeType.Absolute, 34));
            prompt.Controls.Add(fields);
            var address = MainWindow.Editor("");
            address.PlaceholderText = I18n.Get("https://…/trackers.txt or public .torrent file", "917e45efd431");
            var profiles = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DisplayMember = nameof(RouteServiceChoice.Name) };
            profiles.Items.Add(new RouteServiceChoice("", I18n.Get("Selecting Allowed VPN Automatically", "d90718611430")));
            profiles.Items.AddRange(engine.ServiceProbeRoutes().Where(route => route.Id != Engine.HostDiagnosticRoute).Cast<object>().ToArray());
            profiles.SelectedIndex = 0;
            var automatic = new CheckBox { Text = I18n.Get("Update once a day", "3207760b9b43"), AutoSize = true };
            var save = MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"), true);
            ServicesWindow.Row(fields, I18n.Get("Address", "79e5cf20de0b"), address, 0);
            ServicesWindow.Row(fields, I18n.Get("VPN profile", "2b79ede1c640"), profiles, 1);
            ServicesWindow.Row(fields, I18n.Get("Automatic", "2fb4dbdd0eaa"), automatic, 2);
            fields.Controls.Add(save, 1, 3);
            save.Click += (_, _) =>
            {
                try
                {
                    var route = (profiles.SelectedItem as RouteServiceChoice)?.Id;
                    var item = engine.AddTorrentTrackerSource(address.Text, string.IsNullOrEmpty(route) ? null : route, automatic.Checked);
                    Fill(item.Id);
                    prompt.DialogResult = DialogResult.OK;
                }
                catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
                { MessageBox.Show(prompt, error.Message, prompt.Text); }
            };
            prompt.AcceptButton = save;
            await SettingsNavigator.Edit(this,prompt);
        };
        refresh.Click += async (_, _) =>
        {
            if (Selected() is string id) await Refresh([id]);
        };
        refreshAll.Click += async (_, _) => await Refresh(engine.TorrentTrackerSources().Select(source => source.Id).ToArray());

        async Task Refresh(string[] ids)
        {
            var selected = Selected();
            running = true;
            UpdateActions();
            try
            {
                int succeeded = 0;
                foreach (var id in ids)
                {
                    if (IsDisposed) return;
                    status.Text = $"{I18n.Get("Tracker sources are updated ·", "fdbda11b01eb")} {succeeded}/{ids.Length} erfolgreich";
                    var source = await engine.RefreshTorrentTrackerSource(id, lifetime.Token);
                    if (source.Problem is null) succeeded++;
                    if (ids.Length == 1 && source.Problem is not null && !IsDisposed)
                    {
                        status.Text = source.Problem;
                        return;
                    }
                }
                if (!IsDisposed) status.Text = $"{succeeded}/{ids.Length} {I18n.Get("Sources updated ·", "3c078bf767f0")} {engine.TorrentTrackerLibrary().Length} {I18n.Get("stored trackers.", "90d1f832d5af")}";
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException or OperationCanceledException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                running = false;
                if (!IsDisposed) Fill(selected);
            }
        }
        remove.Click += (_, _) =>
        {
            if (Selected() is not string id || MessageBox.Show(this, "Remove tracker list and your local cache?",
                Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try { engine.RemoveTorrentTrackerSource(id); Fill(null); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { status.Text = I18n.Display(error.Message); }
        };
        Fill(null);

        string? Selected() => list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Tag as string;
        void UpdateActions()
        {
            refresh.Enabled = remove.Enabled = !running && Selected() is not null;
            refreshAll.Enabled = !running && list.Items.Count > 0;
            add.Enabled = !running;
        }
        void Fill(string? selected)
        {
            var profiles = engine.ServiceProbeRoutes().ToDictionary(route => route.Id, route => route.Name);
            list.Items.Clear();
            foreach (var source in engine.TorrentTrackerSources())
            {
                var route = source.RouteId is null ? I18n.Get("Automatic", "4c2a3993c15d") : profiles.GetValueOrDefault(source.RouteId) ?? I18n.Get("Profile not available", "5d4a72351f03");
                var row = new ListViewItem([source.Address, route, source.Count.ToString(),
                    source.UpdatedAt?.ToLocalTime().ToString("g") ?? "—", source.Automatic ? I18n.Get("Daily", "39d3b69ffd2d") : I18n.Get("Manual", "961cacaa6e41")])
                { Tag = source.Id, ToolTipText = source.Problem ?? source.Address };
                list.Items.Add(row);
                if (source.Id == selected) row.Selected = true;
            }
            UpdateActions();
        }
    }
}
