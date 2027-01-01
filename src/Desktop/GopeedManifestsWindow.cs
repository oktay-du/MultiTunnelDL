using MultiTunnelDL.Core;

internal sealed class GopeedManifestsWindow : Form
{
    private readonly CancellationTokenSource lifetime = new();

    internal event Action? ExtensionsChanged;
    internal TableLayoutPanel ActivePluginSettings { get; } = new()
    {
        Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
    };
    private Action? reload;
    internal void Reload() => reload?.Invoke();

    internal GopeedManifestsWindow(Engine engine, bool enableCatalog = true, bool inline = false)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Extensions", "37bdda3399fd"), new Size(980, 510));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 4 };
        grid.ColumnStyles.Add(new(SizeType.Percent,100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        var buttons = MainWindow.Toolbar();
        buttons.WrapContents = true;
        var import = MainWindow.Button(I18n.Get("Import/update", "8de8f92acfab"), true);
        var catalog = MainWindow.Button(I18n.Get("Community catalogue …", "01c99c927d81"));
        var toggle = MainWindow.Button(I18n.Get("Switch to URL check", "7e690d17258f"));
        var settings = MainWindow.Button(I18n.Get("Plugin settings", "2cab6869dfc9"));
        var updates = MainWindow.Button(I18n.Get("Check for updates", "a171d662d1c6"));
        var previews = new CheckBox { Text = "Vorabversionen", AutoSize = true, Visible = !inline, Margin = new Padding(5, 9, 4, 4) };
        var remove = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        buttons.Controls.AddRange([import, catalog, toggle, settings, updates, previews, remove]);
        catalog.Visible = enableCatalog;
        settings.Visible = toggle.Visible = !inline;
        grid.Controls.Add(buttons, 0, 0);
        var body = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(950, 350),
            FixedPanel = FixedPanel.Panel1, SplitterDistance = 340 };
        var packages = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            CheckBoxes = inline, AccessibleName = I18n.Get("Installed plugins", "b3f989d899df"),
            BackColor = DesktopAppearance.Current.Surface, ForeColor = ForeColor
        };
        packages.Columns.Add(I18n.Get("Enlargement", "818678a7b599"), 225);
        packages.Columns.Add("Version", 90);
        body.Panel1.Controls.Add(packages);
        var details = new TextBox { ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical,
            BackColor = DesktopAppearance.Current.Surface, ForeColor = ForeColor };
        body.Panel2.Controls.Add(details);
        grid.Controls.Add(body, 0, 1);
        var matcher = MainWindow.Toolbar();
        var address = MainWindow.Editor("");
        address.Dock = DockStyle.None;
        address.Width = 350;
        address.PlaceholderText = I18n.Get("Compare URL or magnet with the manifest rules", "7af654bf9475");
        var check = MainWindow.Button(I18n.Get("Check", "a1ca13575987"));
        var run = MainWindow.Button(I18n.Get("Open Preview", "805e8cc358f7"));
        var routes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200,
            DisplayMember = nameof(RouteServiceChoice.Name) };
        routes.Items.Add(new RouteServiceChoice("", I18n.Get("Without network", "d08a0020dd91")));
        routes.SelectedIndex = 0;
        routes.DropDown += (_, _) =>
        {
            var selected = (routes.SelectedItem as RouteServiceChoice)?.Id;
            var list = new[] { new RouteServiceChoice("", I18n.Get("Without network", "d08a0020dd91")) }.Concat(engine.GopeedPreviewRoutes()).ToArray();
            routes.Items.Clear();
            routes.Items.AddRange(list);
            routes.SelectedIndex = Math.Max(0, Array.FindIndex(list, route => route.Id == selected));
        };
        matcher.Controls.AddRange([address, check, routes, run]);
        MainWindow.FitActions(grid,buttons,matcher);
        grid.Controls.Add(matcher, 0, 2);
        var status = MainWindow.MakeLabel(I18n.Get("For permanent plugin storage, import the ZIP first.", "72d7e1718d5c"), Color.Silver);
        status.AutoSize = true;
        if (inline) status.Text = I18n.Get("Check the plugins for URL checking, and multiple plugins can be active at the same time.", "c3863dfad3d3");
        grid.Controls.Add(status, 0, 3);
        var editors = new Dictionary<string, (string Hash, Control Section)>(StringComparer.Ordinal);
        ActivePluginSettings.ColumnStyles.Add(new(SizeType.Percent, 100));
        var empty = MainWindow.MakeLabel(I18n.Get("Check the plugins at the top. Your settings appear here.", "ac488a0c3678"), ForeColor);
        empty.MaximumSize = new Size(620, 0);
        bool filling = false;
        if (inline)
        {
            packages.ItemCheck += (_, args) =>
            {
                if (filling || packages.Items[args.Index].Tag is not GopeedManifest manifest || args.CurrentValue == args.NewValue) return;
                try
                {
                    var manifests = engine.SetGopeedManifest(manifest.Id, args.NewValue == CheckState.Checked);
                    var changed = manifests.Single(item => item.Id == manifest.Id);
                    packages.Items[args.Index].Tag = changed;
                    packages.Items[args.Index].ForeColor = changed.Enabled ? ForeColor : Color.Silver;
                    UpdateActiveSettings(manifests);
                    ExtensionsChanged?.Invoke();
                    status.Text = changed.Enabled ? $"{changed.Title} {I18n.Get("is active for URL checking.", "021d122de87c")}" : $"{changed.Title} {I18n.Get("is deactivated.", "b884b7ca4595")}";
                }
                catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
                {
                    args.NewValue = args.CurrentValue;
                    status.Text = I18n.Display(error.Message);
                }
            };
        }
        else Disposed += (_, _) => ActivePluginSettings.Dispose();
        bool checkingUpdate = false;
        packages.SelectedIndexChanged += (_, _) =>
        {
            var item = Current();
            toggle.Enabled = remove.Enabled = item is not null;
            settings.Enabled = item?.Settings.Any(setting => setting.CanEdit) == true;
            updates.Enabled = !checkingUpdate && item?.Repository is not null;
            toggle.Text = item?.Enabled == false ? I18n.Get("Take it to URL check", "b9cfdeca21ba") : I18n.Get("Hide when URL checked", "071cfedd9495");
            details.Text = item is null ? "" : string.Join(Environment.NewLine, new[] { item.Title, item.Id, item.Description,
                item.Repository ?? "", "SHA-256 " + item.Sha256, "", "Events and objectives" }.Concat(
                item.Scripts.Select(script => $"{script.Event} · {script.Entry} · {(script.EntryPresent ? I18n.Get("File available", "adf8180db357") : I18n.Get("File missing", "adb5f25e7789"))}" +
                    Environment.NewLine + string.Join(Environment.NewLine, script.Urls.Concat(script.Labels))))
                .Concat(["", I18n.Get("Settings", "f5750a5d7231")])
                .Concat(item.Settings.Select(setting => $"{setting.Name} · {setting.Type}" +
                    (setting.Required ? " · Pflichtfeld" : "") + (setting.Choices.Length == 0 ? "" : " · " + string.Join(", ", setting.Choices)))));
        };
        import.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Plugin manifest or ZIP|*.json;*.zip", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            import.Enabled = false;
            try
            {
                var entries = await engine.ImportGopeedManifests(picker.FileName, lifetime.Token);
                if (!IsDisposed)
                {
                    Fill(entries[0].Id);
                    status.Text = $"{entries.Length} {I18n.Get("Plugin manifestos are read.", "bb80be27b206")}";
                    ExtensionsChanged?.Invoke();
                }
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or
                OperationCanceledException or System.Text.Json.JsonException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) import.Enabled = true; }
        };
        catalog.Click += async (_, _) =>
        {
            using var dialog = new GopeedStoreWindow(engine);
            if (await SettingsNavigator.Edit(this,dialog) != DialogResult.OK) return;
            Fill(dialog.InstalledId);
            status.Text = I18n.Get("Extension saved. Release execution via URL check.", "90e3368db384");
        };
        toggle.Click += (_, _) =>
        {
            if (Current() is { } selected) Apply(selected, !selected.Enabled);
        };
        remove.Click += (_, _) =>
        {
            if (Current() is { } selected && MessageBox.Show(this, $"{I18n.Get("Manifest profile", "d616fddc89de")} {selected.Title} {I18n.Get("Remove?", "abca84ec5316")}",
                Text, MessageBoxButtons.YesNo) == DialogResult.Yes) Apply(selected, null);
        };
        settings.Click += async (_, _) =>
        {
            if (Current() is not { } selected) return;
            using var dialog = new GopeedSettingsWindow(engine, selected);
            if (await SettingsNavigator.Edit(this,dialog) == DialogResult.OK) status.Text = I18n.Get("Plugin settings are stored.", "03419858cb87");
        };
        updates.Click += async (_, _) =>
        {
            if (Current() is not { } selected) return;
            var route = (routes.SelectedItem as RouteServiceChoice)?.Id;
            if (string.IsNullOrEmpty(route))
            {
                status.Text = I18n.Get("Select an app route for the update check.", "ac14de96d8f2");
                return;
            }
            checkingUpdate = true;
            updates.Enabled = false;
            status.Text = I18n.Get("Publications will be examined …", "6526d9bb6ec6");
            try
            {
                var offer = await engine.CheckPluginUpdate(selected.Id, route,
                    inline ? engine.GetPluginCatalogOptions().IncludePreviews : previews.Checked, lifetime.Token);
                if (IsDisposed) return;
                if (offer.Version is null)
                {
                    status.Text = $"Version {offer.InstalledVersion} {I18n.Get("is current in the selected update channel.", "2806f80ffd17")}";
                    return;
                }
                using var dialog = new Form();
                ServicesWindow.Style(dialog, "Erweiterungsupdate · " + selected.Title, new Size(790, 490));
                var info = new TextBox { ReadOnly = true, Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
                info.Text = string.Join(Environment.NewLine, selected.Title,
                    $"{offer.InstalledVersion} → {offer.Version}" + (offer.Prerelease ? " (Preliminary version)" : ""), offer.Source,
                    "", string.IsNullOrWhiteSpace(offer.Changelog) ? I18n.Get("There is no changelog for this publication.", "9818e33f17d5") :
                        offer.Changelog.ReplaceLineEndings(Environment.NewLine));
                var actions = MainWindow.Toolbar();
                actions.Dock = DockStyle.Bottom;
                var install = MainWindow.Button(I18n.Get("Install update", "d9b4137f33d3"), true);
                install.DialogResult = DialogResult.OK;
                var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
                close.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = close;
                actions.Controls.AddRange([install, close]);
                dialog.Controls.Add(info);
                dialog.Controls.Add(actions);
                if (await SettingsNavigator.Edit(this,dialog) != DialogResult.OK)
                {
                    status.Text = $"{I18n.Get("Update", "c1c1009d3f37")} {offer.Version} {I18n.Get("Available.", "a7a9ced1931f")}";
                    return;
                }
                var updated = await engine.InstallPluginUpdate(offer, route, lifetime.Token);
                if (!IsDisposed)
                {
                    Fill(updated.Id);
                    status.Text = $"Version {updated.Version} installiert.";
                    ExtensionsChanged?.Invoke();
                }
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or
                OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                checkingUpdate = false;
                if (!IsDisposed) updates.Enabled = Current()?.Repository is not null;
            }
        };
        check.Click += (_, _) =>
        {
            try
            {
                var matches = engine.MatchGopeedManifests(address.Text);
                status.Text = matches.Length == 0 ? I18n.Get("No active manifest profile fits the link.", "8ff5b7b28617") :
                    $"{matches.Length} {I18n.Get("Appropriate manifest profiles.", "55ddabc72e56")} {string.Join(", ", matches.Take(4).Select(item => item.Title))}";
                if (matches.Length > 0) Fill(matches[0].Id);
            }
            catch (FormatException error) { status.Text = I18n.Display(error.Message); }
        };
        run.Click += async (_, _) =>
        {
            var archive = Current() is { } selected ? engine.InstalledPluginPackage(selected.Id) : null;
            if (archive is null)
            {
                using var picker = new OpenFileDialog { Filter = "Erweiterungspaket|*.zip", CheckFileExists = true };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                archive = picker.FileName;
            }
            run.Enabled = false;
            try
            {
                var route = (routes.SelectedItem as RouteServiceChoice)?.Id;
                var source = address.Text.Trim();
                var review = await engine.ReviewGopeedFiles(archive, source,
                    string.IsNullOrEmpty(route) ? null : route, lifetime.Token);
                var files = review.Files;
                if (IsDisposed) return;
                details.Text = string.Join(Environment.NewLine, files.Select(file =>
                    string.Join("  ·  ", new[] { file.Name, file.Size is long size ? DownloadIntakeWindow.FormatSize(size) : null,
                        file.RelativeFolder, file.Url, file.TransferIssue, file.FolderIssue }.Where(part => !string.IsNullOrEmpty(part)))));
                status.Text = $"{files.Length} {I18n.Get("Download addresses from onResolve.", "b0e39e6e0f8d")}";
                if (files.Length == 0 || string.IsNullOrEmpty(route) && !files.Any(file => file.GeneratedLocally)) return;
                using var selection = new Form();
                ServicesWindow.Style(selection, I18n.Get("Taking over files", "8691bd6a60d0"), new Size(680, 400));
                var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
                list.Items.AddRange(files.Select(file => (object)string.Join("  ·  ", new[] { file.Name ?? file.Url,
                    file.Size is long size ? DownloadIntakeWindow.FormatSize(size) : null,
                    file.RelativeFolder, file.GeneratedLocally ? I18n.Get("Locally produced", "7e8fea57fb93") : file.TransferIssue, file.FolderIssue }
                    .Where(part => !string.IsNullOrEmpty(part)))).ToArray());
                var actions = MainWindow.Toolbar();
                actions.Dock = DockStyle.Bottom;
                var take = MainWindow.Button(I18n.Get("Selection in queue", "98c4379d430e"), true);
                take.Enabled = false;
                take.DialogResult = DialogResult.OK;
                list.ItemCheck += (_, args) =>
                {
                    if (string.IsNullOrEmpty(route) || files[args.Index].GeneratedLocally || files[args.Index].TransferIssue is not null)
                        args.NewValue = args.CurrentValue;
                    take.Enabled = list.CheckedItems.Count + (args.NewValue == args.CurrentValue ? 0 :
                        args.NewValue == CheckState.Checked ? 1 : -1) > 0;
                };
                var close = MainWindow.Button(I18n.Get("Preview only", "59246866df2f"));
                close.DialogResult = DialogResult.Cancel;
                selection.CancelButton = close;
                var saveLocal = MainWindow.Button(I18n.Get("Store local file …", "d81d2412bbc5"));
                saveLocal.Visible = files.Any(file => file.GeneratedLocally);
                saveLocal.Enabled = false;
                list.SelectedIndexChanged += (_, _) => saveLocal.Enabled = list.SelectedIndex >= 0 && files[list.SelectedIndex].GeneratedLocally;
                saveLocal.Click += async (_, _) =>
                {
                    if (list.SelectedIndex < 0 || !files[list.SelectedIndex].GeneratedLocally) return;
                    var file = files[list.SelectedIndex];
                    using var picker = new SaveFileDialog { FileName = file.Name ?? "plugin.bin",
                        CheckPathExists = true, Filter = "All files|*.*" };
                    if (picker.ShowDialog(selection) != DialogResult.OK) return;
                    try
                    {
                        await GopeedResolver.SaveGeneratedFile(file, picker.FileName, lifetime.Token);
                        if (!selection.IsDisposed) saveLocal.Text = I18n.Get("Saved · Re-store …", "a208167fbb40");
                    }
                    catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
                    { if (!selection.IsDisposed) MessageBox.Show(selection, error.Message, selection.Text); }
                };
                take.Visible = !string.IsNullOrEmpty(route);
                var folders = new CheckBox
                {
                    Text = I18n.Get("Adopt proposed subfolders", "2701f985660d"), AutoSize = true,
                    Visible = files.Any(file => file.RelativeFolder is not null) && !string.IsNullOrEmpty(route),
                    Margin = new(8, 7, 8, 0)
                };
                actions.Controls.AddRange([take, saveLocal, close, folders]);
                selection.Controls.Add(list);
                selection.Controls.Add(actions);
                if (await SettingsNavigator.Edit(this,selection) != DialogResult.OK || string.IsNullOrEmpty(route)) return;
                var indices = list.CheckedIndices.Cast<int>().ToArray();
                await engine.QueueExtensionTransfer(new(archive, source, route,
                    indices.Select(index => files[index].SelectionId!).ToArray(), folders.Checked, review.PreviewId), lifetime.Token);
                if (!IsDisposed) status.Text = I18n.Get("Transfer selected files to the queue.", "a692aae1267e");
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or
                OperationCanceledException or System.Text.Json.JsonException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) run.Enabled = true; }
        };
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        reload = () => Fill(Current()?.Id);
        Disposed += (_, _) => empty.Dispose();
        Fill(null);

        GopeedManifest? Current() => packages.SelectedItems.Count == 0 ? null : packages.SelectedItems[0].Tag as GopeedManifest;
        void Apply(GopeedManifest selected, bool? enabled)
        {
            try
            {
                engine.SetGopeedManifest(selected.Id, enabled);
                Fill(enabled is null ? null : selected.Id);
                ExtensionsChanged?.Invoke();
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException) { status.Text = I18n.Display(error.Message); }
        }
        void UpdateActiveSettings(GopeedManifest[] manifests)
        {
            if (!inline) return;
            var active = manifests.Where(item => item.Enabled).OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var ids = active.ToDictionary(item => item.Id, StringComparer.Ordinal);
            ActivePluginSettings.SuspendLayout();
            try
            {
                ActivePluginSettings.Controls.Remove(empty);
                foreach (var (key, editor) in editors.ToArray())
                {
                    if (ids.TryGetValue(key, out var manifest) && editor.Hash == manifest.Sha256) continue;
                    editor.Section.Dispose();
                    editors.Remove(key);
                }
                for (int index = 0; index < active.Length; index++)
                {
                    var manifest = active[index];
                    if (!editors.TryGetValue(manifest.Id, out var editor))
                    {
                        var section = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true,
                            AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = DesktopAppearance.Current.Surface,
                            Margin = new Padding(0, 0, 0, 10) };
                        section.ColumnStyles.Add(new(SizeType.Percent, 100));
                        var heading = MainWindow.MakeLabel(manifest.Title, DesktopAppearance.Current.Accent);
                        heading.Font = new("Segoe UI Semibold", 13);
                        heading.Margin = new Padding(12, 10, 3, 3);
                        section.Controls.Add(heading);
                        var fields = manifest.Settings.Any(setting => setting.CanEdit)
                            ? GopeedSettingsWindow.BuildEditor(engine, manifest)
                            : MainWindow.MakeLabel(I18n.Get("This plugin does not provide editable settings.", "9178856a30c0"), ForeColor);
                        section.Controls.Add(fields);
                        editor = (manifest.Sha256, section);
                        editors.Add(manifest.Id, editor);
                        ActivePluginSettings.Controls.Add(section);
                    }
                    ActivePluginSettings.Controls.SetChildIndex(editor.Section, index);
                }
                if (active.Length == 0) ActivePluginSettings.Controls.Add(empty);
            }
            finally { ActivePluginSettings.ResumeLayout(true); }
        }

        void Fill(string? id)
        {
            var manifests = engine.GopeedManifests();
            filling = true;
            packages.BeginUpdate();
            try
            {
                packages.Items.Clear();
                details.Clear();
                toggle.Enabled = remove.Enabled = settings.Enabled = updates.Enabled = false;
                foreach (var item in manifests)
                {
                    var row = new ListViewItem([item.Title, item.Version]) { Tag = item };
                    if (!item.Enabled) row.ForeColor = Color.Silver;
                    packages.Items.Add(row);
                    if (inline) row.Checked = item.Enabled;
                    if (id == item.Id) row.Selected = true;
                }
            }
            finally
            {
                packages.EndUpdate();
                filling = false;
            }
            UpdateActiveSettings(manifests);
        }
    }
}
