using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    internal (MovieRoute Route,string Url)? RequestedMovie {get;private set;}

    private static bool CanBrowseFilms(Entry item)=>!item.Restricted &&
        !Book(item.Section) && !PlayableGame(item.Section) &&
        item.Section is not (ContentCategories.Software or ContentCategories.Documents or ContentCategories.Images) &&
        (item.Kind is "movie" or "episode" || item.Section is ContentCategories.Anime or ContentCategories.KDrama or
            ContentCategories.Movies or ContentCategories.Television ||
            item.Remote && item.Section==ContentCategories.Unknown && item.Format.Height!=null);

    private static IEnumerable<FreeMovieLink> OptionsFor(string title,string? category)
    {
        string key=Canon(title);
        var picks=FreeMovieCatalog.Picks.Where(x=>key=="" || Canon(x.Title).Contains(key,StringComparison.Ordinal));
        var providers=FreeMovieCatalog.Providers.Where(p=>p.InCatalog)
            .OrderByDescending(p=>category==ContentCategories.Anime && p.Name.Contains("Anime") ||
                category==ContentCategories.KDrama && p.Language=="Korean")
            .ThenByDescending(p=>key!="" && p.Search!="")
            .ThenBy(p=>p.Access);
        return picks.OrderByDescending(x=>Canon(x.Title)==key).Concat(providers);
    }

    private void FreeMovieRow(string needle)
    {
        var picks=FreeMovieCatalog.Picks.Where(p=>needle.Length==0 ||
            (p.Title+" "+p.Name+" "+p.Language).Contains(needle,StringComparison.CurrentCultureIgnoreCase)).ToArray();
        int height=Math.Max(148,Font.Height*8);
        var line=AddShelfLine(I18n.Get("Free Movies · Free Movies and Media libraries", "b98f2d139485"),height);
        foreach(var film in picks)
        {
            var tile=new TheaterPoster{BackColor=card,Height=height,Width=Math.Max(182,Font.Height*11)};
            tile.SetCaption(film.Title,film.Name,film.Language,0);
            tile.Click+=(_,_)=>{try{MovieFinder(this,film.Title,film);}catch(Exception e){Problem(e);}};
            line.Controls.Add(tile);
        }
        var browse=ActionButton(line,needle==""?I18n.Get("All providers …", "af91fb756861"):I18n.Get("Looking for other providers …", "3708610dca7f"),()=>MovieFinder(this,needle));
        browse.Margin=new Padding(10,Math.Max(5,(height-browse.PreferredSize.Height)/2),14,5);
    }

    // Both the film row and the detail view open the same inspector. No background queries.
    private void MovieFinder(Form parent,string title,FreeMovieLink? selected=null,string? category=null)
    {
        using var box=new Form();
        ServicesWindow.Style(box,I18n.Get("Free Movies · Films and providers", "699bbd4cbd69"),new Size(1060,705));
        box.FormBorderStyle=FormBorderStyle.Sizable;box.MinimumSize=new Size(720,570);box.MaximizeBox=true;
        box.Padding=new Padding(14);box.BackColor=canvas;box.ForeColor=ink;
        using var closing=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var cancel=closing.Token;
        var header=Bar();
        var query=SearchBox(I18n.Get("Film titles for the search", "f8f930768178"),310);
        query.MaxLength=180;query.Text=title[..Math.Min(180,title.Length)];
        var byName=SearchBox(I18n.Get("Filtering providers", "328ffc1468b0"),180);
        var providerLanguage=Picker("Katalogsprache",167,[I18n.Get("All languages", "fd4f0b09277f"),
            ..FreeMovieCatalog.Providers.Select(x=>x.Language).Distinct().Order()]);
        var codes=FreeMovieCatalog.Providers.Where(x=>x.InCatalog).SelectMany(x=>x.Markets).Distinct().Order().ToArray();
        static string MarketLabel(string code)
        {
            if(code=="EH")return I18n.Get("EH · Western Sahara", "90f0c216380b");
            try{return code+" · "+new System.Globalization.RegionInfo(code).DisplayName;}
            catch(ArgumentException){return code;}
        }
        var market=Picker(I18n.Get("Country of origin and region of supply", "fed5b3041ad2"),196,[I18n.Get("All regions", "a4f0255479be"),..codes.Select(MarketLabel)]);
        market.DropDownWidth=360;
        string Country()=>market.SelectedIndex>0?codes[market.SelectedIndex-1]:"";
        var access=Picker(I18n.Get("Type of tender", "b3e13e27b9d2"),201,I18n.Get("All active offers", "0d7cc1cc072c"),I18n.Get("Film site only", "4d73b5fe1592"),I18n.Get("Free choice", "fad7b0dd8d14"),I18n.Get("Mixed offer", "293b9b08fde8"),I18n.Get("TV programme", "25d8c37b0a5b"),I18n.Get("Inactive providers", "c4b9e3bbc913"));
        header.Controls.AddRange([query,byName,providerLanguage,market,access]);
        var list=Table(I18n.Get("Film sites and providers", "b4511a331cd2"),(I18n.Get("Film or supplier", "2a97af00620b"),270),(I18n.Get("Offer", "ca46dae1a47a"),144),("Language",128),("Region",121),(I18n.Get("Note:", "2e2011d96a41"),391));
        list.HideSelection=false;
        var details=new TextBox{Dock=DockStyle.Bottom,Height=Font.Height*6,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
            AccessibleName=I18n.Get("Film description and availability", "98ff979627fd"),BackColor=card,ForeColor=ink,BorderStyle=BorderStyle.None};
        var message=new Label{Dock=DockStyle.Bottom,Height=Font.Height*2+10,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,ForeColor=muted};
        DesktopAccess.Status(message,"movieNotice",I18n.Get("Status of the film search", "a01f0395a61a"));
        var actions=Bar(DockStyle.Bottom);
        var tunnel=Picker(I18n.Get("Tunnel for media library and proxy browser", "cdd0c71ae523"),284);
        tunnel.DropDownWidth=510;
        var profiles=engine.MovieRoutes().OrderBy(x=>x.Country).ThenBy(x=>x.Name).ToArray();
        tunnel.Items.Add(new Choice("",I18n.Get("Automatically · Appropriate VPN", "e5758e1400b7")));
        foreach(var profile in profiles)
            tunnel.Items.Add(new Choice(profile.Id,profile.Display));
        tunnel.SelectedIndex=0;
        MovieRoute? Pick(FreeMovieLink entry,bool fresh=false)
        {
            if(!entry.InCatalog || tunnel.SelectedItem is not Choice choice)return null;
            return MovieRoute.Select(fresh?engine.MovieRoutes():profiles,entry.Markets,choice.Id,Country());
        }
        string Missing()=>tunnel.SelectedIndex>0?I18n.Get("The chosen tunnel does not fit the country or is not available.", "56c709083b28"):
            I18n.Get("No suitable VPN available. Activate a profile with the desired country under Tunnel.", "d1cf5db74d07");
        var lookup=MainWindow.Button(I18n.Get("Search media libraries", "f2ffe3631b31"));
        lookup.AccessibleDescription=I18n.Get("Send the registered title to MediathekViewWeb via the selected tunnel.", "4502425dea0f");
        var open=MainWindow.Button(I18n.Get("Opening up the provider", "cfa9821269d0"),true);
        var media=Picker(I18n.Get("Available film version", "679943f3654f"),220);
        var watch=MainWindow.Button(I18n.Get("In the Player", "27c7686335cf"));
        var download=MainWindow.Button("Download");
        actions.Controls.AddRange([tunnel,lookup,open,media,watch,download]);
        box.CancelButton=ActionButton(actions,I18n.Get("Close", "b808f6e97075"),()=>box.Close());
        box.Controls.AddRange([list,details,message,actions,header]);
        FreeMovieLink[] online=[];
        FreeMovieLink? variantOwner=null;
        bool waiting=false;
        FreeMovieLink? Current()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as FreeMovieLink:null;
        string Term()=>query.Text.Trim();
        void Describe()
        {
            var item=Current();
            bool search=item?.Search.Length>0 && Term()!="";
            open.Text=item?.IsTitle==true?I18n.Get("Opening the film page", "3a4f36bb8a10"):search?I18n.Get("Opening the title search", "b87ad15fd3d8"):I18n.Get("Opening up the provider", "cfa9821269d0");
            var chosen=item==null?null:Pick(item);
            var portal=Pick(FreeMovieCatalog.SearchPortal);
            open.Enabled=!waiting && chosen!=null;
            lookup.Enabled=!waiting && portal!=null && Term().Length>=2;
            if(!ReferenceEquals(variantOwner,item))
            {
                variantOwner=item;media.Items.Clear();
                if(item?.Media is {Length:>0} variants){media.Items.AddRange(variants.Cast<object>().ToArray());media.SelectedIndex=0;}
            }
            media.Visible=watch.Visible=download.Visible=item?.Media is {Length:>0};
            media.Enabled=!waiting;
            watch.Enabled=!waiting && chosen!=null && media.SelectedItem is FreeMovieMedia {Kind:not "dash"};
            download.Enabled=!waiting && chosen!=null && media.SelectedItem is FreeMovieMedia;
            lookup.AccessibleDescription=(I18n.Get("Search at MediathekViewWeb ·", "6f213b3677e7") + " ")+(portal?.Detail??Missing());
            if(!waiting)message.Text=lookup.AccessibleDescription+("\n" + I18n.Get("The suppliers' side uses their own country of origin.", "8e69f48e4243"));
            if(item==null){details.Text=I18n.Get("No matching entries. Change filters or enter a different title.", "5f04833e43b6");return;}
            string link=!item.InCatalog?"":Environment.NewLine+"Proxy-Browser · "+new Uri(search?item.Search.Replace("{q}","film"):item.Address).Host+
                (search?(" " + I18n.Get("· Search for \"", "55874fb4b1d4"))+Term()+"“":item.IsTitle?(" " + I18n.Get("· Check availability with the provider.", "78a667a6261d")):(" " + I18n.Get("· Open catalogue, no title confirmation.", "6c729864e120")));
            details.Text=(item.Title==""?"":item.Title+"   ·   ")+item.Name+"   ·   "+item.Language+"   ·   "+item.RegionLabel+
                (item.InCatalog?Environment.NewLine+"Provider · "+(chosen?.Detail??Missing()):"")+
                Environment.NewLine+item.Note+link+
                (item.Markets.Length>4?Environment.NewLine+"Markets · "+string.Join(", ",item.Markets):"");
        }
        void RefreshList(FreeMovieLink? focus=null)
        {
            var keep=focus??Current();
            ListViewItem? requested=null;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                var rows=access.SelectedIndex==5?FreeMovieCatalog.Providers.Where(p=>!p.InCatalog):
                    online.Concat(OptionsFor(Term(),category));
                foreach(var p in rows)
                {
                    if(!p.Name.Contains(byName.Text.Trim(),StringComparison.CurrentCultureIgnoreCase) ||
                        providerLanguage.SelectedIndex>0 && p.Language!=providerLanguage.Text ||
                        market.SelectedIndex>0 && p.Markets.Length!=0 && !p.Markets.Contains(Country()) ||
                        access.SelectedIndex==1 && !p.IsTitle ||
                        access.SelectedIndex is 2 or 3 or 4 && p.AccessText!=access.Text)continue;
                    var row=new ListViewItem(new[]{p.IsTitle?p.Title:p.Name,p.AccessText,p.Language,p.RegionLabel,
                        (p.IsTitle?p.Name+" · ":"")+p.Note}){Tag=p,ToolTipText=p.Note};
                    list.Items.Add(row);
                    if(p==keep)requested=row;
                }
            }
            finally{list.EndUpdate();}
            if(list.Items.Count>0)
            {
                requested??=list.Items[0];
                requested.Selected=true;requested.Focused=true;requested.EnsureVisible();
            }
            Describe();
        }
        list.SelectedIndexChanged+=(_,_)=>Describe();
        list.ItemActivate+=(_,_)=>open.PerformClick();
        byName.TextChanged+=(_,_)=>RefreshList();
        query.TextChanged+=(_,_)=>{online=[];RefreshList();};
        foreach(var filter in new[]{providerLanguage,market,access})filter.SelectedIndexChanged+=(_,_)=>RefreshList();
        tunnel.SelectedIndexChanged+=(_,_)=>Describe();
        media.SelectedIndexChanged+=(_,_)=>Describe();
        watch.Click+=(_,_)=>{
            if(waiting || LocalSessionGuard.Covered || Current() is not {} film || media.SelectedItem is not FreeMovieMedia variant)return;
            try
            {
                if(Pick(film,true) is not {} chosen){message.Text=Missing();return;}
                using var preview=new TheaterPlayerPreview(film.Title,(sink,ct)=>engine.PlayPublicMovie(film,variant,chosen,sink,ct));
                preview.ShowDialog(box);
            }
            catch(Exception e) when(e is not OutOfMemoryException){message.Text=I18n.Get("Film playback not available. Select other version.", "9e74ac8361f4");}
        };
        download.Click+=async (_,_)=>{
            if(waiting || LocalSessionGuard.Covered || Current() is not {} film || media.SelectedItem is not FreeMovieMedia variant)return;
            try
            {
                if(Pick(film,true) is not {} chosen){message.Text=Missing();return;}
                waiting=true;header.Enabled=tunnel.Enabled=false;Describe();
                string id=await engine.QueuePublicMovie(film,variant,chosen,cancel);
                if(cancel.IsCancellationRequested || box.IsDisposed)return;
                message.Text=(I18n.Get("Film about", "d88a8befd431") + " ")+chosen.Display+(" " + I18n.Get("Added to downloads.", "2d490487fe3a"));
                LoadShelf();
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                if(!cancel.IsCancellationRequested)message.Text=e is FormatException?e.Message:I18n.Get("The film could not be included.", "50140ff7cfef");
            }
            finally
            {
                if(!cancel.IsCancellationRequested && !box.IsDisposed)
                {var result=message.Text;waiting=false;header.Enabled=tunnel.Enabled=true;Describe();message.Text=result;}
            }
        };
        lookup.Click+=async (_,_)=>{
            if(waiting || LocalSessionGuard.Covered)return;
            try
            {
                if(Pick(FreeMovieCatalog.SearchPortal,true) is not {} pick){message.Text=Missing();return;}
                waiting=true;header.Enabled=tunnel.Enabled=false;Describe();
                message.Text=I18n.Get("MediathekViewWeb searches for “”", "d7a2c8db6439")+Term()+"“ …";
                online=await engine.FindPublicMovies(Term(),pick,cancel);
                if(cancel.IsCancellationRequested || LocalSessionGuard.Covered)return;
                byName.Clear();providerLanguage.SelectedIndex=0;access.SelectedIndex=0;
                RefreshList(online.FirstOrDefault());
                message.Text=$"{I18n.Get("MediathekViewWeb about", "6a7fd006c034")} {pick.Display} · {online.Length} {I18n.Get("Transmitter pages in front of the country filter.", "f2bd27d90260")}";
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                if(!cancel.IsCancellationRequested)message.Text=ex is FormatException?ex.Message:
                    I18n.Get("Media libraries search failed. Tunnel and connection check. The list of providers remains available.", "3a9ba05c785f");
            }
            finally{if(!cancel.IsCancellationRequested){var result=message.Text;waiting=false;header.Enabled=tunnel.Enabled=true;Describe();message.Text=result;}}
        };
        open.Click+=(_,_)=>{
            if(waiting || LocalSessionGuard.Covered || Current() is not {InCatalog:true} item)return;
            try
            {
                if(Pick(item,true) is not {} pick){message.Text=Missing();return;}
                RequestedMovie=(pick,item.Target(Term()));
                box.Close();
            }
            catch(FormatException ex){message.Text=I18n.Display(ex.Message);}
            catch(Exception ex) when(ex is not OutOfMemoryException){message.Text=I18n.Get("The provider could not be opened.", "2fbc20c0dc74");}
        };
        box.FormClosed+=(_,_)=>closing.Cancel();
        box.Shown+=(_,_)=>RefreshList(selected);
        box.ShowDialog(parent);
        if(RequestedMovie!=null && !parent.IsDisposed)parent.Close();
    }
}
