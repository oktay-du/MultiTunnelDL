using MultiTunnelDL.Core;

internal sealed class WinMxWpnWindow : Form
{
    private const int MaxSearchTabs = 8;
    private sealed class FileSearch(ListView results)
    {
        public ListView Results { get; } = results;
        public string Term { get; set; } = "";
        public string ExpectedSha256 { get; set; } = "";
        public int Category { get; set; }
        public WinMxWpnHit[] Hits { get; set; } = [];
    }

    private readonly Engine engine;
    private readonly TextBox primary = MainWindow.Editor("");
    private readonly TextBox nickname = MainWindow.Editor("");
    private readonly CheckBox enabled = new() { Text = I18n.Get("WPN Activation", "d407de8d65dc"), AutoSize = true };
    private readonly Button caches = MainWindow.Button("Peer-Caches …");
    private readonly TextBox query = MainWindow.Editor("");
    private readonly TextBox expectedSha256 = MainWindow.Editor("");
    private readonly TextBox roomFilter = MainWindow.Editor("");
    private readonly ComboBox categories = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly Button save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"));
    private readonly Button check = MainWindow.Button(I18n.Get("Checking Primary", "a86c1ab08694"));
    private readonly Button search = MainWindow.Button(I18n.Get("Search", "dd097e77dd73"), true);
    private readonly Button download = MainWindow.Button(I18n.Get("Loading file …", "be8110be808e"));
    private readonly CheckBox useAlternates = new() { Text = I18n.Get("Trying substitute sources", "22c796ccb4cf"), AutoSize = true };
    private readonly Button loadRooms = MainWindow.Button(I18n.Get("Get the channel list", "892f0f01d51e"));
    private readonly Button openChat = MainWindow.Button(I18n.Get("Opening a room …", "cfc33c4992ba"));
    private readonly Button cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button verifyFile = MainWindow.Button(I18n.Get("Check the saved file", "72bc3c0c23d1"));
    private readonly TabControl fileSearchTabs = new() { Dock = DockStyle.Fill, AccessibleName = "WPN-Suchreiter" };
    private readonly Button newSearch = MainWindow.Button(I18n.Get("New search tab", "1e19c059f16a"));
    private readonly Button closeSearch = MainWindow.Button(I18n.Get("Close searchers", "b3e002275da6"));
    private FileSearch? CurrentSearch => fileSearchTabs.SelectedTab?.Tag as FileSearch;
    private bool restoringSearch;
    private readonly ListView history = Table((I18n.Get("End", "2ddcd606c872"), 143), (I18n.Get("Action", "a4ad259e71cb"), 110), ("Status", 109), (I18n.Get("Source", "0378894a522e"), 164), ("Route", 125), (I18n.Get("Result", "cd8e22cf7439"), 260));
    private WinMxWpnActivity[] shownHistory = [];
    private readonly ListView rooms = Table((I18n.Get("Channel", "fe59abe12ce9"), 280), (I18n.Get("Participants", "41573dcb0b6a"), 100), ("Limit", 80), (I18n.Get("Topic", "91e1f3ff65df"), 425));
    private WinMxWpnSettings settings;
    private WinMxWpnRoom[] listed = [];
    private CancellationTokenSource? operation;

