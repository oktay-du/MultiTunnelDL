using MultiTunnelDL.Core;

internal sealed class DownloadSummaryWindow : Form
{
    public DownloadSummaryWindow(Engine engine, string id)
    {
        ServicesWindow.Style(this, "Downloaddetails", new Size(860, 638));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(415,320);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new(14) };
        for(int i=0;i<8;i++)grid.RowStyles.Add(i switch{
            4=>new RowStyle(SizeType.Absolute,108),
            6=>new RowStyle(SizeType.Percent,100),
            _=>new RowStyle(SizeType.AutoSize)
        });
        Controls.Add(grid);
        var title = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, MinimumSize=new Size(0,28), UseMnemonic=false };
        var progress = new ProgressBar { Dock = DockStyle.Top, Height = 12, Maximum = 1000, TabStop=false };
        var metrics = new Label { AutoSize=true, UseMnemonic=false };
        var chart = new DownloadSpeedChart { Dock = DockStyle.Fill,TabStop=false };
        var detail = MainWindow.Editor("", multiline: true);
        detail.ReadOnly = true;
        detail.TabIndex=1;
        DesktopAccess.Identify(detail,"summaryText",I18n.Get("Data file, sources and processing", "76dd66a40e7c"));
        progress.AccessibleName=I18n.Get("Progress of the download", "495f2603a083");
        metrics.Name="summaryMetrics";
        string state="Waiting";
        var phase=new SnapshotStatus(()=>state+Environment.NewLine+
            metrics.Text+Environment.NewLine+chart.AccessibleDescription){AutoSize=true,UseMnemonic=false};
        DesktopAccess.Status(phase,"summaryStatus",I18n.Get("Download status", "057a016c40a1"));
        var refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
        DesktopAccess.Identify(refresh,"summaryRefresh",I18n.Get("Updated details", "86f2a3f7160d"));
        detail.AccessibleDescription=I18n.Get("The detailed text remains standing during reading and searching. F5 updates it.", "75f3a81a26bb");
        var find=new DetailSearch(this,detail,"summary",refresh.PerformClick);
        var actions = MainWindow.Toolbar();
        actions.TabIndex=2;actions.WrapContents=true;
        var snapshot=MainWindow.Button(I18n.Get("Reading status …", "e74c7f6af6d0"));
        DesktopAccess.Identify(snapshot,"summaryRead",I18n.Get("Read status and speed profile", "753d5cd6ceb1"));
        snapshot.Click+=(_,_)=>{
            using var reader=new ReadingWindow(phase.ReadSnapshot());
            WindowsImageOptions.ShowChild(this,reader);
        };
        var transfer=SelectionAccess.Button("summaryTransfer",I18n.Get("Mission and connection …", "2a3772645aaa"),I18n.Get("Stop, compare and continue saved routes.", "841b361a5637"));
        var routing = MainWindow.Button(I18n.Get("Explain routing …", "f09684828857"));
        var checksum = MainWindow.Button(I18n.Get("Check the file", "cab533ca5adb"));
        var segments = MainWindow.Button(I18n.Get("NNTP segments …", "73c7853db63c"));
        var fastTrackRuns = MainWindow.Button(I18n.Get("FastTrack vouchers …", "f2489d39244e"));
        var stopArchive = MainWindow.Button(I18n.Get("Breaking off unpacking", "d0946aeb866b"));
        var retryArchive = MainWindow.Button(I18n.Get("Repeat unpacking …", "1dd111bcb63c"));
        var resolve = MainWindow.Button(I18n.Get("Resolve conflict of objectives …", "b9798ea88b82"), true);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        CancelButton = close;
        DesktopAccess.Identify(routing,"summaryRouting",I18n.Get("Explaining routing", "a43de92bb2ce"));
        DesktopAccess.Identify(checksum,"summaryCheck",I18n.Get("Check the file", "cab533ca5adb"));
        DesktopAccess.Identify(close,"summaryClose",I18n.Get("Close", "b808f6e97075"));
        actions.Controls.AddRange([snapshot,refresh,transfer,routing,checksum,segments,fastTrackRuns,stopArchive,retryArchive,resolve,close]);
        grid.Controls.Add(title,0,0);
        grid.Controls.Add(progress,0,1);
        grid.Controls.Add(phase,0,2);
        grid.Controls.Add(metrics,0,3);
        grid.Controls.Add(chart,0,4);
        grid.Controls.Add(find,0,5);
        grid.Controls.Add(detail,0,6);
        grid.Controls.Add(actions,0,7);
        DesktopAccess.Dialog(this,grid,new Size(802,605),detail,actions,find);
        Shown+=(_,_)=>snapshot.Focus();
        routing.Click += (_, _) =>
        {
            using var window = new DownloadDecisionWindow(engine, id);
            window.ShowDialog(this);
        };
        segments.Click += (_, _) =>
        {
            try { ShowUsenetSegments(engine.TaskDetails(id).UsenetAttempts ?? []); }
            catch (Exception error) when (error is FormatException or IOException)
            { MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("NNTP segments", "c9cabdc8dea9"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        fastTrackRuns.Click += (_, _) =>
        {
            try { ShowFastTrackRuns(engine.TaskDetails(id).FastTrackRunIds ?? []); }
            catch (Exception error) when (error is IOException or FormatException)
            { MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("FastTrack vouchers", "c38efcead3de"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        bool checking = false;
        var stopCheck = new CancellationTokenSource();
        checksum.Click += async (_, _) =>
        {
            checking = true;
            checksum.Enabled = false;
            try { await engine.CheckTaskChecksum(id, stopCheck.Token); }
            catch (OperationCanceledException) when (stopCheck.IsCancellationRequested) { }
            catch (Exception error) { if (!IsDisposed) MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("Checksum", "86da55c6b6f8")); }
            finally { checking = false; if (!IsDisposed) Render(); }
        };
        stopArchive.Click += (_, _) =>
        {
            try { engine.StopArchiveTask(id); }
            catch (FormatException error) { MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("Unpacking", "0a22b0906b9a")); }
            Render();
        };
        retryArchive.Click += (_, _) =>
        {
            ArchiveTaskPlan preview;
            try { preview = engine.PreviewArchiveWork(id); }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("Unpacking", "0a22b0906b9a"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (preview.Revision is not { } revision)
            {
                MessageBox.Show(this, preview.Blocker ?? I18n.Get("No unpacking attempt is possible for this order.", "fb03962b6afb"),
                    I18n.Get("Unpacking", "0a22b0906b9a"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using var dialog = ServicesWindow.Dialog(I18n.Get("Repeat unpacking", "5af3dc55fd71"), new Size(640, 195));
            var rows = ServicesWindow.Grid(dialog, 4);
            string names = preview.Groups.Length == 0 ? string.Join(", ", preview.Volumes.Take(3).Select(Path.GetFileName)) :
                string.Join(", ", preview.Groups.Take(3).Select(group => $"{Path.GetFileName(group.Input)} ({group.Volumes.Length} Parts"));
            int displayedSets = preview.Groups.Length == 0 ? preview.Volumes.Length : preview.Groups.Length;
            if (displayedSets > 3) names += $" · +{displayedSets - 3:N0} weitere";
            ServicesWindow.Row(rows, "Archivdateien", MainWindow.MakeLabel(names, dialog.ForeColor), 0);
            ServicesWindow.Row(rows, "Zielordner", MainWindow.MakeLabel(preview.OutputRoot, dialog.ForeColor), 1);
            var password = MainWindow.Editor("");
            password.UseSystemPasswordChar = true;
            password.MaxLength = 512;
            ServicesWindow.Row(rows, I18n.Get("Archive password (optional)", "ab091cc545d0"), password, 2);
            var start = MainWindow.Button(I18n.Get("Unpacking", "0a22b0906b9a"), true);
            ServicesWindow.Actions(dialog, rows, start, 3);
            start.Click += (_, _) =>
            {
                try
                {
                    engine.RetryArchiveTask(id, password.Text, revision);
                    password.Clear();
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (ArchiveRetryRevisionException error)
                {
                    MessageBox.Show(dialog, error.Message, I18n.Get("Unpacking", "0a22b0906b9a"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    dialog.Close();
                }
                catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
                {
                    MessageBox.Show(dialog, error.Message, I18n.Get("Unpacking", "0a22b0906b9a"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            dialog.ShowDialog(this);
            Render();
        };
        resolve.Click += (_, _) =>
        {
            try
            {
                using var dialog = new DestinationConflictWindow(engine, id);
                dialog.ShowDialog(this);
            }
            catch (Exception error) { MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("Conflict of objectives", "87ffcb69c9f6")); }
            Render();
        };
        transfer.Click+=(_,_)=>{
            using var window=new TaskControlWindow(engine,id);
            window.ShowDialog(this);
            if(!IsDisposed)Render(manual:true);
        };
        refresh.Click+=(_,_)=>Render(manual:true);
        Render(manual:true);
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => Render();
        timer.Start();
        FormClosed += (_, _) => { timer.Dispose(); stopCheck.Cancel(); stopCheck.Dispose(); };

        void Render(bool manual=false)
        {
            DownloadTaskDetails value;
            try
            {
                value = engine.TaskDetails(id);
                if(manual || !DesktopAppearance.Current.ReduceMotion)chart.UpdateSamples(engine.TaskStatistics(id).Samples);
            }
            catch (FormatException)
            {
                title.Text = state = phase.Text = I18n.Get("Order has been removed", "00ed7d9e80a2");
                detail.Clear();
                progress.Value=0;
                metrics.Text="";
                chart.UpdateSamples([]);
                transfer.Enabled = routing.Enabled = false;
                checksum.Enabled = false;
                segments.Visible = false;
                fastTrackRuns.Visible = false;
                stopArchive.Visible = false;
                retryArchive.Visible = false;
                resolve.Visible = false;
                return;
            }
            var task = value.Task;
            transfer.Enabled=task.Status is "waiting" or "paused" or "running";
            fastTrackRuns.Visible = value.FastTrackRunIds is { Length: > 0 };
            segments.Visible = value.UsenetAttempts?.Any(attempt => attempt.Metrics is { SegmentEventCount: > 0 }) == true;
            checksum.Enabled = !checking && task.Status == "finished" && File.Exists(value.Output);
            stopArchive.Visible = value.Archive?.Status is "waiting" or "running";
            retryArchive.Visible = value.CanRetryArchive;
            resolve.Visible = value.PendingOutputName is not null;
            title.Text = task.Name;
            progress.Value = task.Total is > 0 ? (int)Math.Clamp(task.Bytes / (double)task.Total * progress.Maximum, 0, progress.Maximum) :
                task.Status == "finished" ? progress.Maximum : 0;
            var status = Engine.UsenetPhaseLabel(task.Phase) ?? value.Decision.State;
            state=status;
            phase.Text=status+(DesktopAppearance.Current.ReduceMotion?(" " + I18n.Get("· Update curve with F5", "4784de15bb1e")):"");
            metrics.Text = $"{Amount(task.Bytes)} / {(task.Total is long total ? Amount(total) : "unbekannt")}" +
                $" · {Rate(task.BytesPerSecond)} {I18n.Get("· Remaining time", "b7ffaa6e4cd8")} {(value.Remaining is TimeSpan remaining ? Duration(remaining) : "—")}";
            string media = MediaText.Summary(task.Media);
            var content = string.Join(Environment.NewLine, new[]
            {
                $"Host   {task.Host}", $"Protocol   {task.Protocol}", $"Package   {task.Package ?? "—"}",
                $"Category   {task.Category ?? ContentCategories.Unknown} · {ContentClassificationEditor.BasisLabel(task.CategoryBasis)}",
                $"Tags   {(task.Tags is { Length: > 0 } tags ? string.Join(", ", tags) : "—")}",
                media.Length > 0 ? $"Media information   {media}" : "",
                value.DashOutput is { } output ? (I18n.Get("DASH edition", "d83074bf2194") + "   ") + (output switch
                { "audio" => I18n.Get("Separate soundtrack", "20c2e9c52951"), "subtitle" => I18n.Get("WebVTT subtitles", "7685cd67f378"), _ => I18n.Get("Image/Clay", "b02a214d4fd0") }) : "",
                value.DashLanguage is { } requested ? $"DASH language   {requested}" : "",
                value.DashMedia?.Audio?.Label is { } dashAudio?$"DASH audio track   {dashAudio}":"",
                value.DashMedia?.Audio?.AudioDescription==true?I18n.Get("DASH Audiode Scripture According to Manifesto", "6a15c61279ab"):"",
                value.DashMedia?.Audio?.EnhancedSpeech==true?I18n.Get("DASH language intelligibility according to manifesto", "03eef96bd194"):"",
                value.DashPeriod is int part ? $"DASH section   {part}" : value.DashAllPeriods ? I18n.Get("DASH sections Total presentation", "2c10f53e9980") : "",
                value.DashExpectedRevision is { } revision ? $"DASH Preview   {revision}" : "",
                value.DashLastAttempt is { } dash ? $"DASH Last   {dash.CompletedSegments}/{dash.PlannedSegments} Segments · " +
                    $"{dash.RetriedSegments} Repetitions · {Amount(dash.AcceptedBytes)} angenommen" +
                    (dash.RolledBackBytes == 0 ? "" : $" · {Amount(dash.RolledBackBytes)} verworfen") : "",
                value.DashLastAttempt?.LastPeriod is int lastPeriod ? $"DASH Last in section   {lastPeriod}" : "",
                value.DashLastAttempt is { HttpStatus: int dashStatus, RetryAt: { } dashRetry }
                    ? $"DASH Server Waiting Time HTTP {dashStatus} · up to {dashRetry.ToLocalTime():g}" : "",
                value.DashMedia?.Title is { } mediaTitle ? $"DASH title   {mediaTitle}" : "",
                value.DashMedia?.Duration is { } duration ? $"DASH maturity   {Duration(duration)}" : "",
                value.HlsMedia is { } playlist ? $"HLS-Playlist   {(playlist.Live ? I18n.Get("Live recording", "e933c8b49232") : $"{playlist.MediaSegments} Segments")}" : "",
                (value.HlsAudioName ?? value.HlsAudioLanguage) is { } requestedHls ? $"Selected HLS audio track   {requestedHls}" : "",
                (value.HlsSubtitleName??value.HlsSubtitleLanguage) is {} requestedSubtitle?$"Selected HLS subtitle track   {requestedSubtitle}":"",
                value.HlsMedia is {SubtitleName:{} subtitleName} subtitles?$"HLS subtitles   {subtitleName} · {subtitles.SubtitleLanguage??I18n.Get("Language unknown", "ea51b9c89dff")} · {subtitles.SubtitleSegments??0} Segments":"",
                value.HlsMedia is {LiveSubtitleStatus:{} captionStatus} liveText?
                    $"Live subtitles   {Hls.CaptionStatusText(captionStatus)} · {liveText.LiveSubtitleGaps??0} Gaps":"",
                value.HlsMedia is {CaptureClock:"programme-date-time",CapturedFrom:{} captureFrom,CapturedUntil:{} captureUntil}?
                    $"HLS program time   {captureFrom.ToLocalTime():g} – {captureUntil.ToLocalTime():g}":
                    value.HlsMedia?.CaptureClock=="elapsed"?I18n.Get("HLS recording time Receive duration (no reliable program time)", "71fcad4a7511"):"",
                value.HlsExpectedRevision is string hlsRevision ? $"Confirmed HLS version   {hlsRevision}" : "",
                value.HlsMedia?.AudioLanguage is string actualHls ? $"HLS sound speech used   {actualHls}" : "",
                value.HlsMedia?.Duration is TimeSpan hlsDuration ? $"HLS maturity   {Duration(hlsDuration)}" : "",
                $"Priority   {task.Priority switch
                {
                    3 => I18n.Get("Maximum", "b9470ef4b2ff"), 2 => I18n.Get("Higher", "98bfa9560cc8"), 1 => I18n.Get("High", "5f9d45fa2f0b"), -1 => I18n.Get("Low", "ee12538381b9"), -2 => I18n.Get("Lower", "123e7da2ebff"), -3 => I18n.Get("Lowest", "bd03332dcc6c"), _ => "Normal"
                }}",
                value.HttpCertificateExceptionUsed ? I18n.Get("TLS exception warning in case of a retrieval attempt. Certificate and target name not reliably checked.", "5fc5eb492dac") : "",
                value.Builtin is { } builtin
                    ? $"MultiTunnelDL · {builtin.Title} {builtin.Version} · {builtin.SourceHost} · {builtin.Id} · Core SHA-256 {builtin.CoreSha256}" : "",
                $"Comments   {value.Comment ?? "—"}", $"Destination   {value.Output ?? value.Destination ?? "—"}",
                $"Source   {value.Source}", $"VPN / Route   {value.Decision.Route ?? "Waiting"}",
                task.SearchSource is { Length: > 0 } source ? $"Search providers   {source}" : "",
                value.BiglyBtSwarm is { } swarm ? $"Schwarmvorschlag   {swarm.Network} · Proof of proof {swarm.SourceReceiptId}" +
                    (swarm.DhtEvidence is { } dht ? $" · DHT {dht.Network} Over {dht.Route} · {dht.ObservedAt.ToLocalTime():g}" : "") : "",
                value.BiglyBtProfile is { } profile ? $"BiglyBT profile   {profile.FileName} · Entry {profile.EntryIndex + 1} · " +
                    $"{(profile.Network == "i2p" ? "I2P" : "Public")} · Profile SHA-256 {profile.ProfileRevision}" : "",
                value.LinkIntake is { } intake ? $"{(intake.FromProtectedReference ? I18n.Get("Applied tested link", "caefe360fc4d") : I18n.Get("Selected link route", "15454f8757d6"))}   {intake.RouteLabel} · {intake.AcceptedAt.ToLocalTime():G}" +
                    (intake.InspectionId is { } inspection ? $" · Proof of proof {inspection}" : "") +
                    (intake.EvidenceExpiresAt is { } expires ? $" · Reference valid until {expires.ToLocalTime():t}" : "") : "",
                task.BrowserOrigin is { Mode: "rule" } captured ? $"Browserregel   {captured.MatchedDomain} {captured.MatchedExtension}".TrimEnd() :
                    task.BrowserOrigin is { } handedOff ? $"Browser transfer   {handedOff.Host}".TrimEnd() : "",
                value.Extension is { } extension ? $"Enlargement   {extension.Id} · Package {extension.PackageSha256 ?? extension.ManifestSha256}" : "",
                $"Active transmission time   {Duration(value.TransferTime)}",
                $"Average   {(value.AverageRate is double average ? Rate(average) : "—")}",
                $"Auftragslimit   {(value.DownloadLimitKiB > 0 ? $"{value.DownloadLimitKiB} KiB/s" : I18n.Get("Common limit", "87fda252487f"))}",
                $"Planned start   {task.NotBefore?.ToLocalTime().ToString("g") ?? "—"}",
                $"Completed   {(task.CompletedAt is DateTimeOffset completed ? completed.ToLocalTime().ToString("g") : "—")}",
                $"Expected checksum   {value.ExpectedChecksum ?? "—"}",
                value.NzbManifest is { } nzb ? UsenetSettingsPanel.DescribeNzb(nzb) : "",
                task.SearchRunOrigin is { } origin ? $"Search   {origin.RunId} · Version {origin.Revision} · Hits {origin.HitIndex + 1} · Source {origin.SourceIndex + 1}" : "",
                task.FastTrackImport is { } legacy ? $"FastTrack-Import   {legacy.FileName} · Entry {legacy.Entry + 1} · SHA-256 {legacy.Sha256}" : "",
                value.NzbMetadata is { } input ? UsenetSettingsPanel.DescribeNzbAcquisition(input) : "",
                value.NzbManifest?.ContentSha256 is { } nzbSha256 ? $"NZB-SHA-256   {nzbSha256}" : "",
                value.UsenetPar2Repair is bool repair ? $"PAR2 repair   {(repair ? "An" : I18n.Get("Off", "f0ce94502ed9"))}" : "",
                value.UsenetMetrics is { } run ? $"NNTP test   {run.StartedAt.ToLocalTime():g} · {run.Files:N0} Files · " +
                    $"{run.Sources.Sum(source => source.Articles) + run.ResumedArticles:N0}/{run.ExpectedArticles:N0} Article adopted · " +
                    $"{run.ResumedArticles:N0} Of subfiles" : "",
                value.UsenetMetrics is { } counts ? $"NNTP errors   {counts.MissingOnPrimary:N0} The main server · " +
                    $"{counts.UnavailableArticles:N0} without article · {counts.RejectedArticles:N0} yEnc error · " +
                    $"{counts.RepairedFiles:N0} PAR2 files recovered" : "",
                $"File verification   {(value.Checksum is { } check ? $"{check.Algorithm}:{check.Digest}" +
                    (check.Matches is true ? (" " + I18n.Get("· Confirms", "1ba4f9e3de6a")) : check.Matches is false ? (" " + I18n.Get("· Deviates from", "ca2e558e53f6")) : "") : "—")}",
                value.FastTrackTransfer is { } fastTrack ? $"FastTrack source   {fastTrack.Peer} · {fastTrack.Hash}" +
                    (fastTrack.Route is null ? "" : $" · {fastTrack.Route}") +
                    (fastTrack.Supernode is null ? "" : $" · reported by {fastTrack.Supernode}") : "",
                value.FastTrackTransfer is { } fastTrackProof ? $"FastTrack file identifier checked   {Amount(fastTrackProof.SampledBytes)} gelesen" +
                    (fastTrackProof.Md5TreeMatched ? (" " + I18n.Get("· complete MD5 tree is correct", "303b2c179a83")) : "") : "",
                value.FastTrackTransfer is { Sha256: { } fastTrackSha } ? $"FastTrack SHA-256 confirmed   {fastTrackSha}" : "",
                value.FastTrackTransfer is { VerifiedFromLocalCopy: true } ? I18n.Get("FastTrack file identifier full partial file checked locally", "954193d56a1b") : "",
                value.FastTrackTransfer is { ReusedBytes: > 0 } continued ? $"FastTrack resume   {Amount(continued.ReusedBytes)} Acquisition" +
                    (continued.PreviousPeer is { } preceding ? $" · Last peer of the partial file {preceding}" : "") : "",
                value.MatchedPackageRules.Length > 0 ? $"Package rules for single row   {string.Join(", ", value.MatchedPackageRules)}" : "",
                value.ArchivePolicy is { Enabled: true } policy ? $"Unpacking target   {policy.Folder ?? I18n.Get("When downloaded", "0b5a159357f8")}" : "",
                $"Unpacking   {ArchiveText(value.Archive)}",
                value.Archive?.AttemptId is { } attemptId ? $"Entpackversuch   ID {attemptId}" : "",
                value.Archive?.CheckpointedAt is { } archiveCheckpoint ? $"Stored unpacking stand   {archiveCheckpoint.ToLocalTime():G}" : "",
                value.Archive?.ReviewedRevision is { } review ? $"Confirmed archive preview   {review}" : "",
                value.Archive?.PreviousAttemptId is { } parentArchive ? $"Previous Unpacking attempt ID {parentArchive}" : "",
                value.Archive?.UsenetAttemptId is { } archiveNzb ? $"NCB attempt on archival files ID {archiveNzb}" : "",
                value.Archive?.DownloadTransportRunId is { } archiveTransport ? $"Transport to the archive files ID {archiveTransport}" : ""
            }.Where(line => line.Length > 0)
                .Concat((value.Archive?.OutputFolders ?? []).Select(path => $"{I18n.Get("Unpacked in", "d2644eb8e237")}   {path}"))
                .Concat((value.Archive?.InputReceipts ?? []).TakeLast(4).Select(receipt =>
                    $"Archive {receipt.Name} · {receipt.WrittenFiles:N0} written · {receipt.VerifiedExistingFiles:N0} Existing and tested" +
                    $" · {receipt.SkippedFiles:N0} skipped · {Amount(receipt.WrittenBytes)} · {receipt.Outcome}" +
                    (receipt.ReviewedVolumes is int volumeCount ? $" · {volumeCount:N0} Confirmed parts" : "")))
                .Concat(value.PreviousArchiveAttempts.Reverse().Select(attempt =>
                    $"{I18n.Get("Unpacking earlier", "106a98d5a3f9")}   {attempt.FinishedAt?.ToLocalTime().ToString("g") ?? "–"} · {ArchiveText(attempt)} · ID {attempt.AttemptId}"))
                .Concat((value.Extension?.HookRuns ?? []).Select(hook =>
                    $"Enlargement {hook.Hook}   {hook.Succeeded:N0} Successful · {hook.Failed:N0} Error · {hook.Blocked:N0} blocked · {hook.Cancelled:N0} {I18n.Get("Cancelled", "81ed06b1e218")}" +
                    (hook.LastProblemCode is { } problem ? $" · {problem}" : "")))
                .Concat(UsenetPlanLines(value.UsenetPlan))
                .Concat(value.HlsProgress is { } liveHls ?
                    new[] { $"HLS current · {(liveHls.Phase == "mux" ? I18n.Get("Bringing together traces", "18f306ba19ea") : liveHls.Phase == "manifest" ? I18n.Get("Read the playlist", "b377bcc92092") : I18n.Get("Loading segments", "1737c200b8b1"))}" }
                        .Concat(liveHls.Tracks.Select(track => $"    {(track.Track switch{"audio"=>"Ton","video"=>I18n.Get("Picture", "375e84034b8f"),"subtitle"=>I18n.Get("Subtitles", "7618f19c5dfa"),_=>I18n.Get("Media", "0031e3624efb")})} · " +
                            $"{track.CompletedSegments:N0} Segments · {Amount(track.AcceptedBytes)} Acquisition")) : [])
                .Concat((value.HlsAttempts ?? []).Reverse().Take(3).SelectMany(attempt => new[]
                {
                    $"HLS run {attempt.RunId} · {attempt.FinishedAt.ToLocalTime():g} · {attempt.TaskOutcome ?? attempt.Outcome} · {attempt.RouteId}" +
                    (attempt.HttpStatus is int http ? $" · HTTP {http}" : "") + (attempt.RetryAt is { } retry ? $" · again from {retry.ToLocalTime():g}" : "")
                }.Concat(attempt.Tracks.Select(track => $"    {(track.Track switch{"audio"=>"Ton","video"=>I18n.Get("Picture", "375e84034b8f"),"subtitle"=>I18n.Get("Subtitles", "7618f19c5dfa"),_=>I18n.Get("Media", "0031e3624efb")})} · " +
                    $"{track.CompletedSegments:N0} Segments · {Amount(track.AcceptedBytes)} adopted · {track.Retries:N0} Repetitions" +
                    (track.RolledBackBytes > 0 ? $" · {Amount(track.RolledBackBytes)} verworfen" : "")))))
                .Concat((value.DashAttempts ?? []).Reverse().Skip(1).Take(3).Select(attempt =>
                    $"DASH earlier   {attempt.FinishedAt.ToLocalTime():g} · {attempt.RouteId ?? "—"} · " +
                    $"{attempt.CompletedSegments}/{attempt.PlannedSegments} Segments · {attempt.Outcome}"))
                .Concat((value.UsenetAttempts ?? []).TakeLast(4).Reverse().SelectMany(UsenetAttemptLines))
                .Concat((value.UsenetSources ?? [])
                .OrderBy(source => source.Fill).ThenBy(source => source.ReceivedAt)
                .Select(source => $"NNTP {(source.Fill ? "Fill-Server" : "Hauptserver")}   " +
                    $"{source.Host}:{source.Port} · {source.RouteName ?? source.RouteId} · {source.ClientProcess}" +
                    $" · {source.ReceivedAt.ToLocalTime():g}"))
                .Concat((value.UsenetMetrics?.Sources ?? []).Select(item =>
                    $"{I18n.Get("NNTP in experiment", "5a31f6f75979")}   {item.Source.Host} · {item.Articles:N0} {I18n.Get("Article ·", "2563d6e83a2a")} {Amount(item.DecodedBytes)} dekodiert"))
                .Concat(value.AresDownload is { Id: { } aresRunId } ? [$"Ares-Transfer · ID {aresRunId}"] : [])
                .Concat(value.AresSourceDiscoveryAllowed == false ? [I18n.Get("Ares Only Selected Sources", "97f0dfe66a8c")] : [])
                .Concat(value.AresDownload?.Recovery is { Code: not "selected-sources-only" } recovery ?
                    [$"Ares-Supernode · {recovery.Supernode} · {recovery.NewPeers:N0} new sources · {recovery.Code switch
                    { "peers-found" => I18n.Get("Replacement sources found", "e54f4cb9da02"), "no-new-peers" => I18n.Get("No other source", "660e5b6a0b82"), "timeout" => I18n.Get("Timeout", "fa5a417d68d3"),
                        "cancelled" => I18n.Get("Cancelled", "81ed06b1e218"), _ => I18n.Get("Failed call", "879f1b1ea27d") }}" +
                        (recovery.Reason == "sha1-mismatch" ? (" " + I18n.Get("· after SHA-1 deviation", "f06fe2c434e9")) : "") +
                        (recovery.MatchingPeers is int matched ? $" · {matched:N0} appropriate endpoints for {recovery.ResultsReturned:N0} Hits" : "")] : [])
                .Concat((value.AresDownload?.Rounds ?? []).SelectMany(round => new[]
                {
                    $"Ares · Attempt {round.Number} · {AresRoundText(round.State)} · {value.AresDownload?.Route} · {Amount(round.ReusedPrefixBytes)} Acquisition" +
                        (round.PeakParallelRanges > 1 ? $" · {round.PeakParallelRanges} Areas parallel" : "") +
                        (round.DiscardedFileBytes > 0 ? $" · {Amount(round.DiscardedFileBytes)} verworfen" : "")
                }.Concat(round.Verification is { } checkedFile ? new[]
                {
                    $"    SHA-1 {checkedFile.Sha1} · {Amount(checkedFile.Bytes)} Tested",
                    $"    SHA-256 {checkedFile.Sha256}"
                } : []).Concat(round.Sources.Select(source => $"    {source.Endpoint} · {source.WrittenRanges}/{source.RequestedRanges} Areas · " +
                    $"{Amount(source.WrittenBytes)} geschrieben" + (source.ReceivedBytes > source.WrittenBytes
                        ? $" · {Amount(source.ReceivedBytes)} empfangen" : "") + (source.LastError is null ? "" : " · " + source.LastError)))
                    .Concat(round.RecentRanges.TakeLast(3).Select(range =>
                        $"    Area off {Amount(range.Offset)} · {Amount(range.ReceivedBytes)} Received · " +
                        $"{Amount(range.WrittenBytes)} written · {AresRangeText(range.State)}"))))
                .Concat((value.AresDownload?.PreviousRuns ?? []).Reverse().Select(history =>
                {
                    var last = history.Rounds.LastOrDefault();
                    return $"Ares · Previous Transfer · {history.StartedAt?.ToLocalTime():g} · {history.Route ?? "—"}" +
                        (history.FinishedAt is { } ended ? $" · Ended {ended.ToLocalTime():t}" : "") +
                        (history.Id is { } priorId ? $" · ID {priorId}" : "") +
                        (last is null ? "" : $" · {AresRoundText(history.Outcome ?? last.State)} · Dateiposition {Amount(last.CurrentBytes)}");
                }))
                .Concat((value.FastTrackLookups ?? []).TakeLast(4).Select(lookup =>
                    $"FastTrack-Supernode · {lookup.Supernode} · {lookup.Route} · {lookup.Matching}/{lookup.Returned} Hits · " +
                    $"{lookup.UsablePeers} New TCP sources" +
                    (lookup.AlreadyTriedPeers is > 0 ? $" · {lookup.AlreadyTriedPeers:N0} Already tried" : "") +
                    (lookup.Detail is null ? "" : " · " + lookup.Detail)))
                .Concat((value.FastTrackAttempts ?? []).TakeLast(4).Select(attempt =>
                    $"FastTrack · {attempt.Peer} · {attempt.Route ?? "—"} · {Amount(attempt.BytesWritten)} written · {attempt.Detail}" +
                    (attempt.HttpStatus is int httpStatus ? $" · HTTP {httpStatus}" : "") +
                    (attempt.IgnoredDuplicateBytes > 0 ? $" · {Amount(attempt.IgnoredDuplicateBytes)} already existing bytes skipped" : "") +
                    (attempt.RequestedOffset is { } requested && requested != attempt.Offset
                        ? $" · Requested from {Amount(requested)}, written off {Amount(attempt.Offset)}" : "") +
                    (attempt.RetryAt is { } retry ? $" · Back to {retry.ToLocalTime():G}" : "")))
                .Concat((value.FastTrackPeerWaits ?? []).Select(wait => $"FastTrack · {wait.Peer} · Wait until {wait.RetryAt.ToLocalTime():G}" +
                    (wait.Route is null ? "" : $" · reported on {wait.Route}")))
                .Concat((value.GnutellaCandidates ?? []).Select(source => $"Gnutella source   {source.Identity} · {source.Mode} · " +
                    (source.Selected ? I18n.Get("Selected", "569bbd50b0bf") : I18n.Get("Replacement source", "4e8c47f9c9ac")) + (source.Discovery is { } discovery
                        ? $" · Search for {discovery.Route}{(discovery.UdpObserved ? " · UDP" : "")}" +
                            (discovery.Ultrapeers.Length > 0 ? $" · TCP {string.Join(", ", discovery.Ultrapeers)}" : "") : "")))
                .Concat((value.GnutellaPeers ?? []).SelectMany(peer => new[]
                {
                    $"Gnutella-Peer{(peer.Active ? " aktiv" : "")}   {peer.Endpoint} · {peer.RouteName} · " +
                    $"{Amount(peer.BytesWritten)} written · {peer.Status}" +
                    (peer.FoundVia is null ? "" : $" · Source of {peer.FoundVia}") + (peer.RunId is null ? "" : $" · Run {peer.RunId}")
                }.Concat(peer.Thex is { } thex
                    ? [$"    Tiger/THEX · {thex.Detail} · {Amount(thex.VerifiedBytes)} Tested" + (peer.UsedCachedThex ? (" " + I18n.Get("· Hashbaum reused", "26a51d808e06")) : "") +
                        (peer.VerifiedPrefixSkippedBytes > 0 ? $" · {Amount(peer.VerifiedPrefixSkippedBytes)} skipped the received start" : "")] : Array.Empty<string>())
                .Concat(peer.Thex?.Tree is { } tree ? [$"    Hashbaum · {tree.Source} · {tree.Ranges:N0} Areas · SHA-256 {tree.MessageSha256}" +
                    (tree.RootEvidence == "peer-header" ? (" " + I18n.Get("· Tiger checksum from HTTP header", "3de668d8bd68")) : (" " + I18n.Get("· Tiger checksum from search hit", "29eee4cf131d")))] : Array.Empty<string>())
                .Concat(peer.Thex is { Phase: "range-mismatch", DiscardedRangeBytes: > 0 } damagedThex ?
                    [$"    {Amount(damagedThex.DiscardedRangeBytes!.Value)} Bytes discarded after area check"] : Array.Empty<string>())
                .Concat(peer.Thex?.Resume is { } resume ? [$"    Sub-file · {Amount(resume.KeptBytes)} adopted · {Amount(resume.DiscardedBytes)} verworfen"] : Array.Empty<string>())
                .Concat((peer.Push ?? []).Select(step =>
                    $"    {step.At.ToLocalTime():g} · {step.Status}{(step.Endpoint is null ? "" : " · " + step.Endpoint)}"))))
                .Concat((value.GnutellaMojitoLookups ?? []).SelectMany(lookup => new[]
                {
                    $"Mojito {lookup.Kind}   {lookup.Route} · {lookup.Requests.Count(item => item.Response is not null)}/{lookup.Requests.Length} " +
                    $"UDP responses · {lookup.Sources} Sources"
                }.Concat(lookup.Requests.Select(item => $"    {item.Endpoint} · {item.Status}" +
                    (item.IgnoredPackets > 0 ? $" · {item.IgnoredPackets} discarded inappropriate UDP packages" : ""))))));
            if (detail.Text != content && (manual || (!detail.Focused && !find.HasQuery) || detail.Text.Length == 0))
            {
                int start=detail.SelectionStart;
                detail.Text=content;
                if(manual && !find.HasQuery){
                    detail.Select(Math.Min(start,detail.TextLength),0);
                    detail.ScrollToCaret();
                }
            }
        }

        void ShowFastTrackRuns(string[] runs)
        {
            if (runs.Length == 0) return;
            using var dialog = ServicesWindow.Dialog("FastTrack-Transferbelege", new Size(785, 398));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
            layout.RowStyles.Add(new(SizeType.Absolute, 35));
            layout.RowStyles.Add(new(SizeType.Percent, 100));
            layout.RowStyles.Add(new(SizeType.Absolute, 44));
            var choices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Transferlauf" };
            choices.Items.AddRange(runs.Reverse().Cast<object>().ToArray());
            var text = MainWindow.Editor("", multiline: true);
            text.ReadOnly = true;
            text.Dock = DockStyle.Fill;
            text.ScrollBars = ScrollBars.Vertical;
            var buttons = MainWindow.Toolbar(FlowDirection.RightToLeft);
            var closeDialog = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
            closeDialog.DialogResult = DialogResult.Cancel;
            var copy = MainWindow.Button(I18n.Get("Copying the running identifier", "3fad042ee5bc"));
            copy.Click += (_, _) => { if (choices.SelectedItem is string run) Clipboard.SetText(run); };
            buttons.Controls.AddRange([closeDialog, copy]);
            dialog.CancelButton = closeDialog;
            choices.SelectedIndexChanged += (_, _) =>
            {
                if (choices.SelectedItem is not string selected) return;
                try
                {
                    var run = engine.FastTrackRun(id, selected);
                    text.Lines = [$"{run.StartedAt.ToLocalTime():G} · {run.Route}",
                        run.Outcome switch { "verified" => I18n.Get("File ID checked", "d84c52b91d2f"), "peer-wait" => $"Source waits until {run.RetryAt?.ToLocalTime():g}",
                            "cancelled" => "Canceled", "running" => "Active", "interrupted" => I18n.Get("Interrupted", "d8135c8fc9ca"), _ => I18n.Get("Error", "f6cc01cb7edb") },
                        .. run.Lookups.Select(item => $"{item.Supernode} · {item.UsablePeers:N0} {I18n.Get("Sources ·", "a5a93887cef7")} {item.Detail}"),
                        .. run.Peers.SelectMany(item => new[] { $"{item.Peer} · {item.BytesWritten:N0} Bytes · {item.Detail}" }
                            .Concat(item.Verification is { } proof ? DescribeFastTrackVerification(proof) : []))];
                }
                catch (IOException error) { text.Text = I18n.Display(error.Message); }
            };
            choices.SelectedIndex = 0;
            layout.Controls.Add(choices, 0, 0);
            layout.Controls.Add(text, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            dialog.Controls.Add(layout);
            dialog.ShowDialog(this);
        }

        static IEnumerable<string> DescribeFastTrackVerification(FastTrackFileVerification proof)
        {
            if (proof.Hash is { } sample) yield return $"   ID {sample} · {Amount(proof.SampledBytes)} gelesen";
            if (proof.Md5Tree is { } md5) yield return $"   MD5 tree {md5} · Expected {proof.ExpectedMd5Tree}";
            if (proof.Sha256 is { } sha) yield return $"   SHA-256 {sha} · Expected {proof.ExpectedSha256}";
        }

        void ShowUsenetSegments(UsenetTransferAttempt[] attempts)
        {
            var recent = attempts.Where(attempt => attempt.Metrics is { SegmentEventCount: > 0 }).Reverse().ToArray();
            using var dialog = new Form();
            ServicesWindow.Style(dialog, I18n.Get("NNTP segments", "c9cabdc8dea9"), new Size(940, 535));
            var layout = ServicesWindow.Grid(dialog, 3);
            layout.RowStyles[1] = new RowStyle(SizeType.Percent, 100);
            var runs = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = I18n.Get("NZB test", "450e2048c546") };
            runs.Items.AddRange(recent.Select(attempt => $"{attempt.StartedAt.ToLocalTime():g} · {attempt.Id}").ToArray());
            ServicesWindow.Row(layout, I18n.Get("NZB test", "450e2048c546"), runs, 0);
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
            foreach (var (label, width) in new[] { (I18n.Get("File", "e9028a569297"), 175), ("Segment", 70), (I18n.Get("Result", "cd8e22cf7439"), 140),
                ("Server", 170), ("NNTP", 58), (I18n.Get("Data", "43bf4ac31f53"), 90), ("Route", 145), (I18n.Get("Previous transport run", "69f479f37b52"), 205) }) list.Columns.Add(label, width);
            layout.Controls.Add(list, 0, 1);
            layout.SetColumnSpan(list, 2);
            var summary = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
            layout.Controls.Add(summary, 0, 2);
            layout.SetColumnSpan(summary, 2);
            runs.SelectedIndexChanged += (_, _) =>
            {
                if (runs.SelectedIndex < 0 || recent[runs.SelectedIndex].Metrics is not { } evidence) return;
                var rows = evidence.RecentSegments;
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    list.Items.AddRange(rows.Select(item => new ListViewItem(new[]
                    {
                        $"{item.FileNumber} · {item.FileName ?? "–"}",
                        item.SegmentCount > 1 ? $"{item.SegmentNumber}–{item.SegmentNumber + item.SegmentCount - 1}" : item.SegmentNumber.ToString(),
                        item.Outcome switch
                        { "accepted" => I18n.Get("Applied for audit", "40c0c3bdfafb"), "resumed" => I18n.Get("Reused", "2701f5e61ca4"), "missing" => I18n.Get("Missing", "380f98c64bde"),
                            "rejected" => I18n.Get("YENC rejected", "8180d9e3469d"), _ => I18n.Get("Not available", "5db96a2a9332") },
                        item.ResumedFrom is { } source ? (source.Fill ? "Fill · " : "") + source.Host :
                            item.Server is null ? "–" : (item.Fill == true ? "Fill · " : "") + item.Server,
                        item.ReplyCode?.ToString() ?? "–", item.Bytes > 0 ? Amount(item.Bytes) : "–",
                        item.ResumedFrom?.RouteId ?? item.RouteId ?? "–", item.ResumedFrom?.TransportRunId ?? "–"
                    })).ToArray());
                    summary.Text = $"{rows.Length:N0} von {evidence.SegmentEventCount:N0} {I18n.Get("Recently recorded events", "8449d99bd920")}";
                }
                finally { list.EndUpdate(); }
            };
            if (runs.Items.Count > 0) runs.SelectedIndex = 0;
            dialog.ShowDialog(this);
        }

        static IEnumerable<string> UsenetAttemptLines(UsenetTransferAttempt attempt)
        {
            string outcome = attempt.Outcome switch
            {
                "finished" => "Finished", "paused" => "Paused", "running" => "Running", "interrupted" => I18n.Get("Interrupted", "d8135c8fc9ca"),
                "conflict" => I18n.Get("Conflict of objectives", "87ffcb69c9f6"), "failed" => I18n.Get("Error", "f6cc01cb7edb"), "waiting" => "Waiting", "skipped" => "Skipped", _ => attempt.Outcome
            };
            string route = attempt.Mode == "local-verification" ? I18n.Get("Local file checking", "8e43466f4603") :
                attempt.Plan?.Primary?.RouteName ?? attempt.Plan?.JobRouteId ?? "NNTP";
            string articles = attempt.Metrics is { } metrics ?
                " · " + string.Join(" · ", metrics.Sources.Select(source => $"{source.Source.Host} {source.Articles:N0}")
                    .Prepend($"{metrics.ResumedArticles:N0} wiederverwendet")) : "";
            string phase = Engine.UsenetPhaseLabel(attempt.LastPhase) is { } label ? $" · {label}" : "";
            yield return $"NZB test   {attempt.StartedAt.ToLocalTime():g} · {outcome} · {route}{phase}{articles} · ID {attempt.Id}";
            if (attempt.FailureCode is { Length: > 0 } code)
            {
                string reason = code switch
                {
                    "nntp-authentication" => I18n.Get("Server has refused registration", "97c23f546e67"),
                    "nntp-tls" => I18n.Get("TLS check of the news server failed", "04a39ebb7b87"),
                    "nntp-greeting" => I18n.Get("Server has refused to establish the connection", "648e5aa3749f"),
                    "nntp-connection" => I18n.Get("Connection to the news server failed", "32a46bcc3a3f"),
                    "nntp-body-stream" => I18n.Get("Article transmission aborted", "1b01599bf019"),
                    "nntp-timeout" => I18n.Get("Time limit reached for the news server", "d35581236576"),
                    _ => I18n.Get("Attempt failed", "7b265fa23c63")
                };
                yield return $"  Fehlergrund   {reason} ({code})";
            }
            if (attempt.TransportRunId is { } transportId) yield return $"  Transportlauf   {transportId}";
            if (attempt.NzbContentSha256 is { } digest) yield return $"  NZB SHA-256   {digest}";
            if (attempt.Metadata is { } metadata) yield return "  " + UsenetSettingsPanel.DescribeNzbAcquisition(metadata);
            if (attempt.Metrics?.Par2 is { } repair)
            {
                string status = repair.Outcome switch { "finished" => "Finished", "cancelled" => "Canceled", _ => I18n.Get("Error", "f6cc01cb7edb") };
                yield return $"  PAR2 · {status} · {repair.ParityVolumes:N0} Volume · {repair.ReconstructedFiles:N0} Reconstructed · {repair.VerifiedExistingFiles:N0} Confirmed";
                if (repair.FailureCode is { } failure) yield return $"  PAR2 error   {failure}";
            }
            foreach (var resumed in attempt.Metrics?.ResumedSources ?? [])
                yield return $"  From partial file · {(resumed.Origin.Fill ? "Fill" : "Hauptserver")} {resumed.Origin.Host}:{resumed.Origin.Port} · " +
                    $"{resumed.Articles:N0} Article · {Amount(resumed.Bytes)} · {resumed.Origin.RouteId} · Run {resumed.Origin.TransportRunId}";
            foreach (var server in attempt.Metrics?.ServerActivity ?? [])
            {
                var path = server.OpenedPath.Length == 0 ? server.RouteName : string.Join(" → ", server.OpenedPath.Select(hop => hop.Label));
                yield return $"  {(server.Fill ? "Fill" : "Hauptserver")} {server.Host}:{server.Port} · {path} · " +
                    $"{server.SessionsOpened:N0}/{server.SessionRequests:N0} Meetings open · {server.BodyRequests:N0} Artikelanfragen" +
                    (server.ValidatedArticles == 0 && server.RejectedArticles == 0 ? "" : $" · {server.ValidatedArticles:N0} Tested") +
                    (server.RejectedArticles == 0 ? "" : $" · {server.RejectedArticles:N0} with yEnc error") +
                    (server.MissingReplies == 0 ? "" : $" · {server.MissingReplies:N0} fehlend") +
                    (server.BodyReplyCodes.Length > 0 ? " · NNTP " + string.Join(" / ",
                        server.BodyReplyCodes.OrderBy(reply => reply.Code).Select(reply => $"{reply.Code} × {reply.Count:N0}")) :
                        server.LastReply is int reply ? $" · Latest NNTP {reply}" : "") +
                    (server.DiscardedPayloadBytes > 0 ? $" · {Amount(server.DiscardedPayloadBytes)} Useful data rejected" : "") +
                    (server.FailureCodes.Length > 0 ? " · " + string.Join(" / ",
                        server.FailureCodes.OrderBy(failure => failure.Code).Select(failure => $"{failure.Code} × {failure.Count:N0}")) :
                        server.LastFailure is { } failure ? $" · {server.Failures:N0} Error · {failure}" : "");
            }
        }

        static IEnumerable<string> UsenetPlanLines(UsenetRoutePlan? plan)
        {
            if (plan is null) yield break;
            if (plan.Mode == "local-verification") { yield return I18n.Get("NZB Verified local output is accepted", "e07c6ae6ca2b"); yield break; }
            if (plan.Primary is { } primary) yield return Line(primary);
            else yield return I18n.Get("NNTP Plan Main Server is missing", "4a380024a29e");
            foreach (var fill in plan.Fills) yield return Line(fill);

            static string Line(UsenetPlannedServer server)
            {
                var selection = server.Selection switch
                {
                    "disabled" => I18n.Get("Deactivated", "89fc217b35a4"), "excluded-by-job" => I18n.Get("Excluded from the contract", "ee3f7bfedb77"),
                    "different-job-route" => I18n.Get("Other route than the order", "9aec15f863d7"),
                    "wait-for-job-route" => I18n.Get("Wait for route selection", "ee01ff37cb61"),
                    "stored-profile-unresolved" => I18n.Get("Profile currently not resolved", "19f883ee0dfc"),
                    "stored-profile-ineligible" => I18n.Get("Saved profile is not active for NNTP", "8c69e515c186"),
                    _ => server.Fill ? I18n.Get("If the article is missing,", "1c415bc0e858") : I18n.Get("Configured", "f4423a4e3f9c")
                };
                return $"NNTP-Plan {server.Order}   {server.Host}:{server.Port} · {server.RouteName ?? server.JobRouteId ?? I18n.Get("Route at start", "7163bff03f24")}" +
                    $" · Limit {server.Limit} · {selection}";
            }
        }

        static string Amount(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.##} MiB" : $"{bytes / 1024d:0.##} KiB";
        static string Rate(double bytes) => bytes >= 1048576 ? $"{bytes / 1048576d:0.##} MiB/s" : $"{bytes / 1024d:0.##} KiB/s";
        static string Duration(TimeSpan time) => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
        static string AresRoundText(string state) => state switch
        {
            "verified" => I18n.Get("SHA-1 confirmed", "7342d1b93c3d"), "hash-mismatch" => I18n.Get("SHA-1 is different", "4aee9eddde95"), "verifying" => I18n.Get("Testing SHA-1", "e2f002bb8392"),
            "no-source" => I18n.Get("No source provided further areas", "dbd8a6f57262"), "cancelled" => "Canceled",
            "failed" => I18n.Get("Transmission error", "07f60894c160"), _ => I18n.Get("Loads file areas", "5c4bc641baf1")
        };
        static string AresRangeText(string state) => state switch
        {
            "written" => I18n.Get("Written", "708ea5543ba0"), "received" => I18n.Get("Received in memory", "784bc11d87bc"), "discarded" => I18n.Get("And then, they rejected it.", "b5aea97e7a1e"),
            "cancelled" => "Canceled", "failed" => "Quellfehler", _ => I18n.Get("Requested", "f3683ed5bb6c")
        };
        static string ArchiveText(ArchiveTaskStatus? item) => item?.Status switch
        {
            "waiting" => I18n.Get("Wait for unpacking", "f138ebb847b6"),
            "running" => item.Progress is { } progress
                ? $"{progress.CompletedArchives}/{progress.TotalArchives} Archive · {progress.Files} Files · {Amount(progress.WrittenBytes)}" +
                  (progress.VerifiedExistingFiles == 0 ? "" : $" · {progress.VerifiedExistingFiles} already existing and tested") +
                  (progress.CurrentArchive is { } archive ? " · " + archive : "")
                : I18n.Get("Unpacked", "af5c66a0f305"),
            "finished" => $"{item.Files} Files" +
                (item.Progress?.VerifiedExistingFiles is > 0 and var verified ? $" · {verified} Existing tests" : "") +
                (item.Folder is string folder ? $" · {folder}" : ""),
            "failed" => item.Error ?? I18n.Get("Unpacking failed", "14bdccb6c958"),
            "password" => item.Error ?? I18n.Get("Archive password required", "066d19457706"),
            "cancelled" => $"Aborted · {item.Error}", _ => "—"
        };
    }

    private sealed class DownloadSpeedChart : Control
    {
        private DownloadSpeedSample[] samples = [];

        public DownloadSpeedChart()
        {
            AccessibleName = I18n.Get("Speed curve", "1330910358bf");
            AccessibleRole = AccessibleRole.Graphic;
            BackColor=DesktopAppearance.Current.Surface;
            AccessibleDescription=I18n.Get("No measurement points yet.", "292d2e88f69b");
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public void UpdateSamples(DownloadSpeedSample[] values)
        {
            if (samples.SequenceEqual(values)) return;
            samples = values;
            AccessibleDescription = samples.Length == 0 ? I18n.Get("No measurement points yet.", "292d2e88f69b") :
                $"{I18n.Get("Point", "d6d519322a6a")} {samples.Max(item => item.Rate) / 1024:0.0} {I18n.Get("KiB per second.", "86254b35ef3f")} {samples.Length} {I18n.Get("Measurement points.", "543b2ab15efb")}";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int left=12,top=Font.Height+14;
            int width = ClientSize.Width - 24, height = ClientSize.Height - top - 15;
            if (width <= 0 || height <= 0) return;
            var peak = samples.Select(point => point.Rate).DefaultIfEmpty(0).Max();
            var title = samples.Length == 0 ? I18n.Get("No speed measurement yet", "bb156b452ac8") : $"Speed curve · Peak {peak / 1024:0.0} KiB/s";
            TextRenderer.DrawText(e.Graphics, title, Font, new Point(left, 7), DesktopContrast.Readable(DesktopAppearance.Current.Text,BackColor));
            if (samples.Length == 0) return;
            using var grid = new Pen(DesktopAppearance.Current.Border);
            foreach (var factor in new[] { 0, .5, 1 })
            {
                float y = top + (float)(factor * height);
                e.Graphics.DrawLine(grid, left, y, left + width, y);
            }
            var first = samples[0].At;
            double span = Math.Max(1, (samples[^1].At - first).TotalSeconds);
            var points = samples.Select(sample => new PointF(left + (float)(width * Math.Clamp((sample.At - first).TotalSeconds / span, 0, 1)),
                top + height - (float)(height * sample.Rate / Math.Max(1, peak)))).ToArray();
            using var line = new Pen(DesktopContrast.Readable(DesktopAppearance.Current.Accent,BackColor,3), 2);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            if (points.Length > 1) e.Graphics.DrawLines(line, points);
            else e.Graphics.DrawEllipse(line, points[0].X - 2, points[0].Y - 2, 4, 4);
        }
    }
}
