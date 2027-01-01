using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed class GopeedStoreWindow : Form
{
    internal string? InstalledId { get; private set; }

    internal event Action? ExtensionInstalled;
    private Action? reload;
    internal void Reload() => reload?.Invoke();
    private Action? reloadSources;
    internal void ReloadSources() => reloadSources?.Invoke();

    internal GopeedStoreWindow(Engine engine, bool showInstalledManager = false, bool inline = false)
    {
        ServicesWindow.Style(this, "MultiTunnelDL · Erweiterungskatalog", new Size(1080, 665));
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimumSize = new(755, 485);
        var theme = DesktopAppearance.Current;
        var tips = new ToolTip();
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 4 };
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.Absolute, 70));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(panel);
        var bar = MainWindow.Toolbar();
        bar.WrapContents = true;
        var routePicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180,
            DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = "App-Route" };
        var routes = engine.GopeedPreviewRoutes();
        routePicker.Items.AddRange(routes);
        if (routes.Length > 0) routePicker.SelectedIndex = 0;
        var load = MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"), true);
        var search = MainWindow.Editor("");
        search.Dock = DockStyle.None;
        search.Width = 172;
        search.PlaceholderText = I18n.Get("Name, description or source", "cd4e10104fbf");
        var sort = Picker(I18n.Get("Sorting", "59ff9eb120be"), 138, [I18n.Get("Starlings", "14dd39ba3edb"), I18n.Get("Installations", "b5ca77703d15"), I18n.Get("Last updated", "5d82dcbd38d0"), "Name"]);
        var sourceFilter = Picker(I18n.Get("Catalogue area", "bb73112270b3"), 114, ["Community", I18n.Get("All", "3801a35c5182"), I18n.Get("Installed", "ec9a9b00098e")]);
        bar.Controls.AddRange([search, sort, sourceFilter, routePicker, load]);
        var manage = MainWindow.Button(I18n.Get("Manage installed", "9c76ece94fcf"));
        var history = MainWindow.Button(I18n.Get("Previous test runs …", "a3c5b941ddaa"));
        history.Click += (_, _) => ShowHistory(engine);
        bar.Controls.Add(history);
        if (showInstalledManager) bar.Controls.Add(manage);
        MainWindow.FitActions(panel,bar);
        panel.Controls.Add(bar, 0, 0);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var cards = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new(0, 0, 12, 0) };
        scroll.Controls.Add(cards);
        panel.Controls.Add(scroll, 0, 1);
        var description = new TextBox { ReadOnly = true, Multiline = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, BackColor = theme.Surface, ForeColor = ForeColor };
        panel.Controls.Add(description, 0, 2);
        var actions = MainWindow.Toolbar();
        var install = MainWindow.Button(I18n.Get("Download selected components", "9f39366f0b25"), true);
        var verify = MainWindow.Button(I18n.Get("Check the installed package", "a7be070420f7"));
        var status = MainWindow.MakeLabel("", theme.Muted);
        status.AutoSize = true;
        actions.Controls.AddRange([install, verify, status]);
        panel.Controls.Add(actions, 0, 3);

        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var filterDelay = new System.Windows.Forms.Timer { Interval = 175 };
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); filterDelay.Dispose(); tips.Dispose(); };
        var entries = engine.LocalPluginCatalog();
        var installedEntries = engine.GopeedManifests().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        string source = I18n.Get("Delivered status as of 8 December 2026", "63538ad5b0a2");
        GopeedStoreEntry? selected = null;
        AccentButton? selectedCard = null;
        int columns = 0;
        bool filling = false;
        bool busy = false;
        ExtensionPackageProof? lastProof = null;
        reload = () =>
        {
            installedEntries = engine.GopeedManifests().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
            Fill();
        };
        reloadSources = () =>
        {
            entries = engine.LocalPluginCatalog();
            source = I18n.Get("Provided catalogue with your sources", "fda21dc7e0e9");
            Fill();
        };
        manage.Click += (_, _) =>
        {
            using var manager = new GopeedManifestsWindow(engine, enableCatalog: false);
            manager.ShowDialog(this);
            installedEntries = engine.GopeedManifests().ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
            Fill();
        };
        search.TextChanged += (_, _) => { filterDelay.Stop(); filterDelay.Start(); };
        filterDelay.Tick += (_, _) => { filterDelay.Stop(); Fill(); };
        sort.SelectedIndexChanged += (_, _) => Fill();
        sourceFilter.SelectedIndexChanged += (_, _) => Fill();
        scroll.Resize += (_, _) => { if (!filling && columns != ColumnCount()) Fill(); };
        routePicker.SelectedIndexChanged += (_, _) => RefreshActions();
        load.Click += async (_, _) => await Run(async () =>
        {
            status.Text = I18n.Get("The catalogue is retrieved …", "0fc036cdb123");
            var live = await engine.GopeedStore(CurrentRoute()!.Id, token);
            if (IsDisposed) return;
            if (live.Length == 0) throw new IOException(I18n.Get("The catalogue does not contain valid extensions.", "9ff0dcbf04fa"));
            entries = engine.MergePluginCatalog(live);
            source = I18n.Get("Online catalogue and community sources provided", "8fa1e8f8cdf9");
            Fill();
        });
        verify.Click += async (_, _) =>
        {
            if (Current() is not { } entry) return;
            await Run(async () =>
            {
                status.Text = I18n.Get("The installed package is read …", "2875d68f3f91");
                var proof = await engine.VerifyExtensionPackage(entry.Id, token);
                if (IsDisposed) return;
                lastProof = proof;
                status.Text = proof.Outcome == "verified" ? I18n.Get("Installed package checked.", "07fcd57c2146") : PackageProofText(proof);
            });
        };
        install.Click += async (_, _) =>
        {
            if (Current() is not { } entry || CurrentRoute() is not { } route) return;
            if (MessageBox.Show(this, $"{entry.Title} {entry.Version} installieren?\n\nGitHub · {entry.Repository}\nCommit · {entry.Commit}",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            await Run(async () =>
            {
                status.Text = I18n.Get("Package is loaded and checked …", "c7721cbcc07b");
                var installed = await engine.InstallGopeedStoreEntry(entry, route.Id, token);
                if (IsDisposed) return;
                InstalledId = installed.Id;
                if (!showInstalledManager && !inline) DialogResult = DialogResult.OK;
                else
                {
                    installedEntries[installed.Id] = installed;
                    Fill();
                    ExtensionInstalled?.Invoke();
                    status.Text = I18n.Get("Extension saved. Release execution via URL check.", "90e3368db384");
                }
            });
        };

        Fill();
        GopeedStoreEntry? Current() => selected;
        RouteServiceChoice? CurrentRoute() => routePicker.SelectedItem as RouteServiceChoice;
        int ColumnCount() => scroll.ClientSize.Width >= 935 ? 3 : 2;

        void Fill()
        {
            string term = search.Text.Trim();
            var ordered = sort.SelectedIndex switch
            {
                1 => entries.OrderByDescending(item => item.InstallCount),
                2 => entries.OrderByDescending(item => item.UpdatedAt),
                3 => entries.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                _ => entries.OrderByDescending(item => item.Stars)
            };
            var visible = ordered.ThenBy(item => item.Title).Where(entry =>
                (sourceFilter.SelectedIndex == 1 || sourceFilter.SelectedIndex == 0 && entry.IsCommunity ||
                    sourceFilter.SelectedIndex == 2 && installedEntries.ContainsKey(entry.Id)) &&
                (entry.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || entry.Repository.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    entry.Description.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
            var selectedId = selected?.Id;
            selected = visible.FirstOrDefault(entry => entry.Id == selectedId);
            selectedCard = null;
            filling = true;
            cards.SuspendLayout();
            try
            {
                foreach (var item in cards.Controls.Cast<Control>().ToArray()) item.Dispose();
                columns = ColumnCount();
                cards.ColumnCount = columns;
                cards.RowCount = Math.Max(1, (visible.Length + columns - 1) / columns);
                cards.ColumnStyles.Clear();
                cards.RowStyles.Clear();
                for (int i = 0; i < columns; i++) cards.ColumnStyles.Add(new(SizeType.Percent, 100f / columns));
                for (int i = 0; i < cards.RowCount; i++) cards.RowStyles.Add(new(SizeType.Absolute, 121));
                for (int i = 0; i < visible.Length; i++)
                {
                    var entry = visible[i];
                    var card = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new(3, 5, 6, 4), Padding = new(6),
                        BackColor = theme.Surface, ColumnCount = 2, RowCount = 3 };
                    card.ColumnStyles.Add(new(SizeType.Percent, 100));
                    card.ColumnStyles.Add(new(SizeType.Absolute, 42));
                    card.RowStyles.Add(new(SizeType.Absolute, 38));
                    card.RowStyles.Add(new(SizeType.Absolute, 22));
                    card.RowStyles.Add(new(SizeType.Percent, 100));
                    var name = MainWindow.Button(entry.Title);
                    name.Dock = DockStyle.Fill;
                    name.AutoSize = false;
                    name.TextAlign = ContentAlignment.MiddleLeft;
                    name.Margin = new(0);
                    var repo = MainWindow.Button(I18n.Get("Opening the source repository", "6216e8914390"));
                    repo.IconOnly = true;
                    repo.Glyph = "\uE8A7";
                    repo.AutoSize = false;
                    repo.Dock = DockStyle.Fill;
                    repo.Margin = new(0);
                    repo.AccessibleName = $"{I18n.Get("Source for", "89e86305565b")} {entry.Title} {I18n.Get("Open", "b804de742720")}";
                    tips.SetToolTip(repo, repo.AccessibleName);
                    repo.Click += (_, _) =>
                    {
                        try { Process.Start(new ProcessStartInfo($"https://github.com/{entry.Repository}/tree/{entry.Commit}") { UseShellExecute = true })?.Dispose(); }
                        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                        { status.Text = I18n.Display(error.Message); }
                    };
                    name.Click += (_, _) =>
                    {
                        if (selectedCard is not null) selectedCard.BackColor = theme.Surface;
                        selectedCard = name;
                        name.BackColor = theme.Selected;
                        selected = entry;
                        RefreshActions();
                    };
                    if (entry == selected) { selectedCard = name; name.BackColor = theme.Selected; }
                    card.Controls.Add(name, 0, 0);
                    card.Controls.Add(repo, 1, 0);
                    var installed = installedEntries.GetValueOrDefault(entry.Id);
                    var version = entry.Repository.Split('/')[0] + " · " + entry.Version +
                        (installed is null ? "" : $" · Installed {installed.Version}");
                    AddLine(version, theme.Accent, 1);
                    AddLine(entry.Description, theme.Muted, 2);
                    cards.Controls.Add(card, i % columns, i / columns);

                    void AddLine(string text, Color color, int row)
                    {
                        var line = new Label { Text = text, ForeColor = color, AutoEllipsis = true, Dock = DockStyle.Fill,
                            Margin = new(7, 0, 0, 0) };
                        card.Controls.Add(line, 0, row);
                        card.SetColumnSpan(line, 2);
                    }
                }
            }
            finally { cards.ResumeLayout(); filling = false; }
            status.Text = $"{visible.Length} {I18n.Get("Extensions ·", "6f16205c9825")} {source}" +
                (routes.Length == 0 ? (" " + I18n.Get("· Installation requires a protected app route.", "a5ecea9858d5")) : "");
            RefreshActions();
        }

        void RefreshActions()
        {
            var entry = Current();
            load.Enabled = !busy && CurrentRoute() is not null;
            history.Enabled = manage.Enabled = !busy;
            install.Enabled = load.Enabled && entry is not null && installedEntries.GetValueOrDefault(entry.Id)?.Version != entry.Version;
            routePicker.Enabled = !busy;
            verify.Enabled = !busy && entry is not null && installedEntries.ContainsKey(entry.Id);
            description.Text = entry is null ? "" : $"{entry.Description}\r\nGitHub · {entry.Repository} · {entry.Commit}\r\n" +
                $"{entry.Stars:N0} {I18n.Get("Stars ·", "4f341bcdc276")} {entry.InstallCount:N0} {I18n.Get("Installations", "b5ca77703d15")}";
            if (entry is null) return;
            var information = engine.ExtensionInventory([entry]).First(item => item.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
            foreach (var run in information.HistoricalRuns)
            {
                description.Text += $"\r\n{run.ObservedOn:d} · Version {run.Version} · {Result(run)} · {run.Scope}.";
                if (run.Bytes is long bytes) description.Text += $" {run.File} · {bytes:N0} Bytes.";
                if (run.Limitation is { } limitation) description.Text += $" {limitation}";
            }
            if (information.InstalledVersion is not { } version) return;
            description.Text += $"\r\nInstalled {version} · {(information.Enabled ? "aktiv" : "deaktiviert")}" +
                $" · {information.CompletedDownloads} {I18n.Get("Finished orders with this package", "2643a54de1fc")}";
            if (lastProof is { } proof && proof.Id.Equals(information.Id, StringComparison.OrdinalIgnoreCase) &&
                proof.ExpectedPackageSha256 == information.PackageSha256 && proof.ManifestSha256 == information.ManifestSha256)
                description.Text += $"\r\n{PackageProofText(proof)} · {proof.CheckedAt.ToLocalTime():g}";
            if (information.LastCompletion is { } last)
                description.Text += $"\r\nFinal financial statements {last.CompletedAt.ToLocalTime():g} {I18n.Get("· Mission", "164c350fe6ae")} {last.TaskId}";
            foreach (var hook in information.Hooks.Where(hook => hook.Declared))
            {
                string detail = !hook.ScriptPresent ? I18n.Get("Script entry missing", "1806acd0fcfd") :
                    $"{hook.ObservedTasks} Orders with success · {hook.FailedTasks} With error";
                if (hook.LastObservedAt is { } lastObserved) detail += $" {I18n.Get("· Last success", "516642edaaca")} {lastObserved.ToLocalTime():g}";
                if (hook.BlockedTasks > 0) detail += $" · {hook.BlockedTasks} blockiert";
                if (hook.CancelledTasks > 0) detail += $" · {hook.CancelledTasks} {I18n.Get("Cancelled", "81ed06b1e218")}";
                if (hook.EarlierQueueEntries > 0) detail += $" · {hook.EarlierQueueEntries} {I18n.Get("Previous transfers", "e9e46f47c470")}";
                description.Text += $"\r\n{hook.Hook} · {detail}";
            }
        }

        static string PackageProofText(ExtensionPackageProof proof) => proof.Outcome switch
        {
            "verified" => $"Package and manifesto are in agreement · {proof.VerifiedHooks.Length} Scripting events checked",
            "manifest-only" => I18n.Get("For this entry, a manifest is stored", "d4bd8ced6f8f"),
            "missing" => I18n.Get("Installed ZIP is missing", "eab82f582506"),
            "package-mismatch" => I18n.Get("The checksum of the installed ZIP differs", "6489ef48e92a"),
            "selection-changed" => I18n.Get("The installed version has since been changed", "2c82413180a0"),
            _ => $"Package check failed{proof.Outcome})"
        };

        static ComboBox Picker(string label, int width, object[] options)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, AccessibleName = label };
            box.Items.AddRange(options);
            box.SelectedIndex = 0;
            return box;
        }

        async Task Run(Func<Task> action)
        {
            busy = true;
            RefreshActions();
            try { await action(); }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or UnauthorizedAccessException or
                OperationCanceledException or System.Text.Json.JsonException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                busy = false;
                if (!IsDisposed) RefreshActions();
            }
        }
    }

    private void ShowHistory(Engine engine)
    {
        var runs = engine.ExtensionHistory();
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("MultiTunnelDL · Previous Extension Checks", "fb758bb8c362"), new Size(1000, 455));
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            HideSelection = false, ShowItemToolTips = true };
        list.Columns.Add(I18n.Get("Enlargement", "818678a7b599"), 170);
        list.Columns.Add(I18n.Get("Date", "9135882d323c"), 95);
        list.Columns.Add("Manifestversion", 110);
        list.Columns.Add(I18n.Get("Result", "cd8e22cf7439"), 125);
        list.Columns.Add(I18n.Get("Tested sequence", "19bff7a91666"), 230);
        list.Columns.Add(I18n.Get("Package allocation", "5e626ca5b6a5"), 215);
        foreach (var run in runs)
        {
            string relation = run.VersionRelation switch
            {
                "manifest-version-only" => I18n.Get("Installed manifest version matches", "0c57a3ce2ea1"),
                "different-version" => $"Other version installed · {run.InstalledVersion}",
                _ => I18n.Get("No installed package", "79f34da44c0c")
            };
            var row = new ListViewItem([run.Title, run.ObservedOn.ToString("d"), run.Version, Result(run), run.Scope, relation])
            {
                ToolTipText = string.Join(" · ", new[] { run.PluginId, run.Source, run.File, run.Limitation }.OfType<string>())
            };
            list.Items.Add(row);
        }
        dialog.Controls.Add(list);
        dialog.ShowDialog(this);
    }

    private static string Result(ExtensionHistoricalEvidence run) =>
        run.Outcome == "downloaded" ? I18n.Get("File complete", "3183afcef5ff") : I18n.Get("Preview blocked", "ff98419d7079");
}