    internal WinMxWpnWindow(Engine engine)
    {
        this.engine = engine;
        settings = engine.GetWinMxWpnSettings();
        ServicesWindow.Style(this, "WinMX WPN", new Size(910, 570));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(720, 430);

        enabled.Checked = settings.Enabled;
        primary.Text = settings.Primary;
        primary.PlaceholderText = I18n.Get("Known Primary · IPv4:Port", "48aefb52a8b9");
        primary.AccessibleName = "WPN-Primary";
        primary.Width = 230;
        nickname.Text = settings.Nickname;
        nickname.AccessibleName = "WPN-Nickname";
        nickname.Width = 128;
        query.PlaceholderText = I18n.Get("File name or search term", "bbb6f03911ca");
        query.AccessibleName = I18n.Get("WPN search term", "f7a6de5fa9ac");
        query.Width = 250;
        expectedSha256.PlaceholderText = I18n.Get("Expected SHA-256 (optional)", "f77a70af24dd");
        expectedSha256.AccessibleName = I18n.Get("Expected SHA-256 checksum", "53d1f4ffaab0");
        expectedSha256.Width = 245;
        roomFilter.PlaceholderText = I18n.Get("Filtering Name or Subject", "090e9977b18c");
        roomFilter.AccessibleName = I18n.Get("Filtering the channel list", "b9df0d0a5519");
        roomFilter.Width = 265;
        categories.AccessibleName = "WPN-Dateikategorie";
        categories.Items.AddRange([ContentCategories.All, .. ContentCategories.BuiltIn]);
        categories.SelectedIndex = 0;

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(Page(I18n.Get("Files", "09cce161bf4c"), fileSearchTabs, query, categories, search, newSearch, closeSearch, expectedSha256, useAlternates, download));
        AddFileSearchTab();
        tabs.TabPages.Add(Page(I18n.Get("Channels", "d459d5e6a2b8"), rooms, loadRooms, roomFilter, openChat));
        var historyPage = Page(I18n.Get("History", "5fd70311d1c0"), history, verifyFile);
        verifyFile.Click += async (_, _) => await VerifyHistoryFile();
        history.SelectedIndexChanged += (_, _) => RenderActions();
        tabs.TabPages.Add(historyPage);
        tabs.SelectedIndexChanged += (_, _) => { if (tabs.SelectedTab == historyPage) RenderHistory(engine.GetWinMxWpnStatus()); };
        history.DoubleClick += (_, _) => ShowHistoryEntry();
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        caches.Click+=async (_,_)=>{
            using var dialog=new LegacyDiscoveryWindow(engine,Engine.WinMxCacheRole);
            if(await SettingsNavigator.Edit(this,dialog)==DialogResult.OK && dialog.Selection is { } node)
            {
                primary.Text=node;
                status.Text=I18n.Get("Primary nodes are added to the form. Check and save before use.", "d147d760fb4d");
            }
        };
        layout.Controls.Add(Actions(enabled, primary, nickname, caches, save, check, cancel), 0, 0);
        layout.Controls.Add(tabs, 0, 1);
        layout.Controls.Add(status, 0, 2);
        status.MaximumSize = new Size(780, 0);
        Controls.Add(layout);

        enabled.CheckedChanged += (_, _) => RenderActions();
        primary.TextChanged += (_, _) => RenderActions();
        nickname.TextChanged += (_, _) => RenderActions();
        fileSearchTabs.SelectedIndexChanged += (_, _) => RestoreFileSearch();
        newSearch.Click += (_, _) => AddFileSearchTab();
        closeSearch.Click += (_, _) => CloseFileSearchTab();
        query.TextChanged += (_, _) => { if (!restoringSearch && CurrentSearch is { } view) view.Term = query.Text; };
        expectedSha256.TextChanged += (_, _) => { if (!restoringSearch && CurrentSearch is { } view) view.ExpectedSha256 = expectedSha256.Text; };
        categories.SelectedIndexChanged += (_, _) =>
        {
            if (restoringSearch || CurrentSearch is not { } view) return;
            view.Category = categories.SelectedIndex;
            RenderResults(view);
        };
        roomFilter.TextChanged += (_, _) => RenderRooms();
        var refresh = new System.Windows.Forms.Timer { Interval = 250 };
        refresh.Tick += (_, _) =>
        {
            if (operation is null && tabs.SelectedTab != historyPage) return;
            var current = engine.GetWinMxWpnStatus();
            if (operation is not null) RenderActivity(current);
            if (tabs.SelectedTab == historyPage) RenderHistory(current);
        };
        Shown += (_, _) => refresh.Start();
        Disposed += (_, _) => refresh.Dispose();
        FormClosing += (_, _) => operation?.Cancel();
        cancel.Click += (_, _) => operation?.Cancel();
        save.Click += (_, _) => SaveSettings();
        check.Click += async (_, _) => await Work(I18n.Get("Connects to the stored primary …", "ff09c05bfc63"), async token =>
        {
            var connection = await engine.CheckWinMxWpn(token);
            var route = engine.GetWinMxWpnStatus().Activity?.Route;
            return $"{connection.Primary} · Secondary registration as {connection.Nickname} Confirmed." +
                (route is null ? "" : $" · {route}");
        });
        search.Click += async (_, _) => await Work(I18n.Get("Searches about the stored primary …", "b1644575005e"), async token =>
        {
            if (fileSearchTabs.SelectedTab is not { Tag: FileSearch view } page) return I18n.Get("No searcher selected.", "7d2f1ef5da15");
            string term = view.Term.Trim();
            var hits = await engine.SearchWinMxWpn(term, token);
            if (!IsDisposed)
            {
                view.Hits = hits;
                view.ExpectedSha256 = "";
                page.Text = term.Length > 32 ? term[..32] + "…" : term;
                if (CurrentSearch == view) RestoreFileSearch();
                RenderResults(view);
            }
            return $"{hits.Length} WPN sources.";
        });
        loadRooms.Click += async (_, _) => await Work(I18n.Get("Retrieves channels from the stored primary …", "e66df7141285"), async token =>
        {
            var incoming = await engine.WinMxWpnRooms(token);
            if (!IsDisposed) { listed = incoming; RenderRooms(); }
            return $"{incoming.Length} WPN channels.";
        });
        download.Click += async (_, _) => await SaveSelectedFile();
        openChat.Click += (_, _) => OpenChat();
        rooms.DoubleClick += (_, _) => { if (openChat.Enabled) OpenChat(); };
        RenderActions();
    }

