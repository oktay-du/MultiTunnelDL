using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed partial class DeliveryWindow
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, AccessibleName = I18n.Get("Chat Areas and Shares", "6be94c420466") };
    private readonly ComboBox communityMode = new() { Width = 245, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = I18n.Get("Public grouping or local spare space", "a3c1703b1f8c") };
    private readonly Button communitySend = MainWindow.Button(I18n.Get("Send", "079bef4e232f"));
    private readonly Button roomSend = MainWindow.Button(I18n.Get("Send only here", "d0af6444f0dc"));
    private readonly Button home = MainWindow.Button(I18n.Get("As a launching room", "6e6d82f2febd"));
    private readonly TextBox singleInput = MainWindow.Editor("");
    private readonly ListView singleChat = Table((I18n.Get("Time", "74f24931f4dc"),78),(I18n.Get("Network", "e44dfb1f2b54"),96),(I18n.Get("Consignor", "fec03f06ea3f"),150),(I18n.Get("Message", "53367bc65275"),460),(I18n.Get("Notification", "6a7a31479443"),210));
    private readonly Label roomDetail = MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private readonly Dictionary<string,string> drafts = [];
    private string? lastRoom;
    private string? lastSession;
    private bool selectedHome;
    private string? CurrentRoom => (room.SelectedItem as ViewRoom)?.Id;

    private TabPage NetworkPage(Button biglyChat)
    {
        var actions = MainWindow.Toolbar();
        actions.WrapContents = true;
        var open = MainWindow.Button(I18n.Get("Opening a room …", "cfc33c4992ba"));
        open.Click += (_,_) =>
        {
            if (CurrentRoom is "ares" or "winmx")
            {
                using var legacy = new LegacyRoomWindow(engine,null,CurrentRoom == "ares");
                legacy.ShowDialog(this);
            }
            else tabs.SelectedIndex = 4;
        };
        home.Click += (_,_) => Work(() =>
        {
            if (CurrentRoom is not {} id) throw new IOException(I18n.Get("First, choose a public space.", "039c9846168c"));
            engine.SelectCommunityHome(engine.CommunityHome == id ? null : id);
            return Task.CompletedTask;
        });
        roomDetail.MaximumSize = new(900,0);
        actions.Controls.AddRange([room, home, open, biglyChat, roomDetail]);
        actions.SetFlowBreak(biglyChat,true);
        singleInput.Width = 490;
        singleInput.MaxLength = 280;
        singleInput.AccessibleName = I18n.Get("Message in the selected room", "e5606400fbce");
        singleInput.PlaceholderText = I18n.Get("Message only to this room", "033fe3b77add");
        singleInput.KeyDown += (_,e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (e.KeyData==Keys.Enter && roomSend.Enabled) SendSingle();
        };
        roomSend.Click += (_,_) => SendSingle();
        var compose = MainWindow.Toolbar();
        compose.Controls.AddRange([singleInput, roomSend]);
        singleChat.AccessibleName = I18n.Get("News in the selected room", "e76bda87a6e4");
        return Page(I18n.Get("Net spaces", "d506f09a38e7"),actions,singleChat,compose);
    }

    private void ChangeRoom()
    {
        if (lastRoom != null) drafts[lastRoom] = singleInput.Text;
        lastRoom = CurrentRoom;
        lastSession = null;
        singleInput.Text = lastRoom == null ? "" : drafts.GetValueOrDefault(lastRoom, "");
        singleInput.ClearUndo();
    }

    private void SendSingle() => Work(() =>
    {
        OfflineTestGuard.RequireLive("Raumnachricht");
        if (CurrentRoom == null || CurrentRoom != lastRoom) throw new IOException(I18n.Get("Select the room again.", "77024402dcd2"));
        if (CurrentRoom == "winmx" && lastSession != null) engine.QueueWinMxChat(lastSession, singleInput.Text);
        else if (CurrentRoom == "ares" && lastSession != null) engine.QueueAresChat(lastSession, singleInput.Text);
        else if (current.Any(t => t.Id == CurrentRoom && !IsFile(t) && t.Send))
            engine.QueueChatMessage(singleInput.Text, CurrentRoom);
        else throw new IOException(I18n.Get("The chosen room is not ready for broadcasting.", "58b1cb3bb247"));
        drafts.Remove(lastRoom);
        singleInput.Clear();
        return Task.CompletedTask;
    });

    private void RenderRooms(RelayMessage[] transcript, Func<RelayMessage,string> state)
    {
        string? preferred = engine.CommunityHome;
        var available = current.Where(t => !IsFile(t)).ToArray();
        ViewRoom[] choices = [..available.Select(t => new ViewRoom(t.Id,(preferred==t.Id ? "★ " : "")+t.Kind+" · "+t.Name)),
            new("winmx",I18n.Get("WinMX · own channel", "8c3d1a5b7f3c")), new("ares",I18n.Get("Ares · own space", "1cb168e12db9"))];
        if (!room.Items.Cast<ViewRoom>().SequenceEqual(choices))
        {
            string? selected = CurrentRoom ?? preferred;
            selectingRooms = true;
            try
            {
                room.Items.Clear();
                room.Items.AddRange(choices);
                room.SelectedIndex = Math.Max(0,Array.FindIndex(choices,c=>c.Id==selected));
            }
            finally { selectingRooms = false; }
            if (CurrentRoom != lastRoom) ChangeRoom();
            if (!selectedHome && preferred != null && preferred == CurrentRoom) tabs.SelectedIndex = 1;
            selectedHome = true;
        }
        home.Text = preferred != null && preferred == CurrentRoom ? I18n.Get("Resolving the starting space", "306807ffea07") : I18n.Get("As a launching room", "6e6d82f2febd");
        home.Enabled = available.Any(t => t.Id == CurrentRoom && t.Public);
        if (CurrentRoom is "winmx" or "ares")
        {
            bool ares = CurrentRoom == "ares";
            var legacy = ares ? engine.AresChatStatus() : engine.WinMxChatStatus();
            if (legacy.HasMore)
            {
                var tail = ares ? engine.AresChatStatus(Math.Max(0,legacy.LatestSequence-128)) :
                    engine.WinMxChatStatus(Math.Max(0,legacy.LatestSequence-128));
                if (tail.Id == legacy.Id) legacy = tail;
            }
            if (legacy.Id != lastSession)
            {
                lastSession = legacy.Id;
                singleInput.Clear();
                drafts.Remove(CurrentRoom);
            }
            singleInput.Enabled = roomSend.Enabled = legacy.Phase == "joined" && lastSession != null;
            singleInput.MaxLength = ares ? 200 : 512;
            var members = string.Join(", ",legacy.Participants.Take(10));
            roomDetail.Text = $"{legacy.Room ?? I18n.Get("No room", "95eb638806fb")} · {legacy.Detail} · {legacy.Nickname ?? "–"} · {legacy.Topic ?? I18n.Get("No subject", "376484deb251")}" +
                $" · {legacy.Participants.Length} Participants  {members}" +
                (legacy.Participants.Length > 10 ? " …" : "") + (" " + I18n.Get("· Separate from the composite", "d9a09b7a6a0a"));
            var history = legacy.Messages.Select(m => ($"{legacy.Id}/{m.Sequence}",
                new[] { m.At.ToLocalTime().ToString("HH:mm"), ares ? "Ares" : "WinMX", m.Sender, m.Text,
                    legacy.RecentDeliveries.FirstOrDefault(d => d.Id == m.DeliveryId)?.State ?? m.Kind }));
            Fill(singleChat,history,bottom:true);
            return;
        }

        var dest = available.FirstOrDefault(t => t.Id == CurrentRoom);
        singleInput.Enabled = roomSend.Enabled = dest?.Send == true;
        singleInput.MaxLength = 280;
        roomDetail.Text = dest == null ? I18n.Get("No room chosen.", "ec8e151f2587") :
            $"{dest.Room} · {dest.Status} · {dest.User} · " + (dest.Public ?
                I18n.Get("Public space. Entrances can appear in a composite.", "d759b93cee5a") :
                I18n.Get("No public federation. That's not an assurance of end-to-end encryption.", "6a96ab431130"));
        var visible = transcript.Where(m => dest != null && m.Kind is "chat" or "incoming" &&
            (m.Origin == dest.Id || m.Delivery.Any(d => d.Target == dest.Id))).TakeLast(320);
        Fill(singleChat,visible.Select(m => (m.Id,new[] { m.When.ToLocalTime().ToString("HH:mm"),m.Network,
            m.RelayAlias ?? m.Sender,m.Content,state(m) })),bottom:true);
    }

    private TabPage PrivatePage()
    {
        var page = new TabPage(I18n.Get("Private", "ca2bb5f431f0"));
        var section = new FlowLayoutPanel { Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,
            WrapContents=false,Padding=new(16) };
        var intro = MainWindow.MakeLabel(I18n.Get("Private Matrix conversation in your own client", "3700f5d6edde"),DesktopAppearance.Current.Text);
        var detail = MainWindow.MakeLabel(I18n.Get("MultiTunnelDL only passes the room ID to the Matrix registered app, where you can check encryption, devices and key recovery before writing, and the external client uses its own connection.", "ca7c075a3cc7"), DesktopAppearance.Current.Text);
        detail.MaximumSize = new(670,0);
        var reference = MainWindow.Editor("");
        reference.AccessibleName = I18n.Get("Matrix room ID for the external client", "4c574bd731b6");
        reference.PlaceholderText = I18n.Get("!room:example.org", "f2c96f2ae69a");
        reference.MaxLength = 255;
        reference.Width = 480;
        reference.Dock = DockStyle.None;
        var handoff = MainWindow.Button(I18n.Get("Opening the external space …", "1a94dbb0bc39"));
        var status = MainWindow.MakeLabel(I18n.Get("The room ID is not stored in the chat history.", "618a94af3507"), DesktopAppearance.Current.Muted);
        DesktopAccess.Identify(reference,"chatPrivateRoom",I18n.Get("Matrix room ID for the external client", "4c574bd731b6"));
        DesktopAccess.Identify(handoff,"chatHandoff",I18n.Get("Opening the external space", "21e006048aa7"));
        DesktopAccess.Status(status,"chatPrivateStatus",I18n.Get("Matrix transfer", "783009355007"));
        handoff.Click += (_,_) =>
        {
            try
            {
                OfflineTestGuard.RequireLive(I18n.Get("External matrix client", "4d025db45e55"));
                var link = Engine.PrivateMatrixLink(reference.Text);
                if (MessageBox.Show(this,I18n.Get("Pass this room ID to your registered Matrix app?", "4077fbebac8f") + Environment.NewLine + reference.Text.Trim(),
                    "Opening an external client",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                using var launched = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                reference.Clear();
                status.Text = I18n.Get("Please check in the matrix client.", "f54ea2a9a9f4");
            }
            catch (FormatException error) { status.Text = I18n.Display(error.Message); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            { status.Text = I18n.Get("No transfer possible. Open the room directly in the matrix client.", "a4dfa0f94d98"); }
        };
        section.Controls.AddRange([intro,detail,reference,handoff,status]);
        page.Controls.Add(section);
        return page;
    }
}
