using MultiTunnelDL.Core;

internal sealed partial class DeliveryWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 900 };
    private readonly ComboBox room = new() { Width = 218, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox inputFilter = new() { Width = 152, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button sendTargets = MainWindow.Button("Sendeziele ▾");
    private readonly Button fileTargets = MainWindow.Button("Dateiziele ▾");
    private readonly Button run = MainWindow.Button(I18n.Get("Connect", "0eefbbbcecf6"));
    private readonly TextBox input = MainWindow.Editor("");
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private readonly ListView chat = Table((I18n.Get("Time", "74f24931f4dc"), 82), (I18n.Get("Source", "0378894a522e"), 92), ("Name", 148), (I18n.Get("Message", "53367bc65275"), 525), (I18n.Get("Notification", "6a7a31479443"), 250));
    private readonly ListView files = Table((I18n.Get("File", "e9028a569297"), 350), (I18n.Get("Objectives and delivery", "6e5b53adaee7"), 630));
    private readonly ListView targets = Table((I18n.Get("Destination", "f487ce396018"), 178), (I18n.Get("Network", "e44dfb1f2b54"), 105), (I18n.Get("Space", "d2fc5e58e7ce"), 180), (I18n.Get("Connection", "036781f17340"), 245), ("Status", 255));
    private readonly ToolTip tips = new();
    private RelayTargetView[] current = [];
    private string[]? sessionChat;
    private string[]? sessionFiles;
    private bool selectingRooms;
    private bool working;

    internal DeliveryWindow(Engine engine)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("Chat and sharing", "998ccab2915c"), new Size(1110, 665));
        MinimumSize = new Size(480, 350);
        FormBorderStyle=FormBorderStyle.Sizable;
        engine.EnsureFileDeliveryTargets();
        var top = MainWindow.Toolbar();
        top.WrapContents = true;
        top.Controls.Add(run);
        run.Click += (_, _) => Work(() =>
        {
            if(!engine.DeliveryRunning())OfflineTestGuard.RequireLive(I18n.Get("Chat delivery", "afbd181453eb"));
            engine.SetDeliveryRunning(!engine.DeliveryRunning());
            return Task.CompletedTask;
        });

        var chatActions = MainWindow.Toolbar();
        chatActions.WrapContents = true;
        communityMode.Items.AddRange([I18n.Get("Public grouping", "3508937aa689"), I18n.Get("Locally only · replacement room", "6d13d0a9dd32")]);
        communityMode.SelectedIndex = engine.DeliveryTargets().Any(t => !IsFile(t) && t.Public) ? 0 : 1;
        chatActions.Controls.AddRange([communityMode, inputFilter, sendTargets]);
        var biglyChat = MainWindow.Button("BiglyBT-Chat …");
        biglyChat.Click += (_, _) =>
        {
            using var window = new BiglyBtChatWindow();
            window.ShowDialog(this);
        };

        room.AccessibleName = I18n.Get("Conversation or individual target network", "c68f5f58714e");
        inputFilter.AccessibleName = I18n.Get("Indicated origin", "49463eff4782");
        tips.SetToolTip(inputFilter, I18n.Get("Filter incoming messages in this view, and receive permanently per connection is under Targets.", "a96919fdf75d"));
        room.SelectedIndexChanged += (_, _) => { if (!selectingRooms) { ChangeRoom(); RefreshViews(); } };
        communityMode.SelectedIndexChanged += (_, _) =>
        {
            SwapCommunityDraft();
            RefreshViews();
        };
        inputFilter.SelectedIndexChanged += (_, _) => RefreshViews();
        sendTargets.Click += (_, _) => SelectTargets(sendTargets, file: false);
        input.Width = 515;
        input.MaxLength = 280;
        input.PlaceholderText = I18n.Get("Message", "53367bc65275");
        var send = communitySend;
        var compose = MainWindow.Toolbar();
        compose.Controls.AddRange([input, send]);
        send.Click += (_, _) => Send();
        input.KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            if(args.KeyData==Keys.Enter && communitySend.Enabled)Send();
        };
        var fileActions = MainWindow.Toolbar();
        fileActions.Controls.Add(fileTargets);
        fileTargets.Click += (_, _) => SelectTargets(fileTargets, file: true);
        Add(fileActions, I18n.Get("Publication of the file …", "9b69970dd17d"), async () =>
        {
            using var picker = new OpenFileDialog { CheckFileExists = true };
            if (picker.ShowDialog(this) == DialogResult.OK) await QueueFile(picker.FileName);
        });
        Add(fileActions, I18n.Get("End of release", "5fe2681d3307"), () =>
        {
            if (files.SelectedItems.Count == 1 && files.SelectedItems[0].Tag is string id) engine.CancelFilePublication(id);
            return Task.CompletedTask;
        });
        var manage = MainWindow.Toolbar();
        Add(manage, I18n.Get("Adding the goal …", "4a358c548e5a"), () => Edit(null));
        Add(manage, I18n.Get("Working on the goal …", "2fdef8c99e9e"), () => Edit(Selected()));
        Add(manage, I18n.Get("Remove the target", "bef77572b987"), () =>
        {
            if (Selected() is { } t && MessageBox.Show(this, $"{I18n.Get("Connection", "036781f17340")} {t.Name} {I18n.Get("Remove their open goals?", "0e9014a7d1a3")}",
                "Remove the target", MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) == DialogResult.Yes) engine.RemoveDeliveryTarget(t.Id);
            return Task.CompletedTask;
        });
        tabs.TabPages.Add(Page("Community", chatActions, chat, compose));
        tabs.TabPages.Add(NetworkPage(biglyChat));
        tabs.TabPages.Add(PrivatePage());
        tabs.SelectedIndexChanged += (_, _) => status.Text = "";
        tabs.TabPages.Add(Page(I18n.Get("Files", "09cce161bf4c"), fileActions, files));
        tabs.TabPages.Add(Page(I18n.Get("Destinations and routes", "a4c43875a0b3"), manage, targets));

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new(9) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(tabs, 0, 1);
        layout.Controls.Add(status, 0, 2);
        Controls.Add(layout);
        inputFilter.Items.AddRange([I18n.Get("All sources", "755f2a2054a7"), "MTDL", "IRC", "OpenNap", "Matrix"]);
        inputFilter.SelectedIndex = 0;
        ConfigureChatAccess(layout,top);
        timer.Tick += (_, _) => {if(!pauseView.Checked)RefreshViews();};
        timer.Start();
        RefreshViews();
    }

    internal Task QueueFile(string path) => WorkAsync(async () =>
    {
        await engine.QueueFilePublication(path, sessionFiles, lifetime.Token);
        status.Text = I18n.Get("File in the delivery queue.", "bf79ec84e26c");
    });

    private void Send() => Work(() =>
    {
        if (communityMode.SelectedIndex == 1)
        {
            engine.SaveLocalCommunityNote(input.Text);
            status.Text=I18n.Get("Note saved only in this profile.", "1ed3f84b23e9");
        }
        else if (communityMode.SelectedIndex == 0)
        {
            var targets = current.Where(t => !IsFile(t) && t.Send && t.Public &&
                (sessionChat == null || sessionChat.Contains(t.Id))).Select(t => t.Id).ToArray();
            if (targets.Length == 0) throw new IOException(I18n.Get("First select a public broadcast destination.", "9c1d50828a8a"));
            OfflineTestGuard.RequireLive(I18n.Get("Public message", "1eb1cdac4777"));
            engine.QueueChatMessage(input.Text, null, targets);
            status.Text=$"{I18n.Get("Public message for", "78761b707329")} {targets.Length} {I18n.Get("targets included.", "e1ec71e0406b")}";
        }
        else return Task.CompletedTask;
        input.Clear();
        input.ClearUndo();
        communityDrafts[communityMode.SelectedIndex]="";
        return Task.CompletedTask;
    });

    private sealed record ViewRoom(string Id, string Caption) { public override string ToString() => Caption; }

    private void RefreshViews()
    {
        current = engine.DeliveryTargets();
        bool local = communityMode.SelectedIndex == 1;
        sendTargets.Enabled = !local;
        inputFilter.Enabled = !local;
        int destinations = current.Count(t => !IsFile(t) && t.Public && t.Send &&
            (sessionChat == null || sessionChat.Contains(t.Id)));
        communitySend.Text = local ? I18n.Get("Only store locally", "8622370865f5") : $"{I18n.Get("Send publicly (", "daa58b7719b3")}{destinations})";
        communitySend.Enabled = input.Enabled = local || destinations > 0;
        input.AccessibleName = input.PlaceholderText = local ? I18n.Get("Note in the local profile", "287152b619c8") : I18n.Get("Public message", "1eb1cdac4777");
        run.Text = engine.DeliveryRunning() ? I18n.Get("Service pause", "3d2d703a0a58") : I18n.Get("Settlement of the service", "638e8bfc475a");
        run.AccessibleName=run.Text;
        communitySend.AccessibleName=communitySend.Text;
        if(!local && destinations==0)input.AccessibleDescription=I18n.Get("No public broadcasting destination selected.", "43a0e3ebcf62");
        else input.AccessibleDescription=local?I18n.Get("Entering saves this note only locally.", "184d6ca2bc58"):$"{I18n.Get("Enter sends to", "124093ba04bc")} {destinations} {I18n.Get("public objectives.", "3c4e9d7366a1")}";
        var names = current.ToDictionary(t => t.Id, t => t.Name);
        var configurations = engine.DeliveryRoutes().ToDictionary(t => t.Id, t => t.Name);
        string State(RelayMessage msg) => string.Join(" · ", msg.Delivery.Select(d =>
            names.GetValueOrDefault(d.Target, d.Target) + " " + d.State));
        var transcript = engine.DeliveryMessages();
        string? filter = inputFilter.SelectedItem as string;
        RenderRooms(transcript, State);
        var visible = transcript.Where(m => local ? m.Kind == "local-note" :
            m.Kind is "incoming" or "chat" && m.Public &&
            (filter is null or "All sources" || filter == m.Network)).TakeLast(320);
        Fill(chat, visible.Select(m => (m.Id, new[] { m.When.ToLocalTime().ToString("HH:mm"), m.Network, m.RelayAlias ?? m.Sender, m.Content, State(m) })), bottom: true);
        Fill(files, transcript.Where(m => m.Kind == "file").Select(m => (m.Id, new[]
        {
            Path.GetFileName(m.Content), m.Delivery.Length == 0 ? "Wait for an activated file destination" : State(m)
        })));
        Fill(targets, current.Select(t => (t.Id, new[]
        {
            t.Name, Kind(t.Kind), t.Room, configurations.GetValueOrDefault(t.Route, t.Route), t.Status
        })));
    }

    private ContextMenuStrip? targetMenu;
    private void SelectTargets(Control anchor, bool file)
    {
        var menu = new OneShotMenu { Renderer = new AppearanceMenuRenderer() };
        string label = file ? "Dateiziele" : "Sendeziele";
        string[]? session = file ? sessionFiles : sessionChat;
        var applicable = current.Where(t => t.Send && (file ? IsFile(t) : !IsFile(t) && t.Public)).ToArray();
        menu.Items.Add(I18n.Get("All activated targets", "8542d942543b"), null, (_, _) =>
        {
            if (file) sessionFiles = null;
            else sessionChat = null;
            status.Text = $"{I18n.Get("All activated", "e02dad6db8cc")} {label} {I18n.Get("selected for this meeting.", "d698642cb8df")}";
        });
        foreach (var target in applicable)
        {
            var choice = new ToolStripMenuItem(target.Name) { Checked = session is null || session.Contains(target.Id) };
            choice.Click += (_, _) =>
            {
                var values = (file ? sessionFiles : sessionChat) ?? applicable.Select(t => t.Id).ToArray();
                values = values.Contains(target.Id) ? values.Where(id => id != target.Id).ToArray() : [.. values, target.Id];
                if (file) sessionFiles = values;
                else sessionChat = values;
                status.Text = $"{values.Length} {label} {I18n.Get("selected for this meeting.", "d698642cb8df")}";
            };
            menu.Items.Add(choice);
        }
        menu.AccessibleName=label+(" " + I18n.Get("For this meeting", "5db8a598952d"));
        if(applicable.Length==0)
        {
            menu.Items[0].Enabled=false;
            menu.Items.Add(I18n.Get("No activated targets", "1f78ea883ef2")).Enabled=false;
        }
        targetMenu?.Close();
        targetMenu=menu;
        menu.Closed+=(_,_)=>{
            if(ReferenceEquals(targetMenu,menu))targetMenu=null;
            if(!IsDisposed && anchor.CanFocus)anchor.Focus();
        };
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private RelayTargetView? Selected() => targets.SelectedItems.Count == 1 && targets.SelectedItems[0].Tag is string key
        ? current.FirstOrDefault(t => t.Id == key) : null;

    private Task Edit(RelayTargetView? saved)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Destination and route", "512e4143218e"), new Size(690, 538));
        var grid = ServicesWindow.Grid(dialog, 11);
        var kind = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        string[] kinds = ["Matrix", "IRC", "OpenNap", "file-opennap", "file-torrent", "file-matrix"];
        foreach (string item in kinds) kind.Items.Add(Kind(item));
        kind.SelectedIndex = Math.Max(0, Array.IndexOf(kinds, saved?.Kind));
        kind.Enabled = saved is null;
        var name = Box(saved?.Name);
        var address = Box(saved?.Address);
        var roomName = Box(saved?.Room);
        var user = Box(saved?.User);
        var secret = Box(null);
        secret.UseSystemPasswordChar = true;
        secret.PlaceholderText = saved?.HasSecret == true ? I18n.Get("Empty leaves the stored access", "8e7cd6197a4e") : I18n.Get("Matrix token or OpenNap access code", "2fcd8b2acdbe");
        var tls = Box(saved?.TlsName);
        tls.PlaceholderText = I18n.Get("DNS name for IRC/OpenNap-TLS", "5ba1ad5c9f2c");
        var routes = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(RouteServiceChoice.Name), ValueMember = nameof(RouteServiceChoice.Id), DataSource = engine.DeliveryRoutes() };
        routes.SelectedValue = saved?.Route ?? "";
        var flags = MainWindow.Toolbar();
        var publicRoom = new CheckBox { Text = I18n.Get("Publicly linking", "fdf0b89d524b"), Checked = saved?.Public ?? false, AutoSize = true };
        var receive = new CheckBox { Text = I18n.Get("Receive", "20f20868a0fe"), Checked = saved?.Receive ?? true, AutoSize = true };
        var send = new CheckBox { Text = I18n.Get("Send", "079bef4e232f"), Checked = saved?.Send ?? true, AutoSize = true };
        var pseudonym = new CheckBox { Text = "Pseudonym", Checked = saved?.Pseudonym ?? false, AutoSize = true };
        flags.Controls.AddRange([publicRoom, receive, send, pseudonym]);
        ServicesWindow.Row(grid, I18n.Get("Network", "e44dfb1f2b54"), kind, 0);
        ServicesWindow.Row(grid, "Anzeigename", name, 1);
        ServicesWindow.Row(grid, I18n.Get("IPv4:Port or HTTPS URL", "6dcdc6083ab7"), address, 2);
        ServicesWindow.Row(grid, I18n.Get("Channel or Matrix Room ID", "cf9e07fc8a9b"), roomName, 3);
        ServicesWindow.Row(grid, I18n.Get("Nickname or Matrix ID", "45005478113a"), user, 4);
        ServicesWindow.Row(grid, I18n.Get("Accessibility", "5184cdf332a9"), secret, 5);
        ServicesWindow.Row(grid, "TLS-Servername", tls, 6);
        ServicesWindow.Row(grid, I18n.Get("Assigned route", "22c610ed3bb9"), routes, 7);
        ServicesWindow.Row(grid, I18n.Get("Permissions", "036b749f6118"), flags, 8);
        var detail = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        ServicesWindow.Row(grid, "", detail, 9);
        kind.SelectedIndexChanged += (_, _) => Capabilities();
        Capabilities();
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"));
        save.Click += (_, _) =>
        {
            try
            {
                string protocol = kinds[kind.SelectedIndex];
                if (saved == null && publicRoom.Checked && protocol is "IRC" or "OpenNap" or "Matrix" &&
                    MessageBox.Show(dialog, "Messages from this room can be forwarded to other public spaces. Do you have the necessary rights and want to activate the public link?",
                        "Public link", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                engine.SaveDeliveryTarget(new(saved?.Id ?? "", name.Text, protocol, address.Text, roomName.Text, user.Text,
                    secret.Text, tls.Text, routes.SelectedValue as string ?? "", saved?.Public ?? (publicRoom.Checked && publicRoom.Enabled),
                    receive.Checked && receive.Enabled, send.Checked, pseudonym.Checked && pseudonym.Enabled));
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
            { MessageBox.Show(dialog, error.Message, I18n.Get("Connection", "036781f17340")); }
        };
        ServicesWindow.Actions(dialog, grid, save, 10);
        dialog.ShowDialog(this);
        return Task.CompletedTask;

        void Capabilities()
        {
            string protocol = kinds[kind.SelectedIndex];
            bool localFile = protocol is "file-opennap" or "file-torrent";
            address.Enabled = roomName.Enabled = user.Enabled = secret.Enabled = !localFile;
            tls.Enabled = protocol is "IRC" or "OpenNap";
            routes.Enabled = protocol != "file-opennap";
            publicRoom.Enabled = !localFile;
            pseudonym.Enabled = receive.Enabled = !protocol.StartsWith("file-", StringComparison.Ordinal);
            if (saved is not null)
            {
                address.ReadOnly = roomName.ReadOnly = user.ReadOnly = true;
                publicRoom.Enabled = false;
                // Changing room visibility would change the original delivery scope.
                publicRoom.Checked = saved.Public;
            }
            detail.Text = protocol switch
            {
                "Matrix" => I18n.Get("Connect to the token of a joined Matrix account.", "fcb2f191c0e4"),
                "file-matrix" => I18n.Get("Files are published as a matrix attachment.", "7b9a7897cf56"),
                "file-opennap" => I18n.Get("Wait for your own OpenNap server if necessary.", "cc065053ed44"),
                "file-torrent" => I18n.Get("Wait for the chosen protected torrent route.", "02159e0eb504"),
                _ => I18n.Get("Public linking forwards messages to other activated public spaces.", "d44ebf81e7bd")
            };
        }

        static TextBox Box(string? value) { var box = MainWindow.Editor(value ?? ""); box.Dock = DockStyle.Fill; return box; }
    }

    private static bool IsFile(RelayTargetView item) => item.Kind.StartsWith("file-", StringComparison.Ordinal);
    private static string Kind(string protocol) => protocol switch
    {
        "file-opennap" => I18n.Get("OpenNap files", "6819d7fbe710"), "file-torrent" => "BitTorrent", "file-matrix" => I18n.Get("Matrix files", "1fc2f42561c0"), _ => protocol
    };

    private static TabPage Page(string name, Control actions, Control center, Control? bottom = null)
    {
        var page = new TabPage(name);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new(5) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(actions, 0, 0);
        layout.Controls.Add(center, 0, 1);
        if (bottom is not null) layout.Controls.Add(bottom, 0, 2);
        page.Controls.Add(layout);
        return page;
    }

    private static ListView Table(params (string Name, int Width)[] columns)
    {
        var result = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false,
            MultiSelect = false, BackColor = DesktopAppearance.Current.Canvas, ForeColor = DesktopAppearance.Current.Text };
        foreach (var column in columns) result.Columns.Add(column.Name, column.Width);
        return result;
    }

    private static void Fill(ListView list, IEnumerable<(string Id, string[] Cells)> items, bool bottom = false)
    {
        var rows = items.ToArray();
        if (rows.Length == list.Items.Count && rows.Select((row, index) => list.Items[index].Tag as string == row.Id &&
            list.Items[index].SubItems.Cast<ListViewItem.ListViewSubItem>().Select(cell => cell.Text).SequenceEqual(row.Cells)).All(match => match))
            return;
        var top=list.IsHandleCreated && list.Items.Count>0?list.TopItem?.Tag as string:null;
        string? selected = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as string : null;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var row in rows)
            {
                var item = new ListViewItem(row.Cells) { Tag = row.Id };
                list.Items.Add(item);
                if (row.Id == selected) item.Selected = item.Focused = true;
            }
        }
        finally { list.EndUpdate(); }
        if(list.Items.Count==0)return;
        if(bottom && selected is null && !list.Focused)list.EnsureVisible(list.Items.Count-1);
        else if(top!=null && list.Items.Cast<ListViewItem>().FirstOrDefault(i=>i.Tag as string==top) is {} first)
            list.TopItem=first;
    }

    private void Add(Control host, string title, Func<Task> action)
    {
        var button = MainWindow.Button(title);
        host.Controls.Add(button);
        button.Click += (_, _) => Work(action);
    }

    private async void Work(Func<Task> action) => await WorkAsync(action);

    private async Task WorkAsync(Func<Task> action)
    {
        if (working) return;
        working = true;
        try { await action(); if (!IsDisposed) RefreshViews(); }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
        { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        finally { working = false; }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        base.OnFormClosing(args);
        if (!args.Cancel) { timer.Stop(); lifetime.Cancel(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { targetMenu?.Dispose(); timer.Dispose(); lifetime.Dispose(); tips.Dispose(); }
        base.Dispose(disposing);
    }
}
