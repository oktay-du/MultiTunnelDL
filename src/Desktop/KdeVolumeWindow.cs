using MultiTunnelDL.Core;

internal sealed class KdeVolumeWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Audio outputs of the remote station", "0a26de717c8e")};
    private readonly NumericUpDown level=new(){Width=110,Minimum=0,Maximum=100,AccessibleName=I18n.Get("New volume in equipment units", "d225331d297f")};
    private readonly CheckBox changeLevel=new(){Text=I18n.Get("Changes in volume", "209c1cb3ebc6"),AutoSize=true};
    private readonly ComboBox mute=new(){Width=170,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Changing muting", "f055826a9f2e")};
    private readonly CheckBox enable=new(){Text=I18n.Get("Select as standard output", "7422f50942a9"),AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=32,UseMnemonic=false,AccessibleName=I18n.Get("Volume control status", "ae69a658cc47")};
    private readonly Button refresh=MainWindow.Button(I18n.Get("Request list", "e1bacc05a7f7")),apply=MainWindow.Button(I18n.Get("Apply …", "fb13427eb955"),true);
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=750};
    private KdeVolumeSink[] previous=[];
    private bool updating,busy;
    internal KdeVolumeWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;
        ServicesWindow.Style(this,I18n.Get("KDE Connect · Audio outputs", "2e4506f96c42"),new Size(780,430));
        MinimumSize=new Size(640,350);FormBorderStyle=FormBorderStyle.Sizable;
        list.Columns.Add("Audioausgang",340);list.Columns.Add(I18n.Get("Volume", "3d1236b60cb9"),160);list.Columns.Add("Ton",100);list.Columns.Add("Standard",100);
        mute.Items.AddRange([I18n.Get("Maintained", "05efdf1385f5"),I18n.Get("Muting", "ebe98d7263f0"),I18n.Get("Turn on sound", "1640e3408353")]);mute.SelectedIndex=0;
        var controls=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(6)};
        controls.Controls.AddRange([changeLevel,level,mute,enable]);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([refresh,apply,close]);Controls.AddRange([list,status,controls,actions]);CancelButton=close;
        list.SelectedIndexChanged+=(_,_)=>{if(!updating)SelectSink();};
        changeLevel.CheckedChanged+=(_,_)=>UpdateActions();mute.SelectedIndexChanged+=(_,_)=>UpdateActions();enable.CheckedChanged+=(_,_)=>UpdateActions();
        refresh.Click+=async(_,_)=>await Execute(async()=>{await engine.RefreshKdeVolume(new(session,true),lifetime.Token);status.Text=I18n.Get("Audio outputs are requested.", "e316a953bb77");});
        apply.Click+=async(_,_)=>await Execute(Apply);
        timer.Tick+=(_,_)=>Render();Render();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private KdeVolumeSink? Selected()=>list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as KdeVolumeSink;
    private void SelectSink()
    {
        if(Selected() is {} sink)
        {
            level.Maximum=sink.MaxVolume;level.Value=sink.Volume;
        }
        changeLevel.Checked=false;mute.SelectedIndex=0;enable.Checked=false;UpdateActions();
    }
    private void UpdateActions()
    {
        bool selected=Selected()!=null&&!busy;
        refresh.Enabled=!busy;changeLevel.Enabled=selected;level.Enabled=selected&&changeLevel.Checked;
        mute.Enabled=enable.Enabled=selected;apply.Enabled=selected&&(changeLevel.Checked||mute.SelectedIndex>0||enable.Checked);
    }
    private void Render()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var current=engine.KdeVolume(new(session,true));
            if(!previous.SequenceEqual(current))
            {
                string? key=Selected()?.Name;
                updating=true;list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    foreach(var sink in current)
                    {
                        int percent=(int)Math.Round(sink.Volume*100d/sink.MaxVolume);
                        var item=new ListViewItem([sink.Description,$"{percent} % ({sink.Volume}/{sink.MaxVolume})",sink.Muted?I18n.Get("Silent", "d9b25d566f67"):"An",sink.Enabled?I18n.Get("Yes", "cde9e58a9a4e"):""]){Tag=sink};
                        list.Items.Add(item);if(sink.Name==key)item.Selected=true;
                    }
                }
                finally{list.EndUpdate();updating=false;}
                previous=current;
                if(Selected()?.Name!=key)SelectSink();
                else if(Selected() is {} sink)
                {
                    level.Maximum=sink.MaxVolume;
                    if(!changeLevel.Checked)level.Value=sink.Volume;
                }
            }
            UpdateActions();
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {list.Items.Clear();previous=[];refresh.Enabled=apply.Enabled=false;status.Text=I18n.Display(error.Message);}
    }
    private async Task Execute(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;UpdateActions();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Render();}
    }
    private async Task Apply()
    {
        if(Selected() is not {} sink)return;
        bool? muted=mute.SelectedIndex==0?null:mute.SelectedIndex==1;
        var request=new KdeVolumeRequest(session,sink.Name,changeLevel.Checked?(int)level.Value:null,muted,enable.Checked);
        var review=engine.PreviewKdeVolume(request);
        string change=(review.Volume.HasValue?$"\nNoise: {review.Volume.Value*100d/review.Sink.MaxVolume:N0} %":"")+
            (review.Muted.HasValue?review.Muted.Value?("\n" + I18n.Get("Muting", "ebe98d7263f0")):("\n" + I18n.Get("Turn on sound", "1640e3408353")):"")+
            (review.Enable?("\n" + I18n.Get("Select as standard output", "52c8b6b9f3e9")):"");
        if(MessageBox.Show(this,review.Peer+"\n"+review.Sink.Description+change,"Confirm audio output",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        await engine.SetKdeVolume(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        if(!IsDisposed){status.Text=I18n.Get("Change requested. The counterpart shall report the actual status.", "aa6b81201605");SelectSink();}
    }
}
