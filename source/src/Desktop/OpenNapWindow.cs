using System.Threading.Channels;
using MultiTunnelDL.Core;

internal sealed class OpenNapWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBox bind = MainWindow.Editor("127.0.0.1");
    private readonly TextBox port = MainWindow.Editor("8888");
    private readonly TextBox dataPort = MainWindow.Editor("6699");
    private readonly TextBox secret = MainWindow.Editor("");
    private readonly TextBox endpoint = MainWindow.Editor("127.0.0.1:8888");
    private readonly TextBox nick = MainWindow.Editor("mtdl-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly TextBox password = MainWindow.Editor("");
    private readonly TextBox query = MainWindow.Editor("");
    private readonly TextBox room = MainWindow.Editor("#revival");
    private readonly ListBox shares = new() { Dock = DockStyle.Fill, DisplayMember = nameof(OpenNapShare.Name) };
    private readonly ListBox hits = new() { Dock = DockStyle.Fill, DisplayMember = nameof(OpenNapHit.File) };
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private bool working;

    internal OpenNapWindow(Engine engine, Func<string?, Task> seed)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("OpenNap · Server, Search and Chat", "458942731020"), new Size(940, 540));
        MinimumSize = new Size(820, 450);
        secret.UseSystemPasswordChar = password.UseSystemPasswordChar = true;
        port.Width = dataPort.Width = 62;
        bind.Width = 146;
        endpoint.Width = 218;
        nick.Width = secret.Width = password.Width = room.Width = 96;
        query.Width = 175;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(10) };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var host = Page(I18n.Get("Own server", "29a94287a990"), shares, out var hostFields, out var hostActions);
        var activeOptions = engine.OpenNapView()?.UploadOptions ?? new();
        var uploadSlots = new NumericUpDown { Minimum = 1, Maximum = 8, Value = activeOptions.PerUser, Width = 50,
            AccessibleName = I18n.Get("Maximum OpenNap uploads per user", "f8357b9de7ad") };
        var uploadRate = new NumericUpDown { Minimum = 0, Maximum = 100000, Value = activeOptions.RateKiB, Width = 68,
            AccessibleName = I18n.Get("OpenNap total limit in KiB/s, 0 for the general limit", "09fecf03b4d5") };
        hostFields.Controls.AddRange([Label(I18n.Get("IPv4 binding", "289e60e3cdf5")), bind, Label("Index"), port, Label(I18n.Get("Files", "09cce161bf4c")), dataPort,
            Label(I18n.Get("Access code", "a5422693c2e0")), secret, Label(I18n.Get("Uploads per user", "315f1e040fbd")), uploadSlots, Label("KiB/s"), uploadRate]);
        Button(hostFields, I18n.Get("Take over limit", "56eb9eece722"), (_, _) => Work(() =>
        {
            engine.ChangeOpenNapUploadOptions(SelectedUploadOptions());
            RefreshShares();
            return Task.CompletedTask;
        }));
        var auto = new CheckBox { Text = I18n.Get("Opening at the app start", "5c8c5729138a"), Checked = engine.OpenNapAutoStartEnabled(), AutoSize = true };
        hostActions.Controls.Add(auto);
        auto.CheckedChanged += (_, _) => Work(() =>
        {
            if (!auto.Checked || engine.OpenNapView() is not null) engine.ConfigureOpenNapAutoStart(auto.Checked);
            return Task.CompletedTask;
        });
        Button(hostActions, I18n.Get("Start", "a6a8d7c2c67c"), (_, _) => Work(() =>
        {
            var started = engine.OpenNapStart(bind.Text.Trim(), Port(port), Port(dataPort), secret.Text, SelectedUploadOptions());
            if (auto.Checked) engine.ConfigureOpenNapAutoStart(true);
            endpoint.Text = started.Address + ":" + started.ServerPort;
            password.Text = secret.Text;
            RefreshShares();
            return Task.CompletedTask;
        }));
        Button(hostActions, I18n.Get("Stop", "39ff84785ea9"), (_, _) => Work(async () =>
        {
            engine.ConfigureOpenNapAutoStart(false);
            auto.Checked = false;
            await engine.OpenNapStop();
            if (!IsDisposed) RefreshShares();
        }));
        Button(hostActions, "Uploads …", (_, _) => ShowUploadStatus());
        Button(hostActions, I18n.Get("Release file …", "824871faa735"), (_, _) =>
        {
            using var file = new OpenFileDialog { Title = I18n.Get("Select file for OpenNap", "4aeb4eae91d4"), CheckFileExists = true };
            if (file.ShowDialog(this) == DialogResult.OK)
                Work(async () => { await ReleasePrompt.Try(this,revision=>engine.OpenNapShareFile(file.FileName, lifetime.Token,revision)); if (!IsDisposed) RefreshShares(); });
        });
        Button(hostActions, I18n.Get("Remove release", "e8de201a0efb"), (_, _) =>
        {
            if (shares.SelectedItem is OpenNapShare selected && engine.OpenNapRemoveFile(selected.Name)) RefreshShares();
        });
        Button(hostActions, I18n.Get("Torrent of the same file …", "a3c9d3d968f2"), (_, _) => CreateTorrent());
        Button(hostActions, I18n.Get("Also as BitTorrent seeding …", "394e674113b7"), (_, _) =>
        {
            if (shares.SelectedItem is OpenNapShare selected) Work(() => seed(engine.OpenNapSharedPath(selected.Name)));
        });
        var client = Page(I18n.Get("Connect", "0eefbbbcecf6"), hits, out var clientFields, out var clientActions);
        OpenNapFederatedSearch? lastSearch = null;
        clientFields.Controls.AddRange([Label(I18n.Get("Server Host:Port (several with ;)", "9ed2ad776d93")), endpoint, Label("Name"), nick, Label(I18n.Get("Access code", "a5422693c2e0")), password]);
        Button(clientFields, "WinMX-Serverlisten …", (_, _) =>
        {
            if (working) return;
            using var servers = new WinMxServersWindow(engine);
            if (servers.ShowDialog(this) != DialogResult.OK) return;
            var selected = string.Join("; ", servers.SelectedEndpoints);
            if (!endpoint.Text.Equals(selected, StringComparison.OrdinalIgnoreCase)) password.Clear();
            endpoint.Text = selected;
            lastSearch = null;
            hits.DataSource = null;
            status.Text = $"{servers.SelectedEndpoints.Length} {I18n.Get("Server selected for the search.", "517b25852419")}";
        });
        query.PlaceholderText = I18n.Get("Finding filename", "d42368a82063");
        var content = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 164, AccessibleName = "OpenNap-Dateikategorie" };
        content.Items.Add(ContentCategories.All);
        content.Items.AddRange(ContentCategories.BuiltIn.ToArray());
        content.SelectedIndex = 0;
        void FilterHits()
        {
            if (lastSearch is not { } results) return;
            var category = content.SelectedIndex > 0 ? content.SelectedItem as string : null;
            var shown = results.Hits.Where(hit => ContentCategories.Matches(hit.File, null, category)).ToArray();
            hits.DataSource = shown;
            status.Text = $"{shown.Length} von {results.Hits.Length} {I18n.Get("Hits ·", "108cf68b84e1")} {results.UnavailableServers.Length} {I18n.Get("Server without a result connection", "4b3d1d90432f")}";
        }
        content.SelectedIndexChanged += (_, _) => FilterHits();
        clientActions.Controls.AddRange([query, content]);
        Button(clientActions, I18n.Get("Search", "dd097e77dd73"), (_, _) => Work(async () =>
        {
            var results = await engine.SearchOpenNapServers(endpoint.Text, nick.Text, password.Text, query.Text, lifetime.Token);
            if (IsDisposed) return;
            lastSearch = results;
            FilterHits();
        }));
        Button(clientActions, I18n.Get("Download …", "76937330d357"), (_, _) => Download());
        Button(clientActions, I18n.Get("Search history …", "16212e94240f"), (_, _) => ShowDownloadHistory());
        var peer = MainWindow.Editor("");
        peer.Width = 125;
        peer.PlaceholderText = I18n.Get("OpenNap users", "a24c9825f1fb");
        clientActions.Controls.Add(peer);
        Button(clientActions, I18n.Get("View releases", "c56146df5f8e"), (_, _) => Work(async () =>
        {
            string user = peer.Text.Trim();
            if (user.Length == 0 && hits.SelectedItem is OpenNapHit selected) user = selected.Nick;
            var browse = await engine.BrowseOpenNap(SelectedServer(), nick.Text, password.Text, user, lifetime.Token);
            if (IsDisposed) return;
            lastSearch = new(browse.Files, []);
            FilterHits();
            if (!browse.Online) status.Text = $"{user} {I18n.Get("According to the server, it is offline or unknown.", "0d58172a8610")}";
        }));
        Button(clientActions, "Hotlist …", (_, _) =>
        {
            string users = peer.Text.Length > 0 ? peer.Text : (hits.SelectedItem as OpenNapHit)?.Nick ?? "";
            ShowHotlist(users, SelectedServer());
        });
        clientActions.Controls.Add(room);
        Button(clientActions, I18n.Get("Rooms …", "d076d9383b34"), (_, _) => Work(async () =>
        {
            var rooms = await engine.OpenNapRooms(SelectedServer(), nick.Text, password.Text, lifetime.Token);
            if (IsDisposed) return;
            if (rooms.Length == 0) { status.Text = I18n.Get("The OpenNap server does not report any rooms.", "d6ea8682231b"); return; }
            using var picker = new Form();
            ServicesWindow.Style(picker, I18n.Get("OpenNap rooms", "eef7c67c010c"), new Size(490, 340));
            var options = new ListBox { Dock = DockStyle.Fill };
            options.DataSource = rooms.Select(item => $"{item.Name} · {item.Members:N0} · {item.Topic}").ToArray();
            var select = MainWindow.Button(I18n.Get("Choose a room", "8cd247b5af7a"), true);
            select.Dock = DockStyle.Bottom;
            select.DialogResult = DialogResult.OK;
            picker.Controls.Add(options);
            picker.Controls.Add(select);
            picker.AcceptButton = select;
            if (picker.ShowDialog(this) == DialogResult.OK && options.SelectedIndex >= 0)
                room.Text = rooms[options.SelectedIndex].Name;
        }));
        Button(clientActions, I18n.Get("Opening a room …", "cfc33c4992ba"), (_, _) =>
        {
            using var chat = new LegacyChatWindow((I18n.Get("OpenNap room", "f840f6c5bca3") + " ") + room.Text, (input, show, presence, token) =>
                engine.OpenNapChat(SelectedServer(), nick.Text, password.Text, room.Text, input, show, token, presence), showMembers: true);
            chat.ShowDialog(this);
        });
        tabs.TabPages.AddRange([host, client]);
        layout.Controls.Add(tabs, 0, 0);
        layout.Controls.Add(status, 0, 1);
        Controls.Add(layout);
        RefreshShares();
        if (engine.OpenNapView() is { } current) endpoint.Text = current.Address + ":" + current.ServerPort;

        OpenNapUploadOptions SelectedUploadOptions() => new((int)uploadSlots.Value, (int)uploadRate.Value);
    }

    private string SelectedServer() => (hits.SelectedItem as OpenNapHit)?.Server ??
        endpoint.Text.Split([';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    private void ShowHotlist(string initial, string server)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, "OpenNap-Hotlist", new Size(525, 350));
        var fields = MainWindow.Toolbar();
        fields.Dock = DockStyle.Top;
        var users = MainWindow.Editor(initial);
        users.Width = 300;
        users.PlaceholderText = I18n.Get("OpenNap names separated by comma", "bd72a4818dbf");
        var start = MainWindow.Button(I18n.Get("Observation", "3a8dcf49bf6b"), true);
        var entries = new ListBox { Dock = DockStyle.Fill };
        var hint = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        hint.Dock = DockStyle.Bottom;
        fields.Controls.AddRange([users, start]);
        dialog.Controls.Add(entries);
        dialog.Controls.Add(fields);
        dialog.Controls.Add(hint);
        CancellationTokenSource? watch = null;
        dialog.FormClosing += (_, _) => watch?.Cancel();
        start.Click += async (_, _) =>
        {
            if (watch is not null) { watch.Cancel(); return; }
            using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            watch = session;
            users.Enabled = false;
            start.Text = I18n.Get("Exit", "60935a92d7da");
            string[] names = users.Text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var statuses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names) statuses[name] = I18n.Get("Waiting for server", "d6983a1c3b14");
            Fill();
            var updates = new Progress<OpenNapPresence>(presence =>
            {
                if (dialog.IsDisposed || watch != session) return;
                statuses[presence.User] = presence.Status switch
                {
                    "online" => "Online",
                    "offline" => "Offline",
                    "rejected" => I18n.Get("Rejected", "a9148e8654e8"),
                    _ => statuses[presence.User] == "Waiting for server" ? I18n.Get("Subscribed", "d25cf6a86b34") : statuses[presence.User]
                };
                Fill();
            });
            try
            {
                hint.Text = server;
                await engine.WatchOpenNapUsers(server, nick.Text, password.Text, names,
                    value => ((IProgress<OpenNapPresence>)updates).Report(value), session.Token);
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or FormatException or OperationCanceledException or System.Net.Sockets.SocketException)
            { if (!dialog.IsDisposed) hint.Text = I18n.Display(error.Message); }
            finally
            {
                watch = null;
                if (!dialog.IsDisposed) { users.Enabled = true; start.Text = I18n.Get("Observation", "3a8dcf49bf6b"); }
            }

            void Fill() => entries.DataSource = statuses.Select(item => $"{item.Key} · {item.Value}").ToArray();
        };
        dialog.ShowDialog(this);
    }

    private void CreateTorrent()
    {
        if (shares.SelectedItem is not OpenNapShare selected) return;
        using var output = new SaveFileDialog { Filter = "BitTorrent (*.torrent)|*.torrent", FileName = selected.Name + ".torrent",
            AddExtension = true, DefaultExt = "torrent" };
        if (output.ShowDialog(this) == DialogResult.OK)
            Work(async () =>
            {
                await engine.CreateOpenNapTorrent(selected.Name, output.FileName, lifetime.Token);
                if (!IsDisposed) status.Text = I18n.Get("The .torrent file was created. Seeding can be started in the upload area.", "6b5b06d2c485");
            });
    }

    private void Download()
    {
        if (hits.SelectedItem is not OpenNapHit selected) return;
        using var output = new SaveFileDialog { FileName = DownloadFileName(selected.File), OverwritePrompt = false };
        if (output.ShowDialog(this) == DialogResult.OK)
            Work(async () =>
            {
                var requested = new OpenNapDownloadInput(selected, output.FileName, selected.Server ?? endpoint.Text, nick.Text);
                var reviewed = ConfirmDownload(this, engine, requested);
                if (reviewed is null) return;
                var received = await engine.DownloadSelectedOpenNap(reviewed, lifetime.Token, password.Text);
                if (!IsDisposed) status.Text = received.FullHashVerified
                    ? I18n.Get("Download it completely. The file checksum is correct.", "8067e51fd953")
                    : I18n.Get("Download it completely. There is no suitable full checksum for this source.", "c11ef97bbf05");
            });
    }

    private void ShowDownloadHistory()
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("OpenNap · Access history", "30d95c9f2fa0"), new Size(960, 495));
        var theme = DesktopAppearance.Current;
        var history = engine.OpenNapDownloads(new(Limit: 64));
        var table = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            BackColor = theme.Surface, ForeColor = theme.Text
        };
        table.Columns.Add(I18n.Get("File", "e9028a569297"), 250);
        table.Columns.Add(I18n.Get("End", "2ddcd606c872"), 135);
        table.Columns.Add("Route", 150);
        table.Columns.Add(I18n.Get("Bytes written", "f9ff7517bd74"), 145);
        table.Columns.Add(I18n.Get("Result", "cd8e22cf7439"), 210);
        foreach (var entry in history.Items)
        {
            string outcome = entry.Outcome switch
            {
                "saved" when entry.ExpectedSha256Verified => I18n.Get("SHA-256 tested", "8b7bb10ee4c0"),
                "saved" when entry.FullHashVerified => I18n.Get("MD5 tested", "fab9ccee4f85"),
                "saved" => I18n.Get("Saved · size checked", "24cc783fcc20"),
                "checksum-rejected" => I18n.Get("Checksum rejected", "d4717d077e62"),
                "source-limit" => I18n.Get("Source at the upload limit", "5a6860b89a6a"),
                "index-failed" => I18n.Get("Index connection failed", "b7e80710dcb9"),
                "route-unavailable" => I18n.Get("Route could not open", "6cdc7837424f"),
                "cancelled" => "Canceled",
                "timed-out" => I18n.Get("Time limit reached", "407e1a8d1790"),
                _ => I18n.Get("File retrieval failed", "4376c94e1179")
            };
            table.Items.Add(new ListViewItem([entry.File, entry.FinishedAt.ToLocalTime().ToString("g"),
                entry.Route?.Name ?? "", $"{entry.WrittenBytes:N0} / {entry.AnnouncedBytes:N0}", outcome]) { Tag = entry });
        }
        var detail = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = theme.Surface, ForeColor = theme.Text, AccessibleName = I18n.Get("Details of the selected OpenNap retrieval", "1379b4e673bc")
        };
        table.SelectedIndexChanged += (_, _) =>
        {
            if (table.SelectedItems.Count == 0 || table.SelectedItems[0].Tag is not OpenNapDownloadReceipt entry)
            {
                detail.Clear();
                return;
            }
            detail.Lines = new[] { $"Proof of proof {entry.Id}", $"Index {entry.Server} · Source {entry.SourceUser}",
                entry.PeerEndpoint is { } peer ? $"Peer {peer}" : null,
                entry.Outcome == "saved" ? $"File {entry.Destination}" : $"Planned objective {entry.Destination}",
                entry.FullMd5 is { } md5 ? $"Calculated MD5 {md5}" : null, entry.Sha256 is { } sha ? $"Calculated SHA-256 {sha}" : null,
                entry.RejectedAlgorithm is { } algorithm ? $"{algorithm.ToUpperInvariant()} Rejected · {entry.RejectedDigest}" : null,
                entry.ReviewedRevision is { } revision ? $"Preview {revision}" : null,
                entry.SearchOrigin is { } origin ? $"Search {origin.RunId} · Version {origin.Revision} · Hits {origin.HitIndex + 1} · Source {origin.SourceIndex + 1}" : null
            }.OfType<string>().ToArray();
        };
        var summary = MainWindow.MakeLabel(history.HistoryWriteFailed ? I18n.Get("The last document could not be stored.", "c33667d8bf3d") :
            history.Total == 0 ? I18n.Get("No retrieval documents have yet been stored.", "6084c7244da3") : $"{history.Total} Stored search documents", theme.Muted);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 56));
        layout.RowStyles.Add(new(SizeType.Percent, 44));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(summary, 0, 0);
        layout.Controls.Add(table, 0, 1);
        layout.Controls.Add(detail, 0, 2);
        layout.Controls.Add(close, 0, 3);
        dialog.Controls.Add(layout);
        if (table.Items.Count > 0) table.Items[0].Selected = true;
        dialog.ShowDialog(this);
    }

    internal static OpenNapDownloadInput? ConfirmDownload(IWin32Window owner, Engine engine, OpenNapDownloadInput request)
    {
        var first = engine.PreviewOpenNapDownload(request);
        using var dialog = ServicesWindow.Dialog(I18n.Get("Confirm OpenNap call", "0852973e0dbc"), new Size(690, 252));
        var grid = ServicesWindow.Grid(dialog, 6);
        var route = first.Connection == "protected-legacy" ? I18n.Get("Protected Legacy Connection", "f516d7a85fa9") : I18n.Get("Local OpenNap service", "d45bc2b2b76e");
        var location = MainWindow.Editor(first.Destination);
        location.ReadOnly = true;
        ServicesWindow.Row(grid, "Zieldatei", location, 0);
        ServicesWindow.Row(grid, I18n.Get("Source", "0378894a522e"), MainWindow.MakeLabel($"{first.SourceUser} · {first.Server}", DesktopAppearance.Current.Text), 1);
        ServicesWindow.Row(grid, I18n.Get("Interconnection path", "421a0fc3e812"), MainWindow.MakeLabel(route, DesktopAppearance.Current.Text), 2);
        var verify = new CheckBox { Text = I18n.Get("Require full MD5 matching", "1b89a034a5de"), Checked = first.RequireFullHash,
            Enabled = request.Hit?.Nick != "MultiTunnelDL" };
        ServicesWindow.Row(grid, I18n.Get("File check", "06e21388e1b9"), verify, 3);
        var sha256 = MainWindow.Editor(first.ExpectedSha256 ?? "");
        sha256.MaxLength = 64;
        sha256.PlaceholderText = I18n.Get("Optional SHA-256 nominal value", "3946318360f2");
        ServicesWindow.Row(grid, "SHA-256", sha256, 4);
        var start = MainWindow.Button(I18n.Get("Starting the download", "50cdd3940583"), true);
        ServicesWindow.Actions(dialog, grid, start, 5);
        OpenNapDownloadInput? reviewed = null;
        start.Click += (_, _) =>
        {
            try
            {
                var selection = request with { RequireFullHash = verify.Checked,
                    ExpectedSha256 = string.IsNullOrWhiteSpace(sha256.Text) ? null : sha256.Text };
                var plan = engine.PreviewOpenNapDownload(selection);
                reviewed = selection with { ExpectedRevision = plan.Revision };
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { MessageBox.Show(dialog, error.Message, "OpenNap", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? reviewed : null;
    }

    internal static string DownloadFileName(string path)
    {
        var name = Path.GetFileName(path);
        return string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
    }

    private static TabPage Page(string title, Control content, out FlowLayoutPanel fields, out FlowLayoutPanel actions)
    {
        var page = new TabPage(title);
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(8) };
        table.RowStyles.Add(new(SizeType.AutoSize));
        table.RowStyles.Add(new(SizeType.AutoSize));
        table.RowStyles.Add(new(SizeType.Percent, 100));
        fields = MainWindow.Toolbar();
        actions = MainWindow.Toolbar();
        fields.WrapContents = actions.WrapContents = true;
        table.Controls.Add(fields, 0, 0);
        table.Controls.Add(actions, 0, 1);
        table.Controls.Add(content, 0, 2);
        page.Controls.Add(table);
        return page;
    }

    private static Label Label(string text) => MainWindow.MakeLabel(text, DesktopAppearance.Current.Text);
    private static void Button(Control host, string title, EventHandler action)
    {
        var button = MainWindow.Button(title);
        button.Click += action;
        host.Controls.Add(button);
    }

    private static int Port(TextBox field) => ushort.TryParse(field.Text, out ushort number) ? number :
        throw new FormatException(I18n.Get("Enter a port between 0 and 65535.", "670ab9f3382d"));

    private void RefreshShares()
    {
        var current = engine.OpenNapView();
        shares.DataSource = current?.Shares ?? [];
        status.Text = current is null ? I18n.Get("Servers from", "dbbf1a27c0f7") :
            $"Index {current.Address}:{current.ServerPort} {I18n.Get("· Files", "0ff32b016316")} {current.Address}:{current.DataPort} · {current.Clients} Clients · {current.UploadOptions.PerUser} {I18n.Get("Uploads per user", "315f1e040fbd")}";
    }

    private void ShowUploadStatus()
    {
        using var dialog = ServicesWindow.Dialog("OpenNap-Uploads", new Size(945, 415));
        using var timer = new System.Windows.Forms.Timer { Interval = 750 };
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true, MultiSelect = false,
            BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text };
        list.Columns.Add(I18n.Get("File", "e9028a569297"), 212);
        list.Columns.Add(I18n.Get("Users", "47bb1a1f0662"), 121);
        list.Columns.Add(I18n.Get("Starting position", "e50620dd7411"), 100);
        list.Columns.Add(I18n.Get("Bytes sent", "d9d4d4c86de5"), 119);
        list.Columns.Add(I18n.Get("Date", "9d91e4d4f263"), 133);
        list.Columns.Add("Status", 179);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        var info = MainWindow.MakeLabel("", ForeColor);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(info, 0, 0);
        layout.Controls.Add(list, 0, 1);
        OpenNapReservedUpload[] reservations = [];
        OpenNapActiveUpload[] transfers = [];
        OpenNapUploadReceipt[] receipts = [];
        var actions = MainWindow.Toolbar();
        var cancel = MainWindow.Button(I18n.Get("Cancel reservation", "cdb5a6183250"));
        cancel.Enabled = false;
        list.SelectedIndexChanged += (_, _) =>
        {
            var picked = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag : null;
            cancel.Enabled = picked is OpenNapReservedUpload or OpenNapActiveUpload { StopReason: null };
            cancel.Text = picked is OpenNapActiveUpload ? I18n.Get("Stop uploading", "e0019eba5a57") : I18n.Get("Cancel reservation", "cdb5a6183250");
        };
        cancel.Click += (_, _) =>
        {
            if (list.SelectedItems.Count == 0) return;
            switch (list.SelectedItems[0].Tag)
            {
                case OpenNapReservedUpload entry: engine.CancelOpenNapReservation(entry.Id); break;
                case OpenNapActiveUpload transfer: engine.StopOpenNapUpload(transfer.Id); break;
            }
            Update();
        };
        actions.Controls.AddRange([cancel, close]);
        layout.Controls.Add(actions, 0, 2);
        dialog.Controls.Add(layout);
        timer.Tick += (_, _) => Update();
        Update();
        timer.Start();
        dialog.ShowDialog(this);

        void Update()
        {
            var overview = engine.OpenNapView();
            var currentReservations = overview?.ReservedUploads ?? [];
            var currentTransfers = overview?.Transfers ?? [];
            var history = engine.OpenNapUploads(limit: 128);
            var currentReceipts = (overview?.RecentUploads ?? []).Concat(history.Items).DistinctBy(entry =>
                entry.Id ?? $"{entry.StartedAt:O}|{entry.User}|{entry.File}|{entry.Offset}|{entry.Outcome}")
                .OrderByDescending(entry => entry.FinishedAt).Take(128).ToArray();
            info.Text = overview is null ? $"{history.Total:N0} {I18n.Get("stored upload documents · server from", "9dd08bf8c644")}" :
                $"{overview.ActiveUploads:N0} {I18n.Get("active ·", "510534f13396")} {currentReservations.Length:N0} {I18n.Get("reserved ·", "14ddca971baf")} " +
                $"{overview.UploadedBytes:N0} {I18n.Get("Bytes sent ·", "785af501786c")} {overview.UploadLimitRejections:N0} {I18n.Get("Rejected due to upload limit", "decc3969ba3b")}";
            if (history.HistoryWriteFailed) info.Text += (" " + I18n.Get("· History could not be saved", "cad14f4fcc61"));
            if (reservations.SequenceEqual(currentReservations) && transfers.SequenceEqual(currentTransfers) &&
                receipts.SequenceEqual(currentReceipts)) return;
            reservations = currentReservations;
            transfers = currentTransfers;
            receipts = currentReceipts;
            string? selected = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Name : null;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var transfer in transfers)
                    list.Items.Add(new ListViewItem([transfer.File, transfer.User, transfer.Offset.ToString("N0"),
                        transfer.BytesSent.ToString("N0"), transfer.StartedAt.ToLocalTime().ToString("g"),
                        transfer.StopReason is null ? I18n.Get("Transfer", "8b9155e98674") : I18n.Get("Is terminated", "417fd413ffe6")]) { Name = transfer.Id, Tag = transfer });
                foreach (var entry in reservations)
                    list.Items.Add(new ListViewItem([entry.File, entry.User, "—", "—", entry.RequestedAt.ToLocalTime().ToString("g"),
                        I18n.Get("Reserved", "10814cd60f70")]) { Name = entry.Id, Tag = entry, ToolTipText = $"{I18n.Get("Runs around", "8880d1f38f79")} {entry.ExpiresAt.ToLocalTime():T} ab." });
                if (!string.IsNullOrEmpty(selected) && list.Items[selected] is { } selectedRow) selectedRow.Selected = true;
                foreach (var receipt in receipts)
                {
                    string result = receipt.Outcome switch
                    {
                        "full-file-sent" => I18n.Get("Entire file sent", "2c6bac3876ad"), "range-sent" => I18n.Get("Sub-area sent", "5bad85c0dced"), "revoked" => I18n.Get("Release removed", "b2c2b4834ea5"),
                        "session-ended" => I18n.Get("Users have separated", "e6cb34062790"), "cancelled" => "Canceled", "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"),
                        "file-unavailable" => I18n.Get("File not available", "4fcf8f1b4abc"), "file-changed" => I18n.Get("File changed", "fa32c9b66b61"),
                        "reservation-expired" => I18n.Get("Reservation expired", "02b2e6e976a4"), "limit-changed" => I18n.Get("Upload limit changed", "dc99ef92a133"),
                        "operator-cancelled" => I18n.Get("Reservation cancelled", "28f41e27bf67"), "operator-stopped" => I18n.Get("Upload stopped", "a0568d5df8e7"),
                        "offset-at-end" => I18n.Get("Request at the end of the file", "c9c9ee3f5193"), "peer-disconnected" => I18n.Get("Peer connection terminated", "161edea39a8a"), _ => I18n.Get("Transmission error", "07f60894c160")
                    };
                    list.Items.Add(new ListViewItem([receipt.File, receipt.User ?? "—", receipt.Offset.ToString("N0"),
                        receipt.BytesSent.ToString("N0"), receipt.FinishedAt.ToLocalTime().ToString("g"), result])
                        {
                            ToolTipText = $"MD5 {receipt.Md5}" + (receipt.Id is { } id ? $" · ID {id}" : "") +
                                (receipt.VerifiedBlocks is { } blocks ? $" · {blocks:N0} Blocks tested with SHA-256" : "") +
                                (receipt.RejectedBlockOffset is { } rejected ? $" · Block from byte {rejected:N0} abgewiesen" : "")
                        });
                }
            }
            finally { list.EndUpdate(); }
        }
    }

    private async void Work(Func<Task> action)
    {
        if (working) return;
        working = true;
        try { await action(); }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or
            System.Net.Sockets.SocketException or OperationCanceledException or ArgumentException)
        { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        finally { working = false; }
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
}

