using System.Drawing.Drawing2D;
using MultiTunnelDL.Core;

internal sealed class KdePresenterOverlay:Form
{
    internal KdePresenterOverlay()
    {
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        Size=new(32,32);BackColor=Color.Magenta;TransparencyKey=Color.Magenta;
        AccessibleName=I18n.Get("Presentation pointer of the coupled counter-station", "a83391d67ec7");
        SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);
    }
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams
    {
        get{var value=base.CreateParams;value.ExStyle|=0x08000000|0x00000020|0x00000080;return value;}
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using var outer=new SolidBrush(Color.FromArgb(195,20,20));using var border=new Pen(Color.White,2);
        e.Graphics.FillEllipse(outer,5,5,22,22);e.Graphics.DrawEllipse(border,5,5,22,22);
        e.Graphics.FillEllipse(Brushes.White,13,13,6,6);
    }
}
internal sealed class KdePresenterDisplay:IDisposable
{
    private readonly Engine engine;
    private KdePresenterOverlay? overlay;
    private Form? target;
    private string? session;
    private PointF position=new(.5f,.5f);
    internal KdePresenterDisplay(Engine engine)=>this.engine=engine;
    internal void Poll(Form? active,bool ready)
    {
        ready=ready&&(active is MediaPlayerWindow or TheaterWindow or LibraryReaderWindow);
        if(active!=target)
        {
            Reset();engine.UpdateKdePresenterReady(false);
        }
        string? current=engine.UpdateKdePresenterReady(ready);
        if(current==null||!ready||active==null){Reset();return;}
        if(current!=session){Reset();session=current;}
        target=active;
        var motion=engine.TakeKdePresenter(current);
        if(motion.Stop){overlay?.Hide();position=new(.5f,.5f);return;}
        var client=active.ClientRectangle;
        if(client.Width<=0||client.Height<=0){Reset();return;}
        position=new(Math.Clamp(position.X+(float)motion.X,0,1),
            Math.Clamp(position.Y+(float)(motion.Y*client.Width/client.Height),0,1));
        overlay??=new();
        var screen=active.PointToScreen(new Point((int)(client.Width*position.X),(int)(client.Height*position.Y)));
        overlay.Location=new(screen.X-overlay.Width/2,screen.Y-overlay.Height/2);
        if(!overlay.Visible)overlay.Show(active);
    }
    private void Reset()
    {
        overlay?.Dispose();overlay=null;target=null;session=null;position=new(.5f,.5f);
    }
    public void Dispose(){Reset();engine.UpdateKdePresenterReady(false);}
}

internal sealed class KdePresenterWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly Panel pad=new(){Dock=DockStyle.Fill,TabStop=true,BackColor=SystemColors.ControlDark,AccessibleName=I18n.Get("Presentation area", "bee4b650f333"),
        AccessibleDescription=I18n.Get("Move the pointer on the opposite location with mouse or arrow keys.", "d6d919a64f6d")};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=28,AccessibleName=I18n.Get("Presentation status", "38191bc8a5d5")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=33};
    private readonly CancellationTokenSource lifetime=new();
    private Point? last;
    private double dx,dy;
    private bool running,held,visible,stopPending,closing,closed;
    internal KdePresenterWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;
        ServicesWindow.Style(this,I18n.Get("KDE Connect · Presentation pointer", "116ea0a5558c"),new Size(560,420));
        MinimumSize=new Size(380,290);FormBorderStyle=FormBorderStyle.Sizable;
        var info=new Label{Dock=DockStyle.Top,Height=44,Text=I18n.Get("Drag on the surface or use the arrow keys.", "7be1324b3ab6")};
        var stop=MainWindow.Button(I18n.Get("Pointer of", "383f25a51251"));var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};actions.Controls.AddRange([stop,close]);
        Controls.AddRange([pad,info,status,actions]);
        pad.Paint+=(_,e)=>{var center=new Point(pad.Width/2,pad.Height/2);using var pen=new Pen(SystemColors.ControlText,2);
            e.Graphics.DrawLine(pen,center.X-15,center.Y,center.X+15,center.Y);e.Graphics.DrawLine(pen,center.X,center.Y-15,center.X,center.Y+15);};
        pad.MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left){pad.Focus();pad.Capture=true;held=true;last=e.Location;visible=true;}};
        pad.MouseMove+=(_,e)=>{if(held&&last is {} point){MovePointer((e.X-point.X)/(double)Math.Max(1,pad.Width),(e.Y-point.Y)/(double)Math.Max(1,pad.Width));last=e.Location;}};
        pad.MouseUp+=(_,_)=>StopPointer();pad.MouseCaptureChanged+=(_,_)=>{if(!pad.Capture&&held)StopPointer();};
        pad.PreviewKeyDown+=(_,e)=>{if(e.KeyCode is Keys.Up or Keys.Down or Keys.Left or Keys.Right)e.IsInputKey=true;};
        pad.KeyDown+=(_,e)=>{switch(e.KeyCode){case Keys.Up:MovePointer(0,-.025);break;case Keys.Down:MovePointer(0,.025);break;
            case Keys.Left:MovePointer(-.025,0);break;case Keys.Right:MovePointer(.025,0);break;case Keys.Escape:StopPointer();break;default:return;}
            e.Handled=e.SuppressKeyPress=true;};
        stop.Click+=(_,_)=>StopPointer();close.Click+=(_,_)=>Close();
        Deactivate+=(_,_)=>StopPointer();
        timer.Tick+=async(_,_)=>await Flush();timer.Start();
        FormClosing+=async(_,e)=>{
            if(closed)return;e.Cancel=true;if(closing)return;closing=true;StopPointer();timer.Stop();
            try
            {
                while(running)await Task.Delay(20);
                await engine.SendKdePresenter(new(session,Stop:true,Confirm:true),lifetime.Token);
            }
            catch(Exception error)when(error is not OutOfMemoryException){}
            finally{closed=true;Close();}
        };
        FormClosed+=(_,_)=>{timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private void MovePointer(double x,double y)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered||closing)return;
        dx=Math.Clamp(dx+x,-1,1);dy=Math.Clamp(dy+y,-1,1);visible=true;
    }
    private void StopPointer()
    {
        held=false;last=null;pad.Capture=false;dx=dy=0;
        if(visible)stopPending=true;visible=false;
    }
    private async Task Flush()
    {
        if(running||closing||IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered)StopPointer();
        if(!stopPending&&!visible)return;
        bool stop=stopPending;double x=dx,y=dy;stopPending=false;dx=dy=0;
        running=true;
        try
        {
            await engine.SendKdePresenter(new(session,x,y,stop,true),lifetime.Token);
            if(!IsDisposed)status.Text=stop?I18n.Get("Pointer is hidden.", "ccdf7a1c97a4"):I18n.Get("Pointer on the coupled device.", "b173807b9db2");
            if(!held&&!stop&&x==0&&y==0)visible=false;
        }
        catch(Exception error)when(error is not OutOfMemoryException){visible=false;held=false;if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{running=false;}
    }
}
