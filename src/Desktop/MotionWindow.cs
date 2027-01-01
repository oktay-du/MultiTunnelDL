using MultiTunnelDL.Core;

internal sealed class MotionWindow:Form
{
    private readonly PictureBox before=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.Black,AccessibleRole=AccessibleRole.Graphic};
    private readonly PictureBox after=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.Black,AccessibleRole=AccessibleRole.Graphic};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(750,0),UseMnemonic=false};
    private readonly Label clock=new(){AutoSize=true,UseMnemonic=false};
    private readonly Button run=new(){Text=I18n.Get("&calculation", "7e0ebe941915"),AutoSize=true,Name="motionRun"};
    private readonly Button play=new(){Text=I18n.Get("Start preview", "0bb8401fba08"),AutoSize=true,Enabled=false,Name="motionPlay"};
    private readonly TrackBar timeline=new(){Minimum=0,Maximum=MotionPreview.Count-1,SmallChange=1,LargeChange=1,Dock=DockStyle.Fill,Enabled=false,TabIndex=1};
    private readonly System.Windows.Forms.Timer clockTick=new(){Interval=MotionPreview.Step};
    private readonly string? path;
    private readonly int start;
    private readonly string device;
    private readonly CheckBox vsr=new(){AutoSize=true,Name="motionVsr",Text="Windows VSR · 2×",AccessibleDescription=I18n.Get("Uses Windows Video AI for this preview.", "5672b0ac6af3")};
    private CancellationTokenSource? current;
    private PreviewSequence? sequence;
    internal MotionWindow():this(null,0,"cpu"){}
    internal MotionWindow(string? path,int start,string device)
    {
        this.path=path;this.start=start;this.device=device;
        ServicesWindow.Style(this,I18n.Get("Video Preview · Before and After", "134d4a179d8d"),new Size(846,537));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(440,320);
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=6,Dock=DockStyle.Fill,Padding=new Padding(14)};
        for(int i=0;i<6;i++)root.RowStyles.Add(new RowStyle(i==1?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        root.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(760,0),
            Text=I18n.Get("On the left, the reference images up to 480 × 270 pixels, on the right, double magnification; up to eight images at 250 ms apart, without sound.", "f6a36eb52a02")},0,0);
        var images=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        images.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        images.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        DesktopAccess.Identify(before,"motionSource","Vergleichsbild");
        DesktopAccess.Identify(after,"motionResult",I18n.Get("Double magnified image", "8cea37ea7b7d"));
        images.Controls.Add(before,0,0);images.Controls.Add(after,1,0);
        root.Controls.Add(images,0,1);
        DesktopAccess.Identify(timeline,"motionStep",I18n.Get("Select the image", "a37b4f364434"));
        root.Controls.Add(timeline,0,2);
        root.Controls.Add(clock,0,3);
        DesktopAccess.Status(status,"motionStatus","Videovorschau");
        root.Controls.Add(status,0,4);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=0};
        var close=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,DialogResult=DialogResult.Cancel};
        buttons.Controls.AddRange([vsr,run,play,close]);
        vsr.Enabled=!OfflineTestGuard.IsSealed && !AiPreferences.Load().LocalDisabled;
        root.Controls.Add(buttons,0,5);
        CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(790,475),buttons,timeline);
        run.Enabled=!AiPreferences.Load().LocalDisabled;
        status.Text=!run.Enabled?I18n.Get("Local AI is deactivated.", "5f417dee1912"):path==null?I18n.Get("Example with a moving circle. Calculation does not start playback.", "65cf1339676c"):I18n.Get("Comparison from the selected position. The exact time depends on the video format.", "397e5928c0ac");
        run.Click+=async (_,_)=>{if(current!=null)current.Cancel();else await Prepare();};
        timeline.ValueChanged+=(_,_)=>Present();
        timeline.Scroll+=(_,_)=>Pause();
        clockTick.Tick+=(_,_)=>{if(timeline.Value==timeline.Maximum)Pause();else timeline.Value++;};
        play.Click+=(_,_)=>{
            if(clockTick.Enabled){Pause();return;}
            if(timeline.Value==timeline.Maximum)timeline.Value=0;
            play.Text="Pause";clockTick.Start();
        };
    }
    internal void StepByController(bool forward)
    {
        Pause();
        timeline.Value=Math.Clamp(timeline.Value+(forward?1:-1),timeline.Minimum,timeline.Maximum);
    }
    private void Pause(){clockTick.Stop();play.Text=I18n.Get("Start preview", "0bb8401fba08");}
    private void Clear(){
        foreach(var box in new[]{before,after}){
            var old=box.Image;box.Image=null;old?.Dispose();
        }
    }
    private void Present()
    {
        if(sequence==null)return;
        var pair=sequence.Frames[timeline.Value];
        Clear();
        before.Image=VisionWindow.BitmapFrom(pair.Before);
        after.Image=VisionWindow.BitmapFrom(pair.After);
        clock.Text=$"{I18n.Get("Picture", "375e84034b8f")} {timeline.Value+1} von {sequence.Frames.Length} · Position {pair.RequestedMs/1000.0:0.00} s · {pair.Before.Width} × {pair.Before.Height} → {pair.After.Width} × {pair.After.Height}";
        timeline.AccessibleDescription=clock.Text;
    }
    private async Task Prepare()
    {
        using var cts=current=new CancellationTokenSource();
        Pause();Clear();sequence=null;clock.Text="";
        play.Enabled=timeline.Enabled=false;
        run.Text=I18n.Get("Cancel", "f7ff1178af20");
        status.Text=I18n.Get("Comparative images are calculated locally …", "e57fa4eed5e1");
        try{
            var selected=vsr.Checked?"vsr":device;
            vsr.Enabled=false;
            var progress=new Progress<string>(line=>{
                if(!IsDisposed && current==cts && !cts.IsCancellationRequested)status.Text=line;
            });
            var value=await Task.Run(()=>MotionPreview.Compute(path,start,selected,cts.Token,progress),cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(IsDisposed)return;
            AiPreferences.RequireLocal();
            timeline.Value=0;
            timeline.Maximum=value.Frames.Length-1;
            sequence=value;
            Present();
            play.Enabled=timeline.Enabled=timeline.Maximum>0;
            string backend=value.Backend switch{"vsr"=>I18n.Get("Windows VideoScaler Supported", "cdaef7dd6710"),"winml"=>"Windows ML · CPU","directx"=>"Windows ML · "+ComputeWindow.AdapterText(value.Adapter),_=>"CPU · intern"};
            status.Text=backend+(value.EndedEarly?(" " + I18n.Get("· Further pictures were not readable.", "00b2525b4b92")):(" " + I18n.Get("· Compare with the arrow keys individually.", "951d72376a39")));
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Calculation aborted.", "40793ca2c0fd");}
        catch(Exception e){if(!IsDisposed)status.Text=e is FormatException or NotSupportedException?e.Message:I18n.Get("The preview could not be generated.", "2250b089aac4");}
        finally{
            current=null;
            if(!IsDisposed){run.Text=I18n.Get("&calculation", "7e0ebe941915");vsr.Enabled=!OfflineTestGuard.IsSealed && !AiPreferences.Load().LocalDisabled;}
        }
    }
    protected override void Dispose(bool disposing){
        if(disposing && !IsDisposed){
            current?.Cancel();clockTick.Dispose();Clear();sequence=null;
        }
        base.Dispose(disposing);
    }
}
