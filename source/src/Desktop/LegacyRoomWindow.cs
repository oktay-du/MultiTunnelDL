using MultiTunnelDL.Core;

internal sealed class LegacyRoomWindow : Form
{
    private readonly Func<LegacyRoomSnapshot> status;
    private readonly Func<string, LegacyRoomSnapshot> joinRoom;
    private readonly Func<string, string, LegacyRoomDelivery> sendMessage;
    private string? lastDelivery;
    private readonly Func<string, Task<LegacyRoomSnapshot>> leaveRoom;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 750 };
    private readonly TextBox room = MainWindow.Editor("");
    private readonly TextBox message = MainWindow.Editor("");
    private readonly TextBox conversation = MainWindow.Editor("");
    private readonly ListBox participants = new();
    private readonly Button join = MainWindow.Button(I18n.Get("Accession", "82a93e81d139"), true);
    private readonly Button leave = MainWindow.Button(I18n.Get("Leave", "a22c31f6e3e3"));
    private readonly Button send = MainWindow.Button(I18n.Get("Send", "079bef4e232f"));
    private readonly Label topic = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private readonly Label detail = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
    private string? ownedSession;
    private string? displayedSession;
    private long lastSequence = -1;
    private string[] displayedParticipants = [];
    private bool closing;

    internal LegacyRoomWindow(Engine engine, string? selected, bool ares = false)
    {
        status = ares ? () => engine.AresChatStatus() : () => engine.WinMxChatStatus();
        joinRoom = ares ? engine.JoinAresChat : engine.JoinWinMxChat;
        sendMessage = ares ? (id, text) => engine.QueueAresChat(id, text) : (id, text) => engine.QueueWinMxChat(id, text);
        leaveRoom = ares ? engine.LeaveAresChat : engine.LeaveWinMxChat;
        ServicesWindow.Style(this, ares ? "Ares-Chat" : "WinMX-Chat", new Size(790, 510));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(560, 330);
        room.Text = selected ?? "";
        room.AccessibleName = ares ? "Ares-Raumlink" : I18n.Get("Full WPN channel name", "abc478dbea0d");
        room.PlaceholderText = ares ? I18n.Get("Insert Ares room link", "0236c8b36335") : I18n.Get("Full channel name with address identifier", "08d9ae062ed9");
        room.MaxLength = ares ? 16384 : 180;
        room.Dock = DockStyle.Fill;
        message.AccessibleName = I18n.Get("Public message", "1eb1cdac4777");
        message.PlaceholderText = I18n.Get("Public message", "1eb1cdac4777");
        message.MaxLength = ares ? 200 : 512;
        message.Dock = DockStyle.Fill;
        conversation.Multiline = true;
        conversation.ReadOnly = true;
        conversation.ScrollBars = ScrollBars.Vertical;
        conversation.Dock = DockStyle.Fill;
        conversation.AccessibleName = "Kanalnachrichten";
        participants.AccessibleName = I18n.Get("Participants", "41573dcb0b6a");
        participants.Dock = DockStyle.Fill;
        participants.IntegralHeight = false;
        topic.AutoEllipsis = true;
        topic.Dock = DockStyle.Fill;
        topic.Height = 26;
        topic.AccessibleName = "Kanalthema";
        detail.AutoEllipsis = true;
        detail.Dock = DockStyle.Fill;
        detail.Height = 26;
        detail.AccessibleName = I18n.Get("Connection status", "ba9ccd4194a9");

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 2, RowCount = 5 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.Absolute, 178));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 29));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 29));
        AddAcross(Fields(room, join, leave), 0);
        AddAcross(topic, 1);
        layout.Controls.Add(conversation, 0, 2);
        layout.Controls.Add(participants, 1, 2);
        AddAcross(Fields(message, send), 3);
        AddAcross(detail, 4);
        Controls.Add(layout);

        join.Click += (_, _) => Join();
        room.KeyDown += (_, e) => InvokeOnEnter(e, join);
        message.KeyDown += (_, e) => InvokeOnEnter(e, send);
        leave.Click += async (_, _) => await LeaveRoom(displayedSession);
        send.Click += (_, _) => Send();
        room.TextChanged += (_, _) => RenderActions(status());
        message.TextChanged += (_, _) => RenderActions(status());
        refresh.Tick += (_, _) => Render();
        Shown += (_, _) => { Render(); refresh.Start(); };
        FormClosing += CloseRoom;

        void AddAcross(Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
    }

    private void Join()
    {
        try
        {
            ownedSession = joinRoom(room.Text).Id;
            Render();
        }
        catch (Exception error) when (error is FormatException or IOException) { ShowError(error.Message); }
    }

    private async Task LeaveRoom(string? id)
    {
        if (id is null) return;
        try { await leaveRoom(id); }
        catch (Exception error) when (error is FormatException or IOException) { ShowError(error.Message); }
        if (!IsDisposed) Render();
    }

    private void Send()
    {
        if (status().Id is not string id || id != displayedSession) return;
        try
        {
            lastDelivery = sendMessage(id, message.Text).Id;
            message.Clear();
        }
        catch (Exception error) when (error is FormatException or IOException) { ShowError(error.Message); }
    }

    private void Render()
    {
        var state = status();
        if (state.Id != displayedSession || state.LastSequence != lastSequence)
        {
            conversation.Lines = state.Messages.Select(item =>
                item.Sender.Length == 0 ? item.Text :
                item.Kind == "action" ? $"{item.Sender} {item.Text}" : $"{item.Sender}: {item.Text}").ToArray();
            conversation.SelectionStart = conversation.TextLength;
            conversation.ScrollToCaret();
            displayedSession = state.Id;
            lastSequence = state.LastSequence;
        }
        if (!displayedParticipants.SequenceEqual(state.Participants))
        {
            participants.BeginUpdate();
            try
            {
                participants.Items.Clear();
                participants.Items.AddRange(state.Participants);
                displayedParticipants = state.Participants;
            }
            finally { participants.EndUpdate(); }
        }
        topic.Text = state.Topic ?? "";
        detail.Text = state.Room is null ? state.Detail : $"{state.Detail}  ·  {state.Room}  ·  {state.Participants.Length} {I18n.Get("Participants", "41573dcb0b6a")}";
        if (lastDelivery is { } id && state.RecentDeliveries.FirstOrDefault(item => item.Id == id) is { } sent)
            detail.Text += " · " + (sent.State switch
            {
                "queued" => I18n.Get("Message waiting", "cf082ee0b5e4"), "writing" => I18n.Get("Message is written", "1985a80a4bc0"), "written" => I18n.Get("Message written to the server", "bce12759623b"),
                "uncertain" => I18n.Get("Transmission unclear", "a4298f0c4a7b"), _ => I18n.Get("Message not sent", "3e09e3ea608a")
            });
        RenderActions(state);
    }

    private void RenderActions(LegacyRoomSnapshot state)
    {
        bool active = state.Phase is "connecting" or "joined" or "leaving";
        room.Enabled = !active && !closing;
        join.Enabled = room.Enabled && !string.IsNullOrWhiteSpace(room.Text);
        leave.Enabled = !closing && state.Phase is ("connecting" or "joined");
        message.Enabled = !closing && state.Phase == "joined";
        send.Enabled = message.Enabled && !string.IsNullOrWhiteSpace(message.Text);
    }

    private async void CloseRoom(object? sender, FormClosingEventArgs args)
    {
        var state = status();
        if (!closing && ownedSession is not null && state.Id == ownedSession &&
            state.Phase is ("connecting" or "joined" or "leaving"))
        {
            args.Cancel = true;
            closing = true;
            refresh.Stop();
            RenderActions(state);
            await LeaveRoom(ownedSession);
            if (!IsDisposed) Close();
            return;
        }
        refresh.Stop();
    }

    private void ShowError(string error) => MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

    private static void InvokeOnEnter(KeyEventArgs key, Button action)
    {
        if (key.KeyCode != Keys.Enter || !action.Enabled) return;
        key.SuppressKeyPress = true;
        action.PerformClick();
    }

    private static TableLayoutPanel Fields(Control editor, params Button[] actions)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = actions.Length + 1 };
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.Controls.Add(editor, 0, 0);
        for (int index = 0; index < actions.Length; index++)
        {
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            row.Controls.Add(actions[index], index + 1, 0);
        }
        return row;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) refresh.Dispose();
        base.Dispose(disposing);
    }
}
