using MultiTunnelDL.Core;

internal sealed class I2pSeedHistoryWindow : Form
{
    internal I2pSeedHistoryWindow(Engine engine, string? taskId = null)
    {
        ServicesWindow.Style(this, I18n.Get("I2P seeding course", "cdb7e19b8f53"), new Size(930, 530));
        MinimumSize = new Size(700, 350);
        FormBorderStyle = FormBorderStyle.Sizable;
        var layout = ServicesWindow.Grid(this, 3);
        layout.RowStyles[0] = new(SizeType.AutoSize);
        layout.RowStyles[1] = new(SizeType.Percent, 55);
        layout.RowStyles[2] = new(SizeType.Percent, 45);
        var toolbar = MainWindow.Toolbar();
        var refresh = MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        var origin = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 161, AccessibleName = I18n.Get("Origin of the seeding run", "61b5dd088cd9") };
        origin.Items.AddRange([I18n.Get("All origins", "6fd5ed23f7dd"), I18n.Get("Local files", "6f2acde9364f"), I18n.Get("Ready downloads", "acd8b0003f39")]);
        origin.SelectedIndex = 0;
        origin.Visible = taskId is null;
        var outcome = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, AccessibleName = I18n.Get("Result of the seeding run", "9faa2e47d454") };
        outcome.Items.AddRange([I18n.Get("All results", "bbfa55048496"), I18n.Get("Upload target achieved", "2637313438a8"), I18n.Get("Duration achieved", "791cec504940"), I18n.Get("Route changed", "e6d227f45a08"), "Failed", I18n.Get("Timeout", "fa5a417d68d3")]);
        outcome.SelectedIndex = 0;
        string?[] outcomes = [null, "ratio-reached", "duration-reached", "route-changed", "failed", "timed-out"];
        toolbar.Controls.AddRange([origin, outcome, refresh, status]);
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text, AccessibleName = I18n.Get("I2P seeding runs", "387901cfbf76") };
        foreach (var (name, width) in new[] { (I18n.Get("Contract", "60c8820ffaf3"), 245), (I18n.Get("End", "2ddcd606c872"), 140), (I18n.Get("Result", "cd8e22cf7439"), 280), ("Bytes", 90), ("Handshakes", 95) })
            list.Columns.Add(name, width);
        var detail = MainWindow.Editor("", multiline: true);
        detail.Dock = DockStyle.Fill;
        detail.ReadOnly = true;
        detail.ScrollBars = ScrollBars.Vertical;
        detail.AccessibleName = I18n.Get("Tracker, DHT and run identifier", "58e9df374030");
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(detail, 0, 2);
        layout.SetColumnSpan(toolbar, 2);
        layout.SetColumnSpan(list, 2);
        layout.SetColumnSpan(detail, 2);

        list.SelectedIndexChanged += (_, _) => ShowDetails();
        refresh.Click += (_, _) => LoadHistory();
        origin.SelectedIndexChanged += (_, _) => LoadHistory();
        outcome.SelectedIndexChanged += (_, _) => LoadHistory();
        LoadHistory();

        void LoadHistory()
        {
            string? selected = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Name : null;
            string? selectedOrigin = origin.SelectedIndex switch { 1 => "local", 2 => "download", _ => null };
            var page = engine.QueryI2pSeedHistory(new(taskId, Limit: 128, Origin: selectedOrigin, Outcome: outcomes[outcome.SelectedIndex]));
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var item in page.Items)
                    list.Items.Add(new ListViewItem([item.Name, item.Run.FinishedAt.ToLocalTime().ToString("g"),
                        item.Run.Detail, item.Run.Uploaded.ToString("N0"), item.Run.ConfirmedHandshakes.ToString("N0")])
                        { Name = item.Id, Tag = item });
                if (selected is not null && list.Items[selected] is { } previous) previous.Selected = true;
                else if (list.Items.Count > 0) list.Items[0].Selected = true;
            }
            finally { list.EndUpdate(); }
            status.Text = page.Total == 0 ? I18n.Get("No completed I2P seeding runs", "3e5dd5e1a665") : $"{page.Items.Length} von {page.Total} {I18n.Get("Runs", "f96790cecfa7")}";
            if (page.HistoryWriteFailed) status.Text += (" " + I18n.Get("· Last receipt could not be stored", "4a5deb50169d"));
            ShowDetails();
        }

        void ShowDetails()
        {
            if (list.SelectedItems.Count == 0 || list.SelectedItems[0].Tag is not I2pSeedHistoryEntry item)
            { detail.Clear(); return; }
            var run = item.Run;
            var rows = new List<string> { $"Runway {item.Id} · Mission {item.TaskId}",
                $"Start {run.StartedAt.ToLocalTime():g} · End of {run.FinishedAt.ToLocalTime():g}" };
            if (run.LocalVerification is { } proof)
            {
                string checkedState = proof.Outcome switch { "verified" => I18n.Get("Confirmed", "61794f0a3e3a"), "cancelled" => "Canceled", _ => "Failed" };
                rows.Add($"{I18n.Get("Local testing ·", "83fe57585301")} {checkedState} · {proof.CheckedPieces:N0}/{proof.TotalPieces:N0} {I18n.Get("pieces ·", "9a3705393a04")} {proof.CheckedPieceBytes:N0} Byte");
                rows.Add($"Infohash {proof.InfoHash} · Torrent SHA-256 {proof.MetainfoSha256}");
            }
            if (run.Transport is { } transport)
                rows.Add($"SAM {transport.Version} · TCP {transport.SamPort}" +
                    (transport.SamUdpPort is int udp ? $" · UDP {udp} Confirmed" : "") +
                    $" {I18n.Get("· Session open", "c38958e899a9")} {transport.At.ToLocalTime():G}");
            if (run.ListeningSince is { } listening) rows.Add($"{I18n.Get("Reception open to", "ed430a284860")} {listening.ToLocalTime():G}");
            if (run.DurationLimitMinutes is int minutes) rows.Add($"{I18n.Get("Duration", "668cbe316167")} {minutes:N0} {I18n.Get("Minutes", "135cc4d303fb")}");
            if (run.UploadTargetBytes is long target) rows.Add($"{I18n.Get("Upload target", "4db9b7f827dc")} {target:N0} Bytes");
            if (run.SamPort is int port) rows.Add($"{I18n.Get("Local SAM port", "2157a062c1bc")} {port}");
            if (run.Destination is { } destination) rows.Add($"I2P-Destination {destination}");
            if (run.PeerExchange is { } pex)
                rows.Add($"{I18n.Get("I2P-PEX · up to", "0e1fa4e0ec7f")} {pex.PeakNegotiatedPeers:N0} {I18n.Get("Confirmed peers ·", "922125304ab5")} {pex.ReceivedLists:N0} {I18n.Get("received and", "6e2d26fdb70b")} " +
                    $"{pex.SentLists:N0} {I18n.Get("Sent lists ·", "344505756641")} {pex.DiscoveredPeers:N0} {I18n.Get("Received objectives", "1022e895aa89")}");
            foreach (var tracker in run.Trackers)
                rows.Add($"{tracker.Host}" + (tracker.TrackerIndex is int index ? $" · Tracker {index}" : "") +
                    $" · {tracker.ConfirmedAnnouncements}/{tracker.AnnounceAttempts} Confirmed messages" +
                    (tracker.Code == "cancelled" ? (" " + I18n.Get("· Last attempt canceled", "402daf33e09f")) : "") +
                    (tracker.HttpStatus is int statusCode ? $" · HTTP {statusCode}" : "") +
                    (tracker.ServerRetryAt is { } retry ? $" · Server wait until {retry.ToLocalTime():g}" : "") +
                    (tracker.StopCode is null ? "" : $" · De-registration {TrackerStop(tracker.StopCode)}") +
                    (tracker.StopHttpStatus is int stopStatus ? $" (HTTP {stopStatus})" : "") +
                    (tracker.StopServerRetryAt is { } stopRetry && stopRetry != tracker.ServerRetryAt ? $" · Waiting time until {stopRetry.ToLocalTime():g}" : ""));
            foreach (var round in run.DhtRounds)
            {
                rows.Add($"{round.At?.ToLocalTime():t} · {round.Detail}");
                foreach (var announcement in round.Announcements)
                    rows.Add($"  {announcement.DestinationHash}:{announcement.SamDestinationPort} · " +
                        $"{AnnouncementResult(announcement.Outcome)} · {announcement.Duration.TotalMilliseconds:N0} ms");
            }
            if (run.DhtRounds.Length == 0 && run.Dht is { } dht) rows.Add(dht.Detail);
            detail.Lines = [.. rows];
        }
    }

    private static string AnnouncementResult(string outcome) => outcome switch
    {
        "confirmed" => I18n.Get("Confirmed", "26bfc33c9084"), "sent-unconfirmed" or "reply-timeout" => I18n.Get("Sent · no response", "da966967e67c"),
        "unexpected-reply" => I18n.Get("Response without confirmation", "770b2ffba309"), "cancelled-before-send" => I18n.Get("Aborted before dispatch", "71deaa1aa6fd"),
        "cancelled-after-send" => I18n.Get("Aborted after dispatch", "a89f27a809a5"), "send-timeout" => I18n.Get("Time limit before shipment", "eab913908fa8"),
        "send-failed" or "not-sent" => I18n.Get("Shipment failed", "3bc431e24394"), "datagrams-closed" => I18n.Get("SAM datagrams terminated", "7141774e11c8"), _ => outcome
    };

    private static string TrackerStop(string outcome) => outcome switch
    {
        "confirmed" => I18n.Get("Confirmed", "26bfc33c9084"), "rejected" => "abgelehnt", "timeout" => I18n.Get("Timeout", "fa5a417d68d3"),
        "route-unavailable" => I18n.Get("Route not available", "92a4d1bc4df7"), "retry-after-pending" => I18n.Get("Waiting time is running", "7d4e2242d04e"),
        "retry-after" => "Wartehinweis", "http-error" => I18n.Get("HTTP errors", "b34504da5072"), _ => I18n.Get("Response not available", "2d7558ce5e2e")
    };
}
