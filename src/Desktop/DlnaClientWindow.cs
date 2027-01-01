using MultiTunnelDL.Core;

internal sealed class DlnaClientWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record LibraryChoice(DlnaClientLibrary Library)
    {public override string ToString()=>Library.Endpoint.Name+" · "+Library.Endpoint.Control;}
    private sealed record ResourceChoice(int Index,DlnaClientResource Resource)
    {public override string ToString()=>Resource.Mime+" · "+Resource.Resolution+" · "+(Resource.Bytes is long bytes?$"{bytes:N0} Bytes":I18n.Get("Size unknown", "9cf7873ae9ee"));}
    private sealed record SavedChoice(DlnaSavedLibrary Library)
    {public override string ToString()=>Library.Name+" · "+(Uri.TryCreate(Library.Endpoint.Description,UriKind.Absolute,out var address)?address.Authority:Library.Endpoint.Name);}
    private readonly Engine engine;
    private readonly ComboBox adapters=new(){Width=260,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Local DLNA network adapter", "4cf2327add56")};
    private readonly TextBox address=new(){Width=360,PlaceholderText="http://192.168.x.x:Port/description.xml",AccessibleName=I18n.Get("DLNA equipment description", "fb24634af935")};
    private readonly ComboBox libraries=new(){Width=470,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="DLNA-Medienbibliothek"};
    private readonly ComboBox savedLibraries=new(){Width=340,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Stored DLNA libraries", "1fdccfa2ec2c")};
    private readonly TextBox savedName=new(){Width=190,PlaceholderText=I18n.Get("Library name", "7668833f2595"),AccessibleName=I18n.Get("Name for storing the DLNA library", "550209b8746b")};
    private readonly ListView items=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
        AccessibleName=I18n.Get("Folders and media of the DLNA library", "adb4a2823049")};
    private readonly TextBox query=new(){Width=240,PlaceholderText=I18n.Get("Title, artist, album, genre", "8e75fc4c8f2c"),AccessibleName=I18n.Get("Search DLNA library", "cd6615159759")};
    private readonly ComboBox resources=new(){Width=430,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Variant of the selected media file", "a47b164a5189")};
    private readonly Label location=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Current media folder", "98b3c1faf768")},
        detail=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Media information", "b17f280bd860")},
        status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("DLNA connection status", "592a1d6da544")},
        transfer=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("DLNA file retrieval status", "84dae09c29e8")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName="DLNA-Dateiabruf"};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=10240,Width=100,AccessibleName=I18n.Get("Maximum file size in MiB", "80e962dd9cb8")};
    private readonly Button review=MainWindow.Button(I18n.Get("Connect …", "9d91c6cb3193"),true),select=MainWindow.Button(I18n.Get("Opening the library …", "2e2f427844d0"),true),
        previous=MainWindow.Button(I18n.Get("Previous page", "e626e7985513")),next=MainWindow.Button(I18n.Get("Next page", "85cd976e06fc")),up=MainWindow.Button(I18n.Get("One level higher", "0f4b9c5df2d3")),
        root=MainWindow.Button(I18n.Get("Starting page", "e04d24c52b3d")),open=MainWindow.Button(I18n.Get("Opening the folder", "86c38b0a00e4")),find=MainWindow.Button(I18n.Get("Search", "dd097e77dd73")),
        download=MainWindow.Button(I18n.Get("Download file …", "40a31ddc494a"),true),play=MainWindow.Button(I18n.Get("Reproduction …", "542557ff0441"),true),cancel=MainWindow.Button(I18n.Get("Cancel download", "15c3d8c5349a")),
        openSaved=MainWindow.Button(I18n.Get("Open the stored …", "dec267fa93d4")),saveLibrary=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540")),forgetLibrary=MainWindow.Button(I18n.Get("Remove …", "ffcb437988b3"));
    private readonly Button refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f")),cover=MainWindow.Button(I18n.Get("Show the cover …", "92c25616893d"));
    private readonly CheckBox autoRefresh=new(){Text=I18n.Get("Automatically check for changes", "3e7d17e51020"),AutoSize=true,
        AccessibleDescription=I18n.Get("Check the selected local library for catalog changes every 30 seconds.", "dff0d7ff1443")};
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private readonly System.Windows.Forms.Timer updateTimer=new(){Interval=30000};
    private readonly Stack<(string Id,string Name)> parents=new();
    private DlnaClientLibrary? library;
    private DlnaClientPage? page;
    private string objectId="0",objectName=I18n.Get("Starting page", "e04d24c52b3d"),search="";
    private string? systemUpdateId;
    private DateTimeOffset lastBrowse;
    private bool busy;
    internal DlnaClientWindow(Engine engine,PrivateMediaDiscovered? discovered=null,
        DlnaClientLibrary? initialLibrary=null,DlnaClientPage? initialPage=null,string? initialItem=null)
    {
        this.engine=engine;ServicesWindow.Style(this,"DLNA · Medienbibliotheken",new Size(1100,720));MinimumSize=new Size(680,500);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=9,Padding=new Padding(10)};
        for(int i=0;i<9;i++)layout.RowStyles.Add(new RowStyle(i==4?SizeType.Percent:SizeType.AutoSize,i==4?100:0));
        var searchLibraries=MainWindow.Button(I18n.Get("Searching libraries …", "ed6e7bd7358a"));
        layout.Controls.Add(Bar(savedLibraries,openSaved,savedName,saveLibrary,forgetLibrary,searchLibraries),0,0);
        layout.Controls.Add(Bar(adapters,address,review),0,1);
        layout.Controls.Add(Bar(libraries,select,status),0,2);
        layout.Controls.Add(Bar(root,up,previous,next,refresh,autoRefresh,query,find,location),0,3);
        items.Columns.Add(I18n.Get("Title", "abcafc82daaf"),290);items.Columns.Add(I18n.Get("Type", "1b024183cb33"),140);items.Columns.Add("Interpret",180);items.Columns.Add("Album",180);items.Columns.Add(I18n.Get("Variants", "741cba75cbb7"),90);
        layout.Controls.Add(items,0,4);layout.Controls.Add(Bar(open,cover,detail),0,5);
        layout.Controls.Add(Bar(resources,new Label{Text="Max. MiB",AutoSize=true},maximum,play,download),0,6);
        layout.Controls.Add(Bar(cancel,transfer),0,7);
        layout.Controls.Add(progress,0,8);Controls.Add(layout);
        foreach(var adapter in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(discovered!=null&&!discovered.RequiresTls&&!discovered.Peer.Contains(':'))
        {
            address.Text=new UriBuilder("http",discovered.Peer,discovered.Port,discovered.Path??"/").Uri.AbsoluteUri;
            for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&
                choice.Adapter.Id==discovered.AdapterId&&choice.Adapter.Address==discovered.Adapter){adapters.SelectedIndex=i;break;}
        }
        adapters.SelectedIndexChanged+=(_,_)=>Reset();
        address.TextChanged+=(_,_)=>Reset();
        review.Click+=async(_,_)=>await Run(Review);
        select.Click+=async(_,_)=>await Run(SelectLibrary);
        openSaved.Click+=async(_,_)=>await Run(OpenSavedLibrary);
        saveLibrary.Click+=async(_,_)=>await Run(SaveLibrary);
        forgetLibrary.Click+=async(_,_)=>await Run(ForgetLibrary);
        searchLibraries.Click+=(_,_)=>{using var searchWindow=new DlnaSearchWindow(engine);searchWindow.ShowDialog(this);};
        savedLibraries.SelectedIndexChanged+=(_,_)=>Buttons();
        savedName.TextChanged+=(_,_)=>Buttons();
        libraries.SelectedIndexChanged+=(_,_)=>Buttons();
        root.Click+=async(_,_)=>await Run(async()=>{await Browse("0",I18n.Get("Starting page", "e04d24c52b3d"),0,"");parents.Clear();Buttons();});
        up.Click+=async(_,_)=>await Run(async()=>{if(parents.TryPeek(out var parent)){await Browse(parent.Id,parent.Name,0,"");parents.Pop();Buttons();}});
        previous.Click+=async(_,_)=>await Run(()=>Browse(objectId,objectName,Math.Max(0,(page?.Start??0)-32),search));
        next.Click+=async(_,_)=>await Run(()=>Browse(objectId,objectName,(page?.Start??0)+(page?.Returned??0),search));
        refresh.Click+=async(_,_)=>await Run(()=>Browse(objectId,objectName,page?.Start??0,search));
        autoRefresh.CheckedChanged+=async(_,_)=>await ToggleAutoRefresh();
        updateTimer.Tick+=async(_,_)=>await Run(CheckVersion);
        find.Click+=async(_,_)=>await Run(()=>Browse(objectId,objectName,0,query.Text.Trim()));
        query.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Run(()=>Browse(objectId,objectName,0,query.Text.Trim()));}};
        open.Click+=async(_,_)=>await Run(OpenFolder);
        items.DoubleClick+=async(_,_)=>await Run(Selected()?.Container==true?OpenFolder:Play);
        items.SelectedIndexChanged+=(_,_)=>UpdateResources();resources.SelectedIndexChanged+=(_,_)=>Buttons();
        download.Click+=async(_,_)=>await Run(Download);
        play.Click+=async(_,_)=>await Run(Play);
        cover.Click+=async(_,_)=>await Run(Cover);
        cancel.Click+=(_,_)=>{var current=engine.DlnaClientCurrent();if(current.Id!=null&&Confirm(I18n.Get("Cancel this DLNA download?", "eb19c8825bca")))engine.StopDlnaClientDownload(new(current.Id,true));};
        LoadSaved();
        if(initialLibrary!=null&&initialPage!=null&&initialLibrary.Id==initialPage.Library)
        {
            address.Text=initialLibrary.Endpoint.Description;
            for(int index=0;index<adapters.Items.Count;index++)
                if(adapters.Items[index] is AdapterChoice adapter&&adapter.Adapter.Id==initialLibrary.Endpoint.Binding.AdapterId&&
                    adapter.Adapter.Address==initialLibrary.Endpoint.Binding.Adapter){adapters.SelectedIndex=index;break;}
            Reset();library=initialLibrary;libraries.Items.Add(new LibraryChoice(initialLibrary));libraries.SelectedIndex=0;
            savedName.Text=initialLibrary.Endpoint.Name;status.Text=initialLibrary.Endpoint.Name;
            RenderPage(initialPage,initialPage.ObjectId,I18n.Get("Search results", "275e2cb46bd9"),initialPage.Query??"",initialItem);
        }
        timer.Tick+=(_,_)=>RefreshTransfer();timer.Start();Buttons();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();updateTimer.Stop();updateTimer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string prompt)=>Unlocked()&&MessageBox.Show(this,prompt,"DLNA",MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private DlnaClientItem? Selected()=>items.SelectedItems.Count==1?items.SelectedItems[0].Tag as DlnaClientItem:null;
    private void Reset()
    {
        autoRefresh.Checked=false;
        libraries.Items.Clear();library=null;page=null;parents.Clear();items.Items.Clear();resources.Items.Clear();
        location.Text=detail.Text=status.Text="";Buttons();
    }
    private void Buttons()
    {
        if(IsDisposed||!Unlocked())return;
        adapters.Enabled=address.Enabled=libraries.Enabled=!busy;
        review.Enabled=!busy&&adapters.SelectedItem!=null&&address.TextLength>0;
        select.Enabled=!busy&&libraries.SelectedItem is LibraryChoice;
        savedLibraries.Enabled=!busy;
        openSaved.Enabled=forgetLibrary.Enabled=!busy&&savedLibraries.SelectedItem is SavedChoice;
        savedName.Enabled=!busy&&library!=null;
        saveLibrary.Enabled=!busy&&library!=null&&!string.IsNullOrWhiteSpace(savedName.Text);
        bool connected=!busy&&library!=null;
        root.Enabled=connected;up.Enabled=connected&&parents.Count>0;previous.Enabled=connected&&(page?.Start??0)>0;next.Enabled=connected&&page?.More==true;
        refresh.Enabled=connected&&page!=null;
        autoRefresh.Enabled=connected&&page!=null;
        query.Enabled=find.Enabled=connected&&DlnaLibraryClient.CanSearch(library!.SearchFields);
        open.Enabled=connected&&Selected()?.Container==true;
        resources.Enabled=maximum.Enabled=connected;
        download.Enabled=connected&&page!=null&&Selected()?.Container==false&&resources.SelectedItem!=null&&
            engine.DlnaClientCurrent().State is not ("connecting" or "downloading");
        play.Enabled=connected&&page!=null&&Selected()?.Container==false&&resources.SelectedItem is ResourceChoice chosen&&
            DlnaLibraryClient.Viewable(chosen.Resource);
        cover.Enabled=connected&&page!=null&&Selected()?.ArtworkUrl!=null;
        play.Text=resources.SelectedItem is ResourceChoice image&&DlnaLibraryClient.ImageMime(image.Resource.Mime)?I18n.Get("Show picture …", "e2d20ac451f2"):I18n.Get("Reproduction …", "542557ff0441");
    }
    private async Task Review()
    {
        if(adapters.SelectedItem is not AdapterChoice adapter)return;
        if(!Confirm((I18n.Get("The specified private DLNA device description via", "668d0b21ce0a") + " ")+adapter.Adapter.Name+(" " + I18n.Get("Retrieve?", "2af09aad376e"))))return;
        Reset();
        var result=await engine.ReviewDlnaClient(new(address.Text.Trim(),new(adapter.Adapter.Address,adapter.Adapter.Id),true),lifetime.Token);
        if(IsDisposed)return;
        foreach(var entry in result)libraries.Items.Add(new LibraryChoice(entry));
        if(libraries.Items.Count>0)libraries.SelectedIndex=0;
        status.Text=result.Length==0?I18n.Get("No DLNA library found.", "c81f0e7fbc18"):result.Length+(" " + I18n.Get("Library(s) found.", "021e01ed1887"));
    }
    private async Task SelectLibrary()
    {
        if(libraries.SelectedItem is not LibraryChoice choice)return;
        if(!Confirm(choice.Library.Endpoint.Name+" · "+choice.Library.Endpoint.Control+(" " + I18n.Get("Opening?", "c9e832413e9d"))))return;
        var selected=await engine.SelectDlnaClient(new(choice.Library.Id,true),lifetime.Token);
        await ShowLibrary(selected,selected.Endpoint.Name);
    }
    private void LoadSaved(string? selected=null)
    {
        savedLibraries.Items.Clear();
        foreach(var item in engine.DlnaSavedLibraries())
        {
            int index=savedLibraries.Items.Add(new SavedChoice(item));
            if(item.Id==selected)savedLibraries.SelectedIndex=index;
        }
        if(savedLibraries.SelectedIndex<0&&savedLibraries.Items.Count>0)savedLibraries.SelectedIndex=0;
    }
    private async Task OpenSavedLibrary()
    {
        if(savedLibraries.SelectedItem is not SavedChoice choice||
            !Confirm(choice.Library.Name+" · "+choice.Library.Endpoint.Description+(" " + I18n.Get("Opening?", "c9e832413e9d"))))return;
        var selected=await engine.OpenDlnaLibrary(new(choice.Library.Id,true),lifetime.Token);
        if(IsDisposed)return;
        address.Text=selected.Endpoint.Description;
        for(int index=0;index<adapters.Items.Count;index++)
        {
            if(adapters.Items[index] is AdapterChoice adapter&&adapter.Adapter.Id==selected.Endpoint.Binding.AdapterId&&
                adapter.Adapter.Address==selected.Endpoint.Binding.Adapter){adapters.SelectedIndex=index;break;}
        }
        Reset();
        libraries.Items.Add(new LibraryChoice(selected));libraries.SelectedIndex=0;
        await ShowLibrary(selected,choice.Library.Name);
    }
    private async Task ShowLibrary(DlnaClientLibrary selected,string alias)
    {
        if(IsDisposed)return;
        autoRefresh.Checked=false;library=selected;page=null;parents.Clear();items.Items.Clear();resources.Items.Clear();savedName.Text=alias;
        status.Text=alias+(selected.SearchFields.Length==0?(" " + I18n.Get("· Folder view", "369e2ba7dda5")):(" " + I18n.Get("· Search available", "dead6e2cacb4")));
        await Browse("0",I18n.Get("Starting page", "e04d24c52b3d"),0,"");
    }
    private Task SaveLibrary()
    {
        if(library==null||!Confirm(I18n.Get("The checked library under \"", "fa0f5e41e35d")+savedName.Text.Trim()+I18n.Get("“Store?”", "9c418f7e9675")))return Task.CompletedTask;
        var saved=engine.SaveDlnaLibrary(new(library.Id,savedName.Text.Trim(),Confirm:true));
        LoadSaved(saved.Id);status.Text=saved.Name+(" " + I18n.Get("· Saved", "bf4981dfe253"));
        return Task.CompletedTask;
    }
    private Task ForgetLibrary()
    {
        if(savedLibraries.SelectedItem is SavedChoice selected&&Confirm(I18n.Get("The stored library", "e434ffeef03c")+selected.Library.Name+I18n.Get("‘Remove?’", "33d13a5c66d8")))
        {
            engine.ForgetDlnaLibrary(new(selected.Library.Id,true));LoadSaved();
        }
        return Task.CompletedTask;
    }
    private async Task Browse(string id,string name,int start,string text)
    {
        if(library==null)return;
        string? expected=page!=null&&page.ObjectId==id&&(page.Query??"")==text?page.UpdateId:null;
        string? selected=page?.ObjectId==id?Selected()?.Id:null;
        var result=await engine.BrowseDlnaClient(new(library.Id,id,start,32,text,true,expected),lifetime.Token);
        if(IsDisposed)return;
        RenderPage(result,id,name,text,result.CatalogChanged?null:selected);
        lastBrowse=DateTimeOffset.UtcNow;
        if(result.CatalogChanged)status.Text=I18n.Get("The library has been changed. The current first page has been loaded.", "6f578c4ab11e");
    }
    private async Task ToggleAutoRefresh()
    {
        if(!autoRefresh.Checked){updateTimer.Stop();systemUpdateId=null;return;}
        if(library==null||!Confirm(I18n.Get("Check the selected private media library for catalogue changes every 30 seconds?", "d2a4e2a211ae")))
        {autoRefresh.Checked=false;return;}
        await Run(CheckVersion);
        if(!IsDisposed&&autoRefresh.Checked)updateTimer.Start();
    }
    private async Task CheckVersion()
    {
        if(!autoRefresh.Checked||library==null||!Unlocked())return;
        try
        {
            var version=await engine.CheckDlnaClientVersion(new(library.Id,systemUpdateId,true),lifetime.Token);
            if(IsDisposed||!autoRefresh.Checked)return;
            bool initial=systemUpdateId==null;systemUpdateId=version.UpdateId;
            if(initial||version.Changed||DateTimeOffset.UtcNow-lastBrowse>TimeSpan.FromMinutes(4))
            {
                await Browse(objectId,objectName,version.Changed?0:page?.Start??0,search);
                if(version.Changed&&!IsDisposed)status.Text=I18n.Get("The media library was automatically updated.", "517bc1e95416");
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed){autoRefresh.Checked=false;status.Text=error is OperationCanceledException?
                I18n.Get("Automatic library check has been completed.", "0fb673aed828"):error.Message;}
        }
    }
    private void RenderPage(DlnaClientPage result,string id,string name,string text,string? selectedItem)
    {
        objectId=id;objectName=name;search=text;page=result;query.Text=text;
        items.BeginUpdate();items.Items.Clear();resources.Items.Clear();detail.Text="";
        foreach(var item in result.Items)
        {
            var row=new ListViewItem([item.Name,item.Container?I18n.Get("Folder", "33029ba1208b"):item.Kind,item.Artist??"",item.Album??"",item.Resources.Length.ToString()]){Tag=item};
            items.Items.Add(row);
            if(item.Id==selectedItem){row.Selected=true;row.Focused=true;}
        }
        items.EndUpdate();
        location.Text=name+" · "+(result.Returned==0?I18n.Get("No entries", "35719c238492"):$"{result.Start+1}–{result.Start+result.Returned}")+
            (result.Total>0?" / "+result.Total:"")+(result.Items.Length!=result.Returned?" · "+result.Items.Length+(" " + I18n.Get("Displayed hits", "95bdf46f933a")):"");
        if(items.SelectedItems.Count>0){items.SelectedItems[0].EnsureVisible();UpdateResources();}
    }
    private async Task OpenFolder()
    {
        if(Selected() is not {Container:true} item)return;
        string parentId=objectId,parentName=objectName;
        await Browse(item.Id,item.Name,0,"");
        if(!IsDisposed)parents.Push((parentId,parentName));
    }
    private void UpdateResources()
    {
        resources.Items.Clear();
        if(Selected() is {} item)
        {
            detail.Text=string.Join(" · ",new[]{item.Genre,item.Date,item.Director,item.Description}.Where(value=>!string.IsNullOrWhiteSpace(value)));
            for(int i=0;i<item.Resources.Length;i++)resources.Items.Add(new ResourceChoice(i,item.Resources[i]));
            if(resources.Items.Count>0)resources.SelectedIndex=0;
        }
        else detail.Text="";
        Buttons();
    }
    private Task Download()
    {
        if(page==null||library==null||Selected() is not {} item||resources.SelectedItem is not ResourceChoice resource)return Task.CompletedTask;
        long limit=(long)maximum.Value*1024*1024;
        string suffix=resource.Resource.Mime.ToLowerInvariant() switch
        {
            "video/mp4"=>".mp4","video/mpeg"=>".mpg","video/x-matroska"=>".mkv","video/mp2t"=>".ts","audio/mpeg"=>".mp3",
            "audio/flac" or "audio/x-flac"=>".flac","audio/mp4"=>".m4a","audio/wav" or "audio/x-wav"=>".wav",
            "image/jpeg"=>".jpg","image/png"=>".png","image/webp"=>".webp",_=>".media"
        };
        string name=new(item.Name.Take(150).Select(c=>Path.GetInvalidFileNameChars().Contains(c)||char.IsControl(c)?'_':c).ToArray());
        name=name.Trim().TrimEnd('.',' ');
        if(name.Length==0)name="Medium";
        using var save=new SaveFileDialog{Title=I18n.Get("Store DLNA medium", "51adb7939fa9"),FileName=name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)?name:name+suffix,
            AddExtension=false,Filter="All files|*.*",OverwritePrompt=false,CheckPathExists=true};
        if(save.ShowDialog(this)!=DialogResult.OK)return Task.CompletedTask;
        if(Confirm(item.Name+"\n"+resource.Resource.Url+("\n" + I18n.Get("Maximum", "688319ef744d") + " ")+maximum.Value+(" " + I18n.Get("Load MiB to the selected folder?", "2257e668f5e4"))))
            engine.StartDlnaClientDownload(new(library.Id,page.Revision,item.Id,resource.Index,Path.GetDirectoryName(save.FileName)!,
                Path.GetFileName(save.FileName),limit,true));
        RefreshTransfer();return Task.CompletedTask;
    }
    private async Task Play()
    {
        if(page==null||library==null||Selected() is not {Container:false} item||
            resources.SelectedItem is not ResourceChoice resource||!DlnaLibraryClient.Viewable(resource.Resource))return;
        if(!Confirm(item.Name+(" " + I18n.Get("Open via the selected DLNA source?", "2c33f113c2e9"))))return;
        var launch=engine.ReviewDlnaClientPlay(new(library.Id,page.Revision,item.Id,resource.Index,(long)maximum.Value*1024*1024,true));
        if(launch.Image)
        {
            byte[] bytes=await engine.ReadReviewedDlnaImage(launch,lifetime.Token);
            if(IsDisposed||!Unlocked())return;
            using var input=new MemoryStream(bytes,false);using var image=Image.FromStream(input,false,true);
            using var viewer=new ArtworkViewer(Artwork.Fit(image,4096,4096),launch.Title,true);
            viewer.ShowDialog(this);
        }
        else
        {
            using var player=new TheaterPlayerPreview(launch.Title,(sink,token)=>engine.PlayReviewedDlnaClient(launch,sink,token));
            player.ShowDialog(this);
        }
    }
    private async Task Cover()
    {
        if(page==null||library==null||Selected() is not {ArtworkUrl:not null} item)return;
        if(!Confirm(I18n.Get("The cover of “", "c1bfb972e94d")+item.Name+I18n.Get("“Retrieve from the confirmed local DLNA library?”", "b8c53eb44b4d")))return;
        var value=await engine.ReadDlnaClientArtwork(new(library.Id,page.Revision,item.Id,true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        using var input=new MemoryStream(value.Bytes,false);using var image=Image.FromStream(input,false,true);
        using var viewer=new ArtworkViewer(Artwork.Fit(image,4096,4096),value.Title,true);
        viewer.ShowDialog(this);
    }
    private void RefreshTransfer()
    {
        if(IsDisposed||!Unlocked())return;
        var value=engine.DlnaClientCurrent();
        bool running=value.State is "connecting" or "downloading";
        cancel.Enabled=running;
        transfer.Text=value.Name==null?"":value.Name+" · "+(value.State switch
        {"connecting"=>I18n.Get("Connection is established", "fb36fcdfb2e0"),"downloading"=>I18n.Get("Loading", "d0e1f091f141"),"completed"=>"Finished","saved-unindexed"=>I18n.Get("File saved · History not updated", "6ee7f3287b0c"),
            "cancelled"=>"Canceled","failed"=>I18n.Get("Error", "f6cc01cb7edb"),_=>value.State})+" · "+value.Bytes.ToString("N0")+" Bytes"+(value.Issue==null?"":" · "+value.Issue);
        progress.Style=running&&value.Total is null?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
        progress.Value=value.Total is >0?(int)Math.Clamp(value.Bytes*1000.0/value.Total.Value,0,1000):value.State=="completed"?1000:0;
        Buttons();
    }
    private async Task Run(Func<Task> operation)
    {
        if(busy||!Unlocked())return;
        busy=true;Buttons();
        try{await operation();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
}
