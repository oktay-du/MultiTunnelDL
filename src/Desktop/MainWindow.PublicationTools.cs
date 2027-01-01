using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private Button? publishingNav;

    private DownloadItem? SelectedCompletedJob() => publishingRows is { } list && Selected(list) is { } id
        ? (current ?? engine.Snapshot()).Jobs.FirstOrDefault(job => job.Id == id && job.Status == "Finished")
        : null;

    private void ShowContentSlots()
    {
        if (SelectedCompletedJob() is not { } job) { Report(I18n.Get("Select a finished download in the library.", "c5c57d5a5343")); return; }
        OpenNetworkSlots(job.Id);
    }

    private void OpenNetworkSlots(string id)
    {
        using var dialog = new ContentSlotsWindow(engine, id, review =>
        {
            var item = engine.Snapshot().Jobs.FirstOrDefault(j => j.Id == id && Engine.IsLibraryDownload(j))
                ?? throw new IOException(I18n.Get("Order no longer available.", "9ff4d2981270"));
            return StartPublication(item.File, review: review);
        });
        dialog.ShowDialog(this);
        RefreshPublicationRows();
    }

    private async Task CopyCompletedEd2kLink()
    {
        if (SelectedCompletedJob() is not { } job || !File.Exists(job.File)) return;
        try
        {
            var file = await Ed2kFile.Read(job.File, null, CancellationToken.None);
            if (IsDisposed) return;
            Clipboard.SetText(file.Link);
            Report(I18n.Get("Availability requires an offering eD2k client.", "839220968eb6"));
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }

    private void ShowCompletedFileChecks()
    {
        if (SelectedCompletedJob() is not { } job || !File.Exists(job.File)) return;
        using var dialog = new FileReviewWindow(engine,job);
        var actions=dialog.Actions;
        var status=dialog.Status;
        using var closing=new CancellationTokenSource();
        dialog.FormClosing+=(_,_)=>closing.Cancel();
        var verifyFastTrack = Button(I18n.Get("Check the FastTrack identifier", "8d2e461e256a"));
        verifyFastTrack.Visible = job.Kind == "fasttrack";
        var verifyAres = Button(I18n.Get("Check Ares checksum", "c6ec20116f64"));
        verifyAres.Visible = job.Kind == "ares";
        actions.Controls.AddRange([verifyFastTrack, verifyAres]);
        verifyFastTrack.Click += async (_, _) =>
        {
            verifyFastTrack.Enabled = false;
            status.Text = I18n.Get("Check the local file …", "693e51b020f4");
            try
            {
                var check = await Engine.VerifyFastTrackFile(new(job.File, job.Url, job.ExpectedChecksum), closing.Token);
                if (dialog.IsDisposed) return;
                status.Text = check.Outcome switch
                {
                    "verified" when check.Sha256 is not null => "FastTrack identifier and full SHA-256 match.",
                    "verified" when check.Md5Tree is not null => I18n.Get("FastTrack identifier and MD5 tree match.", "11095e1c5f5c"),
                    "verified" => $"{I18n.Get("FastTrack identifier matches ·", "e74a9ef32f48")} {check.SampledBytes:N0} Stichprobenbytes.",
                    "size-mismatch" => I18n.Get("The file size deviates from the specification.", "a9eccd087444"),
                    "md5tree-mismatch" => I18n.Get("The MD5 tree deviates from the specification.", "9cfb26c7a140"),
                    "sha256-mismatch" => "The complete SHA-256 deviates from the specification.",
                    _ => I18n.Get("The FastTrack identifier deviates from the specification.", "6728427ff2ef")
                };
            }
            catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { if (!dialog.IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!dialog.IsDisposed) verifyFastTrack.Enabled = true; }
        };
        verifyAres.Click += async (_, _) =>
        {
            verifyAres.Enabled = false;
            status.Text = I18n.Get("Check the local file …", "693e51b020f4");
            try
            {
                var expected = job.ExpectedChecksum;
                var check = await Engine.VerifyAresFile(new(job.File, job.Url,
                    expected?.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase) == true ? expected : null), closing.Token);
                if (!dialog.IsDisposed) status.Text = check.Outcome switch
                {
                    "verified" => (I18n.Get("Ares file fully checked. SHA-256", "e3e45cfe7856") + " ") + check.Sha256,
                    "size-mismatch" => I18n.Get("The file size does not match the Ares link.", "204e8c9d6eeb"),
                    "sha256-mismatch" => "The expected SHA-256 does not match.",
                    _ => I18n.Get("The SHA-1 does not match the Ares link.", "bc89f773321e")
                };
            }
            catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { if (!dialog.IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!dialog.IsDisposed) verifyAres.Enabled = true; }
        };
        dialog.ShowDialog(this);
    }

    internal static async Task<string> ScanInDefender(string path, CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Defender");
        var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Microsoft", "Windows Defender", "Platform");
        var command = (Directory.Exists(platform) ? Directory.EnumerateDirectories(platform)
            .OrderByDescending(folder => Version.TryParse(Path.GetFileName(folder).Split('-')[0], out var version) ? version : new Version())
            .Select(folder => Path.Combine(folder, "MpCmdRun.exe")).FirstOrDefault(File.Exists) : null)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        if (!File.Exists(command)) return "unavailable";
        bool elevated = Program.IsAdministrator();
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = !elevated,
            Verb = elevated ? "" : "runas",
            CreateNoWindow = elevated,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var argument in new[] { "-Scan", "-ScanType", "3", "-File", path, "-DisableRemediation" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException(I18n.Get("Defender could not be started.", "dc352594983f"));
        await process.WaitForExitAsync(token);
        return process.ExitCode switch {0=>"no-findings",2=>"alert-or-error",_=>"error"};
    }

    private static void OpenWithWindows(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private void ShowCompletedMedia()
    {
        if (SelectedCompletedJob() is not { } job || !File.Exists(job.File)) return;
        using var dialog = new PublicationMediaWindow(engine, job);
        dialog.ShowDialog(this);
    }
}
