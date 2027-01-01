using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed class PublicSourcesWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ListView sources = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, BackColor = Color.FromArgb(22, 27, 37), ForeColor = Color.Gainsboro };
    private readonly Label status = MainWindow.MakeLabel(I18n.Get("Choose a feed or import a local export.", "1d1ccc9e4a9d"), Color.Silver);
    private readonly Button load = MainWindow.Button(I18n.Get("Get the list", "a37c02be66b5"), true);
    private readonly Button local = MainWindow.Button(I18n.Get("Importing public files …", "3863870474ac"));
    private readonly Button open = MainWindow.Button(I18n.Get("Opening the website …", "838b0da59c28"));
    private readonly Button openFeed = MainWindow.Button(I18n.Get("Open the feed …", "e7dcca7a7413"));
    private readonly Button copy = MainWindow.Button(I18n.Get("Copy link", "6a752b442eff"));
    private bool working;

    public PublicSourcesWindow(Engine engine, Action<string> openAddress, Action openSubscriptions)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("More VPNs and Proxy", "f1f256ef81c4"), new Size(990, 670));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.Absolute, 38));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 42));
        var filter = MainWindow.Editor("");
        filter.Dock = DockStyle.Fill;
        filter.PlaceholderText = I18n.Get("Filter by provider or protocol", "02db610f9227");
        layout.Controls.Add(filter, 0, 0);
        sources.Columns.Add(I18n.Get("Source", "0378894a522e"), 232);
        sources.Columns.Add(I18n.Get("Protocol/Offer", "2e5aa41ccfd2"), 216);
        sources.Columns.Add(I18n.Get("Access", "adda7f526103"), 159);
        sources.Columns.Add("Website", 330);
        sources.ShowItemToolTips = true;
        var feeds = new ListViewGroup(I18n.Get("Directly accessible lists", "4d4118809578"));
        var sites = new ListViewGroup(I18n.Get("Manual downloads and configurations", "cb11fc581b51"));
        var accounts = new ListViewGroup(I18n.Get("Accounts and Personal Subscriptions", "af8680521af1"));
        var proxies = new ListViewGroup(I18n.Get("Web Proxyes in the Browser", "82c8aab77051"));
        var references = new ListViewGroup(I18n.Get("Templates, projects and diagnoses", "bab7040f6461"));
        filter.TextChanged += (_, _) => Fill(filter.Text);
        sources.Groups.AddRange([feeds, sites, accounts, proxies, references]);
        sources.SelectedIndexChanged += (_, _) =>
        {
            if (!working && Selected() is { } source) status.Text = source.Note ?? source.BrowserUrl;
            SetButtons();
        };
        layout.Controls.Add(sources, 0, 1);
        var actions = MainWindow.Toolbar();
        actions.WrapContents = true;
        var subscription = MainWindow.Button(I18n.Get("Subscription …", "28c106e6851e"));
        subscription.Click += (_, _) => openSubscriptions();
        var telegramCache = MainWindow.Button("Telegram-Cache …");
        telegramCache.Click += async (_, _) =>
        {
            using var window = new TelegramCacheWindow(engine);
            await SettingsNavigator.Edit(this,window);
        };
        var vpnLogin = MainWindow.Button(I18n.Get("OpenVPN access …", "5d75577b461b"));
        vpnLogin.Click += async (_, _) => await Login();
        actions.Controls.AddRange([open, openFeed, copy, load, local, subscription, vpnLogin, telegramCache]);
        MainWindow.FitActions(layout,actions);
        layout.Controls.Add(actions, 0, 2);
        status.AutoSize = false;
        status.Dock = DockStyle.Fill;
        status.AutoEllipsis = true;
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);
        load.Click += async (_, _) =>
        {
            if (Selected() is { Importable: true } source)
                await Import(async () =>
                {
                    var result = await engine.ImportPublicProfileSource(source, lifetime.Token);
                    engine.RefreshTelegramAfterPublicImport();
                    return result;
                });
        };
        local.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Title = I18n.Get("Select public proxy or VPN exports", "712cf10dc2ed"),
                Multiselect = true, Filter = "Profiles and lists|*.json;*.jsonc;*.csv;*.txt;*.ovpn;*.npvt;*.conf|All files|*.*" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            using var options = new ProfileImportWindow(picker.FileNames, publicFiles: true);
            if (await SettingsNavigator.Edit(this,options) == DialogResult.OK)
                await Import(() => engine.ImportPublicProfileFiles(picker.FileNames, lifetime.Token, options.Result));
        };
        open.Click += (_, _) => ChooseBrowser(Selected()?.BrowserUrl);
        openFeed.Click += async (_, _) =>
        {
            if (Selected() is { } source && await FeedAddress(source) is { } address && !IsDisposed)
                ChooseBrowser(address);
        };
        sources.DoubleClick += (_, _) => ChooseBrowser(Selected()?.BrowserUrl);
        sources.KeyDown += (_, key) =>
        {
            if (key.KeyCode != Keys.Enter) return;
            key.SuppressKeyPress = true;
            ChooseBrowser(Selected()?.BrowserUrl);
        };
        copy.Click += async (_, _) =>
        {
            try
            {
                var source = Selected();
                var address = source?.Importable == true ? await FeedAddress(source) : source?.BrowserUrl;
                if (IsDisposed || address is null) return;
                Clipboard.SetText(address);
                status.Text = source?.Importable == true ? I18n.Get("Feed address copied.", "761b4064945b") : I18n.Get("website address copied.", "0445ac1a7c05");
            }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = I18n.Get("The intermediate storage is currently occupied.", "121a293ddca4"); }
        };
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
        Fill("");

        void Fill(string term)
        {
            sources.BeginUpdate();
            sources.Items.Clear();
            foreach (var source in Engine.PublicProfileSources.Where(source => source.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                source.Kind.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                source.AccessLabel.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                source.BrowserUrl.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                var group = source.Access switch
                {
                    ProfileSourceAccess.Account => accounts,
                    ProfileSourceAccess.WebProxy => proxies,
                    ProfileSourceAccess.Reference or ProfileSourceAccess.Template => references,
                    _ => source.Importable ? feeds : sites
                };
                var item = new ListViewItem([source.Name, source.Kind, source.AccessLabel, source.BrowserUrl], group)
                    { Tag = source, ToolTipText = source.Note ?? source.BrowserUrl };
                sources.Items.Add(item);
            }
            sources.EndUpdate();
            SetButtons();
        }

        void ChooseBrowser(string? address)
        {
            if (working || address is null) return;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
                return;
            using var picker = new Form();
            ServicesWindow.Style(picker, I18n.Get("Opening the link", "eabbae28a639"), new Size(610, 166));
            var choice = ServicesWindow.Grid(picker, 3);
            ServicesWindow.Row(choice, I18n.Get("Destination", "f487ce396018"), MainWindow.MakeLabel(uri.IdnHost, Color.WhiteSmoke), 0);
            var hint = MainWindow.MakeLabel(I18n.Get("The external browser uses its own connection settings.", "169f92f50b12"), Color.Silver);
            hint.MaximumSize = new Size(403, 0);
            ServicesWindow.Row(choice, "", hint, 1);
            var buttons = MainWindow.Toolbar();
            var internalBrowser = MainWindow.Button(I18n.Get("Internal browser", "1c0fb29c7f0a"), true);
            var externalBrowser = MainWindow.Button(I18n.Get("External browser", "f637e55e79e1"));
            var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
            internalBrowser.DialogResult = DialogResult.OK;
            externalBrowser.DialogResult = DialogResult.Yes;
            cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange([internalBrowser, externalBrowser, cancel]);
            choice.Controls.Add(buttons, 0, 2);
            choice.SetColumnSpan(buttons, 2);
            picker.AcceptButton = internalBrowser;
            picker.CancelButton = cancel;
            var result = picker.ShowDialog(this);
            if (result == DialogResult.OK)
            {
                Close();
                openAddress(uri.AbsoluteUri);
            }
            else if (result == DialogResult.Yes)
            {
                try { using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception error) { status.Text = I18n.Display(error.Message); }
            }
        }
    }

    private PublicProfileSource? Selected() => sources.SelectedItems.Count == 0 ? null :
        sources.SelectedItems[0].Tag as PublicProfileSource;

    private async Task<string?> FeedAddress(PublicProfileSource source)
    {
        if (working) return null;
        if (source.PublishedCountry is null) return source.Url;
        working = true;
        SetButtons();
        status.Text = I18n.Get("Public subscription link is read at the provider …", "56023a6b86e0");
        try { return (await engine.ResolvePublicFeedUrl(source, lifetime.Token)).AbsoluteUri; }
        catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); return null; }
        finally { if (!IsDisposed) { working = false; SetButtons(); } }
    }

    private void SetButtons()
    {
        load.Enabled = !working && Selected()?.Importable == true;
        open.Enabled = copy.Enabled = !working && Selected() is not null;
        openFeed.Enabled = !working && Selected() is { Importable: true } source && source.Url != source.BrowserUrl;
        local.Enabled = !working;
    }

    private async Task Import(Func<Task<ImportResult>> fetch)
    {
        working = true;
        SetButtons();
        status.Text = I18n.Get("Import is underway …", "039857486166");
        try
        {
            var result = await fetch();
            if (!IsDisposed) status.Text = $"{result.Added} {I18n.Get("added ·", "eb73de8ee585")} {result.Duplicates} vorhanden" +
                (result.Errors.Count == 0 ? "" : $" · {result.Errors[0]}");
        }
        catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        finally { if (!IsDisposed) { working = false; SetButtons(); } }
    }

    private async Task Login()
    {
        if (working) return;
        using var picker = new OpenFileDialog { Title = I18n.Get("OpenVPN profile with external registration", "316592d13932"), Filter = "OpenVPN|*.ovpn" };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Import OpenVPN access", "f82f1be1a41e"), new Size(470, 152));
        var grid = ServicesWindow.Grid(dialog, 3);
        var user = MainWindow.Editor("");
        var password = MainWindow.Editor("");
        user.Dock = password.Dock = DockStyle.Fill;
        password.UseSystemPasswordChar = true;
        ServicesWindow.Row(grid, I18n.Get("Username", "fc309e30dbbe"), user, 0);
        ServicesWindow.Row(grid, I18n.Get("Password", "a36c101570cc"), password, 1);
        var import = MainWindow.Button(I18n.Get("Import", "b0b045d64b41"), true);
        import.DialogResult = DialogResult.OK;
        ServicesWindow.Actions(dialog, grid, import, 2);
        if (await SettingsNavigator.Edit(this,dialog) == DialogResult.OK)
            await Import(() => engine.ImportOpenVpnWithLogin(picker.FileName, user.Text, password.Text, lifetime.Token));
    }
}
