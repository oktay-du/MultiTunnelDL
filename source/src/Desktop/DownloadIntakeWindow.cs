using MultiTunnelDL.Core;

internal sealed partial class DownloadIntakeWindow : Form
{
    private const int NameColumn = 0, SizeColumn = 1, HosterColumn = 2, StatusColumn = 3, RouteColumn = 4, IncludeColumn = 5,
        CategoryColumn = 6;
    private sealed record Choice(string Id, string Label, IntakeRoute? Route = null);
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        StandardTab = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = DesktopAppearance.Current.Canvas, EditMode = DataGridViewEditMode.EditOnEnter
    };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<int, CancellationTokenSource> checks = [];
    private readonly SemaphoreSlim metadataSlots = new(4);
    private readonly Button confirm = MainWindow.Button(I18n.Get("In queue", "e7bf084c9efb"), true);
    private readonly Label summary = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly Label counts = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly TextBox search = MainWindow.Editor("");
    private readonly ComboBox hostFilter = FilterList();
    private readonly ComboBox typeFilter = FilterList();
    private readonly ComboBox statusFilter = FilterList();
    private readonly CheckBox confirmedRoutes = new() { Text = I18n.Get("Only confirmed torrent/NNTP routes", "558e1a257d0f"), AutoSize = true };
    private readonly CheckBox adaptiveRoutes = new() { Text = I18n.Get("Recognize hoster limits and change routes", "f6b410d4935b"), AutoSize = true };
    private readonly Engine engine;
    private readonly DownloadDraft[] drafts;
    private readonly string?[] resolvedNames;
    private readonly TorrentFileList?[] torrentFiles;
    private readonly Dictionary<int, (string Route, DashMediaInfo Media)> dashPreviews = [];
    private readonly Dictionary<int, (string Route, HlsMediaInfo Media,int? LiveMinutes)> hlsPreviews = [];
    private DownloadBatchOptions batch = new(StartPaused: true);
    private readonly HashSet<int> edited = [];
    private bool populating;
    private bool refreshingExits;
    private bool updatingFilters;

    internal string? BatchFolder => batch.Folder;

    public DownloadIntakeWindow(Engine engine, DownloadDraft[] drafts, string? initialRoute = null, DownloadImportIssue[]? issues = null,
        DownloadBatchOptions? options = null, bool checkLinks = true)
    {
        this.engine = engine;
        this.drafts = drafts;
        checkLinks = checkLinks && !OfflineTestGuard.IsSealed && drafts.All(draft => draft.BrowserOrigin is not { Mode: "rule" });
        batch = options ?? batch;
        resolvedNames = new string?[drafts.Length];
        torrentFiles = new TorrentFileList?[drafts.Length];
        ServicesWindow.Style(this, "Linksammler", new Size(1120, 650));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(450, 340);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new(14) };
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(root);
        summary.Text = checkLinks ? I18n.Get("File information is checked via the connection of the respective line.", "18d8721e2f20")
            : I18n.Get("Manual check on the connection of the respective line.", "d306c6e45349");
        summary.AutoSize = true;
        summary.UseMnemonic = false;
        DesktopAccess.Identify(summary,"intakeMessage",I18n.Get("Import information", "9de518382d65"));
        root.Controls.Add(summary, 0, 0);
        var batchBar = MainWindow.Toolbar();
        batchBar.WrapContents = true;
        var settings = MainWindow.Button(I18n.Get("Package and storage destination …", "25f7d6b00874"));
        var archivePasswords = MainWindow.Button(I18n.Get("Archive passwords per file …", "d80138ad0f39"));
        var classification = MainWindow.Button(I18n.Get("Category / Tags …", "92835d8b15db"));
        classification.Click += (_, _) =>
        {
            if (grid.CurrentCell is { RowIndex: >= 0 } cell) EditClassification(cell.RowIndex);
        };
        var playlist = MainWindow.Button("Senderliste …");
        playlist.Click += (_,_) => { using var preview = new PlaylistPreviewWindow(); preview.ShowDialog(this); };
        batchBar.Controls.AddRange([settings, archivePasswords, classification, playlist]);
        if (drafts.Any(draft => draft.Kind == "fasttrack"))
        {
            var checksum = MainWindow.Button("FastTrack-SHA-256 …");
            checksum.Enabled = false;
            grid.CurrentCellChanged += (_, _) => checksum.Enabled = grid.CurrentCell is { RowIndex: >= 0 } cell && drafts[cell.RowIndex].Kind == "fasttrack";
            checksum.Click += (_, _) => { if (grid.CurrentCell is { RowIndex: >= 0 } cell) EditFastTrackChecksum(drafts[cell.RowIndex]); };
            batchBar.Controls.Add(checksum);
        }
        grid.CurrentCellChanged += (_, _) => archivePasswords.Enabled = grid.CurrentCell is { RowIndex: >= 0 };
        archivePasswords.Click += (_, _) =>
        {
            if (grid.CurrentCell is not { RowIndex: >= 0 } cell) return;
            var draft = drafts[cell.RowIndex];
            using var form = new ArchivePasswordsWindow(draft);
            if (form.ShowDialog(this) != DialogResult.OK) return;
            summary.Text = draft.ArchivePasswords().Length == 0 ? I18n.Get("Archive passwords for this line are removed.", "f8423d9f98eb") :
                I18n.Get("Archive passwords for this line.", "0b9f63227c7b");
        };
        if (drafts.Length > 1)
        {
            var individual = MainWindow.Button(I18n.Get("Take over individually", "b1f71cc22250"));
            individual.Name = "intakeIndividual";
            individual.Enabled = confirm.Enabled;
            confirm.EnabledChanged += (_,_) => individual.Enabled = confirm.Enabled;
            individual.Click += (_, _) =>
            {
                batch = batch with { Package = null, PackageFolder = false, UseRules = false };
                UpdateAllNames();
                confirm.PerformClick();
            };
            batchBar.Controls.Add(individual);
        }
        if (drafts.Any(draft => draft.Kind is "torrent" or "torrent-i2p"))
        {
            var files = MainWindow.Button(I18n.Get("Torrent files …", "5621b0d7a39d"));
            var metadata = MainWindow.Button(I18n.Get("Retrieve torrent metadata", "2b5ff69abb28"));
            batchBar.Controls.Add(files);
            if (drafts.Any(draft => draft.Kind == "torrent")) batchBar.Controls.Add(metadata);
            files.Name = "intakeTorrentFiles";
            metadata.Name = "intakeMetadata";
            files.Click += (_, _) => SelectTorrentFiles();
            metadata.Click += async (_, _) =>
            {
                if (grid.CurrentCell is { RowIndex: >= 0 } cell && drafts[cell.RowIndex].Kind == "torrent")
                    await Check(cell.RowIndex, inspectTorrent: true);
            };
        }
        if (drafts.Any(draft => draft.Kind == "hls"))
        {
            var inspect = MainWindow.Button(I18n.Get("Checking HLS playlist", "c756b4e9ac67"));
            var audio = MainWindow.Button(I18n.Get("HLS output / tracks …", "ef958b7e3e41"));
            inspect.Enabled = audio.Enabled = false;
            batchBar.Controls.AddRange([inspect, audio]);
            var tracks = new ContextMenuStrip();
            FormClosed += (_, _) => tracks.Dispose();
            inspect.Click += async (_, _) =>
            {
                if (grid.CurrentCell is { RowIndex: >= 0 } cell && drafts[cell.RowIndex].Kind == "hls")
                    await Check(cell.RowIndex, inspectHls: true);
            };
            grid.CurrentCellChanged += (_, _) => inspect.Enabled = audio.Enabled =
                grid.CurrentCell is { RowIndex: >= 0 } cell && drafts[cell.RowIndex].Kind == "hls";
            audio.Click += (_, _) =>
            {
                if (grid.CurrentCell is not { RowIndex: >= 0 } cell || drafts[cell.RowIndex].Kind != "hls") return;
                int index = cell.RowIndex;
                var draft = drafts[index];
                foreach (ToolStripItem item in tracks.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
                AddChoice(I18n.Get("Video · Sound automatically", "740c63604fc2"), null, null, true);
                if (hlsPreviews.TryGetValue(index, out var preview) && preview.Route == RouteAt(index))
                {
                    foreach (var option in preview.Media.AudioOptions.Where(option => option.Separate || option.Language is not null)
                        .OrderByDescending(option => option.Available).DistinctBy(option => (option.Separate ? option.Name : null, option.Language)))
                        AddChoice(option.Name + (option.Language is { } language ? $" · {language}" : "") +
                            (option.AudioDescription?(" " + I18n.Get("· Audio description", "a5de263f836a")):"")+(option.EnhancedSpeech?(" " + I18n.Get("· Language intelligibility", "cf554c89dee9")):"")+
                            (option.Available ? "" : (" " + I18n.Get("· FFmpeg is required", "6970993aa079"))), option.Language, option.Separate ? option.Name : null, option.Available);
                    if(preview.Media.SubtitleOptions.Length>0)
                    {
                        tracks.Items.Add(new ToolStripSeparator());
                        foreach(var subtitle in preview.Media.SubtitleOptions.DistinctBy(option=>(option.Name,option.Language)))
                        {
                            var choice=new ToolStripMenuItem("WebVTT · "+subtitle.Name+
                                (subtitle.Language==null?"":" · "+subtitle.Language)+(subtitle.Forced?(" " + I18n.Get("· Enforced", "b82e26854682")):"")+
                                (subtitle.HearingImpaired?(" " + I18n.Get("· Hearing impaired", "90d675c78cf5")):"")+
                                (preview.Media.Live?preview.LiveMinutes>0?$" · {preview.LiveMinutes} Recording min":(" " + I18n.Get("· Set up live recording", "b4db02d22fb4")):""))
                            {
                                Enabled=subtitle.Available && (!preview.Media.Live || preview.LiveMinutes>0),
                                Checked=draft.HlsSubtitleName==subtitle.Name &&
                                    string.Equals(draft.HlsSubtitleLanguage,subtitle.Language,StringComparison.OrdinalIgnoreCase)
                            };
                            choice.Click+=async (_,_)=>{
                                draft.SetHlsSubtitle(subtitle.Language,subtitle.Name);
                                UpdateAllNames();
                                summary.Text=I18n.Get("Selected stand-alone subtitle file.", "dd8b4ce80048");
                                await Check(index,inspectHls:true);
                            };
                            tracks.Items.Add(choice);
                        }
                    }
                }
                if (tracks.Items.Count == 1)
                {
                    var read = new ToolStripMenuItem(I18n.Get("Check playlist on soundtracks", "8e1f5e0b2a1e")) { Enabled = RouteAt(index) is not null };
                    read.Click += async (_, _) => await Check(index, inspectHls: true);
                    tracks.Items.Add(read);
                }
                tracks.Show(audio, new Point(0, audio.Height));

                void AddChoice(string label, string? language, string? name, bool available)
                {
                    var item = new ToolStripMenuItem(label)
                    {
                        Checked = draft.HlsSubtitleLanguage==null && draft.HlsSubtitleName==null &&
                            string.Equals(draft.HlsAudioLanguage, language, StringComparison.OrdinalIgnoreCase) && draft.HlsAudioName == name,
                        Enabled = available
                    };
                    item.Click += async (_, _) =>
                    {
                        draft.SetHlsAudioLanguage(language, name);
                        UpdateAllNames();
                        summary.Text = (name ?? language) is { } chosen ? $"{I18n.Get("HLS audio track", "005fcc68a158")} {chosen} {I18n.Get("selected.", "610ee761417d")}" : I18n.Get("HLS audio track set to automatic selection.", "0f583e553d86");
                        await Check(index, inspectHls: true);
                    };
                    tracks.Items.Add(item);
                }
            };
        }
        if (drafts.Any(draft => draft.Kind == "dash"))
        {
            var dash = MainWindow.Button(I18n.Get("DASH edition …", "6176789523fa"));
            batchBar.Controls.Add(dash);
            var menu = new ContextMenuStrip();
            FormClosed += (_, _) => menu.Dispose();
            var modes = new[] { (I18n.Get("Image and sound", "d604fdcc282b"), "media"), (I18n.Get("Only separate soundtrack", "e2ff922a1d3c"), "audio"), (I18n.Get("WebVTT subtitles", "7685cd67f378"), "subtitle") };
            foreach (var (label, mode) in modes)
            {
                var item = new ToolStripMenuItem(label);
                menu.Items.Add(item);
                item.Click += async (_, _) =>
                {
                    if (grid.CurrentCell is not { RowIndex: >= 0 } cell || drafts[cell.RowIndex].Kind != "dash") return;
                    var draft = drafts[cell.RowIndex];
                    if ((draft.DashOutput ?? "media") == mode) return;
                    draft.SetDashOutput(mode, period: draft.DashPeriod, allPeriods: draft.DashAllPeriods);
                    summary.Text = (I18n.Get("DASH edition ·", "935a342b66a4") + " ") + label;
                    await Check(cell.RowIndex);
                };
            }
            var periods = new ToolStripMenuItem(I18n.Get("Section 1", "62db5d64b7be"));
            var languages = new ToolStripMenuItem("Language");
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.AddRange([periods, languages]);
            dash.Click += (_, _) =>
            {
                if (grid.CurrentCell is not { RowIndex: >= 0 } cell || drafts[cell.RowIndex].Kind != "dash") return;
                var selected = drafts[cell.RowIndex].DashOutput ?? "media";
                for (int index = 0; index < modes.Length; index++)
                    ((ToolStripMenuItem)menu.Items[index]).Checked = modes[index].Item2 == selected;
                foreach (ToolStripItem item in periods.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
                foreach (ToolStripItem item in languages.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
                periods.Enabled = false;
                var draft = drafts[cell.RowIndex];
                string kind = selected == "subtitle" ? "subtitle" : "audio";
                if (dashPreviews.TryGetValue(cell.RowIndex, out var preview) && preview.Route == RouteAt(cell.RowIndex))
                {
                    if (preview.Media.Periods.Length > 1)
                    {
                        periods.Enabled = true;
                        var full = new ToolStripMenuItem(I18n.Get("Total presentation", "d2b623875185")) { Checked = draft.DashAllPeriods };
                        periods.DropDownItems.Add(full);
                        full.Click += async (_, _) =>
                        {
                            if (draft.DashAllPeriods) return;
                            draft.SetDashOutput(draft.DashOutput, draft.DashLanguage, allPeriods: true);
                            summary.Text = I18n.Get("DASH · Total presentation", "d14895bdb840");
                            await Check(cell.RowIndex);
                        };
                        foreach (var part in preview.Media.Periods)
                        {
                            var label = $"Section 1 {part.Number} · Absence {part.Start:c}";
                            if (part.Duration is TimeSpan duration) label += $" · {duration:c}";
                            var period = new ToolStripMenuItem(label) { Checked = draft.DashPeriod == part.Number };
                            periods.DropDownItems.Add(period);
                            period.Click += async (_, _) =>
                            {
                                if (draft.DashPeriod == part.Number) return;
                                draft.SetDashOutput(draft.DashOutput, period: part.Number);
                                summary.Text = $"{I18n.Get("DASH section", "802963d87202")} {part.Number}";
                                await Check(cell.RowIndex);
                            };
                        }
                    }
                    AddLanguage(I18n.Get("Automatic", "4c2a3993c15d"), null);
                    if(kind=="audio" && preview.Media.AudioTracks.Length>0)
                    {
                        foreach(var choice in preview.Media.AudioTracks)
                            AddLanguage(choice.Name+(choice.Language==null?"":" · "+choice.Language)+
                                (choice.AudioDescription?(" " + I18n.Get("· Audio description", "a5de263f836a")):"")+(choice.EnhancedSpeech?(" " + I18n.Get("· Language intelligibility", "cf554c89dee9")):"")+
                                (choice.Available?"":(" " + I18n.Get("· Recipient mix required", "cd8dda0028dc"))),choice.Language,choice.Id,choice.Available);
                    }
                    else foreach (var choice in preview.Media.Languages.Where(item => item.Kind == kind))
                        AddLanguage(choice.Label is null ? choice.Language : $"{choice.Label} ({choice.Language})", choice.Language);
                    languages.Enabled = languages.DropDownItems.Count > 1 || draft.DashLanguage is not null || draft.DashAudioSelection!=null;
                }
                else
                {
                    if (draft.DashLanguage is not null || draft.DashAudioSelection!=null) AddLanguage(I18n.Get("Automatic", "4c2a3993c15d"), null);
                    languages.Enabled = draft.DashLanguage is not null || draft.DashAudioSelection!=null;
                }
                menu.Show(dash, 0, dash.Height);

                void AddLanguage(string label, string? tag,string? audioTrack=null,bool available=true)
                {
                    var item = new ToolStripMenuItem(label) { Checked = draft.DashLanguage == tag && draft.DashAudioSelection==audioTrack,
                        Enabled=available };
                    languages.DropDownItems.Add(item);
                    item.Click += async (_, _) =>
                    {
                        if (draft.DashLanguage == tag && draft.DashAudioSelection==audioTrack) return;
                        draft.SetDashOutput(draft.DashOutput, tag, draft.DashPeriod, draft.DashAllPeriods,audioTrack);
                        summary.Text = (I18n.Get("DASH language ·", "96ffe7ed035a") + " ") + label;
                        await Check(cell.RowIndex);
                    };
                }
            };
            grid.CurrentCellChanged += (_, _) => dash.Enabled = grid.CurrentCell is { RowIndex: >= 0 } cell && drafts[cell.RowIndex].Kind == "dash";
            dash.Enabled = false;
        }
        var startPaused = new CheckBox { Text = I18n.Get("Take over paused", "42d539f01de5"), Checked = batch.StartPaused, AutoSize = true, Margin = new(8, 9, 12, 0) };
        batchBar.Controls.Add(startPaused);
        var httpDrafts = drafts.Where(draft => draft.Kind == "http").ToArray();
        if (httpDrafts.Length > 0)
        {
            adaptiveRoutes.Enabled = initialRoute is null && engine.AutomaticIpSwitches();
            adaptiveRoutes.Checked = adaptiveRoutes.Enabled;
            batchBar.Controls.Add(adaptiveRoutes);
            adaptiveRoutes.CheckedChanged += (_, _) => { CancelChecks(); Populate(initialRoute); };
        }
        if (issues is { Length: > 0 })
        {
            var skipped = MainWindow.Button($"Importdetails ({issues.Length})");
            skipped.Click += (_, _) => MessageBox.Show(this, ImportIssues(issues), "Importdetails");
            batchBar.Controls.Add(skipped);
        }
        root.Controls.Add(batchBar, 0, 1);
        var filters = MainWindow.Toolbar();
        filters.WrapContents = true;
        search.Dock = DockStyle.None;
        search.Width = 175;
        search.PlaceholderText = I18n.Get("File name or address", "67e84cc3ae21");
        counts.AutoSize = true;
        var select = MainWindow.Button(I18n.Get("Selecting Visible", "cb2a0c715d36"));
        var clear = MainWindow.Button(I18n.Get("Select the visible", "158c190f4407"));
        filters.Controls.AddRange([search, Accessible(hostFilter, "Hoster"), Accessible(typeFilter, I18n.Get("File type", "6f1810fe7d81")),
            Accessible(statusFilter, I18n.Get("File status", "fa7957df3d7f")), select, clear, clearHidden, resetFilter, undoSelection, counts]);
        if (drafts.Any(draft => draft.Kind is "torrent" or "usenet"))
        {
            filters.Controls.Add(confirmedRoutes);
            confirmedRoutes.CheckedChanged += (_, _) => { CancelChecks(); Populate(initialRoute); };
        }
        root.Controls.Add(filters, 0, 2);
        root.Controls.Add(grid, 0, 3);
        var actions = MainWindow.Toolbar();
        var assess = MainWindow.Button("Auswahlvorschau");
        var probe = MainWindow.Button(I18n.Get("Check line", "c1f50d63928c"));
        var all = MainWindow.Button(I18n.Get("All check", "bd0897d430eb"));
        var prepare = MainWindow.Button(I18n.Get("Prepare the provider link …", "46e8de789b16"));
        var stop = MainWindow.Button(I18n.Get("Stop testing", "a98932be1387"));
        var exits = MainWindow.Button(I18n.Get("Measure output IPs", "8e50e0e954e5"));
        var services = MainWindow.Button(I18n.Get("Checking the services of the routes", "ed745e630f08"));
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        actions.WrapContents = true;
        actions.Controls.AddRange([confirm, cancel, assess, probe, all, prepare, stop, exits]);
        if (drafts.Any(draft => draft.Kind is "torrent" or "usenet")) actions.Controls.Add(services);
        root.Controls.Add(actions, 0, 4);
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Get("File name", "9b5378efc9fc"), ReadOnly = true, FillWeight = 27 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Get("Size", "aedc3f80989a"), ReadOnly = true, FillWeight = 10 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Hoster", ReadOnly = true, FillWeight = 15 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", ReadOnly = true, FillWeight = 17 });
        grid.Columns.Add(new DataGridViewComboBoxColumn
        {
            HeaderText = I18n.Get("VPN / connection ▾", "3b74d374574e"), DisplayMember = nameof(Choice.Label), ValueMember = nameof(Choice.Id), FillWeight = 31, FlatStyle = FlatStyle.Flat
        });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = I18n.Get("Apply", "936378b371b9"), FillWeight = 12 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Get("Category", "52f2a87a419c"), ReadOnly = true, FillWeight = 15 });
        grid.CellDoubleClick += (_, change) =>
        {
            if (change.RowIndex >= 0 && change.ColumnIndex == CategoryColumn) EditClassification(change.RowIndex);
        };
        foreach (DataGridViewColumn column in grid.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell or DataGridViewCheckBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.EditingControlShowing += (_, change) =>
        {
            if (change.Control is not ComboBox list) return;
            list.DrawMode = DrawMode.OwnerDrawFixed;
            list.DropDownWidth = Math.Max(list.Width, 480);
            list.DrawItem -= DrawChoice;
            list.DrawItem += DrawChoice;
        };
        grid.CellValueChanged += async (_, change) =>
        {
            if (!populating && change.RowIndex >= 0 && change.ColumnIndex == IncludeColumn)
            {
                var current = Inclusion();
                current[change.RowIndex] = !current[change.RowIndex];
                SetUndo(current);
                UpdateAllNames();
                ApplyFilters();
                UpdateConfirm();
            }
            if (populating || change.ColumnIndex != RouteColumn || change.RowIndex < 0) return;
            edited.Add(change.RowIndex);
            await Check(change.RowIndex);
        };
        search.TextChanged += (_, _) => ApplyFilters();
        foreach (var filter in new[] { hostFilter, typeFilter, statusFilter })
            filter.SelectedIndexChanged += (_, _) => ApplyFilters();
        select.Click += (_, _) => SelectVisible(true);
        clear.Click += (_, _) => SelectVisible(false);
        startPaused.CheckedChanged += (_, _) => batch = batch with { StartPaused = startPaused.Checked };
        settings.Click += (_, _) =>
        {
            int index = Math.Max(0, grid.CurrentCell?.RowIndex ?? 0);
            using var form = new PackageOptionsWindow(engine, drafts[index], resolvedNames[index], batch, RouteAt(index));
            if (form.ShowDialog(this) != DialogResult.OK) return;
            batch = form.Options;
            UpdateAllNames();
        };
        probe.Click += async (_, _) =>
        {
            if (grid.CurrentCell is { RowIndex: >= 0 } cell) await Check(cell.RowIndex, inspectNews: true);
        };
        all.Click += async (_, _) => await CheckAll();
        services.Click += (_, _) =>
        {
            try
            {
                using var window = new RouteServicesWindow(engine);
                window.ShowDialog(this);
                if (!IsDisposed) { CancelChecks(); Populate(initialRoute); }
            }
            catch (Exception error) when (!IsDisposed) { summary.Text = I18n.Display(error.Message); }
        };
        prepare.Click += async (_, _) =>
        {
            if (grid.CurrentCell is not { RowIndex: >= 0 } cell) return;
            var route = RouteAt(cell.RowIndex);
            var options = (Choice[])((DataGridViewComboBoxCell)grid.Rows[cell.RowIndex].Cells[RouteColumn]).DataSource!;
            var provider = options.FirstOrDefault(choice => choice.Id == route)?.Route?.AccountProvider;
            if (!Engine.CanPrepareProviderLink(provider))
            {
                summary.Text = I18n.Get("Choose a line with a Debrid Link or Premiumize account.", "907e56a17e1d");
                return;
            }
            if (MessageBox.Show(this, "The provider creates a direct link via the selected connection, which can charge provider limits.",
                "Prepare the provider link", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes || RouteAt(cell.RowIndex) != route) return;
            string? password = null;
            if (provider == "debrid-link" && grid.Rows[cell.RowIndex].Cells[StatusColumn].Value is "Password Requirements")
            {
                using var dialog = new Form();
                ServicesWindow.Style(dialog, I18n.Get("File password", "8a1c6f22543d"), new Size(430, 115));
                var fields = ServicesWindow.Grid(dialog, 2);
                var secret = MainWindow.Editor("");
                secret.UseSystemPasswordChar = true;
                ServicesWindow.Row(fields, I18n.Get("File password", "8a1c6f22543d"), secret, 0);
                if (drafts[cell.RowIndex].HasImportedFilePassword)
                    secret.PlaceholderText = I18n.Get("Leave empty to use the imported password", "e751fd17b08e");
                var apply = MainWindow.Button(I18n.Get("Check", "a1ca13575987"), true);
                apply.DialogResult = DialogResult.OK;
                fields.Controls.Add(apply, 1, 1);
                dialog.AcceptButton = apply;
                if (dialog.ShowDialog(this) != DialogResult.OK || RouteAt(cell.RowIndex) != route) return;
                password = secret.TextLength == 0 ? null : secret.Text;
            }
            prepare.Enabled = false;
            try { await Check(cell.RowIndex, true, password); }
            finally { if (!IsDisposed) prepare.Enabled = true; }
        };
        stop.Click += (_, _) => CancelChecks();
        exits.Click += async (_, _) => await RefreshExits();
        async Task RefreshExits()
        {
            if (refreshingExits || OfflineTestGuard.IsSealed) return;
            CancelChecks();
            exits.Enabled = false;
            refreshingExits = true;
            UpdateConfirm();
            try
            {
                var targets = engine.PlanDownloads(drafts, adaptiveRoutes.Checked).SelectMany(row => row.Routes)
                    .Where(route => route.Exit is null && !route.Offline && route.Id != Engine.DirectRoute).Select(route => route.Id)
                    .Distinct().Take(adaptiveRoutes.Checked ? 15 : engine.GetSettings().Parallel);
                await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = lifetime.Token },
                    async (route, token) => { await engine.CheckIntakeExit(route, token); });
                if (!IsDisposed) { CancelChecks(); Populate(initialRoute); }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!IsDisposed) summary.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) { exits.Enabled = true; refreshingExits = false; UpdateConfirm(); } }
            if (!IsDisposed && !adaptiveRoutes.Checked) await CheckAll();
        }
        int[] SelectedRows() => grid.Rows.Cast<DataGridViewRow>().Where(IsIncluded).Select(row => row.Index).ToArray();
        bool[] SelectedAdaptive(int[] rows) => rows.Select(index => adaptiveRoutes.Checked &&
            (!edited.Contains(index) || RouteAt(index) is null)).ToArray();

        string? reviewedRevision = null;
        ConfigureNzbRenewal(actions,()=>{reviewedRevision=null;ShowAssessment();});
        assess.Click += (_, _) => ShowAssessment();

        void ShowAssessment()
        {
            try
            {
                grid.EndEdit();
                var selected = SelectedRows();
                if (selected.Length == 0) { summary.Text = I18n.Get("Choose at least one job.", "dc122fde3e72"); return; }
                if (checks.Count > 0 || refreshingExits) { summary.Text = I18n.Get("Wait until the ongoing exam is over.", "59796c98ecdc"); return; }
                var plan = engine.PreviewPreparedQueue(selected.Select(index => drafts[index]).ToArray(),
                    selected.Select(RouteAt).ToArray(), batch, confirmedRoutes.Checked, SelectedAdaptive(selected));
                reviewedRevision = plan.Revision;
                foreach (DataGridViewRow row in grid.Rows) row.ErrorText = "";
                foreach (var item in plan.Items.Where(item => item.Status == "blocked"))
                    grid.Rows[selected[item.Input - 1]].ErrorText = item.Detail ?? I18n.Get("Not to be accepted.", "991fd57ba760");
                summary.Text = $"{plan.Ready:N0} {I18n.Get("for takeover ·", "32b2a47f9e2a")} {plan.Duplicates:N0} {I18n.Get("already existing ·", "d454307473a8")} {plan.Blocked:N0} blockiert";
                if (plan.Items.FirstOrDefault(item => item.Status == "blocked") is { } first)
                    summary.Text += $" {I18n.Get("· line", "816fdcbe91e5")} {selected[first.Input - 1] + 1}: {first.Detail}";
                else if (plan.Items is [{ Status: "ready" } ready])
                {
                    summary.Text += $" {I18n.Get("· Objective", "7a89b802170b")} {ready.OutputFolder}";
                    if (ready.MatchedPackageRules is { Length: > 0 } rules)
                        summary.Text += $" {I18n.Get("· Package rules", "f6f76e576622")} {string.Join(", ", rules)}";
                    if (ready.ArchivePolicy is { Enabled: true, Folder: { } archiveFolder })
                        summary.Text += $" {I18n.Get("· Unpacking target", "c8d36802e877")} {archiveFolder}";
                }
            }
            catch (Exception error) { summary.Text = I18n.Display(error.Message); }
        }

        confirm.Click += (_, _) =>
        {
            try
            {
                grid.EndEdit();
                if (checks.Count > 0 || refreshingExits || renewing) return;
                var selected = SelectedRows();
                if (selected.Any(i=>Expired(drafts[i]))) { UpdateConfirm();return; }
                var chosen = selected.Select(index => drafts[index]).ToArray();
                var routes = selected.Select(RouteAt).ToArray();
                var adaptive = SelectedAdaptive(selected);
                if (reviewedRevision is { } expected) engine.CommitReviewedQueue(chosen, routes, batch, confirmedRoutes.Checked, adaptive, expected);
                else engine.QueuePreparedDownloads(chosen, routes, batch, confirmedRoutes.Checked, adaptive);
                DialogResult = DialogResult.OK;
            }
            catch (DownloadQueueRevisionException error)
            {
                ShowAssessment();
                summary.Text = $"{error.Message} {summary.Text}";
            }
            catch (Exception error) { summary.Text = I18n.Display(error.Message); Populate(initialRoute); }
        };
        ConfigureSelection(root,batchBar,filters,actions,settings,archivePasswords,classification,startPaused,
            select,clear,assess,probe,all,prepare,stop,exits,services,cancel);
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
        Populate(initialRoute);
        Shown += async (_, _) =>
        {
            if (!checkLinks) return;
            var needsExit = drafts.Length > 1 && engine.PlanDownloads(drafts, adaptiveRoutes.Checked).Any(row =>
                row.SuggestedRoute is null && row.Routes.Length > 1 && row.Routes.Any(route => route.Exit is null));
            if (checkLinks && needsExit && !adaptiveRoutes.Checked) await RefreshExits();
            else if (checkLinks && !adaptiveRoutes.Checked) await CheckAll();
        };
    }

    private void Populate(string? initialRoute = null)
    {
        populating = true;
        try
        {
            var rows = engine.PlanDownloads(drafts, adaptiveRoutes.Checked);
            var old = grid.Rows.Cast<DataGridViewRow>().Select(row => RouteAt(row.Index)).ToArray();
            var inclusion = grid.Rows.Cast<DataGridViewRow>().Select(IsIncluded).ToArray();
            grid.Rows.Clear();
            for (var i = 0; i < drafts.Length; i++)
            {
                var item = drafts[i];
                var route = rows[i];
                int index = grid.Rows.Add();
                var row = grid.Rows[index];
                row.Cells[NameColumn].ToolTipText = item.BrowserOrigin switch
                {
                    { Mode: "rule", MatchedDomain: { } domain } => $"Browserregel · {domain}",
                    { Mode: "manual", Host: { } host } => $"{I18n.Get("Browser transfer ·", "a8b28ec60822")} {host}",
                    { Mode: "manual" } => I18n.Get("Browser transfer", "bf0f70574b1f"),
                    _ => item.Link
                };
                row.Cells[SizeColumn].Value = "—";
                row.Cells[HosterColumn].Value = item.Hoster;
                UpdateClassificationCell(index);
                bool filtered = IsConfirmedOnly(i);
                var available = filtered
                    ? route.Routes.Where(option => option.Capability?.Confirmed == true && !option.Offline).ToArray()
                    : route.Routes;
                row.Cells[StatusColumn].Value = filtered && available.Length == 0 ? I18n.Get("No route confirmed", "0157b2002c47") : "Unchecked";
                var choices = (DataGridViewComboBoxCell)row.Cells[RouteColumn];
                choices.DataSource = new[] { new Choice("", filtered ? I18n.Get("Select Confirmed Route", "214f3725d592") : I18n.Get("Automatic with free space", "a5cf2fce99f4")) }.Concat(available.Select(option =>
                    new Choice(option.Id, RouteControls.Label(option), option))).ToArray();
                var picked = edited.Contains(i) && i < old.Length ? old[i] ?? "" :
                    available.Any(option => option.Id == initialRoute && !option.Offline) ? initialRoute : route.SuggestedRoute;
                choices.Value = available.Any(option => option.Id == picked) ? picked : filtered ? available.FirstOrDefault()?.Id ?? "" : "";
                row.Cells[IncludeColumn].Value = i >= inclusion.Length || inclusion[i];
                ColorRow(row, RouteAt(index) is null);
            }
            UpdateAllNames();
        }
        finally { populating = false; }
        RefreshFilters();
        UpdateConfirm();
    }

    private void UpdateClassificationCell(int index)
    {
        var draft = drafts[index];
        var cell = grid.Rows[index].Cells[CategoryColumn];
        cell.Value = draft.Category;
        string media = MediaText.Summary(draft.Media);
        var nzb = draft.NzbManifest is { } manifest ? UsenetSettingsPanel.DescribeNzb(manifest) : "";
        var source = draft.NzbMetadata is { } input ? UsenetSettingsPanel.DescribeNzbAcquisition(input) : "";
        var validity = draft.NzbReviewExpiresAt is { } expires ? $"NCB Preview Valid Until {expires.ToLocalTime():T}" : "";
        cell.ToolTipText = string.Join(Environment.NewLine, new[]
        {
            ContentClassificationEditor.BasisLabel(draft.CategoryBasis), string.Join(", ", draft.Tags), media, nzb, source, validity
        }.Where(text => text.Length > 0));
    }

    private void EditFastTrackChecksum(DownloadDraft draft)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("Expected SHA-256 for FastTrack", "9d3ac26c32ac"), new Size(600, 122));
        var rows = ServicesWindow.Grid(dialog, 2);
        var input = MainWindow.Editor(draft.ExpectedChecksum ?? "");
        input.PlaceholderText = I18n.Get("64 Hex characters · empty to remove", "dc7e13378423");
        ServicesWindow.Row(rows, "SHA-256", input, 0);
        ServicesWindow.Actions(dialog, rows, MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true), 1);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Engine.SetFastTrackDraftSha256(draft, input.Text);
            summary.Text = draft.ExpectedChecksum is null ? I18n.Get("SHA-256 specification removed.", "0d480dfc4455") : I18n.Get("SHA-256 specification for this file.", "fbf7b92c82d0");
        }
        catch (FormatException error) { summary.Text = I18n.Display(error.Message); }
    }

    private void EditClassification(int index)
    {
        var draft = drafts[index];
        using var dialog = ServicesWindow.Dialog(I18n.Get("Category and tags", "060128c270a3"), new Size(580, 152));
        var rows = ServicesWindow.Grid(dialog, 3);
        var category = ContentClassificationEditor.Category(engine, draft.Category);
        var tags = ContentClassificationEditor.Tags(draft.Tags);
        ServicesWindow.Row(rows, I18n.Get("Category", "52f2a87a419c"), category, 0);
        ServicesWindow.Row(rows, "Tags", tags, 1);
        var save = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
        ServicesWindow.Actions(dialog, rows, save, 2);
        save.Click += (_, _) =>
        {
            try
            {
                draft.SetClassification(category.Text == draft.Category ? null : category.Text, ContentClassificationEditor.ReadTags(tags));
                UpdateClassificationCell(index);
                dialog.DialogResult = DialogResult.OK;
            }
            catch (FormatException error) { MessageBox.Show(dialog, error.Message, I18n.Get("Category and tags", "060128c270a3")); }
        };
        dialog.ShowDialog(this);
    }

    private string? RouteAt(int row) => grid.Rows[row].Cells[RouteColumn].Value is string { Length: > 0 } id ? id : null;
    private bool IsConfirmedOnly(int index) => confirmedRoutes.Checked && drafts[index].Kind is "torrent" or "usenet";

    private Task CheckAll() => Task.WhenAll(Enumerable.Range(0, drafts.Length).Select(index => Check(index)));

    private void CancelChecks()
    {
        var pending = checks.ToArray();
        checks.Clear();
        foreach (var (index, check) in pending)
        {
            check.Cancel();
            grid.Rows[index].Cells[StatusColumn].Value = "Unchecked";
        }
        RefreshFilters();
        UpdateConfirm();
    }

    private async Task Check(int index, bool prepare = false, string? password = null, bool inspectTorrent = false,
        bool inspectNews = false, bool inspectHls = false)
    {
        if (OfflineTestGuard.IsSealed) return;
        if (checks.Remove(index, out var previous)) previous.Cancel();
        var row = grid.Rows[index];
        var route = RouteAt(index);
        resolvedNames[index] = null;
        drafts[index].SetPreviewFacts(route ?? "", null);
        UpdateClassificationCell(index);
        UpdateFileName(index);
        row.Cells[SizeColumn].Value = "—";
        row.Cells[HosterColumn].Value = drafts[index].Hoster;
        row.Cells[StatusColumn].ToolTipText = "";
        ColorRow(row, route is null);
        if (route is null)
        {
            row.Cells[StatusColumn].Value = I18n.Get("Waiting for the route", "4d3bee04575e");
            RefreshFilters();
            UpdateConfirm();
            return;
        }
        var choice = ((Choice[])((DataGridViewComboBoxCell)row.Cells[RouteColumn]).DataSource!).First(item => item.Id == route);
        if (choice.Route?.Offline == true)
        {
            row.Cells[StatusColumn].Value = I18n.Get("VPN not available", "a6f903aafa60");
            RefreshFilters();
            UpdateConfirm();
            return;
        }
        using var test = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        checks.Add(index, test);
        UpdateConfirm();
        row.Cells[StatusColumn].Value = I18n.Get("Examination awaits …", "81a1cacde45b");
        try
        {
            await metadataSlots.WaitAsync(test.Token);
            try
            {
                if (test.IsCancellationRequested || IsDisposed) return;
                row.Cells[StatusColumn].Value = I18n.Get("Tested …", "df0cf35686ff");
                int? maximumHeight = inspectHls || drafts[index].Kind == "dash"
                    ? engine.PreviewPackageRule(drafts[index], batch, route).Options.HlsMaximumHeight : null;
                var result = await engine.CheckIntakeFile(drafts[index], route, choice.Route?.Account, test.Token, prepare, password,
                    inspectTorrent, inspectNews, dashMaximumHeight: maximumHeight, inspectHls: inspectHls, hlsMaximumHeight: maximumHeight);
                if (!test.IsCancellationRequested && !IsDisposed && checks.GetValueOrDefault(index) == test)
                {
                    resolvedNames[index] = result.Name;
                    drafts[index].SetPreviewFacts(route, result);
                    UpdateClassificationCell(index);
                    UpdateFileName(index);
                    if (result.TorrentFiles is { } files) torrentFiles[index] = files;
                    if (result.Media is { } media) dashPreviews[index] = (route, media);
                    if (result.Hls is { } hls) hlsPreviews[index] = (route, hls,result.HlsLiveRecordingMinutes);
                    UpdateFileSize(index, result.Length);
                    row.Cells[HosterColumn].Value = result.Hoster;
                    row.Cells[StatusColumn].Value = StatusLabel(result.Status);
                    row.Cells[StatusColumn].ToolTipText = result.Failure?.RetryAt is { } retry
                        ? $"{result.Detail} {I18n.Get("Try again.", "25e1c57faee2")} {retry.ToLocalTime():g}." : result.Detail ?? "";
                }
            }
            finally { metadataSlots.Release(); }
        }
        catch (Exception error) when (!test.IsCancellationRequested && !IsDisposed)
        {
            row.Cells[StatusColumn].Value = I18n.Get("Not confirmed", "d70bfbb5e843");
            row.Cells[StatusColumn].ToolTipText = error is OperationCanceledException ? I18n.Get("Expiry date of the test", "75f831d4221f") : error.Message;
        }
        catch (Exception) when (test.IsCancellationRequested || IsDisposed) { }
        finally
        {
            if (checks.GetValueOrDefault(index) == test) checks.Remove(index);
            if (!IsDisposed && !lifetime.IsCancellationRequested)
            {
                RefreshFilters();
                UpdateConfirm();
            }
        }
    }

    private void UpdateConfirm()
    {
        UpdateCounts();
        confirm.Enabled = checks.Count == 0 && !refreshingExits && !renewing &&
            grid.Rows.Cast<DataGridViewRow>().Any(IsIncluded) && !grid.Rows.Cast<DataGridViewRow>()
            .Where(IsIncluded).Any(row => Expired(drafts[row.Index]) || IsConfirmedOnly(row.Index) && RouteAt(row.Index) is null ||
                drafts[row.Index].DashPeriod is null && !drafts[row.Index].DashAllPeriods &&
                    dashPreviews.TryGetValue(row.Index, out var dash) && dash.Route == RouteAt(row.Index) && dash.Media.RequiresPeriodSelection ||
                ((DataGridViewComboBoxCell)row.Cells[RouteColumn]).DataSource is Choice[] choices &&
                choices.Any(choice => choice.Id == RouteAt(row.Index) && choice.Route?.Offline == true));
    }

    private static ComboBox FilterList() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 122, Margin = new(5, 3, 3, 3) };

    private static Control Accessible(ComboBox filter, string label)
    {
        filter.AccessibleName = label;
        return filter;
    }

    private void SelectVisible(bool included) => ChangeSelection(row => row.Visible ? included : IsIncluded(row));

    private void RefreshFilters()
    {
        updatingFilters = true;
        try
        {
            var rows = grid.Rows.Cast<DataGridViewRow>();
            Fill(hostFilter, I18n.Get("All hosts", "0eca428e2975"), rows.Select(row => Value(row, HosterColumn)));
            Fill(typeFilter, I18n.Get("All file types", "1d962938b4b6"), rows.Select(Type));
            Fill(statusFilter, I18n.Get("All status", "23ee74c4a81b"), rows.Select(row => Value(row, StatusColumn)));
        }
        finally { updatingFilters = false; }
        ApplyFilters();

        static void Fill(ComboBox box, string all, IEnumerable<string> values)
        {
            var options = values.Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order().Prepend(all).ToArray();
            if (box.Items.Cast<string>().SequenceEqual(options)) return;
            var current = box.SelectedItem as string;
            box.Items.Clear();
            box.Items.AddRange(options);
            box.SelectedIndex = Math.Max(0, Array.IndexOf(options, current));
        }
    }

    private void ApplyFilters()
    {
        if (updatingFilters || IsDisposed) return;
        var filter = search.Text.Trim();
        var rows = grid.Rows.Cast<DataGridViewRow>().Select(row => (Row: row, Match:
            Matches(hostFilter, Value(row, HosterColumn)) && Matches(typeFilter, Type(row)) &&
            Matches(statusFilter, Value(row, StatusColumn)) && (filter.Length == 0 ||
                Value(row, NameColumn).Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                drafts[row.Index].Link.Contains(filter, StringComparison.OrdinalIgnoreCase)))).ToArray();
        if (grid.CurrentCell is { } cell && !rows[cell.RowIndex].Match) grid.CurrentCell = null;
        foreach (var (row, visible) in rows)
            if (row.Visible != visible) row.Visible = visible;
        if (grid.CurrentCell is null && rows.FirstOrDefault(pair => pair.Match).Row is { } first)
            grid.CurrentCell = first.Cells[NameColumn];
        UpdateCounts();

        static bool Matches(ComboBox filter, string label) => filter.SelectedIndex <= 0 ||
            string.Equals(filter.SelectedItem as string, label, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateCounts()
    {
        var rows = grid.Rows.Cast<DataGridViewRow>();
        var included = rows.Count(IsIncluded);
        var hidden = rows.Count(row => !row.Visible && IsIncluded(row));
        // Disabling the focused button otherwise sends keyboard users back to Reset.
        if(hidden==0 && clearHidden.Focused && undoSelection.CanFocus)undoSelection.Focus();
        clearHidden.Enabled = hidden > 0;
        resetFilter.Enabled = Filtered;
        counts.Text = $"{rows.Count(row => row.Visible)} von {grid.Rows.Count} {I18n.Get("Visible ·", "aab88028b593")} {included} {I18n.Get("Selected", "a5534a65429f")}" +
            (hidden > 0 ? $" ({hidden} hidden)" : "") + NzbValidity(rows);
    }

    private string Type(DataGridViewRow row)
    {
        var extension = Path.GetExtension(resolvedNames[row.Index] ?? drafts[row.Index].FileName);
        return string.IsNullOrEmpty(extension) ? drafts[row.Index].Kind.ToUpperInvariant() : extension.ToLowerInvariant();
    }

    private static string Value(DataGridViewRow row, int column) => row.Cells[column].Value?.ToString() ?? "";

    private static bool IsIncluded(DataGridViewRow row) => row.Cells[IncludeColumn].Value is true;

    private void SelectTorrentFiles()
    {
        if (grid.CurrentCell is not { RowIndex: >= 0 } cell || drafts[cell.RowIndex].Kind is not ("torrent" or "torrent-i2p"))
        {
            MessageBox.Show(this, I18n.Get("First, select a torrent line.", "46590c6debe1"), I18n.Get("Torrent files", "a9baf7b23cc2"));
            return;
        }
        int index = cell.RowIndex;
        var draft = drafts[index];
        var files = torrentFiles[index] ??= draft.LocalTorrentFiles();
        if (files is null)
        {
            MessageBox.Show(this, I18n.Get("Check the line first over a compatible connection to load the metadata.", "123185aa0f31"), I18n.Get("Torrent files", "a9baf7b23cc2"));
            return;
        }
        using var dialog = new TorrentFilesWindow(files, draft.SelectedTorrentFiles(files));
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        draft.SelectTorrentFiles(files, dialog.Selected);
        UpdateFileSize(index, null);
    }

    private void UpdateFileSize(int index, long? length)
    {
        if (torrentFiles[index] is { } files)
        {
            var wanted = drafts[index].SelectedTorrentFiles(files).ToHashSet();
            length = files.Files.Where(file => wanted.Contains(file.Index)).Sum(file => file.Length);
            grid.Rows[index].Cells[SizeColumn].ToolTipText = $"{wanted.Count} von {files.Files.Length} {I18n.Get("Torrent files", "a9baf7b23cc2")}";
        }
        grid.Rows[index].Cells[SizeColumn].Value = length is long bytes ? FormatSize(bytes) : "—";
    }

    internal static string FormatSize(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.##} MiB" :
        bytes >= 1024 ? $"{bytes / 1024d:0.##} KiB" : $"{bytes} B";

    private void UpdateFileName(int index)
    {
        int number = grid.Rows.Cast<DataGridViewRow>().Take(index + 1).Count(IsIncluded);
        grid.Rows[index].Cells[NameColumn].Value = engine.PreviewDownloadName(drafts[index], resolvedNames[index], batch, Math.Max(number, 1), RouteAt(index));
    }

    private void UpdateAllNames()
    {
        int number = 0;
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (IsIncluded(row)) number++;
            row.Cells[NameColumn].Value = engine.PreviewDownloadName(drafts[row.Index], resolvedNames[row.Index], batch, Math.Max(number, 1), RouteAt(row.Index));
        }
    }

    internal static string ImportIssues(DownloadImportIssue[] issues) => string.Join(Environment.NewLine,
        issues.Take(25).Select(issue => issue.Group is int group
            ? $"{issue.Position}Group {group} · {issue.Reason}" : $"{issue.Position}. {issue.Reason}").Concat(
            issues.Length > 25 ? [$"Other entries: {issues.Length - 25}"] : []));

    private void DrawChoice(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox list || e.Index < 0 || list.Items[e.Index] is not Choice choice) return;
        e.DrawBackground();
        var color = e.ForeColor;
        if (choice.Route is IntakeRoute route)
        {
            var current = grid.CurrentCell?.RowIndex;
            bool shared = grid.Rows.Cast<DataGridViewRow>().Any(row => row.Index != current && RouteAt(row.Index) == route.Id);
            color = RouteControls.TextColor(route with { InUse = route.InUse || shared }, e.ForeColor);
        }
        color = DesktopContrast.Readable(color,e.BackColor);
        TextRenderer.DrawText(e.Graphics, choice.Label, e.Font, e.Bounds, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        e.DrawFocusRectangle();
    }
    private static void ColorRow(DataGridViewRow row, bool waiting)
    {
        var look=DesktopAppearance.Current;
        row.DefaultCellStyle.ForeColor=DesktopContrast.Readable(waiting?look.Muted:look.Text,look.Surface);
    }
    private static string StatusLabel(string status) => status switch
    {
        "manifest" => I18n.Get("Manifesto reviewed", "8b3c66f2380d"), "period-selection-required" => I18n.Get("Select the section", "267b0adb0541"), "unsupported" => I18n.Get("Not supported", "9b91e37a3496"),
        "available" => "Online", "unavailable" or "not-found" => "Offline",
        "article-sample" => I18n.Get("Sample confirmed", "ad8a369c80ae"), "article-missing" => I18n.Get("Articles missing", "46eb837fa5c0"),
        "authentication" or "invalid-credentials" or "account-needs-login" => I18n.Get("Login Required", "f239bbcb864b"),
        "password-required" => I18n.Get("Password Requirements", "dbfb162e6a40"), "access-denied" => I18n.Get("Access denied", "1919bc928bd0"),
        "rate-limited" => "Hoster-Limit", "timeout" => I18n.Get("Timeout", "fa5a417d68d3"), "waiting" => I18n.Get("Waiting for the route", "4d3bee04575e"),
        "not-a-file" => I18n.Get("Multiple files / no single file", "03907f3f6b24"), "provider-limit" => "Anbieterlimit",
        "premium-required" => I18n.Get("Premium Requirements", "79d1c4332ea5"), "temporarily-unavailable" => I18n.Get("Temporarily unavailable", "5a36f9496cb4"),
        "unsupported-hoster" => I18n.Get("Hosts not supported", "99cb9e42cac7"), "verification-required" => I18n.Get("Verification is required", "eef34bc2867f"),
        _ => I18n.Get("Not confirmed", "d70bfbb5e843")
    };
}
