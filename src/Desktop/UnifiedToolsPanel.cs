using MultiTunnelDL.Core;

internal sealed class UnifiedToolsPanel : UserControl
{
    private readonly ListView groups = new() { View = View.Details, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle,
        AccessibleName = I18n.Get("Functions by task", "13350e1db0f5"), BackColor = DesktopAppearance.Current.Surface,
        ForeColor = DesktopAppearance.Current.Text };
    private readonly Label tools = Line(I18n.Get("Assistance programmes", "2ce450e4f821"));
    private readonly Label current = Line(I18n.Get("Available", "3aa55273aef4"));
    private readonly Button[] helpers = [MainWindow.Button("yt-dlp"), MainWindow.Button("FFmpeg"), MainWindow.Button("Deno")];
    private readonly Button browser = MainWindow.Button(I18n.Get("Browser transfer", "bf0f70574b1f"));
    private readonly FlowLayoutPanel actions = MainWindow.Toolbar();
    private readonly TextBox filter = new() { PlaceholderText = I18n.Get("Search for task or protocol", "3cc491c7d1ac"), Dock = DockStyle.Fill,
        AccessibleName = "Funktionssuche", Margin = new(0, 6, 8, 8) };
    private readonly Engine engine;
    private readonly Action<string> run;
    private readonly FeatureGroup[] features = Engine.FeatureGroups();

