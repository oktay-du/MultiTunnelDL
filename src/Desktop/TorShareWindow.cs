using MultiTunnelDL.Core;

internal sealed class TorShareWindow : Form
{
    internal TorShareWindow(Engine engine, string? jobId = null, string? output = null)
    {
        ServicesWindow.Style(this, "Tor-Dateifreigabe", new Size(650, 280));
        var layout = ServicesWindow.Grid(this, 6);
        var active = MainWindow.Editor("");
        active.ReadOnly = true;
        var link = MainWindow.Editor("");
        link.ReadOnly = true;
        var bytes = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        var duration = new NumericUpDown
        {
            Minimum = 1, Maximum = 1440, Value = 15, Width = 90, AccessibleName = I18n.Get("Release time in minutes", "6833d37ca975")
        };
        var selected = MainWindow.Editor("");
        selected.ReadOnly = true;
        var selectedRow = MainWindow.Toolbar();
        selected.Width = 290;
        var pick = MainWindow.Button(I18n.Get("Select the file …", "de42adcfe907"));
        bool directory = output is not null && Directory.Exists(output);
        pick.Visible = directory;
        selected.Text = directory ? "" : Path.GetFileName(output) ?? "";
        var start = MainWindow.Button(I18n.Get("Starting the release", "0bf0f34ce442"), primary: true);
        var stop = MainWindow.Button(I18n.Get("End of release", "5fe2681d3307"));
        var copy = MainWindow.Button(I18n.Get("Copy link", "6a752b442eff"));
        var history = MainWindow.Button(I18n.Get("History …", "5fb2f7b7bbf3"));
        string? relativeFile = null;
        TorSharePreview? preview = null;
        pick.Click += (_, _) =>
        {
            using var chooser = new OpenFileDialog { InitialDirectory = output, CheckFileExists = true };
            if (chooser.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                relativeFile = Path.GetRelativePath(output!, chooser.FileName);
                RefreshPreview();
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                relativeFile = null;
                preview = null;
                selected.Text = "";
                RefreshStatus();
                MessageBox.Show(this, I18n.Display(error.Message), Text);
            }
        };
        selectedRow.Controls.AddRange([selected, pick]);
        ServicesWindow.Row(layout, I18n.Get("File", "e9028a569297"), selectedRow, 0);
        ServicesWindow.Row(layout, I18n.Get("Duration in minutes", "56483823cc34"), duration, 1);
        ServicesWindow.Row(layout, I18n.Get("Release status", "b87d569987a5"), active, 2);
        ServicesWindow.Row(layout, "Freigabelink", link, 3);
        ServicesWindow.Row(layout, "Transfer", bytes, 4);

        var actions = MainWindow.Toolbar();
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        actions.Controls.AddRange([start, stop, copy, history, close]);
        layout.Controls.Add(actions, 0, 5);
        layout.SetColumnSpan(actions, 2);

        var timer = new System.Windows.Forms.Timer { Interval = 400 };
        var lifetime = new CancellationTokenSource();
        duration.ValueChanged += (_, _) => RefreshPreview(showError: false);
        start.Click += (_, _) =>
        {
            if (preview is null) return;
            try { engine.StartTorShare(new(jobId, relativeFile, (int)duration.Value, preview.Revision)); }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, I18n.Display(error.Message), Text);
                if (error is TorSharePreviewChangedException) RefreshPreview(showError: false);
            }
            RefreshStatus();
        };
        stop.Click += async (_, _) =>
        {
            try { await engine.StopTorShare(lifetime.Token); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            if (!IsDisposed) RefreshStatus();
        };
        copy.Click += (_, _) =>
        {
            if (engine.TorShare().Url is { } current) Clipboard.SetText(current);
            else RefreshStatus();
        };
        history.Click += (_, _) => ShowHistory();
        timer.Tick += (_, _) => RefreshStatus();
        Shown += (_, _) => { RefreshPreview(showError: false); timer.Start(); };
        FormClosed += (_, _) => { timer.Dispose(); lifetime.Cancel(); lifetime.Dispose(); };

        void RefreshPreview(bool showError = true)
        {
            preview = null;
            if (jobId is not null && (!directory || relativeFile is not null))
            {
                try
                {
                    preview = engine.PreviewTorShare(new(jobId, relativeFile, (int)duration.Value));
                    selected.Text = $"{preview.FileName} · {DownloadIntakeWindow.FormatSize(preview.Size)} · {preview.UpstreamRouteLabel}";
                }
                catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
                {
                    selected.Text = I18n.Display(error.Message);
                    if (showError) MessageBox.Show(this, I18n.Display(error.Message), Text);
                }
            }
            RefreshStatus();
        }

        void ShowHistory()
        {
            using var dialog = new Form();
            ServicesWindow.Style(dialog, I18n.Get("Completed gate releases", "e261173c2560"), new Size(820, 390));
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
            list.Columns.Add(I18n.Get("File", "e9028a569297"), 196);
            list.Columns.Add(I18n.Get("Publication", "cb618eecc274"), 145);
            list.Columns.Add(I18n.Get("Ended", "7ebb8b213fdf"), 145);
            list.Columns.Add(I18n.Get("Reason", "b45f40c737c3"), 145);
            list.Columns.Add(I18n.Get("Gate access", "71f80deea1fb"), 170);
            list.Columns.Add(I18n.Get("Retrieval", "c6b980fe3035"), 58);
            list.Columns.Add(I18n.Get("Sub-areas", "f1c92befd967"), 84);
            list.Columns.Add("Abortions", 84);
            list.Columns.Add(I18n.Get("Bytes at termination", "6bbeeba32c45"), 130);
            list.Columns.Add(I18n.Get("Single-send", "8b8242591412"), 145);
            var recorded = engine.TorShareHistory(jobId);
            foreach (var run in recorded.Items)
            {
                var reason = run.EndReason switch
                {
                    "manual-stop" => I18n.Get("Manually terminated", "6b32d3a349f7"), "shutdown" => I18n.Get("App is ended", "e2ef924c6608"), "expired" => I18n.Get("Expired", "8e93f2e8507d"),
                    "route-lost" => I18n.Get("Route interrupted", "bd9aa8e9dc4f"), "publication-unconfirmed" => I18n.Get("Unconfirmed", "6d7f230b9afc"),
                    "control-error" => I18n.Get("Tor control failed", "162d5d9043fc"), _ => run.EndReason
                };
                list.Items.Add(new ListViewItem([run.FileName, run.PublishedAt?.ToLocalTime().ToString("g") ?? "—",
                    run.FinishedAt.ToLocalTime().ToString("g"), reason,
                    run.ObservedUnderlay == "app-vpn" ? $"{run.UpstreamRouteLabel} via App-VPN" : run.UpstreamRouteLabel ?? "—",
                    run.Downloads.ToString(), run.CompletedRanges.ToString(),
                    run.InterruptedTransfers?.ToString("N0") ?? "–", run.InterruptedPayloadBytes?.ToString("N0") ?? "–",
                    run.Coverage is { } coverage ? (coverage.LowerBound ? "≥ " : "") + $"{coverage.DistinctBytes:N0} / {run.Size:N0}" : "–"]));
            }
            dialog.Controls.Add(list);
            if (recorded.HistoryWriteFailed)
            {
                var info = MainWindow.MakeLabel(I18n.Get("The last final receipt could not be saved.", "65547cc4d0c7"), DesktopAppearance.Current.Muted);
                info.Dock = DockStyle.Top;
                dialog.Controls.Add(info);
            }
            dialog.ShowDialog(this);
        }

        void RefreshStatus()
        {
            var value = engine.TorShare();
            bool editing = value.State is not ("starting" or "publishing" or "active" or "stopping");
            selectedRow.Enabled = editing;
            duration.Enabled = editing && jobId is not null;
            start.Enabled = editing && preview is not null;
            stop.Enabled = value.State is "starting" or "publishing" or "active";
            copy.Enabled = value.Url is not null;
            if (link.Text != (value.Url ?? "")) link.Text = value.Url ?? "";
            string phase = value.State switch
            {
                "starting" => I18n.Get("Connected with local gate", "38af145ba733"),
                "publishing" => I18n.Get("Tor publication pending", "0df42851f122"),
                "active" => I18n.Get("Tor release confirmed", "a604f2ab8193"),
                "stopping" => I18n.Get("Is terminated", "417fd413ffe6"),
                "stopped" => "Ended",
                "expired" => I18n.Get("Expired", "8e93f2e8507d"),
                "failed" => value.Detail ?? I18n.Get("Failure to release", "452274feb59b"),
                _ => I18n.Get("No active release", "c70756bbe0e0")
            };
            active.Text = value.ExpiresAt is { } expires && !editing ? $"{phase} {I18n.Get("· up to", "53ce79cba12a")} {expires.ToLocalTime():t}" : phase;
            bytes.Text = value.FileName is null ? "" :
                $"{value.FileName} · {value.Downloads} Completely · {value.CompletedRanges} Sub-areas · {value.SentBytes:N0} Bytes" +
                (value.InterruptedTransfers is > 0 ? $" · {value.InterruptedTransfers:N0} {I18n.Get("Cancelled", "81ed06b1e218")}" : "") +
                (value.Coverage is { } coverage ? $" · {(coverage.LowerBound ? "≥ " : "")}{coverage.DistinctBytes:N0}/{value.Size:N0} Byte sent once" : "");
        }
    }
}
