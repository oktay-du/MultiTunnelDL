using MultiTunnelDL.Core;

internal sealed class AzureusDhtWindow : Form
{
    private readonly CancellationTokenSource closing = new();

    internal AzureusDhtWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("Azureus and BiglyBT DHT", "66ec518bf5c2"), new Size(840, 540));
        MinimumSize = new Size(660, 430);
        FormBorderStyle = FormBorderStyle.Sizable;
        var layout = ServicesWindow.Grid(this, 7);
        for (int i = 0; i < 6; i++) layout.RowStyles[i] = new(SizeType.AutoSize);
        layout.RowStyles[6] = new(SizeType.Percent, 100);
        var routes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(RouteServiceChoice.Name),
            AccessibleName = I18n.Get("Protected Azureus DHT route", "0dbc66689d53"), DataSource = engine.AzureusDhtRoutes() };
        var network = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = I18n.Get("Azureus DHT network", "aad43087f8b0") };
        routes.Dock=network.Dock=DockStyle.Fill;
        network.Items.AddRange(["Azureus / Vuze", "BiglyBT"]);
        network.SelectedIndex = 0;
        var node = MainWindow.Editor(engine.GetSettings().LocalAzureusNode ?? "");
        node.MaxLength = 24;
        node.PlaceholderText = I18n.Get("Known public IPv4 address with UDP port", "10bf61210783");
        node.AccessibleName = I18n.Get("Selected Azureus DHT node", "a1144709375d");
        var hash = MainWindow.Editor("");
        hash.MaxLength = 64;
        hash.PlaceholderText = I18n.Get("Infohash of a public torrent", "3e6682c8228f");
        hash.AccessibleName = I18n.Get("Public torrent infohash", "aadecba7509d");
        var tools = MainWindow.Toolbar();
        tools.WrapContents = true;
        var check = MainWindow.Button(I18n.Get("Check the knots", "1e829a54c6e4"));
        var lookup = MainWindow.Button(I18n.Get("Requesting Peers", "ddbd5beff0a5"), true);
        var related = MainWindow.Button(I18n.Get("Swarming proposals", "a8471ecec5cc"));
        var stage = MainWindow.Button(I18n.Get("Taking over public torrents", "cbdcbc45631f"));
        var stageI2p = MainWindow.Button(I18n.Get("I2P Torrents", "45f1c2806531"));
        var stageMixed = MainWindow.Button(I18n.Get("Take over the reported network", "857b92875468"));
        var nextNode = MainWindow.Button(I18n.Get("Taking Contact", "92c98cda6dd5"));
        var refresh = MainWindow.Button(I18n.Get("Update routes", "a438cfecb423"));
        var cancel = MainWindow.Button(I18n.Get("Cancel the request", "5a4aa88324c6"));
        var lists=MainWindow.Button("Knotenlisten …");
        lists.Click += async (_,_) =>
        {
            var picked=await LocalSourceLibraryWindow.ShowSources(this,engine,"Azureus DHT");
            if (!IsDisposed && picked is { Length: 1 }) node.Text=picked[0];
        };
        tools.Controls.AddRange([lists,check, lookup, related, nextNode, stage, stageI2p, stageMixed, refresh, cancel]);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        ServicesWindow.Row(layout, I18n.Get("Protected route", "b60d8234cf50"), routes, 0);
        ServicesWindow.Row(layout, I18n.Get("DHT network", "54df6f97579d"), network, 1);
        ServicesWindow.Row(layout, I18n.Get("Nodes", "abcd860da1b5"), node, 2);
        ServicesWindow.Row(layout, "Infohash", hash, 3);
        layout.Controls.Add(tools, 1, 4);
        layout.Controls.Add(status, 1, 5);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var peers = Table((I18n.Get("Source", "0378894a522e"), 180), (I18n.Get("Role", "0038a9cf8661"), 130), ("UDP-Port", 110), (I18n.Get("Encryption is required", "583a84ddbb36"), 178));
        var nodes = Table((I18n.Get("DHT contact", "8d7a179b19a1"), 180), ("Protokollversion", 120));
        tabs.TabPages.Add(new TabPage(I18n.Get("Reported peers", "f3b272a08875")));
        tabs.TabPages.Add(new TabPage(I18n.Get("Reported DHT contacts", "3976df33b4d5")));
        tabs.TabPages.Add(new TabPage(I18n.Get("Swarming proposals", "a8471ecec5cc")));
        var suggestions = Table(("Name", 250), (I18n.Get("Size in bytes", "e659f37e065b"), 112), ("Seeder", 82), (I18n.Get("Network", "e44dfb1f2b54"), 70),
            ("Tags", 145), (I18n.Get("File identifier or tracker", "6c0919597a78"), 300));
        tabs.TabPages[0].Controls.Add(peers);
        tabs.TabPages[1].Controls.Add(nodes);
        suggestions.MultiSelect = true;
        tabs.TabPages[2].Controls.Add(suggestions);
        var exchanges = Table(("Phase", 115), (I18n.Get("Result", "cd8e22cf7439"), 150), (I18n.Get("Sent", "4b6a7afab7b4"), 70), (I18n.Get("Answers", "12dfc0a34c26"), 85),
            (I18n.Get("First response", "50afd470bb02"), 95), (I18n.Get("Total", "a36bce47fdac"), 80), (I18n.Get("Rejected", "54730c6647cb"), 75), (I18n.Get("Reported UDP output", "00a8919343d9"), 190));
        tabs.TabPages.Add(new TabPage(I18n.Get("Last request", "81fe18348893")));
        tabs.TabPages[3].Controls.Add(exchanges);
        var history = Table((I18n.Get("Time", "74f24931f4dc"), 120), (I18n.Get("Network", "e44dfb1f2b54"), 80), (I18n.Get("Nodes", "abcd860da1b5"), 128), ("Route", 148), (I18n.Get("Process", "49f323add8fd"), 105), (I18n.Get("Result", "cd8e22cf7439"), 154));
        history.ShowItemToolTips = true;
        tabs.TabPages.Add(new TabPage(I18n.Get("Stored queries", "bb6708b73115")));
        var historyNetwork = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 133, AccessibleName = I18n.Get("Network of stored queries", "0032d65ae761") };
        historyNetwork.Items.AddRange([I18n.Get("All DHT networks", "d70be9d8c31b"), "Azureus", "BiglyBT"]);
        historyNetwork.SelectedIndex = 0;
        var historyTools = MainWindow.Toolbar();
        var reopenSuggestions = MainWindow.Button(I18n.Get("Open Saved Proposals", "1343f00c683a"));
        historyTools.Controls.AddRange([historyNetwork, reopenSuggestions]);
        var historyLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        historyLayout.RowStyles.Add(new(SizeType.AutoSize));
        historyLayout.RowStyles.Add(new(SizeType.Percent, 100));
        historyLayout.Controls.Add(historyTools, 0, 0);
        historyLayout.Controls.Add(history, 0, 1);
        tabs.TabPages[4].Controls.Add(historyLayout);
        historyNetwork.SelectedIndexChanged += (_, _) => RefreshHistory();
        tabs.SelectedIndexChanged += (_, _) => { if (tabs.SelectedIndex == 4) RefreshHistory(); };
        layout.Controls.Add(tabs, 0, 6);
        layout.SetColumnSpan(tabs, 2);
        bool busy = false;
        string? suggestionsReceiptId = null;
        CancellationTokenSource? pending = null;
        cancel.Click += (_, _) => pending?.Cancel();
        check.Click += async (_, _) => await Query(false, false);
        lookup.Click += async (_, _) => await Query(true, false);
        related.Click += async (_, _) => await Query(true, true);
        stage.Click += async (_, _) => await StageSuggestions("public");
        stageI2p.Click += async (_, _) => await StageSuggestions("i2p");
        stageMixed.Click += async (_, _) => await StageSuggestions(null);
        history.SelectedIndexChanged += (_, _) => Render();
        reopenSuggestions.Click += (_, _) => OpenStoredSuggestions();
        history.DoubleClick += (_, _) => { if (reopenSuggestions.Enabled) OpenStoredSuggestions(); };

        BiglyBtSwarmSelection[] SelectedSuggestions(string? networkChoice)
        {
            var selected = suggestions.SelectedItems.Cast<ListViewItem>().Select(row => row.Tag).OfType<BiglyBtSwarmSuggestion>().ToArray();
            if (selected.Length is < 1 or > 50) return [];
            var choices = selected.Select(item => networkChoice ?? (item.Magnet is not null && item.I2pMagnet is null ? "public" :
                item.Magnet is null && item.I2pMagnet is not null ? "i2p" : null)).ToArray();
            if (choices.Where((choice, index) => choice switch
                { "public" => selected[index].Magnet is null, "i2p" => selected[index].I2pMagnet is null, _ => true }).Any()) return [];
            return selected.Select((item, index) => new BiglyBtSwarmSelection(item.Hash, choices[index], item.Title, item.Tags,
                SourceReceiptId: suggestionsReceiptId)).ToArray();
        }

        async Task StageSuggestions(string? networkChoice)
        {
            var selections = SelectedSuggestions(networkChoice);
            if (selections.Length == 0) return;
            try
            {
                var request = new BiglyBtSwarmBatchInput(selections);
                var preview = engine.ReviewBiglyBtSwarmBatch(request);
                var drafts = await engine.PrepareBiglyBtSwarmBatch(request with { ExpectedRevision = preview.Revision }, closing.Token);
                if (IsDisposed) return;
                using var intake = new DownloadIntakeWindow(engine, drafts, options: new(StartPaused: true), checkLinks: false);
                intake.ShowDialog(this);
            }
            catch (Exception error) when (error is IOException or FormatException or OperationCanceledException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        }

        refresh.Click += (_, _) =>
        {
            string? selected = (routes.SelectedItem as RouteServiceChoice)?.Id;
            var eligible = engine.AzureusDhtRoutes();
            routes.DataSource = eligible;
            int index = Array.FindIndex(eligible, route => route.Id == selected);
            if (index >= 0)
                routes.SelectedIndex = index;
            Render();
        };
        nextNode.Click += (_, _) =>
        {
            if (nodes.SelectedItems.Count == 1 && nodes.SelectedItems[0].Tag is string endpoint) node.Text = endpoint;
        };
        routes.SelectedIndexChanged += (_, _) => Render();
        node.TextChanged += (_, _) => Render();
        hash.TextChanged += (_, _) => Render();
        nodes.SelectedIndexChanged += (_, _) => Render();
        suggestions.SelectedIndexChanged += (_, _) => Render();
        FormClosing += (_, _) => closing.Cancel();
        Render();

        async Task Query(bool includeHash, bool associations)
        {
            if (busy || routes.SelectedItem is not RouteServiceChoice route) return;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            pending = operation;
            busy = true;
            status.Text = I18n.Get("Asks the selected node via the protected UDP route …", "822f43181554");
            peers.Items.Clear();
            nodes.Items.Clear();
            suggestions.Items.Clear();
            suggestionsReceiptId = null;
            exchanges.Items.Clear();
            Render();
            try
            {
                string net = network.SelectedIndex == 0 ? "azureus" : "biglybt";
                var result = associations ? await engine.SuggestBiglyBtSwarms(net, route.Id, node.Text, hash.Text, operation.Token) :
                    await engine.QueryAzureusDht(net, route.Id, node.Text, includeHash ? hash.Text : null, operation.Token);
                if (IsDisposed) return;
                foreach (var peer in result.Peers)
                    peers.Items.Add(new ListViewItem([peer.Endpoint, peer.Seeding is true ? "Seeder" : peer.Seeding is false ? "Leecher" : "—",
                        peer.UdpPort?.ToString() ?? "—", peer.RequiresEncryption ? I18n.Get("Yes", "cde9e58a9a4e") : I18n.Get("No", "90ebc1bde6f3")]));
                foreach (var contact in result.Contacts)
                    nodes.Items.Add(new ListViewItem([contact.Endpoint, contact.Version.ToString()]) { Tag = contact.Endpoint });
                if (result.ReceiptSaved == true) suggestionsReceiptId = result.ReceiptId;
                ShowSuggestions(result.Suggestions ?? []);
                foreach (var exchange in result.Exchanges)
                    exchanges.Items.Add(new ListViewItem([Phase(exchange.Phase), ExchangeOutcome(exchange),
                        exchange.DatagramSent ? I18n.Get("Yes", "cde9e58a9a4e") : I18n.Get("No", "90ebc1bde6f3"), exchange.Replies.ToString(), Milliseconds(exchange.FirstReplyAfter),
                        Milliseconds(exchange.Duration), (exchange.IgnoredPackets + exchange.DuplicatePackets).ToString(),
                        exchange.ReportedEndpoint ?? "—"]));
                tabs.SelectedIndex = !result.Pong || !includeHash || result.Outcome is "node-error" or "timeout" or "reply-limit"
                    ? 3 : associations ? 2 : result.Peers.Length == 0 && result.Contacts.Length > 0 ? 1 : 0;
                status.Text = result.Detail + (result.ReportedEndpoint is string endpoint ? $" {I18n.Get("UDP output according to nodes", "f5e19872550f")} {endpoint}." : "") +
                    (result.IgnoredPackets > 0 ? $" {result.IgnoredPackets} discarded inappropriate or duplicate packages." : "") +
                    (result.ReceiptSaved == false ? (" " + I18n.Get("The local receipt could not be stored.", "c83a83df098f")) : "");
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            { if (!IsDisposed && !closing.IsCancellationRequested) status.Text = I18n.Get("Azureus DHT query canceled.", "0b19a637d1c3"); }
            catch (Exception error) when (error is IOException or FormatException or System.Net.Sockets.SocketException or OperationCanceledException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                pending = null;
                busy = false;
                if (!IsDisposed) Render();
            }
        }

        void ShowSuggestions(IEnumerable<BiglyBtSwarmSuggestion> rows)
        {
            suggestions.BeginUpdate();
            try
            {
                suggestions.Items.Clear();
                foreach (var entry in rows)
                    suggestions.Items.Add(new ListViewItem([entry.Title, entry.Bytes?.ToString("N0") ?? "—",
                        entry.Seeders?.ToString() ?? "—", string.Join(", ", entry.Networks), string.Join(", ", entry.Tags),
                        entry.Hash ?? entry.Tracker ?? "—"]) { Tag = entry });
            }
            finally { suggestions.EndUpdate(); }
        }

        void OpenStoredSuggestions()
        {
            if (history.SelectedItems.Count != 1 || history.SelectedItems[0].Tag is not AzureusDhtReceipt receipt) return;
            try
            {
                var page = engine.BiglyBtStoredSuggestions(new(receipt.Id, Limit: 50));
                if (!page.Available) { status.Text = I18n.Get("This stored receipt does not contain any reopenable proposals.", "9bc456ef0bd6"); return; }
                suggestionsReceiptId = page.ReceiptId;
                ShowSuggestions(page.Items.Select(item => item.Suggestion));
                tabs.SelectedIndex = 2;
                status.Text = $"{page.Total:N0} {I18n.Get("suggestions from the stored DHT query of", "6e2b1afbfe0b")} {receipt.StartedAt.ToLocalTime():g}.";
                Render();
            }
            catch (Exception error) when (error is IOException or FormatException) { status.Text = I18n.Display(error.Message); }
        }

        void RefreshHistory()
        {
            var page = engine.AzureusDhtReceipts(new AzureusDhtHistoryQuery(Limit: 64,
                Network: historyNetwork.SelectedIndex > 0 ? historyNetwork.SelectedItem as string : null));
            history.BeginUpdate();
            try
            {
                history.Items.Clear();
                foreach (var receipt in page.Items)
                {
                    var outcome = receipt.Outcome switch
                    {
                        "timeout" => I18n.Get("Timeout", "fa5a417d68d3"), "cancelled" => "Canceled", "route-changed" => I18n.Get("Route changed", "e6d227f45a08"),
                        "failed" => "Failed", "complete" or "answered" or "finished" => I18n.Get("Answered", "4ccd078a0890"),
                        "ping-confirmed" => I18n.Get("Node confirmed", "9b90673d3884"), "ping-unconfirmed" => I18n.Get("Node unconfirmed", "c01fcdf5dfc5"),
                        "node-error" => "Knotenfehler", "reply-limit" => "Paketlimit", _ => receipt.Outcome
                    };
                    string path = receipt.OpenedPath.Length == 0 ? receipt.Route : string.Join(" → ", receipt.OpenedPath.Select(hop => hop.Label));
                    var item = new ListViewItem([receipt.StartedAt.ToLocalTime().ToString("g"),
                        receipt.Network.Equals("biglybt", StringComparison.OrdinalIgnoreCase) ? "BiglyBT" : "Azureus",
                        receipt.Node, path, receipt.Kind switch { "lookup" => "Peers", "related" => I18n.Get("Proposals", "4238ec18355e"), _ => I18n.Get("Node test", "74035885dc09") }, outcome]) { Tag = receipt };
                    item.ToolTipText = $"{I18n.Get("Proof of proof", "52947d0640c2")} {receipt.Id}{Environment.NewLine}{receipt.Contacts} Contacts · {receipt.Peers} Peers · {receipt.Suggestions} Proposals" +
                        (receipt.TransportReadyAt is { } ready ? $"{Environment.NewLine}Route open to {ready.ToLocalTime():T}" : "") +
                        (receipt.LastPhase is { } phase ? $"{Environment.NewLine}Final phase {Phase(phase)}" : "") +
                        string.Concat(receipt.Exchanges.Select(exchange => Environment.NewLine +
                            $"{Phase(exchange.Phase)} · {ExchangeOutcome(exchange)} · {exchange.Replies:N0} Answers"));
                    history.Items.Add(item);
                }
            }
            finally { history.EndUpdate(); }
        }

        void Render()
        {
            routes.Enabled = network.Enabled = node.Enabled = hash.Enabled = refresh.Enabled = !busy;
            cancel.Enabled = busy;
            check.Enabled = !busy && routes.SelectedItem is RouteServiceChoice && node.TextLength > 0;
            lookup.Enabled = related.Enabled = check.Enabled && hash.TextLength > 0;
            stage.Enabled = !busy && SelectedSuggestions("public").Length > 0;
            stageI2p.Enabled = !busy && SelectedSuggestions("i2p").Length > 0;
            stageMixed.Enabled = !busy && SelectedSuggestions(null).Length > 0;
            nextNode.Enabled = !busy && nodes.SelectedItems.Count == 1;
            reopenSuggestions.Enabled = !busy && history.SelectedItems.Count == 1 &&
                history.SelectedItems[0].Tag is AzureusDhtReceipt { StoredSuggestionCount: > 0 };
            if (routes.Items.Count == 0 && !busy && status.Text.Length == 0) status.Text = I18n.Get("Currently, no protected UDP route is ready.", "a06981cb358a");
        }

        static string Milliseconds(TimeSpan? interval) => interval is { } time ? $"{time.TotalMilliseconds:N0} ms" : "—";
        static string Phase(string value) => value switch
        { "ping" => "PING", "ping-retry" => I18n.Get("PING again", "0871962bf75d"), "find" => "FIND_VALUE", "find-retry" => I18n.Get("FIND_VALUE again", "cd960d238af0"), _ => value };
        static string ExchangeOutcome(AzureusDhtExchange exchange) => exchange.Status switch
        {
            "answered" => "Complete",
            "node-error" => $"Knotenfehler {exchange.Error}",
            "timeout" when exchange.Replies > 0 => I18n.Get("Partial response · Time limit", "2b0166c83b3d"),
            "timeout" => I18n.Get("Timeout", "fa5a417d68d3"),
            "reply-limit" when exchange.Replies > 0 => "Teilantwort · Paketlimit",
            "reply-limit" => "Paketlimit",
            _ => exchange.Status
        };

        static ListView Table(params (string Name, int Width)[] columns)
        {
            var list = new ListView { Dock = DockStyle.Fill, MultiSelect = false, FullRowSelect = true, View = View.Details };
            foreach (var (name, width) in columns) list.Columns.Add(name, width);
            return list;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) closing.Dispose();
        base.Dispose(disposing);
    }
}
