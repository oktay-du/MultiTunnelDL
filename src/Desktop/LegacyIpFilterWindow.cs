using MultiTunnelDL.Core;

internal sealed class LegacyIpFilterWindow : Form
{
    internal LegacyIpFilterWindow()
    {
        ServicesWindow.Style(this, I18n.Get("View the IP list", "ee3eeddd3ec5"), new Size(850, 470));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(530, 290);
        var summary = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        summary.AccessibleName = I18n.Get("Evaluation of the IP list", "de881c0b423e");
        var rows = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
        rows.Columns.Add(I18n.Get("Line", "e3ee87b136fa"), 65);
        rows.Columns.Add("Format", 122);
        rows.Columns.Add(I18n.Get("IPv4 of", "037dd336ae19"), 118);
        rows.Columns.Add(I18n.Get("IPv4 to", "c2808b288590"), 118);
        rows.Columns.Add(I18n.Get("Filter value", "6922364d575f"), 80);
        rows.Columns.Add(I18n.Get("Description", "e9262f007dfb"), 285);
        rows.AccessibleName = I18n.Get("Areas from the IP list", "be5f5999d27a");
        var open = MainWindow.Button(I18n.Get("Open file …", "4ca304b65caa"), true);
        open.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Filter = "IP-Listen (*.txt;*.p2p;*.dat)|*.txt;*.p2p;*.dat", CheckFileExists = true, RestoreDirectory = true
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            string path = picker.FileName;
            open.Enabled = false;
            rows.Items.Clear();
            try
            {
                var report = await Task.Run(() => LegacyIpFilter.PreviewFile(path, CancellationToken.None));
                if (IsDisposed) return;
                rows.BeginUpdate();
                try
                {
                    rows.Items.AddRange(report.Ranges.Select(range => new ListViewItem([
                        range.Line.ToString(), range.Format, range.Start, range.End,
                        range.AccessLevel?.ToString() ?? "", range.Label ?? ""
                    ])).ToArray());
                    rows.Items.AddRange(report.Issues.Select(issue => new ListViewItem([
                        issue.Line.ToString(), I18n.Get("Invalidity", "8f4153b13b04"), "", "", "", issue.Reason
                    ])).ToArray());
                }
                finally { rows.EndUpdate(); }
                summary.Text = $"{report.File} · {report.Ranges.Length:N0} von {report.RangeCount:N0} {I18n.Get("Areas displayed", "eba463d98d0c")}" +
                    $" · {report.IssueCount:N0} {I18n.Get("Invalid lines", "e47dac2abbcd")}";
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
            {
                if (!IsDisposed) summary.Text = I18n.Display(error.Message);
            }
            finally { if (!IsDisposed) open.Enabled = true; }
        };
        var tools = MainWindow.Toolbar();
        tools.Controls.AddRange([open, summary]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);
        layout.Controls.Add(tools, 0, 0);
        layout.Controls.Add(rows, 0, 1);
    }
}
