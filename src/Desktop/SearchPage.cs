using System.Collections.Concurrent;
using MultiTunnelDL.Core;

internal sealed class SearchPage : UserControl
{
    private readonly Engine engine;
    private readonly TextBox query = MainWindow.Editor("");
    private SearchHit[] displayed = [];
    private readonly ListView hits = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
        ShowItemToolTips = true, BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
    };
    private readonly LinkLabel nzbConnection = new()
    {
        AutoSize = true, Visible = false, MaximumSize = new Size(900, 0),
        LinkColor = DesktopAppearance.Current.Text, ActiveLinkColor = DesktopAppearance.Current.Muted,
        BackColor = DesktopAppearance.Current.Surface, Padding = new Padding(6, 4, 6, 4),
        AccessibleName = I18n.Get("Open NZB link diagnosis", "85ab6a8e3211")
    };
    private readonly Label status = MainWindow.MakeLabel(I18n.Get("Select sources or search all active sources at the same time.", "0bc9eb236116"), DesktopAppearance.Current.Muted);
    private readonly Button searchButton = MainWindow.Button(I18n.Get("Search", "dd097e77dd73"), primary: true);
    private readonly Button sourcesButton = MainWindow.Button(I18n.Get("Sources · All", "da5da97ae4d3"));
    private readonly Button searchSources = MainWindow.Button(I18n.Get("Source status …", "56a1011fa308"));
    private readonly Button retrySources = MainWindow.Button(I18n.Get("Re-seeking open sources", "17001723e19a"));
    private readonly Button advanced = MainWindow.Button(I18n.Get("Media filters …", "e142617292c3"));
    private readonly Button resetPlugin = MainWindow.Button(I18n.Get("Resolve plugin selection", "9076a919c1f6"));
    private readonly Button presets = MainWindow.Button(I18n.Get("Search templates …", "8de245829b2e"));
    private readonly NumericUpDown minimumSeeders = new() { Minimum = 0, Maximum = int.MaxValue, Width = 75,
        AccessibleName = I18n.Get("Minimum Seeder for BitTorrent", "3558108c2cee"), ThousandsSeparator = true };
    private readonly ComboBox resultOrder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 151,
        AccessibleName = I18n.Get("Hit sorting", "0c6c999d7b4c") };
    private readonly Dictionary<string, SearchSourceUpdate> sourceUpdates = new(StringComparer.OrdinalIgnoreCase);
    private bool sendingNzb;
    private string? lastTerm;
    private TorrentPluginSelection? lastPlugin;
    private SearchMediaFilter mediaFilter = new();
    private readonly HashSet<string> excludedSources = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string>? reviewedSources;
    private (MediaLookupInput Input, MediaLookupPreview Preview, string Term)? reviewedLookup;
    private IReadOnlyDictionary<string, MediaLookupSourceQuery>? lastSourceQueries;
    private readonly ComboBox contentCategory = new() { DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 198, AccessibleName = I18n.Get("Content category of search results", "2f1685b0101b") };
    private readonly ComboBox mediaType = new() { DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 151, AccessibleName = I18n.Get("File type of search results", "55555691dc9f") };
    private static readonly ContentFileType[] FileTypes = ContentFileTypes.Options();
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken lifetimeToken;
    private readonly ContextMenuStrip resultMenu = new();
    private CancellationTokenSource? activeSearch;
    private System.Windows.Forms.Timer? searchRefresh;
    private TorrentPluginSelection? torrentPlugin;
    private string? presetKind;
    private string? presetNetwork;
    private int presetLimit = 1000;
    private int lastLimit = 1000;

    private sealed class PendingSourceUpdates : IProgress<SearchSourceUpdate>
    {
        internal readonly ConcurrentQueue<SearchSourceUpdate> Queue = new();

        public void Report(SearchSourceUpdate update) => Queue.Enqueue(update);
    }
    internal event Action<string>? SearchStarted;
    internal event Action<MediaLookupInput, MediaLookupPreview, TorrentPluginSelection?>? MediaLookupPrepared;

    public SearchPage(Engine engine)
    {
        this.engine = engine;
        lifetimeToken = lifetime.Token;
        Dock = DockStyle.Fill;
        BackColor = DesktopAppearance.Current.Canvas;
        ForeColor = DesktopAppearance.Current.Text;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(15), ColumnCount = 1, RowCount = 7 };
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Absolute, 24));
        root.RowStyles.Add(new(SizeType.AutoSize));
        AutoScroll=true;
        root.MinimumSize=new Size(0,LogicalToDeviceUnits(490));
        root.Dock=DockStyle.Top;
        void FitResults()=>root.Height=Math.Max(root.MinimumSize.Height,ClientSize.Height);
        ClientSizeChanged+=(_,_)=>FitResults();
        Controls.Add(root);
        FitResults();

        var searchRow = new TableLayoutPanel { AutoSize=true, Dock = DockStyle.Top, ColumnCount = 3, Margin = new(0) };
        searchRow.ColumnStyles.Add(new(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new(SizeType.AutoSize));
        searchRow.ColumnStyles.Add(new(SizeType.AutoSize));
        query.PlaceholderText = I18n.Get("Title, keyword or IMDb-ID", "25240ee5f00a");
        query.AccessibleName = I18n.Get("Search term", "aaf6d58fe799");
        query.Margin = new(0, 9, 10, 6);
        var sources = MainWindow.Button(I18n.Get("Search providers …", "1d43e88f7240"));
        sources.Click += (_, _) =>
        {
            if(MainWindow.OpenSection(this,I18n.Get("Search providers", "26ac2e8ec10a")))return;
            using var dialog = new TorrentSearchProvidersWindow(engine);
            dialog.ShowDialog(this);
            UpdateSourcesButton();
        };
        sourcesButton.Click += (_, _) => EditSources();
        searchRow.Controls.Add(query, 0, 0);
        searchRow.Controls.Add(sourcesButton, 1, 0);
        searchRow.Controls.Add(searchButton, 2, 0);
        presets.Click += (_, _) => ShowSearchPresets();
        var interpret = MainWindow.Button(I18n.Get("Evaluate the search text …", "91f9ccffa977"));
        interpret.Click += (_, _) =>
        {
            try { PreviewSearchText(); }
            catch (FormatException error) { Error(error); }
        };
        root.Controls.Add(searchRow, 0, 0);
        searchButton.Click += async (_, _) =>
        {
            if (activeSearch is { } active) active.Cancel();
            else await Search();
        };
        query.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None) return;
            e.SuppressKeyPress = true;
            await Search();
        };

        mediaType.Items.AddRange([I18n.Get("All file types", "1d962938b4b6"), .. FileTypes.Select(type => type.Label)]);
        mediaType.SelectedIndex = 0;
        mediaType.SelectedIndexChanged += (_, _) => FillResults();
        contentCategory.Items.Add(ContentCategories.All);
        contentCategory.Items.AddRange(ContentCategories.BuiltIn.ToArray());
        contentCategory.SelectedIndex = 0;
        contentCategory.SelectedIndexChanged += (_, _) => FillResults();
        var filters = MainWindow.Toolbar();
        searchSources.Enabled = false;
        searchSources.MinimumSize = new(0, 26);
        searchSources.Padding = new(7, 0, 7, 0);
        searchSources.Click += async (_, _) =>
        {
            using var dialog = new SearchSourceWindow(() => sourceUpdates.Values.ToArray(), () => activeSearch is null, MatchesResultFilters);
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.RetrySource is { } id)
                await Search(retry: true, onlySource: id);
        };
        advanced.MinimumSize = new(0, 26);
        advanced.Padding = new(7, 0, 7, 0);
        advanced.Click += (_, _) =>
        {
            using var dialog = new MediaFilterWindow(mediaFilter, SourceHits().SelectMany(Engine.IndividualSearchSources).Select(hit => hit.MediaDetails()));
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            mediaFilter = dialog.Filter;
            UpdateMediaFilterButton();
            FillResults();
        };
        filters.Controls.AddRange([contentCategory, mediaType, advanced, interpret, sources, presets]);
        root.Controls.Add(filters, 0, 1);
        resultOrder.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"), I18n.Get("Seeder descending", "806cb19f5269"), I18n.Get("Title A–Z", "c380f6fbc569"), I18n.Get("Decreasing size", "34eaa9e294bc"), I18n.Get("Provider A–Z", "ab7c121d0426"), I18n.Get("Hit quality", "7946344d4f14")]);
        resultOrder.SelectedIndex = 0;
        minimumSeeders.ValueChanged += (_, _) => FillResults();
        resultOrder.SelectedIndexChanged += (_, _) => FillResults();
        var ordering = MainWindow.Toolbar();
        var seedLabel = MainWindow.MakeLabel(I18n.Get("Minimum seeds", "846490928b73"), ForeColor);
        var sortLabel = MainWindow.MakeLabel(I18n.Get("Sorting", "59ff9eb120be"), ForeColor);
        seedLabel.Margin = sortLabel.Margin = new(0, 6, 6, 0);
        retrySources.Enabled = false;
        retrySources.MinimumSize = new(0, 26);
        retrySources.Padding = new(7, 0, 7, 0);
        retrySources.Click += async (_, _) => await Search(retry: true);
        ordering.Controls.AddRange([seedLabel, minimumSeeders, sortLabel, resultOrder, searchSources, retrySources]);
        root.Controls.Add(ordering, 0, 2);

        hits.RetrieveVirtualItem += (_, e) => e.Item = (uint)e.ItemIndex < (uint)displayed.Length
            ? RenderResult(displayed[e.ItemIndex]) : new ListViewItem("");
        hits.VirtualMode = true;
        hits.Columns.Add(I18n.Get("Results", "35e122b84ca2"), 270);
        hits.Columns.Add(I18n.Get("Service", "ecc4f77cf213"), 125);
        hits.Columns.Add(I18n.Get("Network/Type", "d334bd291760"), 92);
        hits.Columns.Add(I18n.Get("Category", "52f2a87a419c"), 134);
        hits.Columns.Add(I18n.Get("Media information", "bfaad15f147e"), 195);
        hits.Columns.Add(I18n.Get("Size", "aedc3f80989a"), 85);
        hits.Columns.Add("Seeder", 80);
        hits.Columns.Add("Leecher", 88);
        hits.Columns.Add(I18n.Get("Quality", "eb718207ad94"), 75);
        hits.DoubleClick += async (_, _) => await AddHit();
        hits.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None) return;
            e.SuppressKeyPress = true;
            await AddHit();
        };
        root.Controls.Add(hits, 0, 3);

        var actions = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("Add results", "fd4459948060"), primary: true);
        add.Click += async (_, _) => await AddHit();
        var nzb = MainWindow.Button(I18n.Get("Send NZB to client …", "4ac4d47f7ffe"));
        nzb.Click += async (_, _) => await SendNzb(fromFile: false);
        var nzbFile = MainWindow.Button(I18n.Get("Send local NZB …", "f8b519b5abde"));
        nzbFile.Click += async (_, _) => await SendNzb(fromFile: true);
        var debrid = MainWindow.Button(I18n.Get("Hoster link about Debrid …", "3a71e9c80fcc"));
        debrid.Click += async (_, _) => await Debrid();
        var plugins = MainWindow.Button(I18n.Get("Installed plugins …", "234326261a32"));
        var catalog = MainWindow.Button(I18n.Get("Search plugins …", "74efe3a3a358"));
        var import = MainWindow.Button(I18n.Get("Importing search template …", "89977bfd22fe"));
        resetPlugin.Enabled = false;
        void SelectPlugin(TorrentPluginSelection? selection)
        {
            if (selection is null) return;
            torrentPlugin = selection;
            string sourceId = selection.Website is null ? "service:" + selection.Service : Engine.SelectedWikiSearchId;
            excludedSources.Remove(sourceId);
            reviewedSources?.Add(sourceId);
            resetPlugin.Enabled = true;
            UpdateSourcesButton();
            status.Text = $"{selection.Label} {I18n.Get("is selected for this search provider.", "0775a4e77e48")}";
        }
        plugins.Click += (_, _) =>
        {
            using var dialog = new TorrentPluginsWindow(engine);
            if (dialog.ShowDialog(this) == DialogResult.OK) SelectPlugin(dialog.Selection);
        };
        catalog.Click += (_, _) =>
        {
            using var dialog = new QbitWikiWindow(engine);
            if (dialog.ShowDialog(this) == DialogResult.OK) SelectPlugin(dialog.Selection);
        };
        resetPlugin.Click += (_, _) =>
        {
            torrentPlugin = null;
            resetPlugin.Enabled = false;
            UpdateSourcesButton();
            status.Text = I18n.Get("The sources are again using their standard selection for plugins.", "9efc0e256e62");
        };
        import.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Search templates|*.btsearch;*.json;*.vuze;*.biglybt|All files|*.*" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                if (picker.FileName.EndsWith(".btsearch", StringComparison.OrdinalIgnoreCase))
                {
                    var source = await ImportBtSearch(picker.FileName);
                    if (source is null) return;
                    if (!lifetimeToken.IsCancellationRequested && !IsDisposed)
                    {
                        UpdateSourcesButton();
                        status.Text = $"{I18n.Get("Search service ‘Looking service’", "6e62e823d9b2")}{source.Name}{I18n.Get("“ Added.”", "16080331a2cc")}";
                    }
                    return;
                }
                var review = await engine.ReviewBiglyBtTemplates(picker.FileName, lifetimeToken);
                if (lifetimeToken.IsCancellationRequested || IsDisposed) return;
                int[] selected = PickBiglyBtTemplates(review);
                if (selected.Length == 0) return;
                var entries = await engine.ImportReviewedBiglyBtTemplates(new(picker.FileName, review.Revision, selected), lifetimeToken);
                if (!lifetimeToken.IsCancellationRequested && !IsDisposed)
                {
                    UpdateSourcesButton();
                    status.Text = $"{entries.Length} {I18n.Get("BiglyBT templates.", "73bb6115483b")}";
                }
            }
            catch (Exception error) when (!IsDisposed) { Error(error); }
        };
        VisibleChanged += (_, _) => { if (Visible) UpdateSourcesButton(); };
        UpdateSourcesButton();
        actions.Controls.AddRange([add, nzb, nzbFile, debrid, plugins, catalog, import, resetPlugin]);
        resultMenu.Items.Add("Trefferdetails …", null, (_, _) => ShowMatchDetails());
        var reviewNzb = resultMenu.Items.Add(I18n.Get("Check and adopt NZB content …", "c67044932567"), null, async (_, _) => await AddHit(inspectNzb: true));
        resultMenu.Opening += (_, _) => reviewNzb.Visible = Selected?.Sources().Any(source => source.Kind == "nzb") == true;
        resultMenu.Items.Add(I18n.Get("Torrent paused to client handed over …", "b516ad5af855"), null, async (_, _) => await SendTorrent());
        resultMenu.Items.Add(I18n.Get("NZB client history …", "811ab1d73d73"), null, (_, _) =>
        {
            using var dialog = new ExternalNzbJobsWindow(engine);
            dialog.ShowDialog(this);
        });
        hits.ContextMenuStrip = resultMenu;
        MainWindow.FitActions(root,filters,ordering,actions);
        root.Controls.Add(actions, 0, 4);
        status.AutoEllipsis = true;
        status.Dock = DockStyle.Fill;
        root.Controls.Add(status, 0, 5);
        root.Controls.Add(nzbConnection, 0, 6);
        root.SizeChanged += (_, _) => nzbConnection.MaximumSize = new Size(Math.Max(280, root.ClientSize.Width - 50), 0);
        nzbConnection.LinkClicked += (_, _) =>
        {
            if (nzbConnection.Tag is not string request) return;
            try
            {
                using var window = new ExternalNzbJobsWindow(engine, engine.ExternalNzbReceipt(request).Job.TrackingId);
                window.ShowDialog(this);
            }
            catch (Exception e) { Error(e); }
        };
    }

    internal void FocusQuery() => query.Focus();

    internal void SetUpMediaLookup(MediaLookupInput input, MediaLookupPreview preview, TorrentPluginSelection? plugin)
    {
        torrentPlugin = plugin;
        resetPlugin.Enabled = torrentPlugin is not null;
        query.Text = Engine.MediaLookupTitleQuery(preview);
        reviewedLookup = (input, preview, query.Text);
        reviewedSources = preview.Queries.SelectMany(item => item.Sources).Select(source => source.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        UpdateSourcesButton();
        status.Text = I18n.Get("Media follow-up search prepared. Each selected source gets the appropriate search term.", "28d1a311647c");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !lifetimeToken.IsCancellationRequested)
        {
            lifetime.Cancel();
            lifetime.Dispose();
            searchRefresh?.Dispose();
            searchRefresh = null;
            hits.ContextMenuStrip = null;
            resultMenu.Dispose();
        }
        base.Dispose(disposing);
    }

    private SearchHit? Selected => hits.SelectedIndices.Count > 0 &&
        (uint)hits.SelectedIndices[0] < (uint)displayed.Length ? displayed[hits.SelectedIndices[0]] : null;

    private bool SourceSelected(SearchSourceOption source) => !excludedSources.Contains(source.Id) &&
        (reviewedSources?.Contains(source.Id) ?? true) &&
        (presetNetwork is null || source.Network.Equals(presetNetwork, StringComparison.OrdinalIgnoreCase));

    private void ShowSearchPresets()
    {
        var menu = new OneShotMenu();
        menu.Items.Add(I18n.Get("Save current selections …", "dc8e47168446"), null, (_, _) => SaveSearchPreset(null));
        var stored = engine.SearchPresets();
        if (stored.Length > 0) menu.Items.Add(new ToolStripSeparator());
        foreach (var preset in stored)
        {
            var item = new ToolStripMenuItem(preset.Name);
            item.DropDownItems.Add(I18n.Get("Loading in riders", "39ffff40ee58"), null, (_, _) => ApplySearchPreset(preset));
            item.DropDownItems.Add(I18n.Get("Update with current selection …", "79764d2afbb5"), null, (_, _) => SaveSearchPreset(preset));
            item.DropDownItems.Add(I18n.Get("Remove …", "ffcb437988b3"), null, (_, _) => RemoveSearchPreset(preset));
            menu.Items.Add(item);
        }
        menu.Show(presets, new Point(0, presets.Height));
    }

    private void SaveSearchPreset(SearchPreset? previous)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("Save search template", "03c38d525d70"), new Size(480, 120));
        var grid = ServicesWindow.Grid(dialog, 2);
        var name = MainWindow.Editor(previous?.Name ?? "");
        name.MaxLength = 80;
        ServicesWindow.Row(grid, "Name", name, 0);
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(dialog, grid, save, 1);
        save.DialogResult = DialogResult.OK;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var persistent = engine.SearchSources();
            var selected = persistent.Where(SourceSelected).Select(source => source.Id).ToArray();
            var availableInScope = persistent.Count(source => presetNetwork is null || source.Network.Equals(presetNetwork, StringComparison.OrdinalIgnoreCase));
            bool all = reviewedSources is null && selected.Length == availableInScope;
            var request = new SearchQuery(query.Text, all ? null : selected,
                contentCategory.SelectedIndex > 0 ? contentCategory.SelectedItem as string : null, presetKind,
                mediaFilter, (int)minimumSeeders.Value, CurrentOrder.ToString().ToLowerInvariant(), presetLimit)
            { Network = presetNetwork, FileType = mediaType.SelectedIndex > 0 ? FileTypes[mediaType.SelectedIndex - 1].Code : null };
            var saved = engine.SaveSearchPreset(new(name.Text, request, previous?.Id, previous?.Revision));
            status.Text = $"{I18n.Get("Search template ‘Search template’", "309635935505")}{saved.Name}{I18n.Get("“stored”.", "d623a3c5be39")}";
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException) { Error(error); }
    }

    private void RemoveSearchPreset(SearchPreset preset)
    {
        if (MessageBox.Show(this, $"{I18n.Get("Search template ‘Search template’", "309635935505")}{preset.Name}{I18n.Get("‘Remove?’", "33d13a5c66d8")}", "Search templates", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            engine.RemoveSearchPreset(preset.Id, preset.Revision);
            status.Text = $"{I18n.Get("Search template ‘Search template’", "309635935505")}{preset.Name}{I18n.Get("‘Removed.", "d3e3c704f0cd")}";
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException) { Error(error); }
    }

    private void ApplySearchPreset(SearchPreset preset)
    {
        var request = preset.Query;
        torrentPlugin = null;
        resetPlugin.Enabled = false;
        reviewedLookup = null;
        lastTerm = null;
        lastPlugin = null;
        lastSourceQueries = null;
        sourceUpdates.Clear();
        searchSources.Enabled = retrySources.Enabled = false;
        excludedSources.Clear();
        reviewedSources = request.Sources?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        presetKind = request.Kind;
        presetNetwork = request.Network;
        presetLimit = request.Limit;
        query.Text = request.Query;
        if (request.Category is { } category && !contentCategory.Items.Contains(category)) contentCategory.Items.Add(category);
        contentCategory.SelectedItem = request.Category ?? ContentCategories.All;
        mediaType.SelectedIndex = Array.FindIndex(FileTypes, type => type.Code == request.FileType) + 1;
        minimumSeeders.Value = request.MinimumSeeders;
        resultOrder.SelectedIndex = Enum.TryParse<SearchHitOrder>(request.Order, true, out var order) ? (int)order : 0;
        mediaFilter = request.Media ?? new();
        UpdateMediaFilterButton();
        UpdateSourcesButton();
        FillResults();
        status.Text = $"{I18n.Get("Search template ‘Search template’", "309635935505")}{preset.Name}{I18n.Get("“Loaded”.", "0ad8f75da9b8")}";
    }

    private void UpdateSourcesButton()
    {
        var available = engine.SearchSources(torrentPlugin);
        int count = available.Count(SourceSelected);
        sourcesButton.Text = count > 0 && count == available.Length ? $"{I18n.Get("Sources · All (", "9c70aecbc9e9")}{count})" : $"{I18n.Get("Sources ·", "a5a93887cef7")} {count}";
        sourcesButton.AccessibleName = $"{count} von {available.Length} {I18n.Get("Search sources selected", "96aca451840e")}";
    }

    private void EditSources()
    {
        var publicSites = engine.PublicNzbIndexers().ToDictionary(s => "service:" + s.Name, StringComparer.OrdinalIgnoreCase);
        var available = engine.SearchSources(torrentPlugin).Concat(publicSites.Where(p => !p.Value.Enabled)
            .Select(p => new SearchSourceOption(p.Key, p.Value.Name, "Usenet")))
            .OrderBy(s => s.Network).ThenBy(s => s.Name).ToArray();
        using var dialog = new SourcePickerWindow(available,publicSites,SourceSelected);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var persisted=dialog.Changes;
        try { if (persisted.Count != 0) engine.SetPublicNzbIndexers(persisted); }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { Error(e); return; }
        presetNetwork = null;

        foreach(var source in available)
        {
            if(dialog.Includes(source.Id))
            {
                excludedSources.Remove(source.Id);
                reviewedSources?.Add(source.Id);
            }
            else if(publicSites.TryGetValue(source.Id,out var site) &&
                !persisted.GetValueOrDefault(site.Id,site.Enabled))excludedSources.Remove(source.Id);
            else excludedSources.Add(source.Id);
        }
        UpdateSourcesButton();
    }

    private int[] PickBiglyBtTemplates(BiglyBtTemplateReview review)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("BiglyBT · Select search templates", "c6b32fc80a7e"), new Size(875, 407));
        var theme = DesktopAppearance.Current;
        var list = new ListView
        {
            Dock = DockStyle.Fill, CheckBoxes = true, FullRowSelect = true, View = View.Details,
            BackColor = theme.Surface, ForeColor = theme.Text, AccessibleName = I18n.Get("Available search templates from BiglyBT export", "c2b8236e9520")
        };
        list.Columns.Add(I18n.Get("Submission", "697cf59a6265"), 215);
        list.Columns.Add("Suchserver", 245);
        list.Columns.Add(I18n.Get("Type", "1b024183cb33"), 70);
        list.Columns.Add("Import", 118);
        list.Columns.Add("Cookie", 185);
        foreach (var row in review.Entries)
            list.Items.Add(new ListViewItem([row.Name, row.Origin, row.Kind == "json" ? "JSON" : "RegEx",
                row.Availability switch { "new" => I18n.Get("New", "d9b1e13f3b97"), "replace" => I18n.Get("Refresh", "96bf0098166f"), _ => I18n.Get("Name of the vessel", "1c5369e29f67") },
                row.CookieRetained ? I18n.Get("Staying stored", "976173a32ee2") : row.CookieRequired ? I18n.Get("Must be deposited", "11ee7be9c6f5") : "—"]) { Tag = row });
        var accept = MainWindow.Button(I18n.Get("Take over marked", "cd2119156f21"), true);
        accept.Enabled = false;
        accept.DialogResult = DialogResult.OK;
        list.ItemCheck += (_, args) =>
        {
            if (list.Items[args.Index].Tag is BiglyBtTemplateRow { Availability: "name-conflict" }) args.NewValue = CheckState.Unchecked;
            accept.Enabled = list.CheckedItems.Count - (args.CurrentValue == CheckState.Checked ? 1 : 0) +
                (args.NewValue == CheckState.Checked ? 1 : 0) > 0;
        };
        var close = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        close.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = close;
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([accept, close]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(MainWindow.MakeLabel($"{review.FileName} {I18n.Get("· RegEx verification when taking over", "0e6ceb1b7f7c")} {(review.RegexMode == "java" ? "Java" : ".NET")}", theme.Muted), 0, 0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        dialog.Controls.Add(layout);
        return dialog.ShowDialog(this) == DialogResult.OK ? list.CheckedItems.Cast<ListViewItem>()
            .Select(item => ((BiglyBtTemplateRow)item.Tag!).Index).ToArray() : [];
    }

    private async Task<BtSearchTemplateStatus?> ImportBtSearch(string path)
    {
        var preview = await Engine.PreviewBtSearch(path, null, lifetimeToken);
        if (lifetimeToken.IsCancellationRequested || IsDisposed) return null;
        var existing = engine.BtSearchTemplates().FirstOrDefault(item => item.Name.Equals(preview.Name, StringComparison.OrdinalIgnoreCase));
        using var dialog = ServicesWindow.Dialog(I18n.Get("BTSearch search template", "0070103df16a"), new Size(700, 242));
        var layout = ServicesWindow.Grid(dialog, 5);
        ServicesWindow.Row(layout, I18n.Get("Search providers", "26ac2e8ec10a"), MainWindow.MakeLabel(preview.Name, ForeColor), 0);
        ServicesWindow.Row(layout, I18n.Get("HTTPS target", "2c598d3875b5"), MainWindow.MakeLabel(preview.Origin, ForeColor), 1);
        var digest = MainWindow.Editor(preview.Sha256);
        digest.ReadOnly = true;
        digest.Dock = DockStyle.Fill;
        ServicesWindow.Row(layout, "SHA-256", digest, 2);
        var routes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
            DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = I18n.Get("VPN route for the search template", "6c8745da07e3") };
        const string automaticRoute = "btsearch-automatic";
        var options = engine.BtSearchRoutes();
        if (existing?.Binding is { } binding)
            options = options.Where(route => route.Id == binding.RouteId).ToArray();
        else
            options = [.. options, new(automaticRoute, I18n.Get("Selecting App Route in Search", "68a7b74bf6a2"))];
        routes.Items.AddRange(options);
        if (options.Length > 0) routes.SelectedIndex = 0;
        ServicesWindow.Row(layout, "Route", routes, 3);
        var confirm = MainWindow.Button(existing?.Binding is null ? I18n.Get("Import", "b0b045d64b41") : I18n.Get("Refresh", "96bf0098166f"), primary: true);
        confirm.Enabled = options.Length > 0;
        ServicesWindow.Actions(dialog, layout, confirm, 4);
        confirm.Click += (_, _) => dialog.DialogResult = DialogResult.OK;
        if (dialog.ShowDialog(this) != DialogResult.OK || routes.SelectedItem is not RouteServiceChoice selected) return null;

        if (selected.Id != automaticRoute)
            return await engine.InstallReviewedBtSearch(new(path, selected.Id, preview.Sha256, existing?.Binding?.Sha256), lifetimeToken);
        var source = await engine.ImportBtSearch(path, lifetimeToken, preview.Sha256);
        return new(source.Name, source.Url, null);
    }

    private void UpdateMediaFilterButton() =>
        advanced.Text = mediaFilter.Count > 0 ? $"Medienfilter ({mediaFilter.Count}) …" : I18n.Get("Media filters …", "e142617292c3");

    private void PreviewSearchText()
    {
        if (activeSearch is not null) return;
        var preview = SearchText.Preview(query.Text);
        var request = preview.Request;
        var available = engine.SearchSources(torrentPlugin);
        if (request.Network is { } network && !available.Any(source => source.Network == network && SourceSelected(source)))
            throw new FormatException($"{I18n.Get("No selected search source for", "c9e685b2eec9")} {network} {I18n.Get("Available.", "a7a9ced1931f")}");
        var lines = preview.Filters.Select(filter => $"{TextFilterLabel(filter.Field)} · {filter.Value}").ToArray();
        var details = $"Search term · {request.Query}" + Environment.NewLine + Environment.NewLine +
            (lines.Length == 0 ? I18n.Get("No additional filters were detected in the text.", "ecc08b132beb") : string.Join(Environment.NewLine, lines));
        if (MessageBox.Show(this, details, "Take over a recognized search?", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        query.Text = request.Query;
        if (request.Category is { } category && contentCategory.Items.Contains(category)) contentCategory.SelectedItem = category;
        if (preview.Filters.Any(filter => filter.Field == "minimumSeeders")) minimumSeeders.Value = request.MinimumSeeders;
        if (request.Media is { } media)
        {
            mediaFilter = mediaFilter with
            {
                Language = media.Language ?? mediaFilter.Language,
                Height = media.Height ?? mediaFilter.Height,
                Season = media.Season ?? mediaFilter.Season,
                Episode = media.Episode ?? mediaFilter.Episode,
                Year = media.Year ?? mediaFilter.Year,
                Platform = media.Platform ?? mediaFilter.Platform,
                Extension = media.Extension ?? mediaFilter.Extension,
                MinimumBitrateKbps = media.MinimumBitrateKbps ?? mediaFilter.MinimumBitrateKbps
            };
        }
        if (request.Network is not null)
            foreach (var source in available.Where(source => source.Network != request.Network)) excludedSources.Add(source.Id);
        UpdateSourcesButton();
        UpdateMediaFilterButton();
        FillResults();

        static string TextFilterLabel(string field) => field switch
        {
            "network" => "Suchnetz", "language" => "Language", "height" => I18n.Get("Dissolution", "fbe3690d7b90"),
            "season" => I18n.Get("Stage", "dba54607da58"), "episode" => I18n.Get("Episode", "a742ba3865c8"), "year" => I18n.Get("Year", "ed1ad93b8967"), "category" => I18n.Get("Category", "52f2a87a419c"),
            "platform" => I18n.Get("Platform", "cdf648878bc0"), "extension" => I18n.Get("File content", "078167d6c796"), "minimumSeeders" => "Mindestseeder",
            "minimumBitrateKbps" => "Mindestbitrate in kb/s", _ => field
        };
    }

    private async Task Search(bool retry = false, string? onlySource = null)
    {
        if (activeSearch is not null || lifetimeToken.IsCancellationRequested) return;
        var term = retry ? lastTerm : query.Text.Trim();
        if (string.IsNullOrEmpty(term)) return;
        var selection = retry ? lastPlugin : torrentPlugin;
        var sourceQueries = retry ? lastSourceQueries : null;
        string[] ids;
        if (retry)
        {
            ids = sourceUpdates.Values.Where(update => update.Status.CanRetry &&
                (onlySource is null || onlySource.Equals(update.Status.Id, StringComparison.OrdinalIgnoreCase)))
                .Select(update => update.Status.Id).ToArray();
            if (ids.Length == 0) return;
            foreach (var id in ids) sourceUpdates[id] = sourceUpdates[id].ForRetry();
        }
        else
        {
            var sources = SelectedSources();
            UpdateSourcesButton();
            if (sources.Length == 0)
            {
                EditSources();
                sources = SelectedSources();
                if (sources.Length == 0) return;
            }
            if (reviewedLookup is { } reviewed && reviewed.Term == term)
            {
                try
                {
                    var original = Engine.MediaLookupSourceQueries(reviewed.Preview);
                    var preview = engine.PreviewMediaLookup(
                        reviewed.Input with { Sources = sources.Select(source => source.Id).ToArray() }, selection);
                    sourceQueries = Engine.MediaLookupSourceQueries(preview);
                    if (sourceQueries.Any(pair => original.TryGetValue(pair.Key, out var prior) && prior != pair.Value))
                        throw new MediaLookupChangedException();
                    sources = sources.Where(source => sourceQueries.ContainsKey(source.Id)).ToArray();
                    if (sources.Length == 0)
                    {
                        status.Text = I18n.Get("Select a suitable search source for the media follow-up search.", "ddcd27919a0c");
                        return;
                    }
                }
                catch (Exception error) when (error is IOException or FormatException)
                { Error(error); return; }
            }
            sourceUpdates.Clear();
            foreach (var source in sources)
                sourceUpdates[source.Id] = new(new(source.Id, source.Name, SearchSourcePhase.Waiting, 0));
            ids = sources.Select(source => source.Id).ToArray();
            lastTerm = term;
            lastLimit = presetLimit;
            lastPlugin = selection;
            lastSourceQueries = sourceQueries;
        }
        _ = Handle;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        activeSearch = work;
        sourcesButton.Enabled = presets.Enabled = false;
        searchButton.Text = I18n.Get("Stop searches", "2a37be9520d8");
        retrySources.Enabled = false;
        searchSources.Enabled = true;
        var updates = new PendingSourceUpdates();
        searchRefresh = new System.Windows.Forms.Timer { Interval = 150 };
        searchRefresh.Tick += (_, _) => PublishPartial();
        searchRefresh.Start();
        FillResults();

        Exception? failure = null;
        try
        {
            if (!retry) SearchStarted?.Invoke(term);
            await engine.SearchSelectedSources(term, ids, work.Token, selection, updates, sourceQueries, lastLimit)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception error) { failure = error; }

        if (lifetimeToken.IsCancellationRequested) return;
        try { await InvokeAsync(Finish, lifetimeToken).ConfigureAwait(false); }
        catch (Exception error) when (lifetimeToken.IsCancellationRequested &&
            (error is OperationCanceledException or InvalidOperationException)) { }

        SearchSourceOption[] SelectedSources() => engine.SearchSources(selection)
            .Where(SourceSelected).ToArray();

        bool DrainUpdates()
        {
            bool hitsChanged = false;
            while (updates.Queue.TryDequeue(out var update))
            {
                var prior = sourceUpdates.GetValueOrDefault(update.Status.Id);
                var current = update.WithRetainedHits(prior);
                sourceUpdates[update.Status.Id] = current;
                hitsChanged |= !ReferenceEquals(prior?.Hits, current.Hits);
            }
            return hitsChanged;
        }

        void PublishPartial()
        {
            if (lifetimeToken.IsCancellationRequested) return;
            if (DrainUpdates()) FillResults();
            else RefreshSearchStatus();
        }

        void Finish()
        {
            if (lifetimeToken.IsCancellationRequested) return;
            searchRefresh?.Dispose();
            searchRefresh = null;
            activeSearch = null;
            DrainUpdates();
            foreach (var id in ids)
            {
                var update = sourceUpdates[id];
                if (!IsPending(update.Status)) continue;
                sourceUpdates[id] = update with
                {
                    Status = update.Status with
                    {
                        Phase = failure is null ? SearchSourcePhase.Cancelled : SearchSourcePhase.Failed,
                        Duration = update.Status.StartedAt is { } start ? DateTimeOffset.UtcNow - start : null
                    }
                };
            }
            retrySources.Enabled = sourceUpdates.Values.Any(update => update.Status.CanRetry);
            searchButton.Text = I18n.Get("Search", "dd097e77dd73");
            sourcesButton.Enabled = presets.Enabled = true;
            FillResults();
            if (work.IsCancellationRequested || failure is not null) status.Text += (" " + I18n.Get("· Search stopped", "887d400ed5d9"));
            if (failure is not null) Error(failure);
        }
    }

    private SearchHitOrder CurrentOrder => (SearchHitOrder)Math.Max(0, resultOrder.SelectedIndex);

    private static bool IsPending(SearchSourceStatus report) =>
        report.Phase is SearchSourcePhase.Waiting or SearchSourcePhase.Running;

    private IEnumerable<SearchHit> SourceHits() => sourceUpdates.Values.SelectMany(update => update.Hits ?? []);

    private void RefreshSearchStatus()
    {
        int pending = sourceUpdates.Values.Count(update => IsPending(update.Status));
        int errors = sourceUpdates.Values.Count(update => update.Status.Errors is { Length: > 0 });
        int candidates = sourceUpdates.Values.Sum(update => update.Hits?.Length ?? 0);
        status.Text = $"{hits.Items.Count} {I18n.Get("The hits are displayed ·", "db2c4e3f988f")} {candidates} {I18n.Get("Source reporting", "38aee5765b79")}" +
            (activeSearch is not null ? $" · {pending} von {sourceUpdates.Count} Sources open" : "") +
            (errors > 0 ? $" · {errors} Sources with reporting" : "");
    }

    private bool MatchesResultFilters(SearchHit hit)
    {
        string? category = contentCategory.SelectedIndex > 0 ? contentCategory.SelectedItem as string : null;
        if ((!ContentCategories.Matches(hit, category)) ||
            (presetKind is not null && presetKind != hit.Kind) ||
            !SearchHitOrdering.MeetsMinimumSeeders(hit, (int)minimumSeeders.Value))
            return false;
        var media = hit.MediaDetails();
        string? fileType = mediaType.SelectedIndex > 0 ? FileTypes[mediaType.SelectedIndex - 1].Code : null;
        return ContentFileTypes.Matches(media.Extension, fileType) && mediaFilter.Matches(media);
    }

    private void FillResults()
    {
        var previous = Selected;
        var next = Engine.MergeSearchHits(SourceHits(), lastLimit, CurrentOrder, MatchesResultFilters).ToArray();
        int selected = previous is null ? -1 : Array.FindIndex(next, item => ContainsSource(item, previous));
        hits.BeginUpdate();
        try
        {
            hits.SelectedIndices.Clear();
            displayed = next;
            hits.VirtualListSize = next.Length;
            if (selected >= 0) hits.SelectedIndices.Add(selected);
            hits.Invalidate();
        }
        finally { hits.EndUpdate(); }
        RefreshSearchStatus();

        static bool ContainsSource(SearchHit item, SearchHit? previous) => previous is not null &&
            item.Sources().Any(candidate => candidate.Source == previous.Source && candidate.Link == previous.Link &&
                (candidate.Kind != "metadata" || candidate.MediaIdentity == previous.MediaIdentity));

    }

    private static ListViewItem RenderResult(SearchHit item)
    {
        var size = item.Bytes is long bytes && bytes >= 0 ? $"{bytes / 1048576d:0.0} MiB" : "—";
        var networkName = item.Kind switch
        {
            "nzb" => "Usenet", "torrent" => "BitTorrent", "ed2k" => "eD2k", "opennap" => "OpenNap",
            "gnutella" => "Gnutella Classic", "winmx-wpn" => "WinMX WPN", "ares" => "Ares Galaxy",
            "fasttrack" => "FastTrack · KaZaA", _ => item.Kind
        };
        string media = MediaText.Summary(item.MediaDetails());
        string source = item.OtherSources is { Length: > 0 } more ? $"{item.Source} +{more.Length}" : item.Source;
        return new ListViewItem([item.Title.Replace('\n', ' ').Replace('\r', ' '), source, networkName,
            item.Category, media.Length > 0 ? media : "—", size, item.Seeders?.ToString() ?? "—",
            item.Leechers?.ToString() ?? "—", item.Quality?.Score.ToString() ?? "—"])
        {
            Tag = item,
            ToolTipText = media.Length > 0 ? $"{item.Title}{Environment.NewLine}{media}" : item.Title
        };
    }

    private async Task AddHit(bool inspectNzb = false)
    {
        if (Selected is not SearchHit selection) return;
        if (inspectNzb)
        {
            var candidates = selection.Sources().Where(source => source.Kind == "nzb").ToArray();
            if (candidates.Length == 0) return;
            selection = candidates[0] with { OtherSources = candidates.Skip(1).ToArray() };
        }
        if (ChooseSource(selection) is not SearchHit hit) return;
        try
        {
            if (hit.Kind == "metadata")
            {
                PrepareMediaLookup(hit);
                return;
            }
            status.Text = I18n.Get("The hit is taken over …", "b424e7c24f44");
            if (hit.OpenNapPeer is { } peer)
            {
                using var output = new SaveFileDialog { FileName = OpenNapWindow.DownloadFileName(peer.File), OverwritePrompt = false };
                if (output.ShowDialog(this) != DialogResult.OK) { FillResults(); return; }
                if (File.Exists(output.FileName)) throw new IOException("The file already exists. Choose a free name.");
                var reviewed = OpenNapWindow.ConfirmDownload(this, engine, new(peer, output.FileName));
                if (reviewed is null) { FillResults(); return; }
                var received = await engine.DownloadSelectedOpenNap(reviewed, lifetimeToken);
                if (!lifetimeToken.IsCancellationRequested && !IsDisposed) status.Text = received.FullHashVerified ? I18n.Get("OpenNap download checked and saved.", "1b1d884f8645")
                    : I18n.Get("OpenNap download is completely saved.", "8480299561db");
                return;
            }
            if (hit.WinMxPeer is { } wpn)
            {
                using var output = new SaveFileDialog { FileName = OpenNapWindow.DownloadFileName(wpn.Name), OverwritePrompt = false };
                if (output.ShowDialog(this) != DialogResult.OK) { FillResults(); return; }
                var reviewed = WinMxWpnWindow.ConfirmDownload(this, engine, new(wpn, output.FileName));
                if (reviewed is null) { FillResults(); return; }
                var received = await engine.DownloadWinMxWpn(reviewed, lifetimeToken);
                if (!lifetimeToken.IsCancellationRequested && !IsDisposed)
                    status.Text = $"{I18n.Get("WPN file stored ·", "d46f8f42e689")} {received.Bytes:N0} {I18n.Get("Bytes · MXHash is correct.", "eb89e8b2ac88")}";
                return;
            }
            if (hit.Kind == "ares" && !Engine.AresLinkHasTransferSources(hit.Link))
            {
                using var preview = new AresLinksWindow(hit.Sources().Where(source => source.Kind == "ares").Select(source => source.Link), engine);
                if (preview.ShowDialog(this) != DialogResult.OK) { FillResults(); return; }
                var selectedDrafts = new List<DownloadDraft>();
                foreach (var input in preview.SelectedDownloads)
                    selectedDrafts.AddRange(await engine.PrepareSearchHit(hit with { Link = input.Value, OtherSources = null },
                        lifetimeToken, aresAllowDiscovery: input.AresAllowDiscovery));
                if (lifetimeToken.IsCancellationRequested || IsDisposed) return;
                using var links = new DownloadIntakeWindow(engine, selectedDrafts.ToArray());
                status.Text = links.ShowDialog(this) == DialogResult.OK ? I18n.Get("Ares download is stored.", "ea75ca0236a4") : I18n.Get("Selection canceled.", "7350ddf1b5d8");
                return;
            }
            if (hit.Kind == "gnutella")
                hit = hit with { OtherSources = selection.Sources().Where(source => source.Link != hit.Link).ToArray() };
            var drafts = await engine.PrepareSearchHit(hit, lifetimeToken, inspectNzb: inspectNzb);
            if (lifetimeToken.IsCancellationRequested || IsDisposed) return;
            using var chooser = new DownloadIntakeWindow(engine, drafts);
            if(inspectNzb && drafts is [{ NzbReviewExpiresAt:not null }])
            {
                chooser.RenewPreview=async (digest,token)=>{
                    OfflineTestGuard.RequireLive(I18n.Get("Re-engineering of the indexer", "724dc45eb98d"));
                    return (await engine.PrepareSearchHit(hit,token,inspectNzb:true,expectedNzbSha256:digest)).Single();
                };
            }
            status.Text = chooser.ShowDialog(this) == DialogResult.OK ? I18n.Get("Download connection saved.", "e85115d30376") : I18n.Get("Selection canceled.", "7350ddf1b5d8");
        }
        catch (Exception e) { Error(e); }
    }

    private void PrepareMediaLookup(SearchHit hit)
    {
        if (hit.MediaIdentity is not { } identity)
            throw new FormatException(I18n.Get("The hit has no information for a follow-up search.", "b38bba60808d"));
        var selected = engine.SearchSources(torrentPlugin).Where(SourceSelected).Select(source => source.Id).ToArray();
        if (selected.Length == 0)
        {
            status.Text = I18n.Get("Select a search source for the follow-up search.", "3548069dfd55");
            return;
        }
        if (identity.Kind == "series")
        {
            var scoped = ChooseMediaScope(identity);
            if (scoped is null) return;
            identity = scoped;
        }
        var input = new MediaLookupInput(identity, selected);
        var preview = engine.PreviewMediaLookup(input, torrentPlugin);
        if (preview.Queries.Length == 0)
        {
            status.Text = preview.SkippedSources.Any(item => item.Reason == "episode-required")
                ? I18n.Get("Select a sequence or search source for file names.", "a5f022e13eb9") :
                I18n.Get("In the source menu, select a provider for files or a suitable IMDb search.", "b64d9b16eaea");
            return;
        }
        var lines = preview.Queries.Select(option =>
            $"{option.Search.Query} · {string.Join(", ", option.Sources.Select(source => source.Name))}");
        if (MessageBox.Show(this, string.Join(Environment.NewLine, lines), "Prepare a follow-up search in a new rider?",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            MediaLookupPrepared?.Invoke(input, engine.RequireMediaLookup(input, preview.Revision, torrentPlugin), torrentPlugin);
    }

    private MediaIdentity? ChooseMediaScope(MediaIdentity identity)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("Prepare for series searches", "352de434c3ed"), new Size(505, 216));
        var grid = ServicesWindow.Grid(dialog, 5);
        var scope = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Suchumfang" };
        scope.Items.AddRange([I18n.Get("Total series", "55b60176fd70"), I18n.Get("Stage", "dba54607da58"), I18n.Get("Episode", "a742ba3865c8")]);
        scope.SelectedIndex = identity.Episode is not null ? 2 : identity.Season is not null ? 1 : 0;
        var season = new NumericUpDown { Maximum = 999, Width = 95, Value = identity.Season ?? 1, AccessibleName = I18n.Get("Stage", "dba54607da58") };
        var episode = new NumericUpDown { Maximum = 9999, Width = 95, Value = identity.Episode ?? 1, AccessibleName = I18n.Get("Episode", "a742ba3865c8") };
        ServicesWindow.Row(grid, I18n.Get("Series", "ab7743a4ad9a"), MainWindow.MakeLabel(identity.Title, ForeColor), 0);
        ServicesWindow.Row(grid, "Suchumfang", scope, 1);
        ServicesWindow.Row(grid, I18n.Get("Stage", "dba54607da58"), season, 2);
        ServicesWindow.Row(grid, I18n.Get("Episode", "a742ba3865c8"), episode, 3);
        var accept = MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b"), true);
        ServicesWindow.Actions(dialog, grid, accept, 4);
        accept.DialogResult = DialogResult.OK;
        scope.SelectedIndexChanged += (_, _) => UpdateScope();
        UpdateScope();
        return dialog.ShowDialog(this) == DialogResult.OK ? identity with
        {
            Imdb = identity.Imdb?.Split(':')[0],
            Season = season.Enabled ? (int)season.Value : null,
            Episode = episode.Enabled ? (int)episode.Value : null
        } : null;

        void UpdateScope()
        {
            season.Enabled = scope.SelectedIndex >= 1;
            episode.Enabled = scope.SelectedIndex == 2;
        }
    }

    private async Task SendNzb(bool fromFile)
    {
        if (sendingNzb) return;
        var hit = Selected;
        if (!fromFile)
        {
            if (hit?.Kind != "nzb") { status.Text = I18n.Get("Select an NZB hit.", "b948cc380502"); return; }
            hit = ChooseSource(hit);
            if (hit is null) return;
        }
        var choices = Engine.InstalledNzbBridges().Concat(engine.ListServices().Where(s => s.Kind is "sabnzbd" or "nzbget"))
            .Concat(engine.Accounts().Where(account => account.Category == "Usenet")
                .Select(account => new ServiceView(account.Name, "usenet", "", false))).DistinctBy(service => service.Name).ToArray();
        var defaultClient = engine.PreferredExternalNzbClient();
        var name = Choose(I18n.Get("Select NZB client", "74b3dd47c093"),
            I18n.Get("The VPN bridge uses your news server VPN and stops when it fails.", "5873ec85c8d8"),
            choices.OrderByDescending(service => service.Name == defaultClient).ToArray());
        if (name is null) return;
        sendingNzb = true;
        try
        {
            string requestId = Guid.NewGuid().ToString("N");
            ExternalNzbRequest request;
            if (fromFile)
            {
                using var file = new OpenFileDialog { Filter = "NZB files|*.nzb;*.nzb.gz", CheckFileExists = true };
                if (file.ShowDialog(this) != DialogResult.OK) return;
                request = new(name, requestId, Path: file.FileName);
            }
            else request = new(name, requestId, Link: hit!.Link, Source: hit.Source);
            status.Text = $"{Engine.NzbClientLabel(name)} {I18n.Get("· Order is running. Details in NZB client history.", "bf4b3bbe161f")}";
            void ShowDiagnosis(NzbConnectionDiagnosis? d)
            {
                if (d == null || lifetimeToken.IsCancellationRequested || IsDisposed) return;
                nzbConnection.Text = $"{I18n.Get("Open connection diagnosis ·", "41385d5e041f")} {d.Summary}" +
                    (d.Hint.Length > 0 ? Environment.NewLine + d.Hint : "");
                nzbConnection.Visible = true;
            }
            nzbConnection.Visible = false;
            nzbConnection.Tag = requestId;
            using var clock = new System.Windows.Forms.Timer { Interval = 350 };
            clock.Tick += (_, _) => ShowDiagnosis(engine.ActiveNzbConnection(requestId));
            clock.Start();
            var receipt = await engine.SubmitExternalNzb(request, lifetimeToken);
            clock.Stop();
            ShowDiagnosis(receipt.Job.Bridge?.Diagnosis);
            if (lifetimeToken.IsCancellationRequested || IsDisposed) return;
            status.Text = receipt.Job.Bridge is { } bridge ? receipt.Job.Phase switch
            {
                "finished" => $"Ready over {bridge.RouteName} · {bridge.Articles} Article · {receipt.Job.Destination}",
                "stopped" => I18n.Get("VPN bridge stopped. No switching to direct connection.", "dde6b0c26add"),
                "failed" => I18n.Get("The external download failed. Details in the NZB client history.", "4a5877326bea"),
                _ => $"VPN Bridge · {bridge.RouteName} · {receipt.Job.Phase}"
            } : receipt.State switch
            {
                "unconfirmed" => $"Reply from {receipt.Job.Client} is pending. Cross-check handover in NCB client history.",
                "rejected" => $"{receipt.Job.Client} NCB rejected the request. Details in the NCB client history.",
                _ => $"NCB order {receipt.Job.ExternalId ?? receipt.Job.TrackingId} an {receipt.Job.Client} handed over."
            };
        }
        catch (Exception e) { Error(e); }
        finally { sendingNzb = false; }
    }

    private async Task Debrid()
    {
        var services = engine.ListServices().Where(s => s.Kind is "real-debrid" or "alldebrid").ToArray();
        var name = Choose(I18n.Get("Select Debrid service", "cb6c9037925b"), I18n.Get("The service receives the hoster link and resolves it through your account.", "079f8613ff85"), services, out var link);
        if (name is null || string.IsNullOrWhiteSpace(link)) return;
        try
        {
            await engine.Debrid(name, link, lifetimeToken);
            if (!lifetimeToken.IsCancellationRequested && !IsDisposed) status.Text = I18n.Get("Added direct debrid link to the queue.", "e04ebae5990c");
        }
        catch (Exception e) { Error(e); }
    }

    private async Task SendTorrent()
    {
        if (Selected is not { Kind: "torrent" } selection || ChooseSource(selection) is not SearchHit hit) return;
        var client = Choose(I18n.Get("Selecting a torrent client", "9e06c97c93d0"), I18n.Get("The client takes over the order and uses its own connection.", "6c7c49d2d023"),
            engine.ListServices().Where(service => service.Kind == "qbittorrent" ||
                service.Kind == "deluge" && hit.Link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)).ToArray());
        if (client is null) return;
        try
        {
            var receipt = await engine.TorrentHandoff(client, hit.Link, lifetimeToken, paused: true);
            if (!lifetimeToken.IsCancellationRequested && !IsDisposed)
                status.Text = receipt is TorrentHandoffReceipt { Pending: true }
                    ? $"{client} {I18n.Get("Check the link still. Inclusion in the queue pending.", "9c4e754e0934")}"
                    : $"Torrent an {client} {I18n.Get("Passed. Pulled start requested.", "72af2868b8a4")}";
        }
        catch (Exception e) { Error(e); }
    }

    private void ShowMatchDetails()
    {
        if (Selected is not { } hit) return;
        string identity = hit.MatchHash is { } hash ? $"File identification: {hash}" : I18n.Get("Identity based on the download link.", "8e5843f5ab73");
        string grouping = hit.OtherSources is { Length: > 0 } alternatives
            ? $"{alternatives.Length + 1} Report visible providers {(hit.MatchHash is null ? I18n.Get("Same download link.", "b1bf777f3b6d") : I18n.Get("this file identifier.", "8259f71a26a0"))}"
            : I18n.Get("A source meets the current filters.", "401e0e29e66c");
        string ranking = CurrentOrder switch
        {
            SearchHitOrder.Automatic => I18n.Get("Downloadable hits first, then reported seeders or sources, leechers and titles.", "39c965f3be6e"),
            SearchHitOrder.Seeders => I18n.Get("BitTorrent hits by seed number. If tied, follow Leecher, Title and Provider.", "0a39bca9680c"),
            SearchHitOrder.Quality => I18n.Get("Hits for reported download and file details, followed by source number, title and provider if tied.", "4988e6cc1300"),
            _ => (resultOrder.SelectedItem?.ToString() ?? "") + I18n.Get("When the situation is tied, the title and the provider decide.", "11b48be8e5ed")
        };
        string preferred = $"Pre-selection: {hit.Source}.";
        string observed = hit.GnutellaDiscovery is { } receipt ? string.Join(Environment.NewLine,
            new[] { $"Gnutella-Suchroute {receipt.Route}", receipt.UdpObserved ? I18n.Get("UDP hit confirmed", "2106d1cf3dfe") : null,
                receipt.Ultrapeers.Length > 0 ? $"TCP hit over {string.Join(", ", receipt.Ultrapeers)}" : null }.OfType<string>()) : "";
        string quality = hit.Quality is { } score
            ? string.Join(Environment.NewLine, new[] { $"Hit quality {score.Score}/{SearchQuality.Maximum} · Information about the source" }
                .Concat(score.Factors.Select(factor => $"+{factor.Points}  {factor.Detail}")))
            : "";
        MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, new[] { hit.Title, identity, grouping, preferred, ranking, quality, observed }.Where(line => line.Length > 0)),
            "Trefferdetails", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private SearchHit? ChooseSource(SearchHit hit)
    {
        if (hit.OtherSources is not { Length: > 0 }) return hit;
        bool canCombine = hit.Kind is "ares" or "fasttrack";
        using var dialog = ServicesWindow.Dialog(I18n.Get("Select the source for the hit", "caade32484fe"), new Size(625, 310));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new(SizeType.Absolute, 47));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 45));
        var identity = MainWindow.MakeLabel(hit.MatchHash is { } hash ? $"{I18n.Get("Common file identifier", "e14b004bbed7")} {hash}" :
            I18n.Get("The providers report the same download link.", "42911fb9b330"), ForeColor);
        identity.MaximumSize = new Size(592, 0);
        layout.Controls.Add(identity, 0, 0);
        var choices = Engine.IndividualSearchSources(hit).Select(source => (Source: source,
            Label: $"{source.Source} · {source.Title}" + (source.Seeders is int peers
                ? $" · {peers} {(source.Kind == "torrent" ? "Seeder" : I18n.Get("Sources", "c7860048458f"))}" : ""))).ToArray();
        var list = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, AccessibleName = I18n.Get("Sources of this hit", "b5acab375d5d") };
        if (canCombine) list.Items.Add(I18n.Get("Use all appropriate sources together", "d2af084b2cdc"));
        list.Items.AddRange(choices.Select(choice => choice.Label).ToArray());
        list.SelectedIndex = 0;
        list.DoubleClick += (_, _) => { if (list.SelectedIndex >= 0) dialog.DialogResult = DialogResult.OK; };
        layout.Controls.Add(list, 0, 1);
        var tools = MainWindow.Toolbar();
        var choose = MainWindow.Button(I18n.Get("Taking Source", "6b869efe3912"), true);
        choose.DialogResult = DialogResult.OK;
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        tools.Controls.AddRange([choose, cancel]);
        layout.Controls.Add(tools, 0, 2);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = choose;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return null;
        if (canCombine && list.SelectedIndex == 0) return Engine.MergeSearchHits(hit.Sources(), 1).Single();
        return choices[list.SelectedIndex - (canCombine ? 1 : 0)].Source;
    }

    private string? Choose(string title, string guidance, ServiceView[] services) => Dialog(title, guidance, services, false, out _);
    private string? Choose(string title, string guidance, ServiceView[] services, out string link) =>
        Dialog(title, guidance, services, true, out link);

    private string? Dialog(string title, string guidance, ServiceView[] services, bool linkInput, out string link)
    {
        link = "";
        if (services.Length == 0)
        {
            status.Text = I18n.Get("First, store a suitable client under services.", "c94850d00ad4");
            return null;
        }
        using var form = ServicesWindow.Dialog(title, new Size(590, linkInput ? 190 : 145));
        var grid = ServicesWindow.Grid(form, linkInput ? 4 : 3);
        var choice = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DataSource = services, DisplayMember = nameof(ServiceView.Name) };
        choice.FormattingEnabled = true;
        choice.Format += (_, e) => { if (e.ListItem is ServiceView v) e.Value = Engine.NzbClientLabel(v.Name); };
        var entry = MainWindow.Editor("");
        ServicesWindow.Row(grid, I18n.Get("Service", "ecc4f77cf213"), choice, 0);
        if (linkInput) ServicesWindow.Row(grid, "Hoster-Link", entry, 1);
        var hint = MainWindow.MakeLabel(guidance, form.ForeColor);
        grid.Controls.Add(hint, 0, linkInput ? 2 : 1);
        grid.SetColumnSpan(hint, 2);
        var ok = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
        ok.DialogResult = DialogResult.OK;
        ServicesWindow.Actions(form, grid, ok, linkInput ? 3 : 2);
        if (form.ShowDialog(this) != DialogResult.OK || choice.SelectedItem is not ServiceView service) return null;
        link = entry.Text.Trim();
        return service.Name;
    }

    private void Error(Exception error)
    {
        if (!lifetimeToken.IsCancellationRequested && !IsDisposed)
            MessageBox.Show(this, I18n.Display(error.Message), "MultiTunnelDL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
