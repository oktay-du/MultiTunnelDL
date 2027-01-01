using MultiTunnelDL.Core;

internal sealed class UsenetSettingsPanel : TableLayoutPanel
{
    private sealed record NewsPreset(string Name, string Host, int Port = 563);
    private sealed record IndexerPreset(string Name, string Address);

    private static readonly NewsPreset[] NewsPresets =
    [
        new("Benutzerdefiniert", ""),
        new("ViperNews", "news.vipernews.com"),
        new("Usenet.Farm", "news.usenet.farm"),
        new("Eweka", "news.eweka.nl"),
        new("Newshosting", "news.newshosting.com"),
        new("UsenetExpress", "news.usenetexpress.com")
    ];

    private static readonly IndexerPreset[] IndexerPresets =
    [
        new("Benutzerdefiniert", ""),
        new("NZBGeek", "https://api.nzbgeek.info/api"),
        new("NZBFinder", "https://nzbfinder.ws/api"),
        new("a.b.NZB", "https://abnzb.com/api"),
        new("NZBPlanet", "https://api.nzbplanet.net/api"),
        new("DrunkenSlug", "https://drunkenslug.com/api"),
        new("Miatrix", "https://www.miatrix.com/api"),
        new(I18n.Get("NZB.life (formerly NZB.su)", "1ef35132b058"), "https://api.nzb.life/api"),
        new("DOGnzb", "https://api.dognzb.cr/api")
    ];

    private readonly Engine engine;
    private readonly bool showServers;
    private readonly bool showIndexers;

