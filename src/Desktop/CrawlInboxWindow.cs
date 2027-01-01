using MultiTunnelDL.Core;

internal sealed class CrawlInboxWindow : Form
{
    private readonly System.Windows.Forms.Timer watcher = new() { Interval = 4000 };
    internal string[] SelectedFiles { get; private set; } = [];

    internal CrawlInboxWindow(Engine engine)
    {
        ServicesWindow.Style(this, "MultiTunnelDL · Crawljob-Import", new Size(740, 435));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), RowCount = 4, ColumnCount = 1 };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        var bar = MainWindow.Toolbar();
        var set = MainWindow.Button(I18n.Get("Select the folder …", "8def5f363442"));
        var off = MainWindow.Button(I18n.Get("Remove Folder Share", "123670245d31"));
        var refresh = MainWindow.Button(I18n.Get("Now check", "0ceedfb0d6a6"));
        bar.Controls.AddRange([set, off, refresh]);
        grid.Controls.Add(bar, 0, 0);
        var files = new ListView
        {
            View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true, MultiSelect = true, HideSelection = false, ShowItemToolTips = true,
            BackColor = Color.FromArgb(19, 31, 44), ForeColor = ForeColor
        };
        files.Columns.Add(I18n.Get("File", "e9028a569297"), 350);
        files.Columns.Add(I18n.Get("Size", "aedc3f80989a"), 92);
        files.Columns.Add(I18n.Get("Amended", "d63c93a908a9"), 180);
        files.Columns.Add(I18n.Get("Automatic import", "c80334cb71cc"), 205);
        grid.Controls.Add(files, 0, 1);
        var note = MainWindow.MakeLabel("", Color.Silver);
        note.AutoSize = true;
        var information = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var badge = new CheckBox { Text = I18n.Get("Show file number also in the main window", "5d4ff25b10ac"), Checked = engine.CrawlInboxSettings().Badge, AutoSize = true };
        information.Controls.AddRange([badge, note]);
        grid.Controls.Add(information, 0, 2);
        var apply = MainWindow.Button(I18n.Get("Opening in the left-handed", "6ea59a57bef3"), true);
        apply.Enabled = false;
        grid.Controls.Add(apply, 0, 3);
        files.SelectedIndexChanged += (_, _) => apply.Enabled = files.SelectedItems.Count > 0;
        apply.Click += (_, _) =>
        {
            SelectedFiles = files.SelectedItems.Cast<ListViewItem>().Select(row => ((CrawlInboxEntry)row.Tag!).Path).ToArray();
            if (SelectedFiles.Length != 0) DialogResult = DialogResult.OK;
        };
        files.DoubleClick += (_, _) => apply.PerformClick();
        var updating = false;
        set.Click += async (_, _) =>
        {
            using var picker = new FolderBrowserDialog { InitialDirectory = engine.CrawlInboxFolder(), Description = I18n.Get("Local Crawljob Entrance", "0958b8763d2c") };
            if (picker.ShowDialog(this) == DialogResult.OK && Save(picker.SelectedPath)) await UpdateRows();
        };
        off.Click += async (_, _) => { if (Save("")) await UpdateRows(); };
        refresh.Click += async (_, _) => await UpdateRows();
        badge.Click += (_, _) =>
        {
            try { engine.SetCrawlInboxBadge(badge.Checked); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { badge.Checked = engine.CrawlInboxSettings().Badge; note.Text = I18n.Display(error.Message); }
        };
        watcher.Tick += async (_, _) => await UpdateRows();
        Shown += async (_, _) => { watcher.Start(); await UpdateRows(); };
        FormClosed += (_, _) => watcher.Dispose();

        bool Save(string folder)
        {
            try { engine.SetCrawlInboxFolder(folder); return true; }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { note.Text = I18n.Display(error.Message); return false; }
        }

        async Task UpdateRows()
        {
            if (updating) return;
            updating = true;
            try
            {
                var folder = engine.CrawlInboxFolder();
                var entries = await Task.Run(engine.ScanCrawlInbox);
                if (IsDisposed || folder != engine.CrawlInboxFolder()) return;
                var selected = files.SelectedItems.Cast<ListViewItem>().Select(row => ((CrawlInboxEntry)row.Tag!).Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var receipts = engine.CrawlInboxReceipts().ToDictionary(item => item.FileName, StringComparer.OrdinalIgnoreCase);
                files.BeginUpdate();
                try
                {
                    files.Items.Clear();
                    foreach (var entry in entries)
                    {
                        var status = receipts.GetValueOrDefault(entry.FileName);
                        bool done = status is not null && status.ChangedAt == entry.ChangedAt && status.Bytes == entry.Bytes;
                        var row = new ListViewItem([entry.FileName, $"{entry.Bytes / 1024d:0.0} KiB", entry.ChangedAt.ToLocalTime().ToString("g"),
                            done ? $"{status!.Queued} Other, with a floor covering" + (status.Details is null ? "" : (" " + I18n.Get("· Notes", "c9454b5512ac"))) : I18n.Get("Open", "64509e1af49c")])
                        { Tag = entry };
                        if (done) row.ToolTipText = status!.Details ?? "";
                        files.Items.Add(row);
                        row.Selected = selected.Contains(entry.Path);
                    }
                }
                finally { files.EndUpdate(); }
                note.Text = folder.Length == 0 ? I18n.Get("Select a local folder.", "29d235be7a2f") : $"{entries.Length} Crawljobs in {folder}";
                off.Enabled = folder.Length > 0;
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { if (!IsDisposed) { files.Items.Clear(); note.Text = I18n.Display(error.Message); } }
            finally { updating = false; }
        }
    }
}
