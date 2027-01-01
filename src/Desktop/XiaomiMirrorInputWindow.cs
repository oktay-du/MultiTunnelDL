using MultiTunnelDL.Core;

internal sealed class XiaomiMirrorInputWindow:Form
{
    private readonly Engine engine;
    private readonly string id;
    private readonly MiracastInputWindow.InputPad pad=new(){Dock=DockStyle.Fill,TabStop=true,BackColor=SystemColors.ControlDarkDark,
        ForeColor=SystemColors.ControlLightLight,AccessibleName=I18n.Get("Xiaomi hands and touch surface", "dd2db008a70f")};
    private readonly CheckBox active=new(){Text=I18n.Get("Send input to the Xiaomi device", "aaeae8a58c95"),AutoSize=true};
    private readonly Label status=new(){AutoSize=true,AccessibleName=I18n.Get("Xiaomi input status", "3dc147ba8a01")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly List<XiaomiMirrorInputRequest> queue=[];
    private readonly HashSet<Keys> keys=[];
    private uint? pointer;
    private bool left,right,pumping,closed;
    internal XiaomiMirrorInputWindow(Engine engine,string id)
    {
        this.engine=engine;this.id=id;
        ServicesWindow.Style(this,I18n.Get("Control Xiaomi screen", "6bf2a2272a63"),new Size(550,445));
        MinimumSize=new Size(420,310);ShowInTaskbar=false;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;CancelButton=close;
        var release=MainWindow.Button(I18n.Get("Leave the input", "2f1718ca84a2"));release.Click+=(_,_)=>Release();
        top.Controls.AddRange([active,release,close,status]);
        foreach(var (label,code) in new[]{("Home",3),(I18n.Get("Back", "548611ce58f7"),4),(I18n.Get("The last apps", "962027325c07"),187),("↑",19),("↓",20),("←",21),("→",22),
            (I18n.Get("Select", "0bf1eddb22bf"),23),("Play/Pause",85),(I18n.Get("Quiet", "110f0b8a7890"),25),(I18n.Get("Loud", "4163ad8ab7b3"),24)})
        {
            var button=MainWindow.Button(label);button.Click+=(_,_)=>{if(Available())Press(code);};bottom.Controls.Add(button);
        }
        var text=MainWindow.Button(I18n.Get("Enter the text …", "9e648fc10144"));text.Click+=(_,_)=>{if(Available())
        {var message=DeviceSharingWindow.AskText(this,"Xiaomi-Texteingabe");if(message!=null&&Available())Enqueue(new(id,"text",Text:message,Confirm:true));}};
        var resize=MainWindow.Button(I18n.Get("App size …", "ff93b48ef3cc"));resize.Click+=(_,_)=>ResizeApp();
        bottom.Controls.AddRange([text,resize]);Controls.AddRange([pad,bottom,top]);
        active.CheckedChanged+=(_,_)=>{if(active.Checked)pad.Focus();else Release();};
        close.Click+=(_,_)=>Close();
        pad.MouseDown+=(_,e)=>
        {
            if(!Available()||pointer.HasValue||e.Button is not (MouseButtons.Left or MouseButtons.Right))return;
            pad.Focus();pad.Capture=true;
            if(e.Button==MouseButtons.Left){left=true;PointerCommand(0,e.Location);}else{right=true;PointerCommand(2,e.Location);}
        };
        pad.MouseMove+=(_,e)=>{if(Available()&&!pointer.HasValue)PointerCommand(5,e.Location);};
        pad.MouseUp+=(_,e)=>
        {
            if(e.Button==MouseButtons.Left&&left){left=false;PointerCommand(1,e.Location);}
            if(e.Button==MouseButtons.Right&&right){right=false;PointerCommand(3,e.Location);}
            if(!left&&!right)pad.Capture=false;
        };
        pad.MouseWheel+=(_,e)=>{if(Available())PointerCommand(e.Delta>0?6:7,e.Location,Math.Clamp(e.Delta,-1200,1200));};
        pad.MouseCaptureChanged+=(_,_)=>{if((left||right)&&!pad.Capture)Release();};
        pad.Pointer+=Touch;
        pad.KeyDown+=(_,e)=>{int code=AndroidKey(e.KeyCode);if(Available()&&code>0)
        {e.Handled=e.SuppressKeyPress=true;if(keys.Add(e.KeyCode))Enqueue(new(id,"key-down",Key:code,Meta:Meta(e),Confirm:true));}};
        pad.KeyUp+=(_,e)=>{int code=AndroidKey(e.KeyCode);if(code>0&&keys.Remove(e.KeyCode))
        {e.Handled=e.SuppressKeyPress=true;Enqueue(new(id,"key-up",Key:code,Meta:Meta(e),Confirm:true));}};
        pad.LostFocus+=(_,_)=>Release();Deactivate+=(_,_)=>Release();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosed+=(_,_)=>{closed=true;timer.Stop();timer.Dispose();Release();};
    }
    private static int AndroidKey(Keys key)
    {
        int value=(int)key;
        if(value>=(int)Keys.A&&value<=(int)Keys.Z)return value-(int)Keys.A+29;
        if(value>=(int)Keys.D0&&value<=(int)Keys.D9)return value-(int)Keys.D0+7;
        if(value>=(int)Keys.NumPad0&&value<=(int)Keys.NumPad9)return value-(int)Keys.NumPad0+144;
        if(value>=(int)Keys.F1&&value<=(int)Keys.F12)return value-(int)Keys.F1+131;
        return key switch
        {
            Keys.Up=>19,Keys.Down=>20,Keys.Left=>21,Keys.Right=>22,Keys.Enter=>66,Keys.Back=>67,Keys.Delete=>112,
            Keys.Space=>62,Keys.Tab=>61,Keys.Escape=>111,Keys.Home=>122,Keys.End=>123,Keys.PageUp=>92,Keys.PageDown=>93,
            Keys.ShiftKey=>59,Keys.LShiftKey=>59,Keys.RShiftKey=>60,Keys.ControlKey=>113,Keys.LControlKey=>113,Keys.RControlKey=>114,
            Keys.Menu=>57,Keys.LMenu=>57,Keys.RMenu=>58,Keys.CapsLock=>115,Keys.Insert=>124,Keys.NumLock=>143,
            Keys.Oemcomma=>55,Keys.OemPeriod=>56,Keys.OemMinus=>69,Keys.Oemplus=>70,Keys.OemQuestion=>76,
            Keys.OemSemicolon=>74,Keys.OemQuotes=>75,Keys.OemOpenBrackets=>71,Keys.OemCloseBrackets=>72,Keys.OemPipe=>73,
            Keys.MediaPlayPause=>85,Keys.MediaNextTrack=>87,Keys.MediaPreviousTrack=>88,Keys.VolumeUp=>24,Keys.VolumeDown=>25,_=>0
        };
    }
    private static int Meta(KeyEventArgs e)=>(e.Shift?1:0)|(e.Alt?2:0)|(e.Control?0x1000:0);
    private void Press(int code)
    {Enqueue(new(id,"key-down",Key:code,Confirm:true));Enqueue(new(id,"key-up",Key:code,Confirm:true));}
    private bool Available()
    {
        if(closed||!active.Checked||LocalUsers.Locked||LocalSessionGuard.Covered)return false;
        try{return engine.XiaomiMirrorCurrent() is {Input:true,State:"receiving"} current&&current.Id==id;}
        catch(Exception error)when(error is IOException or InvalidOperationException){return false;}
    }
    private void RefreshStatus()
    {
        if(closed||IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered){active.Checked=false;active.Enabled=false;return;}
        var current=engine.XiaomiMirrorCurrent();
        if(current.Id!=id||current.State is "ended" or "failed"){Close();return;}
        active.Enabled=current.Input;
        if(!active.Enabled)active.Checked=false;
        pad.VideoSize=current.Width>0&&current.Height>0?new Size(current.Width,current.Height):Size.Empty;
        status.Text=current.Width+" × "+current.Height;
    }
    private void PointerCommand(int action,Point position,int wheel=0)
    {
        var (x,y)=pad.Coordinates(position);Enqueue(new(id,"pointer",x,y,action,wheel,Confirm:true));
    }
    private bool Touch(uint contact,int message,Point position)
    {
        if(!Available())return false;
        if(message==0x246)
        {
            if(pointer.HasValue||left||right)return true;
            pointer=contact;pad.Focus();PointerCommand(0,position);
        }
        else if(pointer==contact)
        {
            PointerCommand(message==0x247?1:5,position);
            if(message==0x247)pointer=null;
        }
        return true;
    }
    private void ResizeApp()
    {
        if(!Available())return;
        var current=engine.XiaomiMirrorCurrent();
        if(current.Package==null)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("App size", "288b684718e8"),new Size(450,220));
        var width=new NumericUpDown{Minimum=240,Maximum=3840,Value=Math.Clamp(current.Width,240,3840),AccessibleName=I18n.Get("Width in pixels", "2281e316d409")};
        var height=new NumericUpDown{Minimum=240,Maximum=3840,Value=Math.Clamp(current.Height,240,3840),AccessibleName=I18n.Get("Height in pixels", "781f5ee2294a")};
        var grid=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true};
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);apply.DialogResult=DialogResult.OK;
        grid.Controls.AddRange([new Label{Text=I18n.Get("Width", "28240c279df6"),AutoSize=true},width,new Label{Text=I18n.Get("Height", "a4d8c3470ca7"),AutoSize=true},height,apply]);
        dialog.Controls.Add(grid);dialog.AcceptButton=apply;
        if(dialog.ShowDialog(this)==DialogResult.OK&&Available())
            Enqueue(new(id,"resize",Width:(int)width.Value,Height:(int)height.Value,Confirm:true));
    }
    private void Release()
    {
        left=right=false;keys.Clear();pointer=null;queue.Clear();
        if(pad.Capture)pad.Capture=false;
        Enqueue(new(id,"release",Confirm:true));
    }
    private void Enqueue(XiaomiMirrorInputRequest request)
    {
        if(closed&&request.Action!="release")return;
        if(request.Action=="pointer"&&request.PointerAction==5&&queue.LastOrDefault() is {Action:"pointer",PointerAction:5})
            queue[^1]=request;
        else if(queue.Count>=64)
        {queue.Clear();queue.Add(new(id,"release",Confirm:true));if(!closed)active.Checked=false;}
        else queue.Add(request);
        if(!pumping)_=Pump();
    }
    private async Task Pump()
    {
        pumping=true;
        try
        {
            while(queue.Count>0)
            {
                var next=queue[0];queue.RemoveAt(0);
                if(next.Action!="release"&&!Available())continue;
                try
                {
                    if(!await engine.XiaomiMirrorInput(next,CancellationToken.None)&&!closed&&!IsDisposed)active.Checked=false;
                }
                catch(Exception error)when(error is IOException or FormatException or InvalidOperationException or OperationCanceledException)
                {if(!closed&&!IsDisposed){status.Text=I18n.Display(error.Message);active.Checked=false;}}
            }
        }
        finally{pumping=false;}
    }
}
