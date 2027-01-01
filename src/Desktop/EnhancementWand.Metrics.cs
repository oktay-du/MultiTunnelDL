using System.Diagnostics;

internal sealed partial class TheaterPlayer
{
    internal readonly record struct Counters(object Stream,long Time,int Output,int Generated,int Pairs,
        int Processed,long WaitTicks,int Flags,int Sync,int LocalMs);
    internal Counters? SampleCounters()=>rtx is {Ready:true,Failed:false} s?
        new(s,Stopwatch.GetTimestamp(),s.Rendered,s.Generated,s.Midpoints,s.ProcessedCount,
            Interlocked.Read(ref s.WorkerTicks),s.LastFilters,correction,s.CpuTime):null;
}

internal sealed partial class EnhancementWand
{
    private bool metricsEnabled;
    private MeterWindow? meter;
    private TheaterPlayer.Counters? baseline;
    private void ShowMetrics(bool on)
    {
        metricsEnabled=on;
        baseline=null;
        if(on)overlayClock.Start();
        else{
            meter?.Dispose();meter=null;
            if(!useLayer)overlayClock.Stop();
        }
    }
    private void RefreshMeter()
    {
        var host=viewport.FindForm();
        if(host is not {Visible:true,Enabled:true} || host.WindowState==FormWindowState.Minimized ||
            !viewport.Visible || !viewport.IsHandleCreated || LocalSessionGuard.Covered ||
            (!host.ContainsFocus && Form.ActiveForm!=host && !menu.Visible) ||
            player is not {} current || current.SampleCounters() is not {} now){
            meter?.Hide();baseline=null;return;
        }
        var area=Rectangle.Intersect(viewport.RectangleToScreen(viewport.ClientRectangle),
            host.RectangleToScreen(host.ClientRectangle));
        if(meter==null || meter.IsDisposed)meter=new MeterWindow();
        if(baseline is not {} old || old.Stream!=now.Stream){
            baseline=now;
            meter.SetRows(I18n.Get("The frame rate is measured …", "091854c1fec3"),"","");
        }
        else if(Stopwatch.GetElapsedTime(old.Time,now.Time).TotalSeconds is >=1 and var dt){
            baseline=now;
            int count=now.Output-old.Output;
            int batch=now.Processed-old.Processed;
            double output=count/dt,fg=(now.Generated-old.Generated)/dt;
            double wait=(now.WaitTicks-old.WaitTicks)*1000d/Stopwatch.Frequency/Math.Max(1,batch);
            var effect=current.Effect;
            var title=(effect&TheaterPlayer.Scalers)!=0?TheaterPlayer.ScalerName(effect):"Video";
            if(effect.HasFlag(VideoEffect.DlssNr))title+=(" " + I18n.Get("+ NR", "9f9a2571ac4d"));
            var parts=new List<string>();
            if(effect!=VideoEffect.LocalFrames){
                int f=now.Flags;
                int look=(f>>3)&7;
                parts.Add(look>0?TheaterPlayer.LookName((PictureLook)look):current.Colors.Levels==0x64646464 && current.Colors.Gains==0x64646464?"Originalfarben":I18n.Get("Own colours", "9c4aa02efe4e"));
                if(current.Colors.Sharpness>0)parts.Add($"{I18n.Get("Sharpness", "2e73b4abff82")} {current.Colors.Sharpness}");
                if((f&2)!=0)parts.Add($"Detailnetz {(f>>8)&127} %");
                if((f&(1<<29))!=0)parts.Add("Debanding");
                if((f&4)!=0)parts.Add("Entrauschen");
            }
            if((effect&TheaterPlayer.Generators)!=0)title+=" · "+TheaterPlayer.EffectName(effect&TheaterPlayer.Generators);
            else if(fg>0)title+=(" " + I18n.Get("· Local", "4154cf93311d"));
            string times=effect==VideoEffect.LocalFrames?$"Interpolation {now.LocalMs} ms":
                $"GPU Waiting Time {wait:0.0} ms";
            if(effect.HasFlag(VideoEffect.DlssFg))times+=$"   ·   NVIDIA {(now.Pairs-old.Pairs)/dt:0.0} {I18n.Get("Pairs/s", "3204d463aa55")}";
            meter.SetRows(count>0?$"{title}    {current.SourceRate:0.##} {I18n.Get("fps source +", "d76a42ce8bec")}   {fg:0.0} fps FG   →   {output:0.0} {I18n.Get("fps output", "72151c86b989")}":title+("    " + I18n.Get("No expenditure", "e5a744b48d09")),
                count>0?$"{times}   ·   Ø {1000/output:0.0} {I18n.Get("ms/image · sound offset", "ba6e3fd3a172")} {now.Sync} ms":"",
                string.Join("   ·   ",parts));
        }
        meter.AlignTo(host,area,viewport.DeviceDpi);
    }

    // Independent of the video surface. Never intercept clicks, keyboard focus
    // or a screenshot of the decoded frame.
    private sealed class MeterWindow:Form
    {
        private string[] rows=[];
        private int lastDpi;
        private Font? headline,caption;
        internal MeterWindow(){
            FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
            AutoScaleMode=AutoScaleMode.None;DoubleBuffered=true;
            BackColor=Color.FromArgb(13,17,27);Opacity=.91;
        }
        protected override bool ShowWithoutActivation=>true;
        protected override CreateParams CreateParams{
            get{var cp=base.CreateParams;cp.ExStyle|=0x08000000|0x80|0x20|0x80000;return cp;}
        }
        internal void SetRows(params string[] text){
            rows=text;
            AccessibleName=string.Join(" ",rows);
            Invalidate();
        }
        internal void AlignTo(Form host,Rectangle area,int dpi){
            int pad=Math.Max(8,dpi/8);
            int w=Math.Min(660*dpi/96,area.Width-2*pad),h=92*dpi/96;
            if(w<300 || area.Height<h*2){Hide();return;}
            if(lastDpi!=dpi){
                lastDpi=dpi;
                headline?.Dispose();caption?.Dispose();
                headline=new Font("Segoe UI",16*dpi/96f,FontStyle.Bold,GraphicsUnit.Pixel);
                caption=new Font("Segoe UI",14*dpi/96f,FontStyle.Regular,GraphicsUnit.Pixel);
            }
            var rect=new Rectangle(area.Left+pad,area.Top+pad,w,h);
            if(Bounds!=rect)Bounds=rect;
            if(!Visible)Show(host);
        }
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);
            int pad=lastDpi/8,step=(Height-pad)/3;
            for(int i=0;i<rows.Length;i++)
                TextRenderer.DrawText(e.Graphics,rows[i],i==0?headline:caption,
                    new Rectangle(pad,pad/2+step*i,Width-2*pad,step),
                    i==0?Color.FromArgb(112,247,207):i==1?Color.White:Color.FromArgb(209,214,232),
                    TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        }
        protected override void Dispose(bool disposing){
            if(disposing){headline?.Dispose();caption?.Dispose();}
            base.Dispose(disposing);
        }
    }
}
