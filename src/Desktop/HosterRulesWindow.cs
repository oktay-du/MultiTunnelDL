using MultiTunnelDL.Core;
using System.Text.Json;

internal sealed class HosterRulesWindow : Form
{
    private readonly Engine engine;
    private readonly ListView rules = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, ShowItemToolTips = true };
    private readonly TextBox domain = MainWindow.Editor("");
    private readonly ListBox ordered = new() { Dock = DockStyle.Fill };
    private readonly ComboBox accounts = Picker();
    private readonly ComboBox guestRoute = Picker();
    private readonly CheckBox allowGuest = new() { Text = I18n.Get("Allowing without an account through a tunnel", "6fe4b00c2421"), AutoSize = true };
    private readonly CheckBox requireVerified = new() { Text = I18n.Get("Only accounts verified in the last 24 hours", "a0d0e13a7655"), AutoSize = true };
    private readonly NumericUpDown limit = new() { Width = 115, Minimum = 0, Maximum = 32 };
    private readonly Label status = MainWindow.MakeLabel("", Color.FromArgb(165, 213, 191));

    public HosterRulesWindow(Engine engine, bool inline = false)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Host Rules", "366768e04163"), new Size(830, 590));
        var grid = ServicesWindow.Grid(this, 10);
        grid.RowStyles[0] = new RowStyle(SizeType.Absolute, 146);
        grid.RowStyles[3] = new RowStyle(SizeType.Absolute, 95);
        grid.RowStyles[8] = new RowStyle(SizeType.Absolute, 40);
        rules.BackColor = Color.FromArgb(24, 34, 46);
        rules.ForeColor = Color.White;
        foreach (var (title, width) in new[] { ("Hoster-Domain", 169), ("Kontoreihenfolge", 252), (I18n.Get("Without account", "53da42405357"), 134),
            (I18n.Get("Limit per route", "df7fda557164"), 112), (I18n.Get("Verified", "db2c6cfa22de"), 94) }) rules.Columns.Add(title, width);
        grid.Controls.Add(rules, 0, 0);
        grid.SetColumnSpan(rules, 2);
        domain.PlaceholderText = "example.org";
        ServicesWindow.Row(grid, I18n.Get("Domain and subdomains", "274b3dce7a84"), domain, 1);
        var selection = MainWindow.Toolbar();
        accounts.Width = 255;
        ReloadAccounts();
        selection.Controls.Add(accounts);
        selection.Controls.Add(Action(I18n.Get("Record in order", "d4becae24164"), () =>
        {
            if (accounts.SelectedItem is not string account || ordered.Items.Cast<string>().Contains(account, StringComparer.OrdinalIgnoreCase)) return;
            ordered.SelectedIndex = ordered.Items.Add(account);
        }));
        ServicesWindow.Row(grid, I18n.Get("Adding an account", "73e3030f2a4e"), selection, 2);
        var priority = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        priority.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        priority.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        priority.Controls.Add(ordered, 0, 0);
        priority.SetRowSpan(ordered, 3);
        priority.Controls.Add(Action(I18n.Get("Up", "ed16527abbf5"), () => MovePriority(-1)), 1, 0);
        priority.Controls.Add(Action(I18n.Get("Downwards", "54245735eed0"), () => MovePriority(1)), 1, 1);
        priority.Controls.Add(Action(I18n.Get("Remove from rule", "7fde7e675142"), () =>
        {
            var index = ordered.SelectedIndex;
            if (index < 0) return;
            ordered.Items.RemoveAt(index);
            if (ordered.Items.Count > 0) ordered.SelectedIndex = Math.Min(index, ordered.Items.Count - 1);
        }), 1, 2);
        ServicesWindow.Row(grid, I18n.Get("Order from above", "ed842f35afdb"), priority, 3);
        ServicesWindow.Row(grid, I18n.Get("Checking the account", "e996a75cb9c3"), requireVerified, 4);
        ServicesWindow.Row(grid, "Ersatzweg", allowGuest, 5);
        guestRoute.DisplayMember = nameof(ProfileView.Name);
        guestRoute.Items.Add(I18n.Get("Automatically under approved tunnels", "6efe4416f1b2"));
        guestRoute.Items.AddRange(engine.Snapshot().Profiles.Where(profile => profile.Type != "tor").Cast<object>().ToArray());
        guestRoute.SelectedIndex = 0;
        guestRoute.Enabled = false;
        allowGuest.CheckedChanged += (_, _) => guestRoute.Enabled = allowGuest.Checked;
        ServicesWindow.Row(grid, I18n.Get("Route without account", "828b598f3c91"), guestRoute, 6);
        var caps = MainWindow.Toolbar();
        caps.Controls.Add(limit);
        var helper = MainWindow.MakeLabel(I18n.Get("0 uses the parent or general standard.", "d62d3ff775bc"), ForeColor);
        helper.Margin = new Padding(6, 5, 0, 0);
        caps.Controls.Add(helper);
        ServicesWindow.Row(grid, I18n.Get("Parallel to each output", "8eaa28488704"), caps, 7);
        var files = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new(0) };
        files.ColumnStyles.Add(new(SizeType.Percent, 100));
        files.ColumnStyles.Add(new(SizeType.AutoSize));
        files.ColumnStyles.Add(new(SizeType.AutoSize));
        status.AutoEllipsis = true;
        status.Dock = DockStyle.Fill;
        files.Controls.Add(status, 0, 0);
        files.Controls.Add(Action(I18n.Get("Hoster catalogue …", "a8c9db4d3b37"), async () =>
        {
            using var catalog = new HosterCatalogWindow(engine);
            if (await SettingsNavigator.Edit(this,catalog) != DialogResult.OK || catalog.SelectedDomain is not { } name) return;
            if (engine.HosterRules().Any(rule => rule.Domain == name)) Render(name);
            else { ClearFields(); domain.Text = name; }
        }), 1, 0);
        var ruleFiles = MainWindow.Button(I18n.Get("Rule file ▾", "6c2e162de875"));
        var fileMenu = new ContextMenuStrip();
        fileMenu.Items.Add(I18n.Get("Bringing together the rules …", "8d7de7b6d5db"), null, async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "JSON file|*.json" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            ruleFiles.Enabled = false;
            try
            {
                await using var input = File.OpenRead(picker.FileName);
                var imported = await engine.ImportHosterRules(input);
                if (IsDisposed) return;
                Render(null);
                ClearFields();
                status.Text = $"{imported.Added} {I18n.Get("adopted ·", "85bbc8e8650f")} {imported.Skipped} {I18n.Get("local rules and", "da37dac51418")} {imported.PreservedLimits} {I18n.Get("Keeping limits", "26b6e61e4fed")}";
            }
            catch (Exception error) when (error is IOException or ArgumentException or FormatException or JsonException or UnauthorizedAccessException)
            { if (!IsDisposed) MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { if (!IsDisposed) ruleFiles.Enabled = true; }
        });
        fileMenu.Items.Add(I18n.Get("Export rules …", "5846dd41788b"), null, (_, _) =>
        {
            using var picker = new SaveFileDialog { Filter = "JSON file|*.json", FileName = "hoster-regeln.json" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(picker.FileName, JsonSerializer.Serialize(engine.ExportHosterRules(),
                    new JsonSerializerOptions(Storage.Json) { WriteIndented = true }));
                status.Text = I18n.Get("Hoster rules exported.", "5b9d570e07e3");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        });
        ruleFiles.Click += (_, _) => fileMenu.Show(ruleFiles, new Point(0, ruleFiles.Height));
        files.Controls.Add(ruleFiles, 2, 0);
        grid.Controls.Add(files, 0, 8);
        grid.SetColumnSpan(files, 2);
        Disposed += (_, _) => fileMenu.Dispose();
        var buttons = MainWindow.Toolbar(FlowDirection.RightToLeft);
        buttons.Controls.Add(Action(I18n.Get("Store the rule", "65a1f361c4a6"), () =>
        {
            var saved = engine.SaveHosterRule(domain.Text, ordered.Items.Cast<string>(), allowGuest.Checked, requireVerified.Checked,
                allowGuest.Checked ? (guestRoute.SelectedItem as ProfileView)?.Id : null, limit.Value == 0 ? null : (int)limit.Value);
            Render(saved.Domain);
            status.Text = I18n.Get("Already allocated accounts remain firmly bound to their order.", "ec38ce748735");
        }, primary: true));
        if (!inline) buttons.Controls.Add(Action(I18n.Get("Close", "b808f6e97075"), Close));
        buttons.Controls.Add(Action(I18n.Get("New rules", "48163d560312"), ClearFields));
        buttons.Controls.Add(Action(I18n.Get("Remove the rule", "8ec2a930d8a7"), () =>
        {
            if (rules.SelectedItems.Count == 0 || rules.SelectedItems[0].Tag is not HosterRuleView selected) return;
            if (MessageBox.Show(this, $"{I18n.Get("Account Rule for", "680caa7e6561")} {selected.Domain} {I18n.Get("Remove?", "abca84ec5316")}", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            engine.RemoveHosterRule(selected.Domain);
            Render(null);
            ClearFields();
            status.Text = I18n.Get("Remove the separate hoster limit in network settings.", "93cb1b318f6e");
        }));
        grid.Controls.Add(buttons, 0, 9);
        grid.SetColumnSpan(buttons, 2);
        rules.SelectedIndexChanged += (_, _) =>
        {
            if (rules.SelectedItems.Count == 0 || rules.SelectedItems[0].Tag is not HosterRuleView item) return;
            domain.Text = item.Domain;
            ordered.Items.Clear();
            ordered.Items.AddRange(item.Accounts);
            allowGuest.Checked = item.AllowGuest;
            requireVerified.Checked = item.RequireVerified;
            var route = guestRoute.Items.OfType<ProfileView>().FirstOrDefault(profile => profile.Id == item.GuestRoute);
            guestRoute.SelectedIndex = route is null ? 0 : guestRoute.Items.IndexOf(route);
            limit.Value = item.ParallelPerRoute ?? 0;
            status.Text = item.GuestRoute is not null && route is null ? I18n.Get("The route that you have saved without an account is missing.", "522ed42b9603") : "";
        };
        Render(null);
    }

    internal void ReloadAccounts()
    {
        var selected = accounts.SelectedItem as string;
        var names = engine.Accounts().Where(account => account.Category != "Usenet").Select(account => account.Name).ToArray();
        accounts.Items.Clear();
        accounts.Items.AddRange(names);
        accounts.SelectedIndex = names.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(names, selected));
    }

    private void MovePriority(int direction)
    {
        var index = ordered.SelectedIndex;
        var destination = index + direction;
        if (index < 0 || destination < 0 || destination >= ordered.Items.Count) return;
        var name = ordered.Items[index];
        ordered.Items.RemoveAt(index);
        ordered.Items.Insert(destination, name);
        ordered.SelectedIndex = destination;
    }

    private void ClearFields()
    {
        rules.SelectedItems.Clear();
        domain.Clear();
        ordered.Items.Clear();
        allowGuest.Checked = requireVerified.Checked = false;
        guestRoute.SelectedIndex = 0;
        limit.Value = 0;
        status.Text = "";
        domain.Focus();
    }

    private void Render(string? selection)
    {
        rules.BeginUpdate();
        try
        {
            rules.Items.Clear();
            foreach (var rule in engine.HosterRules())
            {
                var names = string.Join(" → ", rule.Accounts);
                var item = new ListViewItem([rule.Domain, names, rule.AllowGuest ? I18n.Get("Permitted", "0931b618f91f") : I18n.Get("Waiting", "233631694afc"),
                    rule.ParallelPerRoute?.ToString() ?? "Standard", rule.RequireVerified ? I18n.Get("Duty", "6a047feca62b") : "Optional"])
                    { Tag = rule, ToolTipText = names };
                rules.Items.Add(item);
                item.Selected = rule.Domain == selection;
            }
        }
        finally { rules.EndUpdate(); }
    }

    private Button Action(string label, Action action, bool primary = false)
    {
        var button = MainWindow.Button(label, primary);
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception error) when (error is IOException or ArgumentException or FormatException)
            { MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        return button;
    }

    private static ComboBox Picker() => new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
}
