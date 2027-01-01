using MultiTunnelDL.Core;

internal sealed class BuiltinPluginsPanel : UserControl
{
    private readonly Engine engine;
    private readonly ComboBox plugins = Picker(I18n.Get("Enlargement", "818678a7b599"), "Title");
    private readonly ComboBox routes = Picker(I18n.Get("Protected download route", "a12a3efddcd8"), "Name");
    private readonly TextBox address = MainWindow.Editor("");
    private readonly Button inspect = MainWindow.Button(I18n.Get("Showing files", "2bd6da12cee4"), true);
    private readonly Button enqueue = MainWindow.Button(I18n.Get("Paused add", "ed8a823c7c72"), true);
    private readonly Button all = MainWindow.Button(I18n.Get("Select all of them", "31f0ae31d4d5"));
    private readonly Button refresh = MainWindow.Button(I18n.Get("Update routes", "a438cfecb423"));
    private readonly Label help = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private readonly ListView files = new()
    {
        Dock = DockStyle.Fill, CheckBoxes = true, View = View.Details, FullRowSelect = true,
        AccessibleName = I18n.Get("Files of the integrated extension", "c6f25626ba04"), ShowItemToolTips = true,
        BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
    };
    private BuiltinPluginPreview? preview;
    private CancellationTokenSource? pending;
    private bool filling;

