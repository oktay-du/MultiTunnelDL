using MultiTunnelDL.Core;

internal sealed class ClipboardPrompt : Form
{
    protected override bool ShowWithoutActivation => true;

    public ClipboardPrompt(CapturedLink[] links, Action<string[]> add, bool youtubeEnabled = false)
    {
        Text = I18n.Get("MultiTunnelDL · Clipboard", "d8fcbdeb686c");
        Font = new("Segoe UI", 9);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new(390, links.Length > 1 ? 183 : 124);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new(area.Right - Width - 16, area.Bottom - Height - 16);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(9), RowCount = 3, ColumnCount = 1 };
        layout.RowStyles.Add(new(SizeType.Absolute, 24));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 31));
        layout.Controls.Add(new Label { Dock = DockStyle.Fill, Text = $"{links.Length} {I18n.Get("Finding suitable links", "bda6fcbfe9bb")}" });
        var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true };
        foreach (var link in links)
        {
            var preview = link.Kind == "Magnet" ? link.Url[..Math.Min(link.Url.Length, 110)] :
                new Uri(link.Url).GetLeftPart(UriPartial.Path);
            list.Items.Add($"{link.Kind} · {preview}", youtubeEnabled || link.Kind != "YouTube");
        }
        layout.Controls.Add(list);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new(0), FlowDirection = FlowDirection.RightToLeft };
        var confirm = new Button { Text = I18n.Get("Select connections …", "1e14648e1043"), AutoSize = true,
            Enabled = youtubeEnabled || links.Any(link => link.Kind != "YouTube") };
        var ignore = new Button { Text = I18n.Get("Close", "b808f6e97075"), AutoSize = true };
        if (!youtubeEnabled && links.Any(link => link.Kind == "YouTube"))
        {
            var info = new Label { Text = I18n.Get("YouTube has been recognized", "36febdb90227"), AutoSize = true, Margin = new(0, 7, 0, 0) };
            actions.Controls.Add(info);
        }
        list.ItemCheck += (_, change) =>
        {
            if (!youtubeEnabled && links[change.Index].Kind == "YouTube") change.NewValue = CheckState.Unchecked;
            confirm.Enabled = list.CheckedIndices.Cast<int>().Any(index => index != change.Index) || change.NewValue == CheckState.Checked;
        };
        confirm.Click += (_, _) =>
        {
            var selected = list.CheckedIndices.Cast<int>().Select(index => links[index].Url).ToArray();
            if (selected.Length == 0) return;
            Close();
            add(selected);
        };
        ignore.Click += (_, _) => Close();
        actions.Controls.AddRange([ignore, confirm]);
        layout.Controls.Add(actions);
        Controls.Add(layout);
    }
}
