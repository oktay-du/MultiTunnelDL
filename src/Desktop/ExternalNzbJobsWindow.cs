using MultiTunnelDL.Core;

internal sealed class ExternalNzbJobsWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ListView jobs = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true,
        BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
    };
    private readonly TextBox destination = MainWindow.Editor("");
    private readonly Label message = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly Button refresh = MainWindow.Button(I18n.Get("Update status", "c761bfb1ec27"), true);
    private readonly Button linkId = MainWindow.Button(I18n.Get("Assign SABnzbd-ID …", "78c4189afacb"));
    private readonly Button stop = MainWindow.Button(I18n.Get("Stopping the bridge", "e2c84c3d7d61"));
    private readonly Button history = MainWindow.Button(I18n.Get("Reconciliation curve …", "0ffa23fa4262"));
    private readonly Label connection = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private readonly ListView steps = new()
    {
        Dock = DockStyle.Fill, Height = 190, View = View.Details, FullRowSelect = true, MultiSelect = false,
        ShowItemToolTips = true, AccessibleName = "Verbindungsdiagnose",
        BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
    };
    private readonly System.Windows.Forms.Timer tick = new() { Interval = 500 };
    private bool busy;
    private readonly Dictionary<string, ExternalNzbBatchItem> lastBatch = new(StringComparer.Ordinal);

    internal ExternalNzbJobsWindow(Engine engine) : this(engine, null) { }

    internal ExternalNzbJobsWindow(Engine engine, string? trackingId)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("NZB client history", "b453950b2980"), new Size(1030, 615));
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimumSize = new Size(720, 460);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), ColumnCount = 1, RowCount = 7, AutoScroll = true };
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        for (int i = 1; i < grid.RowCount; i++) grid.RowStyles.Add(new(SizeType.AutoSize));
        jobs.AccessibleName = I18n.Get("Orders handed over to external NZB clients", "40ad5bd7b46f");
        jobs.Columns.Add(I18n.Get("NZB file", "c2344b336e09"), 260);
        jobs.Columns.Add(I18n.Get("Service", "ecc4f77cf213"), 140);
        jobs.Columns.Add(I18n.Get("Client order number", "8271f4786655"), 220);
        jobs.Columns.Add("Status", 185);
        jobs.Columns.Add(I18n.Get("Progress", "abfc3f29bb60"), 95);
        jobs.Columns.Add(I18n.Get("Final reconciliation", "5f0bcb1cce57"), 210);
        grid.Controls.Add(jobs, 0, 0);
        grid.Controls.Add(MainWindow.MakeLabel(I18n.Get("Client reported destination path", "2d34c75bea57"), DesktopAppearance.Current.Text), 0, 1);
        destination.ReadOnly = true;
        destination.AccessibleName = I18n.Get("Client reported destination path", "2d34c75bea57");
        destination.PlaceholderText = I18n.Get("No destination path yet reported", "b768ead5cf63");
        grid.Controls.Add(destination, 0, 2);
        message.MaximumSize = new Size(975, 0);
        grid.Controls.Add(message, 0, 3);
        connection.AccessibleName = I18n.Get("Connection status and release", "0ca884010e55");
        connection.Margin = new Padding(3, 8, 3, 6);
        grid.Controls.Add(connection, 0, 4);
        steps.Columns.Add(I18n.Get("Test step", "580dc9dc8099"), 286);
        steps.Columns.Add("Status", 110);
        steps.Columns.Add(I18n.Get("Duration", "668cbe316167"), 84);
        steps.Columns.Add(I18n.Get("Observation", "b6cba7caed05"), 480);
        steps.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        steps.Dock = DockStyle.None;
        grid.Controls.Add(steps, 0, 5);
        grid.SizeChanged += (_, _) =>
        {
            var width = Math.Max(420, grid.ClientSize.Width - 56);
            message.MaximumSize = connection.MaximumSize = new Size(width, 0);
            steps.Columns[3].Width = Math.Max(380, width - 500);
        };
        var actions = MainWindow.Toolbar();
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        actions.Controls.AddRange([refresh, stop, linkId, history, close]);
        stop.Click += async (_, _) =>
        {
            if (Selected is not { } selected) return;
            stop.Enabled = false;
            if (engine.StopNzbBridge(selected.TrackingId)) await Task.Delay(400);
            if (!IsDisposed) LoadJobs(new HashSet<string> { selected.TrackingId });
        };
        grid.Controls.Add(actions, 0, 6);
        Controls.Add(grid);
        CancelButton = close;
        jobs.SelectedIndexChanged += (_, _) => ShowSelection();
        refresh.Click += async (_, _) => await RefreshSelected();
        history.Click += (_, _) => { if (Selected is { } job) ShowHistory(job); };
        linkId.Click += async (_, _) =>
        {
            if (Selected?.CanLinkExternalId != true || SelectExternalId() is not { } id) return;
            await RefreshSelected(id);
        };
        FormClosed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        Disposed += (_, _) => tick.Dispose();
        tick.Tick += (_, _) => UpdateActiveJobs();
        LoadJobs(trackingId == null ? null : new HashSet<string> { trackingId });
        Shown += (_, _) =>
        {
            if (trackingId != null)
                foreach (ListViewItem item in jobs.Items)
                    item.Selected = ((ExternalNzbJob)item.Tag!).TrackingId == trackingId;
            if (jobs.SelectedItems.Count == 0 && jobs.Items.Count > 0) jobs.Items[0].Selected = true;
            if (jobs.SelectedItems.Count > 0) jobs.SelectedItems[0].EnsureVisible();
            ShowSelection();
            tick.Start();
        };
    }

    private ExternalNzbJob? Selected => jobs.SelectedItems.Count == 1 ? jobs.SelectedItems[0].Tag as ExternalNzbJob : null;

    private void LoadJobs(IReadOnlySet<string>? selected = null)
    {
        jobs.BeginUpdate();
        jobs.Items.Clear();
        foreach (var job in engine.ExternalNzbJobs())
        {
            var item = new ListViewItem([job.FileName, Engine.NzbClientLabel(job.Client), job.ExternalId ?? "—", Phase(job.Phase),
                job.Progress is int percent ? $"{percent} %" : "—", LastCheckText(job)]) { Tag = job };
            if (lastBatch.TryGetValue(job.TrackingId, out var result)) item.ToolTipText = result.Detail ?? "";
            jobs.Items.Add(item);
            if (selected?.Contains(job.TrackingId) == true) item.Selected = true;
        }
        if (jobs.SelectedItems.Count == 0 && jobs.Items.Count > 0) jobs.Items[0].Selected = true;
        jobs.EndUpdate();
        ShowSelection();
    }

    // Read only in-process snapshots. Never poll an external client for the display.
    private void UpdateActiveJobs()
    {
        if (busy || !Visible) return;
        bool changed = false;
        foreach (ListViewItem item in jobs.Items)
        {
            if (item.Tag is not ExternalNzbJob { Bridge.Diagnosis.Outcome: "running" } prior) continue;
            ExternalNzbJob job;
            try { job = engine.ExternalNzbJobById(prior.TrackingId); }
            catch (FormatException) { LoadJobs(); return; }
            item.Tag = job;
            item.SubItems[2].Text = job.ExternalId ?? "—";
            item.SubItems[3].Text = Phase(job.Phase);
            item.SubItems[4].Text = job.Progress is int value ? $"{value} %" : "—";
            item.SubItems[5].Text = LastCheckText(job);
            changed |= item.Selected;
        }
        if (changed) ShowSelection();
    }

    private void ShowConnection(NzbConnectionDiagnosis? diagnosis)
    {
        connection.Visible = steps.Visible = diagnosis != null;
        if (diagnosis == null) { steps.Items.Clear(); connection.Text = ""; return; }
        connection.Text = "Verbindungsdiagnose · " + diagnosis.Summary +
            (diagnosis.Hint.Length == 0 ? "" : Environment.NewLine + diagnosis.Hint);
        if (steps.Items.Count != diagnosis.Steps.Length) steps.Items.Clear();
        int i = 0;
        foreach (var step in diagnosis.Steps)
        {
            var state = step.State switch
            {
                "ok" => "OK", "running" => "Running", "failed" => I18n.Get("Error", "f6cc01cb7edb"),
                "skipped" => "Skipped", "cancelled" => "Ended", _ => I18n.Get("Open", "64509e1af49c")
            };
            string elapsed = step.State is "pending" or "skipped" ? "—" : $"{step.ElapsedMs / 1000d:0.0} s";
            string detail = step.Detail;
            if (step.ServerIndex.HasValue && (step.Articles > 0 || step.Missing > 0))
                detail += $" · {step.Articles} {I18n.Get("Article ·", "2563d6e83a2a")} {step.Missing} fehlen";
            var item = i < steps.Items.Count ? steps.Items[i] : steps.Items.Add(new ListViewItem(new[] { "", "", "", "" }));
            item.SubItems[0].Text = step.Label;
            item.SubItems[1].Text = state;
            item.SubItems[2].Text = elapsed;
            item.SubItems[3].Text = detail;
            item.ToolTipText = $"{step.Label} · {state} · {elapsed} · {detail}";
            i++;
        }
    }

    private void ShowSelection()
    {
        var job = Selected;
        ShowConnection(job?.Bridge?.Diagnosis);
        int count = jobs.SelectedItems.Count;
        refresh.Enabled = !busy && count is >= 1 and <= 20;
        linkId.Enabled = !busy && job?.CanLinkExternalId == true;
        history.Enabled = job?.Checks.Length > 0;
        stop.Enabled = !busy && count == 1 && job is { Bridge: not null, Phase: not ("finished" or "failed" or "stopped") };
        if (destination.Text != (job?.Destination ?? "")) destination.Text = job?.Destination ?? "";
        message.Text = count > 20 ? I18n.Get("Select up to 20 orders for matching.", "0ed6c3cfb30e") : count > 1 ? $"{count} {I18n.Get("handovers selected.", "3cd094f6b7d3")}" :
            job is null ? I18n.Get("No handover selected.", "f743bb8ca064") :
            string.Join(" · ", new[]
            {
                job.Bridge is { } bridge ?
                    $"{ClientName(job)} · VPN bridge over {bridge.RouteName} · " +
                    string.Join(", ", bridge.Servers.Select(x => $"{x.Host} ({x.Articles} {I18n.Get("Articles", "ad527ac498e4")}")) :
                    $"NNTP by {ClientName(job)} · Network path unconfirmed",
                job.HandoffRouteName is { } route ? $"API transfer over {route}" : null,
                job.SearchSource is { Length: > 0 } source ? $"Search for: {source}" : null,
                job.NzbMetadata is { } metadata ? UsenetSettingsPanel.DescribeNzbAcquisition(metadata) : null,
                job.ClientCategory is { Length: > 0 } category ? $"Client category {category}" : null,
                job.LinkedManually ? I18n.Get("ID manually assigned", "72d0f1ee583b") : null,
                job.LinkedClientJobName is { } linkedName ? $"Confirmed entry {linkedName}" : null,
                job.LinkedClientAddedAt is { } linkedAt ? $"Added to the client {linkedAt.ToLocalTime():g}" : null,
                job.RawStatus,
                job.LastCheck?.RouteName is { } syncRoute ? $"Final reconciliation of: {syncRoute}" : null,
                job.LastCheck is { Outcome: "correlation-error", ObservedExternalId: { } reported }
                    ? $"Reported client ID {reported} · stored {job.ExternalId ?? "—"}" : null,
                lastBatch.GetValueOrDefault(job.TrackingId)?.Detail
            }.Where(value => !string.IsNullOrEmpty(value)));
    }

    private string? SelectExternalId()
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Assigning SABnzbd order", "736dccfdb0f3"), new Size(565, 154));
        var grid = ServicesWindow.Grid(dialog, 2);
        var input = MainWindow.Editor("");
        input.MaxLength = 128;
        input.AccessibleName = I18n.Get("Order number from SABnzbd", "e6c140c295ab");
        input.PlaceholderText = "SABnzbd_nzo_…";
        ServicesWindow.Row(grid, I18n.Get("SABnzbd order number", "3c546bafad88"), input, 0);
        var actions = MainWindow.Toolbar();
        var apply = MainWindow.Button(I18n.Get("Checking for allocation", "17653ddc11b3"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        apply.DialogResult = DialogResult.OK;
        cancel.DialogResult = DialogResult.Cancel;
        apply.Enabled = false;
        input.TextChanged += (_, _) => apply.Enabled = input.Text.Trim().Length > 0;
        actions.Controls.AddRange([apply, cancel]);
        grid.Controls.Add(actions, 1, 1);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK ? input.Text.Trim() : null;
    }

    private async Task RefreshSelected(string? externalId = null)
    {
        var selected = jobs.SelectedItems.Cast<ListViewItem>().Select(item => (ExternalNzbJob)item.Tag!).ToArray();
        if (busy || selected.Length is < 1 or > 20 || externalId is not null && selected.Length != 1) return;
        var ids = selected.Select(job => job.TrackingId).ToArray();
        busy = true;
        refresh.Enabled = jobs.Enabled = linkId.Enabled = false;
        message.Text = $"{ids.Length} {I18n.Get("Transfers are compared …", "57bf3a7b3f9b")}";
        try
        {
            if (externalId is not null)
            {
                var preview = await engine.PreviewSabNzbLink(ids[0], externalId, lifetime.Token);
                if (IsDisposed) return;
                if (preview.Revision is not { } revision)
                {
                    message.Text = preview.Note ?? I18n.Get("The identifier was not found in SABnzbd.", "eba88962a19e");
                    return;
                }
                string added = preview.ClientAddedAt is { } clientTime ? clientTime.ToLocalTime().ToString("g") : I18n.Get("Unknown time", "7a74efd28618");
                var confirmation = string.Join(Environment.NewLine,
                    I18n.Get("Saved transfer", "a0d270b172f7"),
                    $"{preview.SubmittedName} · {preview.SubmittedAt.ToLocalTime():g}",
                    "", preview.Client,
                    $"{preview.ClientJobName ?? I18n.Get("Name unknown", "72d4b9a66128")} · {added}", preview.ExternalId,
                    "", I18n.Get("Assign this identifier to the stored transfer?", "bb9c95633d2d"));
                if (MessageBox.Show(this, confirmation, "Assigning SABnzbd order",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    message.Text = I18n.Get("The assignment was not accepted.", "d5fb50911202");
                    return;
                }
                var linked = await engine.LinkSabNzbJob(ids[0], externalId, lifetime.Token, revision);
                if (IsDisposed) return;
                lastBatch[ids[0]] = new(ids[0], linked.Conflict ? "link-conflict" : linked.Found ? "found" : "not-listed", linked.Job, linked.Note);
                LoadJobs(ids.ToHashSet(StringComparer.Ordinal));
            }
            else
            {
                var results = await engine.RefreshExternalNzbJobs(ids, lifetime.Token);
                if (IsDisposed) return;
                foreach (var result in results) lastBatch[result.TrackingId] = result;
                LoadJobs(ids.ToHashSet(StringComparer.Ordinal));
                if (results.Length > 1)
                    message.Text = $"{results.Count(item => item.Status == "found")} {I18n.Get("found ·", "b72d71afd8c7")} " +
                        $"{results.Count(item => item.Status == "not-listed")} {I18n.Get("not listed ·", "943330cab9d7")} " +
                        $"{results.Count(item => item.Status is not ("found" or "not-listed"))} offen";
            }
        }
        catch (Exception error) when (!IsDisposed)
        {
            message.Text = error is OperationCanceledException ? I18n.Get("time limit for NZB reconciliation.", "b2c752832aef") : error.Message;
        }
        catch (Exception) when (IsDisposed) { }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                jobs.Enabled = true;
                refresh.Enabled = jobs.SelectedItems.Count is >= 1 and <= 20;
                linkId.Enabled = Selected?.CanLinkExternalId == true;
            }
        }
    }

    private void ShowHistory(ExternalNzbJob job)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, $"{I18n.Get("alignment profile ·", "e08b0346a408")} {job.Client}", new Size(800, 390));
        var text = MainWindow.Editor("", multiline: true);
        text.ReadOnly = true;
        text.Dock = DockStyle.Fill;
        text.ScrollBars = ScrollBars.Vertical;
        text.Lines = job.Checks.Reverse().SelectMany(check => new[]
        {
            $"{check.At.ToLocalTime():g} · {CheckLabel(check.Outcome)} · API over {check.RouteName ?? check.RouteId}",
            string.Join(" · ", new[]
            {
                check.ObservedExternalId is { } number ? $"Client-ID {number}" : null,
                check.ObservedPhase is { } phase ? Phase(phase) : null,
                check.ObservedProgress is int progress ? $"{progress} %" : null, check.ObservedDestination
            }.Where(value => !string.IsNullOrEmpty(value))),
            ""
        }).ToArray();
        dialog.Controls.Add(text);
        dialog.ShowDialog(this);
    }

    private string LastCheckText(ExternalNzbJob job)
    {
        string? outcome = lastBatch.GetValueOrDefault(job.TrackingId)?.Status ?? job.LastCheck?.Outcome;
        string label = CheckLabel(outcome);
        return job.LastCheck is { } check && outcome == check.Outcome ? $"{label} · {check.At.ToLocalTime():g}" : label;
    }

    private static string CheckLabel(string? outcome) => outcome switch
    {
        "found" => I18n.Get("Found", "f671b115fac5"), "not-listed" => I18n.Get("Not listed", "be0d3e1097a5"), "id-required" => I18n.Get("Client ID is missing", "03b1cf6c10c3"),
        "service-unavailable" => I18n.Get("Service not provided", "636814087b66"), "correlation-error" => I18n.Get("Contradictory classification", "865c9c09aa71"),
        "timeout" => I18n.Get("Time limit reached", "407e1a8d1790"), "lookup-failed" => I18n.Get("Failed reconciliation", "9875ff0277c4"), "link-conflict" => I18n.Get("Changed preview", "6aec2659fc6e"), _ => "—"
    };

    private static string ClientName(ExternalNzbJob job) => job.NntpClient == "sabnzbd" ? "SABnzbd" : "NZBGet";

    private static string Phase(string value) => value switch
    {
        "connecting" => I18n.Get("Connection set-up", "316a3be0a996"), "stopped" => I18n.Get("Bridge stopped", "aa6f2322533b"), "submitting" => I18n.Get("Transfers are ongoing", "f6147a0602e6"),
        "unconfirmed" => I18n.Get("Transfer unconfirmed", "805a86f1dd42"), "rejected" => I18n.Get("Rejection of the transfer", "a5c88e831de3"),
        "submitted" => I18n.Get("Hand over", "dce53e6c7e19"), "deferred" => I18n.Get("Waiting for availability", "a11272b35543"),
        "queued" => "Waiting", "paused" => "Paused", "downloading" => I18n.Get("Downloading", "9dd9e4204ba3"),
        "verifying" => I18n.Get("Tested", "d8a176064815"), "repairing" => I18n.Get("Repaired", "5c0bbe9700b8"), "unpacking" => I18n.Get("Unpacked", "a1757067b116"),
        "post-processing" => I18n.Get("Post-processing", "d44362a9b12c"), "finished" => "Finished",
        "warning" => I18n.Get("Warning", "48078085b727"), "failed" => I18n.Get("Error", "f6cc01cb7edb"), "deleted" => I18n.Get("Removed", "d0124fb1d921"), _ => "Unknown"
    };
}
