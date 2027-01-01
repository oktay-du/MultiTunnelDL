using MultiTunnelDL.Core;
using System.Text.RegularExpressions;

internal sealed partial class TheaterWindow
{
    private async Task<Bitmap?> ArchivePicture(Entry entry,CancellationToken token,bool background=false)
    {
        if(shelfData.HidePictures || entry.Restricted)return null;
        string? remote=shelfData.RemoteArtwork?(background?entry.Card.RemoteBackdrop??entry.Card.RemotePoster:
            entry.Card.RemotePoster??entry.Card.RemoteBackdrop):null;
        string? archive=entry.Card.Thumbnail;
        if(remote==null && archive==null)return null;
        string key=remote!=null?"gallery:"+TvLibrary.Hash(remote):"archive:"+archive;
        if(!coverCache.TryGetValue(key,out var data))
        {
            if(remote==null && entry.Hit==null || route.SelectedItem is not Choice {Id.Length:>0} choice)return null;
            data=remote!=null?await engine.GalleryArtwork(remote,choice.Id,token):await engine.ArchiveCover(archive!,choice.Id,token);
            token.ThrowIfCancellationRequested();
            if(data.Length<=512*1024)
            {
                if(coverCache.Count>=36)coverCache.Remove(coverCache.Keys.First());
                coverCache[key]=data;
            }
        }
        return await Task.Run(()=>{
            using var memory=new MemoryStream(data,false);
            using var original=Image.FromStream(memory,false,true);
                return Artwork.Fit(original,background?1600:500,720);
        },token);
    }

    private static string? Companion(Entry item,string ending,params string[] extensions)
    {
        if(!item.Ready || !Path.IsPathFullyQualified(item.Job.File) || item.Job.File.StartsWith(@"\\") ||
            Path.GetDirectoryName(item.Job.File) is not {} dir)return null;
        foreach(var ext in extensions)
        {
            var path=Path.Combine(dir,Path.GetFileNameWithoutExtension(item.Job.File)+ending+ext);
            if(File.Exists(path))return LocalShareFiles.ValidatePath(path);
        }
        return null;
    }