    internal UsenetSettingsPanel(Engine engine, bool servers = true, bool indexers = true)
    {
        this.engine = engine;
        showServers = servers;
        showIndexers = indexers;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        ColumnCount = 1;
        ColumnStyles.Add(new(SizeType.Percent, 100));
        Padding = new(14, 8, 14, 12);
        Reload();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && engine is not null) Reload();
    }

    private void Reload()
    {
        SuspendLayout();
        try
        {
            foreach (var control in Controls.Cast<Control>().ToArray()) control.Dispose();
            RowStyles.Clear();
            RowCount = 0;
            if (showServers) ShowServers();
            if (showIndexers) ShowIndexers();
        }
        finally { ResumeLayout(); }
    }

    private void ShowServers()
    {
        Heading(I18n.Get("Usenet accounts", "6e7ab2d49e16"));
        var main = engine.UsenetStatus();
        var fills = engine.UsenetFills();
        var routes = engine.Snapshot().Profiles.ToDictionary(profile => profile.Id, profile => profile.Name);
        if (main.Configured)
        {
            var row = Entry("1 · " + DisplayName(main.Host), Summary(main, engine.GetSettings().UsenetConnections, true));
            Action(row, I18n.Get("Edit", "84e45ee73411"), () => EditServer(main, null, primary: true));
            Check(row, engine.CheckUsenet);
        }
        else Empty(I18n.Get("Add a news server for native NZB downloads.", "9f935cfa1e57"));

        for (int index = 0; index < fills.Length; index++)
        {
            var fill = fills[index];
            var row = Entry($"{index + 2} · {DisplayName(fill.Server.Host)}", Summary(fill.Server, fill.Connections, fill.Enabled));
            Action(row, I18n.Get("Edit", "84e45ee73411"), () => EditServer(fill.Server, fill, primary: false));
            Check(row, token => engine.CheckUsenetFill(fill.Id, token));
            if (index > 0) Action(row, "↑", () => MoveFill(fill.Id, -1), I18n.Get("Replacement servers up", "891e01838dca"));
            if (index + 1 < fills.Length) Action(row, "↓", () => MoveFill(fill.Id, 1), I18n.Get("Replacement servers down", "9aaf746c5639"));
            Action(row, I18n.Get("Remove", "3828375a2d45"), () => Remove(fill.Server.Host, () => engine.RemoveUsenetFill(fill.Id)));
        }
        AddButton(I18n.Get("Adding news servers", "4e6cfb464592"), () => EditServer(main.Configured ? null : main, null, primary: !main.Configured));
        if (main.Configured || fills.Length > 0)
            AddButton(I18n.Get("Show NNTP sessions", "edbf2cb8eb7c"), () => MessageBox.Show(this, string.Join(Environment.NewLine,
                engine.UsenetSessionUsage().Select(row => $"{row.Order} · {DisplayName(row.Host)} · "+
                    (row.Enabled ? $"{row.Reserved}/{row.Limit} occupied · {row.Waiting} warten" : I18n.Get("Deactivated", "89fc217b35a4")))), I18n.Get("NNTP meetings", "1214cad236b0")));
        var preview = MainWindow.Button(I18n.Get("View NZB content …", "9663c6815ae1"));
        preview.Anchor = AnchorStyles.Left;
        preview.Click += async (_, _) =>
        {
            using var file = new OpenFileDialog { Filter = "NZB files|*.nzb;*.nzb.gz", CheckFileExists = true };
            if (file.ShowDialog(this) != DialogResult.OK) return;
            preview.Enabled = false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                var information = await Task.Run(() => Engine.PreviewLocalNzb(file.FileName, timeout.Token), timeout.Token);
                if (IsDisposed) return;
                var summary = string.Join(Environment.NewLine, Path.GetFileName(file.FileName),
                    DescribeNzb(information), "", I18n.Get("This NZB pauses to add to the queue?", "578454f5ca0f"));
                if (MessageBox.Show(this, summary, "NZB content", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                using var intakeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var receipt = await engine.AddLocalNzb(file.FileName, intakeTimeout.Token, information.ContentSha256, paused: true);
                if (!IsDisposed) MessageBox.Show(this, receipt.Added.Length > 0 ? I18n.Get("The NZB was added paused.", "7241bc4afe08") :
                    I18n.Get("This NZB is already in the queue.", "9879356e1ac3"), I18n.Get("NZB queue", "a80da9b93f36"));
            }
            catch (Exception error) { if (!IsDisposed) ShowError(this, error, I18n.Get("NZB content", "23c9cf910517")); }
            finally { if (!preview.IsDisposed) preview.Enabled = true; }
        };
        Controls.Add(preview);
        if (main.Configured)
        {
            var probe = MainWindow.Button(I18n.Get("NZB Articles check …", "0e1eb4e30198"));
            probe.Anchor = AnchorStyles.Left;
            probe.Click += async (_, _) =>
            {
                using var file = new OpenFileDialog { Filter = "NZB files|*.nzb;*.nzb.gz", CheckFileExists = true };
                if (file.ShowDialog(this) != DialogResult.OK) return;
                probe.Enabled = false;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                try
                {
                    var result = await engine.CheckLocalNzbArticles(file.FileName, timeout.Token);
                    if (IsDisposed) return;
                    var details = result.Segments.Select(segment =>
                        $"File {segment.FileNumber}, Segment {segment.SegmentNumber}/{segment.SegmentCount} · " +
                        string.Join(" → ", segment.Attempts.Where(attempt => attempt.Outcome != "not-requested")
                            .Select(attempt => $"{attempt.Host} {ArticleOutcome(attempt.Outcome)}")));
                    MessageBox.Show(this, string.Join(Environment.NewLine, details.Prepend(result.Detail)), "NZB item check", MessageBoxButtons.OK,
                        result.Status == "article-sample" ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                catch (Exception error)
                {
                    if (!IsDisposed) ShowError(this, error, I18n.Get("NZB item check", "399fe82e8cb3"));
                }
                finally { if (!probe.IsDisposed) probe.Enabled = true; }
            };
            Controls.Add(probe);
        }

        string Summary(NewsServerView server, int limit, bool enabled)
        {
            var name = server.RouteId == Engine.DirectRoute ? Engine.DirectName : routes.GetValueOrDefault(server.RouteId, I18n.Get("Tunnel missing", "018e765310ef"));
            return $"{server.Host}:{server.Port} · {limit} {(limit == 1 ? I18n.Get("Connection", "036781f17340") : I18n.Get("Connections", "3b9577b6907e"))} · {name}" +
                (enabled ? "" : (" " + I18n.Get("· Deactivated", "d6a762d95768")));
        }
    }

    private static string ArticleOutcome(string outcome) => outcome switch
    {
        "verified" => I18n.Get("Tested", "2ad44752d1a8"), "missing" => "fehlt", "rejected" => "abgelehnt", _ => I18n.Get("Unconfirmed", "40dee09213a1")
    };

    private void ShowIndexers()
    {
        Heading(I18n.Get("Public NZB search", "c116c9f33a24"));
        Empty(I18n.Get("Without registration and API keys, active sources are queried in parallel for each suitable search.", "0477532436cc"));
        foreach (var site in engine.PublicNzbIndexers())
        {
            var row = Entry(site.Name, new Uri(site.Url).Host + (site.Enabled ? " · Active" : " · Deactivated"));
            if (site.Enabled)
                Check(row, token => engine.CheckNzbIndexer(site.Name, token), site.Name + (" " + I18n.Get("Test test", "9a90a334eadf")), I18n.Get("Public search is available.", "0474ffc809a1"));
            string caption = site.Enabled ? I18n.Get("Deactivate", "7a86e994b5dd") : I18n.Get("Activation", "cfc694292805");
            Action(row, caption, () => ApplyChange(() => engine.SetPublicNzbIndexer(site.Id, !site.Enabled)),
                site.Name + " " + caption.ToLowerInvariant());
        }
        Heading(I18n.Get("Own NZB indexers", "b4fda2dc3aea"));
        var indexers = engine.NzbIndexers();
        if (indexers.Length == 0) Empty(I18n.Get("Optionally, you can add more Newznab indexers here.", "090be43d31b8"));
        foreach (var indexer in indexers)
        {
            var row = Entry(indexer.Name, indexer.Url + (indexer.HasCredential ? (" " + I18n.Get("· API keys stored", "6220ce0e2322")) : ""));
            Action(row, I18n.Get("Edit", "84e45ee73411"), () => EditIndexer(indexer));
            Check(row, token => engine.CheckNzbIndexer(indexer.Name, token), I18n.Get("Checking NZB indexers", "3f5584ae2c5b"), I18n.Get("Newznab test search successful.", "7b87631c0053"));
            Action(row, I18n.Get("Remove", "3828375a2d45"), () => Remove(indexer.Name, () => engine.RemoveNzbIndexer(indexer.Name)));
        }
        AddButton(I18n.Get("Add NZB indexer", "534f6b4a5290"), () => EditIndexer(null));
        Heading("NZB-Feeds");
        Empty(I18n.Get("The preview retrieves the stored source once through the main server tunnel.", "c3afc37835a6"));
        foreach(var record in engine.DesktopNzbFeeds())
        {
            var info=record.Status;
            var latest=info.Checked is {} at?$"{at.LocalDateTime:g} · {info.Matched} Hits · {info.Ignored} skipped · {info.Added} neu":I18n.Get("No automatic retrieval yet", "dc8743c29e9d");
            var row=Entry(record.Settings.Name,(info.Enabled?"Active":I18n.Get("Off", "f0ce94502ed9"))+ $" · {info.Minutes} min · "+(info.Problem??latest));
            Action(row,I18n.Get("Edit", "84e45ee73411"),()=>EditFeed(record));
            var preview=MainWindow.Button(I18n.Get("Preview", "69337f6de914"));
            preview.Click+=async (_,_)=>{
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
                preview.Enabled=false;
                try
                {
                    var result=await engine.PreviewNzbFeed(info.Id,timeout.Token);
                    if(!preview.IsDisposed)MessageBox.Show(this,$"{result.Matches} {I18n.Get("Hits ·", "08da347d3217")} {result.Ignored} {I18n.Get("Old stock ·", "21dbcf68c83f")} {result.Pending} For the next run\n\n"+
                        string.Join("\n",result.Titles.Select(s=>s.Length>100?s[..97]+"…":s).Take(15)),I18n.Get("NZB feed · Preview", "5ea9f88dfa32"));
                }
                catch(Exception error)when(ConfigurationError(error)||error is OperationCanceledException or InvalidOperationException)
                {if(!preview.IsDisposed)ShowError(this,error,"NZB-Feed");}
                finally{if(!preview.IsDisposed)preview.Enabled=true;}
            };
            row.Controls.Add(preview);
            if(info.Enabled)Action(row,I18n.Get("Stops", "67c37ff20e11"),()=>ApplyChange(()=>engine.StopNzbFeed(info.Id)));
            Action(row,I18n.Get("Remove", "3828375a2d45"),()=>Remove(record.Settings.Name,()=>engine.StopNzbFeed(info.Id,true)));
        }
        AddButton(I18n.Get("Add NZB feed", "e4fc59c77c5b"),()=>EditFeed(null));
    }

    private async void EditFeed(NzbFeedRecord? rule)
    {
        using var form=new NzbFeedWindow(engine,rule);
        if(await SettingsNavigator.Edit(this,form)==DialogResult.OK)Reload();
    }

    private async void EditServer(NewsServerView? original, NewsFillView? fill, bool primary)
    {
        using var form = ServicesWindow.Dialog(fill is not null ? I18n.Get("Replacement servers", "1a7d2357b2f4") : primary ? "Hauptserver" : I18n.Get("Adding replacement servers", "fe1e87e90e5c"),
            new Size(690, primary ? 326 : 360));
        var grid = ServicesWindow.Grid(form, primary ? 8 : 9);
        var preset = Presets(NewsPresets);
        var host = MainWindow.Editor(original?.Host ?? "");
        var port = Number(1, 65535, original?.Port ?? 563);
        var user = MainWindow.Editor(original?.User ?? "");
        var secret = Secret(original?.Configured == true);
        var limit = Number(1, 8, fill?.Connections ?? (primary ? engine.GetSettings().UsenetConnections : 1));
        var route = new ComboBox { Dock = DockStyle.Fill, DisplayMember = nameof(ProfileView.Name), DropDownStyle = ComboBoxStyle.DropDownList };
        var primaryServer = engine.UsenetStatus();
        var selected = original?.RouteId;
        if (string.IsNullOrEmpty(selected))
            selected = primaryServer.Configured ? primaryServer.RouteId : engine.LauncherVpnStatus().ProfileId;
        var options = engine.Snapshot().Profiles.Where(profile => (profile.Enabled || profile.Id == selected) &&
            profile.Type is not ("tor" or "socks4" or "socks4a")).ToList();
        if (primary && engine.DirectAllowed("nzb"))
            options.Add(new(Engine.DirectRoute, Engine.DirectName, "direct", true, null, "", null, null));
        route.Items.AddRange(options.Cast<object>().ToArray());
        route.SelectedItem = options.FirstOrDefault(profile => profile.Id == selected);
        var enabled = new CheckBox { Text = I18n.Get("Use in the case of missing articles", "46f8a9ab8ae8"), Checked = fill?.Enabled ?? true, AutoSize = true };

        var initial = NewsPresets.FirstOrDefault(entry => entry.Host.Equals(host.Text, StringComparison.OrdinalIgnoreCase));
        if (original is null && primaryServer.Host.Equals("news.vipernews.com", StringComparison.OrdinalIgnoreCase) &&
            !engine.UsenetFills().Any(item => item.Server.Host.Equals("news.usenet.farm", StringComparison.OrdinalIgnoreCase)))
        {
            initial = NewsPresets[2];
            host.Text = initial.Host;
        }
        preset.SelectedItem = initial ?? NewsPresets[0];
        preset.SelectedIndexChanged += (_, _) =>
        {
            if (preset.SelectedItem is not NewsPreset value || value.Host.Length == 0) return;
            host.Text = value.Host;
            port.Value = value.Port;
        };
        ServicesWindow.Row(grid, "Preset", preset, 0);
        ServicesWindow.Row(grid, "Newsserver", host, 1);
        ServicesWindow.Row(grid, "TLS-Port", port, 2);
        ServicesWindow.Row(grid, I18n.Get("NNTP username", "f589764b79f3"), user, 3);
        ServicesWindow.Row(grid, I18n.Get("NNTP password", "107069bced9c"), secret, 4);
        ServicesWindow.Row(grid, "Tunnel", route, 5);
        var limits=MainWindow.Toolbar();
        limit.Dock=DockStyle.None;
        limit.Width=84;
        limits.Controls.AddRange([limit,AppPresetMenu.Create(("UsenetConnections",limit))]);
        ServicesWindow.Row(grid, "Verbindungslimit", limits, 6);
        if (!primary) ServicesWindow.Row(grid, "Active", enabled, 7);

        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(form, grid, save, primary ? 7 : 8);
        save.Click += (_, _) =>
        {
            try
            {
                if (route.SelectedItem is not ProfileView profile) throw new FormatException(I18n.Get("Choose a tunnel.", "fa0d9489c30a"));
                if (primary) engine.ConfigureUsenet(host.Text, (int)port.Value, user.Text, secret.Text, profile.Id, (int)limit.Value);
                else engine.SaveUsenetFill(fill?.Id, host.Text, (int)port.Value, user.Text, secret.Text, profile.Id, (int)limit.Value, enabled.Checked);
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (ConfigurationError(error)) { ShowError(form, error); }
        };
        if (await SettingsNavigator.Edit(this,form) == DialogResult.OK) Reload();
    }

    private async void EditIndexer(ServiceView? indexer)
    {
        using var form = ServicesWindow.Dialog(indexer is null ? I18n.Get("Add NZB indexer", "534f6b4a5290") : I18n.Get("Processing NZB indexers", "fef2739ffcde"), new Size(690, 208));
        var grid = ServicesWindow.Grid(form, 5);
        var preset = Presets(IndexerPresets);
        var name = MainWindow.Editor(indexer?.Name ?? "");
        var endpoint = MainWindow.Editor(indexer?.Url ?? "");
        endpoint.PlaceholderText = I18n.Get("HTTPS address of the Newznab API endpoint", "99949072fcda");
        var secret = Secret(indexer?.HasCredential == true);
        preset.SelectedItem = IndexerPresets.FirstOrDefault(entry => entry.Address == endpoint.Text) ?? IndexerPresets[0];
        preset.SelectedIndexChanged += (_, _) =>
        {
            if (preset.SelectedItem is not IndexerPreset value || value.Address.Length == 0) return;
            name.Text = value.Name;
            endpoint.Text = value.Address;
        };
        ServicesWindow.Row(grid, "Preset", preset, 0);
        ServicesWindow.Row(grid, "Name", name, 1);
        ServicesWindow.Row(grid, I18n.Get("Newznab API address", "6f12d447f7eb"), endpoint, 2);
        ServicesWindow.Row(grid, I18n.Get("API keys", "de526edf818f"), secret, 3);

        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(form, grid, save, 4);
        save.Click += (_, _) =>
        {
            try
            {
                engine.SaveNzbIndexer(indexer?.Name, name.Text, endpoint.Text, secret.Text);
                form.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (ConfigurationError(error)) { ShowError(form, error); }
        };
        if (await SettingsNavigator.Edit(this,form) == DialogResult.OK) Reload();
    }

    private FlowLayoutPanel Entry(string name, string detail)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2,
            Padding = new(8, 5, 4, 5), Margin = new(0, 0, 0, 5), BackColor = DesktopAppearance.Current.Surface };
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.ColumnStyles.Add(new(SizeType.AutoSize));
        var labels = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = new(0) };
        labels.Controls.Add(MainWindow.MakeLabel(name, DesktopAppearance.Current.Text));
        var info = MainWindow.MakeLabel(detail, DesktopAppearance.Current.Muted);
        info.MaximumSize = new(405, 0);
        labels.ClientSizeChanged += (_, _) =>
        {
            if (labels.ClientSize.Width > 20) info.MaximumSize = new(Math.Min(405, labels.ClientSize.Width - 6), 0);
        };
        labels.Controls.Add(info);
        var actions = MainWindow.Toolbar();
        actions.Margin = new(0);
        actions.Anchor = AnchorStyles.Right;
        row.Controls.Add(labels, 0, 0);
        row.Controls.Add(actions, 1, 0);
        Controls.Add(row);
        return actions;
    }

    private void Heading(string text)
    {
        var label = MainWindow.MakeLabel(text, DesktopAppearance.Current.Accent);
        label.Font = new("Segoe UI Semibold", 13);
        label.Margin = new(0, 10, 0, 6);
        Controls.Add(label);
    }

    private void Empty(string text)
    {
        var label = MainWindow.MakeLabel(text, DesktopAppearance.Current.Muted);
        label.Margin = new(0, 0, 0, 6);
        Controls.Add(label);
    }

    private void AddButton(string caption, Action add)
    {
        var button = MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"), true);
        button.AccessibleName = caption;
        button.Anchor = AnchorStyles.Left;
        button.Click += (_, _) => add();
        Controls.Add(button);
    }

    private static void Action(FlowLayoutPanel row, string caption, Action action, string? accessible = null)
    {
        var button = MainWindow.Button(caption);
        button.AccessibleName = accessible ?? caption;
        button.Click += (_, _) => action();
        row.Controls.Add(button);
    }

    private void Check(FlowLayoutPanel row, Func<CancellationToken, Task<object>> check,
        string title = "Checking news servers", string success = "TLS and NNTP application successful.")
    {
        var button = MainWindow.Button(I18n.Get("Check", "a1ca13575987"));
        button.AccessibleName = title;
        button.Click += async (_, _) =>
        {
            button.Enabled = false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            try
            {
                await check(timeout.Token);
                if (!IsDisposed) MessageBox.Show(this, success, title);
            }
            catch (Exception error)
            {
                if (!IsDisposed) ShowError(this, error, title);
            }
            finally { if (!button.IsDisposed) button.Enabled = true; }
        };
        row.Controls.Add(button);
    }

    private void Remove(string name, Action remove)
    {
        if (MessageBox.Show(this, $"„{name}{I18n.Get("‘Remove?’", "33d13a5c66d8")}", "Remove entry", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes) return;
        ApplyChange(remove);
    }

    private void MoveFill(string id, int direction) => ApplyChange(() => engine.MoveUsenetFill(id, direction));

    private void ApplyChange(Action change)
    {
        try { change(); Reload(); }
        catch (Exception error) when (ConfigurationError(error)) { ShowError(this, error); }
    }

    private static bool ConfigurationError(Exception error) =>
        error is IOException or UnauthorizedAccessException or FormatException or ArgumentException;

    internal static string DescribeNzb(UsenetNzbManifest manifest)
    {
        var count = $"{manifest.Files:N0} Files · {manifest.Articles:N0} Article 1";
        var bytes = manifest.DeclaredBytes is long declared ? $"Reported size   {DownloadIntakeWindow.FormatSize(declared)}" : null;
        var category = manifest.Category is { } label ? $"Category in the NCB   {label}" : null;
        var dates = manifest.OldestPost is { } first && manifest.NewestPost is { } last ?
            $"Published   {first.ToLocalTime():d} bis {last.ToLocalTime():d}" : null;
        return string.Join(Environment.NewLine, new[] { count, bytes, category, dates }.OfType<string>());
    }

    internal static string DescribeNzbAcquisition(NzbMetadataAcquisition input)
    {
        string path = input.OpenedPath.Length > 0 ? string.Join(" → ", input.OpenedPath.Select(hop => hop.Label)) : input.RouteName ?? input.RouteId;
        string host = input.ResponseHost is { } response ? $"{input.Host} → {response}" : input.Host;
        string label = input.ReusedReview ? I18n.Get("NZB from confirmed preview", "2ae9efbbddae") : I18n.Get("NCBs referred to", "2a7fb600dc62");
        return $"{label}   {input.Source} · {host} · {path} · {input.At.ToLocalTime():g}";
    }

    private static void ShowError(IWin32Window owner, Exception error, string title = "Usenet") =>
        MessageBox.Show(owner, error is OperationCanceledException ? I18n.Get("Time limit for the examination is reached.", "994d28581529") :
            error is HttpRequestException or System.Net.Sockets.SocketException ? I18n.Get("The network connection to the service could not be established.", "bf8bfe08c29b") :
            error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static ComboBox Presets<T>(T[] entries) => new()
    {
        Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = "Name", DataSource = entries
    };

    private static NumericUpDown Number(int min, int max, int value) => new()
    {
        Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 100
    };

    private static TextBox Secret(bool saved)
    {
        var field = MainWindow.Editor("");
        field.UseSystemPasswordChar = true;
        if (saved) field.PlaceholderText = I18n.Get("Saved · Leave empty to maintain", "75ed90f67f3b");
        return field;
    }

    private static string DisplayName(string host) =>
        NewsPresets.FirstOrDefault(preset => preset.Host.Equals(host, StringComparison.OrdinalIgnoreCase))?.Name ?? host;
}
