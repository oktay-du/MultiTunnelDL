using MultiTunnelDL.Core;

internal sealed class FastTrackNetworkWindow : Form
{
    private readonly CancellationTokenSource closing = new();
    private readonly ListView nodes = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        AccessibleName = I18n.Get("Nodes reported by the supernode", "94bb810b2805")
    };
    private readonly ListView results = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true,
        AccessibleName = "FastTrack-Dateitreffer"
    };

    internal FastTrackNetworkWindow(Engine engine)
    {
        ServicesWindow.Style(this, "KaZaA / FastTrack", new Size(960, 660));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(720, 540);
        var saved = engine.GetFastTrackSettings();
        var active = new CheckBox { Text = I18n.Get("Activate FastTrack", "060e796794bc"), Checked = saved.Enabled, AutoSize = true };
        var supernode = MainWindow.Editor(saved.Supernode);
        supernode.PlaceholderText = I18n.Get("Known FastTrack Supernode · IPv4:Port", "02240d970dc2");
        supernode.AccessibleName = "FastTrack-Supernode";
        supernode.MaxLength = 24;
        var nickname = MainWindow.Editor(saved.Nickname);
        nickname.AccessibleName = "FastTrack-Nickname";
        nickname.MaxLength = 32;
        var status = MainWindow.MakeLabel(engine.GetFastTrackStatus().Detail, DesktopAppearance.Current.Muted);
        status.Dock = DockStyle.Fill;
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var check = MainWindow.Button(I18n.Get("Testing Supernodes", "8ed89a581c76"));
        var chooseNode = MainWindow.Button(I18n.Get("Take over nodes", "2518e6c79bc0"));
        var links = MainWindow.Button(I18n.Get("KaZaA links and exports …", "315c0bed7775"));
        var tools = MainWindow.Toolbar();
        tools.WrapContents = true;
        tools.Controls.AddRange([save, check, chooseNode, links]);

        var setup = ServicesWindow.Grid(this, 6);
        for (int row = 0; row < 5; row++) setup.RowStyles[row] = new(SizeType.AutoSize);
        setup.RowStyles[5] = new(SizeType.Percent, 100);
        ServicesWindow.Row(setup, I18n.Get("Accessibility", "5184cdf332a9"), active, 0);
        ServicesWindow.Row(setup, "Supernode", supernode, 1);
        ServicesWindow.Row(setup, "Nickname", nickname, 2);
        setup.Controls.Add(tools, 1, 3);
        setup.Controls.Add(status, 1, 4);
        var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = I18n.Get("FastTrack Search and Nodes", "c9496594021a") };
        setup.Controls.Add(tabs, 0, 5);
        setup.SetColumnSpan(tabs, 2);
        var searchTab = new TabPage("Dateisuche");
        var nodeTab = new TabPage(I18n.Get("Reported nodes", "1cbd9f609538"));
        tabs.TabPages.AddRange([searchTab, nodeTab]);

        var term = MainWindow.Editor("");
        term.PlaceholderText = I18n.Get("Filename, FastTrack identifier or KaZaA link", "3dd1eb57cfa5");
        term.AccessibleName = "FastTrack-Sucheingabe";
        term.MaxLength = 4096;
        var category = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "FastTrack-Dateikategorie", Width = 110
        };
        category.Items.AddRange([I18n.Get("All files", "7ae5463e7848"), I18n.Get("Music", "8ff931605795"), "Video", I18n.Get("Images", "214feaf164d4"), I18n.Get("Documents", "36f250abd259"), "Programme"]);
        string[] realms = ["all", "audio", "video", "images", "documents", "software"];
        category.SelectedIndex = 0;
        var search = MainWindow.Button(I18n.Get("Search", "dd097e77dd73"), true);
        var locate = MainWindow.Button(I18n.Get("Search by identifier", "98a9f586e0a7"));
        var enqueue = MainWindow.Button(I18n.Get("To the left-handed", "e72e697fa5e5"));
        var searchTools = MainWindow.Toolbar();
        searchTools.WrapContents = true;
        searchTools.Controls.AddRange([category, search, locate, enqueue]);
        var searchLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(6) };
        searchLayout.RowStyles.Add(new(SizeType.AutoSize));
        searchLayout.RowStyles.Add(new(SizeType.AutoSize));
        searchLayout.RowStyles.Add(new(SizeType.Percent, 100));
        searchLayout.Controls.Add(term, 0, 0);
        searchLayout.Controls.Add(searchTools, 0, 1);
        searchLayout.Controls.Add(results, 0, 2);
        searchTab.Controls.Add(searchLayout);
        foreach (var column in new[] { (I18n.Get("File", "e9028a569297"), 305), (I18n.Get("Size", "aedc3f80989a"), 105), (I18n.Get("Reported TCP source", "ad5b35cd7e53"), 160),
            (I18n.Get("Fast Track identifier", "3d607f71de4a"), 325), (I18n.Get("Title", "abcafc82daaf"), 190), ("Language", 105), (I18n.Get("Category", "52f2a87a419c"), 160) })
            results.Columns.Add(column.Item1, column.Item2);
        foreach (var column in new[] { (I18n.Get("Address", "79e5cf20de0b"), 160), (I18n.Get("Reported by", "5af592d93fc7"), 160), (I18n.Get("Age (minutes)", "db920d41fe1b"), 130), ("Last (%)", 100) })
            nodes.Columns.Add(column.Item1, column.Item2);
        nodeTab.Controls.Add(nodes);
        bool busy = false;

        save.Click += (_, _) =>
        {
            try
            {
                var previous = saved;
                saved = engine.SetFastTrackSettings(active.Checked, supernode.Text, nickname.Text);
                supernode.Text = saved.Supernode;
                nickname.Text = saved.Nickname;
                if (saved != previous)
                {
                    nodes.Items.Clear();
                    results.Items.Clear();
                }
                status.Text = engine.GetFastTrackStatus().Detail;
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
            { status.Text = I18n.Display(error.Message); }
            Render();
        };
        check.Click += async (_, _) => await Run(async token =>
        {
            var receipt = await engine.CheckFastTrack(token);
            if (IsDisposed) return;
            ShowNodes(receipt);
            status.Text = $"{receipt.Endpoint} · {receipt.Network} · {receipt.Route} · " +
                (receipt.Pong ? I18n.Get("Pong received", "71c4338006d2") : I18n.Get("Handshake confirmed", "9196b06739eb"));
            if (nodes.Items.Count > 0) tabs.SelectedTab = nodeTab;
        });
        chooseNode.Click += (_, _) =>
        {
            if (nodes.SelectedItems.Count == 1 && nodes.SelectedItems[0].Tag is string endpoint)
                supernode.Text = endpoint;
        };
        search.Click += async (_, _) => await SearchFiles(false);
        locate.Click += async (_, _) => await SearchFiles(true);
        enqueue.Click += async (_, _) =>
        {
            var hits = results.SelectedItems.Cast<ListViewItem>().Select(row => row.Tag).OfType<SearchHit>()
                .DistinctBy(hit => hit.Link, StringComparer.Ordinal).ToArray();
            if (hits.Length == 0) return;
            await Stage(async token => (await Task.WhenAll(hits.Select(hit => engine.PrepareSearchHit(hit, token))))
                .SelectMany(drafts => drafts).ToArray());
        };
        links.Click += async (_, _) =>
        {
            using var preview = new FastTrackLinksWindow();
            if (preview.ShowDialog(this) == DialogResult.OK && preview.SelectedDownloads.Length > 0)
                await Stage(token => engine.PrepareDownloads(preview.SelectedDownloads, token));
        };

        active.CheckedChanged += (_, _) => Render();
        supernode.TextChanged += (_, _) => Render();
        nickname.TextChanged += (_, _) => Render();
        term.TextChanged += (_, _) => Render();
        nodes.SelectedIndexChanged += (_, _) => Render();
        results.SelectedIndexChanged += (_, _) => Render();
        FormClosing += (_, _) => closing.Cancel();
        Render();

        void Render()
        {
            bool unchanged = active.Checked == saved.Enabled && supernode.Text == saved.Supernode && nickname.Text == saved.Nickname;
            active.Enabled = supernode.Enabled = nickname.Enabled = !busy;
            save.Enabled = !busy && !unchanged;
            check.Enabled = !busy && unchanged && saved.Enabled && saved.Supernode.Length > 0;
            search.Enabled = locate.Enabled = check.Enabled && !string.IsNullOrWhiteSpace(term.Text);
            chooseNode.Enabled = !busy && nodes.SelectedItems.Count == 1;
            enqueue.Enabled = !busy && results.SelectedItems.Count > 0;
            links.Enabled = !busy;
        }

        async Task SearchFiles(bool byIdentity)
        {
            string query = term.Text;
            string realm = realms[category.SelectedIndex];
            results.Items.Clear();
            await Run(async token =>
            {
                var report = byIdentity ? await engine.LocateFastTrack(query, token) : await engine.SearchFastTrack(query, realm, token);
                if (IsDisposed) return;
                ShowNodes(report.Connection);
                results.BeginUpdate();
                try
                {
                    foreach (var file in report.Files)
                    {
                        var hit = Engine.DescribeFastTrackHit(file);
                        results.Items.Add(new ListViewItem([file.Name, $"{file.Size:N0}", file.Endpoint ?? "—",
                            file.Hash, file.Title ?? "", file.Language ?? "", hit.Category]) { Tag = hit });
                    }
                }
                finally { results.EndUpdate(); }
                status.Text = $"{report.Files.Length} {I18n.Get("Hits ·", "08da347d3217")} {report.Detail}";
            });
        }

        async Task Stage(Func<CancellationToken, Task<DownloadDraft[]>> prepare)
        {
            await Run(async token =>
            {
                var drafts = await prepare(token);
                if (IsDisposed) return;
                using var intake = new DownloadIntakeWindow(engine, drafts);
                intake.ShowDialog(this);
                if (!IsDisposed) status.Text = engine.GetFastTrackStatus().Detail;
            }, I18n.Get("Prepare the leftist …", "e60d39d67da6"));
        }

        async Task Run(Func<CancellationToken, Task> work, string message = "Connected via the protected FastTrack route …")
        {
            if (busy) return;
            busy = true;
            status.Text = message;
            Render();
            try { await work(closing.Token); }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or
                OperationCanceledException or FormatException or UnauthorizedAccessException)
            {
                if (!IsDisposed) status.Text = error is OperationCanceledException ? I18n.Get("FastTrack operation terminated or time limit reached.", "22b18b205e2a") : error.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) Render();
            }
        }
    }

    private void ShowNodes(FastTrackConnection receipt)
    {
        nodes.Items.Clear();
        foreach (var node in receipt.ReportedNodes ?? [])
            nodes.Items.Add(new ListViewItem([node.Endpoint, node.ReportedBy, $"{node.MinutesAgo}", $"{node.LoadPercent}"]) { Tag = node.Endpoint });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) closing.Dispose();
        base.Dispose(disposing);
    }
}
