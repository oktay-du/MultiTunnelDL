internal static class ScrollableSettings
{
    internal static Panel Flatten(TabControl tabs, string introduction, Control? first = null, string[]? sections = null)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1,
            Padding = new(12, 8, 15, 10) };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        scroll.Controls.Add(layout);
        if (introduction.Length > 0)
        {
            var intro = MainWindow.MakeLabel(introduction, DesktopAppearance.Current.Muted);
            intro.MaximumSize = new Size(650, 0);
            layout.Controls.Add(intro);
        }
        if (first is not null) layout.Controls.Add(first);
        var tabPages = tabs.TabPages.Cast<TabPage>();
        if (sections is not null)
            tabPages = sections.Select(name => tabs.TabPages.Cast<TabPage>().First(tab => tab.Text == name));
        foreach (var tab in tabPages)
        {
            foreach (Control section in tab.Controls.Cast<Control>().ToArray())
            {
                var title = MainWindow.MakeLabel(tab.Text, DesktopAppearance.Current.Accent);
                title.Font = new("Segoe UI Semibold", 14);
                title.Margin = new(3, 18, 3, 7);
                layout.Controls.Add(title);
                section.Dock = DockStyle.Top;
                section.Margin = new(0, 0, 0, 10);
                section.BackColor = DesktopAppearance.Current.Surface;
                if (section is FlowLayoutPanel flow)
                {
                    flow.AutoScroll = false;
                    flow.AutoSize = true;
                    flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                    flow.WrapContents = false;
                }
                layout.Controls.Add(section);
            }
        }
        return scroll;
    }
}
