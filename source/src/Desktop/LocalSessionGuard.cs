using Microsoft.Win32;
using MultiTunnelDL.Core;

// Only this UI thread. No system-wide hooks. The download engine retains the
// open profile while the windows are hidden. Ending the session remains separate.
internal sealed class LocalSessionGuard:IMessageFilter,IDisposable
{
    private LocalSessionPolicy policy;
    private readonly Form window;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    private long last=Environment.TickCount64;
    private bool finishing,disposed,settingsLocked,authorizing,covered,filtering,subscribed;
    private volatile bool lockRequested;
    private SessionReminderWindow? reminder;
    private SessionLoginWindow? lockPrompt;
    private readonly List<Form> concealed=[];
    [ThreadStatic] private static LocalSessionGuard? current;
    internal static bool Covered=>current is {covered:true} or {finishing:true};
    internal static bool SettingsAvailable=>!Covered && current?.settingsLocked!=true;
    internal static void Apply(LocalSessionPolicy next)=>current?.Configure(next);
    internal static bool AllowSettings(Form owner)=>current?.EnterSettings(owner)??true;

    internal static bool ControllerInput()
    {
        if(current is not {} guard)return true;
        if(guard.finishing || guard.covered || guard.authorizing || guard.Expired())return false;
        guard.Touch();
        return true;
    }

    internal LocalSessionGuard(Form owner,LocalSessionPolicy options)
    {
        window=owner;
        policy=options;
        timer.Tick+=Tick;
        Configure(options);
        current=this;
    }

    private void Configure(LocalSessionPolicy next)
    {
        ClearWarning();
        policy=next;
        settingsLocked=false;
        last=Environment.TickCount64;
        if(subscribed!=policy.EndOnLock)
        {
            if(policy.EndOnLock)SystemEvents.SessionSwitch+=OnSessionSwitch;
            else SystemEvents.SessionSwitch-=OnSessionSwitch;
            subscribed=policy.EndOnLock;
        }
        if(window is MainWindow main)main.ApplyBossButtons(policy);
        bool watch=policy.Action!=IdleAction.Off || policy.BossKey && policy.BossShortcut;
        if(filtering!=watch)
        {
            if(watch)Application.AddMessageFilter(this);
            else Application.RemoveMessageFilter(this);
            filtering=watch;
        }
        timer.Enabled=policy.Action!=IdleAction.Off || subscribed;
    }

    internal static void ActivateBossKey()
    {
        if(current is not {} guard || !guard.policy.BossKey || !guard.ReadyForBoss())return;
        guard.ClearWarning();
        guard.Cover(true);
    }

