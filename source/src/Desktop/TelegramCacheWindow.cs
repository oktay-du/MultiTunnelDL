using MultiTunnelDL.Core;

internal sealed class TelegramCacheWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ComboBox sources = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 215,
        DisplayMember = nameof(TelegramChannel.Name), AccessibleName = I18n.Get("Telegram channel", "c4170b412158") };
    private readonly CheckBox works = new() { Text = "Works", AutoSize = true };
    private readonly ListView entries = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        BackColor = Color.FromArgb(22, 27, 37), ForeColor = Color.Gainsboro, MultiSelect = true };
    private readonly TextBox details = MainWindow.Editor("", multiline: true);
    private readonly Label status = MainWindow.MakeLabel("", Color.Silver);

    public TelegramCacheWindow(Engine engine)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("Telegram · Configurations and Cache", "5963635e31b2"), new Size(1050, 625));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.Absolute, 120));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        var actions = MainWindow.Toolbar();
        actions.AutoSize = actions.WrapContents = true;
        var refresh = MainWindow.Button(I18n.Get("Update the channel", "c2c6eaffe58b"));
        var refreshAll = MainWindow.Button(I18n.Get("All updates", "d8d1dc562d4a"));
        var import = MainWindow.Button(I18n.Get("Import choices", "3153a3d342c2"));
        var probe = MainWindow.Button(I18n.Get("Testing initial IP", "f3616b59c82a"));
        var save = MainWindow.Button(I18n.Get("Save file or link …", "b4b125f53d8b"));
        actions.Controls.AddRange([sources, refresh, refreshAll, works, import, probe, save]);
        grid.Controls.Add(actions, 0, 0);
        entries.Columns.Add(I18n.Get("Contribution", "6d842dbbbea4"), 145);
        entries.Columns.Add(I18n.Get("Type", "1b024183cb33"), 130);
        entries.Columns.Add(I18n.Get("Configuration", "8df29d8eb5d7"), 310);
        entries.Columns.Add("Stand", 360);
        grid.Controls.Add(entries, 0, 1);
        details.Dock = DockStyle.Fill;
        details.ReadOnly = true;
        details.WordWrap = false;
        details.ScrollBars = ScrollBars.Both;
        grid.Controls.Add(details, 0, 2);
        grid.Controls.Add(status, 0, 3);
        Controls.Add(grid);

        sources.Items.AddRange(Engine.TelegramChannels.Cast<object>().ToArray());
        sources.SelectedIndex = 0;
        sources.SelectedIndexChanged += (_, _) => Fill();
        works.CheckedChanged += (_, _) => Fill();
        entries.SelectedIndexChanged += (_, _) =>
        {
            var item = Selection().FirstOrDefault();
            details.Text = item is null ? "" : string.Join(Environment.NewLine,
                item.Post, item.Password is null ? "" : (I18n.Get("Password according to the post:", "07128683f358") + " ") + item.Password,
                item.Data is null || item.Data.StartsWith("base64:", StringComparison.Ordinal) ? item.DirectUrl ?? "" : item.Data);
        };
        refresh.Click += async (_, _) => await Run(() => Refresh(Channel));
        refreshAll.Click += async (_, _) => await Run(() => Refresh(null));
        import.Click += async (_, _) => await Run(async () =>
        {
            var result = await engine.ImportTelegramCaptures(Channel, Selection().Select(item => item.Id).ToArray(), lifetime.Token);
            return $"{result.Added} Imported · {result.Duplicates} vorhanden" +
                (result.Errors.Count == 0 ? "" : " · " + result.Errors[0]);
        });
        probe.Click += async (_, _) => await Run(async () =>
        {
            await engine.CheckTelegramCaptures(Channel, Selection().Select(item => item.Id).ToArray(), lifetime.Token);
            return I18n.Get("Works requires two successful exams with at least 48 hours apart.", "0145a736222a");
        });
        save.Click += (_, _) => Save();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
        Fill();

        async Task<string> Refresh(TelegramChannel? channel)
        {
            var results = await engine.RefreshTelegramChannels(channel, force: true, lifetime.Token);
            var issues = results.Where(result => result.Issue is not null).ToArray();
            return issues.Length == 0 ? $"{results.Length} Sources updated." :
                $"{results.Length - issues.Length}/{results.Length} Sources updated. {issues[0].Source}: {issues[0].Issue}";
        }

        async Task Run(Func<Task<string>> action)
        {
            if (!actions.Enabled) return;
            actions.Enabled = false;
            status.Text = I18n.Get("Procedure is ongoing …", "500ed9b0aac3");
            try
            {
                string result = await action();
                if (!IsDisposed) { Fill(); status.Text = result; }
            }
            catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) actions.Enabled = true; }
        }
    }

    private TelegramChannel Channel => (TelegramChannel)sources.SelectedItem!;
    private TelegramCapture[] Selection() => entries.SelectedItems.Cast<ListViewItem>()
        .Select(item => item.Tag).OfType<TelegramCapture>().ToArray();

    private void Fill()
    {
        entries.BeginUpdate();
        try
        {
            entries.Items.Clear();
            details.Clear();
            var snapshot = engine.ReadTelegramCache(Channel);
            var visible = snapshot.Items.Where(item => item.Kind != "Telegram-Proxy" && (!works.Checked || item.Works));
            entries.Items.AddRange(visible.Select(item => new ListViewItem(
                [item.PostedAt.ToLocalTime().ToString("g"), item.Kind, item.Name,
                    item.Works ? $"Works · Next exam {(item.NextReview ?? item.LastVerified?.AddHours(72))?.ToLocalTime():g}" :
                    item.Data is null ? I18n.Get("Opening of original contribution", "4eebe508cefa") :
                    item.Data.StartsWith("base64:", StringComparison.Ordinal) ? "Original file · NPV client" :
                    item.LastVerified is not null ? I18n.Get("Tested · Re-test pending", "59a9a31b2293") : I18n.Get("In the cache", "a91be663760b")])
                { Tag = item }).ToArray());
            status.Text = snapshot.UpdatedAt is { } stamp ? $"{entries.Items.Count} {I18n.Get("Entries · Status", "82ec29b2cb53")} {stamp.ToLocalTime():g}"
                : I18n.Get("There is no public access to this channel.", "afbfa60c4e16");
        }
        catch (Exception error) when (error is IOException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        { status.Text = I18n.Display(error.Message); }
        finally { entries.EndUpdate(); }
    }

    private void Save()
    {
        if (Selection().FirstOrDefault() is not { } item) return;
        var name = item.Data is null ? "telegram-beitrag.txt" : Path.GetFileName(item.Name);
        using var save = new SaveFileDialog { FileName = name, Filter = "File|*.*", DefaultExt = Path.GetExtension(name).TrimStart('.') };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (item.Data?.StartsWith("base64:", StringComparison.Ordinal) == true)
                File.WriteAllBytes(save.FileName, Convert.FromBase64String(item.Data[7..]));
            else
                File.WriteAllText(save.FileName, item.Data ?? item.Post +
                    (item.Password is null ? "" : Environment.NewLine + "Password according to the post: " + item.Password));
            status.Text = I18n.Get("Saved.", "7f0867944b56");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        { status.Text = I18n.Display(error.Message); }
    }
}
