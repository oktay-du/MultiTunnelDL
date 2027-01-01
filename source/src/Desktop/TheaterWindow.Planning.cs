using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private void SetAutoUpdate()
    {
        if(CurrentSource() is not {} item || !item.Enabled || item.Local)
            throw new FormatException(I18n.Get("First select an active online source.", "f924e764964b"));
        using var form=new Form();
        ServicesWindow.Style(form,(I18n.Get("Update ·", "4bcbc9e17b38") + " ")+item.Name,new Size(640,320));
        var grid=ServicesWindow.Grid(form,6);
        var intervals=Picker("Ladeintervall",241,I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Every 6 hours", "86c10e5680cd"),I18n.Get("Every 12 hours", "c5df8f22a02f"),I18n.Get("Daily", "39d3b69ffd2d"),I18n.Get("Every 2 days", "24a6298ad909"));
        var current=TvLibrary.UpdatePolicy(item.Id);
        int[] values=[0,6,12,24,48];
        intervals.SelectedIndex=Math.Max(0,Array.IndexOf(values,current?.Hours??0));
        var startup=new CheckBox{Text=I18n.Get("Loading at the start of the queue", "76f5714c4c5b"),Checked=current?.OnStartup??false,AutoSize=true};
        var metered=new CheckBox{Text=I18n.Get("Automatic call-ups pause when the connection is clocked", "8ae13b38773a"),Checked=current?.PauseMetered??true,AutoSize=true};
        var cache=new NumericUpDown{Minimum=8,Maximum=128,Value=Math.Clamp(current?.MaximumCacheMiB??128,8,128),Width=100,
            AccessibleName=I18n.Get("Maximum storage in MiB per source", "22152123aa06")};
        ServicesWindow.Row(grid,I18n.Get("This list shall:", "4512045cd364"),intervals,0);
        var path=new Label{UseMnemonic=false,Text=route.Text,AutoEllipsis=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
        ServicesWindow.Row(grid,I18n.Get("Tunnels when stored", "e0528e34fc15"),path,1);
        ServicesWindow.Row(grid,I18n.Get("At start", "c4eb1cbc482e"),startup,2);
        ServicesWindow.Row(grid,I18n.Get("Clocked connection", "540fdcfda24d"),metered,3);
        ServicesWindow.Row(grid,I18n.Get("Storage Limit (MiB)", "e1b394356e72"),cache,4);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(form,grid,save,5);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        int hours=values[intervals.SelectedIndex];
        TvLibrary.ChangeUpdate(item.Id,hours==0 && !startup.Checked?"":Route(),hours,startup.Checked,metered.Checked,(int)cache.Value);
        Tell(hours==0 && !startup.Checked?I18n.Get("Automatic update is off.", "0461690d89bb"):
            $"{item.Name} · {(hours==0?I18n.Get("Start-up", "80d032e907df"):startup.Checked?$"At startup and every {hours} hours":$"Every {hours} hours")} {I18n.Get("Updated via the selected tunnel.", "e6ebe66d9b2c")}");
    }
    private void CreateRule(TvStation? station,string seed,Form owner,TvRecordingRule? editing=null)
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,editing==null?I18n.Get("Automatically record", "57025a2ed6df"):I18n.Get("Processing of recording rules", "f804af5d9ff7"),new Size(710,650));
        var grid=ServicesWindow.Grid(dialog,25);
        grid.AutoScroll=true;
        grid.RowStyles[22].Height=67;
        var kind=Picker(I18n.Get("reconciliation with", "63f64ffca164"),315,I18n.Get("Consignment or series", "925e3d25cdb5"),I18n.Get("Person or artist", "0eb9fb47e172"),I18n.Get("Song on the radio program", "435253d5ea0d"),I18n.Get("Search terms", "257f816a4957"),I18n.Get("Category", "52f2a87a419c"));
        var term=SearchBox(I18n.Get("Specification from the EPG", "747e48346c32"),355);term.MaxLength=180;term.Text=seed;
        var target=Picker(I18n.Get("Transmitter area", "e1ed66c18a5f"),350);
        if(station!=null && (station.LocalTuner || station.Network is "HTTP" or "HTTPS"))target.Items.Add(new Choice(station.Id,station.Name));
        target.Items.Add(new Choice("",I18n.Get("All Favorites", "1bf8f9ab6c40")));
        target.Items.Add(new Choice("scope:all",I18n.Get("All active transmitters", "d2e5cbf5b0ee")));
        target.Items.Add(new Choice("scope:sources",I18n.Get("Selected channel lists", "7915585a9676")));
        target.SelectedIndex=0;
        string[] selectedSources=editing?.SourceIds??[];
        var sourceActions=Bar();
        var chooseSources=ActionButton(sourceActions,I18n.Get("Select the list of stations …", "08f90b6765ad"),()=>{
            using var selector=new Form();ServicesWindow.Style(selector,I18n.Get("Recording rule station lists", "2edc6fca425f"),new Size(690,450));
            var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Selected channel lists", "7915585a9676")};
            foreach(var source in TvLibrary.Sources().Where(x=>x.Kind!="EPG"&&(x.Enabled||selectedSources.Contains(x.Id))))
                list.Items.Add(new Choice(source.Id,source.Name+(source.Enabled?"":(" " + I18n.Get("· Deactivated", "00dc2ae54942")))),selectedSources.Contains(source.Id));
            var actions=Bar(DockStyle.Bottom);
            selector.AcceptButton=ActionButton(actions,I18n.Get("Apply", "936378b371b9"),()=>selector.DialogResult=DialogResult.OK,true);
            selector.CancelButton=ActionButton(actions,I18n.Get("Cancel", "f7ff1178af20"),()=>selector.Close());
            selector.Controls.AddRange([list,actions]);
            if(selector.ShowDialog(dialog)!=DialogResult.OK)return;
            selectedSources=list.CheckedItems.OfType<Choice>().Select(x=>x.Id).ToArray();
            sourceActions.AccessibleDescription=$"{selectedSources.Length} {I18n.Get("Sender lists selected", "c08297475be5")}";
        });
        var sourceCount=new Label{Text=$"{selectedSources.Length} {I18n.Get("Selected", "a5534a65429f")}",AutoSize=true};
        sourceActions.Controls.Add(sourceCount);
        chooseSources.Click+=(_,_)=>sourceCount.Text=$"{selectedSources.Length} {I18n.Get("Selected", "a5534a65429f")}";
        var before=new NumericUpDown{Minimum=0,Maximum=30,Width=98,AccessibleName=I18n.Get("Preliminary action in minutes", "c2acaa368ab5")};
        var after=new NumericUpDown{Minimum=0,Maximum=60,Width=98,AccessibleName=I18n.Get("After-run in minutes", "e594f7ecded7")};
        var repeats=new CheckBox{Checked=true,AutoSize=true,Text=I18n.Get("omit labelled repetitions", "e37054edb84a")};
        var languages=SearchBox(I18n.Get("e.g. de, en, tr · empty = all", "7c47af2b10e4"),350);
        languages.MaxLength=80;
        var weekday=Picker(I18n.Get("Weekday", "e5f35f54c54b"),200,I18n.Get("All days", "82258cb5ff65"),I18n.Get("Monday", "b703fc6aeb9c"),I18n.Get("Tuesday", "c2e102ca1f11"),I18n.Get("Wednesday", "76c93ad154a5"),I18n.Get("Thursday", "b15c4daa80ba"),I18n.Get("Friday", "5815ddf1ffb1"),I18n.Get("Saturday", "7c22aad82322"),I18n.Get("Sunday", "a5984592501e"));
        var season=new NumericUpDown{Minimum=0,Maximum=99999,Width=80,AccessibleName=I18n.Get("Season · 0 for all", "f00b4660fdac")};
        var episode=new NumericUpDown{Minimum=0,Maximum=99999,Width=80,AccessibleName=I18n.Get("Follow · 0 for all", "a082e8f0625a")};
        var episodes=Bar();
        episodes.Controls.AddRange([new Label{Text=I18n.Get("Stage", "dba54607da58"),AutoSize=true},season,new Label{Text=I18n.Get("Episode", "a742ba3865c8"),AutoSize=true},episode,
            new Label{Text=I18n.Get("0 = all", "56c499b4eb19"),AutoSize=true}]);
        var priority=new NumericUpDown{Minimum=0,Maximum=9,Value=5,Width=80,AccessibleName=I18n.Get("Priority · 9 is the highest", "46c698ac91dc")};
        var duplicates=new CheckBox{Checked=true,AutoSize=true,Text=I18n.Get("omit already existing suitable versions", "26f2de8b4f3c")};
        var alternative=new CheckBox{AutoSize=true,Text=I18n.Get("In the event of recording errors, other suitable transmitters attempt to", "9fd21230e51b")};
        var resumeInterrupted=new CheckBox{AutoSize=true,Text=I18n.Get("Continue as a further receiving part after interruption", "34aa3ef443af")};
        var includeLocal=new CheckBox{AutoSize=true,Text=I18n.Get("Also use explicitly set up home network tuners", "ca874c22d3bb"),
            Checked=editing?.AllowLocalTuners??false};
        bool FixedStation()=>station!=null&&(target.SelectedItem as Choice)?.Id==station.Id;
        var maximum=new NumericUpDown{Minimum=0,Maximum=1000000,Width=116,ThousandsSeparator=true,
            AccessibleName=I18n.Get("Memory limit in MiB · 0 unlimited", "40738441e23e")};
        var retention=new NumericUpDown{Minimum=0,Maximum=3650,Width=116,
            AccessibleName=I18n.Get("Storage in days · 0 unlimited", "c7544d5d8e25")};
        var audio=Picker(I18n.Get("Sound version according to EPG", "c2d54048e179"),315,I18n.Get("All clay versions", "7e44d01c12cb"),I18n.Get("Original language", "b8dce900aebd"),I18n.Get("Synchronised version/other language", "70f04a752d8b"));
        audio.SelectedIndex=0;
        var captions=new CheckBox{Text=I18n.Get("EPG reports subtitles", "ca2627ec003e"),AutoSize=true};
        var captionLanguage=SearchBox(I18n.Get("e.g. de, tr or en", "883f54a18d12"),210);
        var accessibility=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        var audioDescription=new CheckBox{Text=I18n.Get("Audio description", "a91beb2910d6"),AutoSize=true};
        var hearing=new CheckBox{Text=I18n.Get("Hearing impaired frame", "301ef0916a18"),AutoSize=true};
        accessibility.Controls.AddRange([audioDescription,hearing]);
        var routeChoice=Picker(I18n.Get("Fixed tunnel of the reception rule", "9f456c377aa1"),315);
        routeChoice.Items.AddRange(route.Items.Cast<object>().ToArray());
        routeChoice.Items.Add(new Choice(TunerConfig.Route,I18n.Get("Home network tuner only", "9f530fa97514")));
        string? wantedRoute=editing?.Route??(station?.LocalTuner==true?TunerConfig.Route:(route.SelectedItem as Choice)?.Id);
        int routeIndex=routeChoice.Items.Cast<Choice>().ToList().FindIndex(c=>c.Id==wantedRoute);
        if(routeIndex<0 && !string.IsNullOrEmpty(wantedRoute))
        {
            routeIndex=routeChoice.Items.Count;
            routeChoice.Items.Add(new Choice(wantedRoute,I18n.Get("Saved tunnels · not available", "ee17bfe20a91")));
        }
        routeChoice.SelectedIndex=Math.Max(0,routeIndex);
        void ScopeControls()
        {
            alternative.Enabled=!FixedStation();
            includeLocal.Enabled=!FixedStation()&&(routeChoice.SelectedItem as Choice)?.Id!=TunerConfig.Route;
            chooseSources.Enabled=(target.SelectedItem as Choice)?.Id=="scope:sources";
        }
        target.SelectedIndexChanged+=(_,_)=>ScopeControls();
        routeChoice.SelectedIndexChanged+=(_,_)=>ScopeControls();
        if(editing!=null)
        {
            kind.SelectedIndex=editing.Match switch{"person"=>1,"song"=>2,"keyword"=>3,"category"=>4,_=>0};
            string targetId=editing.Station??(editing.Scope switch{"all"=>"scope:all","sources"=>"scope:sources",_=>""});
            target.SelectedIndex=target.Items.Cast<Choice>().ToList().FindIndex(c=>c.Id==targetId);
            before.Value=Math.Clamp(editing.Before,0,30);after.Value=Math.Clamp(editing.After,0,60);
            repeats.Checked=editing.SkipRepeat;languages.Text=string.Join(", ",editing.Languages??[]);
            weekday.SelectedIndex=editing.Weekday is DayOfWeek day?day==DayOfWeek.Sunday?7:(int)day:0;
            season.Value=Math.Clamp(editing.Season??0,0,99999);episode.Value=Math.Clamp(editing.Episode??0,0,99999);
            priority.Value=Math.Clamp(editing.Priority,0,9);duplicates.Checked=editing.SkipExisting;
            alternative.Checked=editing.TryAlternativeOnFailure;
            resumeInterrupted.Checked=editing.ContinueAfterInterruption;
            maximum.Value=Math.Clamp(editing.MaximumMiB,0,1000000);retention.Value=Math.Clamp(editing.RetentionDays,0,3650);
            audio.SelectedIndex=editing.AudioMode switch{"original"=>1,"different"=>2,_=>0};
            captions.Checked=editing.RequireSubtitles;captionLanguage.Text=editing.SubtitleLanguage??"";
            audioDescription.Checked=editing.RequireAudioDescription;hearing.Checked=editing.RequireHearingImpaired;
        }
        ScopeControls();
        ServicesWindow.Row(grid,I18n.Get("Search for", "1dd23b37428a"),kind,0);ServicesWindow.Row(grid,I18n.Get("Exact name", "e902ca448bb8"),term,1);
        ServicesWindow.Row(grid,I18n.Get("Channel", "c299f9b85cb2"),target,2);ServicesWindow.Row(grid,I18n.Get("Preliminary action in minutes", "c2acaa368ab5"),before,3);
        ServicesWindow.Row(grid,I18n.Get("After-run in minutes", "e594f7ecded7"),after,4);ServicesWindow.Row(grid,I18n.Get("Repetitions", "b93838e6408f"),repeats,5);
        ServicesWindow.Row(grid,I18n.Get("Fixed tunnel", "e1dd23a37c37"),routeChoice,6);
        ServicesWindow.Row(grid,I18n.Get("Languages according to EPG", "49bbf5710241"),languages,7);
        ServicesWindow.Row(grid,I18n.Get("Weekday", "e5f35f54c54b"),weekday,8);
        ServicesWindow.Row(grid,I18n.Get("Season / Episode", "7c37b8725b0d"),episodes,9);
        ServicesWindow.Row(grid,I18n.Get("Priority (0–9)", "da59ee5d81d0"),priority,10);
        ServicesWindow.Row(grid,I18n.Get("Existing recordings", "69131eafcefd"),duplicates,11);
        ServicesWindow.Row(grid,I18n.Get("Storage Limit (MiB)", "e1b394356e72"),maximum,12);
        ServicesWindow.Row(grid,I18n.Get("Storage (days)", "e374658c4e3f"),retention,13);
        ServicesWindow.Row(grid,I18n.Get("Tone-capture", "388463063dbb"),audio,14);
        ServicesWindow.Row(grid,I18n.Get("Subtitles according to EPG", "6a3f13bb789c"),captions,15);
        ServicesWindow.Row(grid,"Untertitelsprache",captionLanguage,16);
        ServicesWindow.Row(grid,I18n.Get("Accessibility according to EPG", "1937ecacc041"),accessibility,17);
        ServicesWindow.Row(grid,"Ersatzaufnahme",alternative,18);
        ServicesWindow.Row(grid,I18n.Get("Continuation", "b32de9077b15"),resumeInterrupted,19);
        ServicesWindow.Row(grid,"Senderlisten",sourceActions,20);
        ServicesWindow.Row(grid,I18n.Get("Home network reception", "c6626ea44bc3"),includeLocal,21);
        var hint=new Label{Dock=DockStyle.Fill,UseMnemonic=false};
        void Explain()
        {
            hint.Text=kind.SelectedIndex==0?
                I18n.Get("The EPG title must fit exactly. Schedule appointments for the next seven days if the queue is running, and filter subtitles and audio descriptions according to the EPG specifications.", "a0e6902a8246"):
                kind.SelectedIndex==3?I18n.Get("All search terms separated by spaces must appear in title or program details.", "53667025ef01"):
                I18n.Get("Only with appropriate information in the program guide. The entire program entry is recorded.", "3ecd18ecbc87");
        }
        Explain();
        kind.SelectedIndexChanged+=(_,_)=>Explain();
        grid.Controls.Add(hint,0,22);grid.SetColumnSpan(hint,2);
        TvRecordingRule Draft()
        {
            var channel=FixedStation()?station:null;
            string scope=(target.SelectedItem as Choice)?.Id switch{"scope:all"=>"all","scope:sources"=>"sources",_=>"favorites"};
            string id=(routeChoice.SelectedItem as Choice)?.Id??"";
            var draft=TvLibrary.DraftRule(kind.SelectedIndex switch{1=>"person",2=>"song",3=>"keyword",4=>"category",_=>"title"},term.Text,channel,id,
                (int)before.Value,(int)after.Value,repeats.Checked,languages.Text,
                weekday.SelectedIndex==0?null:(DayOfWeek?)(weekday.SelectedIndex%7),
                season.Value==0?null:(int?)season.Value,episode.Value==0?null:(int?)episode.Value,(int)priority.Value,
                duplicates.Checked,(int)maximum.Value,(int)retention.Value,
                audio.SelectedIndex switch{1=>"original",2=>"different",_=>""},captions.Checked,captionLanguage.Text,
                audioDescription.Checked,hearing.Checked,alternative.Enabled && alternative.Checked,resumeInterrupted.Checked,
                scope,scope=="sources"?selectedSources:null,includeLocal.Enabled&&includeLocal.Checked);
            return editing==null?draft:draft with{Id=editing.Id,Enabled=editing.Enabled};
        }
        var preview=Bar();
        AsyncButton(preview,I18n.Get("Check the hits of the next 7 days", "239c08e68b8a"),()=>ShowRulePreview(Draft(),dialog));
        grid.Controls.Add(preview,1,23);
        var save=MainWindow.Button(editing==null?I18n.Get("Turn on rule", "d79f84df4255"):I18n.Get("Save changes", "6c86b99088d0"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,save,24);
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return;
        TvLibrary.SaveRule(Draft(),editing);
        try{engine.RequestRecordingPlan();Tell(I18n.Get("Rule stored. Matching shipments are scheduled in downloads.", "c4ad4c66a948"));}
        catch(FormatException){Tell(I18n.Get("Planning begins with the queue running.", "d6e76d82372d"));}
    }

    private async Task ShowRulePreview(TvRecordingRule rule,Form owner)
    {
        var hits=await Task.Run(()=>engine.ReviewBroadcastRule(rule,lifetime.Token),lifetime.Token);
        if(owner.IsDisposed || IsDisposed)return;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Expected recordings", "9a0a992d2e64"),new Size(880,430));
        var list=Table(I18n.Get("Appropriate program information", "13eecdb45c31"),("Aufnahmebeginn",155),(I18n.Get("Channel", "c299f9b85cb2"),170),(I18n.Get("Program", "3bd0d3a22e4a"),265),("Language",100),(I18n.Get("End", "2ddcd606c872"),95),(I18n.Get("Decision", "84b5bbbb43d1"),420),("Route",175));
        foreach(var hit in hits)
        {
            var p=hit.Airing.Show;
            list.Items.Add(new ListViewItem(new[]{hit.Start.LocalDateTime.ToString("g"),hit.Airing.Station.Name,p.Caption,
                hit.Track??p.Language??hit.Airing.Station.Language,(p.EndEstimated?"≈ ":"")+hit.End.LocalDateTime.ToString("t"),hit.Reason,
                hit.Route==TunerConfig.Route?I18n.Get("Home tuner", "3089b354e94b"):route.Items.OfType<Choice>().FirstOrDefault(x=>x.Id==hit.Route)?.Caption??"–"}));
        }
        var bottom=Bar(DockStyle.Bottom);
        dialog.CancelButton=ActionButton(bottom,I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());
        var note=new Label{Dock=DockStyle.Top,Height=46,Text=hits.Length==0?I18n.Get("No matching entries in the saved program guide.", "6ae585ea0e3a"):
            $"{hits.Length} {I18n.Get("suitable entries according to local EPG ·", "621eb7f2836e")} {hits.Count(x=>x.Eligible)} {I18n.Get("Reception is checked only at start.", "647f10b0ec45")}"};
        dialog.Controls.AddRange([list,bottom,note]);dialog.ShowDialog(owner);
    }

    private void ManageRules()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Reception rules", "bfac998f6577"),new Size(980,492));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;dialog.MinimumSize=new Size(720,360);
        dialog.BackColor=canvas;dialog.ForeColor=ink;dialog.Padding=new Padding(9);
        var list=Table(I18n.Get("Activated and paused rules", "70cc07ec5688"),("Status",86),(I18n.Get("Search term", "aaf6d58fe799"),194),(I18n.Get("Field", "1dbe99d0e423"),99),(I18n.Get("Channel", "c299f9b85cb2"),142),
            (I18n.Get("Forward/afterfeed", "e7f3a39c10b0"),135),("Language",95),(I18n.Get("Priority", "787e02f4cc65"),74),(I18n.Get("Storage", "4a6d2dcf3b9c"),92),(I18n.Get("Storage", "dc638eb05ad9"),107),
            ("Ersatzaufnahme",115),("Tunnel",185));
        var footer=Bar(DockStyle.Bottom);
        var label=new Label{Dock=DockStyle.Bottom,Height=64,UseMnemonic=false};
        var top=new Label{Dock=DockStyle.Top,Height=62,UseMnemonic=false,
            Text=I18n.Get("Rules schedule a maximum of 32 open recordings in advance. The app must run at the broadcast date. Pause or remove a rule leaves existing jobs in \"downloads\".", "ad3737e7a5cc")};
        dialog.Controls.AddRange([list,label,footer,top]);
        TvRecordingRule? Selected()=>list.SelectedItems.Count==0?null:list.SelectedItems[0].Tag as TvRecordingRule;
        void Report()
        {
            var log=engine.RecordingStatus();
            label.Text=log.Time==null?I18n.Get("The first planning run is pending.", "4ee05b36d50d"):
                $"{log.Time.Value.LocalDateTime:g} · {log.Added} {I18n.Get("Newly planned ·", "557d59a1aa38")} {log.Rescheduled} {I18n.Get("Dates adjusted ·", "77d7751ca2be")} {log.Skipped} {I18n.Get("skipped ·", "f131cd8a8735")} {log.Updated} {I18n.Get("Lists updated ·", "5ea34cdc78f0")} {log.Failures} Error\n{log.Note}";
        }
        void Render(string? keep=null)
        {
            list.Items.Clear();
            foreach(var rule in TvLibrary.Rules())
            {
                var tunnel=rule.Route==TunerConfig.Route?I18n.Get("Home tuner", "3089b354e94b"):
                    route.Items.OfType<Choice>().FirstOrDefault(x=>x.Id==rule.Route)?.Caption;
                var row=new ListViewItem(new[]{rule.Enabled?"Active":"Paused",rule.Phrase,rule.Match switch{
                    "person"=>"Person","song"=>"Lied","keyword"=>I18n.Get("Search terms", "257f816a4957"),"category"=>I18n.Get("Category", "52f2a87a419c"),_=>I18n.Get("Title", "abcafc82daaf")},rule.StationName,
                    $"{rule.Before} / {rule.After} Min.",rule.Languages is {Length:>0}?string.Join(", ",rule.Languages):I18n.Get("All", "3801a35c5182"),
                    rule.Priority.ToString(),rule.MaximumMiB==0?I18n.Get("Unlimited", "30cc38a98a34"):rule.MaximumMiB+" MiB",
                    rule.RetentionDays==0?I18n.Get("Unlimited", "30cc38a98a34"):rule.RetentionDays+(" " + I18n.Get("Days", "6770c319ff7b")),rule.TryAlternativeOnFailure?"Active":I18n.Get("Off", "f0ce94502ed9"),
                    (tunnel??I18n.Get("Not available", "5db96a2a9332"))+(rule.AllowLocalTuners?(" " + I18n.Get("· Home network", "90cc84136288")):"")}){Tag=rule};
                list.Items.Add(row);if(rule.Id==keep)row.Selected=true;
            }
            if(list.SelectedItems.Count==0 && list.Items.Count!=0)list.Items[0].Selected=true;
            Report();
        }
        ActionButton(footer,I18n.Get("Add …", "cb286ffb32e4"),()=>{
            var show=schedule.SelectedItems.Count==0?null:schedule.SelectedItems[0].Tag as TvProgramme;
            CreateRule(Chosen,show?.Title??"",dialog);Render();
        },true);
        ActionButton(footer,I18n.Get("Edit …", "92b34c61f484"),()=>{
            if(Selected() is not {} r)return;
            var channel=r.Station==null?null:stations.FirstOrDefault(s=>s.Id==r.Station);
            if(r.Station!=null && channel==null)
                throw new FormatException(I18n.Get("Re-activate the rule's sender list first.", "da5e9b72a334"));
            CreateRule(channel,r.Phrase,dialog,r);Render(r.Id);
        });
        ActionButton(footer,I18n.Get("Pause / Continue", "7257acfa40d0"),()=>{
            if(Selected() is not {} r)return;
            TvLibrary.ChangeRule(r.Id,!r.Enabled);Render(r.Id);
        });
        AsyncButton(footer,I18n.Get("Checking for hits", "477f05573df1"),async ()=>{
            if(Selected() is {} r)await ShowRulePreview(r,dialog);
        });
        ActionButton(footer,I18n.Get("Remove …", "ffcb437988b3"),()=>{
            if(Selected() is not {} r || MessageBox.Show(dialog,I18n.Get("Rule for ‘", "69dffbc5654f")+r.Phrase+I18n.Get("‘Remove?’", "33d13a5c66d8"),
                "Remove the rule",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            TvLibrary.ChangeRule(r.Id,null);Render();
        });
        ActionButton(footer,I18n.Get("Planning now", "d32271f6f569"),()=>{
            engine.RequestRecordingPlan();
            label.Text=I18n.Get("Rules are compared with the program guide …", "719a487f6f69");
        });
        var done=ActionButton(footer,I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());dialog.CancelButton=done;
        using var timer=new System.Windows.Forms.Timer{Interval=2000};
        timer.Tick+=(_,_)=>Report();timer.Start();
        Render();dialog.ShowDialog(this);
    }

    private void ManageRecordings()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Recordings", "e80dd0e998f2"),new Size(1050,530));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=Table(I18n.Get("Planned and saved recordings", "f19792313525"),("Status",116),(I18n.Get("Title", "abcafc82daaf"),250),("Start",145),(I18n.Get("End", "2ddcd606c872"),145),
            (I18n.Get("Reception of / until", "493b9b5252ee"),230),(I18n.Get("Data", "43bf4ac31f53"),95),(I18n.Get("RTP gaps", "120a7471c520"),87),(I18n.Get("File verification", "e28eaa62ed18"),180),(I18n.Get("Desired traces", "390bc42ae230"),175));
        list.ShowItemToolTips=true;
        var bottom=Bar(DockStyle.Bottom);
        var message=new Label{Dock=DockStyle.Bottom,Height=43,UseMnemonic=false};
        BroadcastTaskView? Selected()=>list.SelectedItems.Count==0?null:list.SelectedItems[0].Tag as BroadcastTaskView;
        void Render()
        {
            string? id=Selected()?.Id;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach(var entry in engine.BroadcastTasks())
                {
                    string status=entry.RadioClip?"Radioausschnitt":entry.PartialSaved || entry.Status=="Finished" && entry.IncompleteProgramme?
                        "Teilaufnahme":entry.Status=="Finished" &&
                        entry.RetentionUntil<=DateTimeOffset.UtcNow?I18n.Get("Retention due", "e7394f1724af"):entry.Status;
                    string capture=entry.CapturedFrom is {} from?from.LocalDateTime.ToString("g")+
                        " – "+(entry.CapturedUntil?.LocalDateTime.ToString("t")??"…"):"–";
                    var row=new ListViewItem(new[]{status,entry.Title,entry.Start.LocalDateTime.ToString("g"),
                        entry.End.LocalDateTime.ToString("g"),capture,Measure(entry.Bytes),
                        entry.LocalTuner?entry.PacketGaps.ToString():"–",entry.Verification?.Status switch
                        {
                            "tracks-duration"=>I18n.Get("Traces and duration", "a5a4e5e7f476"),
                            "tracks"=>I18n.Get("Traces read", "a8028690229a"),
                            "header"=>I18n.Get("File format detected", "97080ad3fff1"),
                            _=>"–"
                        },!entry.ExpectedFeatures?"–":entry.ExpectedFeaturesVerified switch
                        {
                            true=>I18n.Get("Confirmed", "61794f0a3e3a"),false=>I18n.Get("Absence/unaccounted", "0790c82ff447"),_=>entry.Status=="Finished"?I18n.Get("Not tested", "162ded8fda65"):I18n.Get("Pending test", "92b279ff7346")
                        }}){Tag=entry};
                    if(entry.Verification is {} verification)
                        row.ToolTipText=string.Join(" · ",new[]{
                            verification.VideoTracks==null?null:verification.VideoTracks+" Bildspur(en)",
                            verification.AudioTracks==null?null:verification.AudioTracks+(" " + I18n.Get("Soundtrack(s)", "7b9e18cfac71")),
                            verification.AudioLanguages is {Length:>0}?string.Join(", ",verification.AudioLanguages):null,
                            verification.SubtitleTracks==null?null:verification.SubtitleTracks+" Untertitelspur(en)",
                            verification.SubtitleLanguages is {Length:>0}?string.Join(", ",verification.SubtitleLanguages):null,
                            verification.SelectionVerified==true?I18n.Get("Track selection confirmed", "6ed5ed3507d8"):null,
                            verification.SelectedProgramme is int programme?(I18n.Get("DVB programme", "e6256085e4d1") + " ")+programme:null,
                            verification.SourceVideoPid is int videoPid?(I18n.Get("PID image", "899578eceec6") + " ")+videoPid:null,
                            verification.SourceAudioPids is {Length:>0} audioPids?"Ton-PIDs "+string.Join(", ",audioPids):null,
                            verification.SourceSubtitlePids is {Length:>0} subtitlePids?(I18n.Get("Subtitle PIDs", "cd8d99ad1df8") + " ")+string.Join(", ",subtitlePids):null,
                            verification.AudioDescription==true?I18n.Get("Audio description marked", "8e4d9910d149"):null,
                            verification.HearingImpaired==true?I18n.Get("Hearing impaired frame marked", "bb2a55f5a35d"):null
                        }.Where(text=>text!=null));
                    if(entry.LiveSubtitleStatus is {} captionState)
                    {
                        string caption=Hls.CaptionStatusText(captionState)+(entry.LiveSubtitleGaps is >0?
                            $" · {entry.LiveSubtitleGaps} Gaps":"");
                        row.ToolTipText=string.IsNullOrEmpty(row.ToolTipText)?caption:row.ToolTipText+" · "+caption;
                    }
                    if(entry.CaptureClock is {} timeBase)
                    {
                        string clock=timeBase=="programme-date-time"?I18n.Get("Programming time of the stream", "3a4f27f14f04"):I18n.Get("Receipt time", "09c313937f6d");
                        row.ToolTipText=string.IsNullOrEmpty(row.ToolTipText)?clock:row.ToolTipText+" · "+clock;
                    }
                    if(entry.ContinuationOf!=null)
                    {
                        string part=(I18n.Get("Part", "640b818d3082") + " ")+entry.PartNumber;
                        if(entry.GapSeconds is {} gap)part+=" · "+(entry.GapEvidence=="programme-date-time"?(I18n.Get("Programme gap", "44de9062619a") + " "):(I18n.Get("Time interval", "8247e9e04302") + " "))+
                            TimeSpan.FromSeconds(gap).ToString(@"hh\:mm\:ss");
                        row.ToolTipText=string.IsNullOrEmpty(row.ToolTipText)?part:row.ToolTipText+" · "+part;
                    }
                    if(entry.Verification?.AudioDescriptionEvidence is {} descriptionEvidence)
                    {
                        string audioMix=descriptionEvidence switch
                        {
                            "dvb-pes-ad-metadata-mix"=>I18n.Get("Audio description with DVB-Fade/Pan", "b1c5b68d3046"),
                            "dvb-ad-metadata-and-signal-mix"=>I18n.Get("Audio description with DVB metadata and signal mixing", "d9a3dfc2e12e"),
                            "dvb-receiver-mix"=>I18n.Get("Audio description with local signal mixing", "adb9a4dea981"),
                            _=>""
                        };
                        if(audioMix.Length>0)row.ToolTipText=string.IsNullOrEmpty(row.ToolTipText)?audioMix:row.ToolTipText+" · "+audioMix;
                    }
                    if(entry.ExpectedFeatures)
                    {
                        string expected=entry.ExpectedFeaturesVerified switch
                        {
                            true=>I18n.Get("Desired EPG tracks tested", "7c80725dce17"),
                            false=>I18n.Get("Desired EPG traces are missing or could not be detected", "1bbcf3fb648b"),
                            _=>entry.Status=="Finished"?I18n.Get("The desired EPG traces could not be tested", "8bc9892585fa"):I18n.Get("Testing of the desired EPG tracks pending", "788e41943bba")
                        };
                        row.ToolTipText=string.IsNullOrEmpty(row.ToolTipText)?expected:row.ToolTipText+" · "+expected;
                    }
                    list.Items.Add(row);
                    if(entry.Id==id)row.Selected=true;
                }
                if(list.SelectedItems.Count==0 && list.Items.Count>0)list.Items[0].Selected=true;
            }
            finally{list.EndUpdate();}
        }
        ActionButton(bottom,I18n.Get("Stop recording", "20e77f2cf38e"),()=>{
            if(Selected() is not {} item || item.Status is not ("Waiting" or "Downloading"))return;
            engine.StopReviewedBroadcast(item.Id,item.Revision);Render();
            message.Text=I18n.Get("Recording paused. Data received is retained on the order.", "999e61e37fc3");
        });
        ActionButton(bottom,I18n.Get("Continue recording …", "02ed78844ebe"),()=>{
            if(Selected() is not {CanContinue:true} item)throw new FormatException(I18n.Get("Select an interrupted, still running broadcast.", "46aa2a635ca6"));
            var review=engine.PreviewBroadcastContinuation(new(item.Id));
            if(!review.CanContinue)throw new FormatException(review.Reason??I18n.Get("Continuation is not possible at the moment.", "fe53a74b6b9d"));
            if(MessageBox.Show(dialog,$"{I18n.Get("Reception until", "b84a7a1e1ff8")} {review.End.ToLocalTime():g} {I18n.Get("as part", "47dfc0784007")} {review.PartNumber} {I18n.Get("Continue?", "629038be8bb0")} "+
                I18n.Get("The part received so far is retained and the new order uses the same transmitter source and connection.", "ac6bbb80b711"),
                "Continue to take up",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.ContinueReviewedBroadcast(new(item.Id,review.Start,review.Revision,true));
            Render();message.Text=I18n.Get("Reception time and possible gaps appear on both parts.", "217a10db3332");
        });
        ActionButton(bottom,I18n.Get("Change date …", "5014299d6b96"),()=>
        {
            if(Selected() is not {} item || item.Status is not ("Waiting" or "Paused") || item.Start<=DateTimeOffset.UtcNow)
                throw new FormatException(I18n.Get("Select a future recording that has not yet started.", "3e84c0892d1c"));
            using var editor=new Form();
            ServicesWindow.Style(editor,(I18n.Get("Recording time ·", "8c21b22b2125") + " ")+item.Title,new Size(660,235));
            var grid=ServicesWindow.Grid(editor,4);
            var start=ServicesWindow.StartTime(item.Start);
            var end=ServicesWindow.StartTime(item.End);
            start.ShowCheckBox=end.ShowCheckBox=false;start.Checked=end.Checked=true;
            start.AccessibleName=I18n.Get("New start", "8a07bccc2a46");end.AccessibleName=I18n.Get("New ending", "de396e4198ad");
            ServicesWindow.Row(grid,I18n.Get("Starting date", "0d95fd6a769f"),start,0);ServicesWindow.Row(grid,I18n.Get("End", "2ddcd606c872"),end,1);
            var note=new Label{Dock=DockStyle.Fill,Text=I18n.Get("Only the existing job is moved. Any time conflicts are displayed before saving.", "4b7cd220711d")};
            grid.Controls.Add(note,0,2);grid.SetColumnSpan(note,2);
            var save=MainWindow.Button(I18n.Get("Checking the date of appointment", "e2f39b36167f"),true);save.DialogResult=DialogResult.OK;
            ServicesWindow.Actions(editor,grid,save,3);
            if(editor.ShowDialog(dialog)!=DialogResult.OK)return;
            var request=new BroadcastTimeChange(item.Id,ServicesWindow.ReadStartTime(start)??throw new FormatException(I18n.Get("Start is missing.", "d54a69728c1c")),
                ServicesWindow.ReadStartTime(end)??throw new FormatException(I18n.Get("End is missing.", "b68251abdd6d")));
            var review=engine.PreviewRecordingTime(request);
            if(!review.CanChange)throw new FormatException(review.Conflicts.Length>0?
                I18n.Get("The desired time period overlaps with an existing recording.", "a0da17d7e31c"):I18n.Get("The recording has already been started or changed.", "c1bf715451d3"));
            if(MessageBox.Show(dialog,$"„{review.Name}{I18n.Get("‘ on", "44c60a0e05c3")} {review.Start.LocalDateTime:g} – {review.End.LocalDateTime:g} {I18n.Get("Delayed?", "99780aeb20ad")}",
                "Change date",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.ApplyReviewedRecordingTime(request with{Revision=review.Revision,Confirm=true});
            Render();message.Text=I18n.Get("Recording time changed.", "d9a7aebf21b6");
        });
        ActionButton(bottom,I18n.Get("Secure part of the recording …", "04e201031a3f"),()=>{
            if(Selected() is not {CanSavePartial:true} item)return;
            var review=engine.ReviewBroadcastPartial(item.Id);
            if(MessageBox.Show(dialog,"„"+review.Name+(I18n.Get("‘ with", "c1e47c5b10ea") + " ")+Measure(review.Bytes)+
                (" " + I18n.Get("in the previous download folder? The recording remains marked as incomplete.", "5152e61cd058")),
                "Secure partial coverage",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            var result=engine.SaveBroadcastPartial(item.Id,review.Revision);
            Render();message.Text=result.Name+" gespeichert.";
        },true);
        ActionButton(bottom,I18n.Get("Radio title …", "96ccc7068ee1"),()=>{
            if(Selected() is not {Radio:true} item)return;
            using var titles=new Form();
            ServicesWindow.Style(titles,"Titelwechsel · "+item.Title,new Size(730,420));
            var table=Table(I18n.Get("Saved radio titles", "98959e286b63"),(I18n.Get("Observed", "e30aec34ad48"),175),(I18n.Get("Title", "abcafc82daaf"),390),("Position",115));
            foreach(var marker in engine.BroadcastTitles(item.Id))
                table.Items.Add(new ListViewItem(new[]{marker.Observed.LocalDateTime.ToString("g"),
                    marker.Title.Length==0?"–":marker.Title,Measure(marker.AudioBytes)}));
            var footer=Bar(DockStyle.Bottom);
            titles.CancelButton=ActionButton(footer,I18n.Get("Close", "b808f6e97075"),()=>titles.Close());
            titles.Controls.AddRange([table,footer]);titles.ShowDialog(dialog);
        });
        ActionButton(bottom,I18n.Get("End of storage …", "6cd5bdcd66af"),()=>{
            if(Selected() is not {Status:"Finished",RetentionUntil:{} due} item || due>DateTimeOffset.UtcNow)return;
            if(MessageBox.Show(dialog,I18n.Get("The storage time of “”", "d6af3242d455")+item.Title+I18n.Get("“is expired. file and order removed?”", "b0105d2a5404"),
                "End of storage",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.DeleteOwnedTaskOutput(item.Id);Render();
        });
        dialog.CancelButton=ActionButton(bottom,I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());
        dialog.Controls.AddRange([list,message,bottom]);
        using var timer=new System.Windows.Forms.Timer{Interval=2000};
        timer.Tick+=(_,_)=>Render();
        Render();timer.Start();dialog.ShowDialog(this);
    }
}
