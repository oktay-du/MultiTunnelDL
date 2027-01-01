using MultiTunnelDL.Core;

internal sealed class ContentPackageWindow : Form
{
    private readonly ContentExportMenu exports;
    private readonly Engine engine;
    private readonly string id;
    private readonly CheckBox extracted = new() { Text = I18n.Get("List unpacked files of this order", "da1b23dfe915"), AutoSize = true };
    private readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        CheckBoxes = true, MultiSelect = false, HideSelection = false, AccessibleName = I18n.Get("Members of the local package", "a8211b47e1d1"),
        BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text };
    private readonly Label status = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private readonly Button review = MainWindow.Button(I18n.Get("Checking selection", "f4773ba0a485"), true);
    private readonly Button save = MainWindow.Button(I18n.Get("Save the choice", "f721d3b8c314"));
    private readonly Button forget = MainWindow.Button(I18n.Get("Resolve the problem of assignment", "004b50e10d0e"));
    private readonly Button plan = MainWindow.Button(I18n.Get("Checking for moving", "7078b26a0818"));
    private readonly Button networks = MainWindow.Button(I18n.Get("Checking packet networks", "3fe7b18f663c"));
    private readonly Button checks = MainWindow.Button("Dateihinweise");
    private PackageReview? findings;
    private readonly TextBox details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, AccessibleName = I18n.Get("Package verification result", "dbdeb6d184ba"), BackColor = DesktopAppearance.Current.Surface,
        ForeColor = DesktopAppearance.Current.Text, MaxLength = 0, Visible = false };
    private readonly TextBox destination = new() { Dock = DockStyle.Fill, AccessibleName = I18n.Get("Optional local upload folder", "8b94d7159282"),
        PlaceholderText = I18n.Get("Optional upload folder for the saved selection", "7621b23d5018") };
    private readonly Button browse = MainWindow.Button(I18n.Get("Select the folder …", "72565d7ea192"));
    private readonly Button cancel = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
    private readonly CancellationTokenSource lifetime = new();
    private ContentPackageView? view;
    private string? revision;
    private bool working;
    private bool updating;

    internal ContentPackageWindow(Engine engine, DownloadItem job)
    {
        this.engine = engine;
        id = job.Id;
        ServicesWindow.Style(this, (I18n.Get("Select the package ·", "292db8758ddb") + " ") + Path.GetFileName(job.File), new Size(975, 640));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(710, 425);
        MaximizeBox = true;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 6 };
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++)
            grid.RowStyles.Add(new(i == 2 ? SizeType.Percent : SizeType.AutoSize, i == 2 ? 100 : 0));
        var heading = MainWindow.MakeLabel(I18n.Get("At least one file of the selected order is ticked. The assignment remains local. Files are neither moved nor published.", "9ceb9188b530"), DesktopAppearance.Current.Text);
        status.UseMnemonic = false;
        grid.SizeChanged += (_, _) => status.MaximumSize = heading.MaximumSize = new(Math.Max(480, grid.ClientSize.Width - 54), 0);
        extracted.Visible = job.Archive is { Status: "finished", Files: > 0 };
        list.Columns.Add(I18n.Get("File in package", "e4ddd2f3a087"), 390);
        list.Columns.Add(I18n.Get("Origin", "514fce97d257"), 125);
        list.Columns.Add(I18n.Get("Contract", "60c8820ffaf3"), 315);
        list.ItemChecked += (_, _) =>
        {
            if (working || updating) return;
            revision = null;
            findings = null;
            status.Text = $"{list.CheckedItems.Count} {I18n.Get("Testing required before storage.", "33f6f024bd5c")}";
            Buttons();
        };
        extracted.CheckedChanged += async (_, _) => { if (!working) await Execute("options"); };
        review.Click += async (_, _) => await Execute("preview");
        checks.Click += (_, _) =>
        {
            if (findings == null || working) return;
            list.Visible = false;
            details.AccessibleName = I18n.Get("Package check", "a846c7da5113");
            details.Text = PackageChecks.Describe(findings);
            details.Visible = true;
            details.Select(0,0);
            details.ScrollToCaret();
            status.Text = I18n.Get("Only the current selection. No change to files or shares.", "2302a58bda6b");
            Buttons();
            details.Focus();
        };
        save.Click += async (_, _) => await Execute("save");
        networks.Click += async (_, _) => await Execute("slots");
        var target = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1 };
        target.ColumnStyles.Add(new(SizeType.Percent, 100));
        target.ColumnStyles.Add(new(SizeType.AutoSize));
        target.ColumnStyles.Add(new(SizeType.AutoSize));
        target.Controls.Add(destination, 0, 0);
        target.Controls.Add(browse, 1, 0);
        target.Controls.Add(plan, 2, 0);
        destination.TextChanged += (_, _) => Buttons();
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { Description = I18n.Get("Select existing local upload folders for preview", "a9f533a84e21"),
                ShowNewFolderButton = false, UseDescriptionForTitle = true };
            if (picker.ShowDialog(this) == DialogResult.OK) destination.Text = picker.SelectedPath;
        };
        plan.Click += async (_, _) =>
        {
            if (!details.Visible) { await Execute("relocation-preview"); return; }
            details.Visible = false;
            details.Clear();
            list.Visible = true;
            status.Text = findings == null ? $"{I18n.Get("Stored ·", "a24d121fda34")} {view?.SavedCount} {I18n.Get("Files ·", "ecc4b8a1c48d")} {view?.SavedKey}" :
                $"{I18n.Get("Selection checked ·", "36ee4ea77222")} {findings.Files.Length} {I18n.Get("Files · Assignment only after saving.", "d468af03af85")}";
            Buttons();
            destination.Focus();
        };
        forget.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Solve only the saved assignment? All files remain.",
                "Local package", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                await Execute("forget");
        };
        cancel.Click += (_, _) => Close();
        var buttons = MainWindow.Toolbar();
        buttons.WrapContents = true;
        exports=new(this,engine,id,async target=>{
            if(working || view?.SavedRevision==null || view.SavedKey==null || !networks.Enabled)return;
            working=true; Buttons();
            try{await ContentExportMenu.Write(this,engine,new(id,view.SavedKey,target,view.SavedRevision,extracted.Checked),status,lifetime.Token);}
            finally{working=false;if(!IsDisposed)Buttons();}
        });
        buttons.Controls.AddRange([review, checks, save, networks, exports.Button, forget, cancel]);
        grid.Controls.Add(heading, 0, 0);
        grid.Controls.Add(extracted, 0, 1);
        var center = new Panel { Dock = DockStyle.Fill };
        center.Controls.AddRange([list, details]);
        grid.Controls.Add(center, 0, 2);
        grid.Controls.Add(status, 0, 3);
        grid.Controls.Add(target, 0, 4);
        grid.Controls.Add(buttons, 0, 5);
        Controls.Add(grid);
        Shown += async (_, _) => await Execute("options");
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => lifetime.Dispose();
        Buttons();
    }

    private void Buttons()
    {
        var editing = !working && !details.Visible;
        list.Enabled = extracted.Enabled = editing;
        forget.Enabled = editing && view?.SavedRevision != null;
        review.Enabled = editing && list.CheckedItems.Count is > 0 and <= 200;
        save.Enabled = editing && revision != null;
        checks.Enabled = editing && findings != null && revision != null;
        browse.Enabled = destination.Enabled = editing;
        plan.Text = details.Visible ? I18n.Get("Back to the Selection", "d1ccdef9b489") : I18n.Get("Checking for moving", "7078b26a0818");
        networks.Enabled = editing && view?.SavedRevision != null &&
            list.CheckedItems.Count == view.SavedCount && view.Options.Where(o => o.Saved).Select(o => o.Choice)
                .ToHashSet(StringComparer.Ordinal).SetEquals(list.CheckedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!));
        exports.Button.Enabled=networks.Enabled;
        plan.Enabled = details.Visible || networks.Enabled && !string.IsNullOrWhiteSpace(destination.Text);
        cancel.Text = working ? I18n.Get("Cancel", "f7ff1178af20") : I18n.Get("Close", "b808f6e97075");
    }

    private void Populate(ContentPackageView result)
    {
        updating = true;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var option in result.Options)
            {
                var label = option.Kind == "extracted" ? I18n.Get("Unpacked", "a1757067b116") : option.JobId == id ? I18n.Get("Source file", "9c4bf348aa02") : "Download";
                list.Items.Add(new ListViewItem(new[] { option.Name, label, option.JobId })
                    { Checked = option.Saved, Tag = option.Choice });
            }
        }
        finally { list.EndUpdate(); updating = false; }
    }

    private async Task Execute(string mode)
    {
        if (working) return;
        var keys = list.CheckedItems.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToArray();
        var expected = mode is "forget" or "relocation-preview" or "slots" ? view?.SavedRevision : revision;
        findings = null;
        revision = null;
        working = true;
        Buttons();
        status.Text = mode == "options" ? I18n.Get("Available files are determined …", "2d1643838ca0") : I18n.Get("Local selection will be checked …", "153c35d33d0c");
        try
        {
            var result = await engine.ContentPackage(new(id, mode, extracted.Checked,
                mode is "save" or "preview" ? keys : null, expected,
                mode == "relocation-preview" ? destination.Text : null), lifetime.Token);
            if (IsDisposed || Disposing) return;
            if (result.Relocation != null || result.Slots != null)
            {
                if (result.Relocation is { } move)
                {
                    status.Text = move.CanStage ? I18n.Get("Pre-examination without conflict. Nothing has been postponed.", "fb474c52b3d1") :
                        I18n.Get("Moving blocked. Nothing was postponed.", "fa312b4ddbfe");
                    details.AccessibleName = I18n.Get("Result of the moving preview", "3e9bfae0d442");
                    details.Text = RelocationDetails(move, destination.Text);
                }
                else
                {
                    status.Text = I18n.Get("Local matching of the saved selection. No network search or publication.", "f218cac6be83");
                    details.AccessibleName = I18n.Get("Networks and local parcel receipts", "13773931aec4");
                    details.Text = PackageNetworkDetails(result.Slots!, result.SavedKey!);
                }
                list.Visible = false;
                details.Visible = true;
                details.Select(0, 0);
                details.ScrollToCaret();
                details.Focus();
                return;
            }
            if (mode == "preview")
            {
                revision = result.Revision;
                findings = result.Review;
                status.Text = $"{result.Preview!.Files.Length} {I18n.Get("Files ·", "ecc4b8a1c48d")} {result.Preview.Length:N0} Byte · {result.Preview.Key}" +
                    (findings == null ? "" : $"\nDateihinweise · {findings.NamedSamples} Sample names · {findings.IdenticalCopies} Duplicates · {findings.CautionCount} special file types") +
                    (result.SavedKey == null ? "" : ("\n" + I18n.Get("Save replaces the previous selection for this job.", "4012b3df8756")));
                return;
            }
            if (mode == "forget") result = await engine.ContentPackage(new(id, Extracted: extracted.Checked), lifetime.Token);
            if (IsDisposed || Disposing) return;
            view = result;
            if (mode != "save") Populate(result);
            status.Text = result.SavedKey == null ? I18n.Get("No assignment is yet stored.", "8b897563dbab") :
                $"{I18n.Get("Stored ·", "a24d121fda34")} {result.SavedCount} {I18n.Get("Files ·", "ecc4b8a1c48d")} {result.SavedKey}" +
                (list.CheckedItems.Count == result.SavedCount ? "" : ("\n" + I18n.Get("Not all saved files are visible. Check unpacked files or missing orders.", "4d3338c879c1")));
        }
        catch (OperationCanceledException) { if (!IsDisposed) status.Text = I18n.Get("Examination terminated.", "fb92ff6b7bd6"); }
        catch (Exception error)
        {
            if (IsDisposed || Disposing) return;
            if (mode == "options") { view = null; list.Items.Clear(); }
            status.Text = I18n.Display(error.Message);
        }
        finally
        {
            working = false;
            if (!IsDisposed && !Disposing) Buttons();
        }
    }

    private static string PackageNetworkDetails(ContentSlot[] slots, string key)
    {
        var lines = new List<string> { I18n.Get("Networks of the package", "e21fb363f714"), key, "",
            I18n.Get("The origin of the initial contract is first, and individual references do not occupy a complete package.", "998790985316"),
            I18n.Get("Only already indexed, suitable downloads have been compared. The accessibility of other sources is unchecked.", "d56af41bb06d") };
        foreach (var slot in slots)
        {
            lines.Add("");
            lines.Add(slot.Name + (slot.Original ? " · Ausgangsauftrag" : "") + " · " + slot.Detail);
            foreach(var capability in slot.Capabilities)
                lines.Add($"    {capability.Title} · {capability.State}");
            foreach (var match in slot.Findings)
            {
                lines.Add($"    {match.Provider} · {match.Name}");
                if (match.Reference != null) lines.Add("    " + match.Reference);
            }
        }
        return string.Join("\r\n", lines);
    }

    private static string RelocationDetails(RelocationPreview result, string folder)
    {
        var header = result.CanStage ? I18n.Get("Preliminary examination without conflict", "8ff491ecceb0") : I18n.Get("Moving blocked", "1c087be9105b");
        var summary = $"{header} · {result.Members.Length} Dateien\r\nZielordner   {folder}\r\n" +
            $"Needed   {result.RequiredBytes:N0} Byte · Free   {result.AvailableBytes:N0} Byte" +
            (result.SpaceSufficient ? "" : ("    " + I18n.Get("· Space is not enough", "12d5baec9e14")));
        var lines = result.Members.Select(m => $"{m.Name}    ·    {m.Bytes:N0} Byte    ·    " +
            (m.CrossVolume ? "Laufwerkswechsel" : I18n.Get("Same drive", "b7a82fece54e")) +
            (m.Conflict is null ? "" : "    ·    " + m.Conflict) + (m.Dependency is null ? "" : "    ·    " + m.Dependency));
        var scenarios = result.Simulations.Select(s =>
            $"{s.Label}\r\n    {s.RestoredReferences.Length} reset references, " +
            $"{s.RevertedCopies.Length} von {s.Staged} Copies withdrawn." +
            (s.ReferencesRestored ? "" : (" " + I18n.Get("Check the reference manually.", "7610a753fd5c"))) +
            (s.NeedsReview ? ("\r\n    " + I18n.Get("Keep the goal and check ·", "eb77fbc493c9") + " ") + string.Join(", ", s.PreservedTargets) : ""));
        return summary + "\r\n\r\n" + string.Join("\r\n", lines) +
                "\r\n\r\n" + string.Join("\r\n\r\n", result.Notes) + (result.RollbackOrder.Length == 0 ? "" :
                ("\r\n\r\n" + I18n.Get("Back processing simulated · no file changes", "ea3c968e7e59") + "\r\n\r\n") + string.Join("\r\n\r\n", scenarios) +
                ("\r\n\r\n" + I18n.Get("Order of reversal", "b66dfc70677d") + "\r\n") + string.Join("\r\n", result.RollbackOrder));
    }
}
