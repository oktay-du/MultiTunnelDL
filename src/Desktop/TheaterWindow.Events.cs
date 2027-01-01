using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private static TvEventReference EventReference(Airing airing)=>new(airing.Station.SourceId,airing.Station.Id,airing.Show.Start);
    private Airing? SelectedProgramme()
    {
        if(timeGrid.Visible && focusedAiring!=null)return focusedAiring;
        if(Chosen is not {} station)return null;
        var show=schedule.SelectedItems.Count>0?schedule.SelectedItems[0].Tag as TvProgramme:station.Now??station.Next;
        return show==null?null:new(station,show);
    }
    private Airing? CurrentEvent(TvEventMember member)
    {
        var station=stations.FirstOrDefault(s=>s.Id==member.Reference.Station && s.SourceId==member.Reference.Source);
        if(station==null || !schedules.TryGetValue(station.Id,out var shows))return null;
        var programme=shows.FirstOrDefault(show=>show.Start==member.Reference.Start);
        if(programme==null)return null;
        var candidate=new Airing(station,programme);
        return TvLibrary.EventFingerprint(candidate)==member.Fingerprint?candidate:null;
    }
    private void RefreshEventGroups()
    {
        IndexSchedule();
        LoadShelf();
    }
    private void ManageEventGroups()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Linked consignments", "efa95aba2910"),new Size(950,530));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;dialog.MinimumSize=new Size(650,380);
        var table=Table(I18n.Get("Manually linked consignment groups", "91f2e1424599"),(I18n.Get("Program", "3bd0d3a22e4a"),310),(I18n.Get("Time", "74f24931f4dc"),155),(I18n.Get("Channel", "c299f9b85cb2"),110),("Status",230));
        var buttons=Bar(DockStyle.Bottom);
        var info=new TextBox{Dock=DockStyle.Bottom,Multiline=true,ReadOnly=true,Height=85,ScrollBars=ScrollBars.Vertical,
            AccessibleName=I18n.Get("Selected transmitters of the consignment group", "bdc04203c68b")};
        Button edit=null!,remove=null!;
        var selected=SelectedProgramme();
        var anchorButton=ActionButton(buttons,I18n.Get("Connect the selected consignment …", "fd193c55a087"),()=>{
            if(selected!=null && EditEventGroup(selected,dialog))Refresh();
        },true);
        anchorButton.Enabled=selected!=null;
        TvEventGroup? Current()=>table.SelectedItems.Count==0?null:table.SelectedItems[0].Tag as TvEventGroup;
        edit=ActionButton(buttons,I18n.Get("Edit …", "92b34c61f484"),()=>{
            if(Current() is not {} group)return;
            var anchor=group.Members.Select(CurrentEvent).FirstOrDefault(item=>item!=null);
            if(anchor==null)
            {
                MessageBox.Show(dialog,I18n.Get("The items in this group are currently no longer present in the loaded program guide.", "42af0e63926d"));
                return;
            }
            if(EditEventGroup(anchor,dialog,group))Refresh();
        });
        remove=ActionButton(buttons,I18n.Get("Remove connection", "e068d60e5ecb"),()=>{
            if(Current() is not {} group)return;
            if(MessageBox.Show(dialog,I18n.Get("Connection ‘", "37081ccf648c")+group.Name+I18n.Get("‘Remove?’", "33d13a5c66d8"),"Sendungsgruppe",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            TvLibrary.RemoveEventGroup(new(group.Id,group.Revision,true));RefreshEventGroups();Refresh();
        });
        var close=ActionButton(buttons,I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());dialog.CancelButton=close;
        void Details()
        {
            var group=Current();
            edit.Enabled=remove.Enabled=group!=null;
            info.Text=group==null?"":string.Join(Environment.NewLine,group.Members.Select(member=>member.StationName+" · "+
                member.Title+(CurrentEvent(member)==null?(" " + I18n.Get("· no longer current", "dfe74d307ac9")):"")));
        }
        table.SelectedIndexChanged+=(_,_)=>Details();
        void Refresh()
        {
            table.Items.Clear();
            foreach(var group in TvLibrary.SavedEventGroups())
            {
                int current=group.Members.Count(member=>CurrentEvent(member)!=null);
                table.Items.Add(new ListViewItem(new[]{group.Name,group.Members.Min(member=>member.Reference.Start).LocalDateTime.ToString("g"),
                    group.Members.Length.ToString(),$"{current} von {group.Members.Length} in the charged EPG"}){Tag=group});
            }
            if(table.Items.Count>0)table.Items[0].Selected=true;
            Details();
        }
        dialog.Controls.AddRange([table,info,buttons]);Refresh();dialog.ShowDialog(this);
    }
    private bool EditEventGroup(Airing anchor,IWin32Window owner,TvEventGroup? existing=null)
    {
        var saved=TvLibrary.SavedEventGroups();
        existing??=saved.FirstOrDefault(group=>group.Members.Any(member=>member.Fingerprint==TvLibrary.EventFingerprint(anchor)));
        var occupied=saved.Where(group=>group.Id!=existing?.Id).SelectMany(group=>group.Members)
            .Select(member=>member.Fingerprint).ToHashSet(StringComparer.Ordinal);
        var chosen=new Dictionary<string,Airing>(StringComparer.Ordinal);
        string anchorKey=TvLibrary.EventFingerprint(anchor);
        chosen[anchorKey]=anchor;
        if(existing!=null)
            foreach(var member in existing.Members)
                if(CurrentEvent(member) is {} item)chosen[member.Fingerprint]=item;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Combining consignments", "027561f950e9"),new Size(1130,690));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;dialog.MinimumSize=new Size(700,470);
        var table=Table(I18n.Get("Selecting simultaneous broadcasts", "226038903a35"),(I18n.Get("Selection", "e8b7adc30ad3"),115),(I18n.Get("Channel", "c299f9b85cb2"),180),(I18n.Get("Program", "3bd0d3a22e4a"),352),
            (I18n.Get("Time window", "85f012d6f2cb"),155),("Ton",90),(I18n.Get("Country", "b6baff9358dd"),75),(I18n.Get("Appropriate", "ac2939ea1bcc"),162));
        table.CheckBoxes=true;
        var controls=Bar();
        var name=SearchBox(I18n.Get("Common Title", "217bc929a15f"),300);name.Text=existing?.Name??TvLibrary.Title(anchor.Show.Caption,180);name.MaxLength=180;
        var filter=SearchBox(I18n.Get("Transmitter or broadcast filtering", "17cb44a8c312"),280);
        controls.Controls.AddRange([name,filter]);
        var footer=Bar(DockStyle.Bottom);
        var info=new Label{Dock=DockStyle.Bottom,Height=45,AutoEllipsis=true,UseMnemonic=false,
            AccessibleName=I18n.Get("Status of consignment selection", "a92b10b27349")};
        bool filling=false;
        var alternatives=TvLibrary.OverlappingEvents(anchor,stations,schedules).Prepend(anchor)
            .DistinctBy(TvLibrary.EventFingerprint).ToArray();
        bool IsMatch(Airing item)=>TvLibrary.SameEvent(anchor,item,eventGroups);
        void Render()
        {
            filling=true;table.BeginUpdate();
            try
            {
                table.Items.Clear();
                string text=filter.Text.Trim();
                var filtered=alternatives.Where(item=>text=="" ||
                    (item.Station.Name+" "+item.Show.Caption+" "+item.Show.AlternateTitles).Contains(text,StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item=>chosen.ContainsKey(TvLibrary.EventFingerprint(item))).ThenByDescending(IsMatch)
                    .ThenBy(item=>item.Station.Name).ThenBy(item=>item.Show.Start).Take(1001).ToArray();
                foreach(var item in filtered.Take(1000))
                {
                    string key=TvLibrary.EventFingerprint(item);
                    bool taken=occupied.Contains(key);
                    var row=new ListViewItem(new[]{key==anchorKey?I18n.Get("Starting point", "4c2d405f3f93"):taken?I18n.Get("Already connected", "8bf564716db9"):"",
                        item.Station.Name,item.Show.Caption,item.Show.Start.LocalDateTime.ToString("HH:mm")+" – "+item.Show.End.LocalDateTime.ToString("HH:mm"),
                        item.Show.Language??item.Station.Language,TvLibrary.Region(item.Station),IsMatch(item)?I18n.Get("Automatically suited", "c2aedaf47734"):I18n.Get("Time window fits", "de5804b10503")})
                    {Tag=item,Checked=chosen.ContainsKey(key),ToolTipText=item.Show.Description??item.Show.Caption};
                    table.Items.Add(row);
                }
                UpdateStatus(filtered.Length>1000);
            }
            finally{table.EndUpdate();filling=false;}
        }
        void UpdateStatus(bool limited=false)=>info.Text=$"{chosen.Count} {I18n.Get("Selected · The assignment applies to these specific shipments.", "e14fdb2aade7")}"+
            (limited?(" " + I18n.Get("· More than 1000 hits, please filter more closely.", "4141ed25386b")):"");
        table.ItemCheck+=(_,eventArgs)=>{
            if(filling || table.Items[eventArgs.Index].Tag is not Airing item)return;
            string key=TvLibrary.EventFingerprint(item);
            if(key==anchorKey || occupied.Contains(key) || eventArgs.NewValue==CheckState.Checked && chosen.Count>=32)
            {eventArgs.NewValue=eventArgs.CurrentValue;return;}
            if(eventArgs.NewValue==CheckState.Checked)
            {
                foreach(var prior in chosen.Values.Where(value=>value.Station.Id==item.Station.Id).ToArray())
                    chosen.Remove(TvLibrary.EventFingerprint(prior));
                chosen[key]=item;
                dialog.BeginInvoke((Action)(()=>{if(!dialog.IsDisposed && !dialog.Disposing)Render();}));
            }
            else chosen.Remove(key);
            UpdateStatus();
        };
        filter.TextChanged+=(_,_)=>Render();
        var save=ActionButton(footer,I18n.Get("Check and save assignment …", "04c782aeccb6"),()=>{
            var request=new TvEventGroupChange(name.Text.Trim(),chosen.Values.Select(EventReference).ToArray(),existing?.Id);
            var review=TvLibrary.PreviewEventGroup(request);
            var detail=string.Join(Environment.NewLine,review.Members.Select(member=>member.StationName+" · "+member.Title));
            if(MessageBox.Show(dialog,I18n.Get("These shipments are referred to as ‘", "f933ccda2c66")+review.Name+(I18n.Get("“Show together?”", "a360074e9ee6") + "\r\n\r\n")+detail,"Sendungsgruppe",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            TvLibrary.SaveEventGroup(request with{Revision=review.Revision,Confirm=true});
            dialog.DialogResult=DialogResult.OK;
        },true);
        var cancel=ActionButton(footer,I18n.Get("Cancel", "f7ff1178af20"),()=>dialog.DialogResult=DialogResult.Cancel);
        dialog.CancelButton=cancel;
        dialog.Controls.AddRange([table,info,footer,controls]);Render();
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return false;
        RefreshEventGroups();return true;
    }
}
