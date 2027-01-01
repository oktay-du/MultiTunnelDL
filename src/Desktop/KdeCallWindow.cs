using MultiTunnelDL.Core;

internal sealed class KdeCallWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Call events of the coupled counterpart", "4eb192689e48")};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=34,UseMnemonic=false,AccessibleName=I18n.Get("Call status", "02ae5131af25")};
    private readonly Button mute=MainWindow.Button(I18n.Get("Mute the bell …", "bde0358cf183"),true);
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=750};
    private KdeCallEvent[] previous=[];
    private bool busy;
    internal KdeCallWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;
        ServicesWindow.Style(this,I18n.Get("KDE Connect · Calls", "43ea670db49c"),new Size(810,400));
        MinimumSize=new Size(600,300);FormBorderStyle=FormBorderStyle.Sizable;
        foreach(var (name,width) in new[]{(I18n.Get("Time", "74f24931f4dc"),140),(I18n.Get("Contact details", "325eecf9d301"),180),(I18n.Get("Number", "9732e5129468"),150),("Status",120),("Player",130)})list.Columns.Add(name,width);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(6)};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        bar.Controls.AddRange([mute,close]);Controls.AddRange([list,status,bar]);CancelButton=close;
        mute.Click+=async(_,_)=>await Mute();
        list.SelectedIndexChanged+=(_,_)=>EnableMute();
        timer.Tick+=(_,_)=>Render();Render();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private KdeCallEvent? Selected()=>list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as KdeCallEvent;
    private void EnableMute()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered){mute.Enabled=false;return;}
        var current=engine.KdeCurrent();
        mute.Enabled=!busy&&current.Id==session&&current.Paired&&current.Ringing&&Selected()?.Event=="ringing"&&
            previous.Count(item=>item.Event=="ringing")==1&&(current.RemoteCapabilities??[]).Contains("kdeconnect.telephony.request_mute");
    }
    private void Render()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var calls=engine.KdeCalls(new(session,true));
            if(!previous.SequenceEqual(calls))
            {
                string? key=Selected()?.Id;
                list.BeginUpdate();list.Items.Clear();
                foreach(var call in calls)
                {
                    string state=call.Event switch{"ringing"=>I18n.Get("Ringer", "7ceb9ab99e8f"),"talking"=>I18n.Get("In conversation", "8f5bd1adbb4c"),"missedCall"=>I18n.Get("Missed", "46f5ca966f68"),"ended"=>"Ended",_=>I18n.Get("Expired", "8e93f2e8507d")};
                    var item=new ListViewItem([call.Updated.ToLocalTime().ToString("g"),call.Contact,call.Number,state,
                        call.PlayerPauseRequested?I18n.Get("Pause requested", "16f31fa20420"):""]){Tag=call};list.Items.Add(item);
                    if(call.Id==key||key==null&&call.Event=="ringing")item.Selected=true;
                }
                list.EndUpdate();previous=calls;
            }
            EnableMute();
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {list.Items.Clear();previous=[];mute.Enabled=false;status.Text=I18n.Display(error.Message);}
    }
    private async Task Mute()
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered||Selected() is not {} call)return;
        busy=true;mute.Enabled=false;
        try
        {
            var request=new KdeCallMuteRequest(session,call.Id);
            var review=engine.PreviewKdeCallMute(request);
            if(MessageBox.Show(this,(I18n.Get("Ringing on", "57066aa042a1") + " ")+review.Peer+(" " + I18n.Get("Mute?", "0eac47298fa7") + "\n")+review.Call.Contact+" "+review.Call.Number,
                "Call",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes||
                LocalUsers.Locked||LocalSessionGuard.Covered)return;
            await engine.MuteKdeCall(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
            if(!IsDisposed)status.Text=I18n.Get("Muting is required.", "318490f5f028");
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Render();}
    }
}
