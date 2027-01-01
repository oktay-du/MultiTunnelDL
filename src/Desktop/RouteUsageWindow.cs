using MultiTunnelDL.Core;

internal sealed class RouteUsageWindow : Form
{
    private sealed record Mode(string Id, string Label);

    internal static ComboBox LoggingPicker(bool includeDefault, string selected)
    {
        var modes = new List<Mode> { new("counts", I18n.Get("Only meters", "4ce6a1c6344f")), new("links", I18n.Get("Counter and full links", "48eebf78ba69")), new("off", I18n.Get("Off (Delete history)", "889350c7bead")) };
        if (includeDefault) modes.Insert(0, new("default", I18n.Get("General recruitment", "f5d8df2dd1fb")));
        var picker = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, DisplayMember = nameof(Mode.Label),
            BindingContext = new(), ValueMember = nameof(Mode.Id), DataSource = modes
        };
        picker.SelectedValue = selected;
        return picker;
    }

    public RouteUsageWindow(Engine engine, string id)
    {
        var initial = engine.RouteLog(id);
        ServicesWindow.Style(this, $"{I18n.Get("IP use ·", "83a03f3998f5")} {initial.Name}", new Size(770, 535));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 5, ColumnCount = 1, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Absolute, 45));
        layout.RowStyles.Add(new(SizeType.Absolute, 25));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 55));
        layout.RowStyles.Add(new(SizeType.Absolute, 37));
        var toolbar = new TableLayoutPanel { ColumnCount = 3, Dock = DockStyle.Fill };
        toolbar.ColumnStyles.Add(new(SizeType.Absolute, 130));
        toolbar.ColumnStyles.Add(new(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new(SizeType.Absolute, 120));
        var picker = LoggingPicker(true, initial.Setting);
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"));
        toolbar.Controls.Add(new Label { Text = I18n.Get("VPN protocol", "b250938790fb"), Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
        toolbar.Controls.Add(picker, 1, 0);
        toolbar.Controls.Add(save, 2, 0);
        var hint = new Label { Dock = DockStyle.Fill };
        var tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = false };
        var link = MainWindow.Editor("", true);
        link.ReadOnly = true;
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(hint, 0, 1);
        layout.Controls.Add(tree, 0, 2);
        layout.Controls.Add(link, 0, 3);
        layout.Controls.Add(close, 0, 4);
        Controls.Add(layout);
        CancelButton = close;
        string? previous = null;
        tree.AfterSelect += (_, args) => link.Text = args.Node?.Tag as string ?? "";
        save.Click += (_, _) =>
        {
            try
            {
                engine.SetRouteLogging(id, (string)picker.SelectedValue!);
                RefreshLog();
            }
            catch (Exception error) when (error is IOException or FormatException)
            { MessageBox.Show(this, I18n.Display(error.Message), Text); }
        };
        RefreshLog();
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => RefreshLog();
        timer.Start();
        FormClosed += (_, _) => timer.Dispose();

        void RefreshLog()
        {
            var view = engine.RouteLog(id);
            var serialized = System.Text.Json.JsonSerializer.Serialize(view);
            if (serialized == previous) return;
            var expanded = tree.Nodes.Cast<TreeNode>().SelectMany(node => node.Nodes.Cast<TreeNode>().Prepend(node))
                .Where(node => node.IsExpanded).Select(node =>
                    node.Parent is null ? node.Name : node.Parent.Name + "|" + node.Name).ToHashSet();
            previous = serialized;
            hint.Text = view.EffectiveMode == "off" ? I18n.Get("Protocol from · Current orders are displayed live", "ab5c0d7694f4") :
                I18n.Get("Ongoing downloads and successfully completed downloads of the last 24 hours", "3cf89848fdbf");
            link.Visible = view.EffectiveMode == "links";
            link.Clear();
            tree.BeginUpdate();
            tree.Nodes.Clear();
            foreach (var exit in view.Exits)
            {
                var name = exit.Exit ?? I18n.Get("Source IP unknown", "9aa9dab1c32d");
                var address = tree.Nodes.Add(name, $"{name} · {exit.Active.Length} aktiv");
                foreach (var host in exit.Hosts)
                {
                    var node = address.Nodes.Add(host.Host,
                        $"{host.Host} · {host.Active} {I18n.Get("active ·", "510534f13396")} {host.Completed24Hours?.ToString() ?? "—"} in 24 h");
                    foreach (var active in exit.Active.Where(item => item.Host == host.Host))
                        node.Nodes.Add($"{I18n.Get("Loading ·", "f5004842084c")} {active.Name} · {active.ProfileName}").Tag = active.Link;
                    foreach (var complete in exit.Links.Where(item => item.Host == host.Host))
                        node.Nodes.Add($"{I18n.Get("Finished ·", "91acf5a5ab2a")} {complete.CompletedAt.ToLocalTime():dd.MM. HH:mm:ss}").Tag = complete.Link;
                    if (expanded.Contains(name + "|" + host.Host)) node.Expand();
                }
                if (exit.Hosts.Length == 0) address.Nodes.Add((I18n.Get("0 active ·", "0302bce5b5fc") + " ") + (view.EffectiveMode == "off" ? I18n.Get("Protocol from", "36e1fafa013f") : "0 in 24 h"));
                if (tree.Nodes.Count == 1 || expanded.Contains(name)) address.Expand();
            }
            tree.EndUpdate();
        }
    }
}
