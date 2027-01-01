using MultiTunnelDL.Core;

internal sealed class TorrentRssWindow : Form
{
    private sealed record RuleChoice(string Caption, string? Name);

    internal TorrentRssWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · RSS rules", "3451bd0b0755"), new Size(730, 650));
        var grid = ServicesWindow.Grid(this, 15);
        var feeds = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ServiceView.Name) };
        var rules = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(RuleChoice.Caption) };
        var ruleName = MainWindow.Editor("");
        ruleName.MaxLength = 80;
        ruleName.PlaceholderText = I18n.Get("For example, stable Linux versions", "4baa539e8819");
        var routes = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(RouteServiceChoice.Name) };
        routes.Items.AddRange(engine.ServiceProbeRoutes().Where(route => route.Id != Engine.HostDiagnosticRoute && route.Id != Engine.DirectRoute).ToArray());
        var include = MainWindow.Editor("");
        include.PlaceholderText = I18n.Get("All words must appear in the title", "cb81eaaa73ac");
        var exclude = MainWindow.Editor("");
        exclude.PlaceholderText = I18n.Get("One of these words excludes a hit", "c72f3ab939b7");
        var interval = new NumericUpDown { Minimum = 5, Maximum = 1440, Value = 30, Width = 90 };
        var enabled = new CheckBox { Text = I18n.Get("Get feed automatically and line up suitable torrents", "da031c31afef"), AutoSize = true };
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var preview = MainWindow.Button(I18n.Get("See the hits", "d7dafd02fdb9"));
        var refresh = MainWindow.Button(I18n.Get("Now call up", "351948f99e70"));
        var remove = MainWindow.Button(I18n.Get("Remove the rule", "8ec2a930d8a7"));
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        status.MaximumSize = new Size(490, 0);
        var toolbar = MainWindow.Toolbar();
        toolbar.Controls.AddRange([save, preview, refresh, remove]);
        ServicesWindow.Row(grid, I18n.Get("RSS/Atomic Discovery Service", "6dbc22796746"), feeds, 0);
        ServicesWindow.Row(grid, I18n.Get("Rule of this feed", "351df7402ca4"), rules, 1);
        ServicesWindow.Row(grid, I18n.Get("Name of the rule", "eefe5872f20f"), ruleName, 2);
        ServicesWindow.Row(grid, I18n.Get("VPN profile", "2b79ede1c640"), routes, 3);
        ServicesWindow.Row(grid, I18n.Get("Title shall contain:", "79da3a7ca628"), include, 4);
        ServicesWindow.Row(grid, I18n.Get("Title does not contain any", "603f04055ad7"), exclude, 5);
        ServicesWindow.Row(grid, I18n.Get("Interval in minutes", "95a580e84dd2"), interval, 6);
        ServicesWindow.Row(grid, I18n.Get("Automatic", "2fb4dbdd0eaa"), enabled, 7);
        grid.Controls.Add(toolbar, 1, 8);
        grid.Controls.Add(status, 1, 9);
        grid.RowStyles[9] = new(SizeType.Absolute, 43);
        var matches = MainWindow.Editor("", true);
        matches.ReadOnly = true;
        matches.AccessibleName = I18n.Get("Preview of the appropriate RSS titles", "ad51a3bf6f59");
        grid.RowStyles[10] = new(SizeType.Absolute, 115);
        ServicesWindow.Row(grid, "Treffervorschau", matches, 10);
        var name = MainWindow.Editor("");
        name.PlaceholderText = I18n.Get("For example, Linux ISOs", "510432952593");
        var source = MainWindow.Editor("");
        source.PlaceholderText = "https://…";
        ServicesWindow.Row(grid, I18n.Get("New source · Name", "c109aee47a01"), name, 11);
        ServicesWindow.Row(grid, I18n.Get("RSS/Atom address", "252906d50cb5"), source, 12);
        var add = MainWindow.Button(I18n.Get("Store feed", "aff80025cab9"));
        grid.Controls.Add(add, 1, 13);
        var lifetime = new CancellationTokenSource();
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        feeds.SelectedIndexChanged += (_, _) => LoadRules();
        rules.SelectedIndexChanged += (_, _) => LoadRule();
        routes.SelectedIndexChanged += (_, _) => UpdateActions();
        add.Click += (_, _) => Execute(() =>
        {
            var saved = engine.SaveTorrentRssSource(name.Text, source.Text);
            LoadFeeds(saved.Name);
            name.Clear();
            source.Clear();
            status.Text = I18n.Get("Now set the filter and the retrieval interval.", "8d3042ff4208");
        });
        preview.Click += async (_, _) =>
        {
            if (feeds.SelectedItem is not ServiceView feed || routes.SelectedItem is not RouteServiceChoice route) return;
            toolbar.Enabled = feeds.Enabled = rules.Enabled = routes.Enabled = add.Enabled = false;
            matches.Clear();
            try
            {
                var items = await engine.PreviewTorrentRss(feed.Name, route.Id, include.Text, exclude.Text, lifetime.Token);
                if (IsDisposed) return;
                matches.Lines = items.Select(item => item.Title).ToArray();
                status.Text = $"{items.Length} {I18n.Get("Preview hits. The queue has not been changed.", "a48254a6043f")}";
            }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or
                OperationCanceledException or System.Xml.XmlException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) toolbar.Enabled = feeds.Enabled = rules.Enabled = routes.Enabled = add.Enabled = true; }
        };
        save.Click += (_, _) => Execute(() =>
        {
            if (feeds.SelectedItem is not ServiceView feed || routes.SelectedItem is not RouteServiceChoice route) return;
            var selectedName = (rules.SelectedItem as RuleChoice)?.Name;
            var requestedName = selectedName ?? ruleName.Text.Trim();
            if (selectedName is null && (requestedName.Length == 0 || rules.Items.Cast<RuleChoice>().Any(item =>
                string.Equals(item.Name, requestedName, StringComparison.OrdinalIgnoreCase))))
                throw new FormatException(I18n.Get("Give the new rule its own name.", "5945fcf524e2"));
            var saved = engine.SaveTorrentRssRule(feed.Name, include.Text, exclude.Text, route.Id, (int)interval.Value,
                enabled.Checked, requestedName);
            LoadRules(saved.Name);
            status.Text = I18n.Get("RSS rule is stored.", "887e02521529");
        });
        remove.Click += (_, _) => Execute(() =>
        {
            if (feeds.SelectedItem is not ServiceView feed || (rules.SelectedItem as RuleChoice)?.Name is not { } selected) return;
            engine.RemoveTorrentRssRule(feed.Name, selected);
            LoadRules();
            status.Text = I18n.Get("RSS rule removed.", "587ba78e2354");
        });
        refresh.Click += async (_, _) =>
        {
            if (feeds.SelectedItem is not ServiceView feed || (rules.SelectedItem as RuleChoice)?.Name is not { } selected) return;
            toolbar.Enabled = feeds.Enabled = rules.Enabled = add.Enabled = false;
            try { await engine.RefreshTorrentRssRule(feed.Name, lifetime.Token, selected); }
            catch (Exception error) when (error is IOException or FormatException or OperationCanceledException)
            { if (!IsDisposed) { status.Text = I18n.Display(error.Message); return; } }
            finally { if (!IsDisposed) toolbar.Enabled = feeds.Enabled = rules.Enabled = add.Enabled = true; }
            if (!IsDisposed) LoadRule();
        };
        LoadFeeds(null);

        void LoadFeeds(string? selected)
        {
            var items = engine.ListServices().Where(feed => feed.Kind == "torrent-rss").ToArray();
            feeds.Items.Clear();
            feeds.Items.AddRange(items);
            if (items.Length > 0)
                feeds.SelectedIndex = Math.Max(0, Array.FindIndex(items, feed => feed.Name.Equals(selected, StringComparison.OrdinalIgnoreCase)));
            else LoadRules();
        }

        void LoadRules(string? selected = null)
        {
            var items = (feeds.SelectedItem is ServiceView feed ? engine.TorrentRssRules()
                .Where(rule => rule.Source.Equals(feed.Name, StringComparison.OrdinalIgnoreCase))
                .Select(rule => new RuleChoice(rule.Name.Length == 0 ? "Standardregel" : rule.Name, rule.Name)) : [])
                .Append(new RuleChoice(I18n.Get("New rule …", "e55920329311"), null)).ToArray();
            rules.Items.Clear();
            rules.Items.AddRange(items);
            var index = Array.FindIndex(items, item => item.Name == selected);
            rules.SelectedIndex = selected is null ? 0 : Math.Max(0, index);
        }

        void UpdateActions() => preview.Enabled = save.Enabled = feeds.SelectedIndex >= 0 && routes.SelectedIndex >= 0;

        void LoadRule()
        {
            var rule = (feeds.SelectedItem as ServiceView) is { } feed && (rules.SelectedItem as RuleChoice)?.Name is { } selected
                ? engine.TorrentRssRules().FirstOrDefault(item => item.Source == feed.Name && item.Name == selected) : null;
            ruleName.ReadOnly = rule is not null;
            ruleName.Text = rule is null ? "" : rule.Name.Length == 0 ? "Standardregel" : rule.Name;
            include.Text = rule?.Include ?? "";
            exclude.Text = rule?.Exclude ?? "";
            interval.Value = rule?.Minutes ?? 30;
            enabled.Checked = rule?.Enabled ?? false;
            routes.SelectedIndex = rule is null ? (routes.Items.Count > 0 ? 0 : -1) :
                routes.Items.Cast<RouteServiceChoice>().ToList().FindIndex(route => route.Id == rule.Route);
            UpdateActions();
            matches.Clear();
            refresh.Enabled = remove.Enabled = rule is not null;
            status.Text = feeds.Items.Count == 0 ? I18n.Get("Add an RSS or Atom feed below.", "fb54b2346d76") :
                rule?.Problem ?? (rule?.Checked is { } @checked ? $"Last call {@checked.ToLocalTime():g} · {rule.Queued} eingereiht." :
                    I18n.Get("Each rule has its own search words, retrieval times and route.", "a81cb0f30299"));
        }

        void Execute(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { status.Text = I18n.Display(error.Message); }
        }
    }
}
