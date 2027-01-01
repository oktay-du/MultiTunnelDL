using MultiTunnelDL.Core;

internal sealed class SearchWorkspace : UserControl
{
    private readonly Engine engine;
    private readonly TabControl tabs = new()
    {
        Dock = DockStyle.Fill, ShowToolTips = true, AccessibleName = "Suchreiter", DrawMode = TabDrawMode.OwnerDrawFixed,
        Padding = new Point(15, 6), Margin = new(0)
    };

    public SearchWorkspace(Engine engine)
    {
        this.engine = engine;
        BackColor = DesktopAppearance.Current.Canvas;
        ForeColor = DesktopAppearance.Current.Text;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new(8, 4, 8, 4) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var tools = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("New search tab", "1e19c059f16a"));
        add.Click += (_, _) => AddTab(focus: true);
        var close = MainWindow.Button(I18n.Get("Close tab", "c9afd0fb5328"));
        close.Click += (_, _) => CloseTab();
        var homeMedia=MainWindow.Button(I18n.Get("Local media …", "161382a28c00"));
        homeMedia.Click+=(_,_)=>{using var search=new DlnaSearchWindow(engine);search.ShowDialog(FindForm());};
        tools.Controls.AddRange([add, close, homeMedia]);
        layout.Controls.Add(tools, 0, 0);
        layout.Controls.Add(tabs, 0, 1);
        Controls.Add(layout);
        tabs.DrawItem += (_, e) =>
        {
            var appearance = DesktopAppearance.Current;
            bool selected = e.Index == tabs.SelectedIndex;
            using var background = new SolidBrush(selected ? appearance.Selected : appearance.Surface);
            e.Graphics.FillRectangle(background, e.Bounds);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
                selected ? appearance.Accent : appearance.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        };
        AddTab(focus: false);
    }

    private void AddTab(bool focus, (MediaLookupInput Input, MediaLookupPreview Preview)? followUp = null, TorrentPluginSelection? plugin = null)
    {
        var tab = new TabPage(I18n.Get("New search", "08e6df11d92c")) { BackColor = BackColor, Margin = new(0), Padding = new(0) };
        var page = new SearchPage(engine);
        page.SearchStarted += SetTabTitle;
        page.MediaLookupPrepared += (input, preview, selectedPlugin) => AddTab(focus: true, (input, preview), selectedPlugin);
        if (followUp is { } reviewed)
        {
            page.SetUpMediaLookup(reviewed.Input, reviewed.Preview, plugin);
            SetTabTitle(Engine.MediaLookupTitleQuery(reviewed.Preview));
        }
        tab.Controls.Add(page);
        tabs.TabPages.Add(tab);
        tabs.SelectedTab = tab;
        if (focus) page.FocusQuery();

        void SetTabTitle(string term)
        {
            tab.Text = term.Length <= 28 ? term : term[..27] + "…";
            tab.ToolTipText = term;
        }
    }

    private void CloseTab()
    {
        if (tabs.SelectedTab is not { } current) return;
        int index = tabs.SelectedIndex;
        tabs.TabPages.Remove(current);
        current.Dispose();
        if (tabs.TabCount == 0) AddTab(focus: true);
        else tabs.SelectedIndex = Math.Min(index, tabs.TabCount - 1);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        switch (KeyboardCommands.Resolve("search",keyData))
        {
            case "add-tab":
                AddTab(focus: true);
                return true;
            case "close-tab":
                CloseTab();
                return true;
            case "next-tab" or "previous-tab" when tabs.TabCount>0:
                int step=(keyData&Keys.Shift)!=0?-1:1;
                tabs.SelectedIndex=(tabs.SelectedIndex+step+tabs.TabCount)%tabs.TabCount;
                tabs.Select();
                return true;
            case "filter":
                tabs.SelectedTab?.Controls.OfType<SearchPage>().FirstOrDefault()?.FocusQuery();
                return true;
            default:
                return base.ProcessCmdKey(ref message, keyData);
        }
    }
}
