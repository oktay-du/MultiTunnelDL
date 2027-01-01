using MultiTunnelDL.Core;

internal sealed class ConnectionInventoryWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBox filter = MainWindow.Editor("");
    private readonly ComboBox direction=new(){Width=156,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Direction", "73ea47c950ba")};
    private readonly CheckBox problems=new(){Text=I18n.Get("Only errors", "3367acdb5365"),AutoSize=true};
    private readonly CheckBox reference = new() { Text = I18n.Get("Show Legacy References", "89fb26687bf4"), Checked = true, AutoSize = true };
    private readonly Label summary = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly ListView sources = Table((I18n.Get("Network", "e44dfb1f2b54"), 150), (I18n.Get("Role", "0038a9cf8661"), 220), (I18n.Get("Address", "79e5cf20de0b"), 238), ("Port", 82),
        (I18n.Get("Port owned by", "2873211cdb9e"),112), (I18n.Get("Direction", "73ea47c950ba"),100), ("Transport", 120), ("Route", 165), (I18n.Get("Origin", "514fce97d257"), 245),
        ("Status", 225), ("Datenstand",146), (I18n.Get("Last confirmation", "59c7a673ab8d"),156), (I18n.Get("Error", "f6cc01cb7edb"),245));
    private readonly ListView routes = Table(("Route", 180), ("Profiltyp", 140), (I18n.Get("Chain/Substructure", "be2df0d4a22c"), 360), ("TCP", 245),
        ("UDP", 168), (I18n.Get("Findings", "868fe9d309b8"), 150), (I18n.Get("Verified", "db2c6cfa22de"), 120));
    private readonly ListView jobs = Table((I18n.Get("Contract", "60c8820ffaf3"), 310), (I18n.Get("Network", "e44dfb1f2b54"), 110), ("Route", 210), ("Status", 130),
        (I18n.Get("Tracker is known", "abb388c74255"), 120), (I18n.Get("Peers Connected", "f1c5df8c5a00"), 122), ("I2P-DHT-Peers", 116), ("I2P-PEX-Peers", 116), (I18n.Get("Parallel route", "3f00df276439"), 190));
    private ConnectionSource[] inventory = [];

    internal ConnectionInventoryWindow(Engine engine, Func<string?, Task> seed)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("Swarms, knots and sources", "c128b4357185"), new Size(1120, 650));
        FormBorderStyle=FormBorderStyle.Sizable;
        MaximizeBox=true;
        MinimumSize = new Size(770, 470);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);

        var actions = MainWindow.Toolbar();
        actions.WrapContents = true;
        filter.Width = 240;
        filter.PlaceholderText = I18n.Get("Network, role, address or port", "13fd3a9499f4");
        actions.Controls.Add(filter);
        direction.Items.AddRange([I18n.Get("All directions", "eaf3807c92bc"),I18n.Get("Output", "8728cf4697c2"),I18n.Get("Receipt", "d8af5ec4b4ff"),I18n.Get("Local", "f69c25b51b80"),"Inactive"]);
        direction.SelectedIndex=0;
        actions.Controls.Add(direction);
        actions.Controls.Add(problems);
        actions.Controls.Add(reference);
        VisibleChanged+=(_,_)=>{if(Visible && !TopLevel)RefreshInventory();};
        AddButton(I18n.Get("Refresh", "96bf0098166f"), RefreshInventory);
        MakeButton("Quellenlisten …").Click+=async(_,_)=>{
            await LocalSourceLibraryWindow.ShowSources(this,engine);
            if(!IsDisposed)RefreshInventory();
        };
        AddButton(I18n.Get("Tracker subscriptions …", "9d9bcd38bca7"), () =>
        {
            if(MainWindow.OpenSection(this,"Tracker"))return;
            using var window = new TorrentTrackerSourcesWindow(engine);
            window.ShowDialog(this);
            RefreshInventory();
        });
        AddButton(I18n.Get("Service check …", "d49948b20032"), () =>
        {
            if(MainWindow.OpenSection(this,I18n.Get("Service check", "67743abc7629")))return;
            using var window = new RouteServicesWindow(engine);
            window.ShowDialog(this);
            RefreshInventory();
        });
        AddButton(I18n.Get("Exporting the net catalogue …", "b6c9f08d2539"), () =>
        {
            using var output = new SaveFileDialog { Filter = "Netzkatalog (*.tsv)|*.tsv", FileName = "MultiTunnelDL-Netzkatalog.tsv" };
            if (output.ShowDialog(this) != DialogResult.OK) return;
            try { summary.Text = engine.ExportConnectionCatalog(output.FileName); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { summary.Text = I18n.Display(error.Message); }
        });
        AddButton("OpenNap …", () =>
        {
            if(MainWindow.OpenSection(this,"OpenNap"))return;
            using var window = new OpenNapWindow(engine, seed);
            window.ShowDialog(this);
            RefreshInventory();
        });
        AddButton("WinMX WPN …", () =>
        {
            if(MainWindow.OpenSection(this,"WinMX WPN"))return;
            using var window = new WinMxWpnWindow(engine);
            window.ShowDialog(this);
            RefreshInventory();
        });
        AddButton("Ares Galaxy …", () =>
        {
            if(MainWindow.OpenSection(this,"Ares Galaxy"))return;
            using var window = new AresNetworkWindow(engine);
            window.ShowDialog(this);
            RefreshInventory();
        });
        AddButton("KaZaA / FastTrack …", () =>
        {
            if(MainWindow.OpenSection(this,"KaZaA / FastTrack"))return;
            using var window = new FastTrackNetworkWindow(engine);
            window.ShowDialog(this);
            RefreshInventory();
        });
        AddButton("IRC …", () =>
        {
            using var dialog = new Form();
            ServicesWindow.Style(dialog, I18n.Get("IRC compound", "55bf11158986"), new Size(580, 250));
            var grid = ServicesWindow.Grid(dialog, 5);
            var endpoint = MainWindow.Editor("");
            endpoint.PlaceholderText = I18n.Get("IP address and port, such as 127.0.0.1:6667", "444a71c21221");
            var tls = MainWindow.Editor("");
            tls.PlaceholderText = I18n.Get("DNS name for TLS. Leer connects in plain text.", "775def46cd6f");
            var nick = MainWindow.Editor("mtdl-" + Guid.NewGuid().ToString("N")[..8]);
            var channel = MainWindow.Editor("#revival");
            foreach (var box in new[] { endpoint, tls, nick, channel }) box.Dock = DockStyle.Fill;
            ServicesWindow.Row(grid, "IRC-Server", endpoint, 0);
            ServicesWindow.Row(grid, "TLS-Servername", tls, 1);
            ServicesWindow.Row(grid, "Name", nick, 2);
            ServicesWindow.Row(grid, I18n.Get("Channel", "fe59abe12ce9"), channel, 3);
            var connect = MainWindow.Button(I18n.Get("Connect", "0eefbbbcecf6"));
            connect.Click += (_, _) => dialog.DialogResult = DialogResult.OK;
            ServicesWindow.Actions(dialog, grid, connect, 4);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            using var chat = new LegacyChatWindow("IRC " + channel.Text, (input, show, token) =>
                engine.IrcChat(endpoint.Text.Trim(), tls.Text.Trim(), nick.Text.Trim(), channel.Text.Trim(), input, show, token));
            chat.ShowDialog(this);
        });
        var check = MakeButton(I18n.Get("Checking the eD2k/Kad route", "b3740cae3c55"));
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            try
            {
                summary.Text = I18n.Get("Checks eD2k-TCP and Kad-UDP via the configured VPN route …", "8e31068024e3");
                var result = await engine.CheckEd2kNetwork(lifetime.Token);
                if (!IsDisposed)
                    summary.Text = $"eD2k-TCP {result.Tcp}/{result.TcpAttempted} {I18n.Get("Answers ·", "d4e87fccd54d")} " +
                        (result.KadAvailable ? $"Kad-UDP {result.Udp}/{result.UdpAttempted} Answers" : I18n.Get("No protected Kad-UDP channel", "edaf3e3ad8cc"));
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or OperationCanceledException)
            { if (!IsDisposed) summary.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) check.Enabled = true; }
        };
        var tabs = new TabControl { Dock = DockStyle.Fill };
        AddTab(I18n.Get("Sources and nodes", "0f8104988296"), sources);
        AddTab(I18n.Get("Routes and chains", "a1ee5f98d17d"), routes);
        AddTab(I18n.Get("Contracts", "317e945179ce"), jobs);
        MainWindow.FitActions(layout,actions);
        layout.Controls.Add(actions, 0, 0);
        layout.Controls.Add(tabs, 0, 1);
        layout.Controls.Add(summary, 0, 2);
        filter.TextChanged += (_, _) => FilterSources();
        direction.SelectedIndexChanged+=(_,_)=>FilterSources();
        problems.CheckedChanged+=(_,_)=>FilterSources();
        reference.CheckedChanged += (_, _) => RefreshInventory();
        RefreshInventory();

        Button MakeButton(string label)
        {
            var button = MainWindow.Button(label);
            actions.Controls.Add(button);
            return button;
        }

        void AddButton(string label, Action run) => MakeButton(label).Click += (_, _) => run();

        void AddTab(string label, Control content)
        {
            var page = new TabPage(label);
            page.Controls.Add(content);
            tabs.TabPages.Add(page);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        base.OnFormClosing(args);
        if (!args.Cancel) lifetime.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) lifetime.Dispose();
        base.Dispose(disposing);
    }

    private void RefreshInventory()
    {
        inventory = engine.ConnectionSources(reference.Checked);
        FilterSources();
        Fill(routes, engine.ConnectionRoutes().Select(row => new[]
        {
            row.Name, row.Type, row.Stages, row.Tcp, row.Udp, row.Evidence, row.CheckedAt?.ToLocalTime().ToString("g") ?? "—"
        }));
        Fill(jobs, engine.ConnectionTaskSourceRows().Select(row => new[]
        {
            row.Name, row.Network, row.Route, row.Status, row.TrackerCount?.ToString() ?? "—", row.ConnectedPeers?.ToString() ?? "—",
            row.I2pDhtPeers?.ToString() ?? "—", row.I2pPexPeers?.ToString() ?? "—", row.SecondaryRoute ?? "—"
        }));
    }

    private void FilterSources()
    {
        string query = filter.Text.Trim();
        var matches = inventory.Where(row=>(direction.SelectedIndex<=0||row.Direction==direction.Text) &&
            (!problems.Checked || row.Problem!=null)).Select(row => new[]
        {
            row.Network,row.Role,row.Address,row.Port,row.PortScope,row.Direction,
            row.Transport==row.Protocol?row.Transport:row.Transport+" · "+row.Protocol,
            row.Route??"—",row.Origin,row.Status,row.RecordedAt?.LocalDateTime.ToString("g")??"—",
            row.ConfirmedAt?.LocalDateTime.ToString("g")??"—",row.Problem??"—"
        }).Where(row => row.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Fill(sources, matches);
        summary.Text = $"{matches.Length:N0} von {inventory.Length:N0} {I18n.Get("· Data status and confirmed contact are separated. References remain inactive.", "d0a757e1dade")}";
    }

    private static ListView Table(params (string Header, int Width)[] columns)
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
            BackColor = DesktopAppearance.Current.Canvas, ForeColor = DesktopAppearance.Current.Text };
        foreach (var (header, width) in columns) list.Columns.Add(header, width);
        return list;
    }

    private static void Fill(ListView list, IEnumerable<string[]> rows)
    {
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            list.Items.AddRange(rows.Select(row => new ListViewItem(row)).ToArray());
        }
        finally { list.EndUpdate(); }
    }
}
