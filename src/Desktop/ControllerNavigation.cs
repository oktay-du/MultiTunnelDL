using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

// XInput is read only after explicit opt-in, only while an application form has focus.
// Never send system input, accept OS prompts or simulate typing in credential dialogs.
internal sealed class ControllerNavigation : IDisposable
{
    private const ushort Up=1,Down=2,Left=4,Right=8,Start=16,Back=32,LB=256,RB=512,A=4096,B=8192,X=16384,Y=32768;
    private const ushort Recognised=Up|Down|Left|Right|Start|Back|LB|RB|A|B|X|Y;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=50};
    private readonly MainWindow owner;
    private Form? target;
    private int slot=-1;
    private ushort last=ushort.MaxValue;
    private long nextScan;
    private bool unavailable;

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        internal uint Packet;
        internal ushort Buttons;
        internal byte LeftTrigger,RightTrigger;
        internal short LeftX,LeftY,RightX,RightY;
    }

    [DllImport("xinput1_4.dll", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index,out State state);

    internal ControllerNavigation(MainWindow main)
    {
        owner=main;
        timer.Tick+=(_,_)=>Poll();
        Update();
    }

    internal void Update()
    {
        if(target is MiracastInputWindow remote&&!remote.IsDisposed)remote.ReleaseController();
        timer.Enabled=DesktopAppearance.Current.Controller && !OfflineTestGuard.IsSealed && !unavailable;
        target=null;
        slot=-1;
        last=ushort.MaxValue;
        nextScan=0;
    }

    private void Poll()
    {
        if(!timer.Enabled || OfflineTestGuard.IsSealed || owner.IsDisposed)return;
        Form? active=Form.ActiveForm;
        if(active==null || !active.Enabled || !active.ContainsFocus || active.IsDisposed ||
            active.GetType().Assembly!=typeof(MainWindow).Assembly)
        {
            if(target is MiracastInputWindow remote&&!remote.IsDisposed)remote.ReleaseController();
            target=null;
            return;
        }
        if(target!=active)
        {
            if(target is MiracastInputWindow remote&&!remote.IsDisposed)remote.ReleaseController();
            target=active;last=ushort.MaxValue;
        }
        try
        {
            if(slot<0)
            {
                if(Environment.TickCount64<nextScan)return;
                nextScan=Environment.TickCount64+1200;
                for(uint i=0;i<4;i++)
                    if(XInputGetState(i,out _)==0){slot=(int)i;last=ushort.MaxValue;break;}
                if(slot<0)return;
            }
            if(XInputGetState((uint)slot,out var state)!=0)
            {
                if(active is MiracastInputWindow disconnected)disconnected.ReleaseController();
                slot=-1;last=ushort.MaxValue;return;
            }
            if(active is MiracastInputWindow input&&input.WantsController)
            {
                var report=RemoteController(state);
                input.ForwardController(report);
                last=state.Buttons;return;
            }
            if(Edge(ref last,state.Buttons) is ushort button)
            {
                if(active is SessionReminderWindow or SessionLoginWindow || LocalSessionGuard.ControllerInput())
                    Dispatch(active,button);
            }
        }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            unavailable=true;
            timer.Stop();
            owner.ControllerStatus(I18n.Get("XInput is not available. Keyboard and mouse remain active.", "2b897f3ecd87"));
        }
        catch(Exception e) when(e is InvalidOperationException or ArgumentException)
        {
            last=ushort.MaxValue;
            if(!owner.IsDisposed)owner.ControllerStatus(I18n.Get("Control action cancelled. Please check the selection.", "b16d45ae679f"));
        }
    }

    private static MiracastGamepad RemoteController(State state)
    {
        int buttons=0;
        ushort[] order=[A,B,X,Y,LB,RB,Back,Start,64,128];
        for(int index=0;index<order.Length;index++)if((state.Buttons&order[index])!=0)buttons|=1<<index;
        const ushort UpRight=Up|Right,DownRight=Down|Right,DownLeft=Down|Left,UpLeft=Up|Left;
        int hat=(state.Buttons&(Up|Down|Left|Right)) switch
        {
            Up=>0,UpRight=>1,Right=>2,DownRight=>3,Down=>4,DownLeft=>5,Left=>6,UpLeft=>7,_=>-1
        };
        static int Axis(short value,int deadzone,bool invert=false)
        {
            if(Math.Abs((int)value)<=deadzone)return 0;
            return invert?Math.Clamp(-(int)value,short.MinValue,short.MaxValue):value;
        }
        return new(buttons,Axis(state.LeftX,7849),Axis(state.LeftY,7849,true),
            Axis(state.RightX,8689),Axis(state.RightY,8689,true),state.LeftTrigger>30?state.LeftTrigger:0,
            state.RightTrigger>30?state.RightTrigger:0,hat);
    }

    // A held button, simultaneous buttons or reconnect must never duplicate an action.
    internal static ushort? Edge(ref ushort previous,ushort state)
    {
        ushort before=previous;
        previous=state;
        if(before!=0 || state==0 || (state & Recognised)!=state || (state & (state-1))!=0)return null;
        return state;
    }

    internal static bool Dispatch(Form form,ushort button)
    {
        if(!form.Enabled || form.IsDisposed)return false;
        var focus=DesktopAccess.Descendants(form).FirstOrDefault(x=>x.Focused);
        if(focus is ProgrammeGrid guide && (button is Left or Right or Up or Down or A))
            return guide.ControllerKey(button switch{Left=>Keys.Left,Right=>Keys.Right,Up=>Keys.Up,Down=>Keys.Down,_=>Keys.Enter});
        if(form is TheaterWindow theater)
        {
            if(button is B or Back)return theater.ControllerBack();
            if(button==A && theater.ControllerActivate(focus))return true;
        }
        if(form is MediaPlayerWindow playback)
        {
            if(button is B or Back)return playback.ControllerBack();
            if(button==A && playback.ControllerActivate(focus))return true;
        }
        bool forward=button is Right or Down or RB;
        if(form is DownloadIntakeWindow intake && intake.NavigateSelection(button))return true;
        if(button==A && form is InputCheckWindow input && input.ControllerPress())return true;
        if(button is A or X && form is TorrentFilesWindow && focus is ListView {FocusedItem:{} file})
        {
            file.Checked=!file.Checked;
            return true;
        }
        if(button==Y && form is not MainWindow && DesktopAccess.ReadFocus(form))return true;
        if(button is LB or RB)
        {
            for(var p=focus;p!=null;p=p.Parent)
                if(p is TabControl tabs && tabs.TabCount>0)
                {
                    tabs.SelectedIndex=(tabs.SelectedIndex+(forward?1:-1)+tabs.TabCount)%tabs.TabCount;
                    return true;
                }
            return form.SelectNextControl(focus,forward,true,true,true);
        }
        if(button is Left or Right)return form.SelectNextControl(focus,forward,true,true,true);
        if(button is Up or Down)
        {
            int Move(int i,int n)=>Math.Clamp(i+(forward?1:-1),0,n-1);
            switch(focus)
            {
                case ListView list when list.Items.Count>0:
                    return KeyboardCommands.Cycle(list,!forward);
                case ListBox list when list.Items.Count>0:
                    list.SelectedIndex=Move(list.SelectedIndex,list.Items.Count);
                    return true;
                case NumericUpDown number:
                    if(forward)number.DownButton();else number.UpButton();
                    return true;
                case TrackBar slider when form is MediaPlayerWindow player:
                    player.ControllerSeek(forward);
                    return true;
                case TrackBar slider when form is MotionWindow demo:
                    demo.StepByController(forward);
                    return true;
                case TextBox {ReadOnly:true,Multiline:true} text when text.TextLength>0:
                    int line=text.GetLineFromCharIndex(text.SelectionStart);
                    int next=text.GetFirstCharIndexFromLine(Math.Max(0,line+(forward?1:-1)));
                    if(next>=0){text.Select(next,0);text.ScrollToCaret();}
                    return true;
                case ComboBox box when box.DropDownStyle==ComboBoxStyle.DropDownList && box.Items.Count>0:
                    box.SelectedIndex=Move(box.SelectedIndex,box.Items.Count);
                    return true;
                default:return form.SelectNextControl(focus,forward,true,true,true);
            }
        }
        if(button is B or Back)
        {
            if(focus is ComboBox {DroppedDown:true} box){box.DroppedDown=false;return true;}
            if(form.CancelButton is Button {Enabled:true,DialogResult:DialogResult.Cancel} cancel){cancel.PerformClick();return true;}
            if(form is NoticeWindow or MediaMatchWindow or MediaBridgeWindow or TheaterMultiViewWindow or
                TheaterAutomationWindow or TheaterPlayerPreview or LibraryReaderWindow){form.Close();return true;}
            if(form is MainWindow main){main.ControllerBack();return true;}
            return false;
        }
        if(button is Start or Y && form is MainWindow window){window.ControllerPalette();return true;}
        if(button==X && focus is ListView {FocusedItem:not null} rows)
        {
            if(rows.CheckBoxes)rows.FocusedItem.Checked=!rows.FocusedItem.Checked;
            else rows.FocusedItem.Selected=!rows.FocusedItem.Selected;
            return true;
        }
        if(button!=A || focus==null || !focus.Enabled)return false;
        switch(focus)
        {
            case CheckBox check:check.Checked=!check.Checked;return true;
            case RadioButton radio:radio.Checked=true;return true;
            case Button b when b.DialogResult is not (DialogResult.Yes or DialogResult.Retry):
                b.PerformClick();return true;
            case CheckedListBox checks when checks.SelectedIndex>=0:
                checks.SetItemChecked(checks.SelectedIndex,!checks.GetItemChecked(checks.SelectedIndex));return true;
            case ComboBox drop when drop.DropDownStyle==ComboBoxStyle.DropDownList:
                drop.DroppedDown=!drop.DroppedDown;return true;
            case ListBox when form is WindowsAiWindow ai:return ai.TrySelected();
            case ListBox when form is TranscriptWindow transcript:return transcript.ReadSelected();
            case ListBox when form is ActionSearchWindow:{form.AcceptButton?.PerformClick();return true;}
            case ListView when form is MainWindow main:return main.ControllerDetails();
            default:return false;
        }
    }

    public void Dispose()
    {
        if(target is MiracastInputWindow remote&&!remote.IsDisposed)remote.ReleaseController();
        timer.Dispose();
    }
}

internal sealed partial class MainWindow
{
    private ControllerNavigation? controller;
    private Action? openCommands;
    internal void ControllerPalette()=>openCommands?.Invoke();
    internal void ControllerBack()=>VisitPage(-1);
    internal bool ControllerDetails()=>HandleListShortcut(new KeyEventArgs(Keys.Enter));
    internal void ControllerStatus(string text)=>Report(text);
}
