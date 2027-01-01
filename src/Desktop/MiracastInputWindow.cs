using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class MiracastInputWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly InputPad pad=new(){Dock=DockStyle.Fill,TabStop=true,AccessibleName=I18n.Get("Miracast input surface", "158a44b9512e"),
        AccessibleDescription=I18n.Get("Touch, drag or move with the mouse. Focus sends supported buttons to the source.", "e67bdd00e658")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Back-control status", "4f324cf98977")};
    private readonly CheckBox active=new(){Text=I18n.Get("Send input to the source", "370a850d7d2d"),AutoSize=true};
    private readonly CheckBox forwardController=new(){Text=I18n.Get("Passing on controllers to source", "466efd9634e5"),AutoSize=true,Enabled=false};
    private readonly Button playPause=MainWindow.Button(I18n.Get("Reproduction/Pause", "af77e724374e")),volumeUp=MainWindow.Button(I18n.Get("Loud", "4163ad8ab7b3")),
        volumeDown=MainWindow.Button(I18n.Get("Quiet", "110f0b8a7890")),mute=MainWindow.Button(I18n.Get("Silent", "d9b25d566f67"));
    private readonly System.Windows.Forms.Timer refresh=new(){Interval=250};
    private readonly List<MiracastInputRequest> pending=[];
    private readonly Dictionary<uint,int> touchIds=[];
    private MiracastInputStatus? input;
    private bool pumping,closed,held;
    private int previousX,previousY;
    private Point? lastMouse;
    private MiracastGamepad lastController=new();
    private bool controllerReady;
    private bool PointerAvailable=>input is {HidTouch:true}||input is {GenericPointer:true,Width:>0};
    internal MiracastInputWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;
        ServicesWindow.Style(this,I18n.Get("Miracast · Backwards", "2e6908cffac7"),new Size(510,385));
        MinimumSize=new Size(380,285);ShowInTaskbar=false;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        var release=MainWindow.Button(I18n.Get("Let go of all input", "17eb1334e91e"));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        top.Controls.AddRange([active,forwardController,release,close,playPause,volumeUp,volumeDown,mute,status]);
        Controls.Add(pad);Controls.Add(top);
        pad.BackColor=SystemColors.ControlDarkDark;
        pad.ForeColor=SystemColors.ControlLightLight;
        var instructions=new Label{Dock=DockStyle.Bottom,AutoSize=true,Text=I18n.Get("Touch · Click or Touch · Keyboard at Focus. Tab and Esc remain local.", "666d776b0aff"),
            UseMnemonic=false,AccessibleName="Bedienungshinweis"};
        Controls.Add(instructions);
        close.Click+=(_,_)=>Close();
        release.Click+=(_,_)=>Release();
        active.CheckedChanged+=(_,_)=>{if(active.Checked){pad.Focus();}else Release();};
        forwardController.CheckedChanged+=(_,_)=>{if(forwardController.Checked){controllerReady=false;pad.Focus();}else ReleaseController();};
        playPause.Click+=(_,_)=>Remote(0xcd);volumeUp.Click+=(_,_)=>Remote(0xe9);volumeDown.Click+=(_,_)=>Remote(0xea);mute.Click+=(_,_)=>Remote(0xe2);
        pad.MouseDown+=(_,e)=>MouseDownOnPad(e);
        pad.MouseMove+=(_,e)=>MouseMoveOnPad(e);
        pad.MouseUp+=(_,e)=>MouseUpOnPad(e);
        pad.MouseWheel+=(_,e)=>{if(Available())Enqueue(new(session,"wheel",Wheel:Math.Clamp(e.Delta/120,-127,127),Confirm:true));};
        pad.MouseLeave+=(_,_)=>{lastMouse=null;};
        pad.MouseCaptureChanged+=(_,_)=>{if(!pad.Capture&&held)Release();};
        pad.KeyDown+=(_,e)=>Key(e,true);
        pad.KeyUp+=(_,e)=>Key(e,false);
        pad.LostFocus+=(_,_)=>Release();
        pad.Pointer+=HandlePointer;
        Deactivate+=(_,_)=>Release();
        refresh.Tick+=(_,_)=>UpdateStatus();refresh.Start();UpdateStatus();
        FormClosed+=(_,_)=>{closed=true;refresh.Stop();refresh.Dispose();Release();};
    }
    private bool Available()
    {
        if(closed||!active.Checked||input?.State!="ready"||LocalSessionGuard.Covered||LocalUsers.Locked)return false;
        try{return engine.MiracastCurrent().Id==session;}
        catch(Exception error)when(error is IOException or InvalidOperationException){return false;}
    }
    private void UpdateStatus()
    {
        if(IsDisposed||closed)return;
        if(LocalSessionGuard.Covered||LocalUsers.Locked){active.Checked=false;active.Enabled=false;forwardController.Checked=false;return;}
        MiracastReceiveStatus current;
        try{current=engine.MiracastCurrent();}
        catch(Exception error)when(error is IOException or InvalidOperationException){active.Checked=false;return;}
        if(current.Id!=session||current.State!="receiving"){Close();return;}
        input=current.Input;
        pad.VideoSize=input is {Width:>0,Height:>0} dimensions?new Size(dimensions.Width,dimensions.Height):Size.Empty;
        bool ready=input?.State=="ready";
        active.Enabled=ready;
        forwardController.Enabled=ready&&input?.HidJoystick==true&&DesktopAppearance.Current.Controller;
        if(!forwardController.Enabled)forwardController.Checked=false;
        playPause.Enabled=volumeUp.Enabled=volumeDown.Enabled=mute.Enabled=ready&&active.Checked&&input?.HidRemote==true;
        if(!ready)active.Checked=false;
        status.Text=input==null?I18n.Get("No return", "c8731c56fe8e"):input.State=="ready"?
            string.Join(" · ",new[]{input.GenericPointer?(input.MultiTouch?"Mehrfinger":I18n.Get("Pointers", "b29b321a8be9")):null,input.HidMouse?"HID-Maus":null,
                input.HidKeyboard?I18n.Get("HID keyboard", "d5dc7c1e8d3b"):null,input.HidTouch?(input.HidMultiTouch?"HID-Mehrfinger":"HID-Touch"):null,
                input.HidJoystick?"HID-Controller":null,input.HidRemote?"HID-Medientasten":null,
                input.Width>0?$"{input.Width} × {input.Height}":null,$"{input.Sent:N0} Notifications"}.OfType<string>()):
            "UIBC "+input.State+(input.Issue==null?"":" · "+input.Issue);
    }
    private (int X,int Y) Coordinates(Point point)
    {
        return pad.Coordinates(point);
    }
    private static int ButtonId(MouseButtons button)=>button switch{MouseButtons.Left=>1,MouseButtons.Right=>2,MouseButtons.Middle=>3,_=>0};
    private void MouseDownOnPad(MouseEventArgs e)
    {
        if(!Available()||touchIds.Count!=0)return;
        pad.Focus();pad.Capture=true;held=true;lastMouse=e.Location;
        if(PointerAvailable&&e.Button==MouseButtons.Left)
        {
            (previousX,previousY)=Coordinates(e.Location);
            Enqueue(new(session,"pointer-down",X:previousX,Y:previousY,Confirm:true));
        }
        else if(input?.HidMouse==true&&ButtonId(e.Button) is int button&&button!=0)
            Enqueue(new(session,"button-down",Button:button,Confirm:true));
    }
    private void MouseMoveOnPad(MouseEventArgs e)
    {
        if(!Available()||touchIds.Count!=0)return;
        if(PointerAvailable&&(input?.HidTouch!=true||held))
        {
            (previousX,previousY)=Coordinates(e.Location);
            Enqueue(new(session,"pointer-move",X:previousX,Y:previousY,Confirm:true));
        }
        else if(input?.HidMouse==true&&lastMouse is Point last)
        {
            int dx=Math.Clamp(e.X-last.X,-127,127),dy=Math.Clamp(e.Y-last.Y,-127,127);
            if(dx!=0||dy!=0)Enqueue(new(session,"relative",Dx:dx,Dy:dy,Confirm:true));
        }
        lastMouse=e.Location;
    }
    private void MouseUpOnPad(MouseEventArgs e)
    {
        if(!Available()||touchIds.Count!=0)return;
        held=false;
        if(PointerAvailable&&e.Button==MouseButtons.Left)
        {
            (previousX,previousY)=Coordinates(e.Location);
            Enqueue(new(session,"pointer-up",X:previousX,Y:previousY,Confirm:true));
        }
        else if(input?.HidMouse==true&&ButtonId(e.Button) is int button&&button!=0)
            Enqueue(new(session,"button-up",Button:button,Confirm:true));
        pad.Capture=false;
    }
    private bool HandlePointer(uint pointer,int message,Point point)
    {
        if(!Available()||!PointerAvailable||input==null)return false; // Windows may promote unsupported contacts to mouse input.
        if(message==0x246)
        {
            if(touchIds.ContainsKey(pointer)||touchIds.Count>=input.MaximumContacts)return true;
            int id=Enumerable.Range(0,input.MaximumContacts).First(candidate=>!touchIds.ContainsValue(candidate));touchIds.Add(pointer,id);
            pad.Focus();
        }
        if(!touchIds.TryGetValue(pointer,out int contact))return true;
        var (x,y)=Coordinates(point);
        string action=message switch{0x246=>"pointer-down",0x247=>"pointer-up",_=>"pointer-move"};
        Enqueue(new(session,action,Points:[new(contact,x,y,pad.Pressure)],Confirm:true));
        if(message==0x247)touchIds.Remove(pointer);
        return true;
    }
    private static int HidKey(Keys key)
    {
        int code=(int)key;
        if(code>=(int)Keys.A&&code<=(int)Keys.Z)return 4+code-(int)Keys.A;
        if(code>=(int)Keys.D1&&code<=(int)Keys.D9)return 0x1E+code-(int)Keys.D1;
        if(code>=(int)Keys.F1&&code<=(int)Keys.F12)return 0x3A+code-(int)Keys.F1;
        if(code>=(int)Keys.NumPad1&&code<=(int)Keys.NumPad9)return 0x59+code-(int)Keys.NumPad1;
        return key switch
        {
            Keys.D0=>0x27,Keys.Enter=>0x28,Keys.Back=>0x2A,Keys.Space=>0x2C,Keys.OemMinus=>0x2D,Keys.Oemplus=>0x2E,
            Keys.OemOpenBrackets=>0x2F,Keys.OemCloseBrackets=>0x30,Keys.OemPipe=>0x31,Keys.OemSemicolon=>0x33,
            Keys.OemQuotes=>0x34,Keys.Oemtilde=>0x35,Keys.Oemcomma=>0x36,Keys.OemPeriod=>0x37,Keys.OemQuestion=>0x38,
            Keys.CapsLock=>0x39,Keys.PrintScreen=>0x46,Keys.Scroll=>0x47,Keys.Pause=>0x48,Keys.Insert=>0x49,Keys.Home=>0x4A,
            Keys.PageUp=>0x4B,Keys.Delete=>0x4C,Keys.End=>0x4D,Keys.PageDown=>0x4E,Keys.Right=>0x4F,Keys.Left=>0x50,
            Keys.Down=>0x51,Keys.Up=>0x52,Keys.NumLock=>0x53,Keys.Divide=>0x54,Keys.Multiply=>0x55,Keys.Subtract=>0x56,
            Keys.Add=>0x57,Keys.NumPad0=>0x62,Keys.Decimal=>0x63,Keys.ControlKey or Keys.ShiftKey or Keys.Menu=>0,
            _=>-1
        };
    }
    private void Key(KeyEventArgs e,bool down)
    {
        if(!Available()||input?.HidKeyboard!=true||e.KeyCode is Keys.Tab or Keys.Escape)return;
        int key=HidKey(e.KeyCode);if(key<0)return;
        int mods=(e.Control?1:0)|(e.Shift?2:0)|(e.Alt?4:0);
        if(!down)
        {
            if(e.KeyCode==Keys.ControlKey)mods&=~1;
            if(e.KeyCode==Keys.ShiftKey)mods&=~2;
            if(e.KeyCode==Keys.Menu)mods&=~4;
        }
        e.Handled=e.SuppressKeyPress=true;
        Enqueue(new(session,down?"key-down":"key-up",Key:key,Modifiers:mods,Confirm:true));
    }
    private void Release()
    {
        controllerReady=false;lastController=new();
        held=false;touchIds.Clear();lastMouse=null;if(pad.Capture)pad.Capture=false;
        pending.Clear();
        Enqueue(new(session,"release",Confirm:true));
    }
    private void Remote(int usage)
    {
        if(Available()&&input?.HidRemote==true)Enqueue(new(session,"remote",Confirm:true,ConsumerUsage:usage));
    }
    internal bool WantsController=>forwardController.Checked&&pad.Focused&&input?.HidJoystick==true&&Available();
    internal void ForwardController(MiracastGamepad gamepad)
    {
        if(!WantsController){ReleaseController();return;}
        if(!controllerReady)
        {
            if(gamepad==new MiracastGamepad())controllerReady=true;
            return;
        }
        if(gamepad==lastController)return;
        if(gamepad!=new MiracastGamepad()&&!LocalSessionGuard.ControllerInput()){ReleaseController();return;}
        lastController=gamepad;Enqueue(new(session,"gamepad",Confirm:true,Gamepad:gamepad));
    }
    internal void ReleaseController()
    {
        controllerReady=false;
        if(lastController==new MiracastGamepad())return;
        lastController=new();
        if(Available())Enqueue(new(session,"gamepad",Confirm:true,Gamepad:lastController));
        else Enqueue(new(session,"release",Confirm:true));
    }
    private void Enqueue(MiracastInputRequest request)
    {
        if(closed&&request.Action!="release")return;
        if(request.Action=="gamepad"&&pending.LastOrDefault() is {Action:"gamepad",Gamepad:{} previousController}&&request.Gamepad is {} nextController&&
            previousController.Buttons==nextController.Buttons&&previousController.Hat==nextController.Hat&&
            previousController.LeftTrigger==nextController.LeftTrigger&&previousController.RightTrigger==nextController.RightTrigger)
            pending[^1]=request;
        else if(request.Action=="pointer-move"&&pending.LastOrDefault() is {} previous&&previous.Action=="pointer-move"&&
            ((previous.Points==null&&request.Points==null)||(previous.Points?.FirstOrDefault()?.Id==request.Points?.FirstOrDefault()?.Id)))
            pending[^1]=request;
        else if(pending.Count>=64)
        {
            pending.Clear();pending.Add(new(session,"release",Confirm:true));
            if(!closed)active.Checked=false;
        }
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
                var request=pending[0];pending.RemoveAt(0);
                if(request.Action!="release"&&!Available())continue;
                try
                {
                    if(!await engine.SendMiracastInput(request,CancellationToken.None)&&!closed&&!IsDisposed)
                        active.Checked=false;
                }
                catch(Exception error)when(error is IOException or FormatException or OperationCanceledException or InvalidOperationException)
                {
                    if(!closed&&!IsDisposed){status.Text=I18n.Display(error.Message);active.Checked=false;}
                }
            }
        }
        finally{pumping=false;}
    }
    internal sealed class InputPad:Panel
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PointerInfo
        {
            internal uint Type,Id,Frame,Flags;
            internal nint SourceDevice,TargetWindow;
            internal Point Pixel,Himetric,PixelRaw,HimetricRaw;
            internal uint Time,History;
            internal int InputData;
            internal uint KeyStates;
            internal ulong PerformanceCount;
            internal uint ButtonChange;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct PenInfo
        {
            internal PointerInfo Pointer;
            internal uint Flags,Mask,Pressure,Rotation;
            internal int TiltX,TiltY;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TouchInfo
        {
            internal PointerInfo Pointer;
            internal uint Flags,Mask;
            internal int Left,Top,Right,Bottom,RawLeft,RawTop,RawRight,RawBottom;
            internal uint Orientation,Pressure;
        }
        [DllImport("user32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetPointerType(uint pointerId,out uint type);
        [DllImport("user32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetPointerPenInfo(uint pointerId,out PenInfo info);
        [DllImport("user32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetPointerTouchInfo(uint pointerId,out TouchInfo info);
        internal int Pressure{get;private set;}=512;
        internal event Func<uint,int,Point,bool>? Pointer;
        private Size videoSize;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Size VideoSize{get=>videoSize;set{if(value!=videoSize){videoSize=value;Invalidate();}}}
        private Rectangle VideoRectangle()
        {
            Rectangle rectangle=ClientRectangle;
            rectangle.Inflate(-2,-2);
            if(videoSize.Width>0&&videoSize.Height>0&&rectangle.Width>0&&rectangle.Height>0)
            {
                double ratio=videoSize.Width/(double)videoSize.Height;
                if(rectangle.Width/(double)rectangle.Height>ratio)
                {
                    int width=(int)(rectangle.Height*ratio);rectangle.X+=(rectangle.Width-width)/2;rectangle.Width=width;
                }
                else{int height=(int)(rectangle.Width/ratio);rectangle.Y+=(rectangle.Height-height)/2;rectangle.Height=height;}
            }
            return rectangle;
        }
        internal (int X,int Y) Coordinates(Point point)
        {
            var rectangle=VideoRectangle();
            return((int)Math.Clamp((point.X-rectangle.X)*10000L/Math.Max(1,rectangle.Width-1),0,10000),
                (int)Math.Clamp((point.Y-rectangle.Y)*10000L/Math.Max(1,rectangle.Height-1),0,10000));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);Rectangle rectangle=VideoRectangle();
            if(rectangle.Width<=0||rectangle.Height<=0)return;
            using var border=new Pen(Focused?SystemColors.Highlight:ForeColor,Focused?3:1);
            e.Graphics.DrawRectangle(border,rectangle);
            TextRenderer.DrawText(e.Graphics,I18n.Get("Input area", "fd2c7d9d5e6b"),Font,rectangle,ForeColor,
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        }
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
        protected override bool IsInputKey(Keys keyData)=>(keyData&Keys.KeyCode) is not (Keys.Tab or Keys.Escape)||base.IsInputKey(keyData);
        protected override void WndProc(ref Message m)
        {
            if(m.Msg is 0x245 or 0x246 or 0x247)
            {
                uint id=(uint)(m.WParam.ToInt64()&0xffff);
                if(GetPointerType(id,out uint type)&&type is 2 or 3)
                {
                    Pressure=type==3&&GetPointerPenInfo(id,out var pen)&&(pen.Mask&1)!=0?(int)Math.Min(pen.Pressure,1023):
                        type==2&&GetPointerTouchInfo(id,out var touch)&&(touch.Mask&4)!=0?(int)Math.Min(touch.Pressure,1023):512;
                    long packed=m.LParam.ToInt64();
                    var point=PointToClient(new Point(unchecked((short)(packed&0xffff)),unchecked((short)((packed>>16)&0xffff))));
                    if(Pointer?.Invoke(id,m.Msg,point)==true){m.Result=IntPtr.Zero;return;}
                }
            }
            base.WndProc(ref m);
        }
    }
}