    private void SaveSettings()
    {
        try
        {
            var saved = engine.SetWinMxWpnSettings(enabled.Checked, primary.Text, nickname.Text);
            if (saved != settings)
            {
                settings = saved;
                foreach (TabPage page in fileSearchTabs.TabPages)
                {
                    if (page.Tag is not FileSearch view) continue;
                    view.Hits = [];
                    view.ExpectedSha256 = "";
                    RenderResults(view);
                }
                RestoreFileSearch();
                listed = [];
                RenderRooms();
            }
            primary.Text = saved.Primary;
            nickname.Text = saved.Nickname;
            status.Text = saved.Enabled ? I18n.Get("Primary and nicknames are stored.", "a8ffd119ea56") : I18n.Get("WPN is deactivated.", "39c1c546c1c0");
        }
        catch (Exception error) when (Showable(error)) { status.Text = I18n.Display(error.Message); }
        RenderActions();
    }

    private async Task SaveSelectedFile()
    {
        if (CurrentSearch is not { } view || view.Results.SelectedItems.Count != 1 ||
            view.Results.SelectedItems[0].Tag is not WinMxWpnHit hit) return;
        using var file = new SaveFileDialog { FileName = OpenNapWindow.DownloadFileName(hit.Name), OverwritePrompt = false };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        var hash = expectedSha256.Text.Trim();
        var group = view.Results.SelectedItems[0].Group;
        var alternates = useAlternates.Checked && group is not null && group.Items.Count > 1
            ? group.Items.Cast<ListViewItem>().Select(row => row.Tag).OfType<WinMxWpnHit>()
                .Where(other => other != hit).Take(7).ToArray() : [];
        await Work(I18n.Get("Checks the selected WPN file …", "4ff1de0d091b"), async token =>
        {
            var request = new WinMxWpnDownloadInput(hit, file.FileName, hash.Length == 0 ? null : hash, alternates);
            var reviewed = ConfirmDownload(this, engine, request);
            if (reviewed is null) return I18n.Get("Preview closed.", "747ce41dfb36");
            var result = await engine.DownloadWinMxWpn(reviewed, token);
            var checksum = result.ExpectedSha256Verified ? I18n.Get("SHA-256 tested", "8b7bb10ee4c0") : I18n.Get("MXHash has been tested", "133a97a0304c");
            return $"File stored · {result.Bytes:N0} Bytes · {checksum}" + (result.RouteId is null ? "" : $" · {result.RouteId}");
        });
    }

