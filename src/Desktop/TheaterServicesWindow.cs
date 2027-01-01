using MultiTunnelDL.Core;

internal sealed class TheaterServicesWindow : Form
{
    private readonly Engine engine;
    private readonly TvStation? station;
    private readonly DownloadItem? localMedia;
    private readonly ComboBox service=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=245,AccessibleName="Heimkinodienst"};
    private readonly ComboBox route=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=236,AccessibleName=I18n.Get("Tunnel to service", "eab4ae7fa719")};
    private readonly ComboBox player=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=276,AccessibleName=I18n.Get("Target equipment", "2416ee4fac6f")};
    private readonly ComboBox streamMode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=232,AccessibleName=I18n.Get("Type of connection of the transmitter", "1b8c5c2a669a")};
    private readonly ComboBox streamRoute=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=232,AccessibleName=I18n.Get("Protected tunnel for the transmitter", "3494c04c40d5")};
    private readonly ComboBox streamHeight=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=142,AccessibleName=I18n.Get("Maximum transmitter resolution", "194bbae636d2")};
    private readonly ComboBox streamLanguage=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=176,AccessibleName=I18n.Get("Preferred transmitter language", "77b34b87c081")};
    private readonly TextBox adapter=new(){Width=220,PlaceholderText=I18n.Get("IPv4 of the home power adapter", "bfa333b5e437"),AccessibleName=I18n.Get("Local IPv4 address for device transfer", "5abfc1d7687e")};
    private readonly TextBox receiver=new(){Width=225,PlaceholderText=I18n.Get("IPv4 of the retrieving device", "edf0cee7164e"),AccessibleName=I18n.Get("Private IPv4 address of the target device", "43883af5ba42")};
    private readonly ListView items=new(){Dock=DockStyle.Fill,View=View.Details,HideSelection=false,MultiSelect=false,FullRowSelect=true,
        AccessibleName=I18n.Get("Library, calendar or indexer", "abdd2d8c109d")};
    private readonly Label hint=new(){Dock=DockStyle.Top,Height=56,AutoEllipsis=true,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft};
    private readonly Label notice=new(){Dock=DockStyle.Bottom,Height=36,AutoEllipsis=true,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft};
    private readonly Label audioProgress=new(){AutoSize=true,Visible=false,AccessibleName=I18n.Get("AirPlay Audio Progress and Volume", "cd4b5bca1768"),UseMnemonic=false};
    private readonly CancellationTokenSource lifetime=new();
    private sealed record Option(string Label,object? Data){public override string ToString()=>Label;}
    private ServiceView? Current=>(service.SelectedItem as Option)?.Data as ServiceView;
    private string? Route=>route.Enabled?(route.SelectedItem as Option)?.Data as string:null;
    private bool ProtectedStation=>station!=null && station.Network!="KODI" && streamMode.SelectedIndex==0;
    private int revision;
    private bool busy;
    private Button send=null!;
    private Button revoke=null!;
    private Button localPlay=null!,catalogBrowse=null!;
    private Button automation=null!;
    private Button importIndexers=null!;
    private Button capabilityButton=null!,mediaFormatButton=null!,cancelPreparation=null!,airplayPairing=null!,airplayMirror=null!,airplaySap=null!,airplayRemote=null!;
    private readonly System.Windows.Forms.Timer preparationTimer=new(){Interval=500};
    private TheaterMediaSelection? mediaSelection;
    private string? browseRevision;
    private readonly Dictionary<string,Button> commands=[];
    internal TheaterServicesWindow(Engine engine,TvStation? station=null,DownloadItem? media=null,string? initialStreamRoute=null)
    {
        this.engine=engine;this.station=station;localMedia=media;
        ServicesWindow.Style(this,media!=null?(I18n.Get("Transferred ·", "29fac9373eba") + " ")+Engine.TaskName(media):
            station==null?I18n.Get("Home cinema · Services", "01e5506fd339"):(I18n.Get("Transferred ·", "29fac9373eba") + " ")+station.Name,new Size(990,600));
        MinimumSize=new Size(604,445);Padding=new Padding(14);FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
        var edit=MainWindow.Button(I18n.Get("Setting up …", "d772d530a04d"));
        var connect=MainWindow.Button("Laden",true);
        var bridge=MainWindow.Button("Medienimport …");
        automation=MainWindow.Button(I18n.Get("Library and queue …", "5c3b5343a32d"));
        automation.Click+=async (_,_)=>{
            if(Current is not {} selected || !Engine.AutomationKind(selected.Kind))return;
            using var window=new TheaterAutomationWindow(engine,selected,Route);
            await SettingsNavigator.Edit(this,window);
        };
        importIndexers=MainWindow.Button(I18n.Get("The indexer is taking over …", "3cb15db13a8a"));
        importIndexers.Click+=async (_,_)=>await Run(ImportProwlarr);
        edit.Click+=(_,_)=>{if(MainWindow.OpenSection(this,I18n.Get("Services and clients", "ca06dffda58c")))return;using var form=new ServicesWindow(engine);form.ShowDialog(this);Reload();};
        bridge.Click+=(_,_)=>{if(MainWindow.OpenSection(this,I18n.Get("Media and indexers", "ab76d89f040d")))return;using var view=new MediaBridgeWindow(engine);view.ShowDialog(this);};
        connect.Click+=async (_,_)=>await Run(()=>LoadService());
        route.Items.Add(new Option(I18n.Get("Tunnel for external services", "8213202af73c"),null));
        foreach(var p in engine.Snapshot().Profiles.Where(x=>x.Enabled && !x.TorrentOnly && x.Id!="direct"))
            route.Items.Add(new Option(p.Name,p.Id));
        route.SelectedIndex=0;
        airplayPairing=MainWindow.Button(I18n.Get("AirPlay pairing …", "52bfddc0a53b"));
        airplayPairing.Click+=async (_,_)=>await Run(PairAirPlay);
        airplayMirror=MainWindow.Button(I18n.Get("AirPlay screen …", "ea11816786b4"));
        airplayMirror.Click+=async (_,_)=>{if(Current is {Kind:"airplay"} selected)
            {using var form=new AirPlayMirrorSendWindow(engine,selected);await SettingsNavigator.Edit(this,form);}};
        airplaySap=MainWindow.Button(I18n.Get("AirPlay registration …", "12dc56744c62"));
        airplaySap.Click+=async (_,_)=>{if(Current is {Kind:"airplay"} selected)
            {using var form=new AirPlaySapWindow(engine,selected);if(await SettingsNavigator.Edit(this,form)==DialogResult.OK)Reload(selected.Name);}};
        airplayRemote=MainWindow.Button(I18n.Get("Apple Remote Control …", "a14c94daec43"));
        airplayRemote.Click+=async (_,_)=>{if(Current is {Kind:"airplay",AirPlayPaired:true} selected)
            {using var form=new AirPlayRemoteWindow(engine,selected);await SettingsNavigator.Edit(this,form);}};
        var localProtocols=MainWindow.Button(I18n.Get("Local media equipment …", "b9d5ef4f1c90"));
        localProtocols.Click+=(_,_)=>{if(MainWindow.OpenSection(this,I18n.Get("Media protocols", "d729d6568e31")))return;using var form=new PrivateMediaWindow(engine);form.ShowDialog(this);};
        var airplayGroups=MainWindow.Button(I18n.Get("AirPlay groups …", "561dddfb682c"));
        airplayGroups.Click+=async (_,_)=>{using var form=new AirPlayGroupWindow(engine,localMedia,adapter.Text);await SettingsNavigator.Edit(this,form);};
        top.Controls.AddRange([service,route,connect,edit,bridge,automation,importIndexers,airplayPairing,airplayMirror,airplaySap,airplayRemote,localProtocols,airplayGroups]);
        items.BackColor=BackColor;items.ForeColor=ForeColor;
        items.Columns.Add(I18n.Get("Title or name", "b6d5493e8a05"),385);items.Columns.Add("Art",144);items.Columns.Add("Details",307);
        bottom.Controls.Add(player);
        if(station!=null && station.Network!="KODI")
        {
            streamMode.Items.AddRange([I18n.Get("About protected app tunnels", "0d98f14bf2ef"),I18n.Get("Recipients themselves", "dd1163c60cf1")]);
            streamMode.SelectedIndex=0;
            streamRoute.Items.Add(new Option(I18n.Get("Choose a tunnel for the transmitter", "b92950f391e1"),null));
            foreach(var p in engine.Snapshot().Profiles.Where(x=>x.Enabled && !x.TorrentOnly && x.Id!="direct" && x.Type!="tor"))
                streamRoute.Items.Add(new Option(p.Name,p.Id));
            streamRoute.SelectedIndex=Enumerable.Range(0,streamRoute.Items.Count).FirstOrDefault(i=>
                initialStreamRoute!=null && ((streamRoute.Items[i] as Option)?.Data as string)==initialStreamRoute,0);
            streamHeight.Items.Add(new Option(I18n.Get("Best resolution", "db17863dd818"),0));
            foreach(int height in new[]{480,720,1080,1440,2160,4320})streamHeight.Items.Add(new Option((I18n.Get("Up to", "078a815372af") + " ")+height+"p",height));
            streamHeight.SelectedIndex=3;
            streamLanguage.Items.Add(new Option(I18n.Get("Sound automatically", "b0c4ee594413"),null));
            foreach(string language in TvLibrary.Preferences().Languages.Append(station.Language)
                .Concat(new[]{"de","en","tr","fr","es","it","ar","fa","ja","ko","zh"}).Select(TvLibrary.Code)
                .Where(code=>code!="").Distinct(StringComparer.Ordinal))
                streamLanguage.Items.Add(new Option(language.ToUpperInvariant(),language));
            streamLanguage.SelectedIndex=0;
            bottom.Controls.AddRange([streamMode,streamRoute,streamHeight,streamLanguage]);
        }
        if(localMedia!=null || station!=null)bottom.Controls.AddRange([adapter,receiver]);
        if(station?.Radio==true)
        {
            var soundbridge=MainWindow.Button("SoundBridge …");
            soundbridge.Click+=async (_,_)=>{
                using var audio=new SoundBridgeOfferWindow(engine,station:station,route:(streamRoute.SelectedItem as Option)?.Data as string);
                await SettingsNavigator.Edit(this,audio);
            };
            bottom.Controls.Add(soundbridge);
        }
        capabilityButton=MainWindow.Button(I18n.Get("Device formats …", "5b9e4bd3afb8"));
        capabilityButton.Click+=async (_,_)=>await ShowReceiverCapabilities();
        bottom.Controls.Add(capabilityButton);
        mediaFormatButton=MainWindow.Button("Ausgabeformat …");
        mediaFormatButton.Click+=async (_,_)=>await Run(async ()=>{await ConfigureLocalMedia();});
        cancelPreparation=MainWindow.Button(I18n.Get("Discontinuation of preparation", "4b238030e0a2"));
        cancelPreparation.Enabled=false;
        cancelPreparation.Click+=async (_,_)=>{
            try
            {
                if(Current is not {} current)return;
                var pending=engine.TheaterPreparations().FirstOrDefault(item=>item.Service==current.Name);
                if(pending!=null)await engine.CancelTheaterPreparation(new(pending.Service,pending.Revision,true));
            }
            catch(Exception error) when(error is IOException or FormatException or InvalidOperationException)
            {if(!IsDisposed)notice.Text=I18n.Display(error.Message);}
        };
        if(localMedia!=null)bottom.Controls.AddRange([mediaFormatButton,cancelPreparation]);
        Button Command(string name,string command)
        {
            var b=MainWindow.Button(name);
            b.Click+=async (_,_)=>await Run(()=>Send(command));bottom.Controls.Add(b);commands[command]=b;return b;
        }
        send=Command(localMedia!=null?I18n.Get("Transmitted file", "0aeeb579a0c3"):station==null?I18n.Get("Reproduction", "fe71cf7b64a0"):I18n.Get("Transmitters", "1f191518963e"),"play");
        Command("Pause","pause");Command(I18n.Get("Resume", "76f6db6d9811"),"resume");Command(I18n.Get("Stop", "268829685bf7"),"stop");
        Command("Position …","seek");Command(I18n.Get("Volume …", "011c288ac50b"),"volume");
        bottom.Controls.Add(audioProgress);
        revoke=MainWindow.Button(I18n.Get("End local release", "dc3c9b79deb7"));
        revoke.Click+=async (_,_)=>await Run(async ()=>
        {
            var current=Current;
            if(current==null)return;
            var active=engine.TheaterRelays().FirstOrDefault(x=>x.Service==current.Name);
            if(active==null){UpdateDevice();return;}
            if(MessageBox.Show(this,I18n.Get("The file access for \"", "4f64eb0fe50a")+active.Device+I18n.Get("‘End now?’", "a0370dd614b9"),
                "Local release",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            await engine.RevokeTheaterRelay(new(active.Service,active.Revision,true),lifetime.Token);
            if(!IsDisposed){UpdateDevice();notice.Text=I18n.Get("Local file access is terminated.", "7b6a100ec02e");}
        });
        bottom.Controls.Add(revoke);
        localPlay=MainWindow.Button(I18n.Get("Opening in the Player", "99af43aabe2b"),true);
        localPlay.Click+=async (_,_)=>await Run(PlayLibraryHere);
        bottom.Controls.Add(localPlay);
        catalogBrowse=MainWindow.Button(I18n.Get("Searching the library …", "7df01bf3b839"));
        catalogBrowse.Click+=async (_,_)=>{
            if(Current is not {} selected)return;
            using var catalog=new CinemaCatalogWindow(engine,selected,Route);
            await SettingsNavigator.Edit(this,catalog);
        };
        bottom.Controls.Add(catalogBrowse);
        items.ItemActivate+=(_,_)=>{if(localPlay.Enabled && localPlay.Visible)localPlay.PerformClick();else send.PerformClick();};
        player.SelectedIndexChanged+=(_,_)=>{mediaSelection=null;UpdateDevice();};
        items.SelectedIndexChanged+=(_,_)=>UpdateDevice();
        adapter.TextChanged+=(_,_)=>UpdateDevice();
        receiver.TextChanged+=(_,_)=>UpdateDevice();
        streamMode.SelectedIndexChanged+=(_,_)=>UpdateStreamInputs();
        streamRoute.SelectedIndexChanged+=(_,_)=>UpdateDevice();
        service.SelectedIndexChanged+=(_,_)=>UpdateSelection();
        route.SelectedIndexChanged+=(_,_)=>UpdateSelection();
        Controls.AddRange([items,hint,notice,bottom,top]);
        DesktopAccess.Status(notice,"theaterDeviceStatus",I18n.Get("Service status", "d75fba5838e8"));
        Reload();
        preparationTimer.Tick+=(_,_)=>RenderPreparation();
        preparationTimer.Start();
        VisibleChanged+=(_,_)=>{preparationTimer.Enabled=Visible;if(Visible && !TopLevel)Reload();};
        if(station!=null)UpdateStreamInputs();
    }
    private void UpdateStreamInputs()
    {
        if(station==null)return;
        streamRoute.Visible=ProtectedStation;adapter.Visible=ProtectedStation;
        streamHeight.Visible=ProtectedStation && station.Radio==false;streamLanguage.Visible=ProtectedStation;
        receiver.Visible=ProtectedStation && Current?.Kind is ("home-assistant" or "kodi");
        UpdateDevice();
    }
    private void Reload(string? keepService=null)
    {
        keepService??=Current?.Name;
        service.Items.Clear();
        foreach(var s in engine.ListServices().Where(s=>Engine.TheaterKind(s.Kind) &&
            (localMedia!=null?s.Kind is "dlna" or "cast" or "airplay" or "raop" or "home-assistant" or "kodi":
                station==null || s.Kind is "home-assistant" or "kodi" or "dlna" or "cast" or "airplay")))
            service.Items.Add(new Option(s.Name+" · "+s.Kind,s));
        if(service.Items.Count!=0)
        {
            int index=Enumerable.Range(0,service.Items.Count).FirstOrDefault(i=>
                (service.Items[i] as Option)?.Data is ServiceView item && item.Name==keepService,-1);
            service.SelectedIndex=index<0?0:index;
        }
        UpdateSelection();
    }
    private void UpdateSelection()
    {
        if(Current?.TheaterBinding is {} binding){adapter.Text=binding.Adapter;adapter.ReadOnly=true;}
        else if(adapter.ReadOnly){adapter.ReadOnly=false;adapter.Clear();}
        revision++;browseRevision=null;mediaSelection=null;player.Items.Clear();items.Items.Clear();
        hint.Text=Current?.Kind switch
        {
            "kodi"=>localMedia!=null?I18n.Get("Enter home network Kodi. Adaptor IP and private IP of the retrieving Kodi device.", "544cfdde27ac"):
                I18n.Get("Kodi with JSON RPC interface enabled. For Kodi transmitters, the name is matched to the PVR transmitter list.", "96938e6f178f"),
            "home-assistant"=>localMedia!=null?
                I18n.Get("Send local file to a set-up media device via Home Assistant. Enter adapter IP and IP of the retrieving device.", "cc840e069b65"):
                I18n.Get("AirPlay and Google Cast via Home Assistant. Store an access token as API key and select a media device set up.", "52285a724030"),
            "dlna"=>localMedia!=null?I18n.Get("The selected file is transferred to the exact private DLNA device for up to four hours, entering the IPv4 address of the home network adapter.", "4ba8b297cd3e"):
                I18n.Get("DLNA/UPnP playback device via its manually stored private AVTransport address.", "a9ecc485f5cd"),
            "cast"=>localMedia!=null?I18n.Get("Send local file to the expressly stored Cast device. Enter the home network adapter's private IPv4 address.", "5cdc68cea8b7"):
                I18n.Get("Native cast receiver with stored certificate fingerprint. The device loads public media itself.", "c6ecf87b0e4f"),
            "airplay"=>Current.AirPlayPaired?I18n.Get("AirPlay is paired. The control channel is verified and encrypted before each action.", "cef5b165dd72"):
                I18n.Get("AirPlay device on home network. If the device requires a PIN, select “Couple AirPlay” first.", "92a91e58e7c0"),
            "raop"=>I18n.Get("Older AirPlay Audio Device: Select Home Home Adaptor, Soundtrack and compatible AirPlay-1 Output Mode.", "2d2276338d87"),
            "jellyfin" or "emby"=>I18n.Get("Optionally enter the user ID in the user field. Active controllable sessions and the latest 300 media are loaded.", "5a206aee2bfb"),
            "plex"=>I18n.Get("Recently added media in Plex. Use the Plex token as API key.", "9be04e0b4eae"),
            "owntone"=>I18n.Get("Control OwnTone audio library, queue and speakers in a shared multi-room output.", "04aaa17682ad"),
            "subsonic"=>I18n.Get("Open music library, search, favorites, playlists and original files from Subsonic, Navidrome or Airsonic.", "befd536759fd"),
            "prowlarr"=>I18n.Get("Indexers configured in Prowlarr and their status.", "4766e295efb6"),
            "sonarr" or "radarr" or "lidarr" or "readarr"=>I18n.Get("Releases for the next 14 days. Store service address and API key under \"Set up\".", "aa8d5d9812b4"),
            _=>localMedia!=null?I18n.Get("Under “Set up” add a private DLNA, Kodi or Home Assistant target.", "9c0cbaf696f2"):station==null?
                I18n.Get("Under “Set up” Kodi, Home Assistant, Jellyfin, Emby, Plex or add a calendar.", "5a86938f0450"):
                I18n.Get("To transfer, first set up Kodi or Home Assistant.", "cff2a78ed123")
        };
        bool canPlay=Current?.Kind is "kodi" or "jellyfin" or "emby" or "home-assistant" or "dlna" or "cast" or "airplay" or "raop";
        route.Enabled=Current is {} configured && configured.Kind is not ("dlna" or "cast" or "airplay" or "raop") &&
            !configured.LocalTheater &&
            !Services.Local(new Uri(configured.Url));
        player.Visible=canPlay;
        foreach(var b in commands.Values)b.Visible=canPlay;
        localPlay.Visible=localMedia==null && station==null && Current?.Kind is ("jellyfin" or "emby" or "plex");
        catalogBrowse.Visible=localPlay.Visible;
        automation.Visible=localMedia==null && station==null && Current is {} automationService &&
            Engine.AutomationKind(automationService.Kind);
        importIndexers.Visible=localMedia==null && station==null && Current?.Kind=="prowlarr";
        airplayPairing.Visible=Current?.Kind=="airplay";
        airplaySap.Visible=Current?.Kind=="airplay";airplaySap.Enabled=Current?.Kind=="airplay";
        airplayRemote.Visible=Current?.Kind=="airplay";
        airplayRemote.Enabled=Current is {Kind:"airplay",AirPlayPaired:true,TheaterBinding:not null};
        airplayMirror.Visible=Current?.Kind=="airplay";airplayMirror.Enabled=Current?.Kind=="airplay";
        airplayPairing.Text=Current?.AirPlayPaired==true?I18n.Get("Remove coupling …", "3fdb267b413a"):I18n.Get("AirPlay pairing …", "52bfddc0a53b");
        revoke.Visible=Current?.Kind is "dlna" or "cast" or "airplay" or "raop" or "home-assistant" or "kodi";
        if(localMedia!=null)
        {
            receiver.Visible=Current?.Kind is "home-assistant" or "kodi";
            adapter.Visible=Current?.Kind!="airplay" || Path.GetExtension(localMedia.File).ToLowerInvariant() is not
                (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp");
        }
        if(station!=null)UpdateStreamInputs();
        UpdateDevice();
        notice.Text=I18n.Get("Data is only retrieved via “shops”.", "1a26454ea917");
    }
    private async Task PairAirPlay()
    {
        if(Current is not {Kind:"airplay"} selected)return;
        var review=engine.PreviewAirPlayPairing(selected.Name);
        if(review.Paired)
        {
            if(MessageBox.Show(this,I18n.Get("The local coupling for “", "d8cebd76ec30")+review.Name+I18n.Get("“Remove?” The device management can still contain the previous entry.", "8b41ab1bfbe6"),
                "Airplay coupling",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.ForgetAirPlayPairing(new(review.Name,review.Revision,true));
            Reload(review.Name);notice.Text=I18n.Get("Local coupling removed.", "15938dd08fab");return;
        }
        if(MessageBox.Show(this,I18n.Get("A pin on “”", "82b611ab71a0")+review.Name+(I18n.Get("‘Request?’", "66d452a857db") + "\r\n")+review.Endpoint,
            "AirPlay Coupling",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var pending=await engine.BeginAirPlayPairing(new(review.Name,review.Revision,true),lifetime.Token);
        bool completed=false;
        try
        {
            if(IsDisposed)return;
            using var dialog=new Form();
            ServicesWindow.Style(dialog,"AirPlay-PIN · "+review.Name,new Size(475,220));
            var label=new Label{Dock=DockStyle.Top,Height=66,Text=I18n.Get("Enter the code that appears on the selected AirPlay device.", "18768a7bc164"),
                UseMnemonic=false};
            var pin=new TextBox{Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=10,AccessibleName="AirPlay-PIN"};
            var remaining=new Label{Dock=DockStyle.Top,Height=28,AccessibleName=I18n.Get("Remaining coupling time", "46a8812cf2f2")};
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
            var ok=MainWindow.Button(I18n.Get("Coupling", "3602ea9bed55"),true);ok.Enabled=false;ok.DialogResult=DialogResult.OK;
            var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
            buttons.Controls.AddRange([ok,cancel]);dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            pin.TextChanged+=(_,_)=>ok.Enabled=pin.Text.Length==4 && pin.Text.All(char.IsAsciiDigit) ||
                pin.Text.Length==10 && pin.Text[3]=='-' && pin.Text[6]=='-' &&
                pin.Text.Where((_,i)=>i is not (3 or 6)).All(char.IsAsciiDigit);
            using var timer=new System.Windows.Forms.Timer{Interval=250};
            void Tick()
            {
                int seconds=(int)Math.Ceiling((pending.Until-DateTimeOffset.UtcNow).TotalSeconds);
                remaining.Text=$"{I18n.Get("Remaining", "1f6899dbc527")} {Math.Max(0,seconds)} s";
                if(seconds<=0){dialog.DialogResult=DialogResult.Cancel;dialog.Close();}
            }
            timer.Tick+=(_,_)=>Tick();
            dialog.Controls.AddRange([remaining,pin,label,buttons]);dialog.Shown+=(_,_)=>{pin.Focus();Tick();timer.Start();};
            if(await SettingsNavigator.Edit(this,dialog)!=DialogResult.OK)return;
            timer.Stop();
            string code=pin.Text;pin.Clear();
            await engine.FinishAirPlayPairing(new(pending.Name,pending.Revision,true),code,lifetime.Token);
            completed=true;
            if(!IsDisposed){Reload(review.Name);notice.Text=I18n.Get("AirPlay device paired. \"Loading\" opens the device information.", "7ac248f3386a");}
        }
        finally
        {
            if(!completed)
                try{engine.CancelAirPlayPairing(new(pending.Name,pending.Revision,true));}
                catch(FormatException){}
        }
    }
    private void UpdateDevice()
    {
        var device=(player.SelectedItem as Option)?.Data as TheaterDevice;
        foreach(string action in new[]{"seek","volume"})
            commands[action].Visible=device?.ControlRevision!=null&&device.Actions?.Contains(action)==true;
        foreach(var (action,button) in commands)
            button.Enabled=browseRevision!=null && device!=null && ((device.Actions?.Contains(action)??false) ||
                action=="stop" && localMedia!=null) &&
                (action!="play" || (localMedia!=null?device.AcceptsLocal && (!adapter.Visible || adapter.TextLength>0) &&
                    (!receiver.Visible || receiver.TextLength>0):
                    station!=null?device.AcceptsStation && (!ProtectedStation ||
                        (streamRoute.SelectedItem as Option)?.Data is string && adapter.TextLength>0 &&
                        (!receiver.Visible || receiver.TextLength>0)):device.AcceptsLibrary && items.SelectedItems.Count>0));
        if(revoke!=null)revoke.Enabled=Current is {} current && current.Kind is ("dlna" or "cast" or "airplay" or "raop" or "home-assistant" or "kodi") &&
            engine.TheaterRelays().Any(x=>x.Service==current.Name);
        if(localPlay!=null)localPlay.Enabled=browseRevision!=null && items.SelectedItems.Count>0 &&
            Current?.Kind is ("jellyfin" or "emby" or "plex");
        if(importIndexers!=null)importIndexers.Enabled=browseRevision!=null && Current?.Kind=="prowlarr" && items.Items.Count>0;
        if(device!=null)
            notice.Text=(device.PlaybackMode??I18n.Get("Playback", "033e8fc05dca"))+
                (device.ActionsReported?(" " + I18n.Get("· Device actions reported", "63dde867088a")):(" " + I18n.Get("· Check device actions when sending", "7ce8ee597eda")))+
                (device.Capabilities?.FormatsReported==true?$" · {device.Capabilities.Formats.Length} Empfangsformate":"")+
                (device.PositionSeconds is double position&&double.IsFinite(position)&&position is >=0 and <=604800?
                    " · "+TimeSpan.FromSeconds(position).ToString(@"hh\:mm\:ss"):"")+
                (device.DurationSeconds is double duration&&double.IsFinite(duration)&&duration is >0 and <=604800?
                    " / "+TimeSpan.FromSeconds(duration).ToString(@"hh\:mm\:ss"):"")+
                (device.VolumePercent is int volume?" · "+volume+" %":"");
        capabilityButton.Enabled=device!=null;
        mediaFormatButton.Enabled=localMedia!=null && adapter.Visible && browseRevision!=null && device?.AcceptsLocal==true;
    }
    private async Task ShowReceiverCapabilities()
    {
        if((player.SelectedItem as Option)?.Data is not TheaterDevice device)return;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,(I18n.Get("Device formats ·", "3b655ddaf97d") + " ")+device.Name,new Size(820,485));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;dialog.MinimumSize=new Size(570,340);
        var top=new Label{Dock=DockStyle.Top,Height=66,UseMnemonic=false,
            Text=string.Join("\r\n",new[]{device.Capabilities?.Evidence,device.Capabilities?.Model,
                device.Capabilities?.Status??(device.Capabilities?.FormatsReported==true?
                    I18n.Get("Reported receiving formats. Actual codec suitability depends on the file.", "ce9a101343b1"):I18n.Get("No detailed formats reported.", "bfcdcef1697e"))}
                .Where(value=>!string.IsNullOrWhiteSpace(value)))};
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Receive formats of the target device", "0cae4a7eafb1")};
        foreach(var (name,width) in new[]{(I18n.Get("Protocol", "9c8cc5cff19d"),115),("Medientyp",190),(I18n.Get("Profile", "e267d343821f"),245),("Byteposition",95),("Zeitposition",95)})
            list.Columns.Add(name,width);
        foreach(var format in device.Capabilities?.Formats??[])
            list.Items.Add(new ListViewItem(new[]{format.Protocol,format.Mime,format.Profile??"–",
                format.ByteSeek.HasValue?format.ByteSeek.Value?I18n.Get("Yes", "cde9e58a9a4e"):I18n.Get("No", "90ebc1bde6f3"):"–",
                format.TimeSeek.HasValue?format.TimeSeek.Value?I18n.Get("Yes", "cde9e58a9a4e"):I18n.Get("No", "90ebc1bde6f3"):"–"}));
        var features=new TextBox{Dock=DockStyle.Bottom,Height=90,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
            AccessibleName=I18n.Get("Reported device functions", "a2c91a3c1070"),Text=string.Join(Environment.NewLine,device.Capabilities?.Features??[])};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.OK;
        dialog.CancelButton=close;dialog.Controls.AddRange([list,features,top,close]);await SettingsNavigator.Edit(this,dialog);
    }
    private async Task<bool> ConfigureLocalMedia()
    {
        if(localMedia==null || Current is not {} service || (player.SelectedItem as Option)?.Data is not TheaterDevice device ||
            browseRevision==null || !device.AcceptsLocal)return false;
        int expected=revision;
        notice.Text=I18n.Get("Check the media traces of the local file …", "07f9fd17063d");
        var inspection=await engine.InspectTheaterMedia(localMedia.Id,lifetime.Token);
        if(IsDisposed || expected!=revision || (player.SelectedItem as Option)?.Data is not TheaterDevice selected || selected.Id!=device.Id)
            return false;
        using var options=new TheaterMediaOptionsWindow(service.Kind,device,inspection,mediaSelection);
        if(await SettingsNavigator.Edit(this,options)!=DialogResult.OK || options.Selection==null)return false;
        mediaSelection=options.Selection;
        notice.Text=I18n.Get("Media output selected for this device.", "2c94396bae25");
        return true;
    }
    private void RenderPreparation()
    {
        if(IsDisposed || Current==null || LocalSessionGuard.Covered){cancelPreparation.Enabled=false;audioProgress.Visible=false;return;}
        try
        {
            var item=engine.TheaterPreparations().FirstOrDefault(pending=>pending.Service==Current.Name);
            var audio=engine.TheaterRelays().FirstOrDefault(session=>session.Service==Current.Name&&session.Mode is {} mode&&TheaterMediaPlanning.AirPlayAudioMode(mode)&&session.Active);
            audioProgress.Visible=audio!=null;
            if(audio!=null)
            {
                static string Time(double? seconds)=>seconds is double value&&double.IsFinite(value)&&value is >=0 and <=604800?
                    TimeSpan.FromSeconds(value).ToString(@"hh\:mm\:ss"):"–";
                audioProgress.Text=(audio.Status=="paused"?"Pause":"AirPlay-Audio")+" · "+Time(audio.PositionSeconds)+" / "+Time(audio.DurationSeconds)+
                    (audio.VolumePercent is int volume?" · "+volume+" %":"");
            }
            cancelPreparation.Enabled=item!=null && item.Stage!="cancelling";
            if(item!=null)
            {
                string stage=item.Stage switch{"preparing"=>I18n.Get("Preparation", "c82d8ceed809"),"encoding"=>I18n.Get("Media output is generated", "91913e477330"),
                    "checking"=>I18n.Get("Media file is checked", "bf0c3f55684f"),"sending"=>I18n.Get("The device receives the media address", "8a2cfb16bda3"),"cancelling"=>I18n.Get("Preparation is completed", "4624f0a7770b"),_=>"Medienausgabe"};
                notice.Text=stage+" · "+TheaterMediaOptionsWindow.Bytes(item.Bytes)+
                    (item.EstimatedBytes is long total && total>0?" / ca. "+TheaterMediaOptionsWindow.Bytes(total):"")+
                    (item.Encoder is {Length:>0}? " · "+item.Encoder:"");
            }
            else if(station!=null && engine.TheaterRelays().FirstOrDefault(session=>session.Service==Current.Name) is
                {Mode:"protected-stream"} session)
            {
                revoke.Enabled=true;
                notice.Text=(session.Active?(I18n.Get("Protected transmitter ·", "3505911d3878") + " "):(I18n.Get("Stream release ended ·", "3e129c8b2b12") + " "))+session.StreamRoute+
                    " · "+TheaterMediaOptionsWindow.Bytes(session.Bytes??0)+" · "+session.Status;
            }
        }
        catch(Exception error) when(error is IOException or FormatException or InvalidOperationException)
        {cancelPreparation.Enabled=false;}
    }
    private async Task ImportProwlarr()
    {
        if(Current is not {Kind:"prowlarr"} parent || browseRevision==null)
            throw new FormatException(I18n.Get("Load Prowlarr first.", "4032914bc324"));
        var active=items.Items.Cast<ListViewItem>().Select(row=>row.Tag).OfType<TheaterItem>()
            .Where(item=>item.Info=="Active" && item.Kind.ToLowerInvariant() is ("torrent" or "usenet")).ToArray();
        if(active.Length==0)throw new FormatException(I18n.Get("Prowlarr does not report any active torrent or Usenet indexers.", "1b89f47b3543"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Take over Prowlarr indexers", "5392b070c2e7"),new Size(640,490));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var choices=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Prowlarr indexer to be adopted", "061c16432ae5"),
            HorizontalScrollbar=true};
        foreach(var item in active)choices.Items.Add(item.Title+" · "+item.Kind,false);
        var enable=new CheckBox{Text=I18n.Get("Activate newly adopted torrent indexers immediately", "98d3859aca46"),Dock=DockStyle.Bottom,Height=34,
            AccessibleName=I18n.Get("Activate new torrent indexers", "a751a33d48ac")};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
        Button select=MainWindow.Button(I18n.Get("Select all of them", "31f0ae31d4d5")),none=MainWindow.Button(I18n.Get("No choice", "0fdbacc3c83e")),
            reviewButton=MainWindow.Button(I18n.Get("Examination of takeover", "4373a64ccac4"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        select.Click+=(_,_)=>{for(int i=0;i<choices.Items.Count;i++)choices.SetItemChecked(i,true);};
        none.Click+=(_,_)=>{for(int i=0;i<choices.Items.Count;i++)choices.SetItemChecked(i,false);};
        reviewButton.DialogResult=DialogResult.OK;cancel.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([select,none,reviewButton,cancel]);
        dialog.AcceptButton=reviewButton;dialog.CancelButton=cancel;
        dialog.Controls.AddRange([choices,enable,actions]);
        if(await SettingsNavigator.Edit(this,dialog)!=DialogResult.OK)return;
        var request=new ProwlarrImportRequest(parent.Name,browseRevision,
            choices.CheckedIndices.Cast<int>().Select(index=>active[index].Id).ToArray(),enable.Checked);
        var review=engine.PreviewProwlarrImport(request);
        string summary=string.Join(Environment.NewLine,review.Indexers.Take(12).Select(item=>item.Name+
            " · "+item.Kind+" · "+(item.Enabled?"Active":I18n.Get("Off", "f0ce94502ed9"))));
        if(review.Indexers.Length>12)summary+=("\r\n" + I18n.Get("... and", "5f92509ab6a3") + " ")+(review.Indexers.Length-12)+" weitere";
        if(MessageBox.Show(this,$"{review.Indexers.Length} Adopt indexers in the joint search?\r\n\r\n{summary}",
            "Adopting indexers",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ApplyProwlarrImport(request with{Revision=review.Revision,Confirm=true});
        notice.Text=$"{review.Indexers.Length} {I18n.Get("You use the access of the stored Prowlarr service.", "166184570bf5")}";
    }
    private Task PlayLibraryHere()
    {
        if(Current is not {} selected || browseRevision==null || items.SelectedItems.Count!=1 ||
            items.SelectedItems[0].Tag is not TheaterItem item)
            throw new FormatException(I18n.Get("First load and select a library title.", "8561bd0668ef"));
        var request=new TheaterLibraryPlayRequest(selected.Name,item.Id,browseRevision,Route);
        var review=engine.PreviewTheaterLibraryPlay(request);
        if(MessageBox.Show(this,$"Open “{review.Title}” from {review.Service} in the built-in player?\n\nConnection: {review.Connection}",
            "Media server",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return Task.CompletedTask;
        using var preview=new TheaterPlayerPreview(review.Title,(sink,token)=>
            engine.PlayReviewedTheaterLibrary(request with{Revision=review.Revision,Confirm=true},sink,token));
        preview.ShowDialog(this);
        return Task.CompletedTask;
    }
    private async Task Run(Func<Task> process)
    {
        if(busy)return;busy=true;
        try{await process();}
        catch(OperationCanceledException)
        {
            if(!IsDisposed)notice.Text=I18n.Get("The process is terminated.", "77ce6237bdfe");
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            if(!IsDisposed)notice.Text=e is IOException or FormatException or System.Security.Cryptography.CryptographicException && !e.Message.Contains("://")?
                e.Message:I18n.Get("The service could not complete the process.", "b2602e6e2976");
        }
        finally{busy=false;}
    }
    private async Task LoadService(string? keepDevice=null)
    {
        if(Current is not {} selected)throw new FormatException(I18n.Get("First set up a service.", "d746b5086487"));
        if(selected.Kind=="owntone")
        {
            using var dialog=new OwnToneWindow(engine,selected,Route);
            await SettingsNavigator.Edit(this,dialog);return;
        }
        if(selected.Kind=="subsonic")
        {
            using var dialog=new SubsonicWindow(engine,selected,Route);
            await SettingsNavigator.Edit(this,dialog);return;
        }
        UpdateSelection();int operation=revision;
        notice.Text=(I18n.Get("Loading", "dfe149f6951e") + " ")+selected.Name+" …";
        var page=await engine.BrowseTheater(selected.Name,Route,lifetime.Token);
        if(IsDisposed || operation!=revision)return;
        browseRevision=page.Revision;
        foreach(var device in page.Devices)player.Items.Add(new Option(device.Name+" · "+device.Status,device));
        if(player.Items.Count>0)
        {
            int index=player.Items.Cast<Option>().ToList().FindIndex(o=>o.Data is TheaterDevice d && d.Id==keepDevice);
            player.SelectedIndex=Math.Max(0,index);
        }
        items.BeginUpdate();
        try
        {
            foreach(var entry in page.Items)
                items.Items.Add(new ListViewItem(new[]{entry.Title,entry.Kind,entry.Info}){Tag=entry});
        }
        finally{items.EndUpdate();}
        UpdateDevice();
        notice.Text=items.Items.Count+(" " + I18n.Get("Entries", "b46a6b65c674"))+(player.Visible?" · "+player.Items.Count+(" " + I18n.Get("Media equipment", "341153301664")):"");
    }
    private async Task Send(string command)
    {
        if(Current is not {} selected || (player.SelectedItem as Option)?.Data is not TheaterDevice device || browseRevision==null)
            throw new FormatException(I18n.Get("First load the service and select a device.", "7a4f3f9a1027"));
        var title=items.SelectedItems.Count>0?items.SelectedItems[0].Tag as TheaterItem:null;
        double? seek=null;
        int? volume=null;
        if(command is "seek" or "volume")
        {
            var active=engine.TheaterRelays().FirstOrDefault(session=>session.Service==selected.Name&&session.Device==device.Id&&
                session.Revision==device.ControlRevision&&session.Active&&session.Mode is {} mode&&TheaterMediaPlanning.AirPlayAudioMode(mode));
            if((selected.Kind is "airplay" or "raop")&&command=="volume"&&active==null)
                throw new FormatException(I18n.Get("Reload the AirPlay audio output.", "09b6e5146e0c"));
            using var dialog=new Form();
            ServicesWindow.Style(dialog,command=="seek"?"Wiedergabeposition":I18n.Get("Volume", "3d1236b60cb9"),new Size(490,175));
            var grid=ServicesWindow.Grid(dialog,2);
            decimal maximum=command=="volume"?100:(active?.DurationSeconds??device.DurationSeconds) is double seconds&&double.IsFinite(seconds)&&seconds>0?
                (decimal)Math.Min(604800,Math.Max(0,seconds-.01)):0;
            if(command=="seek"&&maximum<=0)throw new FormatException(I18n.Get("The duration of this soundtrack is unknown.", "5df6552b22c3"));
            var value=new NumericUpDown{Minimum=0,Maximum=maximum,DecimalPlaces=command=="seek"?2:0,
                Increment=command=="seek"?1:5,Dock=DockStyle.Fill,
                AccessibleName=command=="seek"?I18n.Get("Replay position in seconds", "57deaf3ddeb4"):I18n.Get("Volume in %", "1df917a7f14a")};
            value.Value=Math.Clamp(command=="seek"?(decimal)Math.Clamp(active?.PositionSeconds??device.PositionSeconds??0,0,(double)maximum):
                active?.VolumePercent??device.VolumePercent??50,0,maximum);
            ServicesWindow.Row(grid,command=="seek"?I18n.Get("Position (seconds)", "9d9c4e15f871"):I18n.Get("Volume (%)", "a7e103f85285"),value,0);
            var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.DialogResult=DialogResult.OK;grid.Controls.Add(apply,1,1);dialog.AcceptButton=apply;
            if(await SettingsNavigator.Edit(this,dialog)!=DialogResult.OK)return;
            if(command=="seek")seek=(double)value.Value;else volume=(int)value.Value;
        }
        TheaterPlaybackRequest Request()=>new(selected.Name,device.Id,command,browseRevision,Route,
            command=="play"?station?.SourceId:null,command=="play"?station?.Id:null,
            command=="play" && station==null && localMedia==null?title?.Id:null,
            LocalItem:command=="play"?localMedia?.Id:null,Adapter:command=="play" && (localMedia!=null || ProtectedStation)?adapter.Text.Trim():null,
            Receiver:command=="play" && (localMedia!=null || ProtectedStation) && receiver.Visible?receiver.Text.Trim():null,
            MediaRevision:command=="play" && localMedia!=null?mediaSelection?.Revision:null,
            Conversion:command=="play" && localMedia!=null?mediaSelection?.Mode:null,
            OutputProfile:command=="play" && localMedia!=null?mediaSelection?.Profile:null,
            VideoStream:command=="play" && localMedia!=null?mediaSelection?.VideoStream:null,
            AudioStream:command=="play" && localMedia!=null?mediaSelection?.AudioStream:null,
            SubtitleStream:command=="play" && localMedia!=null?mediaSelection?.SubtitleStream:null,
            MaximumHeight:command=="play" && localMedia!=null?mediaSelection?.MaximumHeight??1080:1080,
            Encoder:command=="play" && localMedia!=null?mediaSelection?.Encoder:null,
            StationDelivery:command=="play" && station!=null && station.Network!="KODI"?ProtectedStation?"protected":"receiver":null,
            StreamRoute:command=="play" && ProtectedStation?(streamRoute.SelectedItem as Option)?.Data as string:null,
            StreamHeight:command=="play" && ProtectedStation && (streamHeight.SelectedItem as Option)?.Data is int height?height:1080,
            StreamLanguage:command=="play" && ProtectedStation?(streamLanguage.SelectedItem as Option)?.Data as string:null,
            SeekSeconds:seek,VolumePercent:volume);
        var request=Request();
        var preview=engine.PreviewTheaterPlayback(request);
        if(command=="play" && preview.MediaPlan is {CanPlay:false})
        {
            notice.Text=preview.MediaPlan.Explanation;
            if(!mediaFormatButton.Enabled)return;
            if(!await ConfigureLocalMedia())return;
            request=Request();preview=engine.PreviewTheaterPlayback(request);
            if(preview.MediaPlan?.CanPlay!=true){notice.Text=preview.MediaPlan?.Explanation??I18n.Get("Re-examine the media edition.", "3d21b345d650");return;}
        }
        if(command=="play")
        {
            if(station==null && title==null && localMedia==null)throw new FormatException(I18n.Get("Choose a movie or episode.", "06e42143d680"));
            string explanation=localMedia!=null?("\n\n" + I18n.Get("The app provides exactly this file for the selected home network device.", "39a9eef35e0d")):
                ProtectedStation?"\n\n"+preview.MediaPath+("\n" + I18n.Get("Stop also ends the protected release.", "523fd6b6b426")):
                station!=null && station.Network!="KODI"?
                ("\n\n" + I18n.Get("The device receives the public stream address and charges it itself, and the tunnel connection of MultiTunnelDL is only valid for the laptop.", "2dab11b13be8")):"";
            if(preview.MediaPlan is {} plan)
                explanation="\r\n\r\n"+TheaterMediaOptionsWindow.Describe(plan)+"\r\n"+
                    (plan.Mode=="direct" && !adapter.Visible?I18n.Get("The device receives the image file directly.", "9c2d08feecf9"):
                     plan.Mode=="direct"?I18n.Get("The original file is provided for the selected home network device.", "dc508b793e23"):
                     TheaterMediaPlanning.AirPlayAudioMode(plan.Mode)?plan.Explanation+(" " + I18n.Get("Stop ends the audio session.", "11a2fdaea01f")):
                        I18n.Get("The temporary version shall be removed after the release has ended.", "cadf4899b3bf"));
            if(MessageBox.Show(this,$"„{preview.Title}{I18n.Get("‘ to ‘", "d066d9b979b9")}{device.Name}{I18n.Get("‘ over ‘", "87b60da6dada")}{selected.Name}{I18n.Get("‘Starting?’", "88263f0eaca2")}"+explanation,
                "Playback on another device",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        }
        int operation=revision;
        await engine.SendReviewedTheater(request with{Revision=preview.Revision,Confirm=true},lifetime.Token);
        if(!IsDisposed && revision==operation)
        {
            if(selected.Kind is "dlna" or "cast" or "airplay" or "raop")
            {
                try{await LoadService(device.Id);}
                catch(Exception e) when(e is not OutOfMemoryException)
                {
                    if(!IsDisposed)notice.Text=I18n.Get("Reload the device status please.", "cb78ad5a8cab");
                    return;
                }
            }
            if(!IsDisposed && Current?.Name==selected.Name)notice.Text=(I18n.Get("Order accepted by the service ·", "1232d0c7bc8f") + " ")+device.Name;
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){preparationTimer.Stop();preparationTimer.Dispose();lifetime.Cancel();}
        base.Dispose(disposing);
    }
}
