using MultiTunnelDL.Core;

internal sealed class AresLinksWindow : Form
{
    private readonly TextBox input = MainWindow.Editor("", multiline: true);
    private readonly TextBox explanation = MainWindow.Editor("", multiline: true);
    private readonly ListView results = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly Button stage = MainWindow.Button(I18n.Get("To the left-handed", "e72e697fa5e5"));
    private readonly Button chat = MainWindow.Button(I18n.Get("Opening the chat room …", "aa41f60dd0e1"));
    private readonly Button lookup = MainWindow.Button(I18n.Get("Searching for sources in the supernode", "de4b4dce83ec"));
    private readonly Button dht = MainWindow.Button(I18n.Get("DHT sources …", "ddd9a8ee9813"));
    private readonly Button select = MainWindow.Button(I18n.Get("Select TCP sources …", "e8daf559031a"));
    private CancellationTokenSource? sourceLookup;
    internal DownloadInput[] SelectedDownloads { get; private set; } = [];

    internal AresLinksWindow(IEnumerable<string>? supplied = null, Engine? engine = null)
    {
        ServicesWindow.Style(this, "Ares-Linkvorschau", new Size(820, 510));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(590, 360);
        input.Dock = DockStyle.Fill;
        input.MaxLength = 512 * 1024;
        input.ScrollBars = ScrollBars.Vertical;
        input.AccessibleName = "Ares-Links";
        input.PlaceholderText = I18n.Get("Insert Ares links", "78fc5dc6678a");
        explanation.Dock = DockStyle.Fill;
        explanation.ReadOnly = true;
        explanation.ScrollBars = ScrollBars.Vertical;
        explanation.AccessibleName = I18n.Get("Details about the Ares-Link", "effac29cf413");
        results.AccessibleName = I18n.Get("Ares files and rooms", "170cb5c24a1e");
        results.Columns.Add(I18n.Get("Type", "1b024183cb33"), 120);
        results.Columns.Add("Name", 340);
        results.Columns.Add(I18n.Get("Size or address", "83ac5ca2717c"), 235);
        results.SelectedIndexChanged += (_, _) => ShowDetails();
        var inspect = MainWindow.Button(I18n.Get("Reading links", "20351dd6ec31"), true);
        inspect.Click += (_, _) => Inspect();
        stage.Enabled = false;
        stage.Click += (_, _) =>
        {
            SelectedDownloads = results.SelectedItems.Cast<ListViewItem>().Select(row => row.Tag)
                .OfType<LinkRow>().Where(row => row.TransferReady).Select(row => new DownloadInput(row.Link, Kind: "ares")
                { AresAllowDiscovery = row.AllowDiscovery }).ToArray();
            if (SelectedDownloads.Length != 0) DialogResult = DialogResult.OK;
        };
        var toolbar = MainWindow.Toolbar();
        toolbar.Controls.Add(inspect);
        toolbar.Controls.Add(stage);
        toolbar.WrapContents = true;
        if (engine is not null) toolbar.Controls.AddRange([lookup, dht, chat]);
        toolbar.Controls.Add(select);
        select.Enabled = false;
        select.Click += (_, _) => SelectSources();
        dht.Enabled = lookup.Enabled = false;
        dht.Click += (_, _) =>
        {
            if (engine is null || sourceLookup is not null || results.SelectedItems.Count != 1 ||
                results.SelectedItems[0] is not { Tag: LinkRow { Preview: { Kind: "file", Size: > 0, Sha1: not null } } chosen } row) return;
            using var dialog = new LegacyDiscoveryWindow(engine, Engine.AresDhtRole, chosen.Link);
            if(dialog.ShowDialog(this)!=DialogResult.OK || dialog.Selection is not string link)return;
            row.Tag = new LinkRow(link, AresLink.Preview(link), true, chosen.AllowDiscovery);
            ShowDetails();
            status.Text = I18n.Get("Added TCP source. No download yet started.", "27c156e0861d");
        };
        lookup.Click += async (_, _) => { if (engine is not null) await ResolveSources(engine); };
        FormClosing += (_, _) => sourceLookup?.Cancel();
        chat.Enabled = false;
        chat.Click += (_, _) =>
        {
            if (engine is null || results.SelectedItems.Count != 1 ||
                results.SelectedItems[0].Tag is not LinkRow { Preview.Kind: "chatroom" } room) return;
            using var window = new LegacyRoomWindow(engine, room.Link, ares: true);
            window.ShowDialog(this);
        };
        toolbar.Controls.Add(status);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Absolute, 91));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 49));
        layout.RowStyles.Add(new(SizeType.Percent, 51));
        Controls.Add(layout);
        layout.Controls.Add(input, 0, 0);
        layout.Controls.Add(toolbar, 0, 1);
        layout.Controls.Add(results, 0, 2);
        layout.Controls.Add(explanation, 0, 3);
        if (supplied is not null)
        {
            input.Lines = supplied.Take(501).ToArray();
            Inspect();
        }
    }

    private void Inspect()
    {
        var links = input.Lines.Select(line => line.Trim()).Where(line => line.Length != 0)
            .Distinct(StringComparer.Ordinal).Take(501).ToArray();
        explanation.Clear();
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            if (links.Length > 500)
            {
                status.Text = I18n.Get("Add up to 500 Ares links at the same time.", "a240fbcedecd");
                return;
            }
            int valid = 0;
            foreach (string link in links)
            {
                try
                {
                    var preview = AresLink.Preview(link);
                    results.Items.Add(new ListViewItem([
                        preview.Kind == "file" ? I18n.Get("File", "e9028a569297") : I18n.Get("Chat room", "d0c2388bf029"), preview.Name,
                        preview.Size is long bytes ? $"{bytes:N0} Bytes" : preview.Endpoint ?? ""
                    ]) { Tag = new LinkRow(link, preview, Engine.AresLinkHasTransferSources(link)) });
                    valid++;
                }
                catch (FormatException error) { results.Items.Add(new ListViewItem([I18n.Get("Invalidity", "8f4153b13b04"), error.Message, ""])); }
            }
            status.Text = links.Length == 0 ? I18n.Get("Add one Ares link per line.", "041bea5b416f") : $"{valid} von {links.Length} {I18n.Get("Recognised left", "5dbd02c60f3e")}";
        }
        finally { results.EndUpdate(); }
        if (results.Items.Count > 0) results.Items[0].Selected = true;
    }

    private async Task ResolveSources(Engine engine)
    {
        if (sourceLookup is not null || results.SelectedItems.Count != 1 ||
            results.SelectedItems[0] is not { Tag: LinkRow { Preview: { Kind: "file", Size: > 0, Sha1: not null } } chosen } row) return;
        using var cancellation = new CancellationTokenSource();
        sourceLookup = cancellation;
        ShowDetails();
        status.Text = I18n.Get("Look for suitable sources in the stored Ares supernode …", "dad61f493e83");
        try
        {
            var found = await engine.FindAresFileSources(chosen.Link, null, cancellation.Token);
            if (IsDisposed) return;
            if (row.ListView == results && found.DownloadLink is { } link)
                row.Tag = new LinkRow(link, AresLink.Preview(link), true, chosen.AllowDiscovery);
            status.Text = found.AddedSources.Length > 0 ? $"{found.AddedSources.Length} {I18n.Get("suitable new sources ·", "8c322959c3b8")} {found.Route}" :
                $"{I18n.Get("No other sources with suitable size and SHA-1 ·", "59ee4feb3800")} {found.Route}";
        }
        catch (Exception error) when (error is IOException or FormatException or ArgumentException or
            OperationCanceledException or System.Net.Sockets.SocketException)
        {
            if (!IsDisposed) status.Text = error is OperationCanceledException ? I18n.Get("Ares search ended.", "2a9cb834c60b") : error.Message;
        }
        finally
        {
            sourceLookup = null;
            if (!IsDisposed) ShowDetails();
        }
    }

    private void SelectSources()
    {
        if (sourceLookup is not null || results.SelectedItems.Count != 1 ||
            results.SelectedItems[0] is not { Tag: LinkRow { TransferReady: true } entry } row) return;
        var theme = DesktopAppearance.Current;
        var sources = Engine.AresTransferSources(entry.Link);
        using var dialog = ServicesWindow.Dialog(I18n.Get("Ares · Select TCP sources", "7817cfe13b10"), new Size(460, 322));
        var choices = new CheckedListBox
        {
            Dock = DockStyle.Fill, CheckOnClick = true, BackColor = theme.Surface, ForeColor = theme.Text,
            AccessibleName = I18n.Get("TCP sources for this Ares file", "3198e40413e2")
        };
        foreach (var address in sources) choices.Items.Add(address, true);
        var allow = new CheckBox
        {
            AutoSize = true, Text = I18n.Get("If errors automatically search for other sources", "b164d9881fe2"), Checked = entry.AllowDiscovery == true
        };
        var accept = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
        accept.Enabled = choices.Items.Count > 0;
        accept.DialogResult = DialogResult.OK;
        choices.ItemCheck += (_, args) => accept.Enabled = choices.CheckedItems.Count +
            (args.NewValue == CheckState.Checked ? 1 : -1) > 0;
        var close = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        close.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = close;
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([accept, close]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(MainWindow.MakeLabel(entry.Preview.Name, theme.Text), 0, 0);
        layout.Controls.Add(choices, 0, 1);
        layout.Controls.Add(allow, 0, 2);
        layout.Controls.Add(actions, 0, 3);
        dialog.Controls.Add(layout);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var chosen = Engine.SelectAresSources(new(entry.Link, choices.CheckedItems.Cast<string>().ToArray(), allow.Checked));
            row.Tag = new LinkRow(chosen.DownloadLink, AresLink.Preview(chosen.DownloadLink), true, chosen.AllowDiscovery);
            status.Text = $"{chosen.Sources.Length} {I18n.Get("TCP sources for the link.", "a9f4d2740864")}";
            ShowDetails();
        }
        catch (FormatException error) { status.Text = I18n.Display(error.Message); }
    }

    private void ShowDetails()
    {
        dht.Enabled = lookup.Enabled = sourceLookup is null && results.SelectedItems.Count == 1 &&
            results.SelectedItems[0].Tag is LinkRow { Preview: { Kind: "file", Size: > 0, Sha1: not null } };
        select.Enabled = sourceLookup is null && results.SelectedItems.Count == 1 && results.SelectedItems[0].Tag is LinkRow { TransferReady: true };
        stage.Enabled = results.SelectedItems.Cast<ListViewItem>().Any(row => row.Tag is LinkRow { TransferReady: true });
        chat.Enabled = results.SelectedItems.Count == 1 && results.SelectedItems[0].Tag is LinkRow { Preview.Kind: "chatroom" };
        if (results.SelectedItems.Count != 1 || results.SelectedItems[0].Tag is not LinkRow entry)
        {
            explanation.Clear();
            return;
        }
        var item = entry.Preview;
        string[] sources = item.Sources ?? [];
        var fields = new (string Label, string? Value)[]
        {
            ("Name", item.Name), ("SHA-1", item.Sha1), ("MD5", item.LegacyMd5), ("Address", item.Endpoint),
            (I18n.Get("Other address", "00e2e95d31ba"), item.AlternateEndpoint), (I18n.Get("Topic", "91e1f3ff65df"), item.Topic), ("Interpret", item.Artist),
            ("Album", item.Album), ("Genre", item.Genre), (I18n.Get("Date", "9135882d323c"), item.Date), ("Language", item.Language),
            (I18n.Get("Sources in the link", "7e5f78e5744e"), sources.Length > 0 ? string.Join(", ", sources) : null)
        };
        explanation.Lines = [.. fields.Where(field => !string.IsNullOrEmpty(field.Value)).Select(field => $"{field.Label} · {field.Value}")];
    }

    private sealed record LinkRow(string Link, AresLinkPreview Preview, bool TransferReady, bool? AllowDiscovery = null);
}
