using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private void RemindProgramme()
    {
        var station=Chosen??throw new FormatException(I18n.Get("First select a transmitter.", "f6bfa66c6927"));
        var selection=timeGrid.Visible && focusedAiring is {} focused && focused.Station.Id==station.Id?focused.Show:
            schedule.SelectedItems.Count>0?schedule.SelectedItems[0].Tag as TvProgramme:null;
        if(selection==null)throw new FormatException(I18n.Get("First select a program in the program.", "402dbd923368"));
        EditReminder(station.SourceId,station.Id,selection.Start,selection.Caption,this);
    }

    private void EditReminder(string source,string station,DateTimeOffset start,string title,Form owner,TvReminder? existing=null)
    {
        var programme=TvLibrary.Programme(source,station).FirstOrDefault(item=>item.Start==start);
        if(programme is {ConflictCount:>0,ConflictResolved:false})
        {
            if(!ChooseGuideVariant(source,station,start,owner))return;
            programme=TvLibrary.Programme(source,station).FirstOrDefault(item=>item.Start==start);
            if(programme==null||programme is {ConflictCount:>0,ConflictResolved:false})return;
            title=programme.Caption;
        }
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Programme reminder", "bf6c5e3eeb9d"),new Size(600,260));
        var grid=ServicesWindow.Grid(dialog,4);
        var label=new Label{Text=title,UseMnemonic=false,Dock=DockStyle.Fill,AutoEllipsis=true};
        var minutes=new NumericUpDown{Minimum=0,Maximum=120,Value=existing?.LeadMinutes??10,Width=100,
            AccessibleName=I18n.Get("Remind minutes before shipment starts", "4e3eb0ed3a59")};
        ServicesWindow.Row(grid,I18n.Get("Program", "3bd0d3a22e4a"),label,0);
        ServicesWindow.Row(grid,I18n.Get("Starting date", "0d95fd6a769f"),new Label{Text=start.ToLocalTime().ToString("ddd dd.MM.yyyy HH:mm"),
            UseMnemonic=false,Dock=DockStyle.Fill},1);
        ServicesWindow.Row(grid,I18n.Get("Minutes ahead", "588f3e3a2f3c"),minutes,2);
        var save=MainWindow.Button(I18n.Get("Memory storage", "ad8f50eb23c6"),true);
        save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,save,3);
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return;
        var request=new TvReminderChange(source,station,start,(int)minutes.Value,existing?.Id);
        var review=TvLibrary.PreviewReminder(request);
        TvLibrary.SaveReminder(request with{Revision=review.Revision,Confirm=true});
        Tell(I18n.Get("Keep MultiTunnelDL open at the broadcast date.", "56c63a1e59de"));
    }

    private void ManageReminders()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Reminders of the programme", "1b4e89581674"),new Size(905,450));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        dialog.MinimumSize=new Size(640,320);
        var list=Table(I18n.Get("Saved program reminders", "df023f35b0f5"),("Status",125),(I18n.Get("Program", "3bd0d3a22e4a"),255),(I18n.Get("Channel", "c299f9b85cb2"),150),
            (I18n.Get("Starting date", "0d95fd6a769f"),155),(I18n.Get("Remembering", "80f1a4518d00"),155));
        var footer=Bar(DockStyle.Bottom);
        var info=new Label{Dock=DockStyle.Bottom,Height=42,Text=I18n.Get("Reminders are displayed when MultiTunnelDL is open, unlocked.", "f7bc16d6eef6"),
            UseMnemonic=false};
        TvReminderReview? Selected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as TvReminderReview:null;
        void Render(string? wanted=null)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach(var entry in TvLibrary.Reminders())
                {
                    var r=entry.Reminder;
                    string status=r.Missed || r.Delivered==null && r.End<=DateTimeOffset.UtcNow?I18n.Get("Missed", "46f5ca966f68"):
                        r.Delivered!=null?I18n.Get("Recalls", "900449d1ba54"):r.NeedsReview?I18n.Get("Check the consignment", "139d1d8bdf32"):"Planned";
                    var row=new ListViewItem(new[]{status,r.Title,r.StationName,r.Start.ToLocalTime().ToString("dd.MM. HH:mm"),
                        r.Start.AddMinutes(-r.LeadMinutes).ToLocalTime().ToString("dd.MM. HH:mm")}){Tag=entry};
                    list.Items.Add(row);
                    if(r.Id==wanted){row.Selected=true;row.EnsureVisible();}
                }
            }
            finally{list.EndUpdate();}
        }
        ActionButton(footer,I18n.Get("Edit …", "92b34c61f484"),()=>{
            if(Selected() is not {} row)return;
            var r=row.Reminder;
            if(r.NeedsReview)
            {
                MessageBox.Show(dialog,I18n.Get("The guide has changed, and remove that reminder and select the current TV show again.", "666f8f61063c"),
                    I18n.Get("Check the consignment", "139d1d8bdf32"),MessageBoxButtons.OK,MessageBoxIcon.Information);
                return;
            }
            EditReminder(r.Source,r.Station,r.Start,r.Title,dialog,r);
            Render(r.Id);
        });
        ActionButton(footer,I18n.Get("Remove …", "ffcb437988b3"),()=>{
            if(Selected() is not {} row || MessageBox.Show(dialog,
                I18n.Get("Reminder for “”", "2b33c2355728")+row.Reminder.Title+I18n.Get("‘Remove?’", "33d13a5c66d8"),"Remove memory",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            TvLibrary.RemoveReminder(new(row.Reminder.Id,row.Revision,true));
            Render();
        });
        ActionButton(footer,I18n.Get("Refresh", "96bf0098166f"),()=>Render(Selected()?.Reminder.Id));
        var done=ActionButton(footer,I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());
        dialog.CancelButton=done;
        dialog.Controls.AddRange([list,info,footer]);
        Render();
        dialog.ShowDialog(this);
    }
}
