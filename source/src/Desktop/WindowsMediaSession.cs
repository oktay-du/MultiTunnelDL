using System.Runtime.InteropServices;
using Microsoft.Win32;
using MultiTunnelDL.Core;

internal sealed record WindowsMediaState(bool Playing,bool Video,bool CanSeek,bool CanNext,bool CanPrevious,
    int Position,int Duration,string Title,string? Artist=null,string? Album=null,bool Private=false);

// The native event queue is polled on the same UI thread that opened the
// top-level window. No external command may activate a locked profile.
internal sealed class WindowsMediaSession:IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Open(nint owner,out nint session);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]private delegate int Update(nint session,
        int state,int flags,int video,string title,string artist,string album,long position,long duration);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Poll(nint session,out int action,out long position);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Close(nint session);
    private readonly Form owner;
    private readonly Engine engine;
    private readonly string kdePlayerId="MultiTunnelDL "+Guid.NewGuid().ToString("N")[..8];
    private readonly Func<WindowsMediaState?> snapshot;
    private readonly Action<int,long> command;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private nint native,window;
    private string mode="controls";
    private string? profile;
    private long lastUpdate,nextSettings;
    private WindowsMediaState? last;
    private bool unavailable,disposed;
    private volatile bool windowsLocked;
    private bool subscribed;

    internal WindowsMediaSession(Form owner,Func<WindowsMediaState?> snapshot,Action<int,long> command,Engine engine)
    {
        this.owner=owner;this.snapshot=snapshot;this.command=command;this.engine=engine;
        timer.Tick+=(_,_)=>Refresh();
        try{SystemEvents.SessionSwitch+=SessionChanged;subscribed=true;}
        catch(Exception error) when(error is InvalidOperationException or ExternalException){}
        timer.Start();
    }
    private void SessionChanged(object sender,SessionSwitchEventArgs args)
    {
        if(args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect)
            windowsLocked=true;
        else if(args.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect)
            windowsLocked=false;
    }
    private void Refresh()
    {
        if(disposed || owner.IsDisposed)return;
        try
        {
            if(windowsLocked || LocalSessionGuard.Covered || LocalUsers.Locked || !owner.IsHandleCreated)
            {Disable();engine.RemoveKdeLocalPlayer(kdePlayerId);return;}
            long now=Environment.TickCount64;
            if(profile!=Storage.Root)
            {
                Disable();profile=Storage.Root;nextSettings=0;
            }
            if(now>=nextSettings)
            {
                mode=TheaterCatalog.WindowsMediaMode();
                nextSettings=now+2000;
            }
            var available=snapshot();
            RefreshKde(available);
            var state=mode=="off"?null:available;
            if(state==null){Disable();return;}
            if(unavailable)return;
            if(native==0 || window!=owner.Handle)
            {
                Disable();
                Check(LocalVision.Function<Open>("MediaControlsOpen")(owner.Handle,out native));
                window=owner.Handle;
            }
            if(mode!="details" || state.Private)
                state=state with{Title=state.Video?"Video in MultiTunnelDL":"Audio in MultiTunnelDL",Artist=null,Album=null};
            var prior=last;
            if(prior==null || (prior with{Position=state.Position})!=state || Math.Abs((long)state.Position-prior.Position)>15000 ||
                now-lastUpdate>=5000)
            {
                int flags=(state.CanNext?1:0)|(state.CanPrevious?2:0)|(state.CanSeek?4:0);
                Check(LocalVision.Function<Update>("MediaControlsUpdate")(native,state.Playing?1:2,flags,state.Video?1:0,
                    Text(state.Title),Text(state.Artist),Text(state.Album),Math.Clamp(state.Position,0,604800000),
                    Math.Clamp(state.Duration,0,604800000)));
                last=state;lastUpdate=now;
            }
            for(int index=0;index<16;index++)
            {
                int result=LocalVision.Function<Poll>("MediaControlsPoll")(native,out int action,out long position);
                Check(result);
                if(result!=0 || action==0)break;
                if(windowsLocked || LocalSessionGuard.Covered || !LocalSessionGuard.ControllerInput()){Disable();break;}
                command(action,position);
                lastUpdate=0;
                if(native==0)break;
                if(snapshot()==null){Disable();break;}
            }
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            Disable();
            // The optional Windows bridge can be absent in an older build.
            // Playback continues using the in-app controls.
            unavailable=true;
        }
    }
    private void RefreshKde(WindowsMediaState? available)
    {
        if(available==null||!owner.Visible||!engine.KdeLocalPlayerInterested)
        {engine.RemoveKdeLocalPlayer(kdePlayerId);return;}
        var state=available;
        engine.UpdateKdeLocalPlayer(new(kdePlayerId,Storage.Root,state.Playing,state.Video,state.CanSeek,state.CanNext,state.CanPrevious,
            state.Position,state.Duration,state.Title,state.Artist,state.Album,state.Private),Form.ActiveForm==owner);
        for(int i=0;i<8;i++)
        {
            var pending=engine.TakeKdeLocalPlayerCommand(kdePlayerId);
            if(pending==null)break;
            if(!LocalSessionGuard.ControllerInput())break;
            var current=snapshot();if(current==null)break;
            int action=pending.Action switch
            {
                "play"=>1,"pause"=>2,"toggle"=>current.Playing?2:1,"stop"=>3,
                "next" when current.CanNext=>7,"previous" when current.CanPrevious=>8,
                "position" when current.CanSeek&&pending.Value.HasValue=>20,_=>0
            };
            if(action!=0)command(action,Math.Clamp(pending.Value??0,0,current.Duration));
        }
    }
    private static void Check(int result){if(result<0)Marshal.ThrowExceptionForHR(result);}
    private static string Text(string? value)=>TvLibrary.Title(value,256);
    internal void Disable()
    {
        var handle=native;native=0;window=0;last=null;lastUpdate=0;
        if(handle==0)return;
        try{_=LocalVision.Function<Close>("MediaControlsClose")(handle);}
        catch(Exception error) when(error is not OutOfMemoryException){}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;timer.Stop();timer.Dispose();
        if(subscribed)SystemEvents.SessionSwitch-=SessionChanged;
        engine.RemoveKdeLocalPlayer(kdePlayerId);
        Disable();
    }
    internal static void Configure(Form owner)
    {
        if(MainWindow.OpenSection(owner,I18n.Get("Windows media controls", "96b2a02d4933")))return;
        if(!LocalSessionGuard.AllowSettings(owner))return;
        using var form=Options();form.ShowDialog(owner);
    }
    internal static Form Options()
    {
        var form=new Form();
        ServicesWindow.Style(form,I18n.Get("Windows media controls", "96b2a02d4933"),new Size(660,245));
        var grid=ServicesWindow.Grid(form,3);
        var choices=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=385,AccessibleName=I18n.Get("Windows media controls", "96b2a02d4933")};
        choices.Items.AddRange([I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Only general title control", "88d93cfa046b"),I18n.Get("Control and media information", "788fcd13e081")]);
        choices.SelectedIndex=TheaterCatalog.WindowsMediaMode() switch{"off"=>0,"details"=>2,_=>1};
        ServicesWindow.Row(grid,"Windows",choices,0);
        var note=new Label{Dock=DockStyle.Fill,UseMnemonic=false,Text=I18n.Get("Control playback via Windows media buttons and system display. With the app locked, the session is hidden. Private media shows a general title.", "e33804379d52")};
        grid.RowStyles[1].Height=70;grid.Controls.Add(note,0,1);grid.SetColumnSpan(note,2);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(form,grid,save,2);
        save.Click+=(_,_)=>{
            try{
                TheaterCatalog.SetWindowsMediaMode(choices.SelectedIndex switch{0=>"off",2=>"details",_=>"controls"});
                if(!form.TopLevel)note.Text=I18n.Get("Windows media control.", "a10071754608");
            }catch(Exception e) when(e is not OutOfMemoryException){note.Text=I18n.Display(e.Message);}
        };
        return form;
    }
}
