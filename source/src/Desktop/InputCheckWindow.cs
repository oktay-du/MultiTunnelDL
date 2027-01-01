using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

// Report actions on the test surface only. No hooks, device enumeration,
// raw input storage or controller polling of our own.
internal sealed class InputCheckWindow : Form
{
    private readonly SampleButton target=new(){Name="inputTry",Text=I18n.Get("Try it out here", "02c198c46668"),AutoSize=true,
        MinimumSize=new Size(125,78),Dock=DockStyle.Fill,TabIndex=0};
    private readonly Label last;
    private readonly Label display=new(){Name="inputDisplay",AutoSize=true,UseMnemonic=false};
    private readonly Dictionary<string,int> totals=new();
    private string? monitor;
    private int dpi,screenMoves,scaleMoves;

    internal InputCheckWindow()
    {
        ServicesWindow.Style(this,I18n.Get("Check input", "b32522432b9b"),new Size(600,490));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(430,340);
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=5};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<5;i++)panel.RowStyles.Add(i==1?new(SizeType.Percent,100):new(SizeType.AutoSize));
        string help=(I18n.Get("Tap the test surface or use mouse, spacebar or enter key.", "884403aec937") + " ")+
            (DesktopAppearance.Current.Controller?I18n.Get("At the controller pressures A.", "754bc4f5a53a"):I18n.Get("For controllers, first activate and apply XInput in the operating aids.", "513fdc8807b3"));
        target.AccessibleName=I18n.Get("Try the input", "b457a7c0879b");
        target.AccessibleDescription=help;
        target.Activated+=Record;
        last=new SnapshotStatus(Snapshot){AutoSize=true,UseMnemonic=false};
        DesktopAccess.Status(last,"inputResult",I18n.Get("Last input", "0a26d8799b11"),true);
        DesktopAccess.Status(display,"inputDisplay",I18n.Get("Display", "2e2f6d648fdd"),true);
        panel.Controls.Add(new Label{AutoSize=true,Text=help},0,0);
        panel.Controls.Add(target,0,1);
        panel.Controls.Add(last,0,2);
        panel.Controls.Add(display,0,3);
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top,WrapContents=true,TabIndex=1};
        var summary=new Button{Name="inputSummary",AutoSize=true,Text=I18n.Get("Read the result …", "ac76894394e3"),TabIndex=0};
        var reset=new Button{Name="inputReset",AutoSize=true,Text=I18n.Get("Reset", "1ba0463c46e6"),TabIndex=1};
        var close=new Button{Name="inputClose",AutoSize=true,Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel,TabIndex=2};
        buttons.Controls.AddRange([summary,reset,close]);
        panel.Controls.Add(buttons,0,4);
        Controls.Add(panel);
        CancelButton=close;
        summary.Click+=(_,_)=>{
            using var reader=new ReadingWindow(Snapshot()){Text="Eingabeergebnis"};
            WindowsImageOptions.ShowChild(this,reader);
        };
        reset.Click+=(_,_)=>{ClearResults();target.Focus();};
        DesktopAccess.Reflow(this,panel,target,4,target,buttons);
        Shown+=(_,_)=>{ClearResults();target.Focus();};
        DpiChanged+=(_,_)=>RefreshDisplay();
        LocationChanged+=(_,_)=>RefreshDisplay();
        ResizeEnd+=(_,_)=>RefreshDisplay();
    }

    internal bool ControllerPress()
    {
        if(!target.Focused || !target.Enabled || !Visible)return false;
        Record("Controller");
        return true;
    }

    private void Record(string device)
    {
        int count=totals.GetValueOrDefault(device)+1;
        totals[device]=count;
        last.Text=$"{device} · {count} {I18n.Get("Detonated", "98d2806a9727")}";
    }

    private void ClearResults()
    {
        totals.Clear();
        monitor=null;
        dpi=screenMoves=scaleMoves=0;
        last.Text=I18n.Get("No input yet. Results apply only to this window.", "68124022d0e9");
        RefreshDisplay();
    }

    private void RefreshDisplay()
    {
        if(!Visible || WindowState==FormWindowState.Minimized || IsDisposed || !IsHandleCreated)return;
        var next=Screen.FromControl(this);
        if(monitor==next.DeviceName && dpi==DeviceDpi)return;
        if(monitor!=null && monitor!=next.DeviceName)screenMoves++;
        if(dpi!=0 && dpi!=DeviceDpi)scaleMoves++;
        monitor=next.DeviceName;
        dpi=DeviceDpi;
        display.Text=$"{I18n.Get("Window in", "253dc872611c")} {dpi} DPI ({Math.Round(dpi*100m/96)} %). Monitorwechsel {screenMoves}, Skalierungswechsel {scaleMoves}. "+
            I18n.Get("To compare, move the window to another screen.", "8533e402e2b1");
    }

    private string Snapshot()=>string.Join(Environment.NewLine,
        totals.Select(p=>$"{p.Key} · {p.Value}").DefaultIfEmpty(I18n.Get("No input yet.", "04ee97b7c283")).Append(display.Text));

    private sealed class SampleButton : Button
    {
        internal event Action<string>? Activated;
        [StructLayout(LayoutKind.Sequential)]
        private struct MessageSource{internal uint Device,Origin;}

        [DllImport("user32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetCurrentInputMessageSource(out MessageSource source);
        [DllImport("user32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool GetPointerType(uint id,out uint type);

        private string? pointer;
        private long pointerTime;
        private string? action;

        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x246) // WM_POINTERDOWN, before Windows promotes the contact to a mouse message
            {
                pointer=GetPointerType((uint)(m.WParam.ToInt64()&0xffff),out uint type)
                    ?type switch{2=>"Touch",3=>I18n.Get("Pin", "04fe1a432103"),5=>"Touchpad",_=>null}:null;
                pointerTime=Environment.TickCount64;
            }
            if(m.Msg==0x201) // WM_LBUTTONDOWN on this button
            {
                string? recent=Environment.TickCount64-pointerTime<=600?pointer:null;
                pointer=null;
                uint device=GetCurrentInputMessageSource(out var source)?source.Device:0;
                action=device switch{
                    4=>"Touch",8=>I18n.Get("Pin", "04fe1a432103"),16=>"Touchpad",
                    _ when recent!=null=>recent,
                    2=>ModifierKeys!=Keys.None?I18n.Get("Mouse with additional button", "77ee46771a12"):I18n.Get("Mouse", "51c62d69a62c"),
                    _=>"Zeigereingabe"
                };
            }
            base.WndProc(ref m);
            if(m.Msg is 0x202 or 0x1f)action=null;
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if(keyData!=Keys.Enter || !Focused)return base.ProcessDialogKey(keyData);
            action=I18n.Get("Keyboard", "6fe9b6c0fc47");
            PerformClick();
            return true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode==Keys.Space)action=I18n.Get("Keyboard", "6fe9b6c0fc47");
            base.OnKeyDown(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            action=pointer=null;
            base.OnLostFocus(e);
        }

        protected override void OnClick(EventArgs e)
        {
            string device=action??I18n.Get("Activation without device specification", "cb775909c6f8");
            action=null;
            base.OnClick(e);
            Activated?.Invoke(device);
        }
    }
}