    internal static WinMxWpnDownloadInput? ConfirmDownload(IWin32Window owner, Engine engine, WinMxWpnDownloadInput request)
    {
        var preview = engine.PreviewWinMxWpnDownload(request);
        var details = new[] { preview.Destination, $"{preview.Bytes:N0} Bytes · {preview.Primary}",
            $"MXHash {preview.MxHash}", preview.ExpectedSha256 is { } sha ? $"SHA-256 {sha}" : I18n.Get("SHA-256 is calculated after the call.", "7daa009c8900"),
            "Quellreihenfolge", string.Join(" → ", preview.Sources.Select(source => source.Nickname)) };
        return MessageBox.Show(owner, string.Join(Environment.NewLine, details), "Loading the WinMX file?",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK ? request with { ExpectedRevision = preview.Revision } : null;
    }

    private void RenderActivity(WinMxWpnStatus current)
    {
        if (current.Activity is not { FinishedAt: null } active) return;
        string phase = active.Phase switch
        {
            "waiting-route" => I18n.Get("Wait for the protected route", "4a06c9ba2147"), "connecting-primary" => I18n.Get("Signs up with Primary", "113519a210b7"),
            "locating-peer" => I18n.Get("Ask the source at primary", "f1394db4c497"), "connecting-peer" => I18n.Get("Opens the connection to the source", "eb1376e2b664"),
            "negotiating-transfer" => I18n.Get("Asks for file size at the peer", "9f364c5b3a85"), "downloading" => I18n.Get("Loads file", "ce520694cbb4"), "verifying" => I18n.Get("Checks stored bytes", "cbb5a6514e23"),
            "publishing" => I18n.Get("Puts the checked file", "fcca676aa4bc"), "cancelling" => I18n.Get("Ends the process", "652b2ce74722"),
            _ => I18n.Get("Secondary connected", "52c631ee923b")
        };
        status.Text = string.Join(" · ", new[] { phase, active.Route, active.Peer,
            active.Total is long total ? $"{active.Bytes:N0} / {total:N0} Bytes" : null }.OfType<string>());
    }

    private void RenderHistory(WinMxWpnStatus current)
    {
        if (current.HistoryWriteFailed) status.Text = I18n.Get("The last WinMX operation could not be saved in the history.", "963738a92f8d");
        if (shownHistory.Select(item => item.Id).SequenceEqual(current.Recent.Select(item => item.Id))) return;
        shownHistory = current.Recent;
        string? selected = (history.SelectedItems.Count == 1 ? history.SelectedItems[0].Tag as WinMxWpnActivity : null)?.Id;
        history.BeginUpdate();
        try
        {
            history.Items.Clear();
            foreach (var entry in shownHistory)
            {
                string action = entry.Kind switch { "download" => I18n.Get("Loading file", "71420639ea53"), "search" => I18n.Get("Search", "a4f2922e2d95"), "rooms" => I18n.Get("Channels", "d459d5e6a2b8"), _ => I18n.Get("Sign-in", "32ddf6ae0bab") };
                string phase = entry.Phase switch
                { "finished" => "Finished", "cancelled" => "Canceled", "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"), _ => I18n.Get("Error", "f6cc01cb7edb") };
                string detail = entry.Download is { } download ? $"{entry.FileName} · {download.Bytes:N0} B" :
                    entry.ResultCount is int count ? $"{count:N0} Results" : entry.Detail ?? entry.FileName ?? "";
                var row = new ListViewItem([entry.FinishedAt?.ToLocalTime().ToString("g") ?? "", action, phase,
                    entry.Peer ?? entry.Primary, entry.Route ?? "—", detail]) { Tag = entry };
                history.Items.Add(row);
                row.Selected = selected == entry.Id;
            }
        }
        finally { history.EndUpdate(); }
    }

