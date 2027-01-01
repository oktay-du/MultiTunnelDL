using MultiTunnelDL.Core;

internal static class NzbClientSetup
{
    private sealed record Client(string Kind, string Label, string Endpoint);
    private static readonly Client[] Clients =
    [
        new("nzbget", "NZBGet", "http://127.0.0.1:6789/"),
        new("sabnzbd", "SABnzbd", "http://127.0.0.1:8080/")
    ];

    internal static bool Connect(IWin32Window owner, Engine engine)
    {
        var installed = Engine.LocalNzbClients();
        var saved = engine.ListServices();
        using var dialog = ServicesWindow.Dialog(I18n.Get("Connecting external NZB client", "616947cea216"), new Size(650, 235));
        var grid = ServicesWindow.Grid(dialog, 6);
        var client = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(Client.Label), DataSource = Clients
        };
        var name = MainWindow.Editor("");
        var address = MainWindow.Editor("");
        var user = MainWindow.Editor("");
        var secret = MainWindow.Editor("");
        secret.UseSystemPasswordChar = true;
        var secretLabel = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
        secretLabel.Anchor = AnchorStyles.Left;
        ServicesWindow.Row(grid, "Client", client, 0);
        ServicesWindow.Row(grid, "Name", name, 1);
        ServicesWindow.Row(grid, I18n.Get("API address", "3b6d5718741b"), address, 2);
        ServicesWindow.Row(grid, I18n.Get("NCBGet user", "f50be49407fd"), user, 3);
        grid.Controls.Add(secretLabel, 0, 4);
        grid.Controls.Add(secret, 1, 4);

        void SetPreset()
        {
            if (client.SelectedItem is not Client selected) return;
            var prior = saved.FirstOrDefault(service => service.Kind == selected.Kind &&
                service.Name.Equals(selected.Label, StringComparison.OrdinalIgnoreCase));
            name.Text = prior?.Name ?? selected.Label;
            address.Text = prior?.Url ?? selected.Endpoint;
            user.Text = selected.Kind == "nzbget" && prior is null ? "nzbget" : "";
            user.Enabled = selected.Kind == "nzbget";
            secretLabel.Text = selected.Kind == "nzbget" ? I18n.Get("NCBGet password", "11715d372020") : I18n.Get("SABnzbd API key", "6f6d41539d93");
            secret.Text = "";
            secret.PlaceholderText = prior?.HasCredential == true ? I18n.Get("Leave empty to keep the stored value", "1195f453048b") : "";
        }

        client.SelectedIndexChanged += (_, _) => SetPreset();
        client.SelectedIndex = !installed.NzbGetInstalled && installed.SabnzbdInstalled ? 1 : 0;
        SetPreset();
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(dialog, grid, save, 5);
        save.Click += (_, _) =>
        {
            if (client.SelectedItem is not Client selected) return;
            try
            {
                var prior = engine.ListServices().FirstOrDefault(service =>
                    service.Name.Equals(name.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                if (prior is not null && prior.Kind != selected.Kind)
                    throw new FormatException(I18n.Get("This name already belongs to another service.", "c57dff2078ea"));
                if (prior?.HasCredential == true && secret.TextLength == 0 &&
                    Engine.WebUrl(address.Text).AbsoluteUri != prior.Url)
                    throw new FormatException(I18n.Get("Enter the access data for the new address.", "9a17ab811c73"));
                if (selected.Kind == "sabnzbd" && secret.TextLength == 0 && prior?.HasCredential != true)
                    throw new FormatException(I18n.Get("Enter the API key from SABnzbd.", "7e34606588ac"));
                engine.SaveService(name.Text, selected.Kind, address.Text, secret.Text, user.Enabled ? user.Text : "");
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is IOException or FormatException or ArgumentException)
            {
                MessageBox.Show(dialog, error.Message, dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }
}
