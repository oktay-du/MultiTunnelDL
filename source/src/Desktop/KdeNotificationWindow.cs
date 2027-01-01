using MultiTunnelDL.Core;

internal sealed class KdeNotificationWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Device notifications", "cc4a67eea925")};
    private readonly TextBox details=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,AccessibleName="Benachrichtigungstext"};
    private readonly ComboBox actions=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=200,AccessibleName=I18n.Get("Notification actions offered", "e16cb4a744c0")};
    private readonly Button refresh=MainWindow.Button(I18n.Get("Search …", "91de6d0e3c7d")),dismiss=MainWindow.Button(I18n.Get("Close …", "60b763a4e681")),reply=MainWindow.Button(I18n.Get("Answers …", "31d9875e1f98")),
        apply=MainWindow.Button(I18n.Get("Carry out the action …", "910f3f4c4665")),send=MainWindow.Button(I18n.Get("Send an app note …", "f40f521f3874"));
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Notification status", "8e0e6914d6fc")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=450};
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;
    private string[] revisions=[];
    internal KdeNotificationWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;ServicesWindow.Style(this,I18n.Get("KDE Connect · Notifications", "fd316576f66d"),new Size(870,560));
        MinimumSize=new Size(560,380);
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),135);list.Columns.Add(I18n.Get("Application", "239a8e5fafbe"),180);list.Columns.Add(I18n.Get("Title", "abcafc82daaf"),500);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(820,460),SplitterDistance=265};
        split.Panel1.Controls.Add(list);split.Panel2.Controls.Add(details);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(6)};
        bar.Controls.AddRange([refresh,dismiss,reply,actions,apply,send,status]);
        Controls.Add(split);Controls.Add(bar);
        list.SelectedIndexChanged+=(_,_)=>Selection();
        refresh.Click+=async(_,_)=>await Run(()=>engine.KdeNotificationControl(new(session,"refresh",Confirm:true),lifetime.Token));
        dismiss.Click+=async(_,_)=>await Act("dismiss");
        apply.Click+=async(_,_)=>await Act("action",actions.SelectedItem as string);
        reply.Click+=async(_,_)=>{if(Selected() is {} row&&DeviceSharingWindow.AskText(this,(I18n.Get("Reply to", "247cbda4110c") + " ")+row.Application) is {} value)await Act("reply",value);};
        send.Click+=async(_,_)=>await Send();
        actions.SelectedIndexChanged+=(_,_)=>Buttons();
        timer.Tick+=(_,_)=>RefreshRows();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        RefreshRows();
    }
    private KdeNotificationView? Selected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as KdeNotificationView:null;
    private void RefreshRows()
    {
        if(IsDisposed)return;
        try
        {
            var value=engine.KdeCurrent();
            if(LocalUsers.Locked||LocalSessionGuard.Covered||value.Id!=session||value.State!="connected"||!value.Paired){Close();return;}
            var rows=value.ReceivesNotifications?engine.KdeNotifications(new(session,true)):[];
            var ids=rows.Select(row=>row.Id+row.Revision).ToArray();
            if(!ids.SequenceEqual(revisions))
            {
                string? selected=Selected()?.Id;list.BeginUpdate();list.Items.Clear();
                foreach(var row in rows)list.Items.Add(new ListViewItem([row.Time.ToLocalTime().ToString("g"),row.Application,row.Title]){Tag=row,Selected=row.Id==selected});
                list.EndUpdate();revisions=ids;Selection();
            }
            Buttons();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void Selection()
    {
        var row=Selected();details.Text=row==null?"":row.Title+Environment.NewLine+row.Text;
        actions.Items.Clear();if(row!=null)actions.Items.AddRange(row.Actions);
        if(actions.Items.Count>0)actions.SelectedIndex=0;Buttons();
    }
    private void Buttons()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var view=engine.KdeCurrent();var row=Selected();var capabilities=view.RemoteCapabilities??[];
        refresh.Enabled=!busy&&view.ReceivesNotifications&&capabilities.Contains("kdeconnect.notification.request");
        dismiss.Enabled=refresh.Enabled&&row?.Clearable==true;
        reply.Enabled=!busy&&row?.CanReply==true&&capabilities.Contains("kdeconnect.notification.reply");
        apply.Enabled=!busy&&row!=null&&actions.SelectedIndex>=0&&capabilities.Contains("kdeconnect.notification.action");
        send.Enabled=!busy&&view.SharesNotifications&&capabilities.Contains("kdeconnect.notification");
    }
    private bool Confirm(string message)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,message,"KDE Connect",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private async Task Act(string command,string? value=null)
    {
        var row=Selected();if(row==null)return;
        string prompt=command switch{"dismiss"=>I18n.Get("Close this notification on the device?", "0c3a805da371"),"reply"=>I18n.Get("Send a reply?", "220731948dc8"),_=>I18n.Get("Performing the offered action?", "177f58f613c4")};
        if(!Confirm(prompt+"\n"+row.Application+" · "+row.Title+(value!=null?"\n"+value:"")))return;
        await Run(()=>engine.KdeNotificationControl(new(session,command,row.Id,row.Revision,value,true),lifetime.Token));
    }
    private async Task Send()
    {
        string? title=DeviceSharingWindow.AskText(this,I18n.Get("Title of the App Notice", "175ba8d3bf61"));if(title==null)return;
        string? text=DeviceSharingWindow.AskText(this,I18n.Get("Text of the app note", "9a07b12cbadc"));if(text==null)return;
        if(Confirm((I18n.Get("Send this message to the coupled device?", "b31fa537efcb") + "\n")+title+"\n"+text))
            await Run(()=>engine.SendKdeNotification(new(session,title,text,true),lifetime.Token));
    }
    private async Task Run(Func<Task<bool>> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;Buttons();
        try{if(await action()&&!IsDisposed)status.Text=I18n.Get("Request sent.", "ea52b9672559");}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)RefreshRows();}
    }
}
