using MultiTunnelDL.Core;
using Microsoft.Win32;

internal sealed class AppAssignmentWindow : Form
{
    public AppAssignmentWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("Assign Windows app", "235ac68f851d"), new Size(705, 316));
        var grid = ServicesWindow.Grid(this, 7);
        grid.RowStyles[5] = new RowStyle(SizeType.Absolute, 62);
        var file = MainWindow.Editor("");
        var browse = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        var installed = MainWindow.Button(I18n.Get("Installed apps …", "fb61e00da697"));
        var path = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new(0) };
        path.ColumnStyles.Add(new(SizeType.Percent, 100));
        path.ColumnStyles.Add(new(SizeType.AutoSize));
        path.ColumnStyles.Add(new(SizeType.AutoSize));
        path.Controls.Add(file, 0, 0);
        path.Controls.Add(browse, 1, 0);
        path.Controls.Add(installed, 2, 0);
        browse.Click += (_, _) =>
        {
            using var select = new OpenFileDialog { Filter = "Windows-Programme|*.exe", CheckFileExists = true };
            if (select.ShowDialog(this) == DialogResult.OK) file.Text = select.FileName;
        };
        installed.Click += (_, _) =>
        {
            if (ChooseInstalledApp(this) is { } exe) file.Text = exe;
        };
        var applicationVpn = engine.LauncherVpnStatus().ProfileId;
        var profiles = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DataSource = engine.Snapshot().Profiles.Where(profile => profile.Enabled &&
                profile.Id != applicationVpn && profile.Type is not ("socks4" or "socks4a"))
                .Select(profile => new RouteServiceChoice(profile.Id, profile.Name))
                .Append(new(Engine.SystemAppVpn, I18n.Get("Windows system VPN · without program proxy", "3de14ee63eb4"))).ToArray(),
            DisplayMember = nameof(RouteServiceChoice.Name) };
        var run = new CheckBox { Text = I18n.Get("Start now over the selected connection", "294852479385"), AutoSize = true };
        var startup = new CheckBox { Text = I18n.Get("Open app when Windows starts with MultiTunnelDL", "520559ca05a7"), AutoSize = true };
        var remoteDns = new CheckBox { Text = I18n.Get("Resolve name in tunnel (app must support ALL_PROXY with SOCKS5h)", "e3c5c201a20f"), AutoSize = true };
        profiles.SelectedIndexChanged += (_, _) => RefreshDnsOption();
        RefreshDnsOption();
        ServicesWindow.Row(grid, I18n.Get("Programme", "1968b3b25513"), path, 0);
        ServicesWindow.Row(grid, I18n.Get("Connection", "036781f17340"), profiles, 1);
        ServicesWindow.Row(grid, "Start", run, 2);
        ServicesWindow.Row(grid, "Autostart", startup, 3);
        ServicesWindow.Row(grid, "DNS", remoteDns, 4);
        var note = MainWindow.MakeLabel(I18n.Get("Windows system VPN uses the active Windows VPN adapter. Administrator startup can complement the EXE rules. Own tunnels require a program with proxy support.", "a34da88908d1"),
            Color.FromArgb(170, 191, 204));
        note.MaximumSize = new Size(645, 0);
        grid.Controls.Add(note, 0, 5);
        grid.SetColumnSpan(note, 2);
        var save = MainWindow.Button(I18n.Get("Assignment", "3acf9bb79822"), true);
        ServicesWindow.Actions(this, grid, save, 6);
        save.Click += (_, _) =>
        {
            try
            {
                if (profiles.SelectedItem is not RouteServiceChoice profile) throw new FormatException(I18n.Get("First select a connection.", "b33b89504e53"));
                var entry = engine.AssignApp(file.Text, profile.Id, autolaunch: startup.Checked, useRemoteSocksDns: remoteDns.Enabled && remoteDns.Checked);
                if (run.Checked) engine.LaunchApp(entry.Id);
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) { MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };

        void RefreshDnsOption() =>
            remoteDns.Enabled = profiles.SelectedItem is RouteServiceChoice choice && choice.Id != Engine.SystemAppVpn;
    }

    private static string? ChooseInstalledApp(Form parent)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Exes registered with Windows", "2d631c34ff04"), new Size(800, 452));
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
        table.RowStyles.Add(new(SizeType.AutoSize));
        table.RowStyles.Add(new(SizeType.Percent, 100));
        table.RowStyles.Add(new(SizeType.AutoSize));
        dialog.Controls.Add(table);
        var search = MainWindow.Editor("");
        search.PlaceholderText = I18n.Get("File name or installation path", "7db24d94a2cc");
        table.Controls.Add(search, 0, 0);
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, BackColor = Color.FromArgb(19, 31, 44), ForeColor = dialog.ForeColor };
        list.Columns.Add("EXE", 200);
        list.Columns.Add(I18n.Get("Path", "be2fbefc5c27"), 520);
        table.Controls.Add(list, 0, 1);
        var actions = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var ok = MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"), true);
        ok.DialogResult = DialogResult.OK;
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([ok, cancel]);
        table.Controls.Add(actions, 0, 2);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        var apps = RegisteredAppPaths();
        search.TextChanged += (_, _) => Fill();
        list.SelectedIndexChanged += (_, _) => ok.Enabled = list.SelectedItems.Count == 1;
        list.DoubleClick += (_, _) => { if (ok.Enabled) ok.PerformClick(); };
        Fill();
        return dialog.ShowDialog(parent) == DialogResult.OK && list.SelectedItems.Count == 1
            ? list.SelectedItems[0].Tag as string : null;

        void Fill()
        {
            list.BeginUpdate();
            try
            {
                var match = search.Text.Trim();
                list.Items.Clear();
                list.Items.AddRange(apps.Where(app => app.Contains(match, StringComparison.OrdinalIgnoreCase))
                    .Select(app => new ListViewItem([Path.GetFileName(app), app]) { Tag = app }).ToArray());
                ok.Enabled = false;
            }
            finally { list.EndUpdate(); }
        }
    }

    private static string[] RegisteredAppPaths()
    {
        HashSet<string> entries = new(StringComparer.OrdinalIgnoreCase);
        var localDrives = DriveInfo.GetDrives().Where(drive => drive.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(drive => drive.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var paths = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                if (paths is null) continue;
                foreach (var name in paths.GetSubKeyNames())
                {
                    if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    using var entry = paths.OpenSubKey(name);
                    if (entry?.GetValue(null) is not string executable) continue;
                    executable = executable.Trim().Trim('"');
                    if (Path.IsPathFullyQualified(executable) && localDrives.Contains(Path.GetPathRoot(executable) ?? "") &&
                        Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(executable))
                        entries.Add(executable);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return entries.OrderBy(item => Path.GetFileName(item), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
