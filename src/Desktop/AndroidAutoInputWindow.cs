using MultiTunnelDL.Core;

internal sealed class AndroidAutoInputWindow:Form
{
    private readonly Engine engine;
    private readonly string id;
    private readonly MiracastInputWindow.InputPad pad=new(){Dock=DockStyle.Fill,TabStop=true,BackColor=SystemColors.ControlDarkDark,
        ForeColor=SystemColors.ControlLightLight,AccessibleName=I18n.Get("Android car touch surface", "ae723cf08aad")};
    private readonly CheckBox active=new(){Text=I18n.Get("Send input to the phone", "b166a0cdbade"),AutoSize=true};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Android Auto Entry Status", "7c7b92b156a8")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly Dictionary<uint,int> contacts=[];
    private readonly List<AndroidAutoInputRequest> pending=[];
    private bool pressed,pumping,closed;
    internal AndroidAutoInputWindow(Engine engine,string id,bool nightMode)
    {
        this.engine=engine;this.id=id;
        ServicesWindow.Style(this,I18n.Get("Controlling Android Auto", "c8c9c6b3c23c"),new Size(545,420));MinimumSize=new Size(420,310);ShowInTaskbar=false;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;CancelButton=close;
        var release=MainWindow.Button(I18n.Get("Leave the input", "2f1718ca84a2"));release.Click+=(_,_)=>Release();
        bar.Controls.AddRange([active,release,close,status]);
        foreach(var (caption,action) in new[]{("Home","home"),(I18n.Get("Back", "548611ce58f7"),"back"),("↑","up"),("↓","down"),("←","left"),("→","right"),
            (I18n.Get("Select", "0bf1eddb22bf"),"select"),("Play/Pause","play-pause"),(I18n.Get("Previous title", "16d7dc4c8c54"),"previous"),(I18n.Get("Next title", "608619c15478"),"next"),
            (I18n.Get("Quiet", "110f0b8a7890"),"volume-down"),(I18n.Get("Loud", "4163ad8ab7b3"),"volume-up")})
        {
            var button=MainWindow.Button(caption);button.Click+=(_,_)=>{if(Available())Enqueue(new(id,action,Confirm:true));};
            actions.Controls.Add(button);
        }
        if(engine.AndroidAutoCurrent().Microphone?.Available==true)
        {
            foreach(var (caption,action) in new[]{(I18n.Get("Language assistant", "44bc573eaf46"),"voice"),(I18n.Get("Telephone", "fa6906d76ee9"),"phone"),(I18n.Get("ANNEX II", "f481f5fc1dbc"),"call-end")})
            {
                var button=MainWindow.Button(caption);button.Click+=(_,_)=>{if(Available())Enqueue(new(id,action,Confirm:true));};
                actions.Controls.Add(button);
            }
        }
        var night=new CheckBox{Text=I18n.Get("Night mode", "f77464c4c39d"),Checked=nightMode,AutoSize=true};
        night.CheckedChanged+=(_,_)=>{if(Available())Enqueue(new(id,"night",Enabled:night.Checked,Confirm:true));};
        actions.Controls.Add(night);Controls.AddRange([pad,actions,bar]);
        close.Click+=(_,_)=>Close();active.CheckedChanged+=(_,_)=>{if(active.Checked)pad.Focus();else Release();};
        pad.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left&&Available()&&contacts.Count==0){pad.Focus();pressed=true;pad.Capture=true;Touch("down",0,e.Location);}};
        pad.MouseMove+=(_,e)=>{if(pressed&&Available()&&contacts.Count==0)Touch("move",0,e.Location);};
        pad.MouseUp+=(_,e)=>{if(pressed&&e.Button==MouseButtons.Left){pressed=false;Touch("up",0,e.Location);pad.Capture=false;}};
        pad.MouseCaptureChanged+=(_,_)=>{if(pressed&&!pad.Capture)Release();};
        pad.Pointer+=Pointer;
        pad.KeyDown+=(_,e)=>
        {
            string? action=e.KeyCode switch{Keys.Up=>"up",Keys.Down=>"down",Keys.Left=>"left",Keys.Right=>"right",
                Keys.Enter=>"select",Keys.Home=>"home",Keys.Back=>"back",Keys.Space=>"play-pause",
                Keys.MediaNextTrack=>"next",Keys.MediaPreviousTrack=>"previous",Keys.VolumeUp=>"volume-up",Keys.VolumeDown=>"volume-down",_=>null};
            if(action!=null&&Available()){e.SuppressKeyPress=e.Handled=true;Enqueue(new(id,action,Confirm:true));}
        };
        pad.LostFocus+=(_,_)=>Release();Deactivate+=(_,_)=>Release();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosed+=(_,_)=>{closed=true;timer.Stop();timer.Dispose();Release();};
    }
    private bool Available()
    {
        if(closed||!active.Checked||LocalSessionGuard.Covered||LocalUsers.Locked)return false;
        try{var current=engine.AndroidAutoCurrent();return current.Id==id&&current.InputReady;}
        catch(Exception error)when(error is IOException or InvalidOperationException){return false;}
    }
    private void RefreshStatus()
    {
        if(closed||IsDisposed)return;
        if(LocalSessionGuard.Covered||LocalUsers.Locked){active.Checked=false;active.Enabled=false;return;}
        AndroidAutoStatus current;
        try{current=engine.AndroidAutoCurrent();}
        catch(Exception error)when(error is IOException or InvalidOperationException){active.Checked=false;return;}
        if(current.Id!=id||current.State is "ended" or "failed"){Close();return;}
        active.Enabled=current.InputReady;
        if(!active.Enabled)active.Checked=false;
        pad.VideoSize=current.Width>0&&current.Height>0?new Size(current.Width,current.Height):Size.Empty;
        status.Text=current.InputReady?I18n.Get("input channel ready.", "7c44ad805edf"):I18n.Get("Wait for the input channel.", "9e710baecae6");
    }
    private void Touch(string action,int pointer,Point point)
    {
        var (x,y)=pad.Coordinates(point);Enqueue(new(id,"touch-"+action,x,y,pointer,Confirm:true));
    }
    private bool Pointer(uint pointer,int message,Point point)
    {
        if(!Available())return false;
        if(message==0x246)
        {
            if(pressed||contacts.ContainsKey(pointer)||contacts.Count>=10)return true;
            int slot=Enumerable.Range(0,10).First(value=>!contacts.ContainsValue(value));contacts.Add(pointer,slot);pad.Focus();
        }
        if(!contacts.TryGetValue(pointer,out int slotId))return true;
        Touch(message switch{0x246=>"down",0x247=>"up",_=>"move"},slotId,point);
        if(message==0x247)contacts.Remove(pointer);
        return true;
    }
    private void Release()
    {
        pressed=false;contacts.Clear();pending.Clear();
        if(!pad.IsDisposed&&pad.Capture)pad.Capture=false;
        Enqueue(new(id,"release",Confirm:true));
    }
    private void Enqueue(AndroidAutoInputRequest request)
    {
        if(closed&&request.Action!="release")return;
        if(request.Action=="touch-move"&&pending.LastOrDefault() is {Action:"touch-move"} previous&&previous.Pointer==request.Pointer)
            pending[^1]=request;
        else if(pending.Count>=48)
        {pending.Clear();pending.Add(new(id,"release",Confirm:true));if(!closed)active.Checked=false;}
        else pending.Add(request);
        if(!pumping)_=Pump();
    }
    private async Task Pump()
    {
        pumping=true;
        try
        {
            while(pending.Count>0)
            {
                var command=pending[0];pending.RemoveAt(0);if(command.Action!="release"&&!Available())continue;
                try
                {
                    if(!await engine.AndroidAutoInput(command,CancellationToken.None)&&!closed&&!IsDisposed)active.Checked=false;
                }
                catch(Exception error)when(error is IOException or FormatException or InvalidOperationException or OperationCanceledException)
                {if(!closed&&!IsDisposed){status.Text=I18n.Display(error.Message);active.Checked=false;}}
            }
        }
        finally{pumping=false;}
    }
}
