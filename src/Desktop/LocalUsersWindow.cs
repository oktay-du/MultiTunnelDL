using MultiTunnelDL.Core;

internal sealed class LocalUsersWindow:Form
{
    private readonly ListBox users=new(){Dock=DockStyle.Fill,IntegralHeight=false,AccessibleName=I18n.Get("Local users", "29f0976fc827")};
    private readonly TextBox edit=new(){Dock=DockStyle.Fill,MaxLength=48,AccessibleName=I18n.Get("New display name", "eacc5e0d0f52")};
    private readonly TextBox id=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Identifier for CLI, MCP and API", "f073f488352b")};
    private readonly Label hint=new(){AutoSize=true,UseMnemonic=false};
    internal LocalUser? Choice=>users.SelectedItem as LocalUser;

    internal LocalUsersWindow(bool choosing)
    {
        // A neutral startup dialog must not read appearance, caches or task history before selection.
        Text=choosing?I18n.Get("MultiTunnelDL · Selecting Users", "4af8c5af595d"):I18n.Get("MultiTunnelDL · Local users", "60df704eb545");
        StartPosition=choosing?FormStartPosition.CenterScreen:FormStartPosition.CenterParent;
        Font=new Font("Segoe UI",10);
        ClientSize=new(735,choosing?405:518);
        MinimumSize=new(580,380);
        MaximizeBox=false;
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(18),AutoScroll=true,ColumnCount=1,RowCount=8};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int row=0;row<8;row++)panel.RowStyles.Add(row==1?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        var description=new Label{AutoSize=true,UseMnemonic=false,Text=choosing?
            I18n.Get("Select the workspace for this session, each user has their own accounts, settings and orders.", "0fce7fb48108"):
            I18n.Get("New users start without your accounts, orders and tunnels, close completely to switch and restart MultiTunnelDL, only the active user can be renamed.", "f318bc8ec522")};
        users.Name="profileList";
        users.HorizontalScrollbar=true;
        id.Name="profileId";
        edit.Name="profileName";
        panel.Controls.Add(description,0,0);
        panel.Controls.Add(users,0,1);
        panel.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("User ID for --local-user", "9ab39bc0e6ec")},0,2);
        panel.Controls.Add(id,0,3);
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        var done=new Button{Text=choosing?I18n.Get("Cancel", "f7ff1178af20"):I18n.Get("Close", "b808f6e97075"),AutoSize=true,DialogResult=DialogResult.Cancel};
        var open=new Button{Text=I18n.Get("Open", "bc385a30b537"),AutoSize=true};
        var create=new Button{Text=I18n.Get("Adding Users", "49898bf17f12"),AutoSize=true};
        var locked=new Button{Text=I18n.Get("Adding with password …", "1af9a889d7c2"),AutoSize=true};
        var rename=new Button{Text=I18n.Get("Renamed active", "38acddf1b5cc"),AutoSize=true};
        done.Name="profileCancel";
        open.Name="profileOpen";
        create.Name="profileCreate";
        locked.Name="profileCreateLocked";
        rename.Name="profileRename";
        users.SelectedIndexChanged+=(_,_)=>{
            id.Text=Choice?.Id??"";
            open.Enabled=Choice!=null;
            if(!choosing)rename.Enabled=Choice?.Id==LocalUsers.Current().Id;
        };
        if(choosing)
        {
            actions.Controls.Add(open);
            AcceptButton=open;
            open.Click+=(_,_)=>{if(Choice!=null)DialogResult=DialogResult.OK;};
            users.DoubleClick+=(_,_)=>open.PerformClick();
        }
        else
        {
            edit.PlaceholderText=I18n.Get("Display name for new user or renaming", "7fd50fe5472c");
            panel.Controls.Add(edit,0,4);
            actions.Controls.AddRange([create,locked,rename]);
            locked.Click+=(_,_)=>CreateProtected();
            if(LocalUsers.PasswordProfile)panel.Controls.Add(SessionOptions(),0,7);
            create.Click+=(_,_)=>Apply(true);
            rename.Click+=(_,_)=>Apply(false);
        }
        actions.Controls.Add(done);
        CancelButton=done;
        hint.Text=I18n.Get("Local separation within the same Windows account. Autostart and browser handover are standard profiles. Open password profiles only in desktop.", "1847e5ec3477");
        panel.Controls.Add(hint,0,5);
        panel.Controls.Add(actions,0,6);
        RefreshUsers(choosing?null:LocalUsers.Current().Id);
        var sections=new List<Control>{users,id};
        if(!choosing)sections.Add(edit);
        sections.Add(actions);
        if(panel.GetControlFromPosition(0,7) is {} session)sections.Add(session);
        LocalFormAccess.Attach(this,panel,"profile",hint,sections.ToArray());
        Shown+=(_,_)=>users.Focus();
    }

    private void RefreshUsers(string? selected)
    {
        users.Items.Clear();
        users.Items.AddRange(LocalUsers.List());
        users.SelectedIndex=selected==null?0:users.Items.Cast<LocalUser>().ToList().FindIndex(u=>u.Id==selected);
    }

    private FlowLayoutPanel SessionOptions()
    {
        var box=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        var change=new Button{AutoSize=true,Text=I18n.Get("Change the password …", "bed634bc5f00")};
        var recovery=new Button{AutoSize=true,Text="Wiederherstellungscode …"};
        recovery.Click+=(_,_)=>{
            using var dialog=new LocalRecoveryWindow(false);
            dialog.ShowDialog(this);
            if(dialog.Changed)hint.Text=I18n.Get("New recovery code issued. Keep the code separately.", "8b4a584f27f8");
        };
        var session=new Button{Name="profileSessionOptions",AutoSize=true,Text=I18n.Get("Inactivity and notification …", "af18dbd770ee")};
        session.Click+=(_,_)=>{
            if(!LocalSessionGuard.AllowSettings(this))return;
            if(!TopLevel && TopLevelControl is MainWindow main){main.SettingsSection(I18n.Get("Sign-in", "32ddf6ae0bab"));return;}
            using var dialog=new SessionOptionsWindow();
            if(dialog.ShowDialog(this)==DialogResult.OK)hint.Text=I18n.Get("Session rules for the active profile are stored.", "3ab6db59449c");
        };
        var keys=new Button{AutoSize=true,Text=I18n.Get("FIDO2 key …", "66ec7a96a201")};
        keys.Click+=async(_,_)=>{
            using var dialog=new LocalSecurityKeysWindow();
            await SettingsNavigator.Edit(this,dialog);
            if(dialog.Changed)hint.Text=(LocalUsers.RequiresFido?$"{I18n.Get("FIDO2 active ·", "f73331c97b13")} {LocalUsers.SecurityKeyCount} {I18n.Get("Key.", "9f5092b99de4")} ":(I18n.Get("FIDO2 deactivated.", "97378beeeda4") + " "))+
                I18n.Get("Now issue a new recovery code.", "d56ed6a7e8bc");
        };
        box.Controls.AddRange([change,recovery,keys,session]);
        change.Click+=(_,_)=>{
            using var dialog=new LocalPasswordWindow(null,true);
            if(dialog.ShowDialog(this)==DialogResult.OK)hint.Text=I18n.Get("Password changed. If necessary, issue a new recovery code.", "19b919c71797");
        };
        return box;
    }

    private void CreateProtected()
    {
        if(string.IsNullOrWhiteSpace(edit.Text)){hint.Text=I18n.Get("First enter a display name.", "f66f5953a0da");edit.Focus();return;}
        using var dialog=new LocalPasswordWindow(edit.Text.Trim());
        if(dialog.ShowDialog(this)!=DialogResult.OK || dialog.Added is not {} next)return;
        edit.Clear();
        RefreshUsers(next.Id);
        hint.Text=I18n.Get("Password profile created. Select at the next normal start.", "e28e7152bd23");
    }

    private void Apply(bool create)
    {
        try
        {
            var next=create?LocalUsers.Create(edit.Text):LocalUsers.Rename(edit.Text);
            edit.Text="";
            RefreshUsers(next.Id);
            hint.Text=create?I18n.Get("User created. Selected at the next normal start.", "11cae0848afe"):I18n.Get("Display name changed. User ID and data are retained.", "a627e15920b4");
        }
        catch(Exception error){hint.Text=I18n.Display(error.Message);}
    }
}
