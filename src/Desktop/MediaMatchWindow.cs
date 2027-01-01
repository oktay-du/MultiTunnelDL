using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed class MediaMatchWindow : Form
{
    private readonly ListBox results=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Appropriate local text tracks", "7843928a9c57")};
    private readonly TextBox preview=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("Preview of the selected text track", "adaf4601c233")};
    private readonly Button find=new(){Text=I18n.Get("Search local orders", "3b66ba1b08ed"),AutoSize=true};
    private readonly Button use=new(){Text=I18n.Get("Linking the selection", "d131bb7ea354"),AutoSize=true,Enabled=false};
    private readonly Label status=new(){AutoSize=true,Text=I18n.Get("The search reads a maximum of 256 finished text files. Linking does not start sharing.", "8294485b3ee7")};

    public MediaMatchWindow(Engine engine,DownloadItem job)
    {
        var subject=Engine.DescribeMedia(job);
        bool audio=subject.Type is "music" or "audiobook" or "podcast";
        ServicesWindow.Style(this,audio?I18n.Get("Search for song lyrics", "b6e6d1e66bd0"):I18n.Get("Finding Subtitles", "4d2597d0ee50"),new Size(825,555));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(530,420);
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10),ColumnCount=1,RowCount=5};
        foreach(var size in new[]{0,40,60,0,0}) panel.RowStyles.Add(new RowStyle(size==0?SizeType.AutoSize:SizeType.Percent,size));
        Controls.Add(panel);
        var fields=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        panel.Controls.Add(fields,0,0);
        Control Entry(string label,Control field)
        {
            field.AccessibleName=label;
            var group=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
            group.Controls.Add(new Label{Text=label,AutoSize=true});
            group.Controls.Add(field);
            fields.Controls.Add(group);
            return field;
        }
        TextBox Box(string label,object? value,int width=125) => (TextBox)Entry(label,new TextBox{Text=value?.ToString()??"",Width=width,MaxLength=200});
        var title=Box(I18n.Get("Title", "abcafc82daaf"),subject.Title,230);
        var language=Box("Language",null,90);
        var hash=Box(I18n.Get("Supplier hash", "092e7c264096"),subject.ProviderHash);
        var x=Box(audio?"Interpret":I18n.Get("Year", "ed1ad93b8967"),audio?subject.Artist:subject.Year);
        var y=Box(audio?"Album":I18n.Get("Stage", "dba54607da58"),audio?subject.Album:subject.Season);
        var z=Box(audio?"Version":"Episode",audio?subject.Version:subject.Episodes.Length==1 && subject.Episodes[0].From==subject.Episodes[0].To ? subject.Episodes[0].From : null);
        var length=audio?Box(I18n.Get("Duration (s)", "e59ef1ac9ae7"),subject.Seconds,85):null;
        var sdh=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=145};
        sdh.Items.AddRange([I18n.Get("All", "3801a35c5182"),I18n.Get("only SDH/HOH", "8297401d77c1"),I18n.Get("Without SDH/HOH", "52ab1ec43ff4")]);
        sdh.SelectedIndex=0;
        if(!audio) Entry(I18n.Get("Hearing impaired", "52cbf4012b0b"),sdh);
        string? Value(TextBox? box)=>string.IsNullOrWhiteSpace(box?.Text)?null:box.Text.Trim();
        int? Number(TextBox? box)=>Value(box) is not string raw ? null :
            int.TryParse(raw,out int number) && number>=0 ? number:throw new FormatException(box!.AccessibleName+" Enter as a number.");
        MediaCriteria Filters()=>new(Value(language),sdh.SelectedIndex switch {1=>true,2=>false,_=>(bool?)null},Value(title),
            audio?Value(x):null,audio?Value(y):null,audio?Value(z):null,Number(length),Value(hash),
            audio?null:Number(x),audio?null:Number(y),audio?null:Number(z));
        panel.Controls.Add(results,0,1);
        panel.Controls.Add(preview,0,2);
        panel.Controls.Add(status,0,3);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        panel.Controls.Add(buttons,0,4);
        buttons.Controls.AddRange([find,use]);
        var sources=engine.GetSettings().MediaSearchSources;
        if(sources.Length>0)
        {
            var list=new ComboBox{AccessibleName=I18n.Get("Own search template", "4ddebe6eeef0"),Width=170,DropDownStyle=ComboBoxStyle.DropDownList};
            list.Items.AddRange(sources);
            list.SelectedIndex=0;
            var browser=new Button{Text=I18n.Get("In the browser …", "478022325dfa"),AutoSize=true};
            browser.Click+=(_,_)=>Run(()=>
            {
                string url=Engine.MediaSearchUrl(list.Text,subject,Filters());
                if(MessageBox.Show(this,(I18n.Get("Search data on", "2da017fef037") + " ")+new Uri(url).Host+(" " + I18n.Get("In the standard browser?", "88e00249105e")),Text,
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                using var opened=Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
            });
            buttons.Controls.AddRange([list,browser]);
        }
        title.Name="trackTitle";language.Name="trackLanguage";results.Name="trackMatches";
        preview.Name="trackPreview";find.Name="trackFind";use.Name="trackUse";
        DesktopAccess.Status(status,"trackStatus",I18n.Get("Text track search status", "da47a6548032"));
        DesktopAccess.Dialog(this,panel,new Size(835,580),fields,results,preview,buttons);
        AcceptButton=find;
        MediaTrack[] tracks=[];
        void Run(Action action){try{action();}catch(Exception ex){status.Text=I18n.Display(ex.Message);}}
        find.Click+=async (_,_)=>{
            find.Enabled=false;
            fields.Enabled=false;
            results.Items.Clear();
            preview.Clear();
            use.Enabled=false;
            try
            {
                var criteria=Filters();
                var report=await Task.Run(()=>engine.FindMediaTracks(job.Id,criteria));
                if(IsDisposed)return;
                tracks=report.Matches;
                foreach(var match in tracks)
                    results.Items.Add(string.Join("  ·  ",new[]{match.Title,match.Language,match.HearingImpaired?"SDH":null,
                        match.Artist,match.Album,match.Version,match.Id}.Where(t=>!string.IsNullOrWhiteSpace(t))));
                status.Text=$"{tracks.Length} {I18n.Get("appropriate,", "05f2d5bcc309")} {report.Unreadable} {I18n.Get("Not legible", "0bfbf99a3cd2")}"+(report.Limited?(" " + I18n.Get("· Only the first 256 checked", "a26ff71c2774")):"");
                if(tracks.Length>0) results.SelectedIndex=0;
            }
            catch(Exception ex){if(!IsDisposed)status.Text=I18n.Display(ex.Message);}
            finally{if(!IsDisposed){fields.Enabled=true;find.Enabled=true;}}
        };
        results.SelectedIndexChanged+=(_,_)=>{
            use.Enabled=false;
            preview.Clear();
            if(results.SelectedIndex<0)return;
            Run(()=>{
                var track=tracks[results.SelectedIndex];
                var item=engine.Snapshot().Jobs.First(j=>j.Id==track.Id);
                var timeline=MediaTimeline.Load(item.File);
                preview.Text=string.Join(Environment.NewLine,timeline.Lines.Take(30).Select(cue=>$"{TimeSpan.FromMilliseconds(cue.StartMs):g}   {cue.Text}"));
                use.Enabled=true;
            });
        };
        use.Click+=(_,_)=>Run(()=>{
            var track=tracks[results.SelectedIndex];
            engine.UpdateMediaSidecar(job.Id,new(track.Type,SourceId:track.Id));
            DialogResult=DialogResult.OK;
        });
    }
}
