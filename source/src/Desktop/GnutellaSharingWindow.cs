using MultiTunnelDL.Core;

internal sealed class GnutellaSharingWindow : Form
{
    internal GnutellaSharingWindow(Engine engine, string? selectedFile = null)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Gnutella releases", "d36938cfc239"), new Size(910, 495));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new(720, 415);
        var theme = DesktopAppearance.Current;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));

        var hint = MainWindow.MakeLabel(I18n.Get("Select individual files for sharing. The existing VPN TCP port allows other peers to retrieve the selected files.", "a9e1bb7ac2df"), theme.Muted);
        hint.MaximumSize = new(675, 0);
        var files = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, BackColor = theme.Surface, ForeColor = theme.Text, AccessibleName = "Gnutella-Freigabedateien"
        };
        files.Columns.Add(I18n.Get("File", "e9028a569297"), 200);
        files.Columns.Add("Bytes", 100);
        files.Columns.Add("SHA-1", 237);
        files.Columns.Add(I18n.Get("Local path", "32da05b0f7ff"), 310);
        var add = MainWindow.Button(I18n.Get("Select files …", "62501176675d"));
        var addSelected = MainWindow.Button(I18n.Get("Add library selection", "e6fb992b510c"));
        addSelected.Visible = selectedFile is not null && File.Exists(selectedFile);
        var remove = MainWindow.Button(I18n.Get("Remove release", "e8de201a0efb"));
        var copy = MainWindow.Button(I18n.Get("Copy direct link", "3f139d74ad54"));
        var uploads = MainWindow.Button(I18n.Get("Upload history …", "441dc56e2c1e"));
        uploads.Click += (_, _) => ShowUploadHistory(engine);
        var announcements = MainWindow.Button(I18n.Get("Ultrapeer messages …", "a9ea8f95da19"));
        announcements.Click += (_, _) => ShowPublicationHistory(engine);
        var start = MainWindow.Button(I18n.Get("Starting the release", "0bf0f34ce442"), true);
        var stop = MainWindow.Button(I18n.Get("End of release", "5fe2681d3307"));
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 6346, Width = 70,
            AccessibleName = "Weitergeleiteter TCP-Port" };
        var limit = new NumericUpDown { Minimum = 1, Maximum = 100000, Value = 256, Width = 80,
            AccessibleName = "Uploadlimit in KiB/s" };
        var observers = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 192,
            DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = I18n.Get("Second VPN route for the cross-check", "d3d937f3adae"),
            DataSource = engine.GnutellaPushObserverRoutes() };
        var publication = new CheckBox { AutoSize = true, Text = I18n.Get("Publishing via stored Ultrapeers", "bbd6294c46e9"), Checked = true };
        var status = MainWindow.MakeLabel("", theme.Muted);
        var message = MainWindow.MakeLabel("", theme.Text);
        status.MaximumSize = message.MaximumSize = new(740, 0);
        grid.Controls.Add(hint, 0, 0);
        var verify = MainWindow.Button(I18n.Get("Check the file", "cab533ca5adb"));
        grid.Controls.Add(Actions(add, addSelected, remove, verify, copy, uploads, announcements), 0, 1);
        grid.Controls.Add(files, 0, 2);
        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        options.Controls.Add(Actions(MainWindow.MakeLabel("VPN-TCP-Port", theme.Text), port,
            MainWindow.MakeLabel(I18n.Get("Counter-sample on", "b0679d828c38"), theme.Text), observers, MainWindow.MakeLabel("Upload (KiB/s)", theme.Text), limit));
        options.Controls.Add(Actions(publication, start, stop));
        grid.Controls.Add(options, 0, 3);
        grid.Controls.Add(status, 0, 4);
        grid.Controls.Add(message, 0, 5);
        Controls.Add(grid);

        CancellationTokenSource? preparation = null;
        var refresh = new System.Windows.Forms.Timer { Interval = 750 };
        refresh.Tick += (_, _) => RenderStatus();
        Shown += (_, _) => refresh.Start();
        FormClosing += (_, _) => preparation?.Cancel();
        Disposed += (_, _) => refresh.Dispose();
        files.SelectedIndexChanged += (_, _) => RenderStatus();
        add.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, CheckFileExists = true, Title = I18n.Get("Select files for Gnutella sharing", "c9f4be89b473") };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            await AddFiles(picker.FileNames);
        };
        addSelected.Click += async (_, _) => { if (selectedFile is not null) await AddFiles([selectedFile]); };

        async Task AddFiles(string[] paths)
        {
            if (preparation is not null) return;
            using var operation = new CancellationTokenSource();
            preparation = operation;
            message.Text = I18n.Get("Calculates SHA-1 for the selected files …", "9802c2293131");
            RenderStatus();
            try
            {
                var added = await ReleasePrompt.Try(this,revision=>engine.AddGnutellaShares(paths, operation.Token,revision));
                if (!IsDisposed) message.Text = $"{added.Length} {I18n.Get("file(s) stored in the release catalog.", "7891b9185049")}";
            }
            catch (Exception error) when (Showable(error))
            { if (!IsDisposed && !operation.IsCancellationRequested) message.Text = I18n.Display(error.Message); }
            finally
            {
                preparation = null;
                if (!IsDisposed) RenderFiles();
            }
        }
        verify.Click += async (_, _) =>
        {
            if (preparation is not null || files.SelectedItems.Count != 1) return;
            string id = files.SelectedItems[0].Name;
            using var operation = new CancellationTokenSource();
            preparation = operation;
            message.Text = I18n.Get("Checks the selected release locally …", "86ecc64ecabd");
            RenderStatus();
            try
            {
                var result = await engine.CheckGnutellaShare(id, operation.Token);
                if (!IsDisposed) message.Text = result.Outcome switch
                {
                    "verified" => $"{I18n.Get("The file is correct · Tiger-Hash", "b1c9bf8258cc")} {result.TigerRoot}",
                    "size-changed" => $"{I18n.Get("File size changed ·", "5058526a5a36")} {result.FileBytes:N0} statt {result.ExpectedBytes:N0} Bytes",
                    "sha1-changed" => $"{I18n.Get("File contents modified · SHA-1", "37943c825c0e")} {result.FileSha1}",
                    "missing" => I18n.Get("The file was not found.", "89676584dabe"), _ => I18n.Get("The file could not be opened.", "4527fdb2b2ce")
                };
            }
            catch (Exception error) when (Showable(error))
            { if (!IsDisposed && !operation.IsCancellationRequested) message.Text = I18n.Display(error.Message); }
            finally
            {
                preparation = null;
                if (!IsDisposed) RenderStatus();
            }
        };
        remove.Click += (_, _) => Run(() =>
        {
            if (files.SelectedItems.Count != 1) return;
            engine.RemoveGnutellaShare(files.SelectedItems[0].Name);
            RenderFiles();
            message.Text = I18n.Get("Release removed.", "cb217a8efe58");
        });
        copy.Click += (_, _) => Run(() =>
        {
            if (files.SelectedItems.Count != 1) return;
            Clipboard.SetText(engine.GnutellaShareLink(files.SelectedItems[0].Name));
            message.Text = I18n.Get("Direct link for active sharing is copied.", "45b2c881b44d");
        });
        start.Click += (_, _) => Run(() =>
        {
            var observer = observers.SelectedItem as RouteServiceChoice ??
                throw new FormatException(I18n.Get("Select a second protected VPN route.", "19e78ada2233"));
            engine.StartGnutellaSharing((int)port.Value, observer.Id, (int)limit.Value, publication.Checked);
            message.Text = "";
        });
        stop.Click += async (_, _) =>
        {
            stop.Enabled = false;
            try { await engine.StopGnutellaSharing(); }
            catch (Exception error) when (Showable(error)) { if (!IsDisposed) message.Text = I18n.Display(error.Message); }
            if (!IsDisposed) RenderStatus();
        };
        RenderFiles();

        void RenderFiles()
        {
            files.BeginUpdate();
            try
            {
                files.Items.Clear();
                foreach (var file in engine.GnutellaShares())
                    files.Items.Add(new ListViewItem([file.Name, file.Size.ToString("N0"), file.Sha1, file.Path]) { Name = file.Id });
            }
            finally { files.EndUpdate(); }
            RenderStatus();
        }

        void RenderStatus()
        {
            var value = engine.GetGnutellaSharingStatus();
            status.Text = value.Endpoint is null ? value.Detail :
                $"{value.Detail} · {value.Route} · {value.Endpoint} · {value.ConnectedUltrapeers} Ultrapeers · {value.QueryHits} Hits · " +
                $"{value.ActiveUploads} Uploads · {value.BytesSent:N0} Bytes sent · " +
                $"{value.FileBytesSent:N0} {I18n.Get("file bytes; and", "c764c8691ea8")} {value.ThexBytesSent:N0} THEX-Bytes";
            var incoming = engine.PeerIngressStatus().Single(item => item.Network == "Gnutella");
            status.Text = incoming.Status + " · " + status.Text;
            if (incoming.ReceivingAllowed && incoming.ConfirmedAt == null) status.Text += " · " + incoming.Requirement;
            if (value.RecentUploads.FirstOrDefault() is { } last)
            {
                var type = last.Kind switch { "thex" => "THEX", "file-range" => I18n.Get("File area", "6e38214129dd"), _ => I18n.Get("File", "e9028a569297") };
                status.Text += $" {I18n.Get("· Last", "d1e6c4019c29")} {type} {last.File} · {last.BytesSent:N0} von {last.RequestedBytes:N0} {I18n.Get("Bytes ab", "0ac6996b78e8")} {last.Offset:N0}";
            }
            add.Enabled = addSelected.Enabled = preparation is null;
            remove.Enabled = preparation is null && files.SelectedItems.Count == 1;
            verify.Enabled = remove.Enabled;
            copy.Enabled = value.Endpoint is not null && files.SelectedItems.Count == 1;
            start.Enabled = preparation is null && !value.Running && files.Items.Count > 0 && observers.Items.Count > 0;
            stop.Enabled = value.Running && value.Phase != "stopping";
            port.Enabled = observers.Enabled = limit.Enabled = publication.Enabled = !value.Running;
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception error) when (Showable(error)) { message.Text = I18n.Display(error.Message); }
            RenderStatus();
        }
    }

    private void ShowPublicationHistory(Engine engine)
    {
        var theme = DesktopAppearance.Current;
        using var dialog = ServicesWindow.Dialog(I18n.Get("Gnutella · Ultrapeer messages", "95dfd4266d46"), new Size(940, 415));
        var history = engine.GnutellaPublications(new(Limit: 64));
        var view = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true,
            BackColor = theme.Surface, ForeColor = theme.Text, AccessibleName = I18n.Get("Saved Gnutella publications", "62dc7948f7f1")
        };
        view.Columns.Add(I18n.Get("End", "2ddcd606c872"), 126);
        view.Columns.Add("Ultrapeer", 145);
        view.Columns.Add("Route", 136);
        view.Columns.Add(I18n.Get("QRP sent", "ada14a3c579b"), 132);
        view.Columns.Add(I18n.Get("Files", "09cce161bf4c"), 75);
        view.Columns.Add(I18n.Get("Send messages", "143edf75179e"), 125);
        view.Columns.Add(I18n.Get("Closing of accounts", "e472800abcc2"), 155);
        foreach (var item in history.Items)
        {
            var outcome = item.Outcome switch
            {
                "session-ended" => I18n.Get("Connection ended", "f64257810268"), "cancelled" => "Canceled", "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"),
                "session-interrupted" => I18n.Get("Interrupted connection", "80731ccceb24"), _ => I18n.Get("QRP message failed", "7a8aaf3cd783")
            };
            view.Items.Add(new ListViewItem([item.FinishedAt.ToLocalTime().ToString("g"), item.Ultrapeer, item.Route ?? "",
                item.QrpSentAt?.ToLocalTime().ToString("g") ?? "—", item.SelectedFiles.ToString("N0"),
                item.QueryHitsSent.ToString("N0"), outcome])
            { ToolTipText = $"{I18n.Get("Runway", "638fdb58a4f0")} {item.RunId}\nProof of proof {item.Id}\nCatalogue {item.CatalogSha256}\nQRP {item.QrpPatchSha256}" });
        }
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var summary = MainWindow.MakeLabel(history.HistoryWriteFailed ? I18n.Get("The last Ultrapeer message could not be stored.", "fb07a0388600") :
            $"{history.Total} {I18n.Get("Notifications from completed connections", "91ba81e4c276")}", theme.Muted);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        layout.Controls.Add(summary, 0, 0);
        layout.Controls.Add(view, 0, 1);
        layout.Controls.Add(Actions(close), 0, 2);
        dialog.Controls.Add(layout);
        dialog.ShowDialog(this);
    }

    private void ShowUploadHistory(Engine engine)
    {
        var theme = DesktopAppearance.Current;
        using var dialog = ServicesWindow.Dialog(I18n.Get("Gnutella upload history", "bc4955943d05"), new Size(900, 425));
        var history = engine.GnutellaUploads(limit: 128);
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true,
            BackColor = theme.Surface, ForeColor = theme.Text, AccessibleName = I18n.Get("Stored Gnutella upload receipts", "10e2e23c029e")
        };
        list.Columns.Add(I18n.Get("File", "e9028a569297"), 190);
        list.Columns.Add(I18n.Get("Date", "9d91e4d4f263"), 130);
        list.Columns.Add(I18n.Get("Type", "1b024183cb33"), 89);
        list.Columns.Add("Position", 86);
        list.Columns.Add(I18n.Get("Sent/requested", "9f0385c1f53e"), 150);
        list.Columns.Add("Route", 100);
        list.Columns.Add(I18n.Get("Result", "cd8e22cf7439"), 105);
        foreach (var item in history.Items)
        {
            var type = item.Kind switch { "thex" => "THEX", "file-range" => I18n.Get("File area", "6e38214129dd"), _ => I18n.Get("File", "e9028a569297") };
            var result = item.Outcome switch
            {
                "sent" => I18n.Get("Sent", "4b6a7afab7b4"), "cancelled" => "Canceled", "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"),
                "range-rejected" => I18n.Get("Area rejected", "725d13f085d3"), "file-shortened" => I18n.Get("File shortened", "60523af39653"), "response-error" => I18n.Get("Response failed", "740c0163bf43"),
                _ => "Transferfehler"
            };
            list.Items.Add(new ListViewItem([item.File, item.FinishedAt.ToLocalTime().ToString("g"), type,
                item.Offset.ToString("N0"), $"{item.BytesSent:N0} / {item.RequestedBytes:N0}", item.Route ?? "—", result])
            { ToolTipText = $"SHA-1 {item.Sha1}\nProof of proof {item.Id ?? "—"}\nHTTP {item.HttpStatus?.ToString() ?? "—"}" });
        }

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var summary = history.HistoryWriteFailed ? I18n.Get("At least one receipt could not be stored.", "8ffcefa9522e") : $"{history.Total} Stored upload records";
        layout.Controls.Add(MainWindow.MakeLabel(summary, theme.Muted), 0, 0);
        layout.Controls.Add(list, 0, 1);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.CancelButton = close;
        layout.Controls.Add(Actions(close), 0, 2);
        dialog.Controls.Add(layout);
        dialog.ShowDialog(this);
    }

    private static FlowLayoutPanel Actions(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static bool Showable(Exception error) => error is IOException or FormatException or UnauthorizedAccessException or
        OperationCanceledException or System.Net.Sockets.SocketException or System.Runtime.InteropServices.ExternalException;
}