    internal static void ActivateBossMode()
    {
        if(current is not {} guard || !guard.policy.BossMode || !guard.ReadyForBoss())return;
        if(guard.policy.ConfirmBossExit && MessageBox.Show(guard.window,
            I18n.Get("Quit MultiTunnelDL and pause the autostart until this profile is opened manually?", "efea09b5d474")+
            Environment.NewLine+"Ongoing downloads are interrupted.",
            "Boss Mode",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(!guard.ReadyForBoss())return;
        try{DesktopStartupPause.Pause();}
        catch(Exception error) when(error is not OutOfMemoryException){
            MessageBox.Show(guard.window,I18n.Get("The autostart pause could not be saved. The app remains open.", "2ea09bf0d972"),
                "Boss Mode",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return;
        }
        guard.Finish();
    }

    private bool ReadyForBoss()=>!disposed && !finishing && !covered && !authorizing && !lockRequested && !window.IsDisposed;

    private void OnSessionSwitch(object sender,SessionSwitchEventArgs args)
    {
        if(args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            lockRequested=true;
    }

    private bool Expired()=>lockRequested || !settingsLocked && policy.Due(Environment.TickCount64-last,false);

    public bool PreFilterMessage(ref Message m)
    {
        if(disposed || finishing || authorizing || covered)return false;
        if(m.Msg is 0x100 or 0x101 or 0x104 or 0x105 && m.WParam==(int)Keys.PrintScreen)return false;
        if(m.Msg==0x100 && policy.BossKey && policy.BossShortcut && m.WParam==(int)Keys.B &&
           Control.ModifierKeys==(Keys.Control|Keys.Shift) && Control.FromChildHandle(m.HWnd)?.FindForm()!=null)
        {
            // App-local key down only. Repeats after restoring cannot lock twice.
            if((m.LParam.ToInt64() & (1L<<30))==0)ActivateBossKey();
            return true;
        }
        if(m.Msg is 0x100 or 0x104 or 0x201 or 0x204 or 0x207 or 0x20A or 0x20B or 0x20E or 0x246)
        {
            if(Expired())return true; // Pending tick, never revive an expired session.
            if(reminder is {IsDisposed:false} note)
            {
                if(Control.FromChildHandle(m.HWnd)?.FindForm()==note)return false;
                if(m.Msg==0x100 && m.WParam==(int)Keys.F6)
                {
                    note.Activate();
                    note.FocusContinue();
                    return true;
                }
            }
            Touch();
        }
        return false;
    }

    private void ClearWarning()
    {
        var prior=reminder;
        reminder=null;
        if(prior is {IsDisposed:false})prior.Close();
    }

    private void Touch()
    {
        if(disposed || finishing || authorizing || covered || Expired())return;
        last=Environment.TickCount64;
        ClearWarning();
    }

    private bool EnterSettings(Form owner)
    {
        if(disposed || finishing || authorizing || covered || lockRequested)return false;
        if(!settingsLocked && !Expired())return true;
        if(policy.Action!=IdleAction.Settings)return false;
        settingsLocked=true;
        authorizing=true;
        try
        {
            using var dialog=new SessionLoginWindow(false);
            if(dialog.ShowDialog(owner)!=DialogResult.OK || !dialog.Verified || lockRequested || finishing)return false;
            last=Environment.TickCount64;
            settingsLocked=false;
            return true;
        }
        finally{authorizing=false;}
    }

    private void Tick(object? sender,EventArgs args)
    {
        if(disposed || finishing || window.IsDisposed)return;
        if(lockRequested){Finish();return;}
        if(covered){ConcealWindows();return;}
        if(authorizing || settingsLocked)return;
        long elapsed=Environment.TickCount64-last;
        if(policy.Due(elapsed,false)){RunAction();return;}
        if(policy.Warn(elapsed,false) && (reminder==null || reminder.IsDisposed))
        {
            reminder=new SessionReminderWindow(policy.Action,Touch,RunAction);
            if(Form.ActiveForm is {Visible:true,Enabled:true,IsDisposed:false,WindowState:not FormWindowState.Minimized} active)
                reminder.Show(active);
            else
            {
                // The main form can be minimized when the timer runs out.
                reminder.StartPosition=FormStartPosition.CenterScreen;
                reminder.ShowInTaskbar=true;
                reminder.Show();
            }
            reminder.Notify();
        }
    }

    private void ConcealWindows()
    {
        // Only MultiTunnelDL forms on this UI thread. Also handle a dialog that
        // finishes opening while an asynchronous operation is pending.
        var visible=Application.OpenForms.Cast<Form>().Where(f=>!f.IsDisposed && !f.InvokeRequired &&
            f.TopLevel && f.Visible && f!=reminder && f!=lockPrompt).ToArray();
        foreach(var form in visible)if(!concealed.Contains(form))concealed.Add(form);
        foreach(var form in visible.Reverse())form.Hide();
    }

    private void RunAction()
    {
        if(finishing || disposed || authorizing || covered || settingsLocked)return;
        ClearWarning();
        if(lockRequested || policy.Action==IdleAction.Exit){Finish();return;}
        if(policy.Action==IdleAction.Settings)
        {
            settingsLocked=true;
            if(window is MainWindow main)main.LeaveProtectedSettings();
            return;
        }
        if(policy.Action==IdleAction.Lock)Cover(false);
    }

    private void Cover(bool boss)
    {
        covered=true;
        timer.Enabled=true;
        var prior=Form.ActiveForm;
        var focus=prior==null?null:DesktopAccess.Descendants(prior).FirstOrDefault(c=>c.Focused);
        bool verified=false;
        try
        {
            if(window is MainWindow main)
            {
                main.HideDownloadNotices();
                if(boss)main.BossDownloadCeiling(policy.BossBytesPerSecond);
            }
            // Use a nested modal loop so existing modal editors can be restored
            // before their own ShowDialog loop resumes. No independent owner here.
            ConcealWindows();
            using var login=new SessionLoginWindow(true);
            if(boss && policy.MinimizeBossLogin)login.WindowState=FormWindowState.Minimized;
            lockPrompt=login;
            verified=login.ShowDialog()==DialogResult.OK && login.Verified && !lockRequested && !finishing;
            if(!verified)return;
            if(boss && window is MainWindow resumed)resumed.BossDownloadCeiling(0);
            settingsLocked=false;
            timer.Enabled=policy.Action!=IdleAction.Off || subscribed;
            last=Environment.TickCount64;
            foreach(var form in concealed)
                if(!form.IsDisposed && !form.Disposing)form.Visible=true;
            if(prior is {IsDisposed:false,Visible:true})prior.Activate();
            if(focus is {IsDisposed:false,CanFocus:true})focus.Focus();
            covered=false;
        }
        finally
        {
            lockPrompt=null;
            concealed.Clear();
            if(!verified || covered)Finish();
        }
    }

    private void Finish()
    {
        if(finishing || disposed)return;
        finishing=true;
        timer.Stop();
        ClearWarning();
        if(window is MainWindow main)main.HideDownloadNotices();
        foreach(var form in Application.OpenForms.Cast<Form>().Reverse().ToArray())
        {
            if(form.IsDisposed || form==window || form.InvokeRequired || !form.TopLevel)continue;
            form.Hide();
            form.Close();
        }
        if(!window.IsDisposed)
        {
            window.Hide();
            window.Close();
        }
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(subscribed)SystemEvents.SessionSwitch-=OnSessionSwitch;
        if(filtering)Application.RemoveMessageFilter(this);
        if(current==this)current=null;
        ClearWarning();
        timer.Dispose();
    }
}

internal sealed class SessionReminderWindow:Form
{
    private readonly Label message=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(420,0)};
    private readonly Button yes=new(){Name="sessionContinue",Text=I18n.Get("&Yes, continue", "fbfff34e47fd"),AutoSize=true,MinimumSize=new Size(125,44)};
    protected override bool ShowWithoutActivation=>true;
    internal void FocusContinue()=>yes.Focus();

    internal SessionReminderWindow(IdleAction action,Action extend,Action now)
    {
        bool close=action==IdleAction.Exit;
        Text=OfflineTestGuard.IsSealed?I18n.Get("Sandbox test · Continue session?", "520686ddba8f"):I18n.Get("Continuing the session?", "8a5d64376227");
        StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        ControlBox=false;
        ShowInTaskbar=false;
        AutoSize=true;
        AutoSizeMode=AutoSizeMode.GrowAndShrink;
        var layout=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,ColumnCount=1,Padding=new Padding(14)};
        message.Text=(OfflineTestGuard.IsSealed?(I18n.Get("Sandbox test. Simulated inactivity. Only the test app is affected.", "3c64e9b087a7") + " "):"")+
            (close?I18n.Get("MultiTunnelDL will be terminated in 30 seconds or less due to inactivity.", "15e0e63649ff"):
            I18n.Get("MultiTunnelDL is blocked in 30 seconds at most due to inactivity.", "2dca1821c565"))+
            (" " + I18n.Get("Continue session? F6 switches to Yes and No.", "fd374e130637"));
        message.AccessibleName=message.Text;
        message.Name="sessionWarning";
        message.AccessibleRole=AccessibleRole.StaticText;
        message.LiveSetting=System.Windows.Forms.Automation.AutomationLiveSetting.Assertive;
        var no=new Button{Name="sessionNow",Text=close?I18n.Get("&No, now end", "611171ff5aa4"):I18n.Get("&No, now lock", "fa3f6a72c9f8"),AutoSize=true,MinimumSize=new Size(125,44)};
        yes.Click+=(_,_)=>extend();
        no.Click+=(_,_)=>now();
        AcceptButton=yes;
        layout.Controls.Add(message);
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        actions.Controls.AddRange([yes,no]);
        layout.Controls.Add(actions);
        Controls.Add(layout);
    }

    internal void Notify()
    {
        if(!Visible || !IsHandleCreated)return;
        BeginInvoke(()=>
        {
            if(IsDisposed || Disposing || !Visible || !message.IsHandleCreated || Owner!=null && Owner!=Form.ActiveForm)return;
            DesktopAccess.Notify(Owner,message.Text,urgent:true);
            message.AccessibilityObject.RaiseLiveRegionChanged();
        });
    }
}
