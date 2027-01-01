using MultiTunnelDL.Core;

internal sealed class LocalSourceReviewWindow : Form
{
    private readonly CheckedListBox list;
    internal string[] Selection => list.CheckedItems.Cast<string>().ToArray();

    internal static string[]? Choose(IWin32Window owner, LocalSourceReview review, bool tracker)
    {
        using var dialog = new LocalSourceReviewWindow(review, tracker);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Selection : null;
    }

    internal LocalSourceReviewWindow(LocalSourceReview review, bool tracker)
    {
        var dialog = this;
        MinimumSize = new Size(620, 360);
        ServicesWindow.Style(dialog, I18n.Get("Check local sources", "ec74c5aeec96"), new Size(870, 550));
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 4 };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        dialog.Controls.Add(panel);
        var help = MainWindow.MakeLabel(review.Summary + Environment.NewLine +
            (tracker ? I18n.Get("Manual selection. New trackers remain unchecked. Existing entries take precedence.", "df830bcf36a6") :
            I18n.Get("The selection replaces the list in the form. Save it first.", "f8d19b2a0e23")) +
            Environment.NewLine + "No attempted connection. SHA-256 " + review.Sha256, DesktopAppearance.Current.Text);
        help.AutoSize = true;
        help.Dock = DockStyle.Fill;
        panel.Controls.Add(help, 0, 0);
        var tools = MainWindow.Toolbar();
        tools.WrapContents = true;
        var all = MainWindow.Button(I18n.Get("Marking all", "333fd2a88f60"));
        var none = MainWindow.Button(I18n.Get("Remove marking", "93239931474f"));
        var count = MainWindow.MakeLabel(I18n.Get("0 marked", "7cfbf9424100"), DesktopAppearance.Current.Text);
        list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true,
            AccessibleName = I18n.Get("Sources of takeover", "368a71700552"), IntegralHeight = false, BackColor = DesktopAppearance.Current.Surface,
            ForeColor = DesktopAppearance.Current.Text };
        var apply = MainWindow.Button(tracker ? I18n.Get("Selection to be recorded", "0364aba163a3") : I18n.Get("Selection in the form", "e918d3bb72aa"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = cancel;
        apply.DialogResult = DialogResult.OK;
        apply.Enabled = false;
        int selected = 0;
        list.ItemCheck += (_, e) =>
        {
            selected += (e.NewValue == CheckState.Checked ? 1 : 0) - (e.CurrentValue == CheckState.Checked ? 1 : 0);
            count.Text = $"{selected} markiert";
            apply.Enabled = selected != 0;
        };
        void Check(bool value)
        {
            list.BeginUpdate();
            try { for (int i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, value); }
            finally { list.EndUpdate(); }
        }
        all.Click += (_, _) => Check(true);
        none.Click += (_, _) => Check(false);
        list.Items.AddRange(review.Addresses);
        tools.Controls.AddRange([all, none, count]);
        panel.Controls.Add(tools, 0, 1);
        panel.Controls.Add(list, 0, 2);
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([apply, cancel]);
        panel.Controls.Add(actions, 0, 3);
    }
}
