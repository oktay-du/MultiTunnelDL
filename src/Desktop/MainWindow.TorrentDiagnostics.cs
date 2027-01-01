using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void ShowTorrentDiagnostics(string id)
    {
        using var dialog = CreateTorrentDiagnostics(id);
        dialog.ShowDialog(this);
    }

    private Form CreateTorrentDiagnostics(string id)
    {
        bool overlay = engine.ListTasks().Any(task => task.Id == id && task.Protocol == "torrent-i2p");
        var dialog = new Form();
        ServicesWindow.Style(dialog, "MultiTunnelDL · Torrent-Diagnose", new Size(960, 490));
        dialog.FormBorderStyle = FormBorderStyle.Sizable;
        dialog.MinimumSize = new(600, 350);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var (pieces, piecesSummary) = AddTab(I18n.Get("Pieces", "ded6f4b28fdf"), CreateList(("Index", 70), (I18n.Get("Verified data", "61601c4c3b82"), 110), (I18n.Get("Source", "0378894a522e"), 85),
            (I18n.Get("Endpoint", "fb86696e7b1c"), 240), ("Route", 190)));
        var (verification, verificationSummary) = AddTab(I18n.Get("Units flow", "3f8d22a6609f"), CreateList((I18n.Get("Test", "b52614c76a65"), 157), (I18n.Get("Result", "cd8e22cf7439"), 102),
            (I18n.Get("Source", "0378894a522e"), 130), ("Route", 190), (I18n.Get("Tested pieces", "09b704d6a8d5"), 110), (I18n.Get("Verified data", "61601c4c3b82"), 118), ("Hashfehler", 80), (I18n.Get("Hash has been rejected", "75bd1199e56e"), 115), ("Zusatzanfragen", 110), ("Zusatzdaten", 100), (I18n.Get("Overtaken", "dead7d2ca241"), 80), (I18n.Get("Duplicate data", "8865a3520f1c"), 120), ("Incomplete", 115), (I18n.Get("Reading error", "7bb393250381"), 80), (I18n.Get("Run ID", "907784588d5b"), 225)));
        var verificationMenu = new ContextMenuStrip();
        dialog.Disposed += (_, _) => verificationMenu.Dispose();
        var showVerification = new ToolStripMenuItem(I18n.Get("Open test run", "01e0d5bf1888"));
        var copyVerification = new ToolStripMenuItem(I18n.Get("Copying the run ID", "9a5c66c70919"));
        verificationMenu.Items.AddRange([showVerification, copyVerification]);
        verificationMenu.Opening += (_, args) => args.Cancel = SelectedVerification() is null;
        verification.ContextMenuStrip = verificationMenu;
        verification.DoubleClick += (_, _) => ShowVerification();
        showVerification.Click += (_, _) => ShowVerification();
        copyVerification.Click += (_, _) =>
        {
            if (SelectedVerification() is not { } runId) return;
            try { Clipboard.SetText(runId); }
            catch (System.Runtime.InteropServices.ExternalException error) { ShowError(error); }
        };
        var (peers, peersSummary) = AddTab("Peers", CreateList(("Peer", 155), ("Route", 125), ("Transport", 75),
            ("Status", 125), (I18n.Get("Pieces", "ded6f4b28fdf"), 65), (I18n.Get("Checked file data", "c2c90fcf087d"), 145), (I18n.Get("Origin", "514fce97d257"), 105), ("Extensions", 100), (I18n.Get("Last active", "7ef6e7b92c2b"), 90), ("Peer-ID (Hex)", 270)));
        var (trackers, trackerSummary) = AddTab("Tracker", CreateList(("Tracker", 210), ("Route", 150),
            (I18n.Get("Testing", "586ed956dcb6"), 80), (I18n.Get("Peers Last", "60ead9c12ebf"), 95), (I18n.Get("Duration last", "8c1e03197020"), 100), (I18n.Get("Status last", "85085eccc2af"), 180)));
        var (webSeeds, webSeedSummary) = AddTab("Webseeds", CreateList(("Webseed", 210), ("Route", 130),
            (I18n.Get("Retrieval", "087eecc1eaf0"), 90), (I18n.Get("Pieces", "ded6f4b28fdf"), 70), (I18n.Get("Verified data", "61601c4c3b82"), 110), ("Hashfehler", 85), (I18n.Get("Reading error", "7bb393250381"), 85)));
        var (incoming, incomingSummary) = AddTab(I18n.Get("Receipt", "d8af5ec4b4ff"), CreateList(("Route", 185), (overlay ? "I2P-Destination" : I18n.Get("Open port", "59b06a9fb131"), overlay ? 290 : 100),
            (I18n.Get("Confirmed handshakes", "44a53238c84c"), 160), (I18n.Get("Last receiving port", "2921ea365e06"), 160), (I18n.Get("Last confirmation", "59c7a673ab8d"), 175)));
        var actions = Toolbar();
        actions.Dock = DockStyle.Bottom;
        actions.Height = 40;
        var check = Button(I18n.Get("Cross-test on the second route …", "2d7b7df8e2ec"));
        check.Visible = !overlay;
        check.Click += (_, _) => CheckIncomingPeers(dialog);
        actions.Controls.Add(check);
        tabs.TabPages[^1].Controls.Add(actions);
        var overlayHistory = overlay ? AddTab(I18n.Get("I2P course", "05dd24d0868f"), CreateList((I18n.Get("Date", "9d91e4d4f263"), 145), ("Status", 90), (I18n.Get("Pieces", "ded6f4b28fdf"), 94),
            (I18n.Get("From peers", "1c4786e44394"), 115), (I18n.Get("Reused", "2701f5e61ca4"), 125), (I18n.Get("Sources", "c7860048458f"), 250), (I18n.Get("De-registration", "5a0d150c6b65"), 160), (I18n.Get("Run ID", "907784588d5b"), 250))) : default;
        if (overlayHistory.List is { } historyList)
        {
            var historyActions = Toolbar();
            historyActions.Dock = DockStyle.Bottom;
            historyActions.Height = 40;
            var copyRun = Button(I18n.Get("Copying the run ID", "9a5c66c70919"));
            copyRun.Enabled = false;
            historyList.SelectedIndexChanged += (_, _) => copyRun.Enabled = historyList.SelectedItems.Count == 1;
            copyRun.Click += (_, _) =>
            {
                if (historyList.SelectedItems.Count != 1) return;
                string runId = historyList.SelectedItems[0].Name;
                try { Clipboard.SetText(runId); }
                catch (System.Runtime.InteropServices.ExternalException error) { ShowError(error); }
            };
            var showRun = Button(I18n.Get("Peer experiments …", "c5415c8efbee"));
            showRun.Enabled = false;
            historyList.SelectedIndexChanged += (_, _) => showRun.Enabled = historyList.SelectedItems.Count == 1;
            showRun.Click += (_, _) =>
            {
                if (historyList.SelectedItems.Count != 1) return;
                try
                {
                    var run = engine.I2pTorrentDownloadReceipt(id, historyList.SelectedItems[0].Name).Run;
                    using var detail = ServicesWindow.Dialog(I18n.Get("I2P · Peer attempts", "c10122ddf67c"), new Size(900, 410));
                    var list = CreateI2pAttempts();
                    FillI2pAttempts(list, run.PeerAttempts);
                    var summary = MakeLabel(I2pAttemptSummary(run.PeerAttemptTotals, run.PeerAttempts.Length), Muted);
                    summary.Dock = DockStyle.Top;
                    summary.Height = 42;
                    detail.Controls.Add(list);
                    detail.Controls.Add(summary);
                    detail.ShowDialog(dialog);
                }
                catch (Exception error) when (error is IOException or FormatException) { ShowError(error); }
            };
            historyActions.Controls.AddRange([copyRun, showRun]);
            tabs.TabPages[^1].Controls.Add(historyActions);
        }
        var overlayAttempts = overlay ? AddTab(I18n.Get("I2P peer tests", "ea82b1482c9b"), CreateI2pAttempts()) : default;
        dialog.Controls.Add(tabs);

        var refresh = new System.Windows.Forms.Timer { Interval = 850 };
        refresh.Tick += (_, _) => Fill();
        dialog.Shown += (_, _) => refresh.Start();
        dialog.Disposed += (_, _) => refresh.Dispose();
        Fill();
        return dialog;

        string? SelectedVerification() => verification.SelectedItems.Count == 1
            ? verification.SelectedItems[0].Name.Split('|', 2)[0] : null;

        void ShowVerification()
        {
            if (SelectedVerification() is not { Length: > 0 } runId) return;
            try
            {
                var run = engine.TorrentVerificationReceipt(id, runId).Run;
                using var detail = new Form();
                ServicesWindow.Style(detail, I18n.Get("Torrent test run", "cd51fa9800c9"), new Size(760, 430));
                var output = Editor("", multiline: true);
                output.ReadOnly = true;
                output.ScrollBars = ScrollBars.Both;
                output.Dock = DockStyle.Fill;
                var text = new List<string>
                {
                    $"Runway {run.RunId} · {I2pOutcome(run.Outcome)}",
                    $"Start {run.StartedAt.ToLocalTime():g} · Tested {run.VerifiedPieces:N0}/{run.TotalPieces?.ToString("N0") ?? "–"}",
                    $"Sources in the experiment · {run.PeerCount} Peers · {run.TrackerCount} Tracker · {run.WebSeedCount} Webseeds",
                };
                if (run.Metainfo is { } proof)
                {
                    string origin = proof.SourceKind switch
                    {
                        "provided-metainfo" => I18n.Get("Provided torrent file", "b36a71c062ef"),
                        "http-exact-source" => I18n.Get("HTTP source of the magnet", "c0290e5167f7"),
                        "http-metainfo" => I18n.Get("Torrent file over HTTP", "daf19fd7d160"),
                        "i2p-peer" => "I2P-Peer",
                        _ => "BitTorrent-Peer"
                    };
                    text.Add($"{I18n.Get("Metadata ·", "7c7137947f43")} {origin} {proof.Source} · {proof.AcceptedAt.ToLocalTime():g}");
                    text.Add($"Infohash {proof.InfoHash} · {SizeText(proof.InfoBytes)} · {proof.CheckedPieceLayers:N0} {I18n.Get("Tested piece levels", "679c92f0fea7")}");
                    if (proof.ExpectedMagnetHash is not null) text.Add($"{I18n.Get("Confirmed Magnet Infohash", "f2ca018e7212")} {proof.ExpectedMagnetHash}");
                    if (proof.MetainfoSha256 is not null) text.Add($"{I18n.Get("SHA-256 of the torrent data", "19ede3e6c5c3")} {proof.MetainfoSha256}");
                }
                foreach (var item in run.RecentPieces)
                    text.Add($"{I18n.Get("Units", "95b17626803e")} {item.Index:N0} · {SizeText(item.Bytes)} · {item.Kind} · {item.Source} · {item.Route}");
                foreach (var rejected in run.RecentRejections)
                    text.Add($"{I18n.Get("Units", "95b17626803e")} {rejected.Index:N0} {I18n.Get("rejected.", "f03d749a4c9f")} {rejected.Source} · {rejected.Route} · " +
                        (rejected.Reason switch { "hash-mismatch" => $"Hash is different · {SizeText(rejected.RejectedBytes)}",
                            "superseded" => $"Other sources were faster · {SizeText(rejected.RejectedBytes)}",
                            _ => $"Reading errors · {SizeText(rejected.RejectedBytes)}" }));
                output.Lines = [.. text];
                detail.Controls.Add(output);
                detail.ShowDialog(dialog);
            }
            catch (Exception error) when (error is IOException or FormatException) { ShowError(error); }
        }

        (ListView List, Label Summary) AddTab(string title, ListView list)
        {
            var tab = new TabPage(title) { BackColor = Surface, Padding = new(8) };
            var summary = MakeLabel("", Muted);
            summary.Dock = DockStyle.Top;
            summary.AutoSize = false;
            summary.Height = 42;
            tab.Controls.Add(list);
            tab.Controls.Add(summary);
            tabs.TabPages.Add(tab);
            return (list, summary);
        }

        static ListView CreateI2pAttempts() => CreateList((I18n.Get("Date", "9d91e4d4f263"), 130), (I18n.Get("Source", "0378894a522e"), 110), (I18n.Get("Purpose", "5c123d4febae"), 100),
            ("Phase", 140), (I18n.Get("Result", "cd8e22cf7439"), 125), (I18n.Get("Duration", "668cbe316167"), 90), ("Destination", 310));

        static string I2pAttemptSummary(I2pPeerAttemptTotals? totals, int visible) => totals is null ?
            I18n.Get("No I2P connection tests are recorded for this run.", "124c898ba16d") :
            $"{totals.Started:N0} Trials · {totals.Handshakes:N0} BitTorrent-Handshakes · {totals.Failed:N0} Error · " +
            $"{totals.TimedOut:N0} Time limits · {totals.Cancelled:N0} Abortions · {visible:N0} Lines";

        static void FillI2pAttempts(ListView list, I2pPeerAttempt[] attempts) => UpdateRows(list, attempts.Reverse().Select((attempt, index) =>
            ($"{attempt.FinishedAt.UtcTicks}|{index}", new[]
            {
                attempt.FinishedAt.ToLocalTime().ToString("T"), attempt.Discovery, attempt.Purpose == "metadata" ? I18n.Get("Metadata", "7ee7ac4448b5") : I18n.Get("File data", "2ada313c7d54"),
                attempt.Phase == "sam-connect" ? I18n.Get("SAM compound", "c02e18c0271c") : "BitTorrent-Handshake",
                attempt.Outcome switch { "handshake" => I18n.Get("Confirmed", "61794f0a3e3a"), "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"), "cancelled" => "Canceled", _ => I18n.Get("Error", "f6cc01cb7edb") },
                $"{attempt.Duration.TotalMilliseconds:N0} ms", attempt.Destination
            })));

        void Fill()
        {
            try
            {
                var data = engine.TorrentDiagnosticStatus(id);
                var ingress = engine.TorrentIncomingStatus(id);
                piecesSummary.Text = data.TotalPieces is int total
                    ? $"{data.VerifiedPieces:N0} {I18n.Get("Inspected in this course ·", "3e37a52bb8c8")} {total:N0} {I18n.Get("in the torrent.", "a675c4aff7b7")} {data.Pieces.Length:N0} {I18n.Get("Last checked and displayed here.", "e4371be29b62")}"
                    : I18n.Get("Here are shown unit tests of the current or last recorded run.", "668d70fa8336");
                verificationSummary.Text = data.VerificationRuns.Length == 0 ? I18n.Get("As soon as sources or piece data are available, the experiments are summarized here.", "69540cbd446e") :
                    I18n.Get("Up to six saved runs plus the current run. A double click opens the receipt.", "3da7959d6b49");
                UpdateRows(verification, data.VerificationRuns.Reverse().SelectMany(run =>
                    (run.Sources.Length == 0 ? new[] { new TorrentVerifiedSource("", null, "–", 0, 0) } : run.Sources)
                    .Select(source => ($"{run.RunId}|{source.Kind}|{source.RouteId}", new[]
                    {
                        run.StartedAt.ToLocalTime().ToString("g"), I2pOutcome(run.Outcome), source.Kind switch
                        { "local" => I18n.Get("Locally tested", "eed4b3660543"), "peer" => "Peer", "webseed" => "Webseed", "http-seed" => "HTTP-Seed",
                            "i2p-peer" => "I2P-Peer", _ => "–" },
                        source.Route, source.Pieces.ToString("N0"), SizeText(source.Bytes),
                        source.HashFailures.ToString("N0"), source.HashRejectedBytes > 0 ? SizeText(source.HashRejectedBytes) : "—",
                        source.ExtraRequests.ToString("N0"), SizeText(source.ExtraRequestBytes), source.SupersededRequests.ToString("N0"),
                        SizeText(source.SupersededBytes), SizeText(source.IncompleteBytes), source.ReadFailures.ToString("N0"), run.RunId ?? "–"
                    }))));
                var latest = data.VerificationRuns.LastOrDefault();
                peersSummary.Text = data.Peers.Length > 0
                    ? $"{data.Peers.Count(peer => peer.Connected)} {I18n.Get("Connected ·", "bc16d031cdc7")} {data.Peers.Length} erfasst"
                    : I18n.Get("Here, peers appear after a confirmed handshake.", "9f58ac429d36");
                if (latest?.PeerCount > data.Peers.Length) peersSummary.Text += $" · {latest.PeerCount:N0} {I18n.Get("in running", "47f274facfcd")}";
                if (data.I2pDht is { } dht)
                    peersSummary.Text += $"\nI2P-DHT · {dht.Answered}/{dht.Queried} {I18n.Get("Answers ·", "d4e87fccd54d")} {dht.Peers} {I18n.Get("New peers", "c037cae271af")}" +
                        (dht.Rounds > 0 ? $" · {dht.Rounds} Rounds · {dht.QueryPackets} Packages" : $" · {dht.Detail}");
                if (data.I2pTransport is { } sam && data.I2pDht is null)
                    peersSummary.Text += $"\nSAM {sam.Version} · TCP {sam.SamPort}" +
                        (sam.SamUdpPort is int udp ? $" · UDP {udp}" : "");
                if (data.I2pPex is { } pex)
                    peersSummary.Text += $"{(data.I2pDht is null ? "\n" : " · ")}I2P-PEX · {pex.DiscoveredPeers} {I18n.Get("Discovered ·", "a33b4f3aa61f")} {pex.ActiveCandidates} {I18n.Get("Available ·", "f7eefa5c4b41")} {pex.SentLists} gesendet";
                trackerSummary.Text = data.Trackers.Length > 0
                    ? I18n.Get("Automatic requests for this download. For private URLs, only the server is displayed.", "563ab7084fb8")
                    : I18n.Get("No automatic tracker request has been recorded for this run so far.", "242c726d5d91");
                if (latest?.TrackerCount > data.Trackers.Length) trackerSummary.Text += $" · {data.Trackers.Length:N0} von {latest.TrackerCount:N0}";
                if (data.I2pTrackerEvents is { Length: > 0 } events)
                    trackerSummary.Text = string.Join(" · ", events.TakeLast(4).Select(announce =>
                        $"{announce.Tracker} {announce.Event} · {TrackerEventStatus(announce.Code)}" +
                        (announce.HttpStatus is int status ? $" (HTTP {status})" : "") +
                        (data.Running && announce.NextAnnounce is { } next ? $" · again from {next.ToLocalTime():T}" : "")));
                if (overlayAttempts is { List: { } attemptList, Summary: { } attemptSummary })
                {
                    attemptSummary.Text = I2pAttemptSummary(data.I2pPeerAttemptTotals, data.I2pPeerAttempts.Length);
                    FillI2pAttempts(attemptList, data.I2pPeerAttempts);
                }
                if (overlay && overlayHistory is { List: { } history, Summary: { } historySummary })
                {
                    historySummary.Text = data.I2pRuns.Length == 0 ? I18n.Get("A completed I2P run appears here with its verified sources.", "e1a9294307b6") :
                        I18n.Get("The last four runs show the actual file data that has been written and checked.", "746cb03bdc62");
                    if (data.I2pTransport is { } session)
                        historySummary.Text += $"\nSAM {session.Version} · TCP {session.SamPort}" +
                            (session.SamUdpPort is int udp ? $" · UDP {udp}" : "");
                    UpdateRows(history, data.I2pRuns.Reverse().Select(run => (run.RunId ?? run.StartedAt.ToString("O"), new[]
                    {
                        run.FinishedAt.ToLocalTime().ToString("g"), I2pOutcome(run.Outcome), run.VerifiedPieces.ToString("N0"),
                        SizeText(run.PeerBytes), SizeText(run.ReusedBytes), string.Join(" · ", run.Sources.GroupBy(peer => peer.Discovery)
                            .Select(group => $"{group.Key} {SizeText(group.Sum(peer => peer.VerifiedBytes))}")
                            .Concat(run.AdditionalSources > 0 ? [$"+{run.AdditionalSources:N0} Sources"] : [])),
                        string.Join(" · ", run.Trackers.Where(tracker => tracker.Event == "stopped")
                            .GroupBy(tracker => TrackerEventStatus(tracker.Code))
                            .Select(group => $"{group.Count():N0} {group.Key}")),
                        run.RunId ?? "–"
                    })));
                }
                webSeedSummary.Text = overlay ? I18n.Get("This order receives pieces from I2P-Peers via SAM.", "5c26cba57bba") : data.WebSeeds.Length > 0
                    ? I18n.Get("Pieces count here after the checksum and writing, and the address shows the server without a URL path.", "50b42d97917d")
                    : I18n.Get("Webseeds appear here as soon as a call has been checked.", "971535e19ee8");
                if (latest?.WebSeedCount > data.WebSeeds.Length) webSeedSummary.Text += $" · {data.WebSeeds.Length:N0} von {latest.WebSeedCount:N0}";
                incomingSummary.Text = overlay ? I18n.Get("A launched I2P seed accepts peer connections on the local SAM router.", "44176478fd50") : ingress.Length > 0
                    ? I18n.Get("The open port shows the current listener. Handshakes are counted after a valid BitTorrent response.", "cd008bb4d4ef")
                    : I18n.Get("For this order, no torrent input at seeding has been recorded so far.", "66a9404ac75c");
                UpdateRows(pieces, data.Pieces.Select(piece => (piece.Index.ToString(), new[] { piece.Index.ToString(),
                    SizeText(piece.Bytes), piece.Kind, piece.Source, piece.Route })));
                UpdateRows(peers, data.Peers.Select(peer => (peer.Endpoint + "|" + peer.RouteId, new[] {
                    peer.Endpoint, peer.Route, peer.Transport, peer.Connected ? peer.Choked ? I18n.Get("Waiting for release", "ea8fd79a6a26") : I18n.Get("Transfer released", "2ee2df85d65f") : I18n.Get("Separately", "b0caf73f4640"),
                    peer.VerifiedPieces.ToString("N0"), SizeText(peer.VerifiedBytes), peer.Discovery ?? "–",
                    peer.PeerExchange ? "BEP 10 · PEX" : peer.SupportsExtensions ? "BEP 10" : "–",
                    peer.LastSeen.ToLocalTime().ToString("T"), peer.PeerId ?? "–" })));
                UpdateRows(trackers, data.Trackers.Select((tracker, index) => (index.ToString(), new[] { tracker.Address, tracker.Route,
                    tracker.Attempts.ToString("N0"), tracker.Peers?.ToString("N0") ?? "–",
                    tracker.Attempted ? $"{tracker.Duration.TotalMilliseconds:N0} ms" : "–",
                    tracker.ServerRetryAt is { } retry ? $"{tracker.Status} HTTP {tracker.HttpStatus} · up to {retry.ToLocalTime():g}" : tracker.Status })));
                UpdateRows(webSeeds, data.WebSeeds.Select((seed, index) => (index.ToString(), new[] { seed.Address, seed.Route,
                    seed.HttpSeed ? I18n.Get("Units", "95b17626803e") : I18n.Get("Area", "14d5fc54b22c"), seed.Pieces.ToString("N0"), SizeText(seed.Bytes),
                    seed.HashFailures.ToString("N0"), seed.ReadFailures.ToString("N0") })));
                UpdateRows(incoming, ingress.Select((route, index) => (index.ToString(), new[] { route.Route,
                    (route.I2pDestination ?? route.ListeningPort?.ToString()) ?? "–", route.Handshakes.ToString("N0"),
                    overlay ? route.I2pListening ? I18n.Get("SAM input ready", "289346c6a091") : "Ended" : route.LastConfirmedPort?.ToString() ?? "–",
                    route.LastConfirmedAt?.ToLocalTime().ToString("g") ?? "–" })));
            }
            catch (FormatException)
            {
                refresh.Stop();
                dialog.Text = I18n.Get("Torrent Order No Longer Available", "ac82742d8a05");
            }
        }

        static string TrackerEventStatus(string code) => code switch
        {
            "accepted" => I18n.Get("Confirmed", "61794f0a3e3a"), "rejected" => I18n.Get("Rejected", "a9148e8654e8"), "timeout" => I18n.Get("Timeout", "fa5a417d68d3"), "cancelled" => "Canceled",
            "cancelled-before-send" => I18n.Get("Description before shipment", "16a9dbcb36b6"), "route-unavailable" => I18n.Get("Route not available", "92a4d1bc4df7"),
            "retry-after" => "Wartehinweis", "retry-after-pending" => I18n.Get("Waiting time is running", "7d4e2242d04e"), "http-error" => I18n.Get("HTTP errors", "b34504da5072"), _ => I18n.Get("Error", "f6cc01cb7edb")
        };

        static string I2pOutcome(string code) => code switch
        {
            "finished" => "Finished", "paused" => "Paused", "waiting" => "Waiting", "conflict" => I18n.Get("Conflict", "a55bfc47cdfe"), "running" => "Running",
            "skipped" => "Skipped", _ => I18n.Get("Error", "f6cc01cb7edb")
        };

        static string SizeText(long bytes) => bytes < 1024 ? $"{bytes:N0} B" :
            bytes < 1_048_576 ? $"{bytes / 1024d:N1} KiB" : $"{bytes / 1_048_576d:N2} MiB";
    }
}
