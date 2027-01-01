using MultiTunnelDL.Core;

internal sealed class FtpLoginsWindow : Form
{
    private sealed record Choice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    public FtpLoginsWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("FTPS accounts", "73c64839983e"), new Size(730, 472));
        var rows = ServicesWindow.Grid(this, 8);
        rows.RowStyles[0].Height = 83;
        rows.RowStyles[6].Height = 44;
        var logins = new ListBox { Dock = DockStyle.Fill };
        var server = MainWindow.Editor("");
        server.PlaceholderText = "ftpes://example.org/file.zip or ftpsi://example.org/file.zip";
        var user = MainWindow.Editor("");
        var password = MainWindow.Editor("");
        password.UseSystemPasswordChar = true;
        password.PlaceholderText = I18n.Get("Leave empty for existing access to maintain it", "06d3b56c40b5");
        var pin = MainWindow.Editor("");
        pin.PlaceholderText = I18n.Get("Optional. SHA-256 of the server certificate", "07fc24074ecf");
        var route = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        route.Items.AddRange(engine.Snapshot().Profiles.Where(profile => profile.Type is not ("tor" or "socks4" or "socks4a"))
            .Select(item => new Choice(item.Id, item.Name + " · " + item.Id)).ToArray());
        var status = MainWindow.MakeLabel(I18n.Get("Access is valid for the exact host, port, TLS mode and the selected connection.", "b85f8bc67efd"), Color.Silver);
        ServicesWindow.Row(rows, I18n.Get("Stored accesses", "c0954b1d9404"), logins, 0);
        ServicesWindow.Row(rows, I18n.Get("FTPS file address", "0fbe30013d0d"), server, 1);
        ServicesWindow.Row(rows, I18n.Get("Connection", "036781f17340"), route, 2);
        ServicesWindow.Row(rows, I18n.Get("Users", "80033f8258eb"), user, 3);
        ServicesWindow.Row(rows, I18n.Get("Password", "a36c101570cc"), password, 4);
        ServicesWindow.Row(rows, "TLS-Zertifikatpin", pin, 5);
        rows.Controls.Add(status, 0, 6);
        rows.SetColumnSpan(status, 2);

        var actions = MainWindow.Toolbar();
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var remove = MainWindow.Button(I18n.Get("Selected Removal", "e0d31cc9e699"));
        var clear = MainWindow.Button(I18n.Get("New", "d9b1e13f3b97"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        actions.Controls.AddRange([save, remove, clear, close]);
        rows.Controls.Add(actions, 0, 7);
        rows.SetColumnSpan(actions, 2);
        FtpLoginView[] saved = [];
        logins.SelectedIndexChanged += (_, _) =>
        {
            remove.Enabled = logins.SelectedIndex >= 0;
            if (logins.SelectedIndex is < 0) return;
            var entry = saved[logins.SelectedIndex];
            var host = entry.Host.Contains(':') ? "[" + entry.Host.Trim('[', ']') + "]" : entry.Host;
            server.Text = $"{(entry.Mode == "implicit" ? "ftpsi" : "ftpes")}://{host}:{entry.Port}/datei";
            user.Text = entry.User;
            password.Clear();
            pin.Text = entry.CertificatePin ?? "";
            route.SelectedItem = route.Items.Cast<Choice>().FirstOrDefault(item => item.Id == entry.Route);
        };
        clear.Click += (_, _) => { logins.ClearSelected(); server.Clear(); user.Clear(); password.Clear(); pin.Clear(); route.SelectedIndex = -1; };
        save.Click += (_, _) =>
        {
            try
            {
                if (route.SelectedItem is not Choice selected) throw new FormatException(I18n.Get("Select a connection.", "65c2eed29a5e"));
                var entry = engine.SaveFtpLogin(server.Text.Trim(), selected.Id, user.Text, password.Text, pin.Text);
                password.Clear();
                Reload(entry);
                status.Text = I18n.Get("FTPS access is stored.", "fb2e23e1157f");
            }
            catch (Exception error) { status.Text = I18n.Display(error.Message); }
        };
        remove.Click += (_, _) =>
        {
            if (logins.SelectedIndex < 0) return;
            var entry = saved[logins.SelectedIndex];
            if (MessageBox.Show(this, $"{I18n.Get("Access to:", "5b6fc0d51dde")} {entry.Host}:{entry.Port} {I18n.Get("Remove?", "abca84ec5316")}", "FTPS access",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { engine.RemoveFtpLogin(entry); Reload(null); clear.PerformClick(); status.Text = I18n.Get("FTPS access is removed.", "8545cc2181b6"); }
            catch (Exception error) { status.Text = I18n.Display(error.Message); }
        };
        Reload(null);

        void Reload(FtpLoginView? current)
        {
            saved = engine.FtpLogins();
            logins.Items.Clear();
            logins.Items.AddRange(saved.Select(entry => $"{entry.Host}:{entry.Port} · {entry.Mode} · {entry.User} · {entry.Route}").ToArray());
            logins.SelectedIndex = Array.IndexOf(saved, current);
            remove.Enabled = logins.SelectedIndex >= 0;
        }
    }
}
