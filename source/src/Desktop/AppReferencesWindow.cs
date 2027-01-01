using MultiTunnelDL.Core;

internal sealed class AppReferencesWindow : Form
{
    private readonly TextBox query = new() { Dock = DockStyle.Fill, PlaceholderText = I18n.Get("Search for app, theme or number", "f0f68eb58d7b"),
        AccessibleName = I18n.Get("Searching App Comparison", "631d8f757508"), MaxLength = 160 };
    private readonly ListBox apps = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
        AccessibleName = I18n.Get("Found programs and services", "745c4cbdab32"), BackColor = DesktopAppearance.Current.Surface,
        ForeColor = DesktopAppearance.Current.Text, BorderStyle = BorderStyle.FixedSingle };
    private readonly RichTextBox detail = new() { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false,
        WordWrap = true, BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text,
        BorderStyle = BorderStyle.None, AccessibleName = I18n.Get("Model, project status, extension, test case and sources", "5f4b628cbd65") };
    private readonly Button open = MainWindow.Button(I18n.Get("Functional area", "25f94a700feb"), true);
    private readonly Label count = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private AppReference[] rows = [];
    internal string? SelectedGroup { get; private set; }

    internal AppReferencesWindow(string initial)
    {
        Text = I18n.Get("App comparison · MultiTunnelDL", "cbb0de569e1a");
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimumSize = new(740, 450);
        ClientSize = new(1060, 670);
        BackColor = DesktopAppearance.Current.Surface;
        ForeColor = DesktopAppearance.Current.Text;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), RowCount = 3, ColumnCount = 2 };
        grid.ColumnStyles.Add(new(SizeType.Percent, 32));
        grid.ColumnStyles.Add(new(SizeType.Percent, 68));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        var tools = MainWindow.Toolbar();
        var clear = MainWindow.Button(I18n.Get("Show all", "d8612756c353"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        clear.Click += (_, _) => { query.Clear(); query.Focus(); };
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        tools.WrapContents = true;
        var audit = MainWindow.Button(I18n.Get("Opening a local report …", "cbf23f5fbd0a"));
        var options = MainWindow.Button("Optionslexikon");
        options.Click += (_, _) => { using var window = new LocalAppAuditWindow(null); window.ShowDialog(this); };
        audit.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "MultiTunnelDL-Verbindungsanalyse (*.html)|*.html",
                Title = I18n.Get("Reading Private Report as Data", "66868f1c1401"), CheckFileExists = true, RestoreDirectory = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            audit.Enabled = false;
            try
            {
                using var report = await LocalAppAudit.Open(picker.FileName);
                if (IsDisposed || Disposing) return;
                int selected = apps.SelectedIndex;
                using var viewer = new LocalAppAuditWindow(report, selected >= 0 && selected < rows.Length ? rows[selected].Id : 0);
                viewer.ShowDialog(this);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                if (!IsDisposed) MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("Local report", "e20a0c15647e"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { if (!audit.IsDisposed) audit.Enabled = true; }
        };
        tools.Controls.AddRange([clear, open, audit, options, close]);
        grid.Controls.Add(query, 0, 0);
        grid.Controls.Add(count, 1, 0);
        grid.Controls.Add(apps, 0, 1);
        grid.Controls.Add(detail, 1, 1);
        grid.Controls.Add(tools, 0, 2);
        grid.SetColumnSpan(tools, 2);
        Controls.Add(grid);
        query.Text = initial;
        query.TextChanged += (_, _) => RefreshRows();
        apps.SelectedIndexChanged += (_, _) => ShowRow();
        open.Click += (_, _) => { if (SelectedGroup != null) DialogResult = DialogResult.OK; };
        Shown += (_, _) => { RefreshRows(); query.Focus(); query.SelectAll(); };
    }

    private void RefreshRows()
    {
        apps.BeginUpdate();
        try
        {
            apps.Items.Clear();
            rows = AppReferenceCatalog.Find(query.Text);
            foreach (var row in rows) apps.Items.Add($"{row.Id:00}   {row.Name}");
            count.Text = $"{rows.Length} {I18n.Get("Hit · Function comparison without installation test", "9bf4c2f7dd38")}";
            if (rows.Length > 0) apps.SelectedIndex = 0;
            else ShowRow();
        }
        finally { apps.EndUpdate(); }
    }

    private void ShowRow()
    {
        int index = apps.SelectedIndex;
        open.Enabled = index >= 0 && index < rows.Length;
        SelectedGroup = null;
        detail.Clear();
        if (!open.Enabled)
        {
            detail.Text = I18n.Get("No hit. Search for \"Tracker\", \"Audio\" or \"WinMX\".", "d80cc0d6a876");
            return;
        }
        var row = rows[index];
        SelectedGroup = row.Group;
        using var heading = new Font(detail.Font, FontStyle.Bold);
        Write(row.Name + "   ·   " + row.Title, row.Scope + "\n" + row.Observation);
        Write(I18n.Get("Connections and data paths", "48b7b17dadde"), row.Connection);
        Write(I18n.Get("Functions in comparison", "01394ac238e7"), "• " + string.Join("\n• ", row.Functions));
        Write("In MultiTunnelDL   ·   " + row.Group, row.Available);
        if (row.Extensions.Length > 0)
        {
            Write($"{I18n.Get("Extensions in comparison ·", "d47a6e17bd68")}   {row.Extensions.Length}",
                I18n.Get("The specifications describe the own implementation. In the case of open functions, the module indicates a possible starting point.", "1cee1231f568"));
            foreach (var item in row.Extensions)
                Write(item.Name + "   ·   " + item.Status, item.Detail + (item.Module == "–" ? "" : "\n" + item.Module));
        }
        Write(I18n.Get("Planned extension", "0cf0289c4edf"), row.Next);
        Write(I18n.Get("Extension test case", "ab70657160d2"), row.Check);
        Write(I18n.Get("Own modules", "1fa26eac175b"), string.Join("   ·   ", row.Modules));
        if (row.Sources.Length > 0)
            Write(I18n.Get("Sources for Copying", "1d03e2f153fa"), string.Join("\n\n", row.Sources.Select(s => s.Label + "\n" + s.Url)));
        detail.Select(0, 0);
        detail.ScrollToCaret();

        void Write(string title, string body)
        {
            detail.SelectionFont = heading;
            detail.AppendText(title + "\n");
            detail.SelectionFont = detail.Font;
            detail.AppendText(body + "\n\n");
        }
    }
}
