using MultiTunnelDL.Core;

internal sealed class FtpDirectoryWindow : Form
{
    private const int MaxSelection = 500;
    internal FtpDirectoryFile[] SelectedFiles { get; private set; } = [];
    internal string? RouteId { get; private set; }

    internal FtpDirectoryWindow(Engine engine, string address)
    {
        var routes = engine.FtpDirectoryRoutes(address);
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · FTP folder", "14c5a4b29b22"), new Size(770, 480));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 4 };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        var title = MainWindow.MakeLabel(address, Color.Silver);
        title.AutoSize = true;
        title.MaximumSize = new Size(720, 72);
        grid.Controls.Add(title, 0, 0);
        var toolbar = MainWindow.Toolbar();
        var routePicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(RouteServiceChoice.Name),
            Width = 260, AccessibleName = "Download-Route" };
        routePicker.Items.AddRange(routes);
        if (routes.Length > 0) routePicker.SelectedIndex = 0;
        var listButton = MainWindow.Button(I18n.Get("Getting a file list", "b832bc5afd61"), true);
        listButton.Enabled = routes.Length > 0;
        toolbar.Controls.AddRange([routePicker, listButton]);
        grid.Controls.Add(toolbar, 0, 1);
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true,
            BackColor = Color.FromArgb(19, 31, 44), ForeColor = ForeColor };
        list.Columns.Add(I18n.Get("File", "e9028a569297"), 510);
        list.Columns.Add(I18n.Get("Size", "aedc3f80989a"), 140, HorizontalAlignment.Right);
        grid.Controls.Add(list, 0, 2);
        var actions = MainWindow.Toolbar();
        var all = MainWindow.Button(I18n.Get("Select all of them", "31f0ae31d4d5"));
        var accept = MainWindow.Button(I18n.Get("Then they will be left behind.", "e47a68f7833a"), true);
        var status = MainWindow.MakeLabel(routes.Length == 0 ? I18n.Get("There is currently no download route available for FTP.", "551aeb69d830") : "", Color.Silver);
        status.AutoSize = true;
        all.Enabled = accept.Enabled = false;
        actions.Controls.AddRange([all, accept, status]);
        grid.Controls.Add(actions, 0, 3);

        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        FormClosed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        list.ItemChecked += (_, _) => UpdateSelection();
        routePicker.SelectedIndexChanged += (_, _) =>
        {
            RouteId = null;
            list.Items.Clear();
            accept.Enabled = all.Enabled = false;
            status.Text = "";
        };
        all.Click += (_, _) =>
        {
            list.BeginUpdate();
            try
            {
                for (int index = 0; index < list.Items.Count; index++)
                    list.Items[index].Checked = index < MaxSelection;
            }
            finally { list.EndUpdate(); }
        };
        accept.Click += (_, _) =>
        {
            SelectedFiles = list.CheckedItems.Cast<ListViewItem>().Select(row => (FtpDirectoryFile)row.Tag!).ToArray();
            if (SelectedFiles.Length > 0) DialogResult = DialogResult.OK;
        };
        listButton.Click += async (_, _) =>
        {
            if (routePicker.SelectedItem is not RouteServiceChoice route) return;
            routePicker.Enabled = listButton.Enabled = all.Enabled = accept.Enabled = false;
            RouteId = null;
            list.Items.Clear();
            status.Text = I18n.Get("File list is retrieved …", "6852b30c9a01");
            try
            {
                var files = await engine.ListFtpDirectory(address, route.Id, token);
                if (IsDisposed) return;
                RouteId = route.Id;
                list.Items.AddRange(files.Select(file => new ListViewItem([file.Name,
                    file.Length is long length ? DownloadIntakeWindow.FormatSize(length) : "—"])
                    { Tag = file }).ToArray());
                all.Enabled = files.Length > 0;
                all.Text = files.Length > MaxSelection ? $"{I18n.Get("First", "b16899d45055")} {MaxSelection} {I18n.Get("Selection", "404f5e6aed7a")}" : I18n.Get("Select all of them", "31f0ae31d4d5");
                UpdateSelection();
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or FormatException or
                System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException)
            { if (!IsDisposed) status.Text = error is OperationCanceledException ? I18n.Get("Time limit for the file list is reached.", "463852bdd0de") : error.Message; }
            finally { if (!IsDisposed) routePicker.Enabled = listButton.Enabled = true; }
        };

        void UpdateSelection()
        {
            if (RouteId is null) return;
            int count = list.CheckedItems.Count;
            accept.Enabled = count is > 0 and <= MaxSelection;
            status.Text = count > MaxSelection ? $"{I18n.Get("Up to", "d41d167760c8")} {MaxSelection} {I18n.Get("Select files per stack.", "1e0cd34de2fb")}" :
                $"{count} von {list.Items.Count} {I18n.Get("Files selected.", "e901d9948b74")}";
        }
    }
}
