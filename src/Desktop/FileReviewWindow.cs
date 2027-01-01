using MultiTunnelDL.Core;

internal sealed partial class FileReviewWindow:Form
{
    private readonly Engine engine;
    private readonly DownloadItem job;
    private readonly Label checksum=Result(),signature=Result(),scanner=Result(),online=Result();
    private readonly TextBox sha=new(){ReadOnly=true,Dock=DockStyle.Fill,AccessibleName="SHA-256",Font=new Font("Consolas",10)};
    private readonly CancellationTokenSource closing=new();
    private CancellationTokenSource? active;
    private readonly Button cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    internal FlowLayoutPanel Actions {get;}=MainWindow.Toolbar();
    internal Label Status {get;}
    private string lastSummary=I18n.Get("No local test result yet.", "2938c93a0e57");
    private static Label Result()=>new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false,Text=I18n.Get("Not yet tested", "c40a76b329df")};
    internal FileReviewWindow(Engine engine,DownloadItem job)
    {
        this.engine=engine;
        this.job=job;
        ServicesWindow.Style(this,I18n.Get("Check the file", "cab533ca5adb"),new Size(822,560));
        FormBorderStyle=FormBorderStyle.Sizable;
        Status=new SnapshotStatus(()=>lastSummary){UseMnemonic=false,AutoSize=true};
        DesktopAccess.Status(Status,"reviewStatus",I18n.Get("Test status", "663c7285639e"));
        var layout=ServicesWindow.Grid(this,13);
        var file=Result();file.Text=Engine.TaskName(job);
        ServicesWindow.Row(layout,I18n.Get("File", "e9028a569297"),file,0);
        ServicesWindow.Row(layout,"SHA-256",sha,1);
        ServicesWindow.Row(layout,I18n.Get("Integrity", "c4e8b96bfecb"),checksum,2);
        ServicesWindow.Row(layout,I18n.Get("Windows signature", "a7bc09dfb983"),signature,3);
        ServicesWindow.Row(layout,"Microsoft Defender",scanner,4);
        ServicesWindow.Row(layout,"VirusTotal",online,5);
        var hashOnly=SelectionAccess.Button("reviewHash",I18n.Get("Only checksum", "f70861ad30b5"),I18n.Get("Calculates locally SHA-256 and checks an existing default.", "1ab470c243a0"));
        hashOnly.Click+=async(_,_)=>await Run(ct=>engine.InspectFile(job.Id,false,ct));
        var local=MainWindow.Button(I18n.Get("Checksum and signature", "9d1514b6c649"));
        var scan=MainWindow.Button(I18n.Get("Request the Defender …", "cbce11e83a9f"));
        Actions.WrapContents=true;
        Actions.Dock=DockStyle.Fill;
        var lookup=MainWindow.Button(I18n.Get("VirusTotal report …", "90212bee2731"));
        var access=MainWindow.Button(I18n.Get("API access …", "f80d80fc2172"));
        file.Name="reviewFile";
        sha.Name="reviewDigest";
        checksum.Name="reviewIntegrity";
        signature.Name="reviewSignature";
        scanner.Name="reviewScanResult";
        online.Name="reviewReportResult";
        local.Name="reviewLocal";
        scan.Name="reviewScan";
        lookup.Name="reviewReport";
        access.Name="reviewKey";
        scan.AccessibleDescription=I18n.Get("Opens a query for Microsoft Defender. The virus scanner can use cloud services.", "a9735116fb7c");
        lookup.AccessibleDescription=I18n.Get("For a new query, SHA-256 and the API key are sent to VirusTotal.", "dadcac804e16");
        Actions.Controls.AddRange([hashOnly,local,scan,lookup,access]);
        lookup.Click+=async(_,_)=>await Run(RequestReport);
        access.Click+=(_,_)=>ManageKey();
        ServicesWindow.Row(layout,I18n.Get("Test procedure", "11ae5b04408e"),Actions,6);
        var option=new CheckBox{Text=I18n.Get("Inquire in the entire profile before passing on in case of missing or outdated findings", "aa28694ec326"),
            AutoSize=true,Dock=DockStyle.Top};
        option.Name="reviewRequire";
        try{option.Checked=engine.RequireReleaseReview;}
        catch(Exception ex){option.Enabled=false;Status.Text=I18n.Display(ex.Message);}
        bool resetting=false;
        option.CheckedChanged+=(_,_)=>{
            if(resetting)return;
            try{engine.SetReleaseReview(option.Checked);Status.Text=I18n.Get("Known finds and checksum errors remain blocked.", "1b7880dca6c5");}
            catch(Exception ex){resetting=true;option.Checked=!option.Checked;resetting=false;Status.Text=I18n.Display(ex.Message);}
        };
        var note=Result();
        note.Text=I18n.Get("Signature verification uses local trust data. A correct checksum does not replace a scan. Known warning findings block the disclosure even without querying.", "5cea8339ab07");
        foreach(var label in new[]{file,checksum,signature,scanner,online,note})
        {
            label.AutoEllipsis=false;
            label.Dock=DockStyle.None;
            label.Anchor=AnchorStyles.Left;
            label.AutoSize=true;
        }
        var reference=MainWindow.Editor("");
        reference.Name="reviewExpected";
        reference.PlaceholderText=I18n.Get("Optional SHA-256 for comparison", "1d0a62a0c2db");
        reference.AccessibleDescription=I18n.Get("Compare it to the last checksum calculated, no change in order or releases.", "1cda162f95ec");
        string comparisonText=I18n.Get("No comparison yet.", "0acce8338b96");
        var comparison=new SnapshotStatus(()=>lastSummary+Environment.NewLine+comparisonText)
            {Text=comparisonText,AutoSize=true};
        DesktopAccess.Status(comparison,"reviewComparison",I18n.Get("Manual comparison", "7530ca35e29c"));
        ServicesWindow.Row(layout,I18n.Get("Comparative value", "b6e7150ff3a7"),reference,7);
        ServicesWindow.Row(layout,I18n.Get("Manual comparison", "7530ca35e29c"),comparison,8);
        ServicesWindow.Row(layout,I18n.Get("Before transfer", "4bf09b940b22"),option,9);
        ServicesWindow.Row(layout,I18n.Get("Note:", "2e2011d96a41"),note,10);
        Status.Text=I18n.Get("Select a check. No service will start when you open it.", "ea7942463572");
        ServicesWindow.Row(layout,I18n.Get("Test status", "663c7285639e"),Status,11);
        reference.TextChanged+=(_,_)=>Compare();
        sha.TextChanged+=(_,_)=>Compare();
        void Compare()
        {
            string input=reference.Text.Trim();
            if(input.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase))input=input[7..].Trim();
            comparison.Text=comparisonText=input.Length==0?I18n.Get("No comparison yet.", "0acce8338b96"):
                input.Length!=64 || !input.All(char.IsAsciiHexDigit)?I18n.Get("Please enter 64 hexadecimal characters.", "b5e9766f9088"):
                sha.TextLength==0?I18n.Get("First, calculate the checksum.", "de12fde6395d"):
                input.Equals(sha.Text,StringComparison.OrdinalIgnoreCase)?"Comparative value agrees.":
                    I18n.Get("Deviation from the comparison value.", "9f07331e6665");
        }
        var buttons=MainWindow.Toolbar(FlowDirection.RightToLeft);
        var done=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        done.DialogResult=DialogResult.Cancel;
        cancel.Enabled=false;
        cancel.Click+=(_,_)=>active?.Cancel();
        buttons.Controls.AddRange([done,cancel]);
        done.Name="reviewClose";
        cancel.Name="reviewCancel";
        layout.Controls.Add(buttons,0,12);layout.SetColumnSpan(buttons,2);
        OptionFields.Adapt(this,layout,sha,Actions,reference,option);
        Shown+=(_,_)=>hashOnly.Focus();
        CancelButton=done;
        local.Click+=async(_,_)=>await Run(ct=>engine.InspectFile(job.Id,true,ct));
        scan.Click+=async(_,_)=>{
            if(MessageBox.Show(this,"Request Microsoft Defender for this file? Windows can ask for administrator privileges. Cloud and sample submission depends on the virus scanner settings. Cancel only stops waiting for Defender.",
                "Local examination",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                await Run(ct=>engine.ScanFile(job.Id,MainWindow.ScanInDefender,ct));
        };
        FormClosing+=StopReview;
        Disposed+=ReleaseReview;
    }

    private void StopReview(object? sender, FormClosingEventArgs args)
    {
        if (!args.Cancel) closing.Cancel();
    }

    private void ReleaseReview(object? sender, EventArgs args)
    {
        // A modeless Close followed by the owner's Dispose can raise Disposed twice.
        Disposed-=ReleaseReview;
        FormClosing-=StopReview;
        try { closing.Cancel(); }
        finally { closing.Dispose(); }
    }

    private async Task Run(Func<CancellationToken,Task<FileReview>> work)
    {
        if(active!=null)return;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        active=stop;
        Actions.Enabled=false;cancel.Enabled=true;
        sha.Clear();
        checksum.Text=signature.Text=scanner.Text=online.Text=I18n.Get("Not yet tested", "c40a76b329df");
        Status.Text=lastSummary=I18n.Get("File is checked …", "04bcc0ae8ab4");
        reportNotice=null;
        try
        {
            var review=await work(stop.Token);
            if(!IsDisposed)Display(review);
        }
        catch(OperationCanceledException){if(!IsDisposed)Status.Text=lastSummary=I18n.Get("Examination terminated.", "fb92ff6b7bd6");}
        catch(Exception e){if(!IsDisposed){lastSummary=I18n.Get("Test failed. Details are in the test status.", "e5e48e42a22a");Status.Text=I18n.Display(e.Message);}}
        finally
        {
            active=null;
            if(!IsDisposed){Actions.Enabled=true;cancel.Enabled=false;}
        }
    }

    internal void Display(FileReview review)
    {
        sha.Text=review.Sha256;
        checksum.Text=review.Integrity.Algorithm+" · "+(review.Integrity.Matches switch
            { true=>I18n.Get("is consistent with the target", "505e5d5720ca"),false=>I18n.Get("Deviation · Transfer blocked", "f75a2128936a"),_=>I18n.Get("Calculates · no comparison specification", "07cb8fcfd8e8") });
        signature.Text=Describe(review.Signature);
        scanner.Text=Describe(review.Scanner);
        online.Text=Describe(review.Online);
        lastSummary=string.Join(Environment.NewLine,checksum.Text,"Signature · "+signature.Text,"Scan · "+scanner.Text,"Onlinebericht · "+online.Text);
        Status.Text=reportNotice??$"{review.Length:N0} {I18n.Get("Bytes · last modified", "9177bb4cbe13")} {review.ModifiedUtc.ToLocalTime():g}";
    }

    internal static string Describe(InspectionResult? value)
    {
        if(value==null)return I18n.Get("Not yet tested", "c40a76b329df");
        var label=value.Status switch
        {
            "trusted-local"=>I18n.Get("Locally trustworthy · without online blocking check", "0d2d5422757b"),
            "unsigned"=>I18n.Get("No embedded signature detected", "48204f74a6ac"),
            "bad-digest"=>I18n.Get("Signed content changed", "73d0053bfca4"),
            "expired"=>I18n.Get("Certificate expired", "056106f13a75"),
            "untrusted"=>I18n.Get("Trust chain not confirmed", "9ec44767f7db"),
            "distrusted"=>I18n.Get("Revocations or expressly not trustworthy", "09aa66713396"),
            "unsupported"=>I18n.Get("File format not supported", "5a47b4de0843"),
            "unavailable"=>I18n.Get("Not available", "5db96a2a9332"),
            "cancelled"=>"Canceled",
            "no-findings"=>I18n.Get("No report of any findings", "b606fd10cc5a"),
            "detected"=>I18n.Get("Fund reported", "85fe63ff881a"),
            "alert-or-error"=>I18n.Get("Fund or audit error · Disclosure blocked", "99ae69c2609c"),
            "suspicious"=>I18n.Get("Suspected", "09bbdf0d491a"),
            "unknown"=>I18n.Get("No actionable report", "3beb3e0ab9b3"),
            "denied"=>I18n.Get("Rejection of access", "e3a7187f30ce"),
            "limited"=>I18n.Get("Query limit reached", "b5be822b94bb"),
            _=>I18n.Get("Test failed", "652a3aebe3cf")
        };
        string analysis=value.ReportAt is {} at?$" · Analyse {at.LocalDateTime:g} · {value.Malicious} Findings, {value.Suspicious} Suspicious of {value.Evaluated} Results":"";
        return $"{label} · {value.CheckedAt.LocalDateTime:g}"+analysis;
    }
}
