using MultiTunnelDL.Core;

internal sealed class TvSourceBatchWindow:Form
{
    private readonly Engine engine;
    private readonly string[] sources;
    private readonly string route;
    private readonly IReadOnlyDictionary<string,string> routes;
    private readonly CancellationTokenSource lifetime;
    private readonly CheckBox savedRoutes=new(){AutoSize=true,Checked=true,Text=I18n.Get("Prefer stored source routes", "f86643f0c49b"),
        AccessibleName=I18n.Get("Use saved protected routes", "28612cd9e3d4")};
    private readonly CheckBox compare=new(){AutoSize=true,Text=I18n.Get("Compare only changes", "021f59d54751"),AccessibleName=I18n.Get("Compare only", "1c073f75631b")};
    private readonly ListView rows=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,
        MultiSelect=false,HideSelection=false,AccessibleName=I18n.Get("Sources, confirmed route and update status", "76a3f77c5de3")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Progress of source update", "620bb72d6d2e")};
    private readonly Button prepare=MainWindow.Button(I18n.Get("Update Preview", "0af5f3466b4a")),start=MainWindow.Button(I18n.Get("Confirm and load", "d72522431ae4"),true),
        stop=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
    private TvSourceBatchReview? review;
    private CancellationTokenSource? operation;
    private bool closing;
    internal TvSourceBatchSummary? LastSummary{get;private set;}