internal sealed class LegacyChatWindow : Form
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<string> messages = Channel.CreateBounded<string>(32);

    internal LegacyChatWindow(string title, Func<ChannelReader<string>, Action<string>, CancellationToken, Task> connect)
        : this(title, (reader, append, _, cancellation) => connect(reader, append, cancellation), showMembers: false)
    {
    }

    internal LegacyChatWindow(string title,
        Func<ChannelReader<string>, Action<string>, Action<OpenNapRoomPresence>, CancellationToken, Task> connect, bool showMembers)
    {
        ServicesWindow.Style(this, title, new Size(showMembers ? 845 : 680, 480));
        var history = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true };
        var message = MainWindow.Editor("");
        message.Width = 390;
        message.MaxLength = 300;
        var send = MainWindow.Button(I18n.Get("Send", "079bef4e232f"));
        send.Click += (_, _) =>
        {
            if (message.Text.Trim() is { Length: > 0 } body && messages.Writer.TryWrite(body)) message.Clear();
        };
        var input = MainWindow.Toolbar();
        input.Controls.AddRange([message, send]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(8) };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(history, 0, 0);
        layout.Controls.Add(input, 0, 1);
        var people = new ListBox { Dock = DockStyle.Fill };
        var topic = MainWindow.MakeLabel(I18n.Get("Connected to the room …", "a10a231bd710"), DesktopAppearance.Current.Muted);
        topic.Dock = DockStyle.Top;
        topic.MaximumSize = new(210, 0);
        if (showMembers)
        {
            layout.ColumnCount = 2;
            layout.ColumnStyles.Add(new(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new(SizeType.Absolute, 215));
            var room = new Panel { Dock = DockStyle.Fill };
            room.Controls.Add(people);
            room.Controls.Add(topic);
            layout.Controls.Add(room, 1, 0);
            layout.SetRowSpan(room, 2);
            send.Enabled = false;
        }
        else
        {
            people.Dispose();
            topic.Dispose();
        }
        Controls.Add(layout);
        AcceptButton = send;
        Shown += Connect;

        async void Connect(object? sender, EventArgs args)
        {
            try { await connect(messages.Reader, Append, DisplayRoom, lifetime.Token); }
            catch (Exception error) when (error is IOException or FormatException or InvalidDataException or System.Net.Sockets.SocketException or OperationCanceledException)
            { if (!IsDisposed && !lifetime.IsCancellationRequested) Append(error.Message); }
            finally { if (!IsDisposed) send.Enabled = false; }
        }

        void DisplayRoom(OpenNapRoomPresence state)
        {
            if (!showMembers) return;
            Post(() =>
            {
                if (people.IsDisposed) return;
                string members = state.ListComplete ? $"{state.Members.Length:N0} Participants" : I18n.Get("List of participants is loaded …", "5fbad0eeb986");
                topic.Text = string.IsNullOrWhiteSpace(state.Topic) ? members : state.Topic + Environment.NewLine + members;
                people.DataSource = state.Members.Select(member => $"{member.Name} · {member.Shares:N0} {I18n.Get("Files", "09cce161bf4c")}").ToArray();
                send.Enabled = state.Joined;
            });
        }

        void Append(string line)
        {
            Post(() =>
            {
                if (history.IsDisposed) return;
                if (history.Items.Count >= 500) history.Items.RemoveAt(0);
                history.Items.Add(line);
                history.TopIndex = history.Items.Count - 1;
            });
        }

        void Post(Action update)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            try { BeginInvoke(update); }
            catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        base.OnFormClosing(args);
        if (!args.Cancel)
        {
            lifetime.Cancel();
            messages.Writer.TryComplete();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) lifetime.Dispose();
        base.Dispose(disposing);
    }
}
