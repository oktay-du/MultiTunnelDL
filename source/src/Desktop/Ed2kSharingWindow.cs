using MultiTunnelDL.Core;

internal sealed class Ed2kSharingWindow : Form
{
    internal Ed2kSharingWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · eD2k releases", "a5e0610cf458"), new Size(880, 530));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new(700, 430);

        var theme = DesktopAppearance.Current;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        var description = MainWindow.MakeLabel(I18n.Get("Select Direct Link, Publish to an eD2k server or Kad source message for the file hash.", "1bd2c197635e"), theme.Muted);
        description.MaximumSize = new(650, 0);
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, BackColor = theme.Surface, ForeColor = theme.Text
        };
        list.Columns.Add(I18n.Get("File", "e9028a569297"), 190);
        list.Columns.Add(I18n.Get("Size (bytes)", "2bf24641b4d8"), 110);
        list.Columns.Add("eD2k-Hash", 260);
        list.Columns.Add(I18n.Get("Local path", "32da05b0f7ff"), 295);
        var addFiles = MainWindow.Button(I18n.Get("Select files …", "62501176675d"));
        var addFolder = MainWindow.Button(I18n.Get("Check the folder …", "516f919ec295"));
        var copy = MainWindow.Button(I18n.Get("Copy link", "6a752b442eff"));
        var verify = MainWindow.Button(I18n.Get("Check the file", "cab533ca5adb"));
        var remove = MainWindow.Button(I18n.Get("Remove release", "e8de201a0efb"));
        var uploads = MainWindow.Button(I18n.Get("Upload history …", "441dc56e2c1e"));
        uploads.Click += (_, _) => ShowUploads(engine, this);
        var activity = MainWindow.Button(I18n.Get("Reception and waiting list …", "502bc578c013"));
        activity.Click += (_, _) => ShowActivity(engine, this);
        var start = MainWindow.Button(I18n.Get("Start receiving", "db60a0ae8d5e"), true);
        var stop = MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb"));
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175, AccessibleName = "eD2k-Freigabemodus" };
        mode.Items.AddRange([I18n.Get("Direct link", "c8b1d743d7f3"), "eD2k-Server (LowID)", I18n.Get("Kad source reporting", "1a19ce5380a9")]);
        mode.SelectedIndex = 0;
        var rate = new NumericUpDown { Minimum = 1, Maximum = 100000, Width = 75, Value = 256, AccessibleName = "Uploadlimit in KiB/s" };
        var status = MainWindow.MakeLabel("", theme.Muted);
        var feedback = MainWindow.MakeLabel(" ", theme.Text);
        var forwarded = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = 75, Value = 4662,
            AccessibleName = I18n.Get("Forwarded TCP port of the VPN", "a2855938f155") };
        var observer = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 185,
            AccessibleName = I18n.Get("Second protected route to the cross-check", "72be19825d60"), DisplayMember = nameof(RouteServiceChoice.Name) };
        observer.DataSource = engine.BrowserRoutes().Where(route => route.Id != Engine.LauncherWindowsVpn &&
            !route.Id.StartsWith("tor-", StringComparison.Ordinal)).ToArray();
        var kadOptions = Actions(MainWindow.MakeLabel("VPN-TCP-Port", theme.Text), forwarded,
            MainWindow.MakeLabel(I18n.Get("Counter-sample on", "b0679d828c38"), theme.Text), observer);
        status.MaximumSize = feedback.MaximumSize = new(650, 0);
        grid.Controls.Add(description, 0, 0);
        grid.Controls.Add(Actions(addFiles, addFolder, copy, verify, remove, activity, uploads), 0, 1);
        grid.Controls.Add(list, 0, 2);
        grid.Controls.Add(Actions(MainWindow.MakeLabel("Uploadlimit (KiB/s)", theme.Text), rate, mode, start, stop), 0, 3);
        grid.Controls.Add(kadOptions, 0, 4);
        grid.Controls.Add(status, 0, 5);
        grid.Controls.Add(feedback, 0, 6);
        Controls.Add(grid);

        CancellationTokenSource? preparing = null;
        var refresh = new System.Windows.Forms.Timer { Interval = 750 };
        refresh.Tick += (_, _) => RefreshStatus();
        FormClosing += (_, _) => preparing?.Cancel();
        Disposed += (_, _) => refresh.Dispose();
        Shown += (_, _) => refresh.Start();
        list.SelectedIndexChanged += (_, _) => RefreshStatus();
        mode.SelectedIndexChanged += (_, _) => RefreshStatus();
        addFiles.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, CheckFileExists = true, Title = I18n.Get("Select files for eD2k sharing", "63f073c39c31") };
            if (picker.ShowDialog(this) == DialogResult.OK) await Prepare(picker.FileNames);
        };
        addFolder.Click += async (_, _) =>
        {
            try
            {
                using var picker = new FolderBrowserDialog { Description = I18n.Get("Select the folder for preview", "7d3499c41bb8") };
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                var paths = Ed2kShareFiles.PreviewFolder(picker.SelectedPath);
                if (paths.Length == 0) { feedback.Text = I18n.Get("The folder does not contain selectable files.", "59c37f0a0f20"); return; }
                var selection = PickFolderFiles(paths);
                if (selection.Length > 0) await Prepare(selection);
            }
            catch (Exception error) when (FileError(error)) { if (!IsDisposed) feedback.Text = I18n.Display(error.Message); }
        };
        verify.Click += async (_, _) =>
        {
            if (preparing is not null || list.SelectedItems.Count == 0) return;
            string path = list.SelectedItems[0].Name;
            using var operation = new CancellationTokenSource();
            preparing = operation;
            feedback.Text = I18n.Get("The saved release is compared with the file …", "b83f149ead68");
            RefreshStatus();
            try
            {
                var check = await engine.VerifyEd2kShare(path, operation.Token);
                if (!IsDisposed) feedback.Text = check.Matches
                    ? $"{check.Name} {I18n.Get("matches the saved release.", "ff3f677249b8")}"
                    : $"{check.Name} {I18n.Get("Deviates in size or checksum from the stored release.", "163667d3218d")}";
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileError(error)) { if (!IsDisposed) feedback.Text = I18n.Display(error.Message); }
            finally
            {
                preparing = null;
                if (!IsDisposed) RefreshStatus();
            }
        };
        remove.Click += (_, _) => Run(() =>
        {
            if (list.SelectedItems.Count == 0) return;
            engine.RemoveEd2kShare(list.SelectedItems[0].Name);
            RefreshShares();
            feedback.Text = I18n.Get("Release removed. The file remains in the location.", "9bc8d06dd790");
        });
        copy.Click += (_, _) => Run(() =>
        {
            if (list.SelectedItems.Count == 0) return;
            string link = engine.Ed2kShareLink(list.SelectedItems[0].Name);
            Clipboard.SetText(link);
            feedback.Text = link.Contains("|sources,", StringComparison.Ordinal)
                ? I18n.Get("Copy the link with the current reception port.", "9df093645375")
                : I18n.Get("File link without active reception port copied.", "f674310d4d89");
        });
        start.Click += (_, _) => Run(() =>
        {
            if (mode.SelectedIndex == 2)
            {
                var route = observer.SelectedItem as RouteServiceChoice
                    ?? throw new FormatException(I18n.Get("Select a second route for the Kad counter-rehearsal.", "82b8f3fe93cf"));
                engine.StartEd2kKadSharing((int)rate.Value, (int)forwarded.Value, route.Id);
                feedback.Text = I18n.Get("Kad reports confirmed sources of reception for the file hash, and after stopping, entries can be temporarily on the network.", "f2a932360a70");
            }
            else
            {
                bool publish = mode.SelectedIndex == 1;
                engine.StartEd2kSharing((int)rate.Value, publish);
                feedback.Text = publish ? I18n.Get("Server sharing ends when file selection changes.", "c2f4fa6a27e0")
                    : I18n.Get("With the reception port open, you can copy the direct link with Source.", "dde0a9d34208");
            }
            RefreshStatus();
        });
        stop.Click += async (_, _) =>
        {
            stop.Enabled = false;
            try { await engine.StopEd2kSharing(); }
            catch (Exception error) when (FileError(error)) { if (!IsDisposed) feedback.Text = I18n.Display(error.Message); }
            if (!IsDisposed) RefreshStatus();
        };
        RefreshShares();

        async Task Prepare(string[] paths)
        {
            using var operation = new CancellationTokenSource();
            preparing = operation;
            feedback.Text = I18n.Get("File size and eD2k checksum are determined …", "45776270044a");
            RefreshStatus();
            try
            {
                var entries = await ReleasePrompt.Try(this,revision=>engine.AddEd2kShares(paths, operation.Token,revision));
                if (!IsDisposed) feedback.Text = $"{entries.Length} {I18n.Get("file(s) stored.", "44749c36d31d")}";
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FileError(error)) { if (!IsDisposed) feedback.Text = I18n.Display(error.Message); }
            finally
            {
                preparing = null;
                if (!IsDisposed) RefreshShares();
            }
        }

        string[] PickFolderFiles(string[] paths)
        {
            using var preview = new Form();
            ServicesWindow.Style(preview, I18n.Get("Select files in the folder", "d397f005a315"), new Size(650, 450));
            var choices = new CheckedListBox
            {
                Dock = DockStyle.Fill, CheckOnClick = true, BackColor = theme.Surface, ForeColor = theme.Text
            };
            choices.Items.AddRange(paths.Take(200).Select(path => (object)Path.GetFileName(path)).ToArray());
            var import = MainWindow.Button(I18n.Get("Release marked", "dc6bfa102506"), true);
            import.DialogResult = DialogResult.OK;
            import.Enabled = false;
            choices.ItemCheck += (_, args) => import.Enabled = choices.CheckedItems.Count +
                (args.NewValue == CheckState.Checked ? 1 : -1) > 0;
            var actions = Actions(import);
            actions.Dock = DockStyle.Bottom;
            var hint = MainWindow.MakeLabel(paths.Length > 200 ? I18n.Get("The preview shows up to 200 files. Subfolders remain outside.", "e88442cbde38")
                : I18n.Get("Mark the files you want to share. The preview includes this folder.", "5f27ed48df92"), theme.Muted);
            hint.Dock = DockStyle.Top;
            preview.Controls.Add(choices);
            preview.Controls.Add(hint);
            preview.Controls.Add(actions);
            return preview.ShowDialog(this) == DialogResult.OK
                ? choices.CheckedIndices.Cast<int>().Select(index => paths[index]).ToArray() : [];
        }

        void RefreshShares()
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in engine.Ed2kShares())
                    list.Items.Add(new ListViewItem([entry.Name, entry.Size.ToString("N0"), entry.Digest, entry.Path]) { Name = entry.Path });
            }
            finally { list.EndUpdate(); }
            RefreshStatus();
        }

        void RefreshStatus()
        {
            var current = engine.Ed2kShareStatus();
            var incoming = engine.PeerIngressStatus()[mode.SelectedIndex==2 ? 1 : 0];
            status.Text = string.Join(" · ", new[] { incoming.Status, current.Detail, current.Route, current.Endpoint, current.Server,
                current.LowId is uint id ? $"LowID {id} · {current.Offered:N0} gemeldet" : null,
                current.KadVisibleFiles > 0 ? $"{current.KadVisibleFiles:N0} Reported by the CAD" : null,
                current.IncomingPeerConnections > 0 ? $"{current.VerifiedPeerHandshakes:N0}/{current.IncomingPeerConnections:N0} incoming eD2k handshakes" : null,
                current.CallbackConnections > 0 ? $"{current.VerifiedCallbackHandshakes:N0}/{current.CallbackConnections:N0} Callback-Handshakes" : null,
                current.WaitingFiles is { Length: > 0 } waiting ? $"{waiting.Length} Uploads waiting" : null, current.ActiveFile,
                current.Uploaded > 0 ? $"{current.Uploaded:N0} Bytes transferred" : null,
                current.HistoryWriteFailed ? I18n.Get("Upload history could not be saved", "78f0c076d4b4") : null }.OfType<string>());
            addFiles.Enabled = addFolder.Enabled = preparing is null;
            copy.Enabled = list.SelectedItems.Count > 0;
            verify.Enabled = remove.Enabled = copy.Enabled && preparing is null;
            rate.Enabled = !current.Running;
            mode.Enabled = !current.Running;
            kadOptions.Visible = mode.SelectedIndex == 2;
            forwarded.Enabled = observer.Enabled = !current.Running;
            if (incoming.ReceivingAllowed && incoming.ConfirmedAt == null) status.Text += " · " + incoming.Requirement;
            start.Enabled = incoming.ReceivingAllowed && !current.Running && preparing is null && list.Items.Count > 0;
            stop.Enabled = current.Running;
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception error) when (FileError(error) || error is System.Runtime.InteropServices.ExternalException)
            { feedback.Text = I18n.Display(error.Message); }
        }

        static bool FileError(Exception error) => error is IOException or FormatException or UnauthorizedAccessException or ArgumentException;
    }

    private static void ShowActivity(Engine engine, Form owner)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("eD2k · Reception and waiting list", "2f3e12ddf052"), new Size(845, 450));
        using var timer = new System.Windows.Forms.Timer { Interval = 750 };
        var summary = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
        var queue = ActivityList(("Position", 75), (I18n.Get("File", "e9028a569297"), 290), ("Status", 160), (I18n.Get("Requested", "f3683ed5bb6c"), 156));
        queue.MultiSelect = false;
        queue.HideSelection = false;
        var publications = ActivityList((I18n.Get("File", "e9028a569297"), 230), ("Status", 210), (I18n.Get("Server or source", "c95aa4b200e5"), 162), (I18n.Get("Date", "9d91e4d4f263"), 136));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var queuePage = new TabPage("Uploads");
        var publicationPage = new TabPage(I18n.Get("Release notifications", "7491509eb067"));
        queuePage.Controls.Add(queue);
        publicationPage.Controls.Add(publications);
        tabs.TabPages.AddRange([queuePage, publicationPage]);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        Ed2kQueuedUpload[] lastQueue = [];
        Ed2kPublicationReceipt[] lastPublications = [];
        var cancelUpload = MainWindow.Button(I18n.Get("Cancel waiting upload", "58510bcc3eae"));
        cancelUpload.Enabled = false;
        queue.SelectedIndexChanged += (_, _) => UpdateActions();
        tabs.SelectedIndexChanged += (_, _) => UpdateActions();
        cancelUpload.Click += (_, _) =>
        {
            if (queue.SelectedItems.Count == 0 || queue.SelectedItems[0].Tag is not Ed2kQueuedUpload { Position: > 0 } entry) return;
            if (!engine.CancelWaitingEd2kUpload(entry.Id))
                MessageBox.Show(dialog, I18n.Get("The selected upload was no longer in the waiting list.", "f6ec0fa23e04"), "Uploadwarteschlange");
            Update();
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(summary, 0, 0);
        layout.Controls.Add(tabs, 0, 1);
        var history = MainWindow.Button(I18n.Get("Publication history …", "6426a653be97"));
        history.Click += (_, _) => ShowPublicationHistory(engine, dialog);
        layout.Controls.Add(Actions(cancelUpload, history, close), 0, 2);
        dialog.Controls.Add(layout);
        timer.Tick += (_, _) => Update();
        Update();
        timer.Start();
        dialog.ShowDialog(owner);

        void Update()
        {
            var status = engine.Ed2kShareStatus();
            summary.Text = status.Detail;
            if (!lastQueue.SequenceEqual(status.UploadQueue))
            {
                string? selected = queue.SelectedItems.Count > 0 ? queue.SelectedItems[0].Name : null;
                lastQueue = status.UploadQueue;
                ReplaceRows(queue, lastQueue.Select(entry => new ListViewItem([
                    entry.Position == 0 ? "Active" : entry.Position.ToString(), entry.File,
                    entry.Phase switch { "sending" => $"Transferred · {entry.BytesSent:N0} Bytes", "verifying" => I18n.Get("Checked file", "09cf8506a01c"), "revoking" => I18n.Get("Release is terminated", "7768b164d01c"), _ => "Waiting" },
                    entry.RequestedAt.ToLocalTime().ToString("G")])
                    { Name = entry.Id, Tag = entry, ToolTipText = $"eD2k {entry.Digest}" }));
                if (selected is not null && queue.Items[selected] is { } item) item.Selected = true;
                UpdateActions();
            }
            if (!lastPublications.SequenceEqual(status.Publications))
            {
                lastPublications = status.Publications;
                ReplaceRows(publications, lastPublications.Select(entry => new ListViewItem([entry.File,
                    entry.Phase switch
                    {
                        "offer-sent" => I18n.Get("Offer sent", "a841ac67a07c"), "source-observed" => $"Source in {entry.ConfirmingNodes} Kd-node reported",
                        _ => I18n.Get("Kad source unconfirmed", "c50de9e8de48")
                    }, entry.Server ?? entry.Endpoint ?? "", entry.CheckedAt.ToLocalTime().ToString("G")]) { ToolTipText = $"eD2k {entry.Digest}" }));
            }
        }

        void UpdateActions() => cancelUpload.Enabled = tabs.SelectedTab == queuePage && queue.SelectedItems.Count > 0 &&
            queue.SelectedItems[0].Tag is Ed2kQueuedUpload { Position: > 0 };

        static ListView ActivityList(params (string Text, int Width)[] columns)
        {
            var list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true,
                BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
            };
            foreach (var (text, width) in columns) list.Columns.Add(text, width);
            return list;
        }

        static void ReplaceRows(ListView list, IEnumerable<ListViewItem> items)
        {
            list.BeginUpdate();
            try { list.Items.Clear(); list.Items.AddRange(items.ToArray()); }
            finally { list.EndUpdate(); }
        }
    }

    private static void ShowPublicationHistory(Engine engine, Form owner)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("eD2k · Publication history", "91e9f6d7129d"), new Size(920, 510));
        var theme = DesktopAppearance.Current;
        var page = engine.Ed2kPublicationHistory();
        var rounds = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            ShowItemToolTips = true, BackColor = theme.Surface, ForeColor = theme.Text, HideSelection = false
        };
        rounds.Columns.Add(I18n.Get("End", "2ddcd606c872"), 135);
        rounds.Columns.Add(I18n.Get("Mode mode", "45517c77e57e"), 95);
        rounds.Columns.Add("Route", 145);
        rounds.Columns.Add(I18n.Get("Result", "cd8e22cf7439"), 325);
        rounds.Columns.Add(I18n.Get("Selected files", "48c4e61ebf73"), 150);
        foreach (var round in page.Items)
        {
            string result = round.Outcome switch
            {
                "offer-sent" => I18n.Get("Offer sent to the server", "cfad488ba872"),
                "source-observed" => I18n.Get("Per Kad visible sources", "0229bd60919e"),
                "cancelled" => "Canceled",
                "offer-unconfirmed" => I18n.Get("Server offer unconfirmed", "859413125ac2"),
                "publication-failed" => I18n.Get("Mistakes in Kad publication", "e26e0cc07cf7"),
                _ => I18n.Get("Kad source unconfirmed", "c50de9e8de48")
            };
            rounds.Items.Add(new ListViewItem([round.FinishedAt.ToLocalTime().ToString("g"),
                round.Mode == "server-lowid" ? "LowID" : "Kad", round.RouteName, result, round.SelectedFiles.ToString("N0")])
            { Tag = round, ToolTipText = $"{I18n.Get("Runway", "638fdb58a4f0")} {round.RunId} {I18n.Get("· Proof of proof", "ac8892e7bd69")} {round.Id}" });
        }
        var detail = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = theme.Surface, ForeColor = theme.Text, AccessibleName = I18n.Get("File documents of the selected publication", "ce94d9e23871")
        };
        rounds.SelectedIndexChanged += (_, _) =>
        {
            if (rounds.SelectedItems.Count == 0 || rounds.SelectedItems[0].Tag is not Ed2kPublicationRound selected)
            {
                detail.Clear();
                return;
            }
            var heading = new[] { selected.Target, selected.LowId is uint id ? $"LowID {id}" : null, $"Runway {selected.RunId}" };
            detail.Lines = [string.Join(" · ", heading.OfType<string>()), ..selected.Files.Select(file =>
                $"{file.File} · {file.Digest} · {(selected.Mode == "server-lowid" ? I18n.Get("Offer sent", "a841ac67a07c") : $"{file.ConfirmingNodes} Confirmatory Kad nodes")}")];
        };
        var status = MainWindow.MakeLabel(page.HistoryWriteFailed ? I18n.Get("The last message could not be saved.", "4aa59495b08d") :
            page.Total == 0 ? I18n.Get("No publication documents have yet been stored.", "915ac72cc6b8") : $"{page.Total} Stored publication documents", theme.Muted);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 56));
        layout.RowStyles.Add(new(SizeType.Percent, 44));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(status, 0, 0);
        layout.Controls.Add(rounds, 0, 1);
        layout.Controls.Add(detail, 0, 2);
        layout.Controls.Add(Actions(close), 0, 3);
        dialog.Controls.Add(layout);
        if (rounds.Items.Count > 0) rounds.Items[0].Selected = true;
        dialog.ShowDialog(owner);
    }

    private static void ShowUploads(Engine engine, Form owner)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("eD2k upload history", "86274ef80818"), new Size(1020, 425));
        var view = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true,
            BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
        };
        view.Columns.Add(I18n.Get("File", "e9028a569297"), 213);
        view.Columns.Add(I18n.Get("End", "2ddcd606c872"), 137);
        view.Columns.Add(I18n.Get("Mode mode", "45517c77e57e"), 111);
        view.Columns.Add("Route", 104);
        view.Columns.Add(I18n.Get("Waiting period", "7318a991741e"), 94);
        view.Columns.Add(I18n.Get("Bytes sent", "d9d4d4c86de5"), 122);
        view.Columns.Add(I18n.Get("File coverage", "12ec4c52fd24"), 133);
        view.Columns.Add(I18n.Get("Closing of accounts", "e472800abcc2"), 142);
        var page = engine.Ed2kUploads(limit: 128);
        foreach (var entry in page.Items)
        {
            string coverage = entry.UniqueBytesSent is long unique ? $"{unique:N0} / {entry.Size:N0}" : I18n.Get("Indefinite", "1636d2e7aaab");
            string mode = entry.Mode switch { "direct-bind" => I18n.Get("Direct link", "c8b1d743d7f3"), "server-lowid" => "LowID", _ => "Kad" };
            string outcome = entry.Outcome switch
            {
                "peer-stopped" => I18n.Get("Peer has ended", "2b59588ad033"), "revoked" => I18n.Get("Release removed", "b2c2b4834ea5"), "cancelled" => "Canceled",
                "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"), "invalid-request" => I18n.Get("Invalid request", "0e4698bf4051"), "peer-disconnected" => I18n.Get("Peer separately", "cf4f23b9afd9"),
                "queue-cancelled" => I18n.Get("Waiting Place Removed", "c087a5277afc"), "queue-timeout" => I18n.Get("Waiting time expired", "da0b28a1ff9a"), "queue-full" => I18n.Get("Full waiting list", "cc241caf89ee"),
                "queue-duplicate" => I18n.Get("Peer already has a waiting place", "1847e7c70513"),
                "file-changed" => I18n.Get("File changed", "fa32c9b66b61"), "file-unavailable" => I18n.Get("File not readable", "89029f074481"),
                "peer-left-queue" => I18n.Get("Peer has left the waiting list", "ba8236ce8385"), _ => I18n.Get("Transmission error", "07f60894c160")
            };
            string wait = entry.WaitDurationMs is double waitMs ? $"{waitMs / 1000:N1} s" : "—";
            view.Items.Add(new ListViewItem([entry.File, entry.FinishedAt.ToLocalTime().ToString("g"), mode,
                entry.RouteId, wait, entry.BytesSent.ToString("N0"), coverage, outcome]) { ToolTipText = $"eD2k {entry.Digest} {I18n.Get("· Proof of proof", "ac8892e7bd69")} {entry.QueueId ?? entry.Id}" });
        }
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(view, 0, 0);
        layout.Controls.Add(Actions(close), 0, 1);
        dialog.Controls.Add(layout);
        dialog.ShowDialog(owner);
    }

    private static FlowLayoutPanel Actions(params Control[] controls)
    {
        var row = MainWindow.Toolbar();
        row.Height = 40;
        row.AutoSize = true;
        row.Dock = DockStyle.Fill;
        row.WrapContents = true;
        row.Controls.AddRange(controls);
        return row;
    }
}
