using MultiTunnelDL.Core;

internal sealed class AndroidAutoStatusWindow:Form
{
    private readonly Engine engine;
    private readonly string id;
    private readonly Label media=new(){Dock=DockStyle.Top,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Current Music Title", "64d596e7da66")};
    private readonly PictureBox cover=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,AccessibleName=I18n.Get("Current Android Auto Album Cover", "5b51192776bd")};
    private readonly Label navigation=new(){Dock=DockStyle.Top,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Current navigation", "9e1588200b02")};
    private readonly ListView turns=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Next driving advice and destinations", "ebf97cc1192d")};
    private readonly ListView calls=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Calling Conditions", "c36467e38137")};
    private readonly Label signal=new(){Dock=DockStyle.Top,AutoSize=true,AccessibleName=I18n.Get("Telephone signal strength", "2090a2be6d2a")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private AndroidAutoNavigationInfo? lastNavigation;
    private AndroidAutoPhoneInfo? lastCalls;
    private string? lastCover;
    private readonly bool showMedia,showNavigation,showCalls;

    internal AndroidAutoStatusWindow(Engine engine,string id,bool media,bool navigation,bool phone)
    {
        this.engine=engine;this.id=id;showMedia=media;showNavigation=navigation;showCalls=phone;
        ServicesWindow.Style(this,"Android Auto · Telefoninformationen",new Size(680,570));
        MinimumSize=new Size(425,320);ShowInTaskbar=false;
        this.media.Text=I18n.Get("Wait for the media status.", "3af1065b879d");this.navigation.Text=I18n.Get("Wait for the navigation channel.", "2b69502c8a60");
        signal.Text=I18n.Get("Wait for the phone status.", "8cd618c33db4");
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Media, navigation and telephone information", "763f579e3cd2")};
        if(media)
        {
            var page=new TabPage(I18n.Get("Music", "8ff931605795"));page.Controls.AddRange([cover,this.media]);tabs.TabPages.Add(page);
        }
        if(navigation)
        {
            var page=new TabPage("Navigation");
            turns.Columns.Add(I18n.Get("Note:", "2e2011d96a41"),160);turns.Columns.Add(I18n.Get("Road/destination", "94ef41929d05"),265);turns.Columns.Add(I18n.Get("Traces / Distance", "f9be43b3ae1e"),230);
            page.Controls.AddRange([turns,this.navigation]);tabs.TabPages.Add(page);
        }
        if(phone)
        {
            var page=new TabPage(I18n.Get("Telephone", "fa6906d76ee9"));
            calls.Columns.Add(I18n.Get("Condition", "630d1a734a83"),245);calls.Columns.Add(I18n.Get("Duration", "668cbe316167"),150);
            page.Controls.AddRange([calls,signal]);tabs.TabPages.Add(page);
        }
        Controls.Add(tabs);
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();DisposeCover();};
        RefreshStatus();
    }
    private void DisposeCover()
    {
        var image=cover.Image;cover.Image=null;image?.Dispose();
    }
    private void RefreshStatus()
    {
        if(IsDisposed)return;
        if(LocalSessionGuard.Covered||LocalUsers.Locked){Close();return;}
        try
        {
            var current=engine.AndroidAutoCurrent();
            if(current.Id!=id||current.State is "ended" or "failed"){Close();return;}
            if(showMedia)RenderMedia(current.MediaInfo);
            if(showNavigation&&!ReferenceEquals(lastNavigation,current.Navigation))
            {lastNavigation=current.Navigation;RenderNavigation(lastNavigation);}
            if(showCalls&&!ReferenceEquals(lastCalls,current.Calls))
            {lastCalls=current.Calls;RenderCalls(lastCalls);}
        }
        catch(Exception error)when(error is IOException or InvalidOperationException or FormatException){Close();}
    }
    private void RenderMedia(AndroidAutoMediaInfo? info)
    {
        string State(string state)=>state switch{"playing"=>I18n.Get("Playback", "033e8fc05dca"),"paused"=>"Pause","stopped"=>"Stopped","error"=>"Wiedergabefehler",_=>I18n.Get("Waiting for the title", "575df9ed64fb")};
        media.Text=info==null?I18n.Get("Wait for the media status.", "3af1065b879d"):string.Join(Environment.NewLine,
            new[]{info.Title,info.Artist,info.Album,info.Source,State(info.State),
                info.PositionSeconds is long seconds?TimeSpan.FromSeconds(seconds).ToString("g"):null,
                info.Shuffle?I18n.Get("Random", "2aaf3b70b742"):null,info.RepeatOne?I18n.Get("Repeat individual titles", "ccead2b1add4"):info.Repeat?I18n.Get("Retry", "e0ef009b5456"):null}.OfType<string>());
        if(lastCover==info?.CoverHash)return;
        DisposeCover();lastCover=info?.CoverHash;
        if(lastCover==null)return;
        try
        {
            var result=engine.AndroidAutoCurrentArtwork(new(id,lastCover,true));
            if(result.Data==null)return;
            using var stream=new MemoryStream(Convert.FromBase64String(result.Data),false);
            using var original=Image.FromStream(stream,false,true);
            cover.Image=Artwork.Fit(original,1200,1200);
        }
        catch(Exception error)when(error is IOException or ArgumentException or FormatException or System.Runtime.InteropServices.ExternalException)
        {lastCover=null;DisposeCover();}
    }
    private static string Maneuver(AndroidAutoTurn turn)
    {
        if(turn.LegacyEvent is int legacy)
        {
            string side=turn.LegacySide switch{1=>" links",2=>" rechts",_=>""};
            return (legacy switch{1=>I18n.Get("Starting with the", "c412d8a64d99"),2=>I18n.Get("Change of road", "539f6bf5d8da"),3=>I18n.Get("Turning easily", "fe6714a3b5ff"),4=>I18n.Get("Turning", "c7db0343cc6f"),5=>I18n.Get("Turn sharply", "66ddabdedcfb"),6=>I18n.Get("Turning", "00686a619441"),
                7=>I18n.Get("Approach", "c345cb817b54"),8=>I18n.Get("Exit", "3f1a643e0c7b"),9=>I18n.Get("Fork", "e8fdfbecdb3f"),10=>I18n.Get("Threadings", "bc3002ac8a41"),11=>I18n.Get("Roundabout", "f7a927c278ba"),12=>I18n.Get("Roundabouts abandoned", "6d90c644d155"),
                13=>I18n.Get("Roundabout", "f7a927c278ba"),14=>I18n.Get("Straight line", "a24f9fd0aabb"),16=>I18n.Get("Ferry", "7c9fefabac20"),17=>I18n.Get("Train ferry", "0a0080a31337"),19=>I18n.Get("Destination", "f487ce396018"),_=>"Fahrhinweis"})+side;
        }
        return turn.Maneuver switch
        {
            1=>I18n.Get("Starting with the", "c412d8a64d99"),2=>I18n.Get("Change of road", "539f6bf5d8da"),3 or 5=>I18n.Get("Slightly left", "ddb477dd98e4"),4 or 6=>I18n.Get("Slightly on the right", "811a5f531917"),7=>"Links",8=>I18n.Get("Legal form", "00e9e566412c"),
            9=>I18n.Get("Sharp left", "33aba1312152"),10=>I18n.Get("Sharp right", "08dd6b6ca3f4"),11=>I18n.Get("Turning left to right", "496db42f298d"),12=>I18n.Get("Turning the Right", "cae7c75a4063"),13 or 15 or 17 or 19=>I18n.Get("Driveway to the left", "5433c6e9e900"),
            14 or 16 or 18 or 20=>I18n.Get("Approach to the right", "2acdb46ebb91"),21 or 23=>I18n.Get("Exit on the left", "06d7626075f9"),22 or 24=>I18n.Get("Exit on the right", "6cda7ac083a5"),25=>I18n.Get("Fork on left", "e164654b2b3e"),
            26=>I18n.Get("Fork on the right", "fafdad7b43fc"),27=>I18n.Get("Threading on the left", "c91fad829649"),28=>I18n.Get("Adjustment of the right", "d444986cdaa6"),29=>I18n.Get("Threadings", "bc3002ac8a41"),
            >=30 and <=35 or >=43 and <=46=>I18n.Get("Roundabout", "f7a927c278ba"),36=>I18n.Get("Straight line", "a24f9fd0aabb"),37 or 47 or 48=>I18n.Get("Ferry", "7c9fefabac20"),38 or 49 or 50=>I18n.Get("Train ferry", "0a0080a31337"),
            >=39 and <=42=>I18n.Get("Destination", "f487ce396018"),_=>"Fahrhinweis"
        };
    }
    private static string Lanes(AndroidAutoLane[] lanes)=>string.Join(" | ",lanes.Select(lane=>string.Join("/",lane.Directions.Select(direction=>
        (direction.Recommended?"✓ ":"")+(direction.Shape switch{1=>"↑",2 or 4 or 6=>"←",3 or 5 or 7=>"→",8=>"↶",9=>"↷",_=>"?"})))));
    private static string Distance(AndroidAutoDistance? distance)
    {
        if(distance==null)return "";
        string unit=distance.Unit switch{1=>"m",2 or 3=>"km",4 or 5=>"mi",6=>"ft",7=>"yd",_=>""};
        string value=distance.Display is {Length:>0} display?display+(unit.Length>0&&!display.Contains(unit,StringComparison.OrdinalIgnoreCase)?" "+unit:""):
            distance.Meters is long meters?meters.ToString("N0")+" m":"";
        return string.Join(" · ",new[]{value,distance.Seconds is long seconds?TimeSpan.FromSeconds(seconds).ToString("g"):null}.Where(text=>!string.IsNullOrEmpty(text)));
    }
    private void RenderNavigation(AndroidAutoNavigationInfo? info)
    {
        navigation.Text=info==null?I18n.Get("Wait for the navigation channel.", "2b69502c8a60"):string.Join(" · ",new[]{
            info.State switch{"active"=>I18n.Get("Navigation active", "e48daf1f0a3e"),"rerouting"=>I18n.Get("Route is recalculated", "657a69972901"),"inactive"=>I18n.Get("No active route", "2ce77d55fbe8"),_=>I18n.Get("Waiting for navigation", "04a9b16d9c43")},
            info.Road,Distance(info.NextDistance)}.Where(value=>!string.IsNullOrEmpty(value)));
        turns.BeginUpdate();
        try
        {
            turns.Items.Clear();if(info==null)return;
            foreach(var turn in info.Turns??[])
            {
                string instruction=turn.Instruction??string.Join(" / ",turn.Roads);
                string maneuver=Maneuver(turn)+(turn.ExitNumber is >0?$" · Exit {turn.ExitNumber}":"");
                turns.Items.Add(new ListViewItem([maneuver,instruction,Lanes(turn.Lanes)]));
            }
            foreach(var target in info.Destinations??[])
            {
                string extra=Distance(target.Distance)+(target.Eta==null?"":" · "+target.Eta);
                if(target.Chargers.HasValue)extra+=$" · {target.Available??0}/{target.Chargers} {I18n.Get("Charging points", "706c82f478d1")}"+(target.PowerKw.HasValue?$" · {target.PowerKw} kW":"");
                turns.Items.Add(new ListViewItem([I18n.Get("Destination", "f487ce396018"),target.Address??"",extra]));
            }
        }
        finally{turns.EndUpdate();}
    }
    private void RenderCalls(AndroidAutoPhoneInfo? info)
    {
        signal.Text=info?.SignalStrength is int strength?(I18n.Get("Signal value of the phone", "54e81b9b1126") + " ")+strength:I18n.Get("The phone does not report signal strength.", "d9adc92cb42c");
        calls.BeginUpdate();
        try
        {
            calls.Items.Clear();
            foreach(var call in info?.Calls??[])
                calls.Items.Add(new ListViewItem([call.State switch{"active"=>I18n.Get("Active Call", "ac1ae5ec088c"),"hold"=>I18n.Get("Waiting", "6a61e4e02dfb"),"incoming"=>I18n.Get("Incoming call", "65ceba194115"),
                    "conference"=>I18n.Get("Conference", "90ea93e935b2"),"muted"=>I18n.Get("Silent", "d9b25d566f67"),"inactive"=>"Inactive",_=>"Unknown"},TimeSpan.FromSeconds(call.Seconds).ToString("g")]));
        }
        finally{calls.EndUpdate();}
    }
}