    private sealed record Transmission(Airing Item,string Caption){public override string ToString()=>Caption;}
    private async Task MoreSources(Entry entry)
    {
        try{
            shelfFilter.SelectedIndex=ShelfOf(entry.Section);
            UpdateCatalogSources();
            titleSearch.Text=entry.Broadcast!=null?entry.Broadcast.Show.Title:BaseTitle(entry)+
                (entry.Watch && entry.Episode!=""?" "+entry.Episode:"");
            await DiscoverTitles(entry.Hit?.Kind!="metadata");
            if(IsDisposed || LocalSessionGuard.Covered)return;
            if(!entry.Watch && entry.Hit!=null && found.TryAdd(TheaterCatalog.HitKey(entry.Hit),entry.Hit))LoadShelf();
            inventory.SelectedIndex=0;
            var focus=collection.FirstOrDefault(x=>x.Job.Id==entry.Job.Id)??(entry.Hit?.Kind=="metadata"?
                collection.FirstOrDefault(x=>!x.Restricted && MetadataMatches(x,entry.Hit)):null);
            if(focus!=null)BeginInvoke(()=>{if(!IsDisposed && !LocalSessionGuard.Covered)OpenDetails(focus);});
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){Problem(ex);}
    }
    private void OpenDetails(Entry initial)
    {
        var policy=TvLibrary.Preferences();
        var all=collection.Where(x=>initial.Restricted?x.Section==initial.Section:!x.Restricted).Select(Release).ToArray();
        var current=Release(initial);
        Airing? startLive=null;
        bool repeatSearch=false;
        using var panel=new Form();
        ServicesWindow.Style(panel,"Titeldetails",new Size(1170,785));
        panel.MinimumSize=new Size(720,565);panel.FormBorderStyle=FormBorderStyle.Sizable;panel.MaximizeBox=true;
        panel.BackColor=canvas;panel.ForeColor=ink;panel.Padding=new Padding(16);
        var heading=new Label{Height=55,UseMnemonic=false,AutoEllipsis=true,Dock=DockStyle.Top,TextAlign=ContentAlignment.MiddleLeft,ForeColor=ink};
        using var titleFont=new Font(panel.Font.FontFamily,panel.Font.Size+6,FontStyle.Bold);
        heading.Font=titleFont;
        var body=new Panel{Dock=DockStyle.Top,Height=238,Padding=new Padding(0,0,0,8)};
        var image=new PictureBox{Dock=DockStyle.Left,Width=171,BackColor=card,SizeMode=PictureBoxSizeMode.Zoom,AccessibleName=I18n.Get("Title image", "d9f5152ca61a")};
        var about=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,BackColor=card,
            ForeColor=ink,BorderStyle=BorderStyle.None,AccessibleName=I18n.Get("Description and technical details", "757d344db8ba")};
        var actors=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=89,AutoScroll=true,WrapContents=false,AccessibleName=I18n.Get("Contributors", "07c5512e2bb3")};
        var summary=new Panel{Dock=DockStyle.Fill,Padding=new Padding(10,7,8,1),BackColor=card};
        summary.Controls.AddRange([about,actors]);body.Controls.AddRange([summary,image]);
        var pages=new TabControl{Dock=DockStyle.Fill};
        var versions=Table(I18n.Get("All releases and sources", "1aebac91bf13"),("Release",293),("Version",86),("Picture",108),("Language",110),("Ton",116),
            (I18n.Get("Size", "aedc3f80989a"),98),(I18n.Get("Source", "0378894a522e"),150),(I18n.Get("Network", "e44dfb1f2b54"),123),("Seeder",77),("Leecher",82),("Status",115));
        var similar=Table(I18n.Get("Other titles", "097e39934df3"),(I18n.Get("Title", "abcafc82daaf"),306),(I18n.Get("Category", "52f2a87a419c"),115),(I18n.Get("Size", "aedc3f80989a"),110),(I18n.Get("Source", "0378894a522e"),160),(I18n.Get("Network", "e44dfb1f2b54"),128),("Seeder",78),("Leecher",78),("Status",116));
        foreach(var view in new[]{versions,similar})
        {
            var page=new TabPage(view==versions?I18n.Get("Releases and sources", "83aca76e5d80"):I18n.Get("Similar titles", "7ebaf73fe93d")){BackColor=canvas};
            page.Controls.Add(view);pages.TabPages.Add(page);
        }
        var stationsPage=new TabPage(I18n.Get("TV and recordings", "4d0fe27d865a")){BackColor=canvas};
        var screenings=Table(I18n.Get("Live and soon", "b85b1c71bc61"),(I18n.Get("Transmission date", "f8968029a35f"),166),(I18n.Get("Program", "3bd0d3a22e4a"),241),(I18n.Get("Channel", "c299f9b85cb2"),156),("Language",81),(I18n.Get("Country", "b6baff9358dd"),72),(I18n.Get("Quality", "eb718207ad94"),173),(I18n.Get("Network", "e44dfb1f2b54"),91),(I18n.Get("Source", "0378894a522e"),177));
        var sourceNames=TvLibrary.Sources().GroupBy(x=>x.Id).ToDictionary(g=>g.Key,g=>g.First().Name);
        stationsPage.Controls.Add(screenings);
        pages.TabPages.Add(stationsPage);
        bool working=false;
        using var freePage=new TabPage("Free Movies"){BackColor=canvas};
        var movieTable=Table(I18n.Get("Free alternatives and searches for providers", "e65d5088ca6a"),(I18n.Get("Provider or film", "325aeb271a36"),251),(I18n.Get("Action", "a4ad259e71cb"),157),
            ("Language",133),("Region",125),(I18n.Get("Accessibility", "5184cdf332a9"),440));
        movieTable.HideSelection=false;
        var browseRow=Bar(DockStyle.Bottom);
        void BrowseFree()
        {
            if(working || LocalSessionGuard.Covered || !CanBrowseFilms(current.Item))return;
            var selected=movieTable.SelectedItems.Count>0?movieTable.SelectedItems[0].Tag as FreeMovieLink:null;
            MovieFinder(panel,BaseTitle(current.Item),selected,current.Item.Section);
        }
        ActionButton(browseRow,I18n.Get("Details and tunnels …", "0fa8e75f97aa"),BrowseFree,true);
        ActionButton(browseRow,"Mediathekensuche …",()=>{if(!working && CanBrowseFilms(current.Item))
            MovieFinder(panel,BaseTitle(current.Item),category:current.Item.Section);});
        movieTable.ItemActivate+=(_,_)=>{try{BrowseFree();}catch(Exception ex) when(ex is not OutOfMemoryException){Problem(ex);}};
        freePage.Controls.AddRange([movieTable,browseRow]);
        void RefreshMovies(Entry item)
        {
            movieTable.Items.Clear();
            if(!CanBrowseFilms(item))
            {
                if(pages.TabPages.Contains(freePage))pages.TabPages.Remove(freePage);
                return;
            }
            if(!pages.TabPages.Contains(freePage))pages.TabPages.Add(freePage);
            var title=BaseTitle(item);
            movieTable.BeginUpdate();
            try
            {
                foreach(var p in OptionsFor(title,item.Section))
                {
                    var action=p.IsTitle?I18n.Get("Film page", "3aecd7a87d36"):p.Search!="" && title!=""?"Titelsuche":I18n.Get("Catalogue", "1c58e0c512b1");
                    movieTable.Items.Add(new ListViewItem(new[]{p.IsTitle?p.Title:p.Name,action,p.Language,p.RegionLabel,
                        (p.IsTitle?p.Name+" · ":"")+p.Note}){Tag=p,ToolTipText=p.Note});
                }
            }
            finally{movieTable.EndUpdate();}
        }
        var scheduleRow=Bar();
        var airings=Picker(I18n.Get("Live TV and broadcast dates", "24945e73193a"),395);
        scheduleRow.Controls.Add(airings);
        var see=ActionButton(scheduleRow,I18n.Get("Live now", "9135b2dadd65"),()=>{
            if(airings.SelectedItem is Transmission t){startLive=t.Item;panel.Close();}
        },true);
        var plan=ActionButton(scheduleRow,I18n.Get("Recording …", "0dd5f6673bc1"),()=>{
            if(airings.SelectedItem is Transmission t){
                try{Record(t.Item.Station,t.Item.Show,panel);}
                catch(FormatException problem){MessageBox.Show(panel,problem.Message,I18n.Get("Recording", "57b7a97b5795"));}
            }
        });
        var remind=ActionButton(scheduleRow,I18n.Get("Remembering …", "90498325626a"),()=>{
            if(airings.SelectedItem is Transmission t)
                EditReminder(t.Item.Station.SourceId,t.Item.Station.Id,t.Item.Show.Start,t.Item.Show.Caption,panel);
        });
        void TimeChoice()
        {
            bool exists=airings.SelectedItem is Transmission;
            see.Visible=airings.SelectedItem is Transmission pick && pick.Item.Show.Start<=DateTimeOffset.Now &&
                pick.Item.Show.End>DateTimeOffset.Now;
            airings.Visible=plan.Visible=remind.Visible=exists;
        }
        airings.SelectedIndexChanged+=(_,_)=>TimeChoice();
        screenings.SelectedIndexChanged+=(_,_)=>{
            if(screenings.SelectedItems.Count>0 && screenings.SelectedItems[0].Tag is Transmission tx)
                airings.SelectedItem=tx;
        };
        ActionButton(scheduleRow,I18n.Get("Search for torrent and NZB alternatives", "1e6a415d2619"),()=>{repeatSearch=true;panel.Close();});
        var feedback=new Label{Dock=DockStyle.Bottom,Height=33,UseMnemonic=false,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
        var meter=new ProgressBar{Dock=DockStyle.Bottom,Height=9,Maximum=1000,AccessibleName=I18n.Get("Download progression", "7b074dd1e267")};
        var actions=Bar(DockStyle.Bottom);
        panel.Controls.AddRange([pages,scheduleRow,body,heading,feedback,meter,actions]);
        using var lifetimeView=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var cancel=lifetimeView.Token;
        int generation=0;
        bool updating=false;
        string? issue=null;
        string? trailerPath=null;
        Entry? launch=null;
        bool edit=false;
        var transferRoute=Picker(I18n.Get("Download via", "6364a6a272ae"),210);
        foreach(var p in engine.Snapshot().Profiles.Where(x=>x.Enabled && x.Id!="direct" && x.Type!="tor"))
            transferRoute.Items.Add(new Choice(p.Id,p.Name));
        transferRoute.SelectedIndex=transferRoute.Items.Cast<Choice>().ToList().FindIndex(x=>x.Id==(route.SelectedItem as Choice)?.Id);
        var main=MainWindow.Button("Download",true);
        var trailer=ActionButton(actions,"Trailer",()=>{
            if(trailerPath==null)return;
            using var player=new TheaterPlayerPreview(trailerPath);
            player.ShowDialog(panel);
        });
        var open=ActionButton(actions,I18n.Get("Showing in the folder", "eb16be97644c"),()=>OpenEntryFile(current.Item,revealOnly:true));
        var properties=ActionButton(actions,"Dateieigenschaften …",()=>{
            var item=current.Item;
            var ready=item.Local?item.Job:engine.Snapshot().Jobs.FirstOrDefault(j=>j.Id==Id(item)&&j.Status=="Finished");
            if(ready==null)throw new FormatException(I18n.Get("First download the file.", "a76f18f5a391"));
            using var window=new LibraryFilePropertiesWindow(engine,ready.Id,cancel);
            window.ShowDialog(panel);
        });
        var castLocal=ActionButton(actions,I18n.Get("On the device …", "5ec52221fcd2"),()=>{
            var item=current.Item;
            var ready=item.Local?item.Job:engine.Snapshot().Jobs.FirstOrDefault(j=>j.Id==Id(item) && j.Status=="Finished");
            if(ready==null)throw new FormatException(I18n.Get("First download the media file.", "2500b567cf86"));
            using var deviceWindow=new TheaterServicesWindow(engine,media:ready);
            deviceWindow.ShowDialog(panel);
        });
        actions.Controls.AddRange([transferRoute,main]);
        var remember=ActionButton(actions,I18n.Get("Bookmark", "160a48abff68"),()=>{ToggleBookmark(current.Item);});
        var modify=ActionButton(actions,I18n.Get("Edit …", "92b34c61f484"),()=>{edit=true;panel.Close();});
        
        panel.CancelButton=ActionButton(actions,I18n.Get("Back", "548611ce58f7"),()=>panel.Close());
        panel.ClientSizeChanged+=(_,_)=>body.Height=Math.Clamp(panel.ClientSize.Height/3,150,302);
        using var clock=new System.Windows.Forms.Timer{Interval=900};
        string? Id(Entry e)=>!e.Remote?e.Job.Id:e.Hit==null?null:linked.GetValueOrDefault(TheaterCatalog.HitKey(e.Hit));
        DownloadItem? live=null;
        void RefreshState()
        {
            if(panel.IsDisposed || cancel.IsCancellationRequested)return;
            TimeChoice();
            if(LocalSessionGuard.Covered){panel.Close();return;}
            var e=current.Item;
            var jobs=engine.TheaterProgress();
            live=e.Local?e.Job:Id(e) is {} id?jobs.GetValueOrDefault(id):null;
            foreach(var tab in new[]{versions,similar})
                foreach(ListViewItem row in tab.Items)
                    if(row.Tag is Edition edition && Id(edition.Item) is {} key && jobs.TryGetValue(key,out var task))
                    {
                        var status=task.Status+(task.Total>0 && task.Status!="Finished"?$" {task.Bytes/(double)task.Total:P0}":"");
                        if(row.SubItems[row.SubItems.Count-1].Text!=status)row.SubItems[row.SubItems.Count-1].Text=status;
                    }
            bool ready=live is {Status:"Finished",File.Length:>0};
            bool remote=live==null && e.Hit!=null;
            bool metadataOnly=remote && e.Hit?.Kind=="metadata";
            bool resume=live?.Status is "Error" or "Paused" or "Skipped";
            var kind=ready?Engine.MediaType(live!):null;
            string progress=e.Broadcast is {} slot?NowLabel(slot):live==null?metadataOnly?"Titelinformationen":remote?I18n.Get("Available as a download", "4a9d9a8930b8"):I18n.Get("Order removed", "b08eb2f28199"):
                $"{live.Status}   ·   {Measure(live.Bytes)}"+(live.Total>0?$" von {Measure(live.Total)}   ·   {live.Bytes/(double)live.Total:P1}":"");
            feedback.Text=issue??(working?I18n.Get("The contract is created …", "2893116f661f"):$"{current.Network}   ·   {current.Source}   ·   {progress}");
            meter.Style=live is {Status:"Downloading"} && !(live.Total>0)?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
            meter.Value=ready?1000:live?.Total>0?(int)Math.Clamp(live.Bytes/(double)live.Total*1000,0,1000):0;
            main.Text=metadataOnly?I18n.Get("Search for download sources", "652db02beb96"):remote?"Download":ready?kind is "movie" or "episode" or "music" or "audiobook" or "podcast"?I18n.Get("Playing", "9551b722d7f8"):
                Artwork.Supports(live!.File) || Readable(e with{Job=live})?I18n.Get("Open", "bc385a30b537"):I18n.Get("Showing in the folder", "eb16be97644c"):
                resume?I18n.Get("Resume", "76f6db6d9811"):live is {Status:"Downloading" or "Waiting"}?I18n.Get("Pause", "75a303be1317"):I18n.Get("Not available", "5db96a2a9332");
            main.Enabled=!working && (remote || ready || resume || live?.Status is "Downloading" or "Waiting");
            main.Visible=e.Broadcast==null;
            remember.Visible=e.Broadcast==null;
            remember.Text=IsBookmarked(e)?I18n.Get("Remember ✓", "263e0205fcf3"):I18n.Get("Bookmark", "160a48abff68");
            modify.Visible=!e.Remote && e.Broadcast==null;open.Visible=ready && !e.Remote && main.Text!="Showing in the folder";
            castLocal.Visible=ready && TheaterMediaFiles.Supported(live!.File);
            properties.Visible=ready;
            transferRoute.Visible=remote && !metadataOnly && e.Hit?.Kind is not ("opennap" or "winmx-wpn");
            transferRoute.Enabled=!working;
        }
        void SetImage(Image? value){var old=image.Image;image.Image=value;old?.Dispose();}
        async Task LoadCover(Entry e,int rev)
        {
            try
            {
                if(shelfData.HidePictures)return;
                Bitmap? bitmap=e.Ready?await Task.Run(()=>Artwork.LocalMediaPicture(e.Job.File,e.Picture(false)??e.Picture(true),440,610,cancel),cancel):null;
                if(bitmap==null)bitmap=await ArchivePicture(e,cancel);
                if(cancel.IsCancellationRequested || rev!=generation || panel.IsDisposed){bitmap?.Dispose();return;}
                SetImage(bitmap);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){}
        }
        async Task LoadDocumentMetadata(Entry e,int rev)
        {
            if(!e.Ready || !LibraryReader.Supports(e.Job.File))return;
            try
            {
                var document=await Task.Run(()=>engine.ReadDocumentInfo(e.Job.Id,cancel),cancel);
                if(cancel.IsCancellationRequested || rev!=generation || panel.IsDisposed)return;
                var metadata=document.Metadata;
                var values=new[]{(Label:I18n.Get("Title", "abcafc82daaf"),Value:metadata.Title),(Label:I18n.Get("Author / Artist", "5bbf69564aaf"),Value:metadata.Creator),
                    (Label:"Language",Value:metadata.Language),(Label:I18n.Get("Published", "15e40adb74a0"),Value:metadata.Publisher),(Label:"Genre",Value:metadata.Subject),
                    (Label:I18n.Get("Date", "9135882d323c"),Value:metadata.Date),(Label:I18n.Get("Series", "f62cb48a030a"),Value:metadata.Series),(Label:I18n.Get("Issued", "2044d31dfac7"),Value:metadata.Issue),
                    (Label:I18n.Get("ID", "f1f479e20fad"),Value:metadata.Identifier)};
                if(!values.Any(field=>field.Value.Length>0) && metadata.Description=="")return;
                about.AppendText(Environment.NewLine+Environment.NewLine+"Book data from "+document.Format+
                    " · "+document.Pages+(" " + I18n.Get("Pages/Chapter", "10b7f6995fb1")));
                foreach(var field in values.Where(field=>field.Value.Length>0))
                    about.AppendText(Environment.NewLine+field.Label+" – "+field.Value);
                if(metadata.Description!="")about.AppendText(Environment.NewLine+Environment.NewLine+metadata.Description);
                about.SelectionStart=0;
            }
            catch(Exception ex)when(ex is not OutOfMemoryException){}
        }
        void ResetCast()
        {
            foreach(Control c in actors.Controls)if(c is PictureBox pic)pic.Image?.Dispose();
            while(actors.Controls.Count>0)actors.Controls[0].Dispose();
            actors.Visible=false;
        }
        void Cast(Entry e)
        {
            ResetCast();
            if(e.Card.Cast.Length==0)return;
            actors.Visible=true;
            var names=e.Card.Cast.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            var credits=(e.Card.People??[]).Concat(names.Where(name=>e.Card.People?.Any(p=>p.Name.Equals(name,StringComparison.OrdinalIgnoreCase))!=true)
                .Select(name=>new FilmCredit(name,""))).DistinctBy(person=>person.Name,StringComparer.OrdinalIgnoreCase).Take(14);
            foreach(var credit in credits)
            {
                string who=credit.Name;
                try
                {
                    string? path=credit.Portrait;
                    if(path==null && who.IndexOfAny(Path.GetInvalidFileNameChars())<0)
                        path=Companion(e,"-actor-"+who,".jpg",".png");
                    if(!shelfData.HidePictures && path!=null)
                        actors.Controls.Add(new PictureBox{Width=49,Height=64,Image=Artwork.Load(path,120,160),
                            AccessibleName=who,SizeMode=PictureBoxSizeMode.Zoom});
                }
                catch(Exception err) when(err is not OutOfMemoryException){}
                actors.Controls.Add(new Label{Text=who+(credit.Role==""?"":"\n"+credit.Role),UseMnemonic=false,
                    MaximumSize=new Size(175,70),AutoSize=true,Padding=new Padding(2,8,4,0)});
            }
        }
        void Pick(Edition choice,bool rebuild)
        {
            if(working || updating)return;
            current=choice;issue=null;
            var item=choice.Item;
            heading.Text=panel.Text=item.Title;
            RefreshMovies(item);
            airings.BeginUpdate();airings.Items.Clear();
            screenings.BeginUpdate();screenings.Items.Clear();
            var broadcasts=Airings(item).Take(500).SelectMany(a=>TvLibrary.Versions(a.Station,a.Show,Measured(a.Station)))
                .OrderBy(v=>v.Show!.Start<DateTimeOffset.Now?DateTimeOffset.MinValue:v.Show.Start)
                .ThenBy(v=>policy.LanguageRank(v.Language)).ThenByDescending(v=>v.Height).ThenByDescending(v=>v.Rate);
            foreach(var v in broadcasts){
                var a=new Airing(v.Station,v.Show!);
                string caption=NowLabel(a)+" · "+a.Station.Name+" · "+v.Info;
                var tx=new Transmission(a,caption);
                airings.Items.Add(tx);
                screenings.Items.Add(new ListViewItem(new[]{NowLabel(a),a.Show.Caption,a.Station.Name,
                    v.Language==""?"–":v.Language.ToUpperInvariant(),v.Country,v.Quality,
                    a.Station.Radio?"Radio":"Live-TV",sourceNames.GetValueOrDefault(a.Station.SourceId)??"–"}){Tag=tx,ToolTipText=a.Show.Description??caption});
            }
            screenings.EndUpdate();
            stationsPage.Text=$"{I18n.Get("TV and recordings (TV)", "12baacebf7c9")}{airings.Items.Count})";
            airings.SelectedIndex=airings.Items.Count==0?-1:0;
            airings.EndUpdate();TimeChoice();
            var text=item.Card;
            string detail=string.Join("   ·   ",new[]{TypeCaption(item),PictureSize(item),item.Sound,choice.Audio,item.Year,
                choice.Version==""?"":"Version "+choice.Version,text.Genre,item.AdditionalLabels,
                Measure(item.Job.Total??item.Hit?.Bytes??item.Job.Bytes)}.Where(x=>x!=""));
            about.Text=detail+Environment.NewLine+Environment.NewLine+(text.Plot.Length==0?
                I18n.Get("There is no description of this release.", "f1a4699f8707"):text.Plot)+Environment.NewLine+Environment.NewLine+choice.Name;
            var metadata=new[]{(Label:I18n.Get("Director", "0bff8f050f2a"),Value:text.Director),(Label:"Studio",Value:text.Studio),
                (Label:I18n.Get("Collection", "d18619c0e1f7"),Value:text.Collection),(Label:I18n.Get("Platform", "cdf648878bc0"),Value:text.Platform),(Label:I18n.Get("Publishers", "279e12715bbe"),Value:text.Publisher),
                (Label:I18n.Get("Version / Edition", "fa5ceb5b4071"),Value:text.ProductVersion),(Label:"ID",Value:text.Identifier)};
            foreach(var field in metadata.Where(x=>x.Value!=""))about.AppendText(Environment.NewLine+field.Label+" – "+field.Value);
            about.SelectionStart=0;
            Cast(item);
            SetImage(null);int coverRevision=++generation;
            _=LoadCover(item,coverRevision);_=LoadDocumentMetadata(item,coverRevision);
            trailerPath=item.Card.Trailer??Companion(item,"-trailer",".mp4",".mkv",".webm",".mov");
            trailer.Visible=trailerPath!=null;
            if(rebuild)
            {
                updating=true;
                versions.BeginUpdate();similar.BeginUpdate();
                try
                {
                    versions.Items.Clear();similar.Items.Clear();
                    var releases=Ranked(all.Where(r=>r.Family==choice.Family || r.Item.Broadcast==null && item.Broadcast!=null &&
                        Canon(BaseTitle(r.Item))==Canon(BaseTitle(item)) && SameEpisode(r.Item,item.Broadcast.Show)),policy);
                    var preferred=releases.FirstOrDefault(r=>r.Item.Broadcast==null)??releases[0];
                    releases=releases.OrderBy(r=>r.Item.Broadcast!=null).ToArray();
                    foreach(var release in releases)
                    {
                        var x=release.Item;
                        var fields=new[]{(release==preferred?"★  ":"")+release.Name,release.Version,PictureSize(x),x.Sound,
                            release.Audio,Measure(x.Job.Total??x.Hit?.Bytes??x.Job.Bytes),release.Source,release.Network,
                            Swarm(release,x.Hit?.Seeders),Swarm(release,x.Hit?.Leechers),x.Job.Status};
                        var row=new ListViewItem(fields){Tag=release,ToolTipText=release.Name};
                        versions.Items.Add(row);
                        if(x.Job.Id==item.Job.Id)row.Selected=true;
                    }
                    
                    var tags=text.Genre.Split([',','/'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
                    var words=Regex.Split(choice.Name.ToLowerInvariant(),@"\W+").Where(s=>s.Length>3 && !Tail.IsMatch(s)).Take(10).ToArray();
                    var related=all.Where(x=>x.Family!=choice.Family && (x.Item.Section==item.Section || x.Item.Kind==item.Kind && item.Kind!="other"))
                        .GroupBy(x=>x.Family).Select(g=>g.First())
                        .Select(r=>(r,score:tags.Count(s=>r.Item.Card.Genre.Contains(s,StringComparison.OrdinalIgnoreCase))*2+
                            words.Count(s=>r.Name.Contains(s,StringComparison.OrdinalIgnoreCase))))
                        .Where(x=>x.score>0).OrderByDescending(x=>x.score).Take(60);
                    foreach(var (r,_) in related)
                    {
                        var x=r.Item;
                        similar.Items.Add(new ListViewItem(new[]{x.Title,TypeCaption(x),Measure(x.Job.Total??x.Hit?.Bytes??x.Job.Bytes),
                            r.Source,r.Network,Swarm(r,x.Hit?.Seeders),Swarm(r,x.Hit?.Leechers),x.Job.Status}){Tag=r});
                    }
                    pages.TabPages[0].Text=$"{I18n.Get("Releases and sources (", "b0561e31c126")}{releases.Length}{I18n.Get(") · ★ Recommendation", "b9c3c138e3fd")}";
                    pages.TabPages[1].Text=$"{I18n.Get("Similar titles (", "4d93c921ef82")}{similar.Items.Count})";
                    pages.SelectedIndex=0;
                }
                finally{versions.EndUpdate();similar.EndUpdate();updating=false;}
            }
            RefreshState();
        }
        versions.SelectedIndexChanged+=(_,_)=>{
            if(!updating && versions.SelectedItems.Count>0 && versions.SelectedItems[0].Tag is Edition edition)
            {
                try{Pick(edition,false);}catch(Exception e) when(e is not OutOfMemoryException){feedback.Text=I18n.Get("Details not available.", "913703a7b725");}
            }
        };
        void Related(){if(similar.SelectedItems.Count>0 && similar.SelectedItems[0].Tag is Edition target)
            {try{Pick(target,true);}catch(Exception ex) when(ex is not OutOfMemoryException){feedback.Text=I18n.Get("Details not available.", "913703a7b725");}}}
        similar.Click+=(_,_)=>Related();
        similar.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Related();}};
        main.Click+=async (_,_)=>{
            if(working)return;
            var entry=current.Item;
            try
            {
                issue=null;
                RefreshState();
                if(cancel.IsCancellationRequested || panel.IsDisposed)return;
                if(live==null && entry.Hit is {} source)
                {
                    if(source.Kind=="metadata"){repeatSearch=true;panel.Close();return;}
                    working=true;pages.Enabled=false;RefreshState();
                    string? id;
                    if(source.Kind is "opennap" or "winmx-wpn")
                        id=await DownloadLegacyCatalog(panel,entry,source,cancel);
                    else
                    {
                        if(transferRoute.SelectedItem is not Choice {Id.Length:>0} chosen)throw new FormatException(I18n.Get("Please select the download tunnel.", "9a4066818dcd"));
                        bool? discovery=null;
                        var selected=source;
                        if(source.Kind=="ares" && !Engine.AresLinkHasTransferSources(source.Link))
                        {
                            using var preview=new AresLinksWindow(source.Sources().Where(s=>s.Kind=="ares").Select(s=>s.Link),engine);
                            if(preview.ShowDialog(panel)!=DialogResult.OK)return;
                            if(preview.SelectedDownloads.Length!=1)throw new FormatException(I18n.Get("Select a Ares file for the detail view.", "a80ddbae5e6f"));
                            var input=preview.SelectedDownloads[0];
                            selected=source with{Link=input.Value,OtherSources=null,OriginalSourceLink=source.Link};
                            discovery=input.AresAllowDiscovery;
                        }
                        id=await engine.QueueCatalogHit(selected,chosen.Id,entry.Card,cancel,discovery);
                    }
                    if(id!=null)linked[TheaterCatalog.HitKey(source)]=id;
                }
                else if(live is {Status:"Finished",File.Length:>0} done)
                {
                    if(!entry.Local)done=engine.Snapshot().Jobs.First(j=>j.Id==done.Id && j.Status=="Finished");
                    var type=Engine.MediaType(done);
                    launch=entry with{Job=done,Kind=type is "episode" or "movie" or "music" or "audiobook" or "podcast"?type:Artwork.Supports(done.File)?"image":"other"};
                    panel.Close();
                }
                else if(live!=null)engine.JobAction(live.Id,live.Status is "Waiting" or "Downloading"?"pause":"resume");
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                issue=ex is FormatException && !ex.Message.Contains("://")?ex.Message:"The order could not be changed. Please check the source and tunnel.";
            }
            finally{working=false;if(!panel.IsDisposed && !cancel.IsCancellationRequested){pages.Enabled=true;RefreshState();}}
        };
        clock.Tick+=(_,_)=>{
            try{RefreshState();}catch(Exception ex) when(ex is not OutOfMemoryException){clock.Stop();feedback.Text=I18n.Get("Status not available.", "2cee92c371d3");}
        };
        panel.Shown+=(_,_)=>{
            try{Pick(current,true);clock.Start();}
            catch(Exception ex) when(ex is not OutOfMemoryException){feedback.Text=I18n.Get("Details not available.", "913703a7b725");main.Enabled=false;}
        };
        panel.FormClosed+=(_,_)=>{clock.Stop();lifetimeView.Cancel();generation++;ResetCast();SetImage(null);};
        panel.ShowDialog(this);
        if(RequestedMovie!=null){Close();return;}
        if(IsDisposed || LocalSessionGuard.Covered)return;
        if(startLive!=null){ShowPage(television);StartVersions(startLive.Station,startLive.Show);return;}
        if(repeatSearch){_=MoreSources(current.Item);return;}
        if(edit){showing=current.Item;EditCard();}
        if(launch!=null)PlaySelection(false,launch);
        LoadShelf();
    }
    private async Task<string?> DownloadLegacyCatalog(Form owner,Entry entry,SearchHit source,CancellationToken token)
    {
        string profile=Storage.Root;
        string? name=source.OpenNapPeer?.File??source.WinMxPeer?.Name;
        if(name==null)throw new FormatException(I18n.Get("The selected counterpart is no longer available.", "7ed43d4bd495"));
        using var output=new SaveFileDialog{FileName=OpenNapWindow.DownloadFileName(name),OverwritePrompt=false};
        if(output.ShowDialog(owner)!=DialogResult.OK)return null;
        if(File.Exists(output.FileName))throw new IOException("The file already exists. Choose a free name.");
        if(source.OpenNapPeer is {} peer)
        {
            var reviewed=OpenNapWindow.ConfirmDownload(owner,engine,new(peer,output.FileName));
            if(reviewed==null)return null;
            var result=await engine.DownloadSelectedOpenNap(reviewed,token);
            return engine.RegisterCatalogLegacy(profile,source,entry.Card,result);
        }
        if(source.WinMxPeer is {} wpn)
        {
            var reviewed=WinMxWpnWindow.ConfirmDownload(owner,engine,new(wpn,output.FileName));
            if(reviewed==null)return null;
            var result=await engine.DownloadWinMxWpn(reviewed,token);
            return engine.RegisterCatalogLegacy(profile,source,entry.Card,result);
        }
        throw new FormatException(I18n.Get("There is no selectable legacy item.", "432d075518f1"));
    }
}