    private void ShowHistoryEntry()
    {
        if (history.SelectedItems.Count != 1 || history.SelectedItems[0].Tag is not WinMxWpnActivity entry) return;
        string[] lines = [.. new[] { $"Process {entry.Id}", entry.FileName, $"Primary {entry.Primary}", entry.Peer is null ? null : $"Peer {entry.Peer}",
            entry.Route, entry.Detail, entry.ReviewRevision is { } revision ? $"Preview {revision}" : null,
            entry.SearchOrigin is { } origin ? $"Search {origin.RunId} · Version {origin.Revision} · Hits {origin.HitIndex + 1} · Source {origin.SourceIndex + 1}" : null,
            entry.Download is { } download ? $"MXHash {download.MxHash}" : null,
            entry.Download is { } digest ? $"SHA-256 {digest.Sha256}" + (digest.ExpectedSha256Verified ? " · Compared with specifications" : " · Calculated") : null,
            entry.Download?.File }.OfType<string>()];
        if (entry.Download is null && entry.Verification is { } failed)
        {
            lines = [.. lines, $"Empfangener MXHash {failed.MxHash}", $"{I18n.Get("Expected MXHash", "57b317103311")} {failed.ExpectedMxHash}",
                $"{I18n.Get("Received SHA-256", "78f5db772e76")} {failed.Sha256}", .. (failed.ExpectedSha256 is { } expected ? new[] { $"Expected SHA-256 {expected}" } : [])];
        }
        lines = [.. lines, .. entry.Sources.Select(source =>
            $"{source.User} · {source.Peer ?? entry.Primary} · {source.Bytes:N0} Bytes" +
            (source.ReusedBytes > 0 ? $" · from position {source.ReusedBytes:N0}" : "") + $" · {(source.FailureCode ?? source.Outcome)}")];
        MessageBox.Show(this, string.Join(Environment.NewLine, lines), "WPN course", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task VerifyHistoryFile()
    {
        if (history.SelectedItems.Count != 1 || history.SelectedItems[0].Tag is not WinMxWpnActivity { Download: { } saved }) return;
        await Work(I18n.Get("Calculates the checksums of the stored file …", "beb3f0c8d753"), async token =>
        {
            var checkedFile = await Engine.VerifyWinMxWpnFile(new(saved.File, saved.MxHash, saved.Sha256), token);
            return checkedFile.Verification is { MxHashMatches: true, Sha256Matches: true }
                ? I18n.Get("The saved file matches the WinMX download document.", "404c38fd402f")
                : I18n.Get("The stored file deviates from the WinMX download document.", "4a317b856024");
        });
    }

    private async Task Work(string progress, Func<CancellationToken, Task<string>> action)
    {
        if (operation is not null) return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        status.Text = progress;
        RenderActions();
        try
        {
            string message = await action(cancellation.Token);
            if (!IsDisposed) status.Text = message;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { if (!IsDisposed) status.Text = I18n.Get("WPN process aborted.", "d6b7cf166489"); }
        catch (Exception error) when (Showable(error))
        { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        finally
        {
            operation = null;
            if (!IsDisposed) RenderActions();
        }
    }

    private void AddFileSearchTab()
    {
        if (operation is not null || fileSearchTabs.TabCount >= MaxSearchTabs) return;
        var results = Table((I18n.Get("File", "e9028a569297"), 290), (I18n.Get("Category", "52f2a87a419c"), 104), (I18n.Get("Size", "aedc3f80989a"), 105), (I18n.Get("Source", "0378894a522e"), 155), (I18n.Get("Upload status", "72b1894e3c81"), 180));
        results.SelectedIndexChanged += (_, _) => RenderActions();
        var page = new TabPage(I18n.Get("New search", "08e6df11d92c")) { Tag = new FileSearch(results) };
        page.Controls.Add(results);
        fileSearchTabs.TabPages.Add(page);
        fileSearchTabs.SelectedTab = page;
        RestoreFileSearch();
        query.Focus();
    }

    private void CloseFileSearchTab()
    {
        if (operation is not null || fileSearchTabs.TabCount < 2 || fileSearchTabs.SelectedTab is not { } page) return;
        fileSearchTabs.TabPages.Remove(page);
        page.Dispose();
        RestoreFileSearch();
    }

    private void RestoreFileSearch()
    {
        if (CurrentSearch is not { } view) return;
        restoringSearch = true;
        try
        {
            query.Text = view.Term;
            expectedSha256.Text = view.ExpectedSha256;
            categories.SelectedIndex = view.Category;
        }
        finally { restoringSearch = false; }
        RenderActions();
    }

    private void RenderResults(FileSearch view)
    {
        string? category = view.Category > 0 ? categories.Items[view.Category] as string : null;
        var results = view.Results;
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            results.Groups.Clear();
            foreach (var group in Engine.GroupWinMxWpnHits(view.Hits.Where(hit => ContentCategories.Matches(hit.Name, null, category))))
            {
                var section = new ListViewGroup($"{group.Name} · {group.Sources.Length} {I18n.Get("Sources", "c7860048458f")}");
                results.Groups.Add(section);
                foreach (var hit in group.Sources)
                    results.Items.Add(new ListViewItem([hit.Name, hit.Category, $"{hit.Size:N0} B", hit.Nickname, hit.Queue], section)
                    { Tag = hit });
            }
        }
        finally { results.EndUpdate(); }
        RenderActions();
    }

    private void RenderRooms()
    {
        string term = roomFilter.Text.Trim();
        rooms.BeginUpdate();
        try
        {
            rooms.Items.Clear();
            foreach (var room in listed.Where(item => item.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                item.Topic.Contains(term, StringComparison.OrdinalIgnoreCase)))
                rooms.Items.Add(new ListViewItem([room.Name, room.Users.ToString("N0"), room.Limit.ToString("N0"), room.Topic])
                { Tag = room });
        }
        finally { rooms.EndUpdate(); }
    }

    private void OpenChat()
    {
        string? selected = rooms.SelectedItems.Count == 1 && rooms.SelectedItems[0].Tag is WinMxWpnRoom room ? room.Name : null;
        using var window = new LegacyRoomWindow(engine, selected);
        window.ShowDialog(this);
    }

    private void RenderActions()
    {
        bool idle = operation is null;
        useAlternates.Enabled = idle && CurrentSearch is { Results.SelectedItems.Count: 1 } current &&
            current.Results.SelectedItems[0].Group is { Items.Count: > 1 };
        bool saved = enabled.Checked == settings.Enabled && primary.Text == settings.Primary && nickname.Text == settings.Nickname;
        caches.Enabled = save.Enabled = primary.Enabled = nickname.Enabled = enabled.Enabled = idle;
        search.Enabled = check.Enabled = loadRooms.Enabled = openChat.Enabled = idle && saved && settings.Enabled;
        download.Enabled = search.Enabled && CurrentSearch?.Results.SelectedItems.Count == 1;
        newSearch.Enabled = idle && fileSearchTabs.TabCount < MaxSearchTabs;
        closeSearch.Enabled = idle && fileSearchTabs.TabCount > 1;
        verifyFile.Enabled = idle && history.SelectedItems.Count == 1 && history.SelectedItems[0].Tag is WinMxWpnActivity { Download: not null };
        cancel.Enabled = !idle;
    }

    private static bool Showable(Exception error) => error is IOException or UnauthorizedAccessException or FormatException or
        ArgumentException or System.Net.Sockets.SocketException or OperationCanceledException;

    private static TabPage Page(string title, Control list, params Control[] controls)
    {
        var page = new TabPage(title);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(6) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(Actions(controls), 0, 0);
        layout.Controls.Add(list, 0, 1);
        page.Controls.Add(layout);
        return page;
    }

    private static FlowLayoutPanel Actions(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static ListView Table(params (string Title, int Width)[] columns)
    {
        var theme = DesktopAppearance.Current;
        var table = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            HideSelection = false, MultiSelect = false, BackColor = theme.Surface, ForeColor = theme.Text };
        foreach (var (title, width) in columns) table.Columns.Add(title, width);
        return table;
    }
}
