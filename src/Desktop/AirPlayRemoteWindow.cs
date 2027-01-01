using MultiTunnelDL.Core;

internal sealed class AirPlayRemoteWindow:Form
{
    private readonly Engine engine;
    private readonly ServiceView service;
    private readonly CancellationTokenSource lifetime=new();
    private readonly FlowLayoutPanel actions=new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
    private readonly Label status=new(){Dock=DockStyle.Fill,Padding=new Padding(8),AccessibleName=I18n.Get("Apple Remote Control Status", "6daee50a599b"),UseMnemonic=false};
    private readonly NumericUpDown position=new(){Minimum=0,Maximum=604800,Width=110,AccessibleName=I18n.Get("Replay position in seconds", "57deaf3ddeb4")};
    private bool lifetimeDisposed;

    internal AirPlayRemoteWindow(Engine engine,ServiceView service)
    {
        this.engine=engine;this.service=service;
        ServicesWindow.Style(this,I18n.Get("AirPlay remote control", "b22e8e9624f2"),new Size(530,250));
        var target=new Label{Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(8),
            Text=service.Name+" · "+service.Url};
        status.Text=I18n.Get("Operate the current playback on the coupled device.", "a26453393a94");
        foreach(var choice in new[]{(I18n.Get("Playback", "033e8fc05dca"),"play"),("Pause","pause"),(I18n.Get("Playback / Pause", "df7bf729f44c"),"toggle"),
            (I18n.Get("Stop", "268829685bf7"),"stop"),(I18n.Get("Back", "548611ce58f7"),"previous"),(I18n.Get("Next", "1e14bdf34c3b"),"next")})
        {
            var button=MainWindow.Button(choice.Item1);button.Click+=async (_,_)=>await Send(choice.Item2,choice.Item1);
            actions.Controls.Add(button);
        }
        var seek=MainWindow.Button(I18n.Get("Jump to position", "dbf0f59ff4ec"));
        seek.Click+=async (_,_)=>await Send("seek","Position "+position.Value+" s",(double)position.Value);
        actions.Controls.AddRange([new Label{Text="Position (s)",AutoSize=true,Margin=new Padding(5,10,0,0)},position,seek]);
        var cancel=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));cancel.Dock=DockStyle.Bottom;cancel.Click+=(_,_)=>Close();
        Controls.AddRange([status,actions,target,cancel]);CancelButton=cancel;
        FormClosed+=(_,_)=>lifetime.Cancel();
    }
    private async Task Send(string action,string title,double? seconds=null)
    {
        actions.Enabled=false;
        try
        {
            var request=new AirPlayRemoteRequest(service.Name,action,seconds);
            var review=engine.PreviewAirPlayRemote(request);
            if(MessageBox.Show(this,title+" auf "+review.Name+" ("+review.Receiver+(I18n.Get(") over", "2a7c04e2c09e") + " ")+review.Adapter+(" " + I18n.Get("Executed?", "acef24316c97")),
                "AirPlay remote control",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            status.Text=I18n.Get("Command is transmitted via the coupled data channel …", "21e9bce8299e");
            var result=await engine.CommandAirPlayRemote(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
            if(!IsDisposed)status.Text=result.Accepted?I18n.Get("Apple has confirmed the order.", "f188ce178598"):I18n.Get("No confirmation.", "2a48d6041bbd");
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{if(!IsDisposed)actions.Enabled=true;}
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!lifetimeDisposed){lifetimeDisposed=true;lifetime.Cancel();lifetime.Dispose();}
        base.Dispose(disposing);
    }
}
