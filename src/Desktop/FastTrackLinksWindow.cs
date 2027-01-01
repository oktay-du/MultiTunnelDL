using MultiTunnelDL.Core;

internal sealed class FastTrackLinksWindow : Form
{
    private sealed record Row(string Hash, DownloadInput? Input, int? ImportIndex = null);
    private (string Path, string Sha256)? fileReview;

    internal DownloadInput[] SelectedDownloads { get; private set; } = [];

    private readonly TextBox input = MainWindow.Editor("", multiline: true);
    private readonly ListView results = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true };
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);

    internal FastTrackLinksWindow(IEnumerable<string>? supplied = null)
    {
        ServicesWindow.Style(this, "KaZaA-Linkvorschau", new Size(1050, 440));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(580, 310);
        input.Dock = DockStyle.Fill;
        input.MaxLength = 512 * 1024;
        input.ScrollBars = ScrollBars.Vertical;
        input.AccessibleName = "KaZaA-Dateilinks";
        input.PlaceholderText = I18n.Get("Insert Sig2Dat links, FastTrack magnet links or a K-Sig export", "9451f02a6212");
        results.AccessibleName = I18n.Get("FastTrack metadata", "20db85497b9e");
        results.Columns.Add("Format", 104);
        results.Columns.Add(I18n.Get("File name", "9b5378efc9fc"), 300);
        results.Columns.Add(I18n.Get("Size", "aedc3f80989a"), 120);
        results.Columns.Add(I18n.Get("Fast Track identifier", "3d607f71de4a"), 410);
        var inspect = MainWindow.Button(I18n.Get("Reading links", "20351dd6ec31"), true);
        inspect.Click += (_, _) => Inspect();
        var openExport = MainWindow.Button(I18n.Get("Open K-Sig Export …", "f74b54ce8a40"));
        var openDat = MainWindow.Button(I18n.Get("Open the DAT file …", "e33b48099842"));
        var identify = MainWindow.Button(I18n.Get("Calculate the file identification …", "2720357b3e21"));
        var enqueue = MainWindow.Button(I18n.Get("To the left-handed", "e72e697fa5e5"), true);
        enqueue.Enabled = false;
        CancellationTokenSource? active = null;
        FormClosing += (_, _) => active?.Cancel();
        openExport.Click += async (_, _) => await ReadFile("K-Sig-Exporte (*.htm;*.html;*.txt)|*.htm;*.html;*.txt", ReadReview);
        openDat.Click += async (_, _) => await ReadFile("KaZaA-DAT-Dateien (*.dat)|*.dat", ReadReview);
        identify.Click += async (_, _) => await ReadFile("Alle Dateien (*.*)|*.*", async (path, token) =>
        {
            var entry = await FastTrackIdentity.ReadFile(path, token);
            if (IsDisposed) return;
            results.Items.Add(new ListViewItem(["UUHash", entry.FileName, $"{entry.Size:N0} Bytes", entry.HashHex])
            {
                Tag = new Row(entry.HashHex, null)
            });
            status.Text = $"{I18n.Get("FastTrack identifier", "0c92845f39cf")} {entry.SampledBytes:N0} {I18n.Get("read bytes", "980011898336")}";
        });
        var openFilters = MainWindow.Button(I18n.Get("View the IP list …", "efbf7122d39d"));
        openFilters.Click += (_, _) =>
        {
            using var window = new LegacyIpFilterWindow();
            window.ShowDialog(this);
        };
        var copy = MainWindow.Button(I18n.Get("Copy identifier", "d2410a932eec"));
        copy.Enabled = false;
        results.SelectedIndexChanged += (_, _) =>
        {
            copy.Enabled = SelectedIdentifier() is not null;
            enqueue.Enabled = Selection().Any(row => row.Input is not null || row.ImportIndex is not null);
        };
        enqueue.Click += async (_, _) =>
        {
            if (fileReview is not { } review)
            {
                SelectedDownloads = [.. Selection().Select(row => row.Input).OfType<DownloadInput>().Distinct()];
                if (SelectedDownloads.Length > 0) DialogResult = DialogResult.OK;
                return;
            }
            int[] entries = Selection().Select(row => row.ImportIndex).OfType<int>().ToArray();
            if (entries.Length == 0) return;
            await Work(async token =>
            {
                var selected = await Engine.PrepareFastTrackImport(new(review.Path, review.Sha256, entries), token);
                if (IsDisposed) return;
                SelectedDownloads = selected;
                DialogResult = DialogResult.OK;
            });
        };
        copy.Click += (_, _) =>
        {
            if (SelectedIdentifier() is not string hash) return;
            try { Clipboard.SetText(hash); }
            catch (System.Runtime.InteropServices.ExternalException)
            { status.Text = I18n.Get("The intermediate storage is currently occupied.", "121a293ddca4"); }
        };
        var tools = MainWindow.Toolbar();
        tools.WrapContents = true;
        tools.Controls.AddRange([inspect, openExport, openDat, identify, openFilters, copy, enqueue, status]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Absolute, 105));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);
        layout.Controls.Add(input, 0, 0);
        layout.Controls.Add(tools, 0, 1);
        layout.Controls.Add(results, 0, 2);
        if (supplied is not null)
        {
            input.Lines = supplied.Take(501).ToArray();
            Inspect();
            Shown += (_, _) =>
            {
                foreach (ListViewItem item in results.Items)
                    if (item.Tag is Row { Input: not null } or Row { ImportIndex: not null }) item.Selected = true;
            };
        }

        async Task ReadFile(string filter, Func<string, CancellationToken, Task> preview)
        {
            if (active is not null) return;
            using var picker = new OpenFileDialog { Filter = filter, CheckFileExists = true, RestoreDirectory = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            fileReview = null;
            results.Items.Clear();
            await Work(token => preview(picker.FileName, token));
        }

        async Task ReadReview(string path, CancellationToken token)
        {
            var preview = await Engine.PreviewFastTrackImport(path, token);
            if (IsDisposed) return;
            fileReview = (path, preview.Sha256);
            foreach (var entry in preview.Entries)
                results.Items.Add(new ListViewItem([entry.Format, entry.Name ?? "",
                    entry.Size is long bytes ? $"{bytes:N0} Bytes" : "", entry.Hash])
                { Tag = new Row(entry.Hash, null, entry.DownloadLink is null ? null : entry.Index) });
            foreach (var issue in preview.Issues)
                results.Items.Add(new ListViewItem([$"Line {issue.Line}", issue.Message, "", ""]));
            status.Text = preview.StoredSources is int count ? $"{count} {I18n.Get("stored sources ·", "240d87358a04")} {preview.StoredRanges} {I18n.Get("stored areas", "362ba1b74288")}" :
                $"{preview.Entries.Length} {I18n.Get("Recognized ·", "f56117267043")} {preview.Issues.Length} {I18n.Get("Notes", "b791a5686bab")}";
        }

        async Task Work(Func<CancellationToken, Task> action)
        {
            if (active is not null) return;
            using var operation = new CancellationTokenSource();
            active = operation;
            openExport.Enabled = openDat.Enabled = identify.Enabled = inspect.Enabled = enqueue.Enabled = false;
            try { await action(operation.Token); }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                active = null;
                if (!IsDisposed)
                {
                    openExport.Enabled = openDat.Enabled = identify.Enabled = inspect.Enabled = true;
                    enqueue.Enabled = Selection().Any(row => row.Input is not null || row.ImportIndex is not null);
                }
            }
        }
    }

    private string? SelectedIdentifier() =>
        results.SelectedItems.Count == 1 ? (results.SelectedItems[0].Tag as Row)?.Hash : null;

    private IEnumerable<Row> Selection() => results.SelectedItems.Cast<ListViewItem>().Select(item => item.Tag).OfType<Row>();

    private static Row DownloadRow(string hash, long? size, string? name)
    {
        try { return new(hash, new(Engine.FastTrackDownloadLink(hash, size, name))); }
        catch (FormatException) { return new(hash, null); }
    }

    private void Inspect()
    {
        fileReview = null;
        results.Items.Clear();
        if (input.TextLength == 0)
        {
            status.Text = I18n.Get("Add FastTrack links or a K-Sig export.", "6f1455794a27");
            return;
        }
        try { ShowExport(FastTrackLink.PreviewExport(input.Text)); }
        catch (FormatException error) { status.Text = I18n.Display(error.Message); }
    }

    private void ShowExport(FastTrackPreviewExport preview)
    {
        results.BeginUpdate();
        try
        {
            foreach (var item in preview.Entries)
            {
                results.Items.Add(new ListViewItem([
                    item.Format == "sig2dat" ? "Sig2Dat" : "Magnet", item.FileName ?? "",
                    item.Size is long size ? $"{size:N0} Bytes" : "", item.HashHex
                ]) { Tag = new Row(item.HashHex, item.DownloadLink is { } link ? new DownloadInput(link) : null) });
            }
            foreach (var issue in preview.Issues)
                results.Items.Add(new ListViewItem([$"Line {issue.Line}", issue.Message, "", ""]));
            status.Text = $"{preview.Entries.Length} {I18n.Get("Recognized ·", "f56117267043")} {preview.Issues.Length} {I18n.Get("Notes", "b791a5686bab")}";
        }
        finally { results.EndUpdate(); }
    }
}