    internal BuiltinPluginsPanel(Engine engine)
    {
        this.engine = engine;
        Height = 416;
        BackColor = DesktopAppearance.Current.Canvas;
        ForeColor = DesktopAppearance.Current.Text;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 7 };
        grid.ColumnStyles.Add(new(SizeType.Absolute, 120));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new(SizeType.AutoSize));
        for (int i = 0; i < 7; i++)
            grid.RowStyles.Add(i == 4 ? new(SizeType.Percent, 100) : new(SizeType.AutoSize));
        Controls.Add(grid);
        void Row(int n, string title, Control field)
        {
            var label = MainWindow.MakeLabel(title, ForeColor);
            label.Anchor = AnchorStyles.Left;
            grid.Controls.Add(label, 0, n);
            grid.Controls.Add(field, 1, n);
        }
        void Full(int n, Control control)
        {
            grid.Controls.Add(control, 0, n);
            grid.SetColumnSpan(control, 3);
        }
        Row(0, I18n.Get("Enlargement", "818678a7b599"), plugins);
        grid.SetColumnSpan(plugins, 2);
        Full(1, help);
        Row(2, "Downloadroute", routes);
        grid.Controls.Add(refresh, 2, 2);
        address.AccessibleName = I18n.Get("Public HTTPS address", "4bf0cb44edd3");
        Row(3, I18n.Get("Address", "79e5cf20de0b"), address);
        grid.Controls.Add(inspect, 2, 3);
        files.Columns.Add(I18n.Get("File", "e9028a569297"), 375);
        files.Columns.Add(I18n.Get("Source", "0378894a522e"), 210);
        files.Columns.Add(I18n.Get("Size", "aedc3f80989a"), 110, HorizontalAlignment.Right);
        Full(4, files);
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([all, enqueue]);
        Full(5, actions);
        Full(6, status);
        grid.SizeChanged += (_, _) =>
        {
            help.MaximumSize = status.MaximumSize = new Size(Math.Max(360, grid.Width - 18), 0);
            files.Columns[0].Width = Math.Max(225, grid.Width - 354);
        };
        plugins.Items.Add(new BuiltinPlugin("auto", I18n.Get("Automatically detecting", "741799294d34"), "https://…",
            I18n.Get("Web folders, GitHub releases and directories, Hugging Face, MediaFire and Pixeldrain", "cf0e573c4c1d")));
        plugins.Items.AddRange(Engine.BuiltinPlugins());
        plugins.SelectedIndexChanged += (_, _) =>
        {
            if (plugins.SelectedItem is not BuiltinPlugin item) return;
            help.Text = item.Id == "auto" ? item.Description : $"v{item.Version} · {item.Description}";
            address.PlaceholderText = item.Example;
            ResetFiles();
        };
        routes.SelectedIndexChanged += (_, _) => ResetFiles();
        address.TextChanged += (_, _) => ResetFiles();
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (inspect.Enabled) inspect.PerformClick();
        };
        refresh.Click += (_, _) => ReloadRoutes();
        inspect.Click += async (_, _) => await Run(false);
        enqueue.Click += async (_, _) => await Run(true);
        files.ItemChecked += (_, _) => { if (!filling) UpdateActions(); };
        all.Click += (_, _) =>
        {
            bool select = files.CheckedItems.Count != files.Items.Count;
            filling = true;
            try { foreach (ListViewItem row in files.Items) row.Checked = select; }
            finally { filling = false; UpdateActions(); }
        };
        Disposed += (_, _) => pending?.Cancel();
        plugins.SelectedIndex = 0;
        ReloadRoutes();
    }

    private static ComboBox Picker(string accessibleName, string member) => new()
    {
        AccessibleName = accessibleName, DisplayMember = member, Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList
    };

    private void ReloadRoutes()
    {
        string? previous = (routes.SelectedItem as RouteServiceChoice)?.Id;
        routes.Items.Clear();
        var list = engine.BuiltinRoutes();
        routes.Items.AddRange(list);
        if (list.Length != 0) routes.SelectedItem = list.FirstOrDefault(p => p.Id == previous) ?? list[0];
        ResetFiles();
    }

    private void ResetFiles()
    {
        preview = null;
        files.Items.Clear();
        status.Text = routes.SelectedIndex < 0 ? I18n.Get("No protected download route available. Check and update routes under Tunnel.", "f329ce2b7c01")
            : I18n.Get("Enter the address and check the desired files before adding them.", "ab74de30a267");
        UpdateActions();
    }

    private void UpdateActions()
    {
        bool free = pending == null;
        plugins.Enabled = address.Enabled = routes.Enabled = refresh.Enabled = files.Enabled = free;
        inspect.Enabled = free && routes.SelectedIndex >= 0 && !string.IsNullOrWhiteSpace(address.Text);
        int count = files.CheckedItems.Count;
        all.Enabled = free && files.Items.Count > 0;
        all.Text = count > 0 && count == files.Items.Count ? I18n.Get("Remove selection", "f4d1e48c718f") : I18n.Get("Select all of them", "31f0ae31d4d5");
        enqueue.Text = count > 0 ? $"{I18n.Get("Add paused (", "f79ec15df4e9")}{count})" : I18n.Get("Paused add", "ed8a823c7c72");
        enqueue.Enabled = free && preview != null && count > 0;
    }

    private async Task Run(bool queue)
    {
        if (pending != null || routes.SelectedItem is not RouteServiceChoice route ||
            plugins.SelectedItem is not BuiltinPlugin plugin) return;
        using var stop = new CancellationTokenSource();
        pending = stop;
        try
        {
            UpdateActions();
            if (queue && preview != null)
            {
                var ids = files.CheckedItems.Cast<ListViewItem>().Select(x => (string)x.Tag!).ToArray();
                status.Text = I18n.Get("Take over the selection …", "61b97d4dedd6");
                var result = await engine.QueueBuiltin(new(preview.PreviewId, ids), stop.Token);
                if (IsDisposed) return;
                ResetFiles();
                status.Text = $"{result.Added.Length} {I18n.Get("paused added ·", "fecf3870eb17")} {result.Duplicates} {I18n.Get("already existing ·", "d454307473a8")} {route.Name}";
                return;
            }
            ResetFiles();
            status.Text = $"{I18n.Get("Load file list about", "16c4513fdd1f")} {route.Name} …";
            var resultList = await engine.PreviewBuiltin(new(plugin.Id, address.Text, route.Id), stop.Token);
            if (IsDisposed) return;
            preview = resultList;
            files.BeginUpdate();
            filling = true;
            try
            {
                foreach (var file in preview.Files)
                    files.Items.Add(new ListViewItem(new[] { file.Name, file.Host ?? "", file.Size is long n ? $"{n:N0} B" : "—" })
                    { Checked = preview.Files.Length == 1 && preview.Plugin.Id != "wrapped-link", Tag = file.Id, ToolTipText = file.Name });
            }
            finally { filling = false; files.EndUpdate(); }
            status.Text = (preview.Plugin.Id == "wrapped-link" ? (I18n.Get("Check the destination host and file names, then tick them.", "fbab0cc1b6dc") + " ") : "") +
                $"{preview.Plugin.Title} · {preview.Files.Length} Files" +
                (preview.Limited ? " · Teilliste" : "") + $" {I18n.Get("· Preview valid until", "4950bc7f06f1")} {preview.ExpiresAt.ToLocalTime():T}";
        }
        catch (Exception e)
        {
            if (!IsDisposed) status.Text = e switch
            {
                OperationCanceledException => I18n.Get("The call was cancelled or took too long.", "2b50ad53ed4e"),
                HttpRequestException => I18n.Get("Failed to check address and protected route.", "efb7632e67e7"),
                FormatException or IOException => e.Message,
                _ => I18n.Get("The file selection could not be processed.", "d5c7600d59ee")
            };
        }
        finally { pending = null; if (!IsDisposed) UpdateActions(); }
    }
}
