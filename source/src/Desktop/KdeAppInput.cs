using System.Globalization;
using MultiTunnelDL.Core;

// The remote pointer and keyboard operate on application controls. No
// Windows-wide input injection, cursor movement or credential-dialog input.
internal sealed class KdeAppInput:IDisposable
{
    private readonly Engine engine;
    private readonly MainWindow owner;
    private readonly KdePresenterDisplay presenter;
    private readonly System.Windows.Forms.Timer timer=new(){Interval=40};
    private Form? target;
    private PointF pointer;
    private bool held;
    private string? session;

    internal KdeAppInput(MainWindow owner,Engine engine)
    {
        this.owner=owner;this.engine=engine;presenter=new(engine);
        timer.Tick+=(_,_)=>Poll();
        if(!OfflineTestGuard.IsSealed)timer.Start();
    }

    private bool CanReceive(Form? form)
    {
        return !owner.IsDisposed&&!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
            LocalSessionGuard.SettingsAvailable&&form is {Enabled:true,IsDisposed:false,ContainsFocus:true}&&
            (form is MainWindow main&&main.KdeInputPageAvailable||
                form is MediaPlayerWindow or TheaterWindow or LibraryReaderWindow or DlnaSearchWindow);
    }

    private void Poll()
    {
        try
        {
            Form? active=Form.ActiveForm;
            bool ready=CanReceive(active);
            presenter.Poll(active,ready);
            if(active!=target)engine.UpdateKdeInputReady(false);
            string? current=engine.UpdateKdeInputReady(ready);
            if(current==null||!ready||active==null){target=null;session=null;held=false;return;}
            if(active!=target||current!=session)
            {
                target=active;session=current;held=false;
                pointer=new(active.ClientSize.Width/2f,active.ClientSize.Height/2f);
            }
            for(int i=0;i<12;i++)
            {
                var input=engine.TakeKdeInput(current);
                if(input==null)break;
                bool executed=false;
                try
                {
                    if(target==Form.ActiveForm&&CanReceive(target)&&LocalSessionGuard.ControllerInput()&&
                        input.Deadline>Environment.TickCount64)
                        executed=Dispatch(active,input);
                }
                finally{input.Completion?.TrySetResult(executed);}
                if(target!=Form.ActiveForm||!CanReceive(target))
                {
                    engine.UpdateKdeInputReady(false);target=null;held=false;break;
                }
            }
        }
        catch(Exception error)when(error is InvalidOperationException or ArgumentException or IOException)
        {
            engine.UpdateKdeInputReady(false);target=null;held=false;
        }
    }

    private Control? Pointed(Form form)
    {
        Control current=form;var point=form.PointToScreen(Point.Round(pointer));
        while(current.GetChildAtPoint(current.PointToClient(point),
            GetChildAtPointSkip.Invisible|GetChildAtPointSkip.Disabled|GetChildAtPointSkip.Transparent) is {} next)
            current=next;
        return current==form?null:current;
    }

