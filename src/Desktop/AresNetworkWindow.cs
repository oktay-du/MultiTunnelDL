using MultiTunnelDL.Core;

internal sealed class AresNetworkWindow : Form
{
    private readonly CancellationTokenSource closing = new();

    internal AresNetworkWindow(Engine engine)
    {
        ServicesWindow.Style(this, "Ares Galaxy", new Size(800, 295));
        var saved = engine.GetAresSettings();
        var layout = ServicesWindow.Grid(this, 6);
        layout.RowStyles[4].SizeType=SizeType.AutoSize;
        layout.RowStyles[5].SizeType=SizeType.AutoSize;
        layout.AutoScroll=true;
        var active = new CheckBox { Text = I18n.Get("Ares Activate", "a14db57b99bb"), AutoSize = true, Checked = saved.Enabled };
        var server = MainWindow.Editor(saved.Supernode);
        server.PlaceholderText = I18n.Get("Ares Supernode · IPv4:Port", "b2a757e8a795");
        server.AccessibleName = "Ares-Supernode";
        server.MaxLength = 32;
        var nick = MainWindow.Editor(saved.Nickname);
        nick.AccessibleName = "Ares-Nickname";
        nick.MaxLength = 20;
        var information = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        ServicesWindow.Row(layout, I18n.Get("Ares search", "73da7c961ca6"), active, 0);
        ServicesWindow.Row(layout, "Supernode", server, 1);
        ServicesWindow.Row(layout, "Nickname", nick, 2);
        layout.Controls.Add(information, 1, 3);
        var actions = MainWindow.Toolbar();
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"));
        var check = MainWindow.Button(I18n.Get("Testing Supernodes", "8ed89a581c76"));
        var links = MainWindow.Button("Linkvorschau …");
        var lists = MainWindow.Button("Supernodes …");
        lists.Click += async (_,_) =>
        {
            var picked=await LocalSourceLibraryWindow.ShowSources(this,engine,"Ares · Supernode");
            if (!IsDisposed && picked is { Length: 1 }) server.Text=picked[0];
        };
        var dht = MainWindow.Button(I18n.Get("DHT contacts …", "e5013f251e0e"));
        dht.Click += async (_,_) =>
        {
            using var dialog = new LegacyDiscoveryWindow(engine,Engine.AresDhtRole);
            await SettingsNavigator.Edit(this,dialog);
        };
        actions.WrapContents=true;
        actions.Controls.AddRange([save, check, links, lists, dht]);
        layout.Controls.Add(actions, 0, 4);
        layout.SetColumnSpan(actions, 2);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.Click += (_, _) => Close();
        var bottom = MainWindow.Toolbar(FlowDirection.RightToLeft);
        bottom.Controls.Add(close);
        layout.Controls.Add(bottom, 0, 5);
        layout.SetColumnSpan(bottom, 2);
        CancelButton = close;
        bool connecting = false;
        save.Click += (_, _) =>
        {
            try
            {
                saved = engine.SetAresSettings(active.Checked, server.Text, nick.Text);
                server.Text = saved.Supernode;
                nick.Text = saved.Nickname;
                information.Text = !saved.Enabled ? I18n.Get("Ares deactivated.", "00bc662d28e2") : saved.Supernode.Length > 0
                    ? I18n.Get("Ares is available as a search source.", "0a1d6784c7d0") : I18n.Get("Ares file links can be loaded through their TCP sources.", "aa1b7e1d66a4");
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
            { information.Text = I18n.Display(error.Message); }
            Render();
        };
        check.Click += async (_, _) =>
        {
            connecting = true;
            information.Text = I18n.Get("Connected by the protected Legacy Route …", "f48868e8b3b0");
            Render();
            try
            {
                var receipt = await engine.CheckAresSupernode(closing.Token);
                if (!IsDisposed) information.Text = $"{I18n.Get("Notification at the time of", "9618a018d5c5")} {receipt.Supernode} {I18n.Get("Confirmed.", "0744a04ac643")}";
            }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or
                OperationCanceledException or FormatException or UnauthorizedAccessException)
            { if (!IsDisposed) information.Text = error is OperationCanceledException ? I18n.Get("Ares connection terminated or time limit reached.", "87fa9609d7ff") : error.Message; }
            finally
            {
                connecting = false;
                if (!IsDisposed) Render();
            }
        };
        links.Click += async (_, _) =>
        {
            using var preview = new AresLinksWindow(engine: engine);
            if (preview.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var drafts = await engine.PrepareDownloads(preview.SelectedDownloads, closing.Token);
                if (IsDisposed) return;
                using var intake = new DownloadIntakeWindow(engine, drafts);
                intake.ShowDialog(this);
            }
            catch (Exception error) when (error is FormatException or IOException or OperationCanceledException)
            { if (!IsDisposed) information.Text = I18n.Display(error.Message); }
        };
        active.CheckedChanged += (_, _) => Render();
        server.TextChanged += (_, _) => Render();
        nick.TextChanged += (_, _) => Render();
        FormClosing += (_, _) => closing.Cancel();
        Render();

        void Render()
        {
            bool unchanged = active.Checked == saved.Enabled && server.Text == saved.Supernode && nick.Text == saved.Nickname;
            active.Enabled = server.Enabled = nick.Enabled = !connecting;
            save.Enabled = !connecting && !unchanged;
            check.Enabled = !connecting && unchanged && saved.Enabled && saved.Supernode.Length != 0;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) closing.Dispose();
        base.Dispose(disposing);
    }
}
