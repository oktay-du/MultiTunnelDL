using MultiTunnelDL.Core;

internal sealed class BiglyBtProfileWindow : Form
{
    private const int PageSize = 50;
    private readonly CancellationTokenSource closing = new();
    private readonly ListView entries = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = true,
        BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text,
        AccessibleName = I18n.Get("Mark torrent orders for takeover", "4081dafafb42")
    };

    internal BiglyBtProfileWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("Importing Vuze/BiglyBT profile", "c9bd01848fb3"), new Size(1080, 560));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(740, 410);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);
        var actions = MainWindow.Toolbar();
        actions.WrapContents = true;
        var open = MainWindow.Button(I18n.Get("Select profile file …", "1ef53734d292"), true);
        var refresh = MainWindow.Button(I18n.Get("Update Preview", "0af5f3466b4a"));
        var back = MainWindow.Button(I18n.Get("Previous page", "6e8604c3ddf0"));
        var next = MainWindow.Button(I18n.Get("Next page", "85cd976e06fc"));
        var queue = MainWindow.Button(I18n.Get("Selection of the left-handed", "b8c80079f39d"));
        var clear = MainWindow.Button(I18n.Get("Selection of empty", "25f776818680"));
        var changeNetwork = MainWindow.Button(I18n.Get("Changing Import Network", "96e0c41fc811"));
        var previewFiles = MainWindow.Button(I18n.Get("File selection …", "8bfdcc0ef35b"));
        var paths = new CheckBox { AutoSize = true, Text = I18n.Get("Adopt destination paths from the profile", "f9208059c99e") };
        actions.Controls.AddRange([open, refresh, back, next, previewFiles, changeNetwork, clear, queue, paths]);
        var source = MainWindow.MakeLabel(I18n.Get("Select the downloads.config from the old profile or its backup.", "3e00a0d9ad81"), DesktopAppearance.Current.Muted);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        layout.Controls.Add(actions, 0, 0);
        layout.Controls.Add(source, 0, 1);
        layout.Controls.Add(entries, 0, 2);
        layout.Controls.Add(status, 0, 3);
        foreach (var column in new[] { (I18n.Get("Contract", "60c8820ffaf3"), 240), (I18n.Get("Category", "52f2a87a419c"), 142), (I18n.Get("Stored destination path", "e75c58168fec"), 310),
            (I18n.Get("Files", "09cce161bf4c"), 72), ("Importnetz", 105), (I18n.Get("Storage networks", "8bd85c8d4b33"), 150), (I18n.Get("Metadata", "7ee7ac4448b5"), 170), (I18n.Get("Note:", "2e2011d96a41"), 340) })
            entries.Columns.Add(column.Item1, column.Item2);
        entries.ShowItemToolTips = true;
        BiglyBtProfilePreview? current = null;
        bool busy = false, loadingRows = false;
        var selected = new SortedDictionary<int, BiglyBtProfileSelection>();

        open.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Filter = "Vuze-/BiglyBT-Profil (downloads.config; downloads.config.bak)|downloads.config;downloads.config.bak",
                CheckFileExists = true, RestoreDirectory = true
            };
            if (picker.ShowDialog(this) == DialogResult.OK) await LoadPage(picker.FileName, 0);
        };
        refresh.Click += async (_, _) =>
        {
            if (current is { } preview) await LoadPage(preview.Path, 0);
        };
        back.Click += async (_, _) =>
        {
            if (current is { } preview) await LoadPage(preview.Path, Math.Max(0, preview.Offset - PageSize), preview.ProfileRevision);
        };
        next.Click += async (_, _) =>
        {
            if (current is { NextOffset: int offset } preview) await LoadPage(preview.Path, offset, preview.ProfileRevision);
        };
        previewFiles.Click += async (_, _) =>
        {
            if (current is not { } profile || entries.SelectedItems.Count != 1 ||
                entries.SelectedItems[0] is not { Tag: BiglyBtProfileEntry { Revision: { } revision } entry } row) return;
            var chosen = selected.GetValueOrDefault(entry.Index);
            await Run(async token =>
            {
                var request = new BiglyBtProfileFileInput(profile.Path, entry.Index, profile.ProfileRevision, revision,
                    FileOverrides: chosen?.FileOverrides);
                var page = await Engine.PreviewBiglyBtProfileFiles(request, token);
                if (IsDisposed) return;
                var edited = ShowFilePages(request, page, chosen is not null, token);
                if (IsDisposed || edited is null || chosen is null) return;
                selected[entry.Index] = chosen with { FileOverrides = edited };
                row.SubItems[3].Text = ProfileFileCount(entry, edited);
                status.Text = $"{edited.Length:N0} {I18n.Get("File decisions for adoption are recorded.", "663b7ded332b")}";
            });
        };
        queue.Click += async (_, _) =>
        {
            if (current is not { } preview) return;
            var selection = selected.Values.ToArray();
            if (selection.Length == 0) return;
            bool useSaved = paths.Checked;
            await Run(async token =>
            {
                var review = await Engine.ReviewBiglyBtProfileSelection(new(preview.Path, selection, useSaved, preview.ProfileRevision), token);
                if (IsDisposed) return;
                if (review.Entries.Length == 0)
                {
                    status.Text = review.Issues.FirstOrDefault()?.Reason ?? I18n.Get("No transferable entry selected.", "1ff082602146");
                    return;
                }
                var detail = review.Entries.Take(8).Select(item =>
                    $"{item.Name} · {item.Network} · {item.FileCount:N0} {I18n.Get("Files ·", "ecc4b8a1c48d")} {DownloadIntakeWindow.FormatSize(item.Bytes)}");
                if (review.Entries.Length > 8) detail = detail.Append($"{review.Entries.Length - 8:N0} {I18n.Get("Other entries", "65ca00025daf")}");
                if (review.Issues.Length > 0) detail = detail.Append($"{review.Issues.Length:N0} {I18n.Get("Entries cannot be transferred.", "413a32dda888")}");
                if (MessageBox.Show(this, string.Join(Environment.NewLine, detail), "Selection to take over the Linksammler?",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                var prepared = await engine.PrepareBiglyBtProfile(preview.Path, selection, useSaved, token, preview.ProfileRevision, review.Revision);
                if (IsDisposed) return;
                using var intake = new DownloadIntakeWindow(engine, prepared.Downloads, issues: prepared.Issues,
                    options: new(StartPaused: true, UseRules: false), checkLinks: false);
                intake.ShowDialog(this);
                if (!IsDisposed) status.Text = $"{prepared.Downloads.Length} {I18n.Get("Orders open in the left collector.", "4768ed7dd1c3")}";
            });
        };
        clear.Click += (_, _) =>
        {
            selected.Clear();
            loadingRows = true;
            try
            {
                foreach (ListViewItem item in entries.Items)
                {
                    item.Checked = false;
                    if (item.Tag is BiglyBtProfileEntry entry)
                    {
                        item.SubItems[3].Text = ProfileFileCount(entry, null);
                        item.SubItems[4].Text = ImportNetworkName(entry, entry.ImportNetwork);
                    }
                }
            }
            finally { loadingRows = false; }
            Render();
        };
        entries.SelectedIndexChanged += (_, _) => Render();
        changeNetwork.Click += (_, _) =>
        {
            if (entries.SelectedItems.Count != 1 || entries.SelectedItems[0] is not { Tag: BiglyBtProfileEntry entry } row ||
                !selected.TryGetValue(entry.Index, out var chosen) || entry.ImportNetworks.Length < 2) return;
            string nextNetwork = entry.ImportNetworks.First(value => value != (chosen.Network ?? entry.ImportNetwork));
            selected[entry.Index] = chosen with { Network = nextNetwork };
            row.SubItems[4].Text = ImportNetworkName(entry, nextNetwork);
            Render();
        };
        entries.ItemCheck += (_, change) =>
        {
            if (loadingRows) return;
            if (entries.Items[change.Index].Tag is not BiglyBtProfileEntry { Revision: { } revision } entry ||
                change.NewValue == CheckState.Checked && selected.Count >= Engine.BiglyBtProfileImportLimit)
            {
                change.NewValue = change.CurrentValue;
                return;
            }
            if (change.NewValue == CheckState.Checked) selected[entry.Index] = new(entry.Index, revision);
            else
            {
                selected.Remove(entry.Index);
                entries.Items[change.Index].SubItems[3].Text = ProfileFileCount(entry, null);
                entries.Items[change.Index].SubItems[4].Text = ImportNetworkName(entry, entry.ImportNetwork);
            }
            Render();
        };
        FormClosing += (_, _) => closing.Cancel();
        Render();

        async Task LoadPage(string path, int offset, string? expectedRevision = null) => await Run(async token =>
        {
            var preview = await Engine.PreviewBiglyBtProfile(path, offset, PageSize, token, expectedRevision);
            if (IsDisposed) return;
            bool revisionChanged = current is { } prior && prior.ProfileRevision != preview.ProfileRevision;
            bool cleared = selected.Count > 0 && (revisionChanged || !string.Equals(current?.Path, preview.Path, StringComparison.OrdinalIgnoreCase));
            if (cleared) selected.Clear();
            foreach (int index in selected.Keys.Where(index => index >= preview.Total).ToArray()) selected.Remove(index);
            current = preview;
            source.Text = preview.Path;
            loadingRows = true;
            entries.BeginUpdate();
            try
            {
                entries.Items.Clear();
                foreach (var entry in preview.Entries)
                {
                    if (selected.TryGetValue(entry.Index, out var previous) && previous.Revision != entry.Revision)
                        selected.Remove(entry.Index);
                    var route = ImportNetworkName(entry, selected.GetValueOrDefault(entry.Index)?.Network ?? entry.ImportNetwork);
                    var metadata = entry.MetadataSource switch { "profile-state" => "Profilzustand", "torrent-file" => I18n.Get(".torrent file", "33a940e244cb"), _ => "—" };
                    var row = new ListViewItem([entry.Name, entry.Category ?? "—", entry.SavedDestination ?? "—",
                        ProfileFileCount(entry, selected.GetValueOrDefault(entry.Index)?.FileOverrides), route,
                        entry.Networks is null ? "—" : string.Join(", ", entry.Networks), metadata, entry.Detail])
                    { Tag = entry, ToolTipText = PeerSourceText(entry) };
                    if (entry.Revision is null) row.ForeColor = DesktopAppearance.Current.Muted;
                    entries.Items.Add(row);
                    row.Checked = selected.ContainsKey(entry.Index);
                }
            }
            finally { entries.EndUpdate(); loadingRows = false; }
            status.Text = cleared ? I18n.Get("Reload the profile version. Mark the desired orders again.", "110caf88af2b") :
                preview.Entries.Length == 0 ? I18n.Get("This page does not contain orders.", "5d100c5a479b") :
                $"{preview.Offset + 1}–{preview.Offset + preview.Entries.Length} von {preview.Total} {I18n.Get("Contracts", "3210cf781ef6")}";
        });

        async Task Run(Func<CancellationToken, Task> work)
        {
            if (busy) return;
            busy = true;
            status.Text = I18n.Get("Read local torrent metadata …", "833fc90945fe");
            Render();
            try { await work(closing.Token); }
            catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or ArgumentException or FormatException or UnauthorizedAccessException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                busy = false;
                if (!IsDisposed) Render();
            }
        }

        void Render()
        {
            open.Enabled = !busy;
            refresh.Enabled = !busy && current is not null;
            back.Enabled = !busy && current is { Offset: > 0 };
            next.Enabled = !busy && current?.NextOffset is not null;
            queue.Text = selected.Count == 0 ? I18n.Get("Selection of the left-handed", "b8c80079f39d") : $"{selected.Count} {I18n.Get("to the left-handed collector", "2d3b34feb302")}";
            queue.Enabled = clear.Enabled = !busy && selected.Count > 0;
            entries.Enabled = !busy;
            previewFiles.Enabled = !busy && entries.SelectedItems.Count == 1 &&
                entries.SelectedItems[0].Tag is BiglyBtProfileEntry { Revision: not null };
            changeNetwork.Enabled = !busy && entries.SelectedItems.Count == 1 &&
                entries.SelectedItems[0].Tag is BiglyBtProfileEntry entry && entry.ImportNetworks.Length > 1 && selected.ContainsKey(entry.Index);
            paths.Enabled = !busy && current is not null;
        }
    }

    private static string ProfileFileCount(BiglyBtProfileEntry entry, BiglyBtProfileFileOverride[]? changes) =>
        changes is { Length: > 0 } ? $"{changes.Length:N0} angepasst" :
            entry.TotalFiles is int total ? $"{entry.SelectedFiles}/{total}" : "—";

    private BiglyBtProfileFileOverride[]? ShowFilePages(BiglyBtProfileFileInput request, BiglyBtProfileFiles page, bool canEdit, CancellationToken token)
    {
        using var dialog = ServicesWindow.Dialog($"{I18n.Get("File selection ·", "49a2b0a533e2")} {page.Name}", new Size(760, 460));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var changes = (request.FileOverrides ?? []).ToDictionary(item => item.Index, item => item.Selected);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        var table = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = canEdit,
            AccessibleName = I18n.Get("BiglyBT file selection", "ddbeceb2f8e8"), BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
        };
        table.Columns.Add(I18n.Get("File", "e9028a569297"), 460);
        table.Columns.Add(I18n.Get("Size", "aedc3f80989a"), 105);
        table.Columns.Add(I18n.Get("Takeover", "b111fdd03854"), 109);
        var toolbar = MainWindow.Toolbar();
        var back = MainWindow.Button(I18n.Get("Previous page", "6e8604c3ddf0"));
        var next = MainWindow.Button(I18n.Get("Next page", "85cd976e06fc"));
        var apply = MainWindow.Button(I18n.Get("Take over the file selection", "ff3ecd7dcb88"), primary: true);
        apply.DialogResult = DialogResult.OK;
        apply.Visible = canEdit;
        toolbar.Controls.AddRange([back, next, apply]);
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(10) };
        content.RowStyles.Add(new(SizeType.AutoSize));
        content.RowStyles.Add(new(SizeType.Percent, 100));
        content.RowStyles.Add(new(SizeType.AutoSize));
        content.Controls.Add(status, 0, 0);
        content.Controls.Add(table, 0, 1);
        content.Controls.Add(toolbar, 0, 2);
        dialog.Controls.Add(content);
        dialog.FormClosing += (_, _) => stop.Cancel();
        back.Click += async (_, _) => await OpenPage(Math.Max(0, page.Offset - request.Limit));
        next.Click += async (_, _) => { if (page.NextOffset is int offset) await OpenPage(offset); };
        bool drawing = false;
        int selectedCount = page.Selected;
        table.ItemCheck += (_, change) =>
        {
            if (drawing || !canEdit || table.Items[change.Index].Tag is not BiglyBtProfileFile file) return;
            bool selected = change.NewValue == CheckState.Checked;
            if (selected == (change.CurrentValue == CheckState.Checked)) return;
            if (selected != file.SavedSelected && !changes.ContainsKey(file.Index) && changes.Count >= Engine.BiglyBtProfileFileOverrideLimit)
            {
                change.NewValue = change.CurrentValue;
                status.Text = $"{I18n.Get("Up to", "d41d167760c8")} {Engine.BiglyBtProfileFileOverrideLimit:N0} {I18n.Get("Adjust files per order.", "5dbd9970d310")}";
                return;
            }
            if (selected == file.SavedSelected) changes.Remove(file.Index);
            else changes[file.Index] = selected;
            selectedCount += selected ? 1 : -1;
            table.Items[change.Index].SubItems[2].Text = FileText(selected);
            RenderSelection();
        };
        Draw();
        return dialog.ShowDialog(this) == DialogResult.OK ? Snapshot() : null;

        BiglyBtProfileFileOverride[] Snapshot() => changes.OrderBy(pair => pair.Key)
            .Select(pair => new BiglyBtProfileFileOverride(pair.Key, pair.Value)).ToArray();

        static string FileText(bool selected) => selected ? I18n.Get("Selected", "569bbd50b0bf") : "Skipped";

        async Task OpenPage(int offset)
        {
            back.Enabled = next.Enabled = apply.Enabled = table.Enabled = false;
            try
            {
                page = await Engine.PreviewBiglyBtProfileFiles(request with { Offset = offset, FileOverrides = Snapshot() }, stop.Token);
                if (!dialog.IsDisposed) Draw();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
            { if (!dialog.IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                if (!dialog.IsDisposed)
                {
                    table.Enabled = true;
                    back.Enabled = page.Offset > 0;
                    next.Enabled = page.NextOffset is not null;
                }
            }
        }

        void Draw()
        {
            selectedCount = page.Selected;
            drawing = true;
            table.BeginUpdate();
            try
            {
                table.Items.Clear();
                table.Items.AddRange(page.Files.Select(file => new ListViewItem([file.Path,
                    DownloadIntakeWindow.FormatSize(file.Length), FileText(file.Selected)]) { Tag = file, Checked = file.Selected }).ToArray());
            }
            finally { table.EndUpdate(); drawing = false; }
            RenderSelection();
            back.Enabled = page.Offset > 0;
            next.Enabled = page.NextOffset is not null;
        }

        void RenderSelection()
        {
            status.Text = $"{selectedCount:N0} von {page.Total:N0} {I18n.Get("Files selected", "606bf191f7e8")}" +
                (canEdit ? "" : (" " + I18n.Get("· Mark the job to change the file selection.", "bc2d572bbb34")));
            apply.Enabled = canEdit && selectedCount > 0;
        }
    }

    private static string ImportNetworkName(BiglyBtProfileEntry entry, string? network) => network switch
    {
        "public" => "Public",
        "i2p" when entry.I2pDiscovery == "disabled" => I18n.Get("I2P · Source search from", "94b017cf4796"),
        "i2p" when entry.I2pDiscovery == "dht" => I18n.Get("I2P · Requires DHT", "7a815aa701ab"),
        "i2p" when entry.I2pDiscovery == "tracker" => "I2P · Tracker",
        "i2p" => "I2P · SAM",
        _ => "—"
    };

    private static string PeerSourceText(BiglyBtProfileEntry entry)
    {
        if (entry.PeerSources is not { } scope) return entry.Detail;
        string[] disabled = [.. new[] { (scope.Trackers, "Tracker"), (scope.Dht, "DHT"),
            (scope.PeerExchange, I18n.Get("Peer exchange", "330c173cc985")), (scope.Incoming, I18n.Get("Incoming peers", "be7d9afb0c71")) }
            .Where(item => !item.Item1).Select(item => item.Item2)];
        return disabled.Length == 0 ? entry.Detail : $"{entry.Detail}{Environment.NewLine}Turned off in profile · {string.Join(", ", disabled)}";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) closing.Dispose();
        base.Dispose(disposing);
    }
}
