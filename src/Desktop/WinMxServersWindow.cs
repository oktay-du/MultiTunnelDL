using MultiTunnelDL.Core;

internal sealed class WinMxServersWindow : Form
{
    private readonly Engine engine;
    private readonly ListView servers = new()
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
        HideSelection = false, MultiSelect = false, AccessibleName = I18n.Get("OpenNap server list", "0479674bfa89")
    };
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly CheckBox numeric = new() { Text = I18n.Get("Reading IP addresses", "ec3caef3455e"), AutoSize = true };
    private readonly Button open = MainWindow.Button(I18n.Get("Open WSX …", "f5cecb028d60"));
    private readonly Button saved = MainWindow.Button(I18n.Get("Stored servers", "7e09762eb306"));
    private readonly Button save = MainWindow.Button(I18n.Get("Store marked servers", "6a84853421ae"));
    private readonly Button export = MainWindow.Button(I18n.Get("Exporting WSX …", "020976276f12"));
    private readonly Button remove = MainWindow.Button(I18n.Get("Removing servers", "fcf3e21ed791"));
    private readonly Button use = MainWindow.Button(I18n.Get("Take over for search", "f3aa6e7abb37"), true);
    private readonly Button resolve = MainWindow.Button(I18n.Get("Adopt META target for search", "59fa41a5c531"));
    private readonly Button notes = MainWindow.Button("Importhinweise …");
    private readonly CancellationTokenSource lifetime = new();
    private WinMxWsxPreview? preview;
    private string? path;
    private bool busy;

    internal string[] SelectedEndpoints { get; private set; } = [];

    internal WinMxServersWindow(Engine engine)
    {
        this.engine = engine;
        ServicesWindow.Style(this, "WinMX-Serverlisten", new Size(815, 515));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(700, 400);
        var theme = DesktopAppearance.Current;
        servers.BackColor = theme.Surface;
        servers.ForeColor = theme.Text;
        servers.Columns.Add("Server", 240);
        servers.Columns.Add(I18n.Get("Mode mode", "45517c77e57e"), 135);
        servers.Columns.Add("Version", 140);
        servers.Columns.Add(I18n.Get("Origin", "514fce97d257"), 180);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        status.MaximumSize = new Size(690, 0);
        var history = MainWindow.Button(I18n.Get("Import history …", "4bea55342763"));
        history.Click += (_, _) => ShowImportHistory();
        layout.Controls.Add(Actions(open, saved, numeric, notes, history), 0, 0);
        layout.Controls.Add(servers, 0, 1);
        layout.Controls.Add(Actions(save, export, remove, resolve, use), 0, 2);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => lifetime.Dispose();

        open.Click += async (_, _) =>
        {
            using var file = new OpenFileDialog
            {
                Title = I18n.Get("Open WinMX server list", "ff9060a35ad5"), Filter = "WinMX-Serverliste (*.wsx)|*.wsx", CheckFileExists = true
            };
            if (file.ShowDialog(this) == DialogResult.OK) await LoadPreview(file.FileName);
        };
        saved.Click += (_, _) => ShowSaved();
        numeric.CheckedChanged += async (_, _) => { if (path is string current) await LoadPreview(current); };
        use.Click += (_, _) => UseSelection();
        save.Click += async (_, _) => await SaveSelection();
        export.Click += async (_, _) => await ExportSelection();
        resolve.Click += async (_, _) => await ResolveSelectedMeta();
        remove.Click += (_, _) =>
        {
            if (servers.SelectedItems.Count == 1 && servers.SelectedItems[0].Tag is OpenNapServerProfile profile)
                _ = Work(() =>
                {
                    if (engine.RemoveOpenNapServer(profile.Id)) ShowSaved(I18n.Get("Removed server from the catalogue.", "94ca6986bb2e"));
                    return Task.CompletedTask;
                });
        };
        notes.Click += (_, _) => ShowNotes();
        servers.SelectedIndexChanged += (_, _) => RenderActions();
        servers.ItemChecked += (_, _) => RenderActions();
        ShowSaved();
    }

    private Task LoadPreview(string selectedPath) => Work(async () =>
    {
        var opened = await engine.PreviewWinMxWsx(selectedPath, numeric.Checked, lifetime.Token);
        if (IsDisposed) return;
        path = selectedPath;
        preview = opened;
        var rows = opened.Servers.Select(server => (server.Group, server.Endpoint, server.Meta, server.Use100,
            server.Version, server.AlreadySaved ? "Already stored" : opened.File, (object)server));
        Render(rows);
        status.Text = $"{opened.Servers.Length} {I18n.Get("Servers from", "dbbf1a27c0f7")} {opened.File} · {opened.IssueCount} {I18n.Get("Notes", "b791a5686bab")}";
    });

    private void ShowSaved(string? message = null)
    {
        preview = null;
        path = null;
        var profiles = engine.OpenNapServers();
        Render(profiles.Select(server => (server.Group, server.Endpoint, server.Meta, server.Use100,
            server.Version, server.Source, (object)server)));
        status.Text = message ?? (profiles.Length == 0 ? I18n.Get("Open a WSX file to read server groups.", "5f19098654aa") :
            $"{profiles.Length} stored OpenNap servers");
        RenderActions();
    }

    private void Render(IEnumerable<(string Group, string Endpoint, bool Meta, bool Use100, string? Version, string Source, object Tag)> rows)
    {
        servers.BeginUpdate();
        try
        {
            servers.Items.Clear();
            servers.Groups.Clear();
            foreach (var group in rows.GroupBy(row => row.Group, StringComparer.OrdinalIgnoreCase))
            {
                var section = new ListViewGroup(group.Key, group.Key);
                servers.Groups.Add(section);
                foreach (var row in group)
                {
                    string mode = row.Meta ? "META" : "OpenNap";
                    if (row.Use100) mode += " · 100";
                    servers.Items.Add(new ListViewItem([row.Endpoint, mode, row.Version ?? "—", row.Source], section)
                        { Tag = row.Tag });
                }
            }
        }
        finally { servers.EndUpdate(); }
    }

    private Task SaveSelection() => Work(async () =>
    {
        if (preview is not { } shown || path is not string file) return;
        int[] selected = servers.CheckedItems.Cast<ListViewItem>().Select(item => ((WinMxWsxRow)item.Tag!).Line).ToArray();
        var result = await engine.ImportWinMxWsx(file, shown.Sha256, selected, shown.IncludeNumericAddresses, lifetime.Token, shown.Revision);
        if (IsDisposed) return;
        ShowSaved($"{result.Added.Length} {I18n.Get("stored ·", "b12e628bef51")} {result.AlreadySaved} {I18n.Get("already available · proof", "6e9d9df5b65c")} {result.ReceiptId}");
        var added = result.Added.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (ListViewItem item in servers.Items)
            if (item.Tag is OpenNapServerProfile profile && added.Contains(profile.Id) && !profile.Meta) item.Checked = true;
    });

    private void ShowImportHistory()
    {
        var imports = engine.WinMxWsxImports();
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("WSX import history", "513314e24f6a"), new Size(765, 430));
        var output = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both };
        var lines = new List<string>();
        if (imports.Length == 0) lines.Add(I18n.Get("No imports are stored.", "18b316349b5d"));
        foreach (var item in imports)
        {
            lines.Add($"{item.ImportedAt.ToLocalTime():g} · {item.FileName} · {item.Id}");
            lines.Add($"SHA-256 {item.Sha256}");
            lines.AddRange(item.Lines.Select(line =>
                $"  {I18n.Get("Line", "e3ee87b136fa")} {line.Line} · {line.Group} · {line.Endpoint} · {(line.Outcome == "added" ? I18n.Get("Saved", "5e2338e21142") : I18n.Get("Already existing", "fe250e7c72ea"))}"));
            lines.Add("");
        }
        output.Lines = [.. lines];
        dialog.Controls.Add(output);
        dialog.ShowDialog(this);
    }

    private Task ExportSelection() => Work(async () =>
    {
        if (preview is not null) return;
        string[] ids = servers.CheckedItems.Cast<ListViewItem>().Select(item => ((OpenNapServerProfile)item.Tag!).Id).ToArray();
        var input = new WinMxWsxExportInput(Ids: ids.Length == 0 ? null : ids);
        var reviewed = engine.PreviewWinMxWsxExport(input);
        using var file = new SaveFileDialog
        {
            Title = $"{reviewed.Servers:N0} {I18n.Get("Export stored servers", "dd246680e534")}", FileName = "opennap-server.wsx",
            Filter = "WinMX-Serverliste (*.wsx)|*.wsx", AddExtension = true, OverwritePrompt = false
        };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        var result = await engine.ExportWinMxWsx(input with { Path = file.FileName, ExpectedSha256 = reviewed.Sha256 }, lifetime.Token);
        if (!IsDisposed) status.Text = $"{result.Preview.Servers:N0} Server in {Path.GetFileName(result.Path)} exportiert.";
    });

    private void UseSelection()
    {
        var selected = servers.CheckedItems.Cast<ListViewItem>().Select(item => item.Tag switch
        {
            OpenNapServerProfile profile => (profile.Endpoint, profile.Meta),
            WinMxWsxRow row => (row.Endpoint, row.Meta),
            _ => ("", true)
        }).ToArray();
        if (selected.Any(item => item.Item2))
        {
            status.Text = I18n.Get("For a META entry, first determine the destination and select stored META servers in the list.", "f4ae9e459c52");
            return;
        }
        string[] endpoints = selected.Select(item => item.Item1).Distinct(StringComparer.Ordinal).ToArray();
        if (endpoints.Length is < 1 or > 8)
        {
            status.Text = I18n.Get("Mark one to eight servers for the OpenNap search.", "2510c37e3584");
            return;
        }
        SelectedEndpoints = endpoints;
        DialogResult = DialogResult.OK;
    }

    private Task ResolveSelectedMeta() => Work(async () =>
    {
        if (servers.SelectedItems.Count != 1 || servers.SelectedItems[0].Tag is not OpenNapServerProfile { Meta: true } meta)
            return;
        status.Text = I18n.Get("Ask the selected META server for the destination …", "f72371823a00");
        var target = await engine.ResolveOpenNapMetaServer(meta.Id, lifetime.Token);
        if (IsDisposed) return;
        SelectedEndpoints = [target.Endpoint];
        DialogResult = DialogResult.OK;
    });

    private void ShowNotes()
    {
        if (preview is not { IssueCount: > 0 } shown) return;
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Notes on WSX import", "a17609cd34fc"), new Size(650, 350));
        var report = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, AccessibleName = "WSX-Importhinweise" };
        report.Lines = [.. shown.Issues.Select(issue => $"{I18n.Get("Line", "e3ee87b136fa")} {issue.Line} · {issue.Message}"),
            .. (shown.IssueCount > shown.Issues.Length ? new[] { $"{shown.IssueCount - shown.Issues.Length} Other information" } : [])];
        dialog.Controls.Add(report);
        dialog.ShowDialog(this);
    }

    private async Task Work(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        RenderActions();
        try { await action(); }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
        { if (!IsDisposed && !lifetime.IsCancellationRequested) status.Text = I18n.Display(error.Message); }
        finally
        {
            busy = false;
            if (!IsDisposed) RenderActions();
        }
    }

    private void RenderActions()
    {
        open.Enabled = numeric.Enabled = servers.Enabled = !busy;
        saved.Enabled = !busy && preview is not null;
        save.Enabled = !busy && preview is not null && servers.CheckedItems.Count > 0;
        export.Enabled = !busy && preview is null && servers.Items.Count > 0;
        remove.Enabled = !busy && preview is null && servers.SelectedItems.Count == 1;
        resolve.Enabled = remove.Enabled && servers.SelectedItems[0].Tag is OpenNapServerProfile { Meta: true };
        use.Enabled = !busy && servers.CheckedItems.Count > 0;
        notes.Enabled = !busy && preview is { IssueCount: > 0 };
    }

    private static FlowLayoutPanel Actions(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        panel.Controls.AddRange(controls);
        return panel;
    }
}
