using MultiTunnelDL.Core;

internal sealed class DlnaSearchWindow:Form
{
    private sealed record Source(string Id,string Name,string Kind)
    {
        public string Key=>Kind+":"+Id;
        public override string ToString()=>Name+" · "+Kind.ToUpperInvariant();
    }
    private sealed record Match(DlnaClientLibrary Library,DlnaClientPage Page,DlnaClientItem Item);
    private sealed record MusicMatch(PrivateMediaView Page,PrivateMediaRow Row);
    private readonly Engine engine;
    private readonly CheckedListBox libraries=new(){Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Home search sources", "b517a9d06be0")};
    private readonly FlowLayoutPanel choices=new(){AutoSize=true,Dock=DockStyle.Bottom,WrapContents=true};
    private readonly TextBox query=new(){Dock=DockStyle.Fill,PlaceholderText=I18n.Get("Title, Artist, Album", "128123d52987"),AccessibleName=I18n.Get("Search text for media libraries", "e3257b10917d")};
    private readonly ListView results=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
        AccessibleName=I18n.Get("Media library search results", "b2d87bab816b")};
    private readonly ListView sources=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Search status per media library", "21c366cc52b5")};
    private readonly Button search=MainWindow.Button(I18n.Get("Search", "dd097e77dd73"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),details=MainWindow.Button(I18n.Get("Opening the medium …", "38c026022b52"),true);
    private readonly Label status=new(){AutoSize=true,AccessibleName=I18n.Get("Library search status", "ad3bf28f60ba")};
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? operation;
    private bool loading;

    internal DlnaSearchWindow(Engine engine)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Home network · Media search", "cd2b2c822d6e"),new Size(1150,700));MinimumSize=new Size(720,480);
        FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;
        DesktopPlacement.Track(this);
        DesktopAccess.Status(status,"homeMediaSearchStatus",I18n.Get("Home network media search", "4b130fcbbcb2"));
        libraries.AccessibleDescription=I18n.Get("Select or de-select sources with the spacebar.", "dbdddefd1991");
        results.AccessibleDescription=I18n.Get("Upon entering, open the details of the selected media source.", "80157c39a86d");
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var toolbar=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=3};
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(query,0,0);toolbar.Controls.Add(search,1,0);toolbar.Controls.Add(cancel,2,0);root.Controls.Add(toolbar,0,0);
        var panes=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2};
        panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,26));panes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,74));
        panes.RowStyles.Add(new RowStyle(SizeType.Percent,74));panes.RowStyles.Add(new RowStyle(SizeType.Percent,26));
        var group=new GroupBox{Text=I18n.Get("Libraries", "b131d1744442"),Dock=DockStyle.Fill};
        Button all=MainWindow.Button(I18n.Get("All", "3801a35c5182")),none=MainWindow.Button(I18n.Get("None", "8a572015c49b")),manage=MainWindow.Button("DLNA …"),music=MainWindow.Button(I18n.Get("Musical instruments …", "13348b48d3de"));
        choices.Controls.AddRange([all,none,manage,music]);group.Controls.Add(libraries);group.Controls.Add(choices);
        panes.Controls.Add(group,0,0);panes.SetRowSpan(group,2);
        results.Columns.Add(I18n.Get("Title", "abcafc82daaf"),220);results.Columns.Add(I18n.Get("Library", "70862cdee3da"),145);results.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"),85);
        results.Columns.Add(I18n.Get("Type", "1b024183cb33"),95);results.Columns.Add("Interpret / Album",150);results.Columns.Add(I18n.Get("Variants", "741cba75cbb7"),80);results.Columns.Add(I18n.Get("Size", "aedc3f80989a"),100);
        sources.Columns.Add(I18n.Get("Library", "70862cdee3da"),230);sources.Columns.Add(I18n.Get("Results", "35e122b84ca2"),90);sources.Columns.Add("Status",440);
        panes.Controls.Add(results,1,0);panes.Controls.Add(sources,1,1);root.Controls.Add(panes,0,1);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};footer.Controls.AddRange([details,status]);root.Controls.Add(footer,0,2);
        Controls.Add(root);
        DesktopAccess.KeysFor(this,query,libraries,results,sources,details);
        all.Click+=(_,_)=>CheckAll(true);none.Click+=(_,_)=>CheckAll(false);
        manage.Click+=(_,_)=>{using var window=new DlnaClientWindow(engine);window.ShowDialog(this);LoadSources();};
        music.Click+=(_,_)=>{using var window=new PrivateMediaWindow(engine,kind:"daap");window.ShowDialog(this);LoadSources();};
        libraries.ItemCheck+=(_,_)=>{if(!loading&&IsHandleCreated)BeginInvoke(()=>Buttons());};
        search.Click+=async(_,_)=>await Search();
        cancel.Click+=(_,_)=>operation?.Cancel();
        query.TextChanged+=(_,_)=>Buttons();
        query.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Search();}};
        results.SelectedIndexChanged+=(_,_)=>Buttons();details.Click+=(_,_)=>OpenMatch();
        results.DoubleClick+=(_,_)=>OpenMatch();
        Shown+=(_,_)=>query.Focus();
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        LoadSources();Buttons();
    }

    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private void LoadSources()
    {
        var previous=libraries.Items.Cast<Source>().Select(item=>item.Key).ToHashSet(StringComparer.Ordinal);
        var chosen=libraries.CheckedItems.Cast<Source>().Select(item=>item.Key).ToHashSet(StringComparer.Ordinal);
        var available=engine.DlnaSavedLibraries().Select(profile=>new Source(profile.Id,profile.Name,"dlna"))
            .Concat(engine.PrivateMediaProfiles().Where(profile=>profile.Kind is "daap" or "mpd" or "lms")
                .Select(profile=>new Source(profile.Id,profile.Name,profile.Kind))).ToArray();
        loading=true;libraries.Items.Clear();
        foreach(var source in available)
            libraries.Items.Add(source,!previous.Contains(source.Key)||chosen.Contains(source.Key));
        loading=false;Buttons();
    }
    private void CheckAll(bool selected)
    {
        loading=true;
        for(int i=0;i<libraries.Items.Count;i++)libraries.SetItemChecked(i,selected);
        loading=false;Buttons();
    }
    private void Buttons()
    {
        if(IsDisposed||!Unlocked())return;
        bool idle=operation==null;
        libraries.Enabled=query.Enabled=choices.Enabled=idle;
        search.Enabled=idle&&query.Text.Trim().Length>0&&libraries.CheckedItems.Count>0;
        cancel.Enabled=!idle;details.Enabled=idle&&results.SelectedItems.Count==1;
    }
    private async Task Search()
    {
        if(operation!=null||!Unlocked()||libraries.CheckedItems.Count==0||string.IsNullOrWhiteSpace(query.Text))return;
        string text=query.Text.Trim();
        var chosen=libraries.CheckedItems.Cast<Source>().ToArray();
        if(MessageBox.Show(this,"„"+text+(I18n.Get("‘ over", "f0bc127bdb5f") + " ")+chosen.Length+(" " + I18n.Get("Looking for selected private library profiles?", "3e5e98b1b83e")),
            "Medienbibliotheken",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);operation=stop;
        results.Items.Clear();sources.Items.Clear();status.Text=I18n.Get("Search …", "51942c20d177");Buttons();
        try
        {
            var found=await engine.SearchHomeMedia(new(chosen.Where(item=>item.Kind=="dlna").Select(item=>item.Id).ToArray(),
                chosen.Where(item=>item.Kind!="dlna").Select(item=>item.Id).ToArray(),text,32,true),stop.Token);
            if(IsDisposed||!Unlocked())return;
            foreach(var source in found.Dlna)
            {
                int count=0;
                if(source.Library!=null)
                foreach(var page in source.Pages)
                foreach(var item in page.Page.Items.Where(item=>page.Matches.Contains(item.Id,StringComparer.Ordinal)))
                {
                    long? size=item.Resources.Select(resource=>resource.Bytes).FirstOrDefault(value=>value.HasValue);
                    string artist=string.Join(" · ",new[]{item.Artist,item.Album}.Where(value=>!string.IsNullOrEmpty(value)));
                    results.Items.Add(new ListViewItem([item.Name,source.Name,"DLNA",item.Kind,artist,item.Resources.Length.ToString(),
                        size.HasValue?size.Value.ToString("N0")+" B":"–"]){Tag=new Match(source.Library,page.Page,item)});
                    count++;
                }
                sources.Items.Add(new ListViewItem([source.Name+" · DLNA",count.ToString(),source.Issue??(source.More?I18n.Get("Other entries available", "39674bab5029"):"Finished")]));
            }
            foreach(var source in found.Music)
            {
                int count=0;
                foreach(var page in source.Pages)
                foreach(var row in page.Rows)
                {
                    string artist=string.Join(" · ",new[]{row.Artist,row.Album}.Where(value=>!string.IsNullOrEmpty(value)));
                    string mediaKind=source.Kind=="daap"&&row.Detail is ("mp4" or "m4v" or "mov" or "mkv")?"Video":"Audio";
                    results.Items.Add(new ListViewItem([row.Name,source.Name,source.Kind.ToUpperInvariant(),mediaKind,artist,"1",
                        row.Bytes.HasValue?row.Bytes.Value.ToString("N0")+" B":"–"]){Tag=new MusicMatch(page,row)});
                    count++;
                }
                sources.Items.Add(new ListViewItem([source.Name+" · "+source.Kind.ToUpperInvariant(),count.ToString(),source.Issue??(source.More?I18n.Get("Other entries available", "39674bab5029"):"Finished")]));
            }
            status.Text=results.Items.Count+(" " + I18n.Get("Hits from", "236c51f017fb") + " ")+(found.Dlna.Length+found.Music.Length)+(" " + I18n.Get("Libraries", "b131d1744442"));
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Search cancelled.", "e06aa473b2e2");}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{operation=null;if(!IsDisposed)Buttons();}
    }
    private void OpenMatch()
    {
        if(!Unlocked()||operation!=null||results.SelectedItems.Count!=1)return;
        switch(results.SelectedItems[0].Tag)
        {
            case Match match:
                using(var window=new DlnaClientWindow(engine,initialLibrary:match.Library,initialPage:match.Page,initialItem:match.Item.Id))
                    window.ShowDialog(this);
                break;
            case MusicMatch musicMatch:
                using(var window=new PrivateMediaWindow(engine,kind:musicMatch.Page.Kind,initialView:musicMatch.Page,initialRow:musicMatch.Row.Id))
                    window.ShowDialog(this);
                break;
        }
    }

    protected override bool ProcessCmdKey(ref Message message,Keys keyData)
    {
        if(!Unlocked())return base.ProcessCmdKey(ref message,keyData);
        switch(KeyboardCommands.Resolve("home-media",keyData))
        {
            case "help":
                KeyboardCommands.Help(this,"home-media");return true;
            case "filter" when query.CanFocus:
                query.Focus();query.SelectAll();return true;
            case "area-next" or "area-prev":
                if(DesktopAccess.Move((keyData&Keys.Shift)!=0,query,libraries,results,sources,details))return true;
                break;
            case "select-visible" when operation==null&&libraries.ContainsFocus:
                CheckAll(true);return true;
            case "clear-visible" when operation==null&&libraries.ContainsFocus:
                CheckAll(false);return true;
            case "inspect" when results.ContainsFocus:
                OpenMatch();return true;
            case "cancel":
                if(operation!=null)operation.Cancel();else Close();
                return true;
        }
        return base.ProcessCmdKey(ref message,keyData);
    }
}
