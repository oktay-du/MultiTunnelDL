using MultiTunnelDL.Core;

internal sealed class SessionLoginWindow:Form
{
    private readonly TextBox password=new(){Name="sessionPassword",UseSystemPasswordChar=true,
        AccessibleName=I18n.Get("Password of the active profile", "86ef1c027510"),MaxLength=256,Dock=DockStyle.Top};
    private readonly Button verify=new(){Name="sessionVerify",AutoSize=true,MinimumSize=new Size(125,44)};
    private readonly Button cancel=new(){Name="sessionCancel",AutoSize=true,MinimumSize=new Size(125,44)};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(490,0)};
    private readonly bool whole;
    private bool busy;
    internal bool Verified{get;private set;}

    internal SessionLoginWindow(bool full)
    {
        whole=full;
        bool profile=LocalUsers.PasswordProfile;
        Text=whole?I18n.Get("MultiTunnelDL · App locked down", "92d0183c604a"):I18n.Get("MultiTunnelDL · Unlock settings", "3b587e618b76");
        StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new(554,345);
        Font=new Font("Segoe UI",10);
        ShowInTaskbar=whole;
        MinimizeBox=whole;
        var panel=new TableLayoutPanel{ColumnCount=1,AutoSize=true,Padding=new Padding(18)};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        string what=whole?I18n.Get("The app is blocked. Downloads continue in the background.", "7df5cd200901"):I18n.Get("For the settings, a new registration is necessary.", "724f784e767d");
        string method=profile?(LocalUsers.RequiresFido?I18n.Get("Use profile password and registered FIDO2 keys.", "9e673cd62fbb"):I18n.Get("Enter the profile password.", "ac81fdbe5929")):
            I18n.Get("Confirm Hello with Windows. Enter the PIN only in the Windows dialog.", "498189374179");
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new(490,0),Text=what+Environment.NewLine+method});
        if(profile)panel.Controls.Add(password);
        verify.Text=profile?I18n.Get("& unlocking", "66df23836096"):I18n.Get("Confirm with &Windows Hello", "fdd7ec0ac0b8");
        cancel.Text=whole?I18n.Get("App & End …", "aee76e50c18f"):I18n.Get("& Cancellation", "ca474d6105ee");
        if(!whole){cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;}
        else cancel.Click+=(_,_)=>Close();
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        bar.Controls.AddRange([verify,cancel]);
        panel.Controls.Add(bar);
        panel.Controls.Add(status);
        LocalFormAccess.Attach(this,panel,"sessionLogin",status,profile?(Control)password:verify,bar);
        verify.Click+=async (_,_)=>await Submit();
        AcceptButton=verify;
        ActiveControl=profile?(Control)password:verify;
        Shown+=(_,_)=>{if(WindowState!=FormWindowState.Minimized){if(profile)password.Focus();else verify.Focus();}};
        FormClosing+=(_,args)=>{
            if(args.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing or CloseReason.ApplicationExitCall)return;
            if(busy){args.Cancel=true;return;}
            if(whole && !Verified && args.CloseReason==CloseReason.UserClosing)
                args.Cancel=MessageBox.Show(this,"End MultiTunnelDL and interrupt ongoing downloads?",
                    "Ending the app?",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes;
        };
        FormClosed+=(_,_)=>LocalFormAccess.Wipe(password);
        if(!profile)Disposed+=(_,_)=>password.Dispose();
    }

    private async Task Submit()
    {
        if(busy || Verified)return;
        busy=true;
        verify.Enabled=cancel.Enabled=false;
        bool ok=false;
        try
        {
            status.Text=I18n.Get("Notification is examined …", "d315bec0c29f");
            if(LocalUsers.PasswordProfile)
            {
                var secret=password.Text;
                LocalFormAccess.Wipe(password);
                LocalUsers.Reauthenticate(secret,Handle);
                ok=true;
            }
            else
            {
                ok=await LocalUsers.VerifyWindowsAsync(Handle);
                if(!ok && !IsDisposed)status.Text=I18n.Get("No confirmation. Check if Windows Hello is available.", "c037760ff2e5");
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(!IsDisposed)status.Text=I18n.Get("Failed to register. Please try again.", "4249aecd839e");
        }
        finally
        {
            busy=false;
            if(!IsDisposed){
                LocalFormAccess.Wipe(password);
                verify.Enabled=cancel.Enabled=true;
            }
        }
        if(IsDisposed)return;
        if(ok){Verified=true;DialogResult=DialogResult.OK;}
        else if(LocalUsers.PasswordProfile)password.Focus();
        else verify.Focus();
    }
}

