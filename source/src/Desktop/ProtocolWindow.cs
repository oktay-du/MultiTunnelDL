using MultiTunnelDL.Core;

internal sealed class ProtocolWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 800 };

    public ProtocolWindow(Engine engine, string first = "Transfers", bool inline = false, string? inlineSection = null, Control? following = null)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Protocols", "49e4937debbc"), new Size(750, 565));
        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new(14, 5) };
        Controls.Add(tabs);
        var settings = engine.GetSettings();

        var transfers = Page(tabs, I18n.Get("Transfers", "bf8c75399f58"), 5);
        var http = Page(tabs, "HTTP", 22);
        var resume = new CheckBox { Checked = settings.HttpResume, Text = I18n.Get("Continue with verified HTTP range and ETag", "1c8f65bf101d"), AutoSize = true };
        var accounts = new CheckBox { Checked = settings.AutoAccounts, Text = I18n.Get("Selecting suitable accounts automatically from the account list", "8917df846472"), AutoSize = true };
        var speed = new NumericUpDown { Maximum = 100000, Minimum = 0, Value = settings.SlowKiB, Width = 100 };
        var httpConnections = new NumericUpDown { Minimum = 1, Maximum = 8, Value = Math.Clamp(settings.HttpConnections, 1, 8),
            Width = 100, AccessibleName = I18n.Get("Maximum HTTP connections per file", "186be1437486") };
        var downloadLimit = new NumericUpDown { Maximum = 1000000, Minimum = 0, Value = settings.DownloadLimitKiB, Width = 115 };
        var hlsHeight = new NumericUpDown { Maximum = 8640, Minimum = 0, Value = settings.HlsMaximumHeight, Width = 115,
            AccessibleName = I18n.Get("Preferred maximum HLS/DASH resolution, 0 for best quality", "d57be79a51ca") };
        var hlsRetries = new NumericUpDown { Maximum = 10, Minimum = 0, Value = settings.HlsSegmentRetries, Width = 115 };
        var hlsConnections = new NumericUpDown { Minimum = 1, Maximum = 8, Value = Math.Clamp(settings.HlsConnections, 1, 8),
            Width = 115, AccessibleName = I18n.Get("Parallel HLS connections", "5395fa029a75") };
        var hlsLive = new NumericUpDown { Maximum = 1440, Minimum = 0, Value = settings.HlsLiveMinutes, Width = 115,
            AccessibleName = I18n.Get("HLS live recording time in minutes. Zero deactivates the recording.", "f125acf5ab86") };
        var agent = MainWindow.Editor(settings.HttpDownloadUserAgent);
        agent.PlaceholderText = I18n.Get("Empty = Standard for MultiTunnelDL", "8b3ba9ca29e7");
        var headers = MainWindow.Editor((settings.HttpDownloadHeaders ?? "").ReplaceLineEndings(), true);
        headers.AccessibleName = I18n.Get("Additional download headers per origin", "92eb8390d707");
        var ffmpeg = MainWindow.Editor(settings.HlsFfmpegPath ?? "");
        ffmpeg.Width = 260;
        ffmpeg.Dock = DockStyle.None;
        ffmpeg.PlaceholderText = I18n.Get("Path to ffmpeg.exe", "fb5ba10e64b2");
        var browseFfmpeg = MainWindow.Button(I18n.Get("Search …", "738a8ca5ba3a"));
        browseFfmpeg.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "FFmpeg|ffmpeg.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) ffmpeg.Text = dialog.FileName;
        };
        var ffmpegRow = MainWindow.Toolbar();
        ffmpegRow.Controls.AddRange([ffmpeg, browseFfmpeg]);
        var serverTime = new CheckBox { Checked = settings.HttpUseServerFileTime, AutoSize = true,
            Text = I18n.Get("Adopt HTTP Last-Modified for timestamps of the file", "a445dcc5c112") };
        var collision = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        string[] outcomes = ["rename", "ask", "skip"];
        collision.Items.AddRange([I18n.Get("Rename", "83e07ed1f359"), I18n.Get("Demands", "77684c335bf8"), I18n.Get("Skip the line", "8e463fdd540e")]);
        collision.SelectedIndex = Math.Max(0, Array.IndexOf(outcomes, settings.FileCollision));
        ServicesWindow.Row(http, I18n.Get("Resumption of restitution", "85d3107e2e05"), resume, 0);
        ServicesWindow.Row(http, I18n.Get("Account Rules", "b44585f216ea"), accounts, 1);
        ServicesWindow.Row(http, "Mindesttempo (KiB/s)", speed, 2);
        var budgets = MainWindow.Button(I18n.Get("Allocate bandwidth …", "ce33bf680f20"));
        budgets.Click += (_, _) =>
        {
            var before = engine.DownloadLimitKiB();
            if(MainWindow.OpenSection(this,I18n.Get("Allocate bandwidth", "a38223225607"))){
                void OnReturn(object? sender,EventArgs args){
                    if(!Visible)return;
                    VisibleChanged-=OnReturn;
                    int current=engine.DownloadLimitKiB();
                    if(current!=before)downloadLimit.Value=current;
                }
                VisibleChanged+=OnReturn;
                return;
            }
            using var window = new BandwidthWindow(engine);
            window.ShowDialog(FindForm());
            int after = engine.DownloadLimitKiB();
            if (after != before) downloadLimit.Value = after;
        };
        var budgetBar = MainWindow.Toolbar();
        budgetBar.WrapContents = true;
        budgetBar.Controls.AddRange([downloadLimit, budgets]);
        ServicesWindow.Row(transfers, "Downloadlimit (KiB/s)", budgetBar, 0);
        Note(transfers, 1, I18n.Get("Applies together to HTTP, HLS, DASH, FTP, BitTorrent and native Usenet. 0 cancels the limit.", "8a3895a61275"));
        ServicesWindow.Row(transfers, I18n.Get("For the same file name", "6d69e586b36d"), collision, 2);
        ServicesWindow.Row(transfers, I18n.Get("Pre-filling", "35ae21537b11"), AppPresetMenu.Create(("DownloadLimitKiB",downloadLimit),
            ("FileCollision",collision)),3);
        SaveAt(transfers, 4, () =>
        {
            var value = engine.GetSettings();
            value.DownloadLimitKiB = (int)downloadLimit.Value;
            value.FileCollision = outcomes[collision.SelectedIndex];
            engine.Configure(value);
        });
        ServicesWindow.Row(http, I18n.Get("HLS/DASH resolution (px)", "9be17164bf33"), hlsHeight, 3);
        ServicesWindow.Row(http, "HLS-/DASH-Segmentversuche", hlsRetries, 4);
        ServicesWindow.Row(http, I18n.Get("HLS Live · Minutes (0 = off)", "3cde06d8ec93"), hlsLive, 5);
        ServicesWindow.Row(http, "HTTP-User-Agent", agent, 6);
        ServicesWindow.Row(http, I18n.Get("Server time", "c7791011edaf"), serverTime, 7);
        ServicesWindow.Row(http, I18n.Get("Connections per file", "f4bc60ee077d"), httpConnections, 8);
        http.RowStyles[9] = new RowStyle(SizeType.Absolute, 56);
        Note(http, 9, I18n.Get("Multiple connections are available for large enough files with confirmed byte ranges and stable ETag.", "6b31a46c6526"));
        ServicesWindow.Row(http, I18n.Get("HLS connections", "1a2df64ab798"), hlsConnections, 10);
        http.RowStyles[11] = new RowStyle(SizeType.Absolute, 54);
        Note(http, 11, I18n.Get("Parallel connections apply to unencrypted HLS recordings, and live streams and encrypted segments load in turn.", "a0ad8e96c054"));
        http.RowStyles[12] = new RowStyle(SizeType.Absolute, 88);
        ServicesWindow.Row(http, I18n.Get("Headers per origin", "182ed7ed7561"), headers, 12);
        http.RowStyles[13] = new RowStyle(SizeType.Absolute, 60);
        Note(http, 13, "One rule per line, e.g. https://download.example Accept-Language: de-DE. HTTP, HLS and DASH support Accept, Accept-Language, Referer and Origin.");
        ServicesWindow.Row(http, I18n.Get("HLS/DASH · Image and Sound", "c2269bd7007f"), ffmpegRow, 14);
        http.RowStyles[15] = new RowStyle(SizeType.Absolute, 55);
        Note(http, 15, I18n.Get("FFmpeg stores separate image and sound tracks as MKV. For live streams, the provider needs a common programming time for both tracks.", "6c9244838633"));
        var exceptions = MainWindow.Editor((settings.HttpCertificateExceptionOrigins ?? "").ReplaceLineEndings(), true);
        exceptions.AccessibleName = I18n.Get("HTTPS targets for certificate exceptions", "120dabbb02fb");
        exceptions.PlaceholderText = "https://dateien.example:8443";
        var ignoreCertificates = new CheckBox { Text = I18n.Get("Ignore SSL Certificates for These Goals", "58b3a23802f3"), AutoSize = true,
            Checked = !string.IsNullOrWhiteSpace(exceptions.Text) };
        exceptions.Enabled = ignoreCertificates.Checked;
        ignoreCertificates.CheckedChanged += (_,_) => exceptions.Enabled = ignoreCertificates.Checked;
        ServicesWindow.Row(http, "Zertifikatsausnahmen", ignoreCertificates, 16);
        http.RowStyles[17] = new RowStyle(SizeType.Absolute, 72);
        ServicesWindow.Row(http, I18n.Get("HTTPS target per line", "ac5c6c702569"), exceptions, 17);
        http.RowStyles[18] = new RowStyle(SizeType.Absolute, 110);
        Note(http, 18, I18n.Get("Warning! Without certificate and hostname verification, third parties can exchange a file. Only for anonymous HTTPS files without URL parameters. No accounts, plugins or forwards. Applies from the next retrieval. Turn off and save the list.", "b32ed1590db8"));
        ServicesWindow.Row(http, I18n.Get("Pre-filling", "35ae21537b11"), AppPresetMenu.Create(("HttpConnections",httpConnections),
            ("HttpUseServerFileTime",serverTime),("HttpResume",resume)),19);
        SaveAt(http, 20, () =>
        {
            var value = engine.GetSettings();
            if (ignoreCertificates.Checked && string.IsNullOrWhiteSpace(exceptions.Text))
                throw new FormatException(I18n.Get("Enter at least one exact HTTPS target.", "98b8e4328698"));
            value.HttpCertificateExceptionOrigins = ignoreCertificates.Checked ? exceptions.Text : "";
            value.HttpResume = resume.Checked;
            value.AutoAccounts = accounts.Checked;
            value.SlowKiB = (int)speed.Value;
            value.HlsMaximumHeight = (int)hlsHeight.Value;
            value.HlsSegmentRetries = (int)hlsRetries.Value;
            value.HlsConnections = (int)hlsConnections.Value;
            value.HlsLiveMinutes = (int)hlsLive.Value;
            value.HlsFfmpegPath = ffmpeg.Text;
            value.HttpDownloadUserAgent = agent.Text;
            value.HttpDownloadHeaders = headers.Text;
            value.HttpUseServerFileTime = serverTime.Checked;
            value.HttpConnections = (int)httpConnections.Value;
            engine.Configure(value);
            if (!ignoreCertificates.Checked) exceptions.Clear();
        });
        ServicesWindow.Row(http, I18n.Get("Windows connection", "4158efd879b7"), RouteControls.DirectCheckBox(engine, "http"), 21);

        var torrents = Page(tabs, "Torrent", 19);
        torrents.RowStyles[1] = new RowStyle(SizeType.Absolute, 54);
        torrents.RowStyles[6] = new RowStyle(SizeType.Absolute, 125);
        var peers = new NumericUpDown { Minimum = 1, Maximum = 80, Value = settings.TorrentPeers, Width = 100 };
        var blocks = new NumericUpDown { Minimum = 1, Maximum = 32, Value = settings.TorrentRequestWindow, Width = 100 };
        var seedMinutes = new NumericUpDown { Minimum = 0, Maximum = 1440, Value = settings.TorrentAutoSeedMinutes, Width = 80,
            AccessibleName = I18n.Get("Automatic seeding in minutes", "feca18df2160") };
        var seedUpload = new NumericUpDown { Minimum = 1, Maximum = 100000, Value = settings.TorrentAutoSeedUploadKiB, Width = 95,
            AccessibleName = I18n.Get("Upload limit for automatic seeding in KiB/s", "399d15fc2ece") };
        var seedRatio = new NumericUpDown { Minimum = 0, Maximum = 10000, Value = settings.TorrentAutoSeedRatioPercent, Width = 70,
            AccessibleName = I18n.Get("Upload target for automatic seeding in percent", "751406c74637") };
        var torrentWarp = new CheckBox { Text = I18n.Get("Allow WARP profiles and chains with WARP", "3f9715f9af82"), AutoSize = true, Checked = settings.TorrentAllowWarp };
        var torrentPsiphon = new CheckBox { Text = I18n.Get("Allow psiphon profiles and chains with psiphon", "b78a75b33018"), AutoSize = true, Checked = settings.TorrentAllowPsiphon };
        var dht = new CheckBox { Text = I18n.Get("Finding Public Peers About DHT", "d52326e682a4"), AutoSize = true, Checked = settings.TorrentDht };
        var peerExchange = new CheckBox { Text = I18n.Get("Exchange public peers via PEX", "0e498be8f83c"), AutoSize = true, Checked = settings.TorrentPeerExchange };
        var utp = new CheckBox { Text = I18n.Get("Use outgoing μTP as an escape link", "ab24422e1fe5"), AutoSize = true, Checked = settings.TorrentUtp };
        var sustainDht = new CheckBox { Text = I18n.Get("Refresh DHT nodes on a protected app route", "172c95216327"), AutoSize = true,
            Checked = settings.TorrentDhtMaintenance };
        var udpTrackers = new CheckBox { Text = I18n.Get("Use UDP trackers", "19b2280715fd"), AutoSize = true, Checked = settings.TorrentUdpTrackers };
        var extraTrackers = new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
            Lines = settings.TorrentExtraTrackers ?? [], AccessibleName = I18n.Get("Additional public tracker URLs, one per line", "867bde6a8604")
        };
        ServicesWindow.Row(torrents, I18n.Get("Peer limit per order", "19a11210e1dd"), peers, 0);
        Note(torrents, 1, I18n.Get("DHT and UDP trackers need a UDP-enabled route. Psiphon alone supports TCP trackers.", "a46556e14973"));
        ServicesWindow.Row(torrents, "WARP", torrentWarp, 2);
        ServicesWindow.Row(torrents, "Psiphon", torrentPsiphon, 3);
        var discoveryOptions = MainWindow.Toolbar();
        discoveryOptions.Controls.AddRange([dht, peerExchange]);
        ServicesWindow.Row(torrents, I18n.Get("Peer search", "50cdb01a71b0"), discoveryOptions, 4);
        var trackerTools = MainWindow.Toolbar();
        var feeds = MainWindow.Button(I18n.Get("Tracker sources …", "5b4ff697e3dc"));
        var saved = MainWindow.Button(I18n.Get("Saved trackers …", "65b2828dc680"));
        trackerTools.Controls.Add(udpTrackers);
        if (!inline || inlineSection != "Torrent") trackerTools.Controls.Add(feeds);
        trackerTools.Controls.Add(saved);
        ServicesWindow.Row(torrents, "Tracker", trackerTools, 5);
        feeds.Click += (_, _) =>
        {
            if(MainWindow.OpenSection(this,"Tracker"))return;
            using var dialog = new TorrentTrackerSourcesWindow(engine);
            dialog.ShowDialog(this);
        };
        saved.Click+=(_,_)=>{
            if(MainWindow.OpenSection(this,I18n.Get("Saved trackers", "f4876da28a5f")))return;
            using var library=TorrentTrackerSourcesWindow.Library(engine);
            library.ShowDialog(this);
        };
        ServicesWindow.Row(torrents, I18n.Get("Public additional trackers", "12607f7959f1"), extraTrackers, 6);
        ServicesWindow.Row(torrents, I18n.Get("Parallel block requests", "6e317f61b7e5"), blocks, 7);
        ServicesWindow.Row(torrents, I18n.Get("DHT in the background", "f56e477ab139"), sustainDht, 8);
        var seedOptions = MainWindow.Toolbar();
        seedOptions.Controls.AddRange([seedMinutes, MainWindow.MakeLabel(I18n.Get("Min · 0 = from", "d81824ecd772"), Color.Silver), seedUpload,
            MainWindow.MakeLabel("KiB/s", Color.Silver), seedRatio, MainWindow.MakeLabel(I18n.Get("% · 0 = without target", "b11733be6ffb"), Color.Silver)]);
        ServicesWindow.Row(torrents, I18n.Get("Automatic seeding", "84a3dd636dea"), seedOptions, 9);
        var incoming = new CheckBox { Text = I18n.Get("Allow public SOCKS5 BIND input for seeding", "f6df90d70f83"), AutoSize = true,
            Checked = settings.TorrentIncomingPeers };
        var receivingRoutes = engine.BrowserRoutes().Where(route => !route.Id.StartsWith("tor-", StringComparison.Ordinal)).ToList();
        receivingRoutes.Insert(0, new("", I18n.Get("All suitable torrent routes", "9b9831bc584e")));
        if (settings.TorrentIncomingRoute is { Length: > 0 } savedRoute && !receivingRoutes.Any(route => route.Id == savedRoute))
            receivingRoutes.Add(new(savedRoute, I18n.Get("Saved route currently not available", "4b2562729fdb")));
        var receivingRoute = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            BindingContext = new(), DisplayMember = nameof(RouteServiceChoice.Name), DataSource = receivingRoutes, Enabled = incoming.Checked };
        receivingRoute.SelectedIndex = Math.Max(0, receivingRoutes.FindIndex(route => route.Id == settings.TorrentIncomingRoute));
        incoming.CheckedChanged += (_, _) => receivingRoute.Enabled = incoming.Checked;
        ServicesWindow.Row(torrents, I18n.Get("Incoming peers", "9403ddc807bb"), incoming, 10);
        ServicesWindow.Row(torrents, "Empfangsroute", receivingRoute, 11);
        ServicesWindow.Row(torrents, I18n.Get("μTP (experimental)", "bc59fd8b2bcc"), utp, 12);
        torrents.RowStyles[13] = new RowStyle(SizeType.Absolute, 54);
        Note(torrents, 13, I18n.Get("μTP is only attempted after a failed TCP setup on a protected UDP route.", "3db092aba7a8"));
        ServicesWindow.Row(torrents, I18n.Get("Pre-filling", "35ae21537b11"), AppPresetMenu.Create(("TorrentDht",dht),
            ("TorrentPeerExchange",peerExchange),("TorrentAutoSeedRatioPercent",seedRatio)),14);
        SaveAt(torrents, 15, () =>
        {
            var value = engine.GetSettings();
            value.TorrentPeers = (int)peers.Value;
            value.TorrentRequestWindow = (int)blocks.Value;
            value.TorrentAutoSeedMinutes = (int)seedMinutes.Value;
            value.TorrentAutoSeedUploadKiB = (int)seedUpload.Value;
            value.TorrentAutoSeedRatioPercent = (int)seedRatio.Value;
            value.TorrentIncomingPeers = incoming.Checked;
            value.TorrentIncomingRoute = ((RouteServiceChoice)receivingRoute.SelectedItem!).Id;
            value.TorrentAllowWarp = torrentWarp.Checked;
            value.TorrentAllowPsiphon = torrentPsiphon.Checked;
            value.TorrentDht = dht.Checked;
            value.TorrentPeerExchange = peerExchange.Checked;
            value.TorrentUtp = utp.Checked;
            value.TorrentDhtMaintenance = sustainDht.Checked;
            value.TorrentUdpTrackers = udpTrackers.Checked;
            value.TorrentExtraTrackers = extraTrackers.Lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
            engine.Configure(value);
        });
        ServicesWindow.Row(torrents, I18n.Get("Windows connection", "4158efd879b7"), RouteControls.DirectCheckBox(engine, "torrent"), 16);
        var profileImport = MainWindow.Button(I18n.Get("Import Vuze/BiglyBT profile …", "3a0a05ed8433"));
        ServicesWindow.Row(torrents, "Profilimport", profileImport, 17);
        var azureusDht = MainWindow.Button(I18n.Get("Azureus/BiglyBT DHT opens …", "a37a43b9818b"));
        ServicesWindow.Row(torrents, I18n.Get("Other DHT networks", "b8b2e6b14c6d"), azureusDht, 18);
        azureusDht.Click += (_, _) =>
        {
            if(MainWindow.OpenSection(this,"Azureus-DHT"))return;
            using var window = new AzureusDhtWindow(engine);
            window.ShowDialog(this);
        };
        profileImport.Click += (_, _) =>
        {
            if(MainWindow.OpenSection(this,I18n.Get("Vuze and BiglyBT", "932561ce9187")))return;
            using var window = new BiglyBtProfileWindow(engine);
            window.ShowDialog(this);
        };

        var usenet = Page(tabs, "NZB", 7);
        var nzbTab = (TabPage)usenet.Parent!;
        var nzbContent = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        nzbContent.ColumnStyles.Add(new(SizeType.Percent, 100));
        nzbTab.Controls.Add(nzbContent);
        nzbContent.Controls.Add(new UsenetSettingsPanel(engine));
        nzbContent.Controls.Add(usenet);
        const string askClient = "Ask about external sending";
        const string autoClient = "Prefer the installed client";
        var defaultClient = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        defaultClient.FormattingEnabled = true;
        defaultClient.Format += (_, e) => { if (e.ListItem is string name) e.Value = Engine.NzbClientLabel(name); };
        void RefreshNzbClients(string selection)
        {
            defaultClient.Items.Clear();
            defaultClient.Items.AddRange(new[] { askClient, autoClient, Engine.VpnNzbGet, Engine.VpnSabnzbd }
                .Concat(engine.ListServices().Where(service => service.Kind is "sabnzbd" or "nzbget").Select(service => service.Name))
                .Concat(engine.Accounts().Where(account => account.Category == "Usenet").Select(account => account.Name)).Distinct().ToArray());
            defaultClient.SelectedItem = selection == Engine.AutoNzbClient ? autoClient : selection;
            if (defaultClient.SelectedIndex < 0) defaultClient.SelectedIndex = 0;
        }
        RefreshNzbClients(settings.DefaultNzbClient);
        var connect = MainWindow.Button(I18n.Get("Connecting the client …", "05cf2f1f047d"));
        connect.Anchor = AnchorStyles.Left;
        connect.Click += (_, _) =>
        {
            if (NzbClientSetup.Connect(this, engine)) RefreshNzbClients(defaultClient.SelectedItem as string ?? "");
        };
        var par2Repair = new CheckBox { AutoSize = true, Checked = settings.UsenetPar2Repair, Text = I18n.Get("Repairing Missing or Damaged Items with PAR2", "e7cf04c63463") };
        ServicesWindow.Row(usenet, I18n.Get("External transfer", "e2e117b746f3"), defaultClient, 0);
        ServicesWindow.Row(usenet, I18n.Get("Optional clients", "f7587b992e92"), connect, 1);
        Note(usenet, 2, I18n.Get("The internal download remains standard. The VPN bridge requires the installed client.", "88871c207b46"));
        ServicesWindow.Row(usenet, I18n.Get("Automatic PAR2 repair", "445b5c4dd55f"), par2Repair, 3);
        ServicesWindow.Row(usenet, I18n.Get("Windows connection", "4158efd879b7"), RouteControls.DirectCheckBox(engine, "nzb"), 4);
        ServicesWindow.Row(usenet,I18n.Get("Pre-filling", "35ae21537b11"),AppPresetMenu.Create(("UsenetPar2Repair",par2Repair)),5);
        SaveAt(usenet, 6, () =>
        {
            var value = engine.GetSettings();
            value.DefaultNzbClient = defaultClient.SelectedIndex switch
            {
                1 => Engine.AutoNzbClient,
                > 1 => (string)defaultClient.SelectedItem!,
                _ => ""
            };
            value.UsenetPar2Repair = par2Repair.Checked;
            engine.Configure(value);
        });
        usenet.Height = usenet.Padding.Vertical + (int)usenet.RowStyles.Cast<RowStyle>().Sum(row => row.Height);

        if (!inline || inlineSection is null or "Tor") TorPage(tabs);
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Text == first) ?? tabs.TabPages[0];
        foreach (TabPage page in tabs.TabPages)
            if (page.Controls.OfType<TableLayoutPanel>().SingleOrDefault() is { AutoSize: false } section)
                section.Height = section.Padding.Vertical + (int)section.RowStyles.Cast<RowStyle>().Sum(row => row.Height);
        if (inline)
        {
            var content = ScrollableSettings.Flatten(tabs, "", sections: inlineSection is null ? null : [inlineSection]);
            if (following is not null) content.Controls[0].Controls.Add(following);
            Controls.Add(content);
            tabs.Dispose();
        }
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => { timer.Dispose(); lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void TorPage(TabControl tabs)
    {
        var grid = Page(tabs, "Tor", 15);
        grid.AutoScroll = true;
        grid.RowStyles[0] = new RowStyle(SizeType.Absolute, 56);
        grid.RowStyles[1] = new RowStyle(SizeType.Absolute, 45);
        grid.RowStyles[5] = new RowStyle(SizeType.Absolute, 100);
        grid.RowStyles[7] = new RowStyle(SizeType.Absolute, 45);
        var state = engine.TorStatus();
        var status = MainWindow.MakeLabel("", ForeColor);
        grid.Controls.Add(status, 0, 0);
        grid.SetColumnSpan(status, 2);
        void Refresh()
        {
            var current = engine.TorStatus();
            status.Text = current.Running ? $"Portables Tor · Bootstrap {current.Bootstrap}% · 127.0.0.1:{current.Settings.Port}"
                : current.Installed ? I18n.Get("Portables Gate · Installed and Stopped", "d4b004f44c99") : I18n.Get("Portable gate · not yet installed", "d70fc616a5b2");
        }
        Refresh();
        timer.Tick += (_, _) => Refresh();
        timer.Start();

        var external = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = 9150, Width = 96 };
        var attach = MainWindow.Button(I18n.Get("Adding a profile", "dbdc8d1addd1"));
        attach.Click += (_, _) => Safe(() =>
        {
            engine.AddTor((int)external.Value);
            MessageBox.Show(this, $"{I18n.Get("Tor profile for 127.0.0.1:", "2f5d98c7b296")}{external.Value} gespeichert.", Text);
        });
        var extRow = MainWindow.Toolbar();
        extRow.Controls.AddRange([external, attach]);
        ServicesWindow.Row(grid, I18n.Get("Tor Browser running", "a200be6450ff"), extRow, 1);
        Note(grid, 2, I18n.Get("Tor Browser open, connect and add the SOCKS port. Standard mostly 9150, separate Tor service usually 9050.", "070e4b284d94"));

        var port = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = state.Settings.Port, Width = 100 };
        var bridge = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        bridge.Items.AddRange(["none", "obfs4", "snowflake", "custom"]);
        bridge.SelectedItem = state.Settings.BridgeMode;
        var bridges = MainWindow.Editor(state.Settings.Bridges, true);
        bridges.Enabled = state.Settings.BridgeMode == "custom";
        bridge.SelectedValueChanged += (_, _) => bridges.Enabled = bridge.SelectedItem is "custom";
        var startup = new CheckBox { Checked = state.Settings.StartWithApp, Text = I18n.Get("Portables Tor start with MultiTunnelDL", "7f64c4221b7c"), AutoSize = true };
        ServicesWindow.Row(grid, "Portables Tor · SOCKS-Port", port, 3);
        ServicesWindow.Row(grid, I18n.Get("Bridge mode", "f324fdb73dee"), bridge, 4);
        ServicesWindow.Row(grid, I18n.Get("Own Bridge Lines", "59f419ff1dfc"), bridges, 5);
        ServicesWindow.Row(grid, "Startverhalten", startup, 6);
        var upstream = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProfileView.Name) };
        upstream.Items.Add(I18n.Get("No own VPN profile", "dc90937654a4"));
        var torProfiles = engine.TorVpnOptions().ToHashSet(StringComparer.Ordinal);
        var profiles = engine.Snapshot().Profiles;
        upstream.Items.AddRange(profiles.Where(profile => torProfiles.Contains(profile.Id)).Cast<object>().ToArray());
        upstream.SelectedIndex = Math.Max(0, upstream.Items.Cast<object>().ToList().FindIndex(item => item is ProfileView profile &&
            profile.Id == (state.Settings.Layers?.BaseProfile ?? state.Settings.UpstreamRoute)));
        ServicesWindow.Row(grid, I18n.Get("Own VPN at the gate", "bb916f13107d"), upstream, 7);
        var options = engine.LauncherLayers();
        var layers = state.Settings.Layers;
        var warp = Picker(options.Warp, layers?.WarpProfile);
        var psiphon = Picker(options.Psiphon, layers?.PsiphonProfile);
        var relay = Picker(options.Bridges, layers?.UdpBridge, includeEmpty: true);
        var warpOn = new CheckBox { Text = "WARP vorschalten", AutoSize = true, Checked = layers?.WarpProfile.Length > 0 };
        var psiphonOn = new CheckBox { Text = "Psiphon vorschalten", AutoSize = true, Checked = layers?.PsiphonProfile.Length > 0 };
        var order = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        order.Items.AddRange(["WARP → Psiphon", "Psiphon → WARP"]);
        order.SelectedIndex = layers?.WarpFirst == false ? 1 : 0;
        AddLayer(8, warpOn, warp);
        AddLayer(9, psiphonOn, psiphon);
        ServicesWindow.Row(grid, I18n.Get("Order of precursors", "b727c66dcb38"), order, 10);
        ServicesWindow.Row(grid, I18n.Get("XUDP bridge (optional)", "73879d11304e"), relay, 11);
        foreach (var check in new[] { warpOn, psiphonOn }) check.CheckedChanged += (_, _) => RefreshLayerControls();
        order.SelectedIndexChanged += (_, _) => RefreshLayerControls();
        RefreshLayerControls();

        void Save() => engine.ConfigureTorLayers(new((int)port.Value, bridge.SelectedItem?.ToString() ?? "none", bridges.Text.Trim(), startup.Checked),
            new((upstream.SelectedItem as ProfileView)?.Id ?? "", SelectedLayer(warp, warpOn), SelectedLayer(psiphon, psiphonOn),
                order.SelectedIndex == 0, relay.Enabled ? (relay.SelectedItem as ProfileView)?.Id ?? "" : ""));
        ComboBox Picker(string[] ids, string? selected, bool includeEmpty = false)
        {
            var picker = new ComboBox { Width = 285, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProfileView.Name) };
            if (includeEmpty) picker.Items.Add(I18n.Get("None", "8a572015c49b"));
            picker.Items.AddRange(profiles.Where(profile => ids.Contains(profile.Id)).Cast<object>().ToArray());
            if (picker.Items.Count != 0)
                picker.SelectedIndex = Math.Max(0, picker.Items.Cast<object>().ToList().FindIndex(item => item is ProfileView profile && profile.Id == selected));
            return picker;
        }
        void AddLayer(int rowIndex, CheckBox check, ComboBox picker)
        {
            var row = MainWindow.Toolbar();
            row.Controls.AddRange([check, picker]);
            grid.Controls.Add(row, 1, rowIndex);
        }
        void RefreshLayerControls()
        {
            warp.Enabled = warpOn.Checked;
            psiphon.Enabled = psiphonOn.Checked;
            order.Enabled = warpOn.Checked && psiphonOn.Checked;
            relay.Enabled = order.Enabled && order.SelectedIndex == 1;
            upstream.Enabled = !order.Enabled || order.SelectedIndex != 0;
        }
        static string SelectedLayer(ComboBox picker, CheckBox active) => !active.Checked ? "" :
            (picker.SelectedItem as ProfileView)?.Id ?? throw new FormatException(I18n.Get("First import the profile for the selected precursor.", "fbb9dd9f64b9"));
        var actions = MainWindow.Toolbar();
        var install = MainWindow.Button(I18n.Get("Loading over VPN …", "d2fe8b3da9ab"));
        var archive = MainWindow.Button(I18n.Get("Read the archive …", "bed40816b7d3"));
        var bootstrap = MainWindow.Button(I18n.Get("Official package directly loading …", "2a2c5545b439"));
        actions.Controls.AddRange([install, archive, bootstrap]);
        grid.Controls.Add(actions, 0, 12);
        grid.SetColumnSpan(actions, 2);
        install.Click += async (_, _) => await Install(null, false);
        bootstrap.Click += async (_, _) =>
        {
            if (MessageBox.Show(this,
                "Only retrieving the official Tor package will use your public IP. The download queue remains protected.",
                "Get the Tor package directly?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes) await Install(null, true);
        };
        archive.Click += async (_, _) =>
        {
            using var select = new OpenFileDialog { Filter = "Official Tor package|*.tar.gz" };
            if (select.ShowDialog(this) == DialogResult.OK) await Install(select.FileName, false);
        };
        async Task Install(string? path, bool direct)
        {
            install.Enabled = archive.Enabled = bootstrap.Enabled = false;
            try { await engine.InstallPortableTor(path, direct, lifetime.Token); if (!IsDisposed) Refresh(); }
            catch (Exception error) { if (!IsDisposed) Error(error); }
            finally { if (!IsDisposed) install.Enabled = archive.Enabled = bootstrap.Enabled = true; }
        }

        var controls = MainWindow.Toolbar();
        var apply = MainWindow.Button(I18n.Get("Save Tor settings", "9bd71065a3aa"));
        var start = MainWindow.Button(I18n.Get("Start", "a6a8d7c2c67c"), true);
        var end = MainWindow.Button(I18n.Get("Stop", "39ff84785ea9"));
        apply.Click += (_, _) => Safe(() => { Save(); Refresh(); });
        start.Click += (_, _) => Safe(() => { Save(); engine.StartPortableTor(); Refresh(); });
        end.Click += (_, _) => Safe(() => { engine.StopPortableTor(); Refresh(); });
        controls.Controls.AddRange([apply, start, end]);
        ServicesWindow.Row(grid, I18n.Get("Gate entry", "66c6f937b8cd"), RouteControls.DirectCheckBox(engine, "tor", I18n.Get("Explicitly Allow Tor Without VPN, WARP and Psiphon", "29355c9f33a3")), 13);
        grid.Controls.Add(controls, 0, 14);
        grid.SetColumnSpan(controls, 2);
    }

    private static TableLayoutPanel Page(TabControl tabs, string title, int rows)
    {
        var page = new TabPage(title) { AutoScroll = true, BackColor = DesktopAppearance.Current.Canvas,
            ForeColor = DesktopAppearance.Current.Text };
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, Padding = new(14), ColumnCount = 2, RowCount = rows };
        grid.ColumnStyles.Add(new(SizeType.Absolute, 218));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < rows; i++) grid.RowStyles.Add(new(SizeType.Absolute, 38));
        page.Controls.Add(grid);
        tabs.TabPages.Add(page);
        return grid;
    }

    private void SaveAt(TableLayoutPanel grid, int row, Action save)
    {
        var button = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        status.AutoSize = true;
        status.MaximumSize = new Size(435, 0);
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([button, status]);
        grid.RowStyles[row] = new RowStyle(SizeType.Absolute, 54);
        button.Click += (_, _) =>
        {
            try { save(); status.Text = I18n.Get("Settings stored.", "9d2cc2b5ade8"); }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
            { status.Text = I18n.Display(error.Message); }
        };
        grid.Controls.Add(actions, 1, row);
    }

    private static void Note(TableLayoutPanel grid, int row, string text)
    {
        var label = MainWindow.MakeLabel(text, Color.FromArgb(170, 191, 204));
        label.MaximumSize = new Size(685, 0);
        grid.Controls.Add(label, 0, row);
        grid.SetColumnSpan(label, 2);
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) { Error(error); }
    }

    private void Error(Exception error) =>
        MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
