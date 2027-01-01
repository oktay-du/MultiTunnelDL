using MultiTunnelDL.Core;

// Owned by the window, so clicking a menu command cannot invalidate a displayed strip.
internal sealed class ContentExportMenu : IDisposable
{
    private readonly ContextMenuStrip menu=new();
    internal Button Button {get;}=MainWindow.Button("Export ▾");

    internal ContentExportMenu(Form owner,Engine engine,string jobId,Func<string,Task> export,Button? share=null)
    {
        var entries=new List<(string Id,ToolStripItem Item)>();
        void Add(string title,string id)
        {
            var item=menu.Items.Add(title,null,async (_,_)=>await export(id));
            entries.Add((id,item));
        }
        Add(I18n.Get("Export all available formats …", "2ac5f62d54d8"),"all");
        Add("Reparaturdateien (PAR2) …","par2");
        menu.Items.Add(I18n.Get("Set up repair for this order …", "69c9ef15cad7"),null,(_,_)=>RecoveryOptionsPanel.ShowOptions(owner,engine,jobId));
        Add(I18n.Get("Only manifest and checksums …", "bb25710b81e9"),"manifest");
        menu.Items.Add(new ToolStripSeparator());
        foreach(var (id,title) in Engine.NetworkTitles().Where(n=>n.Id is "torrent" or "ed2k" or "gnutella" or "ares" or "opennap" or "fasttrack" or "winmx" or "usenet"))
            Add(title+(id is "ares" or "opennap" or "fasttrack" or "winmx"?" · Suchhinweise":"")+" …",id);
        menu.Items.Add(new ToolStripSeparator());
        Add(I18n.Get("Simulate Usenet posting offline …", "30ded0f042c6"),"simulation");
        ToolStripItem? offer=null;
        if(share!=null)
        {
            menu.Items.Add(new ToolStripSeparator());
            offer=menu.Items.Add(I18n.Get("Share all ... · Select releases", "8145e9ee6036"),null,(_,_)=>share.PerformClick());
        }
        menu.Opening+=(_,_)=>{
            if(offer!=null)offer.Enabled=share!.Enabled;
            foreach(var (id,item) in entries)
                item.Enabled=id is "all" or "manifest" or "par2" or "simulation" || engine.AllowsNetworkAction(id,"export");
        };
        Button.Click+=(_,_)=>menu.Show(Button,0,Button.Height);
        owner.Disposed+=(_,_)=>Dispose();
    }
    public void Dispose()=>menu.Dispose();

    internal static async Task Write(Form owner,Engine engine,ContentExportRequest request,Label note,CancellationToken token)
    {
        try
        {
            if(request.Target=="simulation")
            {
                note.Text=I18n.Get("Preparing offline design …", "df4df30c301e");
                var draft=new PostingSimulationRequest(request.Id,request.ExpectedKey,Permission:"allowed",
                    PackageRevision:request.PackageRevision,Extracted:request.Extracted);
                var preview=await engine.SimulatePosting(draft,token);
                if(owner.IsDisposed || token.IsCancellationRequested)return;
                if(preview.Phase!="draft"){note.Text=preview.Reason;return;}
                if(MessageBox.Show(owner,$"{I18n.Get("Test account · alt.test ·", "725eded2dccf")} {preview.Files} {I18n.Get("File(s) ·", "94fde54a3901")} {preview.Bytes:N0} Bytes · {preview.Articles} Article 1\n\n"+
                    (I18n.Get("Everything stays in memory. There's no cost. Nothing gets published.", "279d600f6cb1") + "\n\n")+
                    I18n.Get("Are the rights cleared and should the simulation start?", "f1898fadc880"),"Simulate Usenet offline",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                {note.Text=I18n.Get("Simulation aborted.", "14a8c7f1bb35");return;}
                var check=await engine.SimulatePosting(draft with {Revision=preview.Revision,RightsConfirmed=true},token);
                if(!owner.IsDisposed)note.Text=$"Offline · {check.Receipts.Length}/{check.Articles} · {check.Reason}";
                return;
            }
            bool open=true;
            while(true)
            {
                note.Text=I18n.Get("Check the destination, files and storage requirements locally …", "f676ee9b0e5f");
                var preview=await engine.ExportContent(request with {Preview=true},token);
                if(owner.IsDisposed || token.IsCancellationRequested)return;
                using var dialog=new ExportReviewWindow(preview,request.Target,open);
                var choice=dialog.ShowDialog(owner);
                open=dialog.OpenFolder;
                if(choice==DialogResult.Retry && request.Target=="all" && request.Recovery!=false)
                {
                    request=request with {Recovery=false};
                    continue;
                }
                if(choice!=DialogResult.OK){note.Text=I18n.Get("Exports discontinued.", "fc68c18ff55a");return;}
                request=request with {ExpectedPreview=preview.PreviewRevision,Preview=false};
                break;
            }
            note.Text=I18n.Get("Check and export files locally …", "571d266ddc53");
            var result=await engine.ExportContent(request,token);
            if(owner.IsDisposed || token.IsCancellationRequested)return;
            note.Text=$"{result.Files.Length} Hilfsdateien · {result.Reused.Length} {I18n.Get("Reused · No publication.", "cdeba3a2dd26")} "+
                string.Join("  ·  ",result.Notes);
            if(open && !OfflineTestGuard.IsSealed && result.LocalDirectory is {} folder)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true})?.Dispose();
        }
        catch(OperationCanceledException){if(!owner.IsDisposed)note.Text=I18n.Get("Exports discontinued.", "fc68c18ff55a");}
        catch(Exception e){if(!owner.IsDisposed)note.Text="Export · "+e.Message;}
    }
}