internal sealed class SessionOptionsWindow:Form
{
    private readonly ComboBox action=new(){Name="idleAction",AccessibleName=I18n.Get("Action in case of inactivity", "07965c917da3"),
        DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
    private readonly NumericUpDown minutes=new(){Name="idleMinutes",Width=130,Minimum=1,Maximum=1440,
        AccessibleName=I18n.Get("Minutes without input in MultiTunnelDL", "fb8b9bd6c1d4")};
    private readonly CheckBox key=new(){Name="enableBossKey",AutoSize=true,Text=I18n.Get("Show Boss & Key in the header", "e97dc4b0cd25")};
    private readonly CheckBox shortcut=new(){Name="bossShortcut",AutoSize=true,Text=I18n.Get("Ctrl+Shift+B in MultiTunnelDL", "bd1cdc00b592")};
    private readonly CheckBox minimize=new(){Name="bossMinimize",AutoSize=true,Text=I18n.Get("Minimize login to the taskbar", "9ba1960a0966")};
    private readonly NumericUpDown rate=new(){Name="bossRate",Minimum=0,Maximum=8000,DecimalPlaces=2,
        Increment=0.25m,Width=125,AccessibleName=I18n.Get("Shared download limit on Boss Key in Mbit/s", "a1684f866799")};
    private readonly CheckBox exit=new(){Name="enableBossMode",AutoSize=true,Text=I18n.Get("Show Boss & Mode in the header", "41ec4305b7bd")};
    private readonly CheckBox confirm=new(){Name="bossConfirm",AutoSize=true,Text=I18n.Get("Ask them before they leave.", "a5b4d47239c7")};
    private readonly CheckBox end=new(){Name="endOnLock",AutoSize=true,Text=I18n.Get("End when locking Windows", "0af25e6fe0fb")};
    private readonly Label info=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(500,0)};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(500,0)};
    private readonly Button save=new(){Name="sessionSave",Text=I18n.Get("& Storage", "91a1e47afbcf"),AutoSize=true,MinimumSize=new Size(125,44)};
    private readonly Button cancel=new(){Name="sessionDiscard",Text=I18n.Get("& Cancellation", "ca474d6105ee"),AutoSize=true,DialogResult=DialogResult.Cancel,MinimumSize=new Size(125,44)};
    private bool busy;
    internal SessionOptionsWindow()
    {
        var previous=LocalSessionPolicy.Read();
        Text=I18n.Get("Inactivity and notification", "d0e19eb23de1");
        StartPosition=FormStartPosition.CenterParent;
        ClientSize=new(598,655);
        Font=new Font("Segoe UI",10);
        var panel=new TableLayoutPanel{ColumnCount=1,AutoSize=true,Padding=new Padding(18)};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        panel.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("After a time without input in MultiTunnelDL", "be90db694f97")});
        action.Items.AddRange([I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Only lock settings", "2eca7939c61f"),I18n.Get("Blocking the entire app", "1533646f8f4c"),I18n.Get("Ending the App", "8a838dae1c13")]);
        action.SelectedIndex=(int)previous.Action;
        action.SelectedIndexChanged+=(_,_)=>Explain();
        panel.Controls.Add(action);
        var row=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top};
        minutes.Value=previous.IdleMinutes>0?previous.IdleMinutes:15;
        row.Controls.AddRange([minutes,new Label{AutoSize=true,Text=I18n.Get("Minutes", "135cc4d303fb"),Margin=new Padding(3,7,3,0)}]);
        panel.Controls.Add(row);
        panel.Controls.Add(info);
        if(LocalUsers.PasswordProfile){
            end.Checked=previous.EndOnLock;
            end.AccessibleDescription=I18n.Get("Separate rule. Locking Windows will terminate the app immediately, even when the time limit is off.", "e271c0fcd039");
            panel.Controls.Add(end);
        }
        key.Checked=previous.BossKey;
        shortcut.Checked=previous.BossShortcut;
        minimize.Checked=previous.MinimizeBossLogin;
        rate.Value=previous.BossDownloadMbps;
        exit.Checked=previous.BossMode;
        confirm.Checked=previous.ConfirmBossExit;
        key.CheckedChanged+=(_,_)=>EnableBossOptions();
        exit.CheckedChanged+=(_,_)=>EnableBossOptions();
        EnableBossOptions();
        var throttle=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top,WrapContents=true};
        throttle.Controls.AddRange([rate,new Label{AutoSize=true,Text=I18n.Get("Mbit/s total (0 for no additional limit)", "f8997e85fcc5"),Margin=new Padding(3,7,3,0)}]);
        var keyHint=new Label{AutoSize=true,MaximumSize=new Size(500,0),Text=(I18n.Get("Hides and blocks all app windows. Downloads continue.", "e5f1fb340c25") + " ")+
            (LocalUsers.PasswordProfile?I18n.Get("Use the active profile to unlock.", "bc8349c6755d"):I18n.Get("To unlock, Windows Hello is required.", "edad00b0e073"))};
        var exitHint=new Label{AutoSize=true,MaximumSize=new Size(500,0),Text=I18n.Get("Quit the app and stop downloads. Autostart pauses until you open the app yourself", "b4c7e52da13f")+
            (LocalUsers.PasswordProfile?(" " + I18n.Get("Sign up for this profile.", "09c93516a392")):I18n.Get("Without a password, manual opening is sufficient.", "9b9d2a909d61"))};
        key.AccessibleDescription=keyHint.Text;
        exit.AccessibleDescription=exitHint.Text;
        key.Margin=exit.Margin=new Padding(3,14,3,3);
        panel.Controls.AddRange([key,keyHint,throttle,shortcut,minimize,exit,exitHint,confirm]);
        var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top,WrapContents=true};
        bar.Controls.AddRange([save,cancel]);
        panel.Controls.Add(bar);
        panel.Controls.Add(status);
        Explain();
        save.Click+=async (_,_)=>await Save();
        LocalFormAccess.Attach(this,panel,"idleOptions",status,action,row,key,exit,bar);
        CancelButton=cancel;
        FormClosing+=(_,args)=>{if(busy && args.CloseReason==CloseReason.UserClosing)args.Cancel=true;};
        Shown+=(_,_)=>action.Focus();
    }

    private void EnableBossOptions()
    {
        key.Enabled=exit.Enabled=!busy;
        rate.Enabled=shortcut.Enabled=minimize.Enabled=!busy && key.Checked;
        confirm.Enabled=!busy && exit.Checked;
    }

    private void Explain()
    {
        var mode=(IdleAction)action.SelectedIndex;
        minutes.Enabled=mode!=IdleAction.Off;
        string login=LocalUsers.PasswordProfile?I18n.Get("Sign up with the active password profile.", "63437e493c2e"):I18n.Get("Sign up via Windows Hello. Confirm availability when you save.", "191b486d0607");
        info.Text=mode switch{
            IdleAction.Settings=>(I18n.Get("The settings page closes without warning, the next access requires login, and downloads remain visible.", "4feba53e1f44") + " ")+login,
            IdleAction.Lock=>(I18n.Get("The app gets hidden. Downloads continue. About 30 seconds before, you can go ahead with Yes or lock immediately with No.", "bcd845e81f86") + " ")+login,
            IdleAction.Exit=>I18n.Get("The app will end, downloads will be interrupted and open input may be lost, and about 30 seconds before that you can continue with Yes or stop immediately with No.", "115ad783ee65"),
            _=>I18n.Get("No action in inactivity. That's the default.", "c676e48e96a3")
        };
        info.AccessibleName=info.Text;
        info.LiveSetting=System.Windows.Forms.Automation.AutomationLiveSetting.Polite;
        if(info.IsHandleCreated && info.Visible)info.AccessibilityObject.RaiseLiveRegionChanged();
    }

    private async Task Save()
    {
        if(busy || action.SelectedIndex<0)return;
        var mode=(IdleAction)action.SelectedIndex;
        var policy=new LocalSessionPolicy(end.Checked,mode==IdleAction.Off?0:(int)minutes.Value){
            WhenIdle=mode,BossKey=key.Checked,BossShortcut=shortcut.Checked,MinimizeBossLogin=minimize.Checked,
            BossDownloadMbps=rate.Value,BossMode=exit.Checked,ConfirmBossExit=confirm.Checked
        };
        busy=true;
        EnableBossOptions();
        save.Enabled=action.Enabled=minutes.Enabled=end.Enabled=cancel.Enabled=false;
        try{
            if(!LocalUsers.PasswordProfile && policy.NeedsLogin && !await LocalUsers.VerifyWindowsAsync(Handle))
            {
                if(!IsDisposed)status.Text=I18n.Get("No confirmation by Windows Hello. The previous rules remain.", "6b314aa427d6");
                return;
            }
            if(IsDisposed || !Visible || !LocalSessionGuard.SettingsAvailable)return;
            policy.Save();
            LocalSessionGuard.Apply(policy);
            DialogResult=DialogResult.OK;
            if(!TopLevel)Close();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){
            if(!IsDisposed)status.Text=I18n.Get("The session rule could not be stored. Please check the registration.", "12eefb8c1d32");
        }
        finally{
            busy=false;
            if(!IsDisposed){
                save.Enabled=action.Enabled=end.Enabled=cancel.Enabled=true;
                EnableBossOptions();
                minutes.Enabled=mode!=IdleAction.Off;
            }
        }
    }
}
