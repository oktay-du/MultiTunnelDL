using MultiTunnelDL.Core;

internal sealed class AccountWindow : Form
{
    internal event Action? AccountsChanged;

    public AccountWindow(Engine engine, bool inline = false)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Download accounts", "f86cc208722b"), new Size(930, 645));
        var grid = ServicesWindow.Grid(this, inline ? 15 : 14);
        grid.RowStyles[0] = new RowStyle(SizeType.Absolute, 105);
        var accounts = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            ForeColor = Color.White, BackColor = Color.FromArgb(24, 34, 46), ShowItemToolTips = true
        };
        accounts.Columns.Add(I18n.Get("Account", "df8525011f61"), 200);
        accounts.Columns.Add(I18n.Get("Category", "52f2a87a419c"), 115);
        accounts.Columns.Add(I18n.Get("Tariff", "09d23a2f0211"), 97);
        accounts.Columns.Add("Hoster", 100);
        accounts.Columns.Add(I18n.Get("Test", "ffdca298a34e"), 298);
        grid.Controls.Add(accounts, 0, 0);
        grid.SetColumnSpan(accounts, 2);
        var name = MainWindow.Editor("");
        var kind = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DataSource = Engine.SupportedAccounts.ToArray() };
        var route = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(ProfileView.Name) };
        var username = MainWindow.Editor("");
        var secret = MainWindow.Editor("");
        secret.UseSystemPasswordChar = true;
        var domains = MainWindow.Editor("");
        domains.PlaceholderText = I18n.Get("Optional for multihosters · Separate hostnames by comma", "e68e493c3918");
        var plan = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DataSource = new[] { "auto", "premium", "free" } };
        var parallel = new NumericUpDown { Minimum = 1, Maximum = 32, Value = 3, Width = 90 };
        var auto = new CheckBox { Text = I18n.Get("Use for appropriate links automatically", "f22a6fbda345"), Checked = true, AutoSize = true };
        var client = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(ServiceView.Name) };
        ReloadSelections();
        route.DropDown += (_, _) => ReloadSelections();
        client.DropDown += (_, _) => ReloadSelections();
        ServicesWindow.Row(grid, I18n.Get("Account name", "29f555468f42"), name, 1);
        ServicesWindow.Row(grid, I18n.Get("Providers", "9080a78b3e99"), kind, 2);
        ServicesWindow.Row(grid, I18n.Get("Fixed VPN/Proxy route", "680d2efbbd79"), route, 3);
        ServicesWindow.Row(grid, I18n.Get("Username", "fc309e30dbbe"), username, 4);
        ServicesWindow.Row(grid, I18n.Get("Token / Password / Cookie", "14851c07669d"), secret, 5);
        ServicesWindow.Row(grid, "Hoster", domains, 6);
        ServicesWindow.Row(grid, I18n.Get("Tariff", "09d23a2f0211"), plan, 7);
        ServicesWindow.Row(grid, I18n.Get("Simultaneous downloads", "03756befced9"), parallel, 8);
        ServicesWindow.Row(grid, "Usenet-Client", client, 9);
        ServicesWindow.Row(grid, I18n.Get("Automatic selection", "8a17f90eb2e6"), auto, 10);
        var actions = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var check = MainWindow.Button(I18n.Get("Checking the account and hoster", "67a5c7ca4b3e"));
        var rules = MainWindow.Button(I18n.Get("Hoster Rules", "c5a0de5a2ec5"));
        var reset = MainWindow.Button(I18n.Get("Reset the test status", "1d3b18010eac"));
        var download = MainWindow.Button(I18n.Get("Adding Link", "f74bc085557e"));
        var delete = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Accent);
        status.AccessibleName = I18n.Get("Note for download accounts", "0592c30fcdcc");
        actions.Controls.AddRange([save, close, check, download, delete, rules, reset]);
        close.Visible = rules.Visible = !inline;
        grid.Controls.Add(actions, 0, 11);
        grid.SetColumnSpan(actions, 2);
        ServicesWindow.Row(grid, "Premium-Hoster", RouteControls.DirectCheckBox(engine, "premium"), 12);
        ServicesWindow.Row(grid, "Multihoster", RouteControls.DirectCheckBox(engine, "multihoster"), 13);
        if (inline) ServicesWindow.Row(grid, "Status", status, 14);
        close.Click += (_, _) => Close();

        void Render()
        {
            accounts.Items.Clear();
            foreach (var account in engine.Accounts())
            {
                var description = account.EffectivePlan ?? account.Plan;
                string checkedState = account.ProviderCooldown is { RetryAt: { } retry } limit
                    ? $"{limit.Message} · up to {retry.ToLocalTime():g}"
                    : account.LastFailure?.Message ?? (account.Verified && account.CheckedAt is DateTimeOffset checkedAt
                    ? $"Tested · {checkedAt.ToLocalTime():g}" : I18n.Get("Unchecked or older than 24 hours", "55ab546a015e"));
                if (account.PremiumUntil is DateTimeOffset expiration)
                    checkedState += expiration <= DateTimeOffset.UtcNow ? (" " + I18n.Get("· Premium expired", "1635eb7c8199")) : $" {I18n.Get("· up to", "53ce79cba12a")} {expiration.ToLocalTime():d}";
                accounts.Items.Add(new ListViewItem([account.Name, account.Category, description, account.Domains.Length.ToString(), checkedState])
                    { Tag = account, ToolTipText = checkedState + Environment.NewLine + string.Join(", ", account.Domains) });
            }
        }
        void EnabledFields()
        {
            bool usenet = kind.SelectedItem is "usenet";
            route.Enabled = secret.Enabled = domains.Enabled = plan.Enabled = parallel.Enabled = auto.Enabled = !usenet;
            client.Enabled = usenet;
            username.Enabled = kind.SelectedItem is "http-basic" or "keep2share" or "fileboom" or "tezfiles";
            secret.PlaceholderText = kind.SelectedItem is "debrid-link"
                ? I18n.Get("Private API key at debrid-link.com/webapp/apikey", "6dd3aeed02f1") : "";
        }
        accounts.SelectedIndexChanged += (_, _) =>
        {
            if (accounts.SelectedItems.Count != 1 || accounts.SelectedItems[0].Tag is not AccountView account) return;
            name.Text = account.Name;
            kind.SelectedItem = account.Provider;
            plan.SelectedItem = account.Plan;
            parallel.Value = Math.Clamp(account.Parallel, parallel.Minimum, parallel.Maximum);
            auto.Checked = account.Auto;
            domains.Text = string.Join(", ", account.ConfiguredDomains);
            secret.Clear();
            username.Clear();
            route.SelectedIndex = Array.FindIndex(route.Items.Cast<ProfileView>().ToArray(), profile => profile.Id == account.RouteId);
            client.SelectedIndex = Array.FindIndex(client.Items.Cast<ServiceView>().ToArray(), service => service.Name == account.Client);
        };
        kind.SelectedIndexChanged += (_, _) => EnabledFields();
        save.Click += (_, _) =>
        {
            try
            {
                engine.SaveAccount(name.Text, kind.SelectedItem?.ToString() ?? "", (route.SelectedItem as ProfileView)?.Id ?? "",
                    secret.Text.Trim(), username.Text.Trim(), domains.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries),
                    plan.SelectedItem?.ToString() ?? "auto", (int)parallel.Value, auto.Checked,
                    (client.SelectedItem as ServiceView)?.Name ?? "");
                secret.Clear();
                Render();
                status.Text = I18n.Get("Account stored.", "321126e3ee04");
                AccountsChanged?.Invoke();
            }
            catch (Exception error) { ShowFailure(error); }
        };
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            try
            {
                var result = await engine.ProbeAccount(name.Text.Trim(), CancellationToken.None);
                if (!IsDisposed)
                {
                    Render();
                    string summary = $"Tariff {result.EffectivePlan ?? result.Plan} · {result.Domains.Length} Hoster";
                    if (inline) status.Text = summary;
                    else MessageBox.Show(this, summary, I18n.Get("Account verification", "71ffa3414d76"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception error) { if (!IsDisposed) { Render(); ShowFailure(error); } }
            finally { if (!IsDisposed) check.Enabled = true; }
        };
        rules.Click += async (_, _) =>
        {
            using var window = new HosterRulesWindow(engine);
            await SettingsNavigator.Edit(this,window);
        };
        reset.Click += (_, _) =>
        {
            try { engine.ResetAccountCheck(name.Text.Trim()); Render(); status.Text = I18n.Get("Reset test status.", "021c78512d80"); }
            catch (Exception error) { ShowFailure(error); }
        };
        delete.Click += (_, _) =>
        {
            try
            {
                engine.DeleteAccount(name.Text.Trim());
                Render();
                status.Text = I18n.Get("Account removed.", "616b611034ca");
                AccountsChanged?.Invoke();
            }
            catch (Exception error) { ShowFailure(error); }
        };
        download.Click += (_, _) =>
        {
            var account = engine.Accounts().FirstOrDefault(item => item.Name.Equals(name.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (account is null) { ShowFailure(new FormatException(I18n.Get("First, select a saved account.", "04a7a73910ba"))); return; }
            var profile = engine.Snapshot().Profiles.FirstOrDefault(item => item.Id == account.RouteId);
            if (profile is null || !profile.Enabled) { ShowFailure(new FormatException(I18n.Get("First, activate the account’s fixed VPN route.", "85854eb461da"))); return; }
            using var ask = ServicesWindow.Dialog(I18n.Get("Download link via account", "fe1716e541ef"), new Size(670, 175));
            var layout = ServicesWindow.Grid(ask, 3);
            var link = MainWindow.Editor(Clipboard.ContainsText() ? Clipboard.GetText() : "");
            ServicesWindow.Row(layout, "Hoster-Link", link, 0);
            ServicesWindow.Row(layout, I18n.Get("Fixed VPN route", "26f714c3fb18"), MainWindow.MakeLabel(profile.Name, ask.ForeColor), 1);
            var queue = MainWindow.Button(I18n.Get("Adding with this route", "1822cea95ca0"), true);
            queue.DialogResult = DialogResult.OK;
            ServicesWindow.Actions(ask, layout, queue, 2);
            if (ask.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                engine.AddWithAccount(name.Text.Trim(), link.Text.Trim());
                MessageBox.Show(this, I18n.Get("Added link to the queue.", "b49eec9dbb2d"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error) { ShowFailure(error); }
        };
        Render();
        EnabledFields();

        void ReloadSelections()
        {
            var routeId = (route.SelectedItem as ProfileView)?.Id;
            var clientName = (client.SelectedItem as ServiceView)?.Name;
            bool existingAccount = accounts.SelectedItems.Count > 0;
            var routes = engine.Snapshot().Profiles.Where(profile => profile.Type != "tor").ToArray();
            var clients = engine.ListServices().Where(service => service.Kind is "sabnzbd" or "nzbget").ToArray();
            if (!route.Items.Cast<ProfileView>().SequenceEqual(routes))
            {
                route.Items.Clear();
                route.Items.AddRange(routes);
                route.SelectedIndex = routeId is null && !existingAccount && routes.Length > 0 ? 0 :
                    Array.FindIndex(routes, item => item.Id == routeId);
            }
            if (!client.Items.Cast<ServiceView>().SequenceEqual(clients))
            {
                client.Items.Clear();
                client.Items.AddRange(clients);
                client.SelectedIndex = clientName is null && !existingAccount && clients.Length > 0 ? 0 :
                    Array.FindIndex(clients, item => item.Name == clientName);
            }
        }

        void ShowFailure(Exception error)
        {
            if (inline) status.Text = I18n.Display(error.Message);
            else MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
