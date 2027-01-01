using MultiTunnelDL.Core;

internal sealed class ProfileImportWindow : Form
{
    internal ProfileImportGrouping? Result { get; private set; }
    internal string? NpvPassword { get; private set; }

    internal ProfileImportWindow(string[] paths, bool publicFiles = false)
    {
        ServicesWindow.Style(this, I18n.Get("Importing tunnel profiles", "78ec5999f0be"), new Size(680, 465));
        bool hasNpv = paths.Any(path => Path.GetExtension(path).ToLowerInvariant() is ".npvt" or ".npvs" or ".npv4" or ".npvo");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Absolute, 42));
        layout.RowStyles.Add(new(SizeType.Absolute, 43));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, hasNpv ? 42 : 0));
        layout.RowStyles.Add(new(SizeType.Absolute, 44));
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 226 };
        mode.Items.AddRange([I18n.Get("Automatically by file", "74275aa73579"), I18n.Get("Joint group", "22bb8fd61fec"), I18n.Get("Import individually", "43d8a466f9a7")]);
        mode.SelectedIndex = 0;
        var name = MainWindow.Editor("");
        name.PlaceholderText = I18n.Get("Name of the group", "29718442e1a0");
        name.Width = 260;
        name.MaxLength = 100;
        name.Enabled = false;
        mode.SelectedIndexChanged += (_, _) => name.Enabled = mode.SelectedIndex == 1;
        var top = MainWindow.Toolbar();
        top.Controls.AddRange([mode, name]);
        layout.Controls.Add(top, 0, 0);
        var files = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, BackColor = Color.FromArgb(22, 27, 37),
            ForeColor = Color.Gainsboro, AccessibleName = I18n.Get("Free files", "f673ea850f0c") };
        foreach (var path in paths) files.Items.Add(Path.GetFileName(path), publicFiles);
        var free = MainWindow.Button(I18n.Get("All free", "f253c145c6c8"));
        var premium = MainWindow.Button(I18n.Get("All Premium", "e5269d6f0d62"));
        free.Click += (_, _) => Toggle(true);
        premium.Click += (_, _) => Toggle(false);
        var tools = MainWindow.Toolbar();
        tools.Controls.AddRange([free, premium, MainWindow.MakeLabel(I18n.Get("Hook = Free · Without Hook = Premium", "5f4dfea7008a"), Color.Silver)]);
        layout.Controls.Add(tools, 0, 1);
        layout.Controls.Add(files, 0, 2);
        var password = MainWindow.Editor("");
        password.UseSystemPasswordChar = true;
        password.PlaceholderText = I18n.Get("NPV password of the sender (optional)", "fd05e71a8416");
        password.MaxLength = 256;
        password.Dock = DockStyle.Fill;
        if (hasNpv) layout.Controls.Add(password, 0, 3);
        var save = MainWindow.Button(I18n.Get("Import", "b0b045d64b41"), true);
        ServicesWindow.Actions(this, layout, save, 4);
        save.Click += (_, _) =>
        {
            if (mode.SelectedIndex == 1 && string.IsNullOrWhiteSpace(name.Text))
            { name.Focus(); return; }
            Result = new(mode.SelectedIndex == 1 ? name.Text.Trim() : null, mode.SelectedIndex == 2,
                Enumerable.Range(0, paths.Length).ToDictionary(index => paths[index], files.GetItemChecked, StringComparer.Ordinal));
            NpvPassword = hasNpv && password.TextLength > 0 ? password.Text : null;
            password.Clear();
            DialogResult = DialogResult.OK;
        };
        Controls.Add(layout);

        void Toggle(bool state)
        {
            for (int index = 0; index < files.Items.Count; index++) files.SetItemChecked(index, state);
        }
    }
}
