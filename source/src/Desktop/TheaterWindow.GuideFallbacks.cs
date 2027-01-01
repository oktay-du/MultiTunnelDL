using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private void ManageGuideFallbacks()
    {
        var station=Chosen??throw new FormatException(I18n.Get("Select a transmitter.", "3f15027ce342"));
        var current=TvLibrary.GuideFallbacks(station.SourceId,station.Id);
        var values=current.Fallbacks.ToList();
        var labels=current.Options.ToDictionary(x=>x.Id,x=>x.Name);
        using var form=new Form();
        ServicesWindow.Style(form,(I18n.Get("Replacement EPG ·", "34e04c12ef0a") + " ")+station.Name,new Size(830,480));
        var rows=Table(I18n.Get("Replacement programme managers", "e5de17e4daa8"),(I18n.Get("Order of order", "667a554f16af"),100),(I18n.Get("Programme leaders", "271d52ddff6b"),260),(I18n.Get("Transmitter detection", "cde7025bb793"),240),(I18n.Get("Correction", "62bc7c7f92fe"),110));
        var description=new Label{Dock=DockStyle.Top,Height=54,AutoEllipsis=true,
            Text=(I18n.Get("Main programme guide", "d9eaa5f1ce89") + "  ")+(labels.GetValueOrDefault(current.Primary)??"Sendereigener EPG")+
                ("\r\n" + I18n.Get("Other program guides fill free time windows in this order.", "e3a090df84e1"))};
        int Selection()=>rows.SelectedIndices.Count==1?rows.SelectedIndices[0]:-1;
        void Render(int select=-1)
        {
            rows.BeginUpdate();
            try
            {
                rows.Items.Clear();
                for(int i=0;i<values.Count;i++)
                {
                    var value=values[i];
                    rows.Items.Add(new ListViewItem(new[]{(i+1).ToString(),
                        labels.GetValueOrDefault(value.Guide)??"Unknown",value.Key,value.Correction+" min"}));
                }
                if(select>=0&&select<rows.Items.Count)rows.Items[select].Selected=true;
            }
            finally{rows.EndUpdate();}
        }
        void Edit(int at)
        {
            if(at<0&&values.Count>=8)throw new FormatException(I18n.Get("Select a maximum of eight replacement programme guides.", "7eb3921c7dad"));
            var original=at>=0?values[at]:null;
            using var editor=new Form();
            ServicesWindow.Style(editor,I18n.Get("Selecting Program Leaders", "fa7885a088bb"),new Size(740,306));
            var grid=ServicesWindow.Grid(editor,5);
            var guides=Picker(I18n.Get("Replacement programme managers", "e5de17e4daa8"),420);
            foreach(var option in current.Options.Where(x=>x.Id!=current.Primary&&(x.Enabled||x.Id==original?.Guide)&&
                (x.Id==original?.Guide||values.All(value=>value.Guide!=x.Id))))
                guides.Items.Add(new Choice(option.Id,option.Name+(option.Enabled?"":(" " + I18n.Get("· Deactivated", "00dc2ae54942")))));
            if(guides.Items.Count==0)throw new FormatException(I18n.Get("First activate and read another XMLTV source.", "7abacff31a34"));
            guides.SelectedIndex=original==null?0:Enumerable.Range(0,guides.Items.Count)
                .FirstOrDefault(i=>(guides.Items[i] as Choice)?.Id==original.Guide,-1);
            var key=SearchBox(I18n.Get("Transmitter detection in the replacement EPG", "5fb302999fd7"),360);key.Text=original?.Key??station.GuideKey;
            var suggestions=Picker(I18n.Get("Proposals from the selected EPG", "5b2ba468a2c2"),395);
            var discover=Bar();
            discover.Controls.Add(suggestions);
            AsyncButton(discover,I18n.Get("Loading proposals", "932512055626"),async ()=>{
                if(guides.SelectedItem is not Choice chosen)return;
                var candidates=await Task.Run(()=>TvLibrary.SavedGuideCandidates(station.SourceId,station.Id,chosen.Id,lifetime.Token),lifetime.Token);
                if(editor.IsDisposed||(guides.SelectedItem as Choice)?.Id!=chosen.Id)return;
                suggestions.Items.Clear();
                foreach(var candidate in candidates)suggestions.Items.Add(new Choice(candidate.Key,candidate.Name+" · "+candidate.Reason));
                suggestions.SelectedIndex=-1;
            });
            guides.SelectedIndexChanged+=(_,_)=>{suggestions.Items.Clear();key.Text="";};
            suggestions.SelectedIndexChanged+=(_,_)=>{if(suggestions.SelectedItem is Choice choice)key.Text=choice.Id;};
            var shift=new NumericUpDown{Minimum=-840,Maximum=840,Increment=15,Width=130,
                Value=original?.Correction??0,AccessibleName=I18n.Get("Time correction for replacement program guides", "2eff02cca57c")};
            ServicesWindow.Row(grid,I18n.Get("Programme leaders", "271d52ddff6b"),guides,0);
            ServicesWindow.Row(grid,I18n.Get("Transmitter detection", "cde7025bb793"),key,1);
            ServicesWindow.Row(grid,I18n.Get("Candidates", "336ec0c6a8da"),discover,2);
            ServicesWindow.Row(grid,I18n.Get("Time correction in minutes", "20717ea6fb10"),shift,3);
            var accept=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);accept.DialogResult=DialogResult.OK;
            ServicesWindow.Actions(editor,grid,accept,4);
            if(editor.ShowDialog(form)!=DialogResult.OK)return;
            if(guides.SelectedItem is not Choice guide||string.IsNullOrWhiteSpace(key.Text))
                throw new FormatException(I18n.Get("Select program guide and transmitter recognition.", "fda46dfdfefe"));
            var value=new TvGuideFallback(guide.Id,key.Text.Trim(),(int)shift.Value);
            if(at>=0)values[at]=value;
            else {values.Add(value);at=values.Count-1;}
            Render(at);
        }
        void Move(int direction)
        {
            int index=Selection(),target=index+direction;
            if(index<0||target<0||target>=values.Count)return;
            (values[index],values[target])=(values[target],values[index]);Render(target);
        }
        var commands=Bar(DockStyle.Bottom);
        ActionButton(commands,I18n.Get("Add …", "cb286ffb32e4"),()=>Edit(-1));
        ActionButton(commands,I18n.Get("Edit …", "92b34c61f484"),()=>{if(Selection()>=0)Edit(Selection());});
        ActionButton(commands,I18n.Get("Remove", "3828375a2d45"),()=>{int index=Selection();if(index>=0){values.RemoveAt(index);Render(Math.Min(index,values.Count-1));}});
        ActionButton(commands,"↑",()=>Move(-1)).AccessibleName=I18n.Get("Replacement program guide up", "3ce3925f6b18");
        ActionButton(commands,"↓",()=>Move(1)).AccessibleName=I18n.Get("Replacement Program Guides Down", "1b7fbfea0aff");
        ActionButton(commands,I18n.Get("Checking and storing …", "419c8625de10"),()=>{
            var request=new TvGuideFallbackChange(station.SourceId,station.Id,values.ToArray());
            var preview=TvLibrary.PreviewGuideFallbacks(request);
            using var approval=new Form();ServicesWindow.Style(approval,I18n.Get("Program Guide · Preview", "eb26903587cc"),new Size(810,460));
            var list=Table(I18n.Get("Combined programme", "3bf18cc06509"),(I18n.Get("Starting date", "0d95fd6a769f"),145),(I18n.Get("End", "2ddcd606c872"),75),(I18n.Get("Program", "3bd0d3a22e4a"),300),("EPG",220));
            foreach(var programme in preview.Preview)
                list.Items.Add(new ListViewItem(new[]{programme.Start.LocalDateTime.ToString("g"),
                    programme.End.LocalDateTime.ToString("HH:mm"),programme.Caption,
                    (programme.GuideFallback?(I18n.Get("Replacement ·", "615dcceb51ca") + " "):"")+(programme.GuideSource==null?"":labels.GetValueOrDefault(programme.GuideSource)??"EPG")}));
            var bar=Bar(DockStyle.Bottom);
            approval.AcceptButton=ActionButton(bar,I18n.Get("Save", "f6b2ff39f540"),()=>approval.DialogResult=DialogResult.OK,true);
            approval.CancelButton=ActionButton(bar,I18n.Get("Cancel", "f7ff1178af20"),()=>approval.Close());
            approval.Controls.AddRange([list,bar]);
            if(approval.ShowDialog(form)!=DialogResult.OK)return;
            TvLibrary.SaveGuideFallbacks(request with{Revision=preview.Revision,Confirm=true});
            form.Close();_=LoadStations();Tell(I18n.Get("Replacement program guides are stored.", "764aca4076f6"));
        },true);
        form.CancelButton=ActionButton(commands,I18n.Get("Close", "b808f6e97075"),()=>form.Close());
        form.Controls.AddRange([rows,commands,description]);
        Render();form.ShowDialog(this);
    }
}
