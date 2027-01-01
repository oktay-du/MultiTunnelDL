using MultiTunnelDL.Core;

// The radio session is owned by the desktop UI thread. A transfer dialog
// may retain it after the device-selection window has closed.
internal sealed class WindowsDirectLease:IDisposable
{
    private readonly Engine engine;
    private readonly string profile,id;
    private readonly long deadline;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private WindowsDirectSession? session;
    private Func<bool>? transferActive;
    internal WindowsDirectEndpoint[] Endpoints{get;}
    internal bool Active=>session!=null;

    internal WindowsDirectLease(Engine engine,string profile,string id,WindowsDirectSession session,long deadline,
        WindowsDirectEndpoint[] endpoints)
    {
        this.engine=engine;this.profile=profile;this.id=id;this.session=session;this.deadline=deadline;
        Endpoints=endpoints.ToArray();
        timer.Tick+=(_,_)=>Poll();timer.Start();
    }

    internal bool Includes(string adapter,string peer,string? adapterId)=>
        Endpoints.Any(value=>value.Adapter==adapter&&value.Peer==peer&&(adapterId==null||value.AdapterId==adapterId));
    internal void ReleaseWhenTransferEnds(Func<bool> active)
    {
        transferActive=active;
        try{if(!active())End(null);}
        catch(Exception error)when(error is not OutOfMemoryException){End(error.Message);}
    }

    private void Poll()
    {
        if(session==null)return;
        if(LocalSessionGuard.Covered||!engine.WindowsDeviceAllowed(profile,false))
        {End(null);return;}
        if(Environment.TickCount64>=deadline){End("Wi-Fi Direct session has expired.");return;}
        try
        {
            if(transferActive!=null&&!transferActive()){End(null);return;}
            foreach(var command in engine.TakeWindowsDirectCommands(id))
                if(command.Action=="stop"){End(null);return;}
            var state=session.Current();
            string? issue=WindowsDevices.DirectIssue(state);
            engine.SetWindowsDirectState(id,state,issue);
            if(state.Phase is 6 or 7||issue!=null)
            {End(issue??I18n.Get("The device has disconnected the direct connection.", "0045443b4ee5"));return;}
            if(state.Offer!=0||state.Prompt!=0)
                End(I18n.Get("A new coupling requires an explicit device confirmation.", "b1be94bf281b"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){End(error.Message);}
    }

    private void End(string? issue)
    {
        var closing=session;
        if(closing==null)return;
        session=null;timer.Stop();timer.Dispose();
        try{closing.Dispose();}
        catch(Exception error)when(error is not OutOfMemoryException){issue??=error.Message;}
        engine.SetWindowsDirectState(id,null,issue,finish:true);
    }
    public void Dispose()=>End(null);
}
