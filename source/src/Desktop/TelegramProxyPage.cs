using System.IO.Compression;
using System.Text.Json;
using MultiTunnelDL.Core;

internal sealed class TelegramProxyPage : UserControl
{
    internal static readonly Color TelegramBlue = Color.FromArgb(111, 194, 252);
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ComboBox sources = new() { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(SourceChoice.Name), AccessibleName = I18n.Get("Free Telegram proxy source", "9f9839847ec7"),
        BackColor = Color.FromArgb(22, 27, 37), ForeColor = TelegramBlue };
    private readonly ListView entries = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = true, HideSelection = false, BackColor = Color.FromArgb(22, 27, 37), ForeColor = Color.Gainsboro };
    private readonly TextBox details = MainWindow.Editor("", multiline: true);
    private readonly Label status = MainWindow.MakeLabel("", Color.Silver);
    private readonly Button refresh = MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
    private readonly Button copy = MainWindow.Button(I18n.Get("Copying links", "2140ce18cbcf"));
    private readonly Button export = MainWindow.Button(I18n.Get("Export …", "baaf15dd4be3"));
    private readonly Button connect = MainWindow.Button(I18n.Get("Opening in Telegram", "e8ef0e7f6b3e"));
    private readonly RadioButton international = new() { AutoSize = true, Appearance = Appearance.Button, Text = "International", Checked = true };
    private readonly RadioButton regional = new() { AutoSize = true, Appearance = Appearance.Button, Text = I18n.Get("Country specific", "50cfd045fec0") };
    private readonly ComboBox countries = new() { Width = 165, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Serverland" };
    private readonly ImageList flags = new() { ImageSize = new(16, 12), ColorDepth = ColorDepth.Depth32Bit };
    private sealed record SourceChoice(string Name, TelegramProxySource? Source);
    private sealed record CountryChoice(string Name, string? Code);
    private TelegramProxyEntry[] loaded = [];
    private DateTimeOffset? loadedAt;
    private bool started;
    private bool selectingAll;

    public TelegramProxyPage(Engine engine)
    {
        this.engine = engine;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 142));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        var actions = MainWindow.Toolbar();
        actions.AutoSize = true;
        actions.WrapContents = true;
        var caption = MainWindow.MakeLabel("Telegram", TelegramBlue);
        countries.DisplayMember = nameof(CountryChoice.Name);
        actions.Controls.AddRange([caption, international, regional, sources, countries, refresh, connect, copy, export]);
        layout.Controls.Add(actions, 0, 0);
        entries.SmallImageList = flags;
        entries.Columns.Add(I18n.Get("Country of server / Location", "3dab07592c8e"), 175);
        entries.Columns.Add("Server", 255);
        entries.Columns.Add("Port", 68);
        entries.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"), 94);
        entries.Columns.Add(I18n.Get("Ping by Source", "c36f0ca272c8"), 122);
        entries.Columns.Add(I18n.Get("Target region of source", "f711e54ce1cc"), 0);
        layout.Controls.Add(entries, 0, 1);
        details.Dock = DockStyle.Fill;
        details.ReadOnly = true;
        details.ScrollBars = ScrollBars.Both;
        details.WordWrap = false;
        details.AccessibleName = I18n.Get("Proxy details and link", "fafbf98f661e");
        layout.Controls.Add(details, 0, 2);
        layout.Controls.Add(status, 0, 3);
        Controls.Add(layout);

        FillSources();
        ResetCountryChoices();
        VisibleChanged += async (_, _) =>
        {
            if (!Visible || started) return;
            started = true;
            await LoadSource();
        };
        regional.CheckedChanged += async (_, _) =>
        {
            FillSources();
            await LoadSource();
        };
        countries.SelectionChangeCommitted += (_, _) => FillEntries();
        sources.SelectionChangeCommitted += async (_, _) => await LoadSource();
        refresh.Click += async (_, _) => await LoadSource(force: true);
        entries.SelectedIndexChanged += (_, _) => { if (!selectingAll) ShowSelection(); };
        entries.KeyDown += (_, key) =>
        {
            if (!key.Control || key.KeyCode != Keys.A) return;
            key.SuppressKeyPress = true;
            selectingAll = true;
            entries.BeginUpdate();
            try { foreach (ListViewItem item in entries.Items) item.Selected = true; }
            finally
            {
                entries.EndUpdate();
                selectingAll = false;
            }
            ShowSelection();
        };
        copy.Click += (_, _) =>
        {
            var selection = Selected();
            if (selection.Length == 0) return;
            try { Clipboard.SetText(LinkText(selection)); status.Text = $"{selection.Length} {I18n.Get("copied links.", "034a874c1e71")}"; }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = I18n.Get("The intermediate storage is currently occupied.", "121a293ddca4"); }
        };
        connect.Click += (_, _) =>
        {
            if (Selected() is not [var entry]) return;
            try
            {
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "tg://" + entry.Url["https://t.me/".Length..]) { UseShellExecute = true });
                status.Text = I18n.Get("Telegram link open.", "b1553095c5cb");
            }
            catch (System.ComponentModel.Win32Exception) { status.Text = I18n.Get("Telegram is not registered as an app. Copy the link for your device.", "09ea4da4de47"); }
        };
        export.Click += (_, _) => SaveSelection();
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); flags.Dispose(); };
        ShowSelection();
    }

    private void FillSources()
    {
        sources.Items.Clear();
        if (!regional.Checked) sources.Items.Add(new SourceChoice(I18n.Get("All international sources", "1d45a0c99170"), null));
        sources.Items.AddRange(Engine.TelegramProxySources.Where(source => (source.Region != "International") == regional.Checked)
            .Select(source => new SourceChoice(regional.Checked ? $"{source.Region} · {source.Name}" : source.Name, source))
            .Cast<object>().ToArray());
        countries.Visible = !regional.Checked;
        entries.Columns[5].Width = regional.Checked ? 155 : 0;
        if (sources.Items.Count > 0) sources.SelectedIndex = 0;
    }

    private async Task LoadSource(bool force = false)
    {
        if (!refresh.Enabled || sources.SelectedItem is not SourceChoice choice) return;
        var selected = choice.Source is { } source ? new[] { source } : Engine.TelegramProxySources
            .Where(source => source.Region == "International").ToArray();
        refresh.Enabled = sources.Enabled = international.Enabled = regional.Enabled = countries.Enabled = false;
        loaded = [];
        loadedAt = null;
        entries.Items.Clear();
        ShowSelection();
        status.Text = I18n.Get("Public proxy list is accessed …", "618d3ddb73fe");
        try
        {
            var snapshots = new System.Collections.Concurrent.ConcurrentDictionary<TelegramProxySource, TelegramProxySnapshot>();
            foreach (var provider in selected)
            {
                try { if (engine.CachedTelegramProxies(provider) is { } cached) snapshots[provider] = cached; }
                catch (Exception error) when (LoadFailure(error)) { }
            }
            if (!snapshots.IsEmpty) ShowSnapshot(Aggregate(snapshots.Values));
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            await Parallel.ForEachAsync(selected, new ParallelOptions { CancellationToken = lifetime.Token, MaxDegreeOfParallelism = 3 },
                async (provider, token) =>
                {
                    try { snapshots[provider] = await engine.ReadTelegramProxies(provider, token, force); }
                    catch (Exception error) when (LoadFailure(error)) { errors.Enqueue($"{provider.Name}: {error.Message}"); }
                });
            if (IsDisposed) return;
            if (!snapshots.IsEmpty) ShowSnapshot(Aggregate(snapshots.Values));
            if (errors.TryPeek(out var problem))
                status.Text = $"{selected.Length - errors.Count}/{selected.Length} {I18n.Get("Fresh springs ·", "8256377f29fa")} {problem}";
        }
        catch (Exception error) when (error is IOException or HttpRequestException or FormatException or UnauthorizedAccessException or
            JsonException or OperationCanceledException or System.Text.RegularExpressions.RegexMatchTimeoutException or System.Security.Cryptography.CryptographicException)
        {
            if (!IsDisposed)
            {
                var message = error is OperationCanceledException ? I18n.Get("Time limit reached on call.", "f0feae0a0b7b") : error.Message;
                status.Text = loadedAt is { } stamp ? $"{I18n.Get("Stored status", "d08d1f4db1c7")} {stamp.ToLocalTime():g} · {message}" : message;
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                refresh.Enabled = sources.Enabled = international.Enabled = regional.Enabled = true;
                countries.Enabled = !regional.Checked && countries.Items.Count > 1 && loadedAt is not null;
            }
        }
    }

    private static bool LoadFailure(Exception error) => error is IOException or HttpRequestException or FormatException or
        JsonException or OperationCanceledException or UnauthorizedAccessException or
        System.Text.RegularExpressions.RegexMatchTimeoutException or System.Security.Cryptography.CryptographicException;

    private static TelegramProxySnapshot Aggregate(IEnumerable<TelegramProxySnapshot> snapshots)
    {
        var current = snapshots.ToArray();
        var entries = current.OrderByDescending(snapshot => snapshot.CheckedAt).SelectMany(snapshot => snapshot.Entries)
            .GroupBy(entry => entry.Url).Select(group =>
            {
                var first = group.First();
                var located = group.FirstOrDefault(entry => entry.CountryCode is not null) ?? first;
                return first with { CountryCode = located.CountryCode, Location = located.Location,
                    PingMilliseconds = located.PingMilliseconds ?? group.FirstOrDefault(entry => entry.PingMilliseconds.HasValue)?.PingMilliseconds };
            }).ToArray();
        return new(current.Min(snapshot => snapshot.CheckedAt), entries);
    }

    private void ShowSnapshot(TelegramProxySnapshot snapshot)
    {
        loaded = snapshot.Entries;
        loadedAt = snapshot.CheckedAt;
        LoadFlags();
        ResetCountryChoices();
        FillEntries();
    }

    private void LoadFlags()
    {
        var missing = loaded.Select(entry => entry.CountryCode).OfType<string>().Distinct()
            .Where(code => !flags.Images.ContainsKey(code)).ToArray();
        if (missing.Length == 0) return;
        using var data = typeof(TelegramProxyPage).Assembly.GetManifestResourceStream("ProxyFlags.zip");
        if (data is null) return;
        using var archive = new ZipArchive(data, ZipArchiveMode.Read);
        foreach (string code in missing)
        {
            if (archive.GetEntry(code.ToLowerInvariant() + ".png") is not { } entry) continue;
            using var stream = entry.Open();
            using var image = Image.FromStream(stream);
            flags.Images.Add(code, new Bitmap(image));
        }
    }

    private void ResetCountryChoices()
    {
        var previous = (countries.SelectedItem as CountryChoice)?.Code;
        countries.Items.Clear();
        countries.Items.Add(new CountryChoice(I18n.Get("All server countries", "497d0e925b97"), null));
        countries.Items.AddRange(loaded.Select(entry => entry.CountryCode).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(code => new CountryChoice(CountryName(code), code)).OrderBy(choice => choice.Name).Cast<object>().ToArray());
        countries.SelectedItem = countries.Items.Cast<CountryChoice>().FirstOrDefault(choice => choice.Code == previous)
            ?? countries.Items[0];
        countries.Enabled = countries.Items.Count > 1;
    }

    private void FillEntries()
    {
        var code = regional.Checked ? null : (countries.SelectedItem as CountryChoice)?.Code;
        var visible = code is null ? loaded : loaded.Where(entry => entry.CountryCode == code).ToArray();
        var region = (sources.SelectedItem as SourceChoice)?.Source?.Region ?? "";
        entries.BeginUpdate();
        try
        {
            entries.Items.Clear();
            entries.Items.AddRange(visible.Select(entry => new ListViewItem(
                [DisplayLocation(entry), entry.Host, entry.Port.ToString(), entry.Protocol, DisplayPing(entry), region])
                { Tag = entry, ImageKey = entry.CountryCode ?? "" }).ToArray());
        }
        finally { entries.EndUpdate(); }
        ShowSelection();
        status.Text = visible.Length == 0 ? I18n.Get("No compatible Telegram proxy in this selection.", "585a0aad4be2") :
            $"{visible.Length} {I18n.Get("Entries · Status", "82ec29b2cb53")} {loadedAt?.ToLocalTime():g} {I18n.Get("· Check accessibility in Telegram.", "07be12767c5b")}";
    }

    private static string DisplayLocation(TelegramProxyEntry entry) =>
        entry.CountryCode is { } code && (entry.Location == code || entry.Location.Length == 0) ? CountryName(code) :
        entry.Location.Length == 0 ? "—" : entry.Location;

    private static string DisplayPing(TelegramProxyEntry entry) =>
        entry.PingMilliseconds is double value ? $"{value:0.#} ms" : "—";

    private static string CountryName(string code)
    {
        try { return new System.Globalization.RegionInfo(code).DisplayName; }
        catch (ArgumentException) { return code; }
    }

    private TelegramProxyEntry[] Selected() => entries.SelectedItems.Cast<ListViewItem>()
        .Select(item => item.Tag).OfType<TelegramProxyEntry>().ToArray();

    private void ShowSelection()
    {
        var selection = Selected();
        copy.Enabled = export.Enabled = selection.Length != 0;
        connect.Enabled = selection.Length == 1;
        details.Text = selection.FirstOrDefault() is { } entry ? string.Join(Environment.NewLine,
            $"Server {entry.Host}    Port {entry.Port}    {I18n.Get("Location", "30fb259129e5")} {DisplayLocation(entry)}",
            $"MTProto-Secret  {entry.Secret ?? "—"}", $"{I18n.Get("Users", "80033f8258eb")}  {entry.User ?? "—"}", $"{I18n.Get("Password", "a36c101570cc")}  {entry.Password ?? "—"}",
            entry.Url) : I18n.Get("Select a proxy. With Ctrl+A you can export the whole list.", "8d20ebf436e9");
    }

    private void SaveSelection()
    {
        var selection = Selected();
        if (selection.Length == 0) return;
        using var dialog = new SaveFileDialog { FileName = "telegram-proxys",
            Filter = "Telegram links (*.txt)|*.txt|Proxy data with locations and credentials (*.json)|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string data = dialog.FilterIndex == 2
                ? JsonSerializer.Serialize(selection, new JsonSerializerOptions { WriteIndented = true })
                : LinkText(selection);
            File.WriteAllText(dialog.FileName, data);
            status.Text = $"{selection.Length} {I18n.Get("Records stored.", "5de528890780")}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { status.Text = I18n.Display(error.Message); }
    }

    private static string LinkText(IEnumerable<TelegramProxyEntry> entries) =>
        string.Join(Environment.NewLine, entries.Select(entry => entry.Url));
}
