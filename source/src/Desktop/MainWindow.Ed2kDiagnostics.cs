using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void ShowEd2kDiagnostics(string id)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("MultiTunnelDL · eD2k sources and parts", "39d1f9018fa3"), new Size(865, 470));
        dialog.FormBorderStyle = FormBorderStyle.Sizable;
        dialog.MinimumSize = new(610, 330);
        var summary = MakeLabel("", Muted);
        summary.Dock = DockStyle.Top;
        summary.AutoSize = false;
        summary.Height = 50;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var sources = AddTab(I18n.Get("Sources", "c7860048458f"), CreateList((I18n.Get("Network", "e44dfb1f2b54"), 155), (I18n.Get("Endpoint", "fb86696e7b1c"), 200),
            ("Status", 180), (I18n.Get("Tested parts", "e0b2fe4224f5"), 106), (I18n.Get("Tested bytes", "dd48371013d7"), 110)));
        var parts = AddTab(I18n.Get("Tested parts", "e0b2fe4224f5"), CreateList((I18n.Get("Part", "640b818d3082"), 62), ("Dateiposition", 120),
            ("Bytes", 96), (I18n.Get("Test", "ffdca298a34e"), 128), (I18n.Get("Reference", "e6d68321c202"), 154), (I18n.Get("Endpoint", "fb86696e7b1c"), 180)));
        var attempts = AddTab(I18n.Get("Recent swelling tests", "896aec347db5"), CreateList((I18n.Get("Endpoint", "fb86696e7b1c"), 192), (I18n.Get("Network", "e44dfb1f2b54"), 128), (I18n.Get("Starting position", "e50620dd7411"), 90),
            (I18n.Get("Confirmed until", "b1c1a1096b91"), 94), (I18n.Get("Rejected", "54730c6647cb"), 85), (I18n.Get("Skipped mirrors", "f2759d8f7278"), 128), (I18n.Get("Result", "cd8e22cf7439"), 100)));
        var history = AddTab(I18n.Get("Test procedure", "df5985b8cd62"), CreateList((I18n.Get("Time", "74f24931f4dc"), 141), ("Route", 185), ("Status", 100),
            (I18n.Get("Parts", "28ebdbb0ffec"), 65), (I18n.Get("Tested bytes", "dd48371013d7"), 104), (I18n.Get("Sources", "c7860048458f"), 165), (I18n.Get("Locally discarded", "005c2e209696"), 111), (I18n.Get("Running Identification", "fb57860bcdfc"), 266)));
        history.DoubleClick += (_, _) => Safe(() =>
        {
            if (history.SelectedItems.Count != 1) return;
            var runId = history.SelectedItems[0].SubItems[7].Text;
            if (runId == "—") { Report(I18n.Get("This older test run has no running identifier.", "91faf866d0e2")); return; }
            var receipt = engine.Ed2kVerificationReceipt(id, runId);
            ShowEd2kPartRanges(dialog, receipt);
        });
        dialog.Controls.Add(tabs);
        dialog.Controls.Add(summary);

        using var refresh = new System.Windows.Forms.Timer { Interval = 850 };
        refresh.Tick += (_, _) => Fill();
        Fill();
        dialog.Shown += (_, _) => refresh.Start();
        dialog.ShowDialog(this);

        ListView AddTab(string name, ListView list)
        {
            var page = new TabPage(name) { BackColor = Surface, Padding = new(8) };
            page.Controls.Add(list);
            tabs.TabPages.Add(page);
            return list;
        }

        void Fill()
        {
            Ed2kDownloadDiagnostics status;
            try { status = engine.Ed2kDiagnosticStatus(id); }
            catch (FormatException)
            {
                refresh.Stop();
                summary.Text = I18n.Get("The eD2k job has been removed.", "cf57b888b5be");
                return;
            }
            summary.Text = status.FileSize is not long size ? I18n.Get("Here, sources and test data from the current program run appear.", "13c863b2ff14")
                : $"{status.Route} · {status.VerifiedBytes:N0} / {size:N0} Bytes tested" +
                    (status.FileHashVerified ? (" " + I18n.Get("· File checksum confirmed", "d68532aed467")) : "") +
                    (status.ResumeCheck is { } local ? $" · {local.VerifiedBytes:N0} Bytes locally acquired" : "");
            UpdateRows(sources, status.Sources.Select(source => (source.Kind + "|" + source.Endpoint, new[] {
                source.Kind, source.Endpoint, source.Status, source.VerifiedParts.ToString("N0"), source.VerifiedBytes.ToString("N0") })));
            UpdateRows(parts, status.Parts.Select(part => (part.Index.ToString(), new[] {
                (part.Index + 1).ToString("N0"), part.Offset.ToString("N0"), part.Bytes.ToString("N0"),
                part.Verification, part.Kind, part.Endpoint ?? "–" })));
            UpdateRows(attempts, status.Attempts.Select((source, index) => (index.ToString(), new[]
            {
                source.Endpoint, source.Kind, source.RequestedOffset.ToString("N0"), source.RetainedThrough.ToString("N0"),
                source.DiscardedWrittenBytes.ToString("N0"), source.IgnoredMirrorPrefixBytes.ToString("N0"),
                source.Outcome switch
                { "verified" => I18n.Get("Verified", "db2c6cfa22de"), "timed-out" => I18n.Get("Timeout", "fa5a417d68d3"), "cancelled" => "Canceled",
                  "rejected" => I18n.Get("Rejected", "a9148e8654e8"), "interrupted" => I18n.Get("Interrupted", "d8135c8fc9ca"), _ => source.Outcome }
            })));
            UpdateRows(history, status.Runs.Reverse().Select(run => (run.StartedAt.ToString("O"), new[]
            {
                run.FinishedAt.ToLocalTime().ToString("g"), run.Route, run.Outcome switch
                { "finished" => "Finished", "paused" => "Paused", "failed" => I18n.Get("Error", "f6cc01cb7edb"), "waiting" => "Waiting",
                  "conflict" => I18n.Get("Conflict of objectives", "87ffcb69c9f6"), "skipped" => "Skipped", _ => run.Outcome },
                run.Sources.Sum(source => source.Parts).ToString("N0"), run.Sources.Sum(source => source.Bytes).ToString("N0"),
                string.Join(", ", run.Sources.Select(source => $"{source.Kind} {source.Parts:N0}")),
                run.ResumeCheck?.DiscardedBytes.ToString("N0") ?? "—", run.RunId ?? "—"
            })));
        }
    }
    private static void ShowEd2kPartRanges(Form owner, Ed2kVerificationRun receipt)
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("eD2k · sub-areas tested", "80f7e46ae33c"), new Size(790, 350));
        var table = CreateList((I18n.Get("Sub-area", "0a6cd862eff3"), 120), ("Startbyte", 95), ("Bytes", 100), (I18n.Get("Test", "ffdca298a34e"), 135),
            (I18n.Get("Source", "0378894a522e"), 130), (I18n.Get("Endpoint", "fb86696e7b1c"), 168));
        table.Dock = DockStyle.Fill;
        foreach (var range in receipt.PartRanges ?? [])
        {
            string part = range.PartCount == 1 ? (range.FirstPart + 1).ToString("N0") :
                $"{range.FirstPart + 1:N0}–{range.FirstPart + range.PartCount:N0}";
            table.Items.Add(new ListViewItem([part, range.Offset.ToString("N0"), range.Bytes.ToString("N0"), range.Verification,
                range.Kind, range.Endpoint ?? "—"]));
        }
        var note = MakeLabel(receipt.PartRanges is null ? I18n.Get("In this older run, only total values per source were stored.", "fe8d82925ab1") :
            $"{receipt.PartRanges.Length:N0} von {receipt.PartRangeCount:N0} {I18n.Get("Partial areas · Run", "274d2aa178e0")} {receipt.RunId}", Muted);
        note.Dock = DockStyle.Top;
        dialog.Controls.Add(table);
        dialog.Controls.Add(note);
        dialog.ShowDialog(owner);
    }
}
