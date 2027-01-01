using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed class NoticeWindow : Form
{
    private readonly Engine engine;
    private readonly ListView list=new(){View=View.Details,MultiSelect=false,FullRowSelect=true,HideSelection=false,
        Dock=DockStyle.Fill,AccessibleName=I18n.Get("Course of contract events", "5b05564f86ab")};
    private readonly CheckedListBox checks=new(){CheckOnClick=true,AccessibleName=I18n.Get("Subscribed events", "0abde1b46dcf"),Dock=DockStyle.Fill};
    private readonly TextBox from=new(){Width=65,PlaceholderText="22:00",AccessibleName=I18n.Get("Start of rest period", "0b438136d282")};
    private readonly TextBox until=new(){Width=65,PlaceholderText="07:00",AccessibleName=I18n.Get("End of rest period", "3ef14152c61a")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(820,0)};
    private readonly CheckBox filter=new(){AutoSize=true,Text=I18n.Get("Only subscribed events", "c88a27eb099b")};
    private readonly Button mail=new(){Text=I18n.Get("Send to me once …", "7a817e79ec0c"),AutoSize=true};
    public string? OpenTask{get;private set;}
    private NoticeEntry? Selected=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as NoticeEntry:null;

    internal NoticeWindow(Engine engine)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Events and notifications", "27ddc3a698a4"),new Size(875,510));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(660,415);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=5,Padding=new Padding(10)};
        Controls.Add(grid);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,233));
        for(int i=0;i<5;i++)grid.RowStyles.Add(new RowStyle(i==1?SizeType.Percent:SizeType.AutoSize,100));
        FlowLayoutPanel Bar(int row)
        {
            var flow=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
            grid.Controls.Add(flow,0,row);grid.SetColumnSpan(flow,2);
            return flow;
        }
        static Label L(string s)=>new(){Text=s,AutoSize=true,Padding=new Padding(0,6,0,0)};
        void Add(FlowLayoutPanel row,string text,Action action)
        {
            var button=new Button{Text=text,AutoSize=true};
            button.Click+=(_,_)=>Run(action);
            row.Controls.Add(button);
        }
        var head=Bar(0);
        head.Controls.Add(filter);
        Add(head,I18n.Get("Refresh", "96bf0098166f"),Reload);
        head.Controls.Add(L(I18n.Get("To the right, select the event types for this profile.", "0ffc56972244")));
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),154);list.Columns.Add(I18n.Get("Event", "af9e77ea9137"),185);list.Columns.Add(I18n.Get("No", "318ca5480cb8"),65);list.Columns.Add("E-Mail",152);
        grid.Controls.Add(list,0,1);grid.Controls.Add(checks,1,1);
        var options=engine.Notices();
        foreach(var kind in options.Choices)checks.Items.Add(Engine.NoticeLabel(kind),options.Preferences.Events!.Contains(kind));
        from.Text=options.Preferences.QuietStart;
        until.Text=options.Preferences.QuietEnd;
        filter.CheckedChanged+=(_,_)=>Run(Reload);
        var actions=Bar(2);
        void ShowJob(){OpenTask=Pick().Id;DialogResult=DialogResult.OK;if(!TopLevel)Close();}
        Add(actions,I18n.Get("Opening of the order", "229e2a6cbf2d"),ShowJob);
        list.DoubleClick+=(_,_)=>Run(ShowJob);
        Add(actions,I18n.Get("Opening the folder", "86c38b0a00e4"),()=>{
            string directory=engine.NoticeFolder(Pick().Id);
            using var opened=Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={directory}});
        });
        Add(actions,I18n.Get("Retry …", "f6518e1b7da5"),()=>{
            var job=Pick();
            if(job.Status!="Error")throw new FormatException(I18n.Get("Repeat only failed orders.", "80ce32803903"));
            if(MessageBox.Show(this,"Put the job back in the queue?",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.JobAction(job.Id,"retry");
            Reload();
        });
        actions.Controls.Add(mail);
        mail.Click+=async (_,_)=>{
            if(Selected is not {} item)return;
            if(MessageBox.Show(this,$"{I18n.Get("Only event", "998dc525cf1e")} {item.Sequence} ({Engine.NoticeLabel(item.Kind)}{I18n.Get(") and send time once to the stored own account?", "5297250e6ac4")}",
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            mail.Enabled=false;
            try
            {
                var receipt=await engine.SendNotice(new(item.Sequence,true),CancellationToken.None);
                if(!IsDisposed){Reload();status.Text=Receipt(receipt.Status)+(" " + I18n.Get("· Delivery in the post office box unconfirmed.", "1b8487a0c66a"));}
            }
            catch(Exception error){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
            finally{if(!IsDisposed)mail.Enabled=engine.NoticeMail().Configured;}
        };
        Add(actions,I18n.Get("Email account", "287ed5d63776"),()=>{
            if(MainWindow.OpenSection(this,I18n.Get("Email account", "287ed5d63776")))return;
            using var dialog=MailSettings(engine);dialog.ShowDialog(this);Reload();
        });
        VisibleChanged+=(_,_)=>{if(Visible)Run(Reload);};
        var settings=Bar(3);
        settings.Controls.AddRange([L(I18n.Get("Rest period of", "0414492058a3")),from,L("bis"),until,L(I18n.Get("Local time · empty for off", "0fd66381413d"))]);
        Add(settings,I18n.Get("Save subscriptions and rest time", "1b5ee1a7774c"),()=>{
            engine.ConfigureNotices(new(checks.CheckedIndices.Cast<int>().Select(i=>options.Choices[i]).ToArray(),from.Text,until.Text));
            Reload();status.Text=I18n.Get("Save profile. You activate the tray messages in the general settings.", "2d3e85628663");
        });
        grid.Controls.Add(status,0,4);grid.SetColumnSpan(status,2);
        filter.Name="eventFilter";list.Name="eventList";checks.Name="eventChoices";
        from.Name="quietStart";until.Name="quietEnd";
        DesktopAccess.Status(status,"eventStatus",I18n.Get("Event status", "f3af49a87dcc"));
        DesktopAccess.Dialog(this,grid,new Size(910,540),head,list,checks,actions,settings);
        list.KeyDown+=(_,e)=>{
            if(e.KeyData!=Keys.Enter || Selected==null)return;
            e.SuppressKeyPress=true;
            Run(ShowJob);
        };
        Reload();
    }

    private static string Receipt(string status)=>status switch{
        "prepared"=>I18n.Get("Prepared", "e7d6b0b3d0c1"),"accepted"=>I18n.Get("Servers accepted", "f85b979e848b"),"rejected"=>I18n.Get("Rejected", "a9148e8654e8"),"unknown"=>I18n.Get("Exit unclear", "61c56142fd44"),_=>"–"
    };
    private void Reload()
    {
        long? selected=Selected?.Sequence;
        var data=engine.Notices(filter.Checked);
        mail.Enabled=engine.NoticeMail().Configured;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach(var item in data.Entries.Reverse())
            {
                var row=new ListViewItem([item.At.ToLocalTime().ToString("g"),Engine.NoticeLabel(item.Kind),
                    item.Sequence.ToString(),Receipt(item.Mail)]){Tag=item,Name=item.Sequence.ToString()};
                list.Items.Add(row);
                if(item.Sequence==selected){row.Selected=true;row.Focused=true;}
            }
        }
        finally{list.EndUpdate();}
        list.FocusedItem?.EnsureVisible();
        status.Text=$"{data.Entries.Length} {I18n.Get("Events · Rest period suppresses clues. The course is maintained.", "70025082e4d7")}"+
            (data.Oldest>1?(" " + I18n.Get("Older entries have expired.", "d39dc9e8cae7")):"");
    }
    private DownloadItem Pick()=>engine.Snapshot().Jobs.SingleOrDefault(j=>j.Id==Selected?.TaskId)
        ??throw new FormatException(I18n.Get("Select an event with an existing order.", "77717e3f0bda"));
    private void Run(Action act){try{act();}catch(Exception error){status.Text=I18n.Display(error.Message);}}

    internal static Form MailSettings(Engine engine)
    {
        var form=new Form();
        ServicesWindow.Style(form,I18n.Get("Only to your own mailbox · SMTP via TLS", "41e42b6a73ba"),new Size(620,365));
        var table=ServicesWindow.Grid(form,6);
        table.RowStyles[4].Height=96;
        var host=new TextBox{Dock=DockStyle.Fill,PlaceholderText="SMTP-Hostname (Port 465)"};
        var address=new TextBox{Dock=DockStyle.Fill};
        var secret=new TextBox{Dock=DockStyle.Fill,UseSystemPasswordChar=true};
        var route=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,DisplayMember="Name"};
        var routes=engine.Snapshot().Profiles.Where(p=>p.Enabled && p.Type!="tor" && p.Id!=Engine.DirectRoute).ToArray();
        route.Items.AddRange(routes);
        var mailState=engine.NoticeMail();
        route.SelectedIndex=Array.FindIndex(routes,p=>p.Id==mailState.Route);
        ServicesWindow.Row(table,I18n.Get("Mail servers", "c5adc5fe8c0b"),host,0);
        ServicesWindow.Row(table,I18n.Get("Own e-mail", "d5d6d654ac75"),address,1);
        ServicesWindow.Row(table,I18n.Get("App password", "33c425b6b3a4"),secret,2);
        ServicesWindow.Row(table,I18n.Get("Fixed tunnel", "e1dd23a37c37"),route,3);
        var hint=new Label{Dock=DockStyle.Fill,Text=(mailState.Configured?(I18n.Get("An account is set up and fill in all fields to replace it.", "adbce959be81") + " "):"")+
            I18n.Get("Only single shipment after confirmation. Sign up with AUTH PLAIN via encrypted SMTP. No automatic shipment.", "7c83fd6984c1")};
        ServicesWindow.Row(table,"",hint,4);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        var save=new Button{AutoSize=true,Text=I18n.Get("Save", "f6b2ff39f540")};
        var remove=new Button{AutoSize=true,Text=I18n.Get("Remove account", "db9a30d7d3f3"),Enabled=mailState.Configured};
        buttons.Controls.AddRange([save,remove]);
        ServicesWindow.Row(table,"",buttons,5);
        save.Click+=(_,_)=>{
            try
            {
                if(route.SelectedItem is not ProfileView profile)throw new FormatException(I18n.Get("Select an active tunnel profile.", "2bf5ae44559f"));
                engine.ConfigureNoticeMail(host.Text,address.Text,secret.Text,profile.Id);
                form.Close();
            }
            catch(Exception error){MessageBox.Show(form,error.Message,form.Text);}
        };
        remove.Click+=(_,_)=>{
            if(MessageBox.Show(form,"Remove the stored mail account?",form.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)==DialogResult.Yes){
                    try{engine.RemoveNoticeMail();form.Close();}
                    catch(Exception error){hint.Text=I18n.Display(error.Message);}
                }
        };
        form.VisibleChanged+=(_,_)=>{if(!form.Visible)secret.Clear();};
        return form;
    }
}
