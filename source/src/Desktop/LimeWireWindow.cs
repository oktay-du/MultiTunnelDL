using MultiTunnelDL.Core;

internal sealed class LimeWireWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ComboBox route = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 245 };
    private readonly TextBox key = new() { UseSystemPasswordChar = true, Width = 220, PlaceholderText = I18n.Get("LimeWire agent key", "f8f77d2a4e60") };
    private readonly ListView files = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly FlowLayoutPanel actions = new() { Dock = DockStyle.Fill };
    private readonly FlowLayoutPanel settings = new() { Dock = DockStyle.Fill };
    private LimeWireFile[] cloud = [];
    private bool busy;

    public LimeWireWindow(Engine engine)
    {
        this.engine = engine;
        Text = I18n.Get("LimeWire files", "6f4b17f2c95d");
        Font = new("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new(740, 370);
        ClientSize = new(870, 475);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), RowCount = 5, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.Absolute, 26));
        layout.RowStyles.Add(new(SizeType.Absolute, 41));
        layout.RowStyles.Add(new(SizeType.Absolute, 76));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 27));
        layout.Controls.Add(new Label { Text = I18n.Get("Sign in account via agent keys and choose a fixed tunnel connection.", "f546d7193555"), AutoSize = true });
        route.DisplayMember = nameof(ProfileView.Name);
        route.Items.AddRange(engine.Snapshot().Profiles.Where(profile => profile.Type != "tor").Cast<object>().ToArray());
        var saved = engine.LimeWireStatus();
        route.SelectedItem = route.Items.Cast<ProfileView>().FirstOrDefault(profile => profile.Id == saved.RouteId);
        if (route.SelectedIndex < 0 && route.Items.Count > 0) route.SelectedIndex = 0;
        var save = Button(I18n.Get("Store account", "cf416bc224b2"), () =>
        {
            if (route.SelectedItem is not ProfileView selected) throw new IOException(I18n.Get("Select a saved connection profile.", "34330a5371ef"));
            engine.ConfigureLimeWire(selected.Id, key.Text);
            key.Clear();
            cloud = [];
            return Task.CompletedTask;
        });
        settings.Controls.AddRange([route, key, save]);
        layout.Controls.Add(settings);
        actions.Controls.AddRange([
            Button(I18n.Get("Upload file …", "c97e806445f2"), Upload), Button("Cloud laden", async () => { cloud = await engine.LimeWireCloud(lifetime.Token); }),
            Button(I18n.Get("Create a release link", "d60649bcfbce"), async () => { if (Selected() is { } file) await engine.LimeWireShare(file.Id, lifetime.Token); }),
            Button(I18n.Get("Copy link", "6a752b442eff"), () => { if (Selected()?.Link is string link) Clipboard.SetText(link); return Task.CompletedTask; }),
            Button(I18n.Get("Download", "b3025b16bfa6"), async () => { if (Selected() is { } file) await engine.LimeWireDownload(file.Id, lifetime.Token); }),
            Button(I18n.Get("Open uploads …", "47becdddbe6d"), Resume), Button(I18n.Get("Upload history …", "441dc56e2c1e"), ShowUploadHistory),
            Button(I18n.Get("Upload reconciliation …", "0e9eb5bb1b38"), Recover), Button(I18n.Get("Delete the cloud file …", "1ac5016edaef"), Delete)
        ]);
        layout.Controls.Add(actions);
        foreach (var (label, width) in new[] { (I18n.Get("File", "e9028a569297"), 180), ("Freigabelink", 330), ("Code", 105), (I18n.Get("Expires", "0ac11a209702"), 126) })
            files.Columns.Add(label, width);
        layout.Controls.Add(files);
        layout.Controls.Add(status);
        Controls.Add(layout);
        RefreshFiles();
        var progress = new System.Windows.Forms.Timer { Interval = 400 };
        progress.Tick += (_, _) =>
        {
            if (engine.LimeWireTransfer() is not { FinishedAt: null } transfer) return;
            string phase = transfer.State switch
            {
                "requesting-upload" => I18n.Get("Requests upload address", "b4e14a21475b"), "sending-inline" => I18n.Get("Transfer file", "957897d08655"),
                "sending-bytes" => I18n.Get("Sends file bytes", "c66394aa9be3"), "confirming-upload" => I18n.Get("Wait for file confirmation", "9656a4722182"),
                "checking-resume" => I18n.Get("Checks the local file", "9e88f9fc0268"), "requesting-upload-part" => I18n.Get("Request address for the next part", "69b651463197"),
                "sending-upload-part" => I18n.Get("Sends file part", "cf895c277eda"),
                "waiting-upload-part" => I18n.Get("Wait for the next partial attempt", "3b1d3cb7850a"),
                "confirmed-upload" => I18n.Get("Confirmed file", "0e9a7a7aa535"), "sharing" => I18n.Get("Created release link", "c6c229e67050"), _ => I18n.Get("Connects with LimeWire", "b0f780f88e6e")
            };
            string bytes = transfer.State is "sending-bytes" or "sending-upload-part" && transfer.TotalBytes is long total
                ? $" · {transfer.SentFileBytes:N0} / {total:N0} Bytes" : "";
            string parts = transfer.TotalParts is int count ? $" · {transfer.ConfirmedParts}/{count} Parts confirmed" : "";
            if (transfer.State == "waiting-upload-part" && transfer.RetryAt is { } retry) parts += $" {I18n.Get("· Continue to", "a7a85c1ac7df")} {retry.ToLocalTime():T}";
            if (transfer.ResumedBytes > 0) parts += $" · {transfer.ResumedBytes:N0} {I18n.Get("Byte taken over", "ec8ad0bdaa04")}";
            status.Text = phase + bytes + parts;
        };
        progress.Start();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => { progress.Dispose(); lifetime.Dispose(); };
    }

    private async Task Upload()
    {
        using var dialog = new OpenFileDialog { Title = I18n.Get("Upload file to LimeWire", "1f860f7f1eaa") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var input = new LimeWireUploadReviewInput(dialog.FileName);
        var preview = await engine.PreviewLimeWireUpload(input, lifetime.Token);
        if (IsDisposed) return;
        if (MessageBox.Show(this, $"{preview.FileName} · {preview.Bytes:N0} Byte\n" +
            $"Route {preview.RouteId}\n\nUpload to LimeWire and create a sharing link?",
            "LimeWire", MessageBoxButtons.OKCancel) == DialogResult.OK)
            await engine.UploadReviewedLimeWire(input with { ExpectedRevision = preview.Revision }, lifetime.Token);
    }

    private Task ShowUploadHistory()
    {
        var history = engine.LimeWireUploadHistory();
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("LimeWire upload history", "7919e7cf81e4"), new Size(850, 500));
        var output = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both
        };
        var rows = new List<string>();
        if (history.HistoryWriteFailed) rows.Add(I18n.Get("The last upload document could not be saved.", "e4e9cac9c706"));
        if (history.Items.Length == 0) rows.Add(I18n.Get("No upload documents are stored.", "1b0ca000a801"));
        foreach (var receipt in history.Items)
        {
            var transfer = receipt.Transfer;
            string outcome = transfer.State switch
            {
                "finished" => "Finished", "cancelled" => "Canceled", "timeout" => I18n.Get("Timeout", "fa5a417d68d3"),
                "confirmation-unknown" => I18n.Get("Confirmation open", "0690f4d301e2"), "waiting-upload-part" => I18n.Get("Wait for next partial attempt", "17a7260b5f88"),
                _ => I18n.Get("Error", "f6cc01cb7edb")
            };
            rows.Add($"{transfer.StartedAt.ToLocalTime():g} · {transfer.FileName} · {outcome} · {receipt.Id}");
            rows.Add($"  {transfer.SentFileBytes:N0} {I18n.Get("Byte sent ·", "6dc01041c4f7")} {transfer.ConfirmedBytes:N0} {I18n.Get("Byte confirmed ·", "3d2f01d1baaf")} {transfer.ResumedBytes:N0} {I18n.Get("Byte taken over", "ec8ad0bdaa04")}");
            if (receipt.OpenedPath.Length > 0) rows.Add("  Opened route · " + string.Join(" → ", receipt.OpenedPath.Select(hop => hop.Label)));
            if (transfer.ConfirmedFileId is { } file) rows.Add($"  {I18n.Get("LimeWire file ·", "d288522b79f3")} {file}" + (receipt.ReusedCloudFile ? (" " + I18n.Get("· Existing file", "d118b306d7fd")) : ""));
            if (receipt.ContentSha256 is { } hash) rows.Add($"  SHA-256 · {hash}");
            if (transfer.ErrorCode is { } error) rows.Add($"  {I18n.Get("Error ·", "a4be468bbc5b")} {error}");
            rows.Add("");
        }
        output.Lines = [.. rows];
        dialog.Controls.Add(output);
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }

    private async Task Resume()
    {
        var pending = engine.LimeWirePendingUploads();
        if (pending.Length == 0) throw new IOException(I18n.Get("No open upload is stored for this account.", "a93dd8bbef36"));
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Open LimeWire uploads", "27566f4384ab"), new Size(690, 320));
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
        foreach (var (title, width) in new[] { (I18n.Get("File", "e9028a569297"), 220), (I18n.Get("Parts", "28ebdbb0ffec"), 85), (I18n.Get("Saved", "5e2338e21142"), 135), ("Status", 205) })
            list.Columns.Add(title, width);
        foreach (var item in pending)
        {
            string progress = $"{item.ConfirmedParts:N0}/{item.TotalParts?.ToString("N0") ?? "–"}";
            string state = item.State switch
            {
                "confirmation-unknown" => I18n.Get("Compare cloud file", "f52735443bd4"),
                "confirmed" => I18n.Get("Confirmed file", "0e9a7a7aa535"),
                "waiting" => $"Continue to {item.RetryAt?.ToLocalTime():g}",
                _ => "Fortsetzbar"
            };
            list.Items.Add(new ListViewItem([item.FileName, progress, item.UpdatedAt.ToLocalTime().ToString("g"), state]) { Tag = item });
        }
        var resume = new Button { Text = I18n.Get("Resume", "76f6db6d9811"), Enabled = false, AutoSize = true, DialogResult = DialogResult.OK };
        var close = new Button { Text = I18n.Get("Close", "b808f6e97075"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([close, resume]);
        list.SelectedIndexChanged += (_, _) => resume.Enabled = list.SelectedItems.Count == 1 &&
            list.SelectedItems[0].Tag is LimeWirePendingView { ResumeRevision: not null };
        dialog.Controls.Add(list);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = resume;
        dialog.CancelButton = close;
        if (dialog.ShowDialog(this) == DialogResult.OK && list.SelectedItems.Count == 1 &&
            list.SelectedItems[0].Tag is LimeWirePendingView { ResumeRevision: { } revision })
            await engine.ResumeLimeWireUpload(revision, lifetime.Token);
    }

    private async Task Recover()
    {
        var selected = Selected() ?? throw new IOException(I18n.Get("Load the cloud and select the cloud file to match.", "58679d2484a6"));
        using var dialog = new OpenFileDialog
        {
            Title = I18n.Get("Select the original local file path for the upload", "a9edc57654fa"), FileName = selected.Name,
            CheckFileExists = false, CheckPathExists = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var preview = engine.PreviewLimeWireRecovery(dialog.FileName, selected.Id);
        if (MessageBox.Show(this, $"{preview.FileName} · {DownloadIntakeWindow.FormatSize(preview.Size)}{Environment.NewLine}" +
            $"{I18n.Get("With cloud file", "481fffb6ea5c")} {preview.CloudFileId} {I18n.Get("Matching?", "61c973632f1f")}", "LimeWire", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        await engine.RecoverLimeWireUpload(dialog.FileName, selected.Id, lifetime.Token, preview.Revision);
    }

    private async Task Delete()
    {
        if (Selected() is not { } file || MessageBox.Show(this, $"{file.Name} {I18n.Get("Delete from your LimeWire account?", "dfc877be3ea6")}",
            "LimeWire", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        await engine.LimeWireDelete(file.Id, lifetime.Token);
        cloud = cloud.Where(item => item.Id != file.Id).ToArray();
    }

    private LimeWireFile? Selected() => files.SelectedItems.Count == 0 ? null : files.SelectedItems[0].Tag as LimeWireFile;

    private void RefreshFiles()
    {
        var selected = Selected()?.Id;
        files.BeginUpdate();
        files.Items.Clear();
        try
        {
            foreach (var file in engine.LimeWireStatus().Files.Concat(cloud).DistinctBy(item => item.Id))
            {
                var name = file.Name == file.Id ? cloud.FirstOrDefault(item => item.Id == file.Id)?.Name ?? file.Name : file.Name;
                var end = file.ExpiresAt is { } expiry ? expiry.ToLocalTime().ToString("g") : "";
                var row = new ListViewItem([name, file.Link ?? "", file.LinkCode ?? "", end]) { Tag = file };
                files.Items.Add(row);
                row.Selected = file.Id == selected;
            }
        }
        finally { files.EndUpdate(); }
    }

    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Text = label, AutoSize = true };
        button.Click += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            settings.Enabled = actions.Enabled = false;
            status.Text = I18n.Get("LimeWire is processed …", "e74bc593fcad");
            try { await action(); if (!IsDisposed) status.Text = I18n.Get("Ready.", "3fd371040d28"); }
            catch (Exception ex) when (ex is IOException or FormatException or HttpRequestException or OperationCanceledException or
                System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                if (!IsDisposed) status.Text = ex is OperationCanceledException ? I18n.Get("interrupted or time limit reached.", "2de3ccd286de") :
                    engine.LimeWireTransfer() is { ErrorCode: "limewire-part-cooldown", RetryAt: { } retry }
                        ? $"{ex.Message} {I18n.Get("Next attempt to stop", "e515d4c12f5f")} {retry.ToLocalTime():g}." : ex.Message;
            }
            finally
            {
                busy = false;
                if (!IsDisposed) { settings.Enabled = actions.Enabled = true; RefreshFiles(); }
            }
        };
        return button;
    }
}
