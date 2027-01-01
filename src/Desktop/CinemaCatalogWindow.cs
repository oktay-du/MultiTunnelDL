using MultiTunnelDL.Core;

internal sealed class CinemaCatalogWindow:Form
{
    private sealed record ModeChoice(string Id,string Label){public override string ToString()=>Label;}
    private readonly Engine engine;
    private readonly string service;
    private readonly string? route;
    private readonly bool hasCredential;
    private readonly CancellationTokenSource lifetime=new();
    private readonly ComboBox mode=new(){Width=210,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Bibliotheksbereich"};
    private readonly TextBox query=new(){Width=275,PlaceholderText=I18n.Get("Search by Title", "8a3a39c07bdd"),AccessibleName="Mediensuche"};
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        MultiSelect=false,AccessibleName=I18n.Get("Media server library", "c1182fbb48ad")};
    private readonly TextBox details=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
        AccessibleName=I18n.Get("Details of the selected title", "b1cf6c5407f7")};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=38,AutoEllipsis=true,UseMnemonic=false};
    private readonly Stack<CinemaCatalogRequest> history=new();
    private CinemaCatalogRequest? current;
    private CinemaCatalogPage? page;
    private bool busy;
    private readonly Button load,back,previous,next,open,play,resume,favorite,played;
    private readonly CheckBox report=new(){Text=I18n.Get("Save playback progress on the server", "f5e752a6cf2b"),AutoSize=true,
        AccessibleName=I18n.Get("Save playback progress to the selected media server", "1107bef235d5")};
    private CinemaCatalogRow? Selected=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as CinemaCatalogRow:null;

    internal CinemaCatalogWindow(Engine engine,ServiceView service,string? route)
    {
        this.engine=engine;this.service=service.Name;this.route=route;hasCredential=service.HasCredential;
        ServicesWindow.Style(this,"Medienbibliothek · "+service.Name,new Size(1130,645));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(720,400);
        var top=MainWindow.Toolbar();
        mode.Items.AddRange([new ModeChoice("libraries",I18n.Get("Libraries", "b131d1744442")),new ModeChoice("search",I18n.Get("Search", "a4f2922e2d95")),
            new ModeChoice("recent",I18n.Get("Lastly added", "3d7910ad74d1")),new ModeChoice("continue",I18n.Get("Continue to look", "5c5ec2b01f28"))]);
        if(service.Kind!="plex")mode.Items.Add(new ModeChoice("favorites",I18n.Get("Favorites", "b4f83e2e6b86")));
        mode.SelectedIndex=0;
        top.Controls.AddRange([mode,query]);
        Button Action(Control parent,string caption,Func<Task> run,bool primary=false)
        {
            var button=MainWindow.Button(caption,primary);
            button.Click+=async (_,_)=>await Run(run);
            parent.Controls.Add(button);return button;
        }
        load=Action(top,"Laden",async ()=>{
            string selected=(mode.SelectedItem as ModeChoice)?.Id??"libraries";
            await Fetch(new(this.service,this.route,selected,Query:selected=="search"?query.Text.Trim():null,Confirm:true));
            history.Clear();UpdateActions();
        },true);
        back=Action(top,I18n.Get("Back", "548611ce58f7"),async ()=>{
            if(history.Count==0)return;
            await Fetch(history.Peek());history.Pop();UpdateActions();
        });
        previous=Action(top,I18n.Get("Previous page", "6e8604c3ddf0"),()=>current==null?Task.CompletedTask:
            Fetch(current with{Offset=Math.Max(0,current.Offset-current.Limit)}));
        next=Action(top,I18n.Get("Next page", "85cd976e06fc"),()=>current==null||page?.NextOffset==null?Task.CompletedTask:
            Fetch(current with{Offset=page.NextOffset.Value}));
        query.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;mode.SelectedIndex=1;load.PerformClick();}};
        mode.SelectedIndexChanged+=(_,_)=>query.Enabled=(mode.SelectedItem as ModeChoice)?.Id=="search";
        query.Enabled=false;
        foreach(var (label,width) in new[]{(I18n.Get("Title", "abcafc82daaf"),235),(I18n.Get("Type", "1b024183cb33"),100),(I18n.Get("Year", "ed1ad93b8967"),58),(I18n.Get("Length", "071f8e682b67"),84),(I18n.Get("Progress", "abfc3f29bb60"),91),(I18n.Get("Favorite", "e2325be783c5"),65)})
            list.Columns.Add(label,width);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical};
        Shown+=(_,_)=>{
            if(split.Width>575)
            {
                split.Panel1MinSize=330;split.Panel2MinSize=230;
                split.SplitterDistance=Math.Clamp(680,330,split.Width-split.SplitterWidth-230);
            }
        };
        split.Panel1.Controls.Add(list);split.Panel2.Controls.Add(details);
        var bottom=MainWindow.Toolbar();
        bottom.Dock=DockStyle.Bottom;
        open=Action(bottom,I18n.Get("Open", "bc385a30b537"),OpenFolder,true);
        play=Action(bottom,I18n.Get("Opening in the Player", "99af43aabe2b"),()=>Play(false),true);
        resume=Action(bottom,I18n.Get("Resume", "76f6db6d9811"),()=>Play(true));
        favorite=Action(bottom,I18n.Get("Change the Favorite", "5ca8df2e51e7"),()=>ChangeState("favorite"));
        played=Action(bottom,I18n.Get("Change seen", "6fb40893ab71"),()=>ChangeState("played"));
        bottom.Controls.Add(report);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Click+=(_,_)=>Close();bottom.Controls.Add(close);CancelButton=close;
        Controls.AddRange([split,status,bottom,top]);
        list.SelectedIndexChanged+=(_,_)=>UpdateActions();
        list.ItemActivate+=(_,_)=>{if(open.Enabled)open.PerformClick();else if(play.Enabled)play.PerformClick();};
        DesktopAccess.Status(status,"cinemaCatalogStatus",I18n.Get("Media Library Status", "57be54679823"));
        status.Text=I18n.Get("Select and load the library area.", "4978f79d28d0");
        UpdateActions();
    }
    private static string Time(long? ms)=>ms is >0?TimeSpan.FromMilliseconds(Math.Min(ms.Value,604800000)).ToString(@"hh\:mm\:ss"):"";
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalSessionGuard.Covered)return;
        busy=true;UpdateActions();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)status.Text=error is FormatException or IOException?error.Message:I18n.Get("The media server is not available.", "38ac05e499e5");}
        finally{busy=false;if(!IsDisposed)UpdateActions();}
    }
    private async Task Fetch(CinemaCatalogRequest request)
    {
        status.Text=I18n.Get("Media library is loaded …", "60508407473b");
        var found=await engine.BrowseCinemaCatalog(request with{Confirm=true},lifetime.Token);
        if(IsDisposed||lifetime.IsCancellationRequested)return;
        current=request;page=found;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach(var row in found.Rows)
            {
                string state=row.Played==true?I18n.Get("Seen", "c1b38784739a"):row.ResumeMs is >0?Time(row.ResumeMs):"";
                list.Items.Add(new ListViewItem(new[]{row.Title+(row.Subtitle==null?"":" · "+row.Subtitle),row.Kind,
                    row.Year?.ToString()??"",Time(row.DurationMs),state,row.Favorite==true?"★":""}){Tag=row});
            }
            if(list.Items.Count>0)list.Items[0].Selected=true;
        }
        finally{list.EndUpdate();}
        status.Text=$"{found.Rows.Length} {I18n.Get("Entries · from", "973ff4099660")} {found.Offset+1}"+(found.Total.HasValue?$" von {found.Total}":"")+
            " · "+found.Connection;
    }
    private async Task OpenFolder()
    {
        if(Selected is not {Container:true} row||page==null||current==null)return;
        var prior=current;
        await Fetch(new(service,route,"children",row.Id,page.Revision,Confirm:true));
        if(!IsDisposed)history.Push(prior);
    }
    private Task Play(bool continuePlayback)
    {
        if(Selected is not {Playable:true} row||page==null)return Task.CompletedTask;
        int position=continuePlayback?(int)Math.Clamp(row.ResumeMs??0,0,604800000):0;
        var request=new TheaterLibraryPlayRequest(service,row.Id,page.Revision,route,StartPositionMs:position,
            ReportPlayback:hasCredential&&page.CanSetPlayed&&report.Checked);
        var review=engine.PreviewTheaterLibraryPlay(request);
        if(MessageBox.Show(this,$"„{row.Title}“ "+(continuePlayback?$"ab {Time(position)}":I18n.Get("From the beginning", "f0251912770e"))+(" " + I18n.Get("to be reproduced?", "0933b61f7a01")),
            "Medienwiedergabe",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            return Task.CompletedTask;
        engine.SubmitTheaterLibraryPlay(request with{Revision=review.Revision,Confirm=true});
        status.Text=I18n.Get("Transfer titles to the integrated player.", "7a4f5262bc7f");
        return Task.CompletedTask;
    }
    private async Task ChangeState(string action)
    {
        if(Selected is not {} row||page==null||current==null)return;
        bool? before=action=="favorite"?row.Favorite:row.Played;
        if(before==null)return;
        var request=new CinemaCatalogAction(service,route,page.Revision,row.Id,action,!before.Value);
        var review=engine.PreviewCinemaCatalogAction(request);
        string label=action=="favorite"?(request.Value?I18n.Get("Mark as a favorite", "177a592f1ee0"):I18n.Get("Remove from favorites", "f244fd9a4795")):
            request.Value?I18n.Get("Marking as seen", "b42b9d99fbb9"):I18n.Get("Marking as unseen", "a608dfe40ea6");
        if(MessageBox.Show(this,"„"+row.Title+"“ "+label+"?", "Change the user status",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var result=await engine.ApplyCinemaCatalogAction(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        if(IsDisposed)return;
        if(result.Verified)
        {
            await Fetch(current);
            foreach(ListViewItem item in list.Items)if(item.Tag is CinemaCatalogRow found&&found.Id==row.Id)
            {item.Selected=true;item.EnsureVisible();break;}
        }
        else status.Text=result.Issue??I18n.Get("The new status has not yet been confirmed.", "ef241d991069");
    }
    private void UpdateActions()
    {
        var row=Selected;
        load.Enabled=!busy;back.Enabled=!busy&&history.Count>0;
        previous.Enabled=!busy&&current is {Offset:>0};next.Enabled=!busy&&page?.NextOffset!=null;
        open.Enabled=!busy&&row?.Container==true;
        play.Enabled=!busy&&row?.Playable==true;
        resume.Enabled=play.Enabled&&row?.ResumeMs is >0;
        favorite.Enabled=!busy&&page?.CanFavorite==true&&row?.Favorite!=null;
        played.Enabled=!busy&&page?.CanSetPlayed==true&&row?.Playable==true&&row.Played!=null;
        report.Enabled=!busy&&hasCredential&&page?.CanSetPlayed==true;
        favorite.Text=row?.Favorite==true?I18n.Get("Remove favorites", "634fa3a6ce05"):I18n.Get("Adding Favorites", "421db8345a43");
        played.Text=row?.Played==true?I18n.Get("Marking as unseen", "b58241e0cc91"):I18n.Get("Marking as Seen", "b1cd956dbc7d");
        details.Text=row==null?"":string.Join("\r\n\r\n",new[]{row.Title,row.Subtitle,
            row.Year?.ToString(),row.Genres is {Length:>0} genres?string.Join(", ",genres):null,row.Description,
            row.Cast is {Length:>0} cast?(I18n.Get("Staffing and contributors", "6330202102bc") + "\r\n")+string.Join("\r\n",cast):null,
            row.ChildCount is int count?count+(" " + I18n.Get("Titles included", "59922b5694fc")):null}.Where(value=>!string.IsNullOrWhiteSpace(value)));
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!lifetime.IsCancellationRequested){lifetime.Cancel();lifetime.Dispose();}
        base.Dispose(disposing);
    }
}