    internal TvSourceBatchWindow(Engine engine,string[] sources,string route,bool compareOnly,CancellationToken token)
    {
        this.engine=engine;this.sources=sources;this.route=route;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        routes=engine.Snapshot().Profiles.ToDictionary(profile=>profile.Id,profile=>profile.Name,StringComparer.Ordinal);
        compare.Checked=compareOnly;
        ServicesWindow.Style(this,I18n.Get("Updated list of stations", "b6e3939d899a"),new Size(1060,640));
        FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;MinimumSize=new Size(695,430);
        DesktopPlacement.Track(this);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(12),ColumnCount=1,RowCount=4};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,22));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var toolbar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        toolbar.Controls.AddRange([new Label{Text="Standardroute · "+RouteName(route),AutoSize=true,UseMnemonic=false},
            savedRoutes,compare,prepare]);
        layout.Controls.Add(toolbar,0,0);
        rows.Columns.Add(I18n.Get("Source", "0378894a522e"),235);rows.Columns.Add("Route",180);rows.Columns.Add("Status",145);
        rows.Columns.Add(I18n.Get("Transmitter (+ / − / changed)", "9bea47bc85c4"),175);rows.Columns.Add(I18n.Get("Shipments (+ / − / changed)", "101b8da5e72d"),195);
        rows.Columns.Add(I18n.Get("EPG IDs (+ / − / changed)", "6916392d6394"),185);rows.Columns.Add(I18n.Get("EPG sources (+ / −)", "491a66e79850"),155);
        rows.Columns.Add(I18n.Get("EPG Contradictions (+ / − / modified)", "3832b1324e6b"),190);
        rows.Columns.Add(I18n.Get("Note:", "2e2011d96a41"),340);layout.Controls.Add(rows,0,1);
        layout.Controls.Add(progress,0,2);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        bottom.Controls.AddRange([start,stop,status]);layout.Controls.Add(bottom,0,3);
        Controls.Add(layout);
        DesktopAccess.Status(status,"tvSourceBatchStatus",I18n.Get("Source update", "72ef241b3c98"));
        DesktopAccess.KeysFor(this,savedRoutes,compare,prepare,rows,start,stop);
        rows.AccessibleDescription=I18n.Get("The list shows which source is loaded with which route and its result.", "14bce40f09f5");
        savedRoutes.CheckedChanged+=(_,_)=>InvalidateReview();
        compare.CheckedChanged+=(_,_)=>InvalidateReview();
        prepare.Click+=async(_,_)=>await Prepare();
        start.Click+=async(_,_)=>await Execute();
        stop.Click+=(_,_)=>{if(operation!=null)operation.Cancel();else Close();};
        Shown+=async(_,_)=>await Prepare();
        FormClosing+=(_,e)=>
        {
            if(operation==null)return;
            closing=true;e.Cancel=true;operation.Cancel();
        };
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        UpdateButtons();
    }

    private string RouteName(string? id)=>id==null?"–":routes.GetValueOrDefault(id)??id;
    private TvSourceBatchRequest Request()=>new(sources,route,savedRoutes.Checked,compare.Checked);
    private void InvalidateReview()
    {
        review=null;rows.Items.Clear();progress.Value=0;
        status.Text=I18n.Get("Update preview for the new selection.", "8d28cbb8cb98");
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        bool idle=operation==null&&!LocalUsers.Locked&&!LocalSessionGuard.Covered;
        savedRoutes.Enabled=compare.Enabled=prepare.Enabled=idle;
        start.Enabled=idle&&review?.Sources.Any(source=>source.State=="ready")==true;
        start.Text=compare.Checked?I18n.Get("Confirm and compare", "740e5ddfbc31"):I18n.Get("Confirm and load", "d72522431ae4");
        stop.Text=operation==null?I18n.Get("Close", "b808f6e97075"):I18n.Get("Cancel", "f7ff1178af20");
    }

    private static string StateName(string state)=>state switch
    {
        "ready"=>"Ready","unavailable"=>I18n.Get("Not available", "5db96a2a9332"),"deferred"=>I18n.Get("Waiting period", "7318a991741e"),
        "updated"=>I18n.Get("Updated", "1b4933191f5e"),"unchanged"=>I18n.Get("Unchanged", "575e9d10ccd7"),"compared"=>I18n.Get("Compared", "493a6c78bc3d"),
        "failed"=>"Failed","interrupted"=>I18n.Get("Interrupted", "d8135c8fc9ca"),"cancelled"=>"Canceled",_=>state
    };

    private async Task Prepare()
    {
        if(operation!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var request=Request();review=null;rows.Items.Clear();progress.Value=0;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);operation=work;
        status.Text=I18n.Get("Sources and routes are checked …", "4b23cb9bf0fa");UpdateButtons();
        try
        {
            review=await Task.Run(()=>engine.PreviewBroadcastBatch(request,work.Token),work.Token);
            if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
            rows.BeginUpdate();
            try
            {
                foreach(var source in review.Sources)
                    rows.Items.Add(new ListViewItem([source.Name,RouteName(source.Route),StateName(source.State),"–","–","–","–","–",source.Issue??""]){Name=source.Id});
            }
            finally{rows.EndUpdate();}
            progress.Maximum=Math.Max(1,review.Sources.Length);
            status.Text=review.Sources.Count(source=>source.State=="ready")+" von "+review.Sources.Length+
                (" " + I18n.Get("Sources available. Check the routes before retrieving them.", "1682839e545a"));
        }
        catch(OperationCanceledException){status.Text=I18n.Get("Preview aborted.", "118617efc696");}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=SafeIssue(error);}
        finally{operation=null;if(!IsDisposed){UpdateButtons();if(closing)Close();}}
    }

    private async Task Execute()
    {
        if(operation!=null||review is not {} approved||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var request=Request() with{Revision=approved.Revision,Confirm=true};
        review=null;progress.Value=0;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);operation=work;
        status.Text=I18n.Get("Confirmed sources are processed …", "568c9c254936");UpdateButtons();
        var notifications=new Progress<TvSourceBatchProgress>(value=>
        {
            if(IsDisposed||operation!=work||LocalUsers.Locked||LocalSessionGuard.Covered)return;
            ShowResult(value.Source);
            progress.Value=Math.Max(progress.Value,Math.Min(progress.Maximum,value.Completed));
            status.Text=progress.Value+" von "+value.Total+(" " + I18n.Get("Sources are processed.", "32071d64a10a"));
        });
        try
        {
            var result=await Task.Run(()=>engine.RefreshReviewedBroadcastBatch(request,work.Token,notifications),work.Token);
            LastSummary=result;
            if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
            foreach(var source in result.Sources)ShowResult(source);
            progress.Value=progress.Maximum;
            int success=result.Sources.Count(source=>source.State is "updated" or "unchanged" or "compared");
            status.Text=success+" von "+result.Sources.Length+(" " + I18n.Get("Completed ·", "c91f59b10788") + " ")+
                result.Sources.Count(source=>source.State=="unchanged")+(" " + I18n.Get("unchanged", "85e10f949193"))+
                (result.Cancelled?(" " + I18n.Get("· Aborted", "66ac35b6b9b3")):"");
        }
        catch(OperationCanceledException){status.Text=I18n.Get("Canceled call.", "ad13322f9561");}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=SafeIssue(error);}
        finally{operation=null;if(!IsDisposed){UpdateButtons();if(closing)Close();}}
    }

    private void ShowResult(TvSourceBatchResult source)
    {
        var row=rows.Items[source.Id];
        if(row==null)return;
        row.SubItems[2].Text=StateName(source.State);
        if(source.Changes is {} change)
        {
            row.SubItems[3].Text=$"+{change.AddedStations} / −{change.RemovedStations} / {change.ChangedStations}";
            row.SubItems[4].Text=$"+{change.AddedProgrammes} / −{change.RemovedProgrammes} / {change.ChangedProgrammes}";
            row.SubItems[5].Text=$"+{change.AddedGuideChannels} / −{change.RemovedGuideChannels} / {change.ChangedGuideChannels}";
            row.SubItems[6].Text=$"+{change.AddedGuideSources} / −{change.RemovedGuideSources}";
            row.SubItems[7].Text=$"+{change.AddedGuideConflicts} / −{change.RemovedGuideConflicts} / {change.ChangedGuideConflicts}";
        }
        row.SubItems[8].Text=source.Issue??(source.Changes?.RecoveredCache==true?
            (source.Changes.Preview?I18n.Get("Old cache incomplete. New data compared.", "3b9a66230dbc"):I18n.Get("Old cache replaced by verified data.", "1e68ad11258b")):"");
    }

    private static string SafeIssue(Exception error)=>error.Message.Contains("://")||error.Message.Contains(@":\")?
        I18n.Get("Check source or protected route.", "64be1430a0d7"):error.Message;
}
