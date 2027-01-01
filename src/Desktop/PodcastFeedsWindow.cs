using MultiTunnelDL.Core;

internal sealed class PodcastFeedsWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime;
    private readonly ListView feeds=new(){Name="podcastFeeds",AccessibleName=I18n.Get("Podcast Subscriptions", "6c63110f480e"),Dock=DockStyle.Fill,
        View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false};
    private readonly ListView episodes=new(){Name="podcastEpisodes",AccessibleName=I18n.Get("Follow the selected podcast", "20a919e4fe9f"),Dock=DockStyle.Fill,
        View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false};
    private readonly ComboBox media=new(){Name="podcastMedia",AccessibleName=I18n.Get("Media version", "5b561c3bb83d"),DropDownStyle=ComboBoxStyle.DropDownList,Width=220};
    private readonly TextBox info=new(){Name="podcastDescription",AccessibleName=I18n.Get("Consequence description", "d5808a944730"),Dock=DockStyle.Bottom,
        ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Height=105};
    private readonly Label status=new(){Name="podcastStatus",AccessibleName="Podcast-Status",Dock=DockStyle.Bottom,Height=32,
        UseMnemonic=false,AutoEllipsis=true};
    private readonly Button update=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
    private readonly Button download=MainWindow.Button("Download …",true);
    private readonly Button stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private CancellationTokenSource? work;
    private bool rendering;
    private sealed record RouteChoice(string Id,string Name){public override string ToString()=>Name;}
    private sealed record MediaChoice(PodcastMediaView Media)
    {
        public override string ToString()=>Media.Type+(Media.Bytes is long size?$" · {size/1048576d:N1} MiB":"");
    }
    private PodcastSubscriptionView? Feed=>feeds.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as PodcastSubscriptionView;
    private PodcastEpisodeView? Episode=>episodes.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as PodcastEpisodeView;

    internal PodcastFeedsWindow(Engine engine,CancellationToken parent)
    {
        this.engine=engine;lifetime=CancellationTokenSource.CreateLinkedTokenSource(parent);
        ServicesWindow.Style(this,"Podcasts",new Size(1060,660));
        feeds.Columns.Add(I18n.Get("Subscription", "7013eaa1c28c"),235);feeds.Columns.Add(I18n.Get("Consequences", "f49faf7b7004"),65);feeds.Columns.Add("Status",145);
        episodes.Columns.Add(I18n.Get("Episode", "a742ba3865c8"),340);episodes.Columns.Add(I18n.Get("Published", "16f0857efd56"),125);episodes.Columns.Add(I18n.Get("Duration", "668cbe316167"),80);episodes.Columns.Add("Download",110);
        var split=new SplitContainer{Size=new Size(1020,500),Dock=DockStyle.Fill,SplitterDistance=325};
        split.Panel1.Controls.Add(feeds);split.Panel2.Controls.AddRange([episodes,info]);
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=48,WrapContents=false,AutoScroll=true};
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,WrapContents=false,AutoScroll=true};
        var add=MainWindow.Button(I18n.Get("Add …", "cb286ffb32e4"));var edit=MainWindow.Button(I18n.Get("Edit …", "92b34c61f484"));
        var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));var import=MainWindow.Button(I18n.Get("Import OPML …", "626db99f158e"));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        add.Name="podcastAdd";edit.Name="podcastEdit";remove.Name="podcastRemove";import.Name="podcastImport";
        update.Name="podcastRefresh";download.Name="podcastDownload";stop.Name="podcastCancel";close.Name="podcastClose";
        top.Controls.AddRange([add,edit,remove,import,update,stop]);
        bottom.Controls.AddRange([media,download,close]);
        Controls.AddRange([split,status,bottom,top]);
        stop.Enabled=false;
        feeds.SelectedIndexChanged+=(_,_)=>{if(!rendering)RenderEpisodes();};
        episodes.SelectedIndexChanged+=(_,_)=>SelectEpisode();
        media.SelectedIndexChanged+=(_,_)=>download.Enabled=work==null&&Episode!=null&&media.SelectedItem is MediaChoice;
        add.Click+=(_,_)=>RunEditor(()=>Edit(null));
        edit.Click+=(_,_)=>RunEditor(async ()=>{if(Feed is {} feed)await Edit(feed);});
        remove.Click+=(_,_)=>RunLocal(()=>{
            if(Feed is not {} feed)return;
            if(MessageBox.Show(this,I18n.Get("Subscription ‘Subscription’", "765cdfd115c5")+feed.Name+I18n.Get("Remove? Existing downloads remain in the library.", "a23b9d1a1a5b"),
                "Remove podcast",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.RemovePodcastSubscription(new(feed.Id,feed.Revision,true));Render();
        });
        import.Click+=(_,_)=>RunEditor(Import);
        update.Click+=async(_,_)=>{
            if(Feed is not {} feed)return;
            if(MessageBox.Show(this,"Get the saved podcast feed via its protected tunnel?",
                "Update Podcast",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            await Run(async token=>{var result=await engine.RefreshPodcast(new(feed.Id,feed.Revision,true),token);
                return result.Status??I18n.Get("Podcast feed updated.", "8570af64dc77");});
        };
        download.Click+=async(_,_)=>{
            if(Feed is not {} feed||Episode is not {} episode||media.SelectedItem is not MediaChoice selection)return;
            PodcastDownloadReview review;
            try{review=engine.PreviewPodcastDownload(new(feed.Id,episode.Id,selection.Media.Id));}
            catch(Exception error)when(error is not OutOfMemoryException){Problem(error);return;}
            if(review.ExistingDownload!=null){status.Text=I18n.Get("This media version is already available in downloads.", "7002eb217d44");return;}
            if(MessageBox.Show(this,"„"+review.Title+I18n.Get("“ Rank over the stored tunnel in downloads?", "1b3a89e5d837"),
                "Download Podcast",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            await Run(async token=>{await engine.QueuePodcastDownload(new(feed.Id,episode.Id,selection.Media.Id,review.Revision,true),token);
                return I18n.Get("Podcast episode planned in downloads.", "d03be2a98786");});
        };
        stop.Click+=(_,_)=>work?.Cancel();close.Click+=(_,_)=>Close();
        CancelButton=close;
        Shown+=(_,_)=>RunLocal(Render);
    }

    private void Render()
    {
        var selected=Feed?.Id;
        rendering=true;
        feeds.BeginUpdate();
        try
        {
            feeds.Items.Clear();
            foreach(var feed in engine.PodcastSubscriptions())
            {
                var row=new ListViewItem([feed.Name,feed.Episodes.ToString(),feed.Status??I18n.Get("Not yet loaded", "f12d01202f89")]){Tag=feed};
                feeds.Items.Add(row);
                if(feed.Id==selected)row.Selected=true;
            }
            if(feeds.SelectedItems.Count==0&&feeds.Items.Count>0)feeds.Items[0].Selected=true;
        }
        finally{feeds.EndUpdate();rendering=false;}
        RenderEpisodes();
    }
    private void RenderEpisodes()
    {
        string? selected=Episode?.Id;
        episodes.BeginUpdate();
        try
        {
            episodes.Items.Clear();
            if(Feed is {} feed)
                foreach(var episode in engine.PodcastEpisodes(feed.Id))
                {
                    var row=new ListViewItem(new[]{episode.Title,episode.Published?.ToLocalTime().ToString("g")??"–",
                        episode.Seconds is int seconds?TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss"):"–",episode.DownloadStatus??"–"}){Tag=episode};
                    episodes.Items.Add(row);
                    if(episode.Id==selected)row.Selected=true;
                }
            if(episodes.SelectedItems.Count==0&&episodes.Items.Count>0)episodes.Items[0].Selected=true;
        }
        finally{episodes.EndUpdate();}
        update.Enabled=work==null&&Feed!=null;
        SelectEpisode();
    }
    private void SelectEpisode()
    {
        var selected=Episode;
        media.Items.Clear();
        if(selected!=null)media.Items.AddRange(selected.Media.Select(item=>new MediaChoice(item)).Cast<object>().ToArray());
        if(media.Items.Count>0)media.SelectedIndex=0;
        info.Text=selected==null?"":string.Join(" · ",new[]{selected.Author,selected.Language}.OfType<string>().Where(text=>text!=""))+
            Environment.NewLine+selected.Description;
        download.Enabled=work==null&&media.Items.Count>0;
    }

    private ComboBox Routes(string? preferred=null)
    {
        var picker=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Protected podcast tunnel", "7a4fe9855529")};
        foreach(var profile in engine.MovieRoutes())
            picker.Items.Add(new RouteChoice(profile.Id,profile.Name));
        picker.SelectedIndex=picker.Items.Cast<RouteChoice>().ToList().FindIndex(choice=>choice.Id==preferred);
        if(picker.SelectedIndex<0&&picker.Items.Count>0)picker.SelectedIndex=0;
        return picker;
    }
    private async Task Edit(PodcastSubscriptionView? existing)
    {
        using var form=new Form();
        ServicesWindow.Style(form,existing==null?I18n.Get("Adding a Podcast", "9eac3b96d7a7"):I18n.Get("Editing Podcasts", "b230c4430b28"),new Size(680,365));
        var grid=ServicesWindow.Grid(form,6);
        var name=new TextBox{Dock=DockStyle.Fill,AccessibleName="Name",Text=existing?.Name??""};
        var address=new TextBox{Dock=DockStyle.Fill,AccessibleName=I18n.Get("HTTPS feed address", "a8d4d51c89b3"),Text=existing==null?"":engine.PodcastAddress(existing.Id)};
        var route=Routes(existing?.Route);
        var automatic=new CheckBox{Text=I18n.Get("Update feed in the background", "8f2e556a794f"),Checked=existing?.Automatic==true,AutoSize=true};
        var minutes=new NumericUpDown{Minimum=15,Maximum=1440,Value=existing?.Minutes??60,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Interval in minutes", "95a580e84dd2")};
        ServicesWindow.Row(grid,"Name",name,0);ServicesWindow.Row(grid,I18n.Get("Feed address", "657ba6030fce"),address,1);
        ServicesWindow.Row(grid,I18n.Get("Connection", "036781f17340"),route,2);ServicesWindow.Row(grid,I18n.Get("Automatic", "2fb4dbdd0eaa"),automatic,3);
        ServicesWindow.Row(grid,I18n.Get("Interval (minutes)", "035470e94455"),minutes,4);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;grid.Controls.Add(save,1,5);form.AcceptButton=save;
        if(await SettingsNavigator.Edit(this,form)!=DialogResult.OK)return;
        if(route.SelectedItem is not RouteChoice choice)throw new FormatException(I18n.Get("Select a protected tunnel.", "2b34127e3922"));
        var change=new PodcastSubscriptionChange(existing?.Id,name.Text,address.Text,choice.Id,automatic.Checked,(int)minutes.Value);
        var review=engine.PreviewPodcastSubscription(change);
        if(MessageBox.Show(this,I18n.Get("Subscription ‘Subscription’", "765cdfd115c5")+review.Name+(I18n.Get("‘for", "c1d4cecbc10e") + " ")+review.Host+(" " + I18n.Get("Store?", "5a7505990d85")),"Podcast",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.SavePodcastSubscription(change with{Revision=review.Revision,Confirm=true});Render();
    }
    private async Task Import()
    {
        using var open=new OpenFileDialog{Filter="OPML files|*.opml;*.xml",CheckFileExists=true};
        if(open.ShowDialog(this)!=DialogResult.OK)return;
        using var form=new Form();
        ServicesWindow.Style(form,"OPML-Import",new Size(790,500));
        var choice=Routes();
        var rows=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Select new podcast subscriptions", "2b5bdf32fc35")};
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=44};
        var commit=MainWindow.Button(I18n.Get("Adding Selected", "220464e0cf2c"),true);
        buttons.Controls.Add(commit);form.Controls.AddRange([rows,buttons,choice]);choice.Dock=DockStyle.Top;
        PodcastImportReview? reviewed=null;
        void Preview()
        {
            rows.Items.Clear();reviewed=null;commit.Enabled=false;
            if(choice.SelectedItem is not RouteChoice route)return;
            reviewed=engine.PreviewPodcastImport(new(open.FileName,route.Id));
            foreach(var entry in reviewed.Feeds.Where(entry=>!entry.Existing))
                rows.Items.Add(entry.Name+" · "+entry.Host,false);
            commit.Enabled=rows.Items.Count>0;
        }
        choice.SelectedIndexChanged+=(_,_)=>{try{Preview();}catch(Exception error)when(error is not OutOfMemoryException){Problem(error);}};
        commit.DialogResult=DialogResult.OK;form.AcceptButton=commit;Preview();
        if(await SettingsNavigator.Edit(this,form)!=DialogResult.OK||reviewed==null||choice.SelectedItem is not RouteChoice routeId)return;
        var available=reviewed.Feeds.Where(entry=>!entry.Existing).ToArray();
        var selected=rows.CheckedIndices.Cast<int>().Select(index=>available[index].Id).ToArray();
        if(selected.Length==0)return;
        engine.ApplyPodcastImport(new(open.FileName,routeId.Id,selected,reviewed.Revision,true));Render();
    }
    private async void RunEditor(Func<Task> action)
    {
        if(work!=null||LocalSessionGuard.Covered)return;
        try{await action();}catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)Problem(error);}
    }
    private void RunLocal(Action action)
    {
        if(work!=null||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){Problem(error);}
    }
    private async Task Run(Func<CancellationToken,Task<string>> action)
    {
        if(work!=null||LocalSessionGuard.Covered)return;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        work=operation;stop.Enabled=true;update.Enabled=download.Enabled=false;
        status.Text=I18n.Get("Procedure is ongoing …", "500ed9b0aac3");
        try
        {
            string result=await Task.Run(()=>action(operation.Token),operation.Token);
            if(!IsDisposed&&!operation.IsCancellationRequested){Render();status.Text=result;}
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("The process is terminated.", "77ce6237bdfe");}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)Problem(error);}
        finally
        {
            work=null;
            if(!IsDisposed){stop.Enabled=false;update.Enabled=Feed!=null;download.Enabled=Episode!=null&&media.SelectedItem!=null;}
        }
    }
    private void Problem(Exception error)=>status.Text=error is FormatException&&!error.Message.Contains("://")?
        error.Message:I18n.Get("Activity not currently possible. Check podcast feed and connection.", "3e82d641669c");
    protected override void OnFormClosing(FormClosingEventArgs e){lifetime.Cancel();base.OnFormClosing(e);}
    protected override void Dispose(bool disposing){if(disposing&&!IsDisposed){lifetime.Cancel();lifetime.Dispose();}base.Dispose(disposing);}
}