    private bool Dispatch(Form form,KdeInboundInput input)
    {
        if(input.Action=="key")return Key(form,input);
        if(input.Action=="move")
        {
            pointer=new(Math.Clamp(pointer.X+(float)input.X,0,Math.Max(0,form.ClientSize.Width-1)),
                Math.Clamp(pointer.Y+(float)input.Y,0,Math.Max(0,form.ClientSize.Height-1)));
            if(Pointed(form) is {CanFocus:true} control&&!Sensitive(control))
            {
                control.Focus();
                if(held&&control is ListView list)
                {
                    var location=list.PointToClient(form.PointToScreen(Point.Round(pointer)));
                    if(list.GetItemAt(location.X,location.Y) is {} row)row.Selected=true;
                }
            }
            return true;
        }
        if(input.Action=="scroll")
        {
            int steps=Math.Clamp((int)Math.Ceiling(Math.Abs(input.Y)/20),1,4);
            ushort direction=input.Y>0?(ushort)2:(ushort)1;
            if(input.Y==0)direction=input.X>0?(ushort)8:(ushort)4;
            bool handled=false;for(int i=0;i<steps;i++)handled|=ControllerNavigation.Dispatch(form,direction);
            return handled;
        }
        if(input.Action=="singlerelease"){held=false;return true;}
        if(Pointed(form) is not {} pointed||Sensitive(pointed))return false;
        if(pointed.CanFocus)pointed.Focus();
        if(input.Action=="singlehold"){held=true;return true;}
        if(input.Action=="rightclick"&&pointed.ContextMenuStrip is {IsDisposed:false} menu)
        {
            menu.Show(form,Point.Round(pointer));return true;
        }
        if(input.Action=="middleclick")return ControllerNavigation.Dispatch(form,16384);
        if(input.Action is not ("singleclick" or "doubleclick"))return false;
        var local=pointed.PointToClient(form.PointToScreen(Point.Round(pointer)));
        if(pointed is ListView rows&&rows.GetItemAt(local.X,local.Y) is {} item)
        {
            if(!rows.MultiSelect)rows.SelectedItems.Clear();
            item.Focused=true;item.Selected=true;
            return input.Action=="singleclick"||ControllerNavigation.Dispatch(form,4096);
        }
        if(pointed is ListBox listBox)
        {
            int index=listBox.IndexFromPoint(local);
            if(index>=0){listBox.SelectedIndex=index;return true;}
            return false;
        }
        if(pointed is TabControl tabs)
        {
            for(int i=0;i<tabs.TabCount;i++)if(tabs.GetTabRect(i).Contains(local)){tabs.SelectedIndex=i;return true;}
        }
        if(pointed is TextBoxBase)return true;
        return ControllerNavigation.Dispatch(form,4096);
    }

    private static bool Sensitive(Control control)=>control is TextBox box&&(box.UseSystemPasswordChar||box.PasswordChar!='\0');

    private static bool Key(Form form,KdeInboundInput input)
    {
        if(input.Alt||input.Super)return false;
        var focus=DesktopAccess.Descendants(form).FirstOrDefault(control=>control.Focused);
        if(focus!=null&&Sensitive(focus))return false;
        if(focus is TextBoxBase {ReadOnly:false} text)
        {
            if(input.Ctrl&&input.Text?.Equals("a",StringComparison.OrdinalIgnoreCase)==true)
            {text.SelectAll();return true;}
            if(input.Ctrl)return false;
            if(input.Text!=null)
            {
                if(text.MaxLength>0&&text.TextLength-text.SelectionLength+input.Text.Length>text.MaxLength)return false;
                text.SelectedText=input.Text;return true;
            }
            int start=text.SelectionStart,length=text.SelectionLength;
            if(input.SpecialKey is 1 or 13)
            {
                if(length==0)
                {
                    int[] positions=StringInfo.ParseCombiningCharacters(text.Text);
                    int edge=input.SpecialKey==1?positions.LastOrDefault(value=>value<start,-1):
                        positions.FirstOrDefault(value=>value>start,text.TextLength);
                    if(edge<0||edge==start)return false;
                    text.Select(Math.Min(start,edge),Math.Abs(start-edge));
                }
                text.SelectedText="";return true;
            }
            if(input.SpecialKey==10){text.Select(0,0);return true;}
            if(input.SpecialKey==11){text.Select(text.TextLength,0);return true;}
        }
        if(input.Ctrl)return false;
        if(input.SpecialKey==2)return form.SelectNextControl(focus,!input.Shift,true,true,true);
        ushort button=input.SpecialKey switch
        {
            4=>4,5=>1,6=>8,7=>2,8=>256,9=>512,12=>4096,14=>8192,23=>16384,_=>0
        };
        if(button==0&&input.Text==" ")button=4096;
        return button!=0&&ControllerNavigation.Dispatch(form,button);
    }

    public void Dispose()
    {
        timer.Dispose();presenter.Dispose();engine.UpdateKdeInputReady(false);target=null;
    }
}

internal sealed partial class MainWindow
{
    private KdeAppInput? kdeAppInput;
    internal bool KdeInputPageAvailable=>settingsWorkspace is not {Visible:true};
}
