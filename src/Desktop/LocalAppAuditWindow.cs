using MultiTunnelDL.Core;

internal sealed class LocalAppAuditWindow : Form
{
    private readonly LocalAppAudit? report;
    private readonly ComboBox program = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 255, AccessibleName = I18n.Get("Programme", "1968b3b25513") };
    private readonly ComboBox section = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 208, AccessibleName = I18n.Get("Area", "14d5fc54b22c") };
    private readonly TextBox search = new() { Width = 200, MaxLength = 160, PlaceholderText = I18n.Get("Field, file, symbol …", "1d204895d449"), AccessibleName = I18n.Get("Search report", "8ea9ae44118e") };
    private readonly ListView table = new() { Dock = DockStyle.Fill, View = View.Details, MultiSelect = false, FullRowSelect = true,
        HideSelection = false, BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text,
        AccessibleName = I18n.Get("Local analysis", "9d6a9bfeb4e8") };
    private readonly TextBox info = new() { Multiline = true, Dock = DockStyle.Fill, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text, AccessibleName = I18n.Get("Reference and explanation", "0de9f5b0edd8") };
    private readonly Label counter = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private readonly Button previous = MainWindow.Button(I18n.Get("Back", "548611ce58f7"));
    private readonly Button next = MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b"));
    private int offset;
    private LocalAuditRow[] page = [];

    internal LocalAppAuditWindow(LocalAppAudit? report, int appId = 0)
    {
        this.report = report;
        MinimumSize = new Size(710, 470);
        ServicesWindow.Style(this, report is null ? "MultiTunnelDL · Optionslexikon" :
            (I18n.Get("MultiTunnelDL · Private Report ·", "ac634cdade09") + " ") + report.Date, new Size(1160, 730));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new(12) };
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 72));
        grid.RowStyles.Add(new(SizeType.Percent, 28));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        var top = MainWindow.Toolbar();
        top.WrapContents = true;
        if (report != null)
        {
            program.Items.AddRange(report.Counts.Select(x => $"{x.Id:00}   {x.Name}").ToArray());
            section.Items.AddRange(LocalAppAudit.Sections.ToArray());
            program.SelectedIndex = Math.Max(0, Array.FindIndex(report.Counts, x => x.Id == appId));
            section.SelectedIndex = 0;
            top.Controls.AddRange([program, section]);
        }
        var find = MainWindow.Button(I18n.Get("Search", "dd097e77dd73"), true);
        var reset = MainWindow.Button(I18n.Get("Reset", "1ba0463c46e6"));
        top.Controls.AddRange([search, find, reset]);
        grid.Controls.Add(top, 0, 0);
        table.Columns.Add(I18n.Get("Entry", "99b9259f15b1"), 255);
        table.Columns.Add(I18n.Get("Findings", "868fe9d309b8"), 145);
        table.Columns.Add(I18n.Get("Value and significance", "88a5a64f74c8"), 410);
        if (report != null) table.Columns.Add(I18n.Get("Reference", "523154a65887"), 295);
        grid.Controls.Add(table, 0, 1);
        grid.Controls.Add(info, 0, 2);
        var bar = MainWindow.Toolbar();
        bar.WrapContents = true;
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        bar.Controls.AddRange([previous, next, close, counter]);
        grid.Controls.Add(bar, 0, 3);
        AcceptButton = find;
        CancelButton = close;
        find.Click += (_, _) => RefreshPage(0);
        reset.Click += (_, _) => { search.Clear(); RefreshPage(0); };
        previous.Click += (_, _) => RefreshPage(Math.Max(0,offset - 200));
        next.Click += (_, _) => RefreshPage(offset + 200);
        program.SelectedIndexChanged += (_, _) => RefreshPage(0);
        section.SelectedIndexChanged += (_, _) => RefreshPage(0);
        table.SelectedIndexChanged += (_, _) =>
        {
            if (table.SelectedIndices.Count == 0 || table.SelectedIndices[0] >= page.Length) return;
            var r = page[table.SelectedIndices[0]];
            info.Text = string.Join(Environment.NewLine, new[] {r.Field, r.Status, r.Value, r.Location}.Where(s => s.Length > 0));
        };
        Shown += (_, _) => RefreshPage(0);
    }

    private void RefreshPage(int start)
    {
        table.BeginUpdate();
        try
        {
            offset = start;
            table.Items.Clear();
            info.Clear();
            int total;
            if (report == null)
            {
                var found = LocalAppAudit.FindOption(search.Text);
                total = found.Length;
                page = found.Skip(offset).Take(200).Select(x => new LocalAuditRow(x.Key, I18n.Get("Declaration", "f9c1bddd1ec3"), x.Value, "")).ToArray();
            }
            else
            {
                if (program.SelectedIndex < 0 || section.SelectedIndex < 0) return;
                var result = report.Page(report.Counts[program.SelectedIndex].Id, section.SelectedIndex, search.Text, offset);
                total = result.Total;
                page = result.Rows;
            }
            foreach (var r in page) table.Items.Add(new ListViewItem([r.Field, r.Status, r.Value, r.Location]));
            previous.Enabled = offset > 0;
            next.Enabled = total > offset + page.Length;
            counter.Text = total == 0 ? I18n.Get("No hits", "6df7e9f71b5f") : $"{start + 1}–{start + page.Length} von {total:N0} {I18n.Get("· Read only", "d94305c8c798")}";
            if (page.Length > 0) table.Items[0].Selected = true;
            else info.Text = I18n.Get("No matching entries. Please select a different area or search term.", "65b4d061cb25");
        }
        catch (FormatException error)
        {
            previous.Enabled = next.Enabled = false;
            counter.Text = I18n.Get("Not legible", "05abf05bbe98");
            info.Text = I18n.Display(error.Message);
        }
        finally { table.EndUpdate(); }
    }
}
