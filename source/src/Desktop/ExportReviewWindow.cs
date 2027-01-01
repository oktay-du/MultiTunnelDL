using MultiTunnelDL.Core;

internal sealed class ExportReviewWindow:Form
{
    private readonly CheckBox open=new(){AutoSize=true,Text=I18n.Get("Open the destination folder afterwards", "12ee9ad42383")};
    internal bool OpenFolder=>open.Checked;

    internal ExportReviewWindow(ContentExportResult preview,string target,bool openFolder)
    {
        if(!preview.Preview)throw new ArgumentException(I18n.Get("Preview is required.", "f3a9ff65896a"));
        bool sharing=target=="share";
        ServicesWindow.Style(this,sharing?I18n.Get("Repair before release", "23478a77955d"):I18n.Get("Checking exports", "4bad7d05f119"),new Size(740,510));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(420,320);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new(14)};
        foreach(var kind in new[]{SizeType.AutoSize,SizeType.Percent,SizeType.AutoSize,SizeType.AutoSize})
            root.RowStyles.Add(new RowStyle(kind,kind==SizeType.Percent?100:0));
        Controls.Add(root);
        var plan=preview.Recovery;
        bool needsSpace=plan is {Enabled:true,SpaceAvailable:false};
        var headline=MainWindow.MakeLabel(needsSpace?
            plan!.Supported?I18n.Get("There is too little space for PAR2.", "69ce4a3dff1b"):I18n.Get("PAR2 is not available for this selection.", "cce9146fd5b5"):
            sharing?I18n.Get("Continue the selected release with or without PAR2.", "2dec52511fdd"):
            $"{preview.Files.Length:N0} Help files · local export without publication",ForeColor);
        DesktopAccess.Status(headline,"exportState","Exportbereitschaft");
        root.Controls.Add(headline,0,0);
        var lines=new List<string>{
            I18n.Get("Target in active profile", "382fc4c46e29"),Path.Combine(Storage.Root,preview.RelativeDirectory.Replace('/','\\')),
            I18n.Get("Existing files are not overwritten. The originals remain.", "1377d3e4f817"),
            "",$"Planned scope · {preview.TotalBytes:N0} Bytes"
        };
        lines.AddRange(preview.Files.Select(name=>preview.Reused.Contains(name)?name+" (already tested)":name));
        if(plan is {Enabled:true,Supported:true,Reused:false})
        {
            lines.Add("");
            lines.Add($"{plan.RepairBlocks:N0} {I18n.Get("Restoration blocks for", "a21d8e3f8eb3")} {plan.DataBlocks:N0} {I18n.Get("Data blocks", "b222393a9f41")}");
            lines.Add($"{plan.ExtraBytes:N0} {I18n.Get("Bytes additionally for PAR2 · about", "d1d2e0e565ea")} {TimeSpan.FromSeconds(plan.EstimatedSeconds):g} {I18n.Get("Calculation time", "d832091c8e61")}");
            lines.Add($"{plan.FreeBytes/(1024*1024):N0} {I18n.Get("MiB free", "36ba6530a905")}");
        }
        lines.AddRange(preview.Notes);
        var body=MainWindow.Editor(string.Join(Environment.NewLine,lines),true);
        body.ReadOnly=true;
        DesktopAccess.Identify(body,"exportFiles",I18n.Get("Destination folders, files and space requirements", "0aa64da070e8"));
        root.Controls.Add(body,0,1);
        var options=MainWindow.Toolbar();
        options.WrapContents=true;
        open.Checked=openFolder;
        open.Visible=!sharing;
        DesktopAccess.Identify(open,"exportOpen",open.Text);
        options.Controls.Add(open);
        root.Controls.Add(options,0,2);
        var buttons=MainWindow.Toolbar();
        buttons.WrapContents=true;
        var cancel=SelectionAccess.Button("exportCancel",I18n.Get("Cancel", "f7ff1178af20"),I18n.Get("Don't write files.", "b4da7e50ee76"));
        CancelButton=cancel;
        cancel.DialogResult=DialogResult.Cancel;
        var skip=SelectionAccess.Button("exportSkip",I18n.Get("Check without PAR2", "a6fe7d9cd84b"),I18n.Get("Show new preview without repair files.", "16b8bfabdded"));
        if(sharing)
        {
            skip.Text=skip.AccessibleName=I18n.Get("Continue without PAR2", "18f395ded8d6");
            skip.AccessibleDescription=I18n.Get("Continue sharing without new repair files.", "279d77f0ba56");
        }
        skip.Enabled=(target=="all" || sharing) && plan is {Enabled:true};
        skip.DialogResult=DialogResult.Retry;
        var save=SelectionAccess.Button("exportWrite",I18n.Get("Export locally", "782b7163a407"),I18n.Get("Only write the just checked files locally.", "2067afe7de2b"));
        if(sharing)
        {
            save.Text=save.AccessibleName=I18n.Get("Continue with PAR2", "77d442c22f3d");
            save.AccessibleDescription=I18n.Get("Continue sharing with repair files.", "38387a9a3b60");
        }
        save.Enabled=!needsSpace && preview.Files.Length!=0;
        save.DialogResult=DialogResult.OK;
        buttons.Controls.AddRange([cancel,skip,save]);
        root.Controls.Add(buttons,0,3);
        DesktopAccess.Reflow(this,root,body,7,body,options,buttons);
        Shown+=(_,_)=>cancel.Focus();
    }
}
