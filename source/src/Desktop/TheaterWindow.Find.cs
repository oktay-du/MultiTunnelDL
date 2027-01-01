using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    // All searches operate on the existing, per-profile cache.
    private void SearchProgrammes()
    {
        if(schedules.Count==0)throw new FormatException(I18n.Get("Under \"Sources and EPG\" activate a program guide and assign it to a channel list.", "400f7de423ab"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Search for the programme", "cb699644f3e7"),new Size(1020,640));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;dialog.MaximizeBox=true;dialog.MinimumSize=new Size(665,490);
        dialog.BackColor=canvas;dialog.ForeColor=ink;dialog.Padding=new Padding(10);
        var stationSet=stations;
        var scheduleSet=schedules;
        var terms=SearchBox(I18n.Get("Title, episode, person, song …", "49bf3a89cca5"),275);terms.MaxLength=220;
        var category=SearchBox("Genre",130);
        var language=SearchBox("Language",119);
        var country=SearchBox(I18n.Get("Country", "b6baff9358dd"),111);
        var scope=Picker(I18n.Get("Channel", "c299f9b85cb2"),173,I18n.Get("All broadcasters", "fd3e38d685ca"),I18n.Get("Favorites", "b4f83e2e6b86"),"TV","Radio",I18n.Get("Selected transmitter", "d888c7aafaf4"));
        var audio=Picker(I18n.Get("Language in the programme", "a19b74438e95"),186,I18n.Get("All clay versions", "7e44d01c12cb"),I18n.Get("Original language", "b8dce900aebd"),I18n.Get("Different language", "4c2cd5dce440"));
        var period=Picker(I18n.Get("Period", "ab0f2fd5b250"),183,I18n.Get("Now and later", "c269b9816c68"),I18n.Get("Running straight", "2a9f541fa05e"),I18n.Get("Today", "46ea2fff7a5b"),I18n.Get("Tonight", "3911b0d1e4a7"),I18n.Get("Morning", "c4785ba17e12"),I18n.Get("Next 7 days", "f865d8685ef6"),I18n.Get("Specific day", "d0b89cda9e68"));
        var date=new DateTimePicker{Format=DateTimePickerFormat.Short,Width=140,Enabled=false,AccessibleName="Programmtag",Margin=new Padding(3,6,3,3)};
        var captions=new CheckBox{Text=I18n.Get("With subtitles", "7e0ac423c8ea"),AutoSize=true,Margin=new Padding(7,9,5,2)};
        var captionLanguage=SearchBox("Untertitelsprache",145);
        var description=new CheckBox{Text=I18n.Get("Audio description", "a91beb2910d6"),AutoSize=true,Margin=new Padding(7,9,5,2)};
        var hearing=new CheckBox{Text=I18n.Get("Hearing impaired frame", "301ef0916a18"),AutoSize=true,Margin=new Padding(7,9,5,2)};
        var noRepeats=new CheckBox{Text=I18n.Get("Without marked repetitions", "da7d7033edec"),AutoSize=true,Margin=new Padding(7,9,5,2)};
        var criteria=Bar();var filters=Bar();var actions=Bar(DockStyle.Bottom);
        criteria.Controls.AddRange([terms,scope,period,date]);
        filters.Controls.AddRange([category,language,country,audio,captions,captionLanguage,description,hearing,noRepeats]);
        var list=Table(I18n.Get("Found consignments", "28f5da2b6824"),(I18n.Get("Starting date", "0d95fd6a769f"),158),(I18n.Get("End", "2ddcd606c872"),78),(I18n.Get("Channel", "c299f9b85cb2"),165),(I18n.Get("Program", "3bd0d3a22e4a"),315),("Genre",131),("Language",106));
        var summary=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Bottom,Height=110,
            ScrollBars=ScrollBars.Vertical,AccessibleName="Sendungsdetails",BackColor=card,ForeColor=ink,BorderStyle=BorderStyle.FixedSingle};
        var note=new Label{AutoSize=true,Padding=new Padding(6,8,8,0),UseMnemonic=false};
        Airing? Selection()=>list.SelectedItems.Count==0?null:list.SelectedItems[0].Tag as Airing;
        Airing? jump=null;
        void ShowChannel()
        {
            if(Selection() is not {} item)return;
            jump=item;dialog.DialogResult=DialogResult.OK;
        }
        var select=ActionButton(actions,I18n.Get("To the transmitter", "e6120b8fc212"),ShowChannel);
        var record=ActionButton(actions,I18n.Get("Recording …", "0dd5f6673bc1"),()=>{
            if(Selection() is {} a)Record(a.Station,a.Show,dialog);
        },true);
        var rule=ActionButton(actions,I18n.Get("As a rule …", "f9758334b9cf"),()=>{
            if(Selection() is {} a)CreateRule(a.Station,a.Show.Title,dialog);
        });
        var reminder=ActionButton(actions,I18n.Get("Remembering …", "90498325626a"),()=>{
            if(Selection() is {} a)EditReminder(a.Station.SourceId,a.Station.Id,a.Show.Start,a.Show.Caption,dialog);
        });
        var connect=ActionButton(actions,I18n.Get("Combining consignments …", "4948a7f913f3"),()=>{
            if(Selection() is {} a)EditEventGroup(a,dialog);
        });
        var close=ActionButton(actions,I18n.Get("Back", "548611ce58f7"),()=>dialog.DialogResult=DialogResult.Cancel);
        dialog.CancelButton=close;actions.Controls.Add(note);
        dialog.Controls.AddRange([list,summary,actions,filters,criteria]);
        void Details()
        {
            var hit=Selection();
            select.Enabled=hit!=null;
            rule.Enabled=hit!=null && hit.Station.Network!="KODI";
            record.Enabled=rule.Enabled && hit?.Show.End>DateTimeOffset.Now;
            reminder.Enabled=hit?.Show.End>DateTimeOffset.Now;
            connect.Enabled=hit!=null;
            summary.Text=hit==null?"":string.Join(Environment.NewLine,new[]{
                $"{hit.Show.Caption}   ·   {hit.Station.Name}   ·   {hit.Show.Start.LocalDateTime:g} – {hit.Show.End.LocalDateTime:t}",
                hit.Show.Details,hit.Show.Description}.Where(s=>!string.IsNullOrWhiteSpace(s)));
        }
        list.SelectedIndexChanged+=(_,_)=>Details();
        list.ItemActivate+=(_,_)=>ShowChannel();
        using var delay=new System.Windows.Forms.Timer{Interval=270};
        CancellationTokenSource? running=null;
        bool closed=false;
        var current=Chosen?.Id;
        async Task Search()
        {
            delay.Stop();running?.Cancel();
            using var operation=running=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token=operation.Token;
            try
            {
                note.Text=I18n.Get("Search …", "eba2fb7998e2");list.Items.Clear();Details();
                var now=DateTimeOffset.Now;
                var today=DateTime.Today;
                DateTimeOffset from=now;
                DateTimeOffset? until=null;
                switch(period.SelectedIndex)
                {
                    case 1:until=now.AddTicks(1);break;
                    case 2:from=today;until=today.AddDays(1);break;
                    case 3:from=today.AddHours(18);until=today.AddDays(1);break;
                    case 4:from=today.AddDays(1);until=today.AddDays(2);break;
                    case 5:until=now.AddDays(7);break;
                    case 6:from=date.Value.Date;until=date.Value.Date.AddDays(1);break;
                }
                var query=new ProgrammeQuery(terms.Text.Trim(),category.Text.Trim(),language.Text.Trim(),country.Text.Trim(),
                    captions.Checked,scope.SelectedIndex==1,scope.SelectedIndex switch{2=>false,3=>true,_=>(bool?)null},from,until,
                    noRepeats.Checked,audio.SelectedIndex switch{1=>"original",2=>"different",_=>""},
                    captionLanguage.Text.Trim(),description.Checked,hearing.Checked);
                var channels=scope.SelectedIndex==4?stationSet.Where(x=>x.Id==current).ToArray():stationSet;
                var matches=await Task.Run(()=>TvLibrary.Find(channels,scheduleSet,query,token),token);
                if(closed || token.IsCancellationRequested || list.IsDisposed)return;
                list.BeginUpdate();
                try
                {
                    foreach(var a in matches.Take(500))
                    {
                        var p=a.Show;
                        list.Items.Add(new ListViewItem(new[]{p.Start.LocalDateTime.ToString("ddd dd.MM. HH:mm"),
                            (p.EndEstimated?"≈ ":"")+p.End.LocalDateTime.ToString("HH:mm"),a.Station.Name,p.Caption,p.Category,p.Language??a.Station.Language})
                            {Tag=a,ToolTipText=p.Description??p.Caption,ForeColor=p.Start<=now && p.End>now?accent:ink});
                    }
                    if(list.Items.Count>0)list.Items[0].Selected=true;
                }
                finally{list.EndUpdate();}
                Details();
                note.Text=matches.Length>500?I18n.Get("First 500 hits · Limit search", "9adced59a89f"):$"{matches.Length} {I18n.Get("Results", "35e122b84ca2")}";
            }
            catch(OperationCanceledException){}
            catch(Exception error) when(error is not OutOfMemoryException)
            {if(!closed && !dialog.IsDisposed)note.Text=I18n.Get("You can't search. Please check the filter.", "fb66afeffaa9");}
            finally{if(operation==running)running=null;}
        }
        void Later(object? sender,EventArgs args)
        {
            date.Enabled=period.SelectedIndex==6;
            running?.Cancel();delay.Stop();delay.Start();
        }
        foreach(var field in new[]{terms,language,country,category,captionLanguage})field.TextChanged+=Later;
        foreach(var field in new[]{period,scope,audio})field.SelectedIndexChanged+=Later;
        date.ValueChanged+=Later;captions.CheckedChanged+=Later;description.CheckedChanged+=Later;hearing.CheckedChanged+=Later;noRepeats.CheckedChanged+=Later;
        delay.Tick+=async (_,_)=>await Search();
        var submit=AsyncButton(criteria,I18n.Get("Search", "dd097e77dd73"),Search);
        dialog.AcceptButton=submit;
        dialog.Shown+=async (_,_)=>{terms.Focus();await Search();};
        dialog.FormClosing+=(_,_)=>{closed=true;delay.Stop();running?.Cancel();};
        dialog.ShowDialog(this);
        if(jump==null)return;
        if(timeGrid.Visible)SwitchGrid(false);
        grouping=true;
        try{stationSearch.Clear();stationDelay.Stop();tvFilter.SelectedIndex=channelGroup.SelectedIndex=lineSource.SelectedIndex=0;}
        finally{grouping=false;}
        FilterStations();
        channelList.SelectedIndex=Array.FindIndex(visibleChannels,s=>s.Id==jump.Station.Id);
        foreach(ListViewItem row in schedule.Items)
            if(row.Tag is TvProgramme p && p.Start==jump.Show.Start){row.Selected=true;row.EnsureVisible();break;}
        schedule.Focus();
    }
}
