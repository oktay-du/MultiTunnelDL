using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private sealed record Entry(DownloadItem Job,string Kind,string Title,MediaTrack? Track,FilmCard Card)
    {
        internal Airing? Broadcast{get;init;}
        internal SearchHit? Hit{get;init;}
        internal ReaderProgress? Reading{get;init;}
        internal bool Continue=>!Card.Watched && (Job.MediaPositionMs>0 || Reading?.Viewed!=null);
        internal DateTimeOffset? Viewed=>Reading?.Viewed??Card.Viewed;
        internal bool Watch=>Job.Id.StartsWith("watch-",StringComparison.Ordinal);
        internal bool Remote=>Watch || Job.Id.StartsWith("hit-",StringComparison.Ordinal);
        private string[] Topics {get;}=ContentCategories.Subjects(string.Join(" ",Title,Path.GetFileName(Job.File),
            Card.Genre,string.Join(" ",Job.ContentTags??[])));
        internal string Section=>TheaterCatalog.SectionFor(Job,Card,Topics);
        internal bool Restricted=>ContentCategories.Restricted(Section);
        internal bool InSubject(string value)=>Section==value || !Restricted && !ContentCategories.Restricted(value) &&
            (Topics.Contains(value) || Card.AdditionalSections?.Contains(value)==true || Card.Section==null && Job.ContentCategory==value);
        internal string AdditionalLabels=>Restricted?"":string.Join(", ",(Card.AdditionalSections??[]).Where(x=>
            x!=Section && ContentCategories.Special(x) && !ContentCategories.Restricted(x)));
        internal bool Ready=>Job.Status=="Finished" && Job.File!="";
        internal bool Local=>Job.Kind==TheaterCatalog.LocalKind;
        internal string Year=>Card.Year!=""?Card.Year:Track?.Year?.ToString()??"";
        internal string? Picture(bool wide)=>
            (wide?Card.Backdrop:Card.Poster)??Artwork.Cover(Job.File,wide)??(wide?Card.Poster??Artwork.Cover(Job.File,false):null);
        internal string Key=>Broadcast!=null?Job.Id:Remote?Release(this).Family:Kind is "episode" or "movie" && Track!=null && Job.Recording==null ?
            Section+":"+Kind+":"+Title.Replace('.',' ').Replace('_',' ').Trim()+":"+Year:Job.Id;
        internal SearchMedia Format {get;}=Job.SearchDetails??SearchMedia.FromRelease(Job.Status=="Finished"?
            Path.GetFileName(Job.File):Engine.TaskName(Job));
        internal string Resolution=>Format.Height is int height?$"{height}p":"";
        internal string Sound=>Format.Languages is {Length:>0} codes?string.Join("/",codes.Take(3)):Track?.Language??"";
        internal string Variant=>string.Join(" · ",new[]{Resolution,Sound,Track?.Version,Format.Dubbed?"Synchronous synchronisers":null,
            Format.OriginalAudio?I18n.Get("Original sound", "26f8746b78a4"):null,Format.HasSubtitles?"UT":null}.Where(x=>!string.IsNullOrEmpty(x)));
        internal string Badge=>Broadcast is {} a?NowLabel(a):Watch?"Merkliste":Remote?NetworkName(Job.Kind):!Ready?Job.Status:Card.Watched?(Book(Section)?I18n.Get("Reading ✓", "43fddd060b4e"):PlayableGame(Section)?I18n.Get("Played ✓", "ad260dc4e6a0"):Kind=="other"?I18n.Get("Then it is done ✓", "4c9f0f22071a"):I18n.Get("See also ✓", "251f65090ea4")):Job.Recording!=null?I18n.Get("Recording", "57b7a97b5795"):TypeCaption(this);
        internal string Episode=>(Track?.Season??Format.Season) is int season?$"S{season:00}"+
            string.Join("",(Track?.Episodes??Format.Episodes??[]).Select(x=>x.From==x.To?$"E{x.From:00}":$"E{x.From:00}–{x.To:00}")):"";
        internal string Detail
        {
            get
            {
                if(Broadcast is {} b)return NowLabel(b)+"   ·   "+b.Show.Category+"   ·   "+b.Show.Caption;
                var list=new List<string>();
                if(Episode.Length>0)list.Add(Episode);
                if(Year!="")list.Add(Year);
                if(Kind=="other" && FileType(this).Length>0)list.Add(FileType(this));
                if(Card.Cast!="")list.Add(Card.Cast);
                if(Card.Genre!="")list.Add(Card.Genre);
                if(AdditionalLabels!="")list.Add(AdditionalLabels);
                if(Card.Duration>=60000)list.Add($"{Card.Duration/60000} Min.");
                if(Track?.Artist is {Length:>0} artist)list.Add(artist);
                if(Kind!="other" && Variant.Length>0)list.Add(Variant);
                if(Reading is {PageCount:>0} reading)list.Add($"{I18n.Get("Side", "e45a825b2f9a")} {reading.Position+1} / {reading.PageCount}");
                else if(Job.MediaPositionMs>0)list.Add((I18n.Get("Absence", "025b5573cb68") + " ")+TimeSpan.FromMilliseconds(Job.MediaPositionMs).ToString(@"hh\:mm\:ss"));
                else if(!Ready && Job.Total>0)list.Add($"{Progress:P0} geladen");
                else if(Job.Bytes>0)list.Add(Job.Bytes>1024L*1024*1024?$"{Job.Bytes/1073741824.0:0.0} GB":$"{Job.Bytes/1048576.0:0.0} MB");
                list.Add(Local?I18n.Get("Own file", "5e47640615ea"):Job.Kind.ToUpperInvariant());
                return string.Join("  ·  ",list);
            }
        }
        internal float Progress=>!Ready && Job.Total>0?(float)Job.Bytes/Job.Total.Value:
            Card.Watched?1:Reading is {PageCount:>0} reader?Math.Clamp((reader.Position+1)/(float)reader.PageCount,0,1):
            Card.Duration>0?Job.MediaPositionMs/(float)Card.Duration:
            Track?.Seconds is >0?Job.MediaPositionMs/(1000f*Track.Seconds.Value):0;
    }
    private readonly FlowLayoutPanel posters=new(){Dock=DockStyle.Fill,WrapContents=true,AutoScroll=true,AccessibleName=I18n.Get("Select titles", "585fb16cf446")};
    private readonly TheaterPoster feature=new(){Wide=true,Dock=DockStyle.Top,Height=170};
    private readonly ComboBox shelfFilter=Picker(I18n.Get("Area", "14d5fc54b22c"),175,I18n.Get("All titles", "273ac811d630"),I18n.Get("Continue", "9d53ee60e57f"),I18n.Get("Movies", "59c2d9e82046"),I18n.Get("Series", "ff515b37a67f"),I18n.Get("Music and audiobooks", "79d949b6ebba"),I18n.Get("Images", "214feaf164d4"),I18n.Get("Recordings", "e80dd0e998f2"),"Merkliste","Downloads","Porno · 18+",I18n.Get("Own files", "f45d1bad42e1"),I18n.Get("Seen", "c1b38784739a"),"Anime",I18n.Get("Games", "f164905a5c2e"),I18n.Get("Books", "a74462dfa466"),"Programme",I18n.Get("All files", "7ae5463e7848"),I18n.Get("Documents", "36f250abd259"),I18n.Get("Live now", "9135b2dadd65"),I18n.Get("Coming up", "e7ed6a8c26a0"),"Sport",
        ContentCategories.Manga,"Hentai · 18+",ContentCategories.Manhwa,ContentCategories.Webtoon,ContentCategories.KDrama,ContentCategories.Manhua,ContentCategories.BoysLove,
        ContentCategories.Podcasts,ContentCategories.Audiobooks,ContentCategories.Comics,ContentCategories.SourceCode,ContentCategories.Mods,
        ContentCategories.Data,ContentCategories.Other);
    private readonly ComboBox shelfOrder=Picker(I18n.Get("Sorting", "59ff9eb120be"),140,I18n.Get("Resume", "76f6db6d9811"),I18n.Get("Title A–Z", "c380f6fbc569"),I18n.Get("Year", "ed1ad93b8967"),I18n.Get("File size", "be11b2a97e47"));
    private readonly TextBox titleSearch=SearchBox(I18n.Get("Title, season, language …", "cedc161216de"),236);
    private readonly System.Windows.Forms.Timer titleDelay=new(){Interval=200};
    private readonly ComboBox shelfLayout=Picker(I18n.Get("View of the Mediathek", "5e89c5f436d2"),128,I18n.Get("Starting page", "e04d24c52b3d"),"Poster",I18n.Get("List of lists", "7343841e724e"));
    private TheaterData shelfData=new();
    private readonly ComboBox seasonFilter=Picker(I18n.Get("Stage", "dba54607da58"),134);
    private readonly ComboBox qualityFilter=Picker(I18n.Get("Image quality", "4bea5d5af40e"),134);
    private readonly List<TheaterPoster> tiles=[];
    private Entry[] variants=[];
    private bool changingVariants;
    private bool compact=>shelfLayout.SelectedIndex==2;
    private bool rails=>shelfLayout.SelectedIndex==0;
    private readonly CheckBox boostPosters=new(){Text="Cover 2×",AccessibleName=I18n.Get("Increase posters and backgrounds locally", "0547dcd8848c"),AutoSize=true,Padding=new Padding(4,6,0,0)};
    private readonly CheckBox onlinePosters=new(){Text="Online-Cover",AccessibleName=I18n.Get("Loading the cover of metadata providers via the selected tunnel", "41b93f06b677"),
        AutoSize=true,Padding=new Padding(4,6,0,0)};
    private readonly Label pageTitle=new(){AutoSize=true,Padding=new Padding(7,9,9,0)};
    private readonly Panel detailPanel=new(){Dock=DockStyle.Right,Width=293,Padding=new Padding(8,3,0,0)};
    private ListView episodes=null!;
    private Entry[] collection=[];
    private HashSet<string> saved=[];
    private int page,featureGeneration;
    private Entry? showing;
    private Button playEntry=null!,restart=null!,bookmark=null!,prev=null!,next=null!;
    private CancellationTokenSource? artWork;
    private const int PageLength=24;

    private void BuildShelf()
    {
        var filter=Bar();var footer=Bar(DockStyle.Bottom);
        var discovery=Bar();
        ActionButton(discovery,I18n.Get("Languages …", "74b76ce7b51b"),PreferencesDialog);
        discovery.Controls.Add(inventory);
        catalogSources=ActionButton(discovery,"Suchquellen …",ChooseCatalogSources);
        UpdateCatalogSources();
        AsyncButton(discovery,I18n.Get("Search online", "d58cc142ebae"),DiscoverTitles);
        ActionButton(discovery,I18n.Get("Torrent provider …", "299b5aa10821"),()=>{if(MainWindow.OpenSection(this,I18n.Get("Search providers", "26ac2e8ec10a")))return;using var page=new TorrentSearchProvidersWindow(engine);page.ShowDialog(this);});
        ActionButton(discovery,I18n.Get("Hide hits", "1f56852a99c9"),()=>{searchSeq++;found.Clear();coverCache.Clear();inventory.SelectedIndex=0;LoadShelf();});
        inventory.SelectedIndexChanged+=(_,_)=>{page=0;RenderShelf();};
        shelfData=TheaterCatalog.Snapshot();
        onlinePosters.Checked=shelfData.RemoteArtwork;
        shelfLayout.SelectedIndex=Math.Clamp(shelfData.View,0,2);
        var prefs=AiPreferences.Load();
        boostPosters.Checked=!prefs.LocalDisabled && prefs.EnhancePosters;
        boostPosters.Enabled=!prefs.LocalDisabled;
        filter.Controls.AddRange([shelfFilter,titleSearch,shelfOrder,shelfLayout,boostPosters,onlinePosters]);
        ActionButton(filter,I18n.Get("Refresh", "96bf0098166f"),LoadShelf);
        AsyncButton(filter,I18n.Get("Add …", "cb286ffb32e4"),AddLocalMedia);
        ActionButton(filter,I18n.Get("Playlists …", "062f65801072"),BrowseShelfPlaylists);
        AsyncButton(filter,"Podcasts …",async ()=>{using var window=new PodcastFeedsWindow(engine,lifetime.Token);await SettingsNavigator.Edit(this,window,I18n.Get("Media and indexers", "ab76d89f040d"));LoadShelf();});
        ActionButton(filter,I18n.Get("View …", "0f3693a2f8f3"),EditShelf);
        prev=ActionButton(footer,I18n.Get("‹ Back", "b102e801ca25"),()=>{page--;RenderShelf();});
        footer.Controls.Add(pageTitle);
        next=ActionButton(footer,I18n.Get("Next ›", "1e05b01df4fc"),()=>{page++;RenderShelf();});
        playEntry=ActionButton(footer,"Details",()=>{if(showing is {} e)OpenDetails(e);},true);
        restart=ActionButton(footer,I18n.Get("From the front", "fd38cdf3796a"),()=>PlaySelection(true));restart.Visible=false;
        bookmark=ActionButton(footer,I18n.Get("Bookmark", "160a48abff68"),()=>{
            if(showing==null)return;
            ToggleBookmark(showing);
        });
        
        ActionButton(footer,I18n.Get("Edit …", "92b34c61f484"),()=>{if(showing is {Remote:false,Broadcast:null})EditCard();});
        AsyncButton(footer,"Cover …",async ()=>{
            if(showing==null || !showing.Ready)return;
            var entry=showing;var path=entry.Picture(false)??entry.Picture(true);
            var picture=await Task.Run(()=>Artwork.LocalMediaPicture(entry.Job.File,path,4096,4096,lifetime.Token),lifetime.Token);
            if(picture==null){Tell(I18n.Get("No local or embedded cover found.", "8fa970655f81"));return;}
            if(IsDisposed || LocalSessionGuard.Covered){picture.Dispose();return;}
            using var viewer=new ArtworkViewer(picture,entry.Title,true);viewer.ShowDialog(this);
        });
        episodes=Table(I18n.Get("Seasons, episodes and film versions", "1090f367d58d"),(I18n.Get("Episode", "a742ba3865c8"),91),(I18n.Get("Version", "5bf7362b836d"),134),("Status",122));
        var lookup=Bar();
        lookup.Controls.AddRange([seasonFilter,qualityFilter]);
        seasonFilter.SelectedIndexChanged+=(_,_)=>{if(!changingVariants)ListVersions(showing);};
        qualityFilter.SelectedIndexChanged+=(_,_)=>{if(!changingVariants)ListVersions(showing);};
        episodes.SelectedIndexChanged+=(_,_)=>{
            if(episodes.SelectedItems.Count>0 && episodes.SelectedItems[0].Tag is Entry e)DescribeEntry(e);
        };
        episodes.ItemActivate+=(_,_)=>playEntry.PerformClick();
        detailPanel.Controls.AddRange([episodes,lookup]);
        posters.SizeChanged+=(_,_)=>FitShelves();
        feature.BackColor=card;
        feature.Click+=async (_,_)=>{
            try{if(showing!=null)OpenDetails(showing);else if(shelfFilter.SelectedIndex==2 && inventory.SelectedIndex==0)MovieFinder(this,titleSearch.Text);else await AddLocalMedia();}
            catch(Exception ex) when(ex is not OutOfMemoryException){Problem(ex);}
        };
        var shelf=new Panel{Dock=DockStyle.Top,MinimumSize=new Size(0,LogicalToDeviceUnits(510))};
        library.AutoScroll=true;
        library.Controls.Add(shelf);
        shelf.Controls.AddRange([posters,detailPanel,feature,footer,discovery,filter,BuildSections()]);
        shelf.Height=Math.Max(shelf.MinimumSize.Height,library.ClientSize.Height);
        library.SizeChanged+=(_,_)=>{
            shelf.Height=Math.Max(shelf.MinimumSize.Height,library.ClientSize.Height);
            feature.Height=Math.Clamp(shelf.Height/4,125,235);
            detailPanel.Width=Math.Clamp(library.Width/3,230,420);
            FitShelves();
        };
        titleDelay.Tick+=(_,_)=>{titleDelay.Stop();page=0;RenderShelf();};
        titleSearch.TextChanged+=(_,_)=>{titleDelay.Stop();titleDelay.Start();};
        shelfOrder.SelectedIndexChanged+=(_,_)=>{page=0;RenderShelf();};
        shelfFilter.SelectedIndexChanged+=(_,_)=>{page=0;RenderShelf();};
        shelfLayout.SelectedIndexChanged+=(_,_)=>{
            try{TheaterCatalog.Preferences(shelfLayout.SelectedIndex,shelfData.Size,shelfData.HidePictures,shelfData.Order);}
            catch(Exception ex){Problem(ex);}
            RenderShelf();
        };
        boostPosters.CheckedChanged+=(_,_)=>{
            try{(AiPreferences.Load() with{EnhancePosters=boostPosters.Checked}).Save();}
            catch(Exception e){Problem(e);}
            RenderShelf();
        };
        onlinePosters.CheckedChanged+=(_,_)=>{
            try
            {
                TheaterCatalog.SetRemoteArtwork(onlinePosters.Checked);
                shelfData=shelfData with{RemoteArtwork=onlinePosters.Checked};coverCache.Clear();
            }
            catch(Exception e){Problem(e);}
            RenderShelf();
        };
    }

    private void LoadShelf()
    {
        saved=TvLibrary.SavedMovies().ToHashSet();
        var items=new List<Entry>();
        shelfData=TheaterCatalog.Snapshot();
        saved.UnionWith(shelfData.WatchTitles.Keys);
        var jobs=engine.Snapshot().Jobs;
        var restricted=shelfData.Files.Values.Select(x=>(x.File,Section:ContentCategories.Restriction(
            x.Section,shelfData.Cards.GetValueOrDefault(x.Id)?.Section,[])??(x.Adult?ContentCategories.Adult:null)))
            .Where(x=>x.Section!=null).ToLookup(x=>x.File,x=>x.Section,StringComparer.OrdinalIgnoreCase);
        var known=jobs.Where(x=>x.Status=="Finished").Select(x=>x.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var job in jobs.Concat(shelfData.Files.Values.Where(x=>!known.Contains(x.File)).Select(TheaterCatalog.Link)))
        {
            try
            {
                var kind=Engine.MediaType(job);
                if(kind is not ("movie" or "episode" or "music" or "audiobook" or "podcast"))
                    kind=Artwork.Supports(job.File)?"image":"other";
                MediaTrack? track=job.Status=="Finished" && kind is not ("image" or "other")?Engine.DescribeMedia(job):null;
                var title=track?.Title;
                if(string.IsNullOrWhiteSpace(title))title=Engine.TaskName(job);
                var info=shelfData.Cards.GetValueOrDefault(job.Id)??new();
                if(restricted.Contains(job.File) && !ContentCategories.Restricted(info.Section))
                    info=info with{Section=restricted[job.File].First()};
                if(info.Title!="")title=info.Title;
                var reading=shelfData.ReaderPositions.GetValueOrDefault(job.Id);
                if(!string.IsNullOrWhiteSpace(title))items.Add(new Entry(job,kind,title,track,info)
                    {Reading=job.Status=="Finished" && reading?.Bytes==job.Bytes?reading:null});
            }
            catch(Exception e) when(e is FormatException or ArgumentException or IOException){}
        }
        IncludeHits(items);IncludeWatchTitles(items);AddProgrammes(items);
        collection=items.ToArray();
        RenderShelf();
    }

    private void ClearPosters()
    {
        featureGeneration++;
        if(artWork!=null){artWork.Cancel();artWork.Dispose();artWork=null;}
        feature.Cover(null);
        tiles.Clear();variants=[];episodes.Items.Clear();
        while(posters.Controls.Count!=0)posters.Controls[0].Dispose();
    }
    private void RenderShelf()
    {
        if(IsDisposed)return;
        boostPosters.Enabled=!shelfData.HidePictures && !AiPreferences.Load().LocalDisabled;
        onlinePosters.Enabled=!shelfData.HidePictures;
        HighlightSection();
        string? previous=showing?.Job.Id;showing=null;
        string needle=titleSearch.Text.Trim();
        bool Matches(Entry e)
        {
            if(shelfFilter.SelectedIndex is 18 or 19 or 20 && e.Broadcast==null)return false;
            if(e.Broadcast is {} air)
            {
                if(air.Show.End<=DateTimeOffset.Now || shelfFilter.SelectedIndex is not (0 or 2 or 3 or 4 or 9 or 12 or 18 or 19 or 20 or 22 or 25 or 27))return false;
                if(shelfFilter.SelectedIndex==2 && (!TvLibrary.Fiction(air.Show) || air.Show.Episode!=null))return false;
            }
            if(inventory.SelectedIndex==1 && (e.Remote || e.Broadcast!=null) || inventory.SelectedIndex==2 && e.Hit==null)return false;
            if((shelfFilter.SelectedIndex is 9 or 22)!=e.Restricted)return false;
            if(shelfFilter.SelectedIndex==9 && e.Section!=ContentCategories.Adult)return false;
            if(needle.Length!=0 && !(e.Title+" "+e.Episode+" "+e.Detail+" "+e.Job.Package+" "+e.Section+" "+e.Card.Genre+" "+e.Card.Cast+" "+e.Card.Plot).Contains(needle,StringComparison.CurrentCultureIgnoreCase))
                return false;
            return shelfFilter.SelectedIndex switch
            {
                1=>e.Continue,2=>e.Kind=="movie" || e.Section==ContentCategories.Movies,3=>e.Kind=="episode" || e.Section==ContentCategories.Television,4=>e.Kind is "music" or "audiobook" or "podcast",
                5=>e.Kind=="image",6=>e.Job.Recording!=null,7=>saved.Contains(e.Job.Id),8=>!e.Local,
                9=>true,10=>e.Local,11=>e.Card.Watched,
                34=>e.Section is ContentCategories.Other or ContentCategories.Unknown,
                _ when SubjectFor(shelfFilter.SelectedIndex) is {} subject=>e.InSubject(subject),
                13=>PlayableGame(e.Section),14=>Book(e.Section),15=>e.Section==ContentCategories.Software,
                16=>true,17=>e.Section==ContentCategories.Documents,
                18=>e.Broadcast?.Show.Start<=DateTimeOffset.Now,19=>e.Broadcast?.Show.Start>DateTimeOffset.Now,20=>TvLibrary.Sport(e.Broadcast?.Show),
                _=>e.Remote || e.Kind!="other" || e.Job.Recording!=null || e.AdditionalLabels!="" || e.Section!=ContentCategories.Unknown
            };
        }
        var matches=collection.Where(Matches);
        matches=shelfOrder.SelectedIndex switch{
            1=>matches.OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase),
            2=>matches.OrderByDescending(x=>x.Year),
            3=>matches.OrderByDescending(x=>x.Job.Bytes),
            _=>matches.OrderByDescending(x=>x.Continue).ThenByDescending(x=>x.Viewed).ThenByDescending(x=>x.Ready)};
        var groups=matches.GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).ToArray();
        string Slot(IGrouping<string,Entry> group)=>group.Any(x=>x.Continue)?I18n.Get("Continue to look", "5c5ec2b01f28"):
            group.Any(x=>saved.Contains(x.Job.Id))?"Merkliste":group.First().Broadcast!=null?RowOf(group.First()):group.First().Remote?RowOf(group.First()):!group.First().Ready?"Downloads":
            group.First().Job.Recording!=null?I18n.Get("Recordings", "e80dd0e998f2"):RowOf(group.First());
        // Divide the first page between sections even when the first series has many titles.
        if(rails)groups=groups.GroupBy(Slot).SelectMany(row=>row.Select((entry,index)=>(entry,index)))
            .OrderBy(x=>x.index).Select(x=>x.entry).ToArray();
        int pages=Math.Max(1,(groups.Length+PageLength-1)/PageLength);
        page=Math.Clamp(page,0,pages-1);
        prev.Enabled=page>0;next.Enabled=page+1<pages;
        pageTitle.Text=$"{page+1} / {pages}";
        posters.SuspendLayout();
        ClearPosters();
        artWork=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token=artWork.Token;
        List<(TheaterPoster Button,Entry Entry)> queue=[];
        TheaterPoster? first=null;
        try
        {
            posters.AutoScrollPosition=Point.Empty;
            detailPanel.Visible=false;
            var visible=groups.Skip(PageLength*page).Take(PageLength).ToArray();
            var hosts=new Dictionary<string,Control>();
            foreach(var group in visible)
            {
                var item=group.FirstOrDefault(x=>x.Job.Id==previous)??
                    (group.First().Remote?Ranked(group.Select(Release),policy)[0].Item:group.First());
                int size=Math.Clamp(shelfData.Size,0,2);
                var button=new TheaterPoster{Compact=compact,BackColor=card,Tag=group.ToArray(),
                    Width=compact?Math.Max(180,posters.ClientSize.Width-34):Math.Max(115+35*size,Font.Height*(6+2*size)),
                    Height=compact?Font.Height*2+19:Math.Max(170+45*size,Font.Height*(9+3*size))};
                var summary=group.Count()>1?(item.Kind=="episode"?$"{group.Count()} Entries · {item.Episode}":$"{group.Count()} Versions"):item.Detail;
                button.SetCaption(item.Title,summary,item.Continue?(item.Reading!=null?I18n.Get("Read more", "39cd3d32608e"):I18n.Get("Continue", "9d53ee60e57f")):item.Badge,item.Progress);
                button.Click+=(_,_)=>{try{ChooseEntry(button,item);OpenDetails(item);}catch(Exception e){Problem(e);}};
                button.KeyDown+=(_,e)=>{
                    if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;button.PerformClick();}
                };
                tiles.Add(button);
                Control host=posters;
                if(rails)
                {
                    string key=Slot(group);
                    if(!hosts.TryGetValue(key,out var line))hosts[key]=line=AddShelfLine(key,button.Height);
                    host=line;
                }
                host.Controls.Add(button);
                if(first==null || item.Job.Id==previous)first=button;
                if((item.Ready || item.Card.Thumbnail!=null) && !shelfData.HidePictures)queue.Add((button,item));
            }
            if(rails)
            {
                int i=0;
                foreach(var key in shelfData.Order)
                    if(hosts.TryGetValue(key,out var line) && line.Parent!=null)
                        posters.Controls.SetChildIndex(line.Parent,i++);
            }
            if(shelfFilter.SelectedIndex==2 && page==0 && inventory.SelectedIndex==0)
                FreeMovieRow(needle);
            if(first!=null)
            {
                var entries=(Entry[])first.Tag!;
                ChooseEntry(first,entries.FirstOrDefault(x=>x.Job.Id==previous)??entries.First());
            }
            else
            {
                playEntry.Enabled=bookmark.Enabled=restart.Visible=false;
                if(shelfFilter.SelectedIndex==2 && inventory.SelectedIndex==0)
                    feature.SetCaption("Free Movies",I18n.Get("Search media libraries and international film channels", "1a70fecdcf8c"),I18n.Get("SEE ALSO PROVIDERS", "ee5aecad4862"),0);
                else feature.SetCaption(shelfFilter.Text,needle!=""?I18n.Get("No matching title. Change search or add files.", "58af26030f4c"):
                    I18n.Get("Select files or add a local folder.", "3646f3de09aa"),I18n.Get("+ ADDITIONS", "7025f888b82d"),0);
            }
            Tell($"{groups.Length} {I18n.Get("Title · Own downloads and recordings · Ctrl+F for search", "2e06227413a4")}");
        }
        finally{posters.ResumeLayout(true);}
        _=FillPosters(queue,token);
    }

    private async Task FillPosters(List<(TheaterPoster Button,Entry Entry)> queue,CancellationToken token)
    {
        foreach(var (button,item) in queue)
        {
            if(token.IsCancellationRequested)return;
            await FillPoster(button,item,false,0,token);
        }
    }
    private async Task FillPoster(TheaterPoster button,Entry item,bool background,int generation,CancellationToken token)
    {
        Bitmap? source=null;
        try
        {
            if(item.Ready)
                source=await Task.Run(()=>Artwork.LocalMediaPicture(item.Job.File,item.Picture(background),background?1600:360,
                    background?720:500,token),token);
            if(source==null && (item.Card.Thumbnail!=null || shelfData.RemoteArtwork &&
                (item.Card.RemotePoster!=null || item.Card.RemoteBackdrop!=null)))
                source=await ArchivePicture(item,token,background);
            if(source==null || token.IsCancellationRequested || button.IsDisposed || (background && generation!=featureGeneration))return;
            if(boostPosters.Checked && source.Width<(background?1300:350) && !AiPreferences.Load().LocalDisabled)
            {
                try
                {
                    var improved=await Artwork.Enlarge(source,"auto",token);
                    source.Dispose();source=improved.Image;
                }
                catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException)
                {if(!token.IsCancellationRequested)Tell(I18n.Get("Original cover is used. Local expansion not available.", "b5d8b10df9a8"));}
            }
            if(token.IsCancellationRequested || button.IsDisposed || (background && generation!=featureGeneration))return;
            button.Cover(source);source=null;
        }
        catch(Exception ex) when(ex is IOException or OperationCanceledException or UnauthorizedAccessException or
            ArgumentException or FormatException or HttpRequestException or InvalidDataException or System.Runtime.InteropServices.ExternalException or OutOfMemoryException){}
        finally{source?.Dispose();}
    }

    private void ChooseEntry(TheaterPoster tile,Entry selection)
    {
        foreach(var item in tiles)
        {
            item.Selected=item==tile;item.Invalidate();
        }
        variants=(Entry[])tile.Tag!;
        detailPanel.Visible=variants.Length>1;
        changingVariants=true;
        try
        {
            seasonFilter.Items.Clear();
            seasonFilter.Items.Add(I18n.Get("All squadrons", "a0a1619785ad"));
            foreach(int season in variants.Select(x=>x.Track?.Season).OfType<int>().Distinct().Order())
                seasonFilter.Items.Add(new Choice(season.ToString(),$"{I18n.Get("Stage", "dba54607da58")} {season}"));
            seasonFilter.SelectedIndex=0;
            seasonFilter.Visible=seasonFilter.Items.Count>1;
            qualityFilter.Items.Clear();
            qualityFilter.Items.Add(I18n.Get("All resolutions", "4cd37fab5698"));
            foreach(var label in variants.OrderByDescending(x=>x.Format.Height).Select(x=>x.Resolution).Where(x=>x!="").Distinct())
                qualityFilter.Items.Add(label);
            qualityFilter.SelectedIndex=0;
            qualityFilter.Visible=qualityFilter.Items.Count>1;
        }
        finally{changingVariants=false;}
        ListVersions(selection);
    }
    private void DescribeEntry(Entry entry)
    {
        showing=entry;
        playEntry.Enabled=true;
        playEntry.Text=I18n.Get("Opening of details", "3f7dcd098e7d");
        restart.Visible=false;
        bookmark.Enabled=entry.Broadcast==null;bookmark.Text=IsBookmarked(entry)?I18n.Get("Remember ✓", "263e0205fcf3"):I18n.Get("Bookmark", "160a48abff68");
        feature.SetCaption(entry.Title,entry.Detail,(playEntry.Enabled?"▶   "+playEntry.Text.ToUpperInvariant()+"      ":"")+entry.Badge,entry.Progress);
        feature.Cover(null);
        if(artWork!=null && !shelfData.HidePictures)_=FillPoster(feature,entry,true,++featureGeneration,artWork.Token);
    }
    private void PlaySelection(bool fromStart=false,Entry? selectedEntry=null)
    {
        var selected=selectedEntry??showing;
        if(selected==null || !selected.Ready)return;
        if(selected.Kind=="other"){OpenEntryFile(selected);return;}
        if(selected.Kind=="image")
        {
            using var picture=new ArtworkViewer(selected.Job.File);
            picture.ShowDialog(this);
            return;
        }
        // Play only this edition or subsequent episodes of the same series.
        var order=new List<DownloadItem>{selected.Job};
        if(selectedEntry==null && selected.Kind=="episode" && selected.Track?.Season is int season && selected.Track.Episodes.Length>0)
        {
            int last=selected.Track.Episodes.Max(x=>x.To);
            foreach(var e in variants.Where(x=>x.Ready && x.Track?.Season==season &&
                x.Track.Episodes.Length!=0).OrderBy(x=>x.Track!.Episodes[0].From).ThenByDescending(x=>x.Resolution==selected.Resolution))
            {
                if(e.Track!.Episodes[0].From!=last+1)continue;
                order.Add(e.Job);last=e.Track.Episodes.Max(x=>x.To);
            }
        }
        using(var player=new MediaPlayerWindow(engine,selected.Job,order))
        {
            player.StartSelected(fromStart);
            player.ShowDialog(this);
        }
        LoadShelf();
    }

    private void BrowseShelfPlaylists()
    {
        LoadShelf();
        string? restrictedSection=shelfFilter.SelectedIndex switch
        {
            9=>ContentCategories.Adult,
            22=>ContentCategories.Hentai,
            _=>null
        };
        var entries=collection.Where(e=>e.Ready && e.Kind is ("movie" or "episode" or "music" or "audiobook" or "podcast") &&
            (restrictedSection==null?!e.Restricted:e.Section==restrictedSection))
            .DistinctBy(e=>e.Job.Id).ToDictionary(e=>e.Job.Id,StringComparer.Ordinal);
        var excluded=collection.Where(e=>e.Restricted && e.Section!=restrictedSection).Select(e=>e.Job.Id).ToHashSet(StringComparer.Ordinal);
        using var form=new Form();
        ServicesWindow.Style(form,I18n.Get("Playback lists", "ef960e5ffcef"),new Size(920,570));
        form.FormBorderStyle=FormBorderStyle.Sizable;
        var lists=Table(I18n.Get("Stored playlists", "792ad5d04495"),("Name",310),(I18n.Get("Title", "abcafc82daaf"),95));
        var media=Table(I18n.Get("Title of the reproduction list", "b5ab09032753"),(I18n.Get("Title", "abcafc82daaf"),350),("Status",120));
        var split=new SplitContainer{Dock=DockStyle.Fill,Size=new Size(860,440),SplitterDistance=310};
        split.Panel1.Controls.Add(lists);split.Panel2.Controls.Add(media);
        var top=Bar();
        var bottom=Bar(DockStyle.Bottom);
        var name=SearchBox(I18n.Get("Name of the reproduction list", "1701fed454ce"),220);
        top.Controls.Add(name);
        MediaPlaylist? Selected()=>lists.SelectedItems.Count==1?lists.SelectedItems[0].Tag as MediaPlaylist:null;
        void ShowSelection()
        {
            media.Items.Clear();
            if(Selected() is not {} selected)return;
            name.Text=selected.Name;
            foreach(string id in selected.Items)
            {
                var entry=entries.GetValueOrDefault(id);
                media.Items.Add(new ListViewItem(new[]{entry?.Title??I18n.Get("Title not available", "90e56db461ee"),entry==null?I18n.Get("Missing", "380f98c64bde"):"Ready"}){Tag=entry});
            }
        }
        void Reload(string? select=null)
        {
            lists.Items.Clear();media.Items.Clear();
            foreach(var playlist in Engine.SavedMediaPlaylists().Where(p=>!p.Items.Any(excluded.Contains) &&
                (restrictedSection==null || p.Items.Any(entries.ContainsKey))))
            {
                var row=new ListViewItem(new[]{playlist.Name,playlist.Items.Length.ToString()}){Tag=playlist};
                lists.Items.Add(row);row.Selected=playlist.Id==select;
            }
            ShowSelection();
        }
        bool Confirm(string message)=>MessageBox.Show(form,message,"Wiedergabeliste",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        ActionButton(top,I18n.Get("New list …", "5e6aebeab0a0"),()=>
        {
            using var picker=new Form();
            ServicesWindow.Style(picker,I18n.Get("Select titles", "585fb16cf446"),new Size(650,550));
            var choices=Table(I18n.Get("Title for the new playlist", "0496426e6698"),(I18n.Get("Title", "abcafc82daaf"),390),(I18n.Get("Category", "52f2a87a419c"),150));
            choices.CheckBoxes=true;
            foreach(var e in entries.Values.OrderBy(e=>e.Title,StringComparer.CurrentCultureIgnoreCase))
                choices.Items.Add(new ListViewItem(new[]{e.Title,e.Section}){Tag=e.Job.Id});
            var actions=Bar(DockStyle.Bottom);
            var ok=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);ok.DialogResult=DialogResult.OK;actions.Controls.Add(ok);
            picker.AcceptButton=ok;picker.Controls.AddRange([choices,actions]);
            if(picker.ShowDialog(form)!=DialogResult.OK)return;
            string[] ids=choices.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!).ToArray();
            if(ids.Length==0)throw new FormatException(I18n.Get("Select at least one title.", "47843d9842c5"));
            var created=engine.SaveMediaPlaylist(new(name.Text,ids,Confirm:true));
            Reload(created.Id);
        });
        ActionButton(bottom,I18n.Get("Reproduction", "fe71cf7b64a0"),()=>
        {
            if(Selected() is not {} selected)return;
            var jobs=selected.Items.Where(entries.ContainsKey).Select(id=>entries[id].Job).ToArray();
            if(jobs.Length==0)throw new FormatException(I18n.Get("No usable file in this playlist.", "0de8f7a90455"));
            using var player=new MediaPlayerWindow(engine,jobs[0],jobs);
            player.StartSelected(false);player.ShowDialog(form);
            Reload(selected.Id);
        },true);
        ActionButton(bottom,I18n.Get("Rename", "83e07ed1f359"),()=>
        {
            if(Selected() is not {} selected)return;
            var updated=engine.SaveMediaPlaylist(new(name.Text,null,selected.Id,selected.Revision,true));
            Reload(updated.Id);
        });
        ActionButton(bottom,I18n.Get("Remove list", "dd5a0937229f"),()=>
        {
            if(Selected() is not {} selected || !Confirm("Wiedergabeliste „"+selected.Name+I18n.Get("‘Remove?’", "33d13a5c66d8")))return;
            engine.RemoveMediaPlaylist(new(selected.Id,selected.Revision,true));
            name.Clear();Reload();
        });
        ActionButton(bottom,I18n.Get("Close", "b808f6e97075"),()=>form.Close());
        lists.SelectedIndexChanged+=(_,_)=>ShowSelection();
        form.Controls.AddRange([split,bottom,top]);Reload();form.ShowDialog(this);
        LoadShelf();
    }
}