    internal UnifiedToolsPanel(Engine engine, Action<string> run)
    {
        this.engine = engine;
        this.run = run;
        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Dock = DockStyle.Fill, Padding = new(12) };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) layout.RowStyles.Add(new(i == 2 ? SizeType.Percent : SizeType.AutoSize, i == 2 ? 100 : 0));
        var top = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Fill, AutoSize = true };
        top.ColumnStyles.Add(new(SizeType.Percent, 100));
        top.ColumnStyles.Add(new(SizeType.AutoSize));
        top.ColumnStyles.Add(new(SizeType.AutoSize));
        var bar = MainWindow.Toolbar();
        bar.WrapContents = true;
        bar.Controls.Add(tools);
        for (int i = 0; i < helpers.Length; ++i)
        {
            int index = i;
            helpers[i].Click += (_, _) =>
            {
                if(MainWindow.OpenSection(this,I18n.Get("Video tools", "48e7d1d39c10"))){
                    if(FindForm() is MainWindow main && main.Controls.Find("videoPath"+index,true).FirstOrDefault() is Control field)field.Focus();
                    return;
                }
                using var setup = new VideoSetupWindow(engine, index);
                if (setup.ShowDialog(FindForm()) == DialogResult.OK) RefreshTools();
            };
            bar.Controls.Add(helpers[i]);
        }
        browser.Click += (_, _) => run("Browser");
        bar.Controls.Add(PlayerGpuSetup.Entry());
        bar.Controls.Add(browser);
        var presets = MainWindow.Button(I18n.Get("Source lists …", "38322684723d"));
        presets.Click += async (_,_) => await LocalSourceLibraryWindow.ShowSources(this,engine);
        top.Controls.Add(presets,1,0);
        var reload = MainWindow.Button(I18n.Get("Update status", "c761bfb1ec27"));
        reload.Click += (_, _) => RefreshTools();
        top.Controls.Add(filter, 0, 0); top.Controls.Add(reload, 2, 0);
        groups.Columns.Add(I18n.Get("Area", "14d5fc54b22c"), 268);
        groups.Columns.Add(I18n.Get("Tasks", "1351ad2fb58a"), 530);
        groups.ShowItemToolTips = true;
        groups.SizeChanged += (_, _) =>
        {
            int width = Math.Max(150, groups.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 5);
            int first = Math.Min(width, Math.Min(310 * DeviceDpi / 96, Math.Max(180, width / 3)));
            groups.Columns[0].Width = first;
            groups.Columns[1].Width = Math.Max(0, width - first);
        };
        groups.ItemActivate += (_, _) => { if (actions.Controls.Count > 0 && actions.Controls[0] is Button b) b.PerformClick(); };
        groups.SelectedIndexChanged += (_, _) => ShowActions();
        filter.TextChanged += (_, _) => Filter();
        filter.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && groups.Items.Count > 0) { groups.Focus(); e.SuppressKeyPress = true; } };
        layout.SizeChanged += (_, _) => current.MaximumSize =
            new(Math.Max(layout.ClientSize.Width - 42, 315), 0);
        actions.WrapContents = true;
        layout.Controls.Add(top, 0, 0); layout.Controls.Add(bar, 0, 1);
        layout.Controls.Add(groups, 0, 2); layout.Controls.Add(current, 0, 3);
        layout.Controls.Add(actions, 0, 4);
        Controls.Add(layout);
        WorkspaceStyle.Apply(this);
        groups.BackColor=DesktopAppearance.Current.Surface;
        groups.OwnerDraw=true;
        groups.DrawItem+=(_,e)=>e.DrawDefault=false;
        groups.DrawSubItem+=(_,e)=>{
            if(e.Item==null || e.SubItem==null)return;
            e.DrawDefault=false;
            var t=DesktopAppearance.Current;
            var bg=e.Item.Selected?t.Selected:t.Surface;
            using var brush=new SolidBrush(bg);
            e.Graphics.FillRectangle(brush,e.Bounds);
            TextRenderer.DrawText(e.Graphics,e.SubItem.Text,groups.Font,Rectangle.Inflate(e.Bounds,-4,0),
                e.Item.Selected?t.Accent:t.Text,TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
            if(e.Item.Focused && groups.Focused)ControlPaint.DrawFocusRectangle(e.Graphics,e.Bounds,t.Text,bg);
        };
        groups.SmallImageList=new ImageList{ImageSize=new Size(1,Math.Max(24,groups.Font.Height+6))};
        groups.Disposed+=(_,_)=>groups.SmallImageList?.Dispose();
        VisibleChanged += (_, _) => { if (Visible) RefreshTools(); };
        Filter();
        RefreshTools();
    }

    private static Label Line(string name) => new() { AutoSize = true, AccessibleName = name,
        ForeColor = DesktopAppearance.Current.Text, Margin = new(0, 7, 0, 8), UseMnemonic = false };

    private void RefreshTools()
    {
        var setup = engine.Integrations();
        var paths = VideoSetupWindow.Find(engine);
        tools.Text = I18n.Get("Video tools", "8fad262109d6");
        for (int i = 0; i < helpers.Length; i++)
        {
            var path = paths[i];
            var action = path.Active ? I18n.Get("Changes", "ea5e3417aabc") : path.Value.Length > 0 ? I18n.Get("Apply", "936378b371b9") : I18n.Get("Select", "0bf1eddb22bf");
            helpers[i].Text = $"{path.Name} · {action} …";
            helpers[i].AccessibleDescription = path.Purpose + (path.Active ? (" " + I18n.Get("Established.", "8f4bf26c9c98")) :
                path.Value.Length > 0 ? (" " + I18n.Get("Check file found. Check before saving.", "31d4235853ac")) : (" " + I18n.Get("Select local file.", "db5c53f37c41")));
        }
        browser.Text = setup.BrowserIntake ? I18n.Get("Change the browser transfer …", "75fabade4725") : I18n.Get("Set up browser …", "59c8151c8eeb");
        browser.AccessibleDescription = setup.LastBrowserContact is { } at ?
            $"{I18n.Get("Last handover on", "be9a030da49e")} {at.ToLocalTime():g}" : I18n.Get("Open browser extension and handover rules.", "64fc19de9c54");
    }

    private static string TaskLabel(string name) => name switch
    {
        "Video and browser" => I18n.Get("Download videos and take links from the browser", "0dbe5ff21fb3"),
        "Packages, archives and hosts" => I18n.Get("Collect links, manage accounts and unpack archives", "3a7820af80b8"),
        "Multiple sources and Metalink" => I18n.Get("Combine sources and checksums", "49d516e27f0d"),
        "Queues and connections" => I18n.Get("Setting priorities, speed and schedules", "52ae3d3408a6"),
        "Streaming and audio" => I18n.Get("View channel lists and record streams", "6cc9d51c38f5"),
        "Cloud shares" => I18n.Get("Open sharing links and select files", "dd799a256ad2"),
        "Torrents, magnets and seeding" => I18n.Get("Open, Create and Share Torrents", "8f9dc50dbb62"),
        "BiglyBT, Vuze and I2P" => I18n.Get("Import profiles and set up I2P", "8d7bd76128e7"),
        "eMule and Gnutella" => I18n.Get("Find files and manage shares", "fa459d7c5c35"),
        "Rooms and file networks" => I18n.Get("Join rooms and search in filenets", "3c56a51d7d79"),
        "Usenet and repair" => I18n.Get("Import NZB, set up indexers and replacement servers", "d1eca4183776"),
        "Tunnels and secure browsing" => I18n.Get("Select Tunnel and Open Proxy Browsers", "9df08d63aedc"),
        _ => name
    };

    private void Filter()
    {
        groups.BeginUpdate();
        groups.Items.Clear();
        foreach (var group in features)
        {
            string task = TaskLabel(group.Name);
            string all = $"{I18n.Display(group.Name)} {group.Name} {task} {group.Available}" +
                (group.Name == "Streaming and audio" ? " M3U M3U8 Radio IPTV" : "") +
                (group.Name == "Video and browser" ? " yt-dlp Deno FFmpeg GPU Streamline DLSS MFG Neural Rendering Zauberstab" : "");
            if (!filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
                    Normalize(all).Contains(Normalize(word), StringComparison.OrdinalIgnoreCase))) continue;
            groups.Items.Add(new ListViewItem(new[] { I18n.Display(group.Name), task }) { Tag = group, ToolTipText = task });
        }
        if (groups.Items.Count > 0) groups.Items[0].Selected = true;
        groups.EndUpdate();
        ShowActions();
        static string Normalize(string text) => text.Replace("Metallink", "Metalink", StringComparison.OrdinalIgnoreCase).Replace('-', ' ').Replace('µ', 'u').Replace('μ', 'u');
    }

    private void ShowActions()
    {
        actions.SuspendLayout();
        while (actions.Controls.Count > 0) actions.Controls[0].Dispose();
        current.Text = I18n.Get("Not a suitable area. Search for a task like video, search or torrent.", "1954868e9869");
        if (groups.SelectedItems.Count > 0 && groups.SelectedItems[0].Tag is FeatureGroup group)
        {
            current.Text = I18n.Language=="de" ? group.Available : TaskLabel(group.Name);
            if (group.Name == "Streaming and audio")
            {
                var preview = MainWindow.Button(I18n.Get("Opening the list of stations …", "30cb7da8783b"), true);
                preview.Click += (_, _) => { using var window = new PlaylistPreviewWindow(); window.ShowDialog(FindForm()); };
                actions.Controls.Add(preview);
            }
            foreach (var action in group.Actions)
            {
                var button = MainWindow.Button(action switch
                {
                    "new" => I18n.Get("New task", "947c8a65c89b"), "page" => I18n.Get("Check website", "9158a957859a"), "queue" => I18n.Get("To the queue", "5b2e14e846d5"),
                    "library" => I18n.Get("Library and networks", "63921fc38ab3"), "search" => I18n.Get("Search for", "85087075e396"), "tunnels" => I18n.Get("Tunnel profiles", "2d51bede1739"),
                    "browser" => "Proxy-Browser", "import" => I18n.Get("Import file", "0e781cf89143"), "archive" => I18n.Get("Unpacking", "0a22b0906b9a"),
                    "cloud" => "LimeWire", "bigly" => I18n.Get("Import profiles", "89a1ff01562c"), "create" => I18n.Get("Creating Torrent", "5a058b994f9f"),
                    "opennap" => "OpenNap", "winmx" => "WinMX", "ares" => "Ares", "fasttrack" => "FastTrack",
                    "chat" => "Chat", "Downloads" => "Downloads", "Plugins" => I18n.Display("Extensions"), _ => I18n.Display(action)
                }, actions.Controls.Count == 0);
                button.Tag = action;
                button.Click += (_, _) => run(action);
                actions.Controls.Add(button);
            }
        }
        actions.ResumeLayout();
    }
}
