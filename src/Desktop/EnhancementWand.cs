using System.Drawing.Drawing2D;
using MultiTunnelDL.Core;

// A single keyboard target moves between the left edge and the transport bar.
// Overlay placement never changes the user's choice of image processing.
internal sealed partial class EnhancementWand : FlowLayoutPanel
{
    private readonly Control viewport;
    private readonly FlowLayoutPanel bar;
    private readonly Button wand=new(){Name="toggleEnhancement",FlatStyle=FlatStyle.Flat,Margin=Padding.Empty,Cursor=Cursors.Hand};
    private readonly Button options=new(){Text="▾",FlatStyle=FlatStyle.Flat,Margin=Padding.Empty,Cursor=Cursors.Hand,
        AccessibleName=I18n.Get("Image Improvement Settings", "d173431e1ae0")};
    private readonly ToolTip tips=new();
    private readonly ContextMenuStrip menu=new();
    private readonly Action<bool>? imageToggle;
    private readonly Action<bool>? imageCompare;
    private bool imageSplit;
    private bool Comparing=>player?.Comparing??imageSplit;
    private bool ComparisonAvailable=>active && !busy && (imageCompare!=null || player?.CanCompare==true);
    private readonly Action<string> message;
    private readonly int order;
    private TheaterPlayer? player;
    private bool active,busy,canShow;
    private long privacyPoll;
    internal EnhancementWand(Control viewport,FlowLayoutPanel bar,Action<string> message,Action<bool>? imageToggle=null,Action<bool>? imageCompare=null)
    {
        this.viewport=viewport;this.bar=bar;this.message=message;this.imageToggle=imageToggle;this.imageCompare=imageCompare;
        order=bar.Controls.Count;
        AccessibleName=I18n.Get("Local image enhancement", "e2798ab1e16b");
        AccessibleRole=AccessibleRole.ToolBar;
        AutoSize=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;
        WrapContents=false;Padding=Padding.Empty;TabStop=false;
        int px=DesktopAppearance.Current.TouchTargets?46:36;
        wand.Size=new Size(px+4,px);options.Size=new Size(px-8,px);
        wand.FlatAppearance.BorderSize=options.FlatAppearance.BorderSize=0;
        wand.Paint+=DrawWand;
        wand.Click+=(_,_)=>Toggle();
        wand.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Down){MenuOptions();e.SuppressKeyPress=true;}};
        options.Click+=(_,_)=>MenuOptions();
        tips.SetToolTip(options,I18n.Get("Strength, display and options", "aa8f91e8df2b"));
        Controls.AddRange([wand,options]);
        viewport.SizeChanged+=Align;
        SizeChanged+=Align;
        overlayClock.Tick+=KeepLayer;
        Place();
        UpdateState(imageToggle!=null,false);
    }
    private void Align(object? sender,EventArgs e)
    {
        if(Parent==viewport)Location=new Point(Math.Max(6,viewport.DeviceDpi/10),Math.Max(2,(viewport.Height-Height)/2));
    }
    private void Place()
    {
        bool floating=AiPreferences.Load().WandOverlay;
        var owner=floating?viewport:bar;
        owner.Controls.Add(this);
        if(floating){BringToFront();Align(null,EventArgs.Empty);}
        else bar.Controls.SetChildIndex(this,Math.Min(order,bar.Controls.Count-1));
        SetupLayer();
    }
    private void DrawWand(object? sender,PaintEventArgs args)
    {
        var g=args.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(wand.ClientSize.Width/40f,wand.ClientSize.Height/36f);
        using var pen=new Pen(wand.ForeColor,1.85f){StartCap=LineCap.Round,EndCap=LineCap.Round};
        g.DrawPolygon(pen,[new PointF(9,25),new PointF(12,28),new PointF(26,14),new PointF(23,11)]);
        g.DrawLine(pen,19,15,22,18);
        void Shine(int x,int y,int n)
        {
            g.DrawLine(pen,x-n,y,x+n,y);
            g.DrawLine(pen,x,y-n,x,y+n);
        }
        Shine(29,8,3);Shine(14,10,2);Shine(29,21,2);
        if(active)g.DrawLine(pen,16,32,25,32);
        if(busy)g.DrawArc(pen,4,2,32,32,60,220);
    }
    internal void UpdateState(bool available,bool on,bool pending=false)
    {
        canShow=available;
        active=on && available;busy=pending;
        if(!active)imageSplit=false;
        wand.Enabled=available && !AiPreferences.Load().LocalDisabled;
        string label=pending?I18n.Get("Discontinuation of the enlargement", "2ec1b0531ed1"):active?I18n.Get("Show original picture", "80dceff55127"):I18n.Get("Improving image locally", "44a358de4547");
        if(!wand.Enabled)label=available?I18n.Get("Local AI is turned off", "21035b1a0068"):I18n.Get("Not available for this reproduction", "840fac1ab029");
        string hint=ComparisonAvailable?(" " + I18n.Get("· Switchover+F8", "f19d62c7db8e") + " ")+(Comparing?I18n.Get("End of the comparison", "90d7a40d4d8f"):I18n.Get("Before and After", "29188b0c819a")):"";
        tips.SetToolTip(wand,label+" · F8"+hint);
        wand.AccessibleName=label;
        wand.AccessibleDescription=(pending?I18n.Get("Is calculated", "26784766448d"):active?I18n.Get("Active", "8163454f378f"):I18n.Get("Off", "f0ce94502ed9"))+(" " + I18n.Get("· Switch F8 · Down arrow for settings", "366218e28e73"))+hint;
        bool contrast=SystemInformation.HighContrast;
        wand.BackColor=options.BackColor=contrast?(active?SystemColors.Highlight:SystemColors.Control):
            active?Color.FromArgb(100,61,189):Color.FromArgb(38,38,48);
        wand.ForeColor=options.ForeColor=contrast?(active?SystemColors.HighlightText:SystemColors.ControlText):
            active?Color.White:Color.FromArgb(198,197,212);
        wand.Invalidate();
        if(useLayer)KeepLayer(null,EventArgs.Empty);
    }
    private CancellationTokenSource? rtxProbe;
    private void CheckRtx()=>ProbeRtx(false);
    private async void ProbeRtx(bool automatic)
    {
        if(player is not {} current || !wand.Enabled || rtxProbe!=null)return;
        using var running=new CancellationTokenSource();
        rtxProbe=running;
        try
        {
            if(!automatic)message(I18n.Get("Check the available video effects …", "3d8533c95706"));
            var result=automatic?await VideoRtx.AutoProbe(running.Token,current.PlaybackDevice)
                :await VideoRtx.ProbeDevice(running.Token,current.PlaybackDevice);
            if(IsDisposed || running.IsCancellationRequested || player!=current || LocalSessionGuard.Covered)return;
            if(AiPreferences.Load().LocalDisabled)return;
            current.RtxSupport=result;
            if(automatic){privacyPoll=0;return;}
            attempted=WandPreset.None;
            rtxProbe=null;
            message(result.Detail+(" " + I18n.Get("· Selection in the Magic Wand", "25dfb40116f9")));
            if(FindForm() is {ContainsFocus:true} && !menu.Visible)
            {
                MenuOptions();
                if(menu.Visible && menu.Items["NvidiaEffects"] is ToolStripMenuItem item && item.Enabled)item.ShowDropDown();
            }
        }
        catch(OperationCanceledException){}
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            if(!IsDisposed && !running.IsCancellationRequested){
                if(automatic)attempted=current.SourcePreset;
                message(I18n.Get("GPU exam failed. You can re-examine in the wand.", "49847a4aed55"));
            }
        }
        finally{if(rtxProbe==running)rtxProbe=null;}
    }
    private void NvidiaMenu(TheaterPlayer current)
    {
        var group=new ToolStripMenuItem(I18n.Get("GPU · DLSS, AMD FSR, Intel XeSS, FG and NR", "02d33f65a810")){Name="NvidiaEffects",Enabled=wand.Enabled};
        var status=current.RtxSupport;
        bool probeMfg=(status?.Device??current.PlaybackDevice) is { Nvidia:true, RtxSeries:40 } && VideoRtx.StreamlineInstalled;
        var probe=new ToolStripMenuItem(rtxProbe!=null?I18n.Get("Test running …", "cc5636227b04"):probeMfg?I18n.Get("Re-check · MFG with two test images", "6b6409526f94"):status==null?I18n.Get("Checking availability", "5229b3214040"):I18n.Get("Check again", "7da626487f35"))
            {Enabled=rtxProbe==null};
        probe.Click+=(_,_)=>CheckRtx();
        group.DropDownItems.Add(probe);
        var automatic=new ToolStripMenuItem(I18n.Get("Automatic · Live TV and Film", "d1fac5e8065a")){
            Name="WandAutoProfile",Checked=DesktopAppearance.Current.RtxProfile==0 && !manualEffect,
            Enabled=LocalSessionGuard.SettingsAvailable};
        automatic.Click+=(_,_)=>{
            if(current!=player || AiPreferences.Load().LocalDisabled)return;
            try{
                if(DesktopAppearance.Current.RtxProfile!=0)
                    DesktopAppearance.Save(DesktopAppearance.Current with{RtxProfile=0});
                ResetProfile(current);
                Change(p=>p with{VideoLight=false,EnhanceVideo=true});
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                message(I18n.Get("The automatic profile could not be saved.", "8a20d94736fc"));
            }
        };
        group.DropDownItems.Add(automatic);
        foreach(var sr in new[]{VideoEffect.Dlss,VideoEffect.XeSS,VideoEffect.Fsr4,VideoEffect.Fsr}){
            var film=WandProfiles.Stack(sr,status);
            var item=new ToolStripMenuItem($"Film · {TheaterPlayer.EffectName(film)}"){
                Enabled=current.SupportsEffect(film),
                ToolTipText=I18n.Get("For this reproduction with neural detail filter, debanding and power display", "14360bd3f3c9")};
            item.Click+=(_,_)=>Cinema(sr);
            group.DropDownItems.Add(item);
        }
        group.DropDownItems.Add(new ToolStripMenuItem(status?.Detail??current.PlaybackDevice?.Name??I18n.Get("GPU not yet tested", "0bf9365b81a6")){Enabled=false});
        if(status!=null && !status.Fsr4)
            group.DropDownItems.Add(new ToolStripMenuItem(status.Package4?I18n.Get("FSR 4 installed · GPU failed check", "292757b88cfc"):I18n.Get("FSR 4 · Component missing", "0834655f7bfb")){Enabled=false});
        foreach(var mode in new[]{VideoEffect.DlssNr,VideoEffect.Dlss,VideoEffect.Fsr4,VideoEffect.Fsr,VideoEffect.XeSS,VideoEffect.DlssFg,VideoEffect.Mfg3,VideoEffect.Mfg4,VideoEffect.FsrFg,VideoEffect.XeFg})
        {
            if(mode==VideoEffect.DlssFg){
                group.DropDownItems.Add(new ToolStripSeparator());
                group.DropDownItems.Add(new ToolStripMenuItem(I18n.Get("Intermediate images · Select a method", "6e83c0ffc9ab")){Enabled=false});
            }
            var item=new ToolStripMenuItem(TheaterPlayer.EffectName(mode)){
                Checked=active && current.RtxBound && current.Effect.HasFlag(mode),Enabled=current.SupportsEffect(mode)};
            if((mode&TheaterPlayer.Generators)!=0){
                var capable=mode switch{
                    VideoEffect.FsrFg=>status?.AmdFg, VideoEffect.XeFg=>status?.IntelFg,
                    VideoEffect.Mfg3=>status?.Mfg3, VideoEffect.Mfg4=>status?.Mfg4, _=>status?.Fg};
                item.ToolTipText=capable==null?I18n.Get("First check the GPU", "d6896f0374cc"):
                    !capable.Value?I18n.Get("This GPU and the installed runtime did not provide suitable intermediate images.", "384804832434"):
                    !item.Enabled?I18n.Get("Image format or screen frequency does not match the selected frame rate.", "2057df540769"):
                    I18n.Get("Replaces the previous intermediate image method. Scaling and image filters are retained.", "2327ab186e44");
            }
            item.Click+=(_,_)=>ToggleRtx(mode);
            group.DropDownItems.Add(item);
        }
        group.DropDownItems.Add(new ToolStripSeparator());
        foreach(var sr in new[]{VideoEffect.Dlss,VideoEffect.Fsr4,VideoEffect.Fsr,VideoEffect.XeSS}){
            var stack=VideoEffect.DlssNr|sr|VideoEffect.DlssFg;
            var all=new ToolStripMenuItem(TheaterPlayer.EffectName(stack)){
                Enabled=current.SupportsEffect(stack),Checked=active && current.RtxBound && current.Effect==stack};
            all.Click+=(_,_)=>SelectEffect(stack);
            group.DropDownItems.Add(all);
        }
        var tuning=new ToolStripMenuItem(I18n.Get("Profiles, frame rate and quality …", "0cccaaec5283")){Name="RtxTuning"};
        tuning.Click+=(_,_)=>TuneRtx(current);
        group.DropDownItems.Add(tuning);
        group.DropDownItems.Add(new ToolStripMenuItem(I18n.Get("Multiple selection · SDR · from 10 fps · to 1080p", "67370fcec2d1")){Enabled=false});
        var setup=new ToolStripMenuItem(I18n.Get("Setting up GPU components …", "98c08cd92989")){Enabled=rtxProbe==null && LocalSessionGuard.SettingsAvailable};
        setup.Click+=(_,_)=>OpenSetup(current);
        group.DropDownItems.Add(setup);
        menu.Items.Add(group);
    }
    private bool pendingFilter, reduced;
    private string? gpuWaitMessage;
    private AiPreferences? pendingPrefs;
    internal void Bind(TheaterPlayer? value)
    {
        rtxProbe?.Cancel();rtxProbe=null;
        if(player!=value && player is {Enhanced:false})player.ReleaseEnhancement();
        pendingPrefs=null;gpuWaitMessage=null;
        player=value;
        SetupLayer();
        attempted=WandPreset.None;manualEffect=false;
        UpdateState(false,false);
        pendingFilter=value!=null;reduced=false;privacyPoll=0;
    }
    internal void RefreshFrame()
    {
        if(player==null)return;
        if(Environment.TickCount64<privacyPoll)return;
        privacyPoll=Environment.TickCount64+900;
        var prefs=AiPreferences.Load();
        if(player.TakeGpuNotice(out var releaseNotice))message(releaseNotice!);
        if(player.GpuError is string gpuError)
        {
            pendingFilter=false;pendingPrefs=null;
            if(player.Enhanced)Apply(false,prefs);
            else player.ReleaseEnhancement();
            UpdateState(canShow,false);
            message(gpuError);
            return;
        }
        if(prefs.LocalDisabled || LocalUsers.Locked || player.Stopped)
        {
            if(player.Enhanced)Apply(false,prefs);
            else player.ReleaseEnhancement();
            pendingFilter=false;pendingPrefs=null;
            UpdateState(canShow,false);
            return;
        }
        var (width,height)=player.Resolution;
        bool available=player.Ready && width>0 && height>0;
        if(available && pendingFilter)
        {
            var requested=pendingPrefs??prefs;
            if(!requested.EnhanceVideo)player.ReleaseEnhancement();
            if(PlaybackPriority.Draining)
            {
                privacyPoll=Environment.TickCount64+100;
                return;
            }
            pendingFilter=false;
            if(requested.EnhanceVideo)Apply(true,requested);
        }
        if(available && player.Enhanced)
        {
            try{
                if(player.CheckEffects(prefs) is string notice)message(notice);
                if(player.Enhanced)AutoProfile(player,prefs);
            }
            catch(IOException){Apply(false,prefs);}
        }
        if(player.Enhanced && player.NeedsLighterFilter())
        {
            if(!reduced && !prefs.VideoLight)
            {
                if(!Apply(true,prefs with{VideoLight=true}))Apply(false,prefs);
                reduced=true;
            }
            else Apply(false,prefs);
            message(I18n.Get("Image filter for this playback reduced so that the sound remains synchronous.", "dccab8d0fd8c"));
        }
        if(available!=canShow || active!=(available && player.Enhanced) || wand.Enabled!=(available && !prefs.LocalDisabled))
            UpdateState(available,player.Enhanced,pendingFilter);
    }
    private bool Apply(bool enable,AiPreferences prefs,bool? compare=null)
    {
        if(player==null)return false;
        if(enable && !player.ReserveEnhancement()){
            pendingFilter=true;pendingPrefs=prefs;
            privacyPoll=Environment.TickCount64+250;
            var info=player.GpuWait??I18n.Get("Local AI is released.", "1d15f2c823ea");
            if(info!=gpuWaitMessage)
            {
                gpuWaitMessage=info;
                UpdateState(player.HasVideo,false,true);
                message(info+(" " + I18n.Get("· Original image continues. F8 cancels the request.", "cce33db879e5")));
            }
            return true;
        }
        pendingFilter=false;pendingPrefs=null;gpuWaitMessage=null;
        if(!enable && !player.Enhanced)
        {
            player.ReleaseEnhancement();
            UpdateState(canShow,false);
            message(I18n.Get("Original picture", "bd1310c273ba"));
            return true;
        }
        try
        {
            player.Enhance(enable,prefs,compare??player.Comparing);
            UpdateState(player.HasVideo,player.Enhanced);
            var size=player.Resolution;
            message(player.RtxBound?player.EffectInfo():player.Comparing?I18n.Get("Comparison · left without detail filter, right with filter · Switchover+F8 ends the comparison", "e7071721d138"):
                enable?prefs.VideoLight?I18n.Get("Savings Mode · Easy Scaling", "4568ca0c3390"):
                (player.Effect!=VideoEffect.Adaptive?TheaterPlayer.EffectName(player.Effect):
                size.Width>1920 || size.Height>1080?I18n.Get("Detailed filter in display resolution", "7bd5fb98bacd"):
                prefs.VideoSupersample?"Supersampling 2×":I18n.Get("Automatic · Details or 2x", "f25645bbc742"))+(" " + I18n.Get("· Strength", "3ef43884905b") + " ")+Math.Clamp(prefs.VideoStrength,25,100)+" %"+
                (player.Look==PictureLook.Neutral?"":" · "+TheaterPlayer.LookName(player.Look))+
                (prefs.VideoDenoise?(" " + I18n.Get("· Noise reduction", "615a1a47e50d")):"")+(prefs.VideoSmooth && player.Effect is not (VideoEffect.AmdFrc or VideoEffect.Motion)?(" " + I18n.Get("· Smoothing of movements", "aec358e50c95")):""):I18n.Get("Original picture", "bd1310c273ba"));
            return true;
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            if(!player.Enhanced)player.ReleaseEnhancement();
            UpdateState(canShow,player.Enhanced);
            message(I18n.Get("Local improvement is not available here.", "3797b2e6c421"));
            return false;
        }
    }
    private static bool offeredSetup;
    private void OpenSetup(TheaterPlayer current)
    {
        if(!LocalSessionGuard.SettingsAvailable || AiPreferences.Load().LocalDisabled || player!=current)return;
        offeredSetup=true;
        rtxProbe?.Cancel();
        if(MainWindow.OpenSection(viewport,I18n.Get("GPU and effects", "9f7c504d5c4a")))return;
        using var setup=new PlayerGpuSetup(current.PlaybackDevice);
        setup.ShowDialog(viewport.FindForm());
        if(IsDisposed || player!=current || LocalSessionGuard.Covered)return;
        if(setup.Verified!=null || setup.Changed){
            current.RtxSupport=setup.Verified;
            attempted=WandPreset.None;
            privacyPoll=0;
        }
    }
    internal void Toggle()
    {
        if(!wand.Enabled)return;
        if(imageToggle!=null){imageToggle(!active && !busy);return;}
        bool enable=!active && !busy;
        if(enable && !offeredSetup && !DesktopAppearance.Current.SkipGpuSetup &&
            player is {} current && PlayerGpuSetup.Missing(current.PlaybackDevice)){
            OpenSetup(current);
            if(IsDisposed || current!=player || LocalSessionGuard.Covered)return;
        }
        Change(p=>p with{EnhanceVideo=enable});
    }
    internal void Compare()
    {
        if(!ComparisonAvailable || !wand.Enabled || AiPreferences.Load().LocalDisabled)
        {
            message(I18n.Get("First turn on image improvement with F8. The comparison is switched off in the savings mode.", "71c9d285ff77"));
            return;
        }
        if(imageCompare!=null)
        {
            imageSplit=!imageSplit;
            imageCompare(imageSplit);
            UpdateState(true,true);
        }
        else if(player!=null)Apply(true,AiPreferences.Load(),!player.Comparing);
    }
    internal bool HandleKey(KeyEventArgs e)
    {
        if(e.KeyData==Keys.F8)Toggle();
        else if(e.KeyData==(Keys.Shift|Keys.F8))Compare();
        else if(e.KeyData==(Keys.Control|Keys.F8) && imageToggle==null)ToggleMotion();
        else if(e.KeyData==(Keys.Control|Keys.Shift|Keys.F8))MenuOptions();
        else return false;
        e.SuppressKeyPress=true;
        return true;
    }
    private void Change(Func<AiPreferences,AiPreferences> modify)
    {
        try
        {
            var prior=AiPreferences.Load();
            var next=modify(prior);
            if(prior.ParallelVideoAndText==next.ParallelVideoAndText && prior.WandOverlay==next.WandOverlay && player!=null && !next.LocalDisabled)
            {
                if(!Apply(next.EnhanceVideo,next))return;
                reduced=false;
            }
            next.Save();
            if(prior.WandOverlay!=next.WandOverlay)Place();
        }
        catch(Exception e) when(e is not OutOfMemoryException){message(I18n.Get("The display option could not be saved.", "4a8a2bb97d38"));}
    }
    private void SelectEffect(VideoEffect effect,bool super=false)
    {
        var current=player;
        if(current==null || !wand.Enabled)return;
        if(!current.SupportsEffect(effect)){message(I18n.Get("This format or current GPU does not support the selection.", "6dc337c2ac63"));return;}
        if(AiPreferences.Load().LocalDisabled)return;
        manualEffect=true;
        current.SetPreset(WandPreset.None);
        current.ChooseEffect(effect);
        Change(p=>p with{VideoLight=false,EnhanceVideo=true,
            VideoSupersample=effect==VideoEffect.Adaptive?super:p.VideoSupersample});
        if(!pendingFilter && !current.Enhanced && effect!=VideoEffect.Adaptive && current.HasVideo)
        {
            current.ChooseEffect(VideoEffect.Adaptive);
            if(Apply(true,AiPreferences.Load() with{VideoLight=false}))
                message(I18n.Get("GPU option not available. Automatic image enhancement selected.", "09574bc6ec53"));
        }
    }
    private void Cinema(VideoEffect scaler)
    {
        var prefs=AiPreferences.Load();
        if(player is not {} current || !wand.Enabled || prefs.LocalDisabled || LocalSessionGuard.Covered)return;
        var stack=WandProfiles.Stack(scaler,current.RtxSupport);
        if(!current.SupportsEffect(stack))return;
        manualEffect=true;
        reduced=false;
        current.Neural=true;
        current.Look=PictureLook.Neutral;
        current.CinemaDeband=true;
        current.ChooseEffect(stack);
        current.SetPreset(current.SourcePreset);
        if(Apply(true,prefs with{EnhanceVideo=true,VideoLight=false}))ShowMetrics(true);
    }
    private void ToggleRtx(VideoEffect mode)
    {
        if(player==null)return;
        var next=active && player.RtxBound && TheaterPlayer.GpuEffect(player.Effect)?player.Effect^mode:mode;
        if((mode&TheaterPlayer.Generators)!=0 && next.HasFlag(mode))
            next=(next&~TheaterPlayer.Generators)|mode;
        if((mode&TheaterPlayer.Scalers)!=0 && next.HasFlag(mode))
            next=(next&~TheaterPlayer.Scalers)|mode;
        SelectEffect(next==0?VideoEffect.Native:next);
    }
    private bool MotionOn=>active && (player?.MotionBound==true || player?.LocalMotion==true || (player is {RtxBound:true} && (player.Effect==VideoEffect.LocalFrames || (player.Effect&TheaterPlayer.Generators)!=0)));
    private void ToggleMotion()
    {
        if(player==null || !wand.Enabled)return;
        if(player.RtxBound && (player.Effect&TheaterPlayer.Generators)!=0)ToggleRtx(player.Effect&TheaterPlayer.Generators);
        else if(player.RtxBound && TheaterPlayer.GpuEffect(player.Effect) && player.SupportsEffect(VideoEffect.DlssFg))ToggleRtx(VideoEffect.DlssFg);
        else if(player.ToggleLocalMotion()){
            message(player.LocalMotion?I18n.Get("Local intermediate images switched on · frame rate according to profile", "d9bd2b1633d3"):I18n.Get("Local intermediate images turned off · Scaling remains active", "cdfa8d9a9497"));
        }
        else if(MotionOn)SelectEffect(VideoEffect.Native);
        else if(player.SupportsEffect(VideoEffect.DlssFg))SelectEffect(VideoEffect.DlssFg);
        else if(player.SupportsEffect(VideoEffect.Motion))SelectEffect(VideoEffect.Motion);
        else message(I18n.Get("GPU intermediate images require an SDR video with square pixels, starting at 10 fps and up to 1080p.", "ce5490856148"));
    }
    private void AdapterMenu()
    {
        var devices=new ToolStripMenuItem(I18n.Get("Graphics card · from next playback", "417672eb0e46")){Enabled=LocalSessionGuard.SettingsAvailable};
        var available=PlaybackAdapters.Names();
        var current=DesktopAppearance.Current.PlaybackAdapter;
        foreach(var name in available.Prepend(""))
        {
            var item=new ToolStripMenuItem(name==""?I18n.Get("Automatic", "4c2a3993c15d"):name.Replace("&","&&")){
                Checked=name==current || name=="" && !available.Contains(current)
            };
            item.Click+=(_,_)=>{
                if(!LocalSessionGuard.SettingsAvailable)return;
                try
                {
                    DesktopAppearance.Save(DesktopAppearance.Current with{PlaybackAdapter=name});
                    message((I18n.Get("Graphics card from next playback ·", "d3de2600575a") + " ")+(name==""?I18n.Get("Automatic", "4c2a3993c15d"):name));
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                {message(I18n.Get("Graphics card could not be saved.", "03cc48e21034"));}
            };
            devices.DropDownItems.Add(item);
        }
        menu.Items.Add(devices);
    }
    internal void MenuOptions()
    {
        if(menu.Visible)return;
        while(menu.Items.Count>0)menu.Items[0].Dispose();
        var prefs=AiPreferences.Load();
        void Add(string label,bool marked,Action run,bool enabled=true)
        {
            var item=new ToolStripMenuItem(label){Checked=marked,Enabled=enabled};
            item.Click+=(_,_)=>run();menu.Items.Add(item);
        }
        Add(I18n.Get("Improve image F8", "f8d988c6accb"),active,Toggle,wand.Enabled);
        Add(I18n.Get("Before and after Shift+F8", "e5e796bcbe65"),Comparing,Compare,ComparisonAvailable && wand.Enabled);
        if(imageToggle==null)
        {
            var (width,height)=player?.Resolution??default;
            string info=width==0?I18n.Get("Starting playback", "24dcb52b9f13"):$"{width} × {height} · "+(canShow?"Direct3D 11":I18n.Get("Original resolution", "f59c148e8b0e"));
            menu.Items.Add(new ToolStripMenuItem(info){Enabled=false});
            menu.Items.Add(new ToolStripSeparator());
            AdapterMenu();
            if(player!=null)
            {
                menu.Items.Add(new ToolStripMenuItem(player.DisplayInfo){Enabled=false});
                menu.Items.Add(new ToolStripMenuItem(player.FilterInfo()){Enabled=false});
                menu.Items.Add(new ToolStripMenuItem(player.EffectInfo()){Enabled=false});
                if(player.MotionInfo() is {Length:>0} rates)menu.Items.Add(new ToolStripMenuItem(rates){Enabled=false});
                var owner=player;
                Add((I18n.Get("Profile ·", "b67ba58db48e") + " ")+WandProfiles.Names[WandProfiles.Profile(DesktopAppearance.Current)]+" …",false,
                    ()=>TuneRtx(owner),LocalSessionGuard.SettingsAvailable);
                Add(I18n.Get("FPS, Frame Generation and Milliseconds", "75c0e4c399ee"),metricsEnabled,()=>ShowMetrics(!metricsEnabled));
                NvidiaMenu(player);
                var effects=new ToolStripMenuItem(I18n.Get("Video effects · this playback", "66abad51c160")){Enabled=wand.Enabled};
                foreach(var effect in Enum.GetValues<VideoEffect>())
                {
                    if(TheaterPlayer.GpuEffect(effect))continue;
                    var item=new ToolStripMenuItem(TheaterPlayer.EffectName(effect)){
                        Checked=active && !reduced && !prefs.VideoLight && player.Effect==effect,
                        Enabled=player.SupportsEffect(effect)
                    };
                    item.Click+=(_,_)=>SelectEffect(effect);
                    effects.DropDownItems.Add(item);
                }
                menu.Items.Add(effects);
                Add((player.Effect&TheaterPlayer.Generators)!=0?TheaterPlayer.EffectName(player.Effect&TheaterPlayer.Generators)+("\t" + I18n.Get("Ctrl+F8", "79f2cceee572")):player.SupportsEffect(VideoEffect.DlssFg)?I18n.Get("Intermediate images · NVIDIA and variable Ctrl+F8", "048aa3d18a60"):player.RtxBound && TheaterPlayer.GpuEffect(player.Effect)?I18n.Get("Intermediate images · local and variable Ctrl+F8", "613574b9b349"):I18n.Get("Intermediate 2x · GPU Ctrl+F8", "8171bd3c0dba"),MotionOn,ToggleMotion,wand.Enabled && (MotionOn || (player.RtxBound && TheaterPlayer.GpuEffect(player.Effect)) || player.SupportsEffect(VideoEffect.DlssFg) || player.SupportsEffect(VideoEffect.Motion)));
                Add(I18n.Get("Neural detail filter · local", "6bab21517f94"),active && !prefs.VideoLight && !reduced && player.Neural,()=>{
                    if(player==null || !wand.Enabled)return;
                    player.Neural=!active || prefs.VideoLight || reduced || !player.Neural;
                    Change(p=>p with{EnhanceVideo=true,VideoLight=false});
                },wand.Enabled);
                Add(I18n.Get("Colours and sharpness …", "556b60d6e1dc"),false,()=>ColorDialog(owner),wand.Enabled && owner.Effect!=VideoEffect.LocalFrames);
                var colors=new ToolStripMenuItem("Bildfilter · "+TheaterPlayer.LookName(player.Look)){Enabled=wand.Enabled};
                foreach(var look in Enum.GetValues<PictureLook>())
                {
                    var item=new ToolStripMenuItem(TheaterPlayer.LookName(look)){Checked=player.Look==look};
                    item.Click+=(_,_)=>{
                        if(player==null || !wand.Enabled)return;
                        player.Look=look;
                        Change(p=>p with{VideoLight=false,EnhanceVideo=true});
                    };
                    colors.DropDownItems.Add(item);
                }
                menu.Items.Add(colors);
            }
            Add(I18n.Get("Savings Mode · Easy Scaling", "4568ca0c3390"),prefs.VideoLight || reduced,
                ()=>Change(p=>p with{VideoLight=true,EnhanceVideo=true}),wand.Enabled);
            bool adaptive=player?.Effect==VideoEffect.Adaptive && !prefs.VideoLight && !reduced;
            Add(I18n.Get("Adaptive · Enlarge when needed", "2d4adcee2b8b"),adaptive && !prefs.VideoSupersample,
                ()=>SelectEffect(VideoEffect.Adaptive),wand.Enabled);
            Add(I18n.Get("Supersampling · 2x and shrink", "26c5b1e5b328"),adaptive && prefs.VideoSupersample && width<=1920 && height<=1080,
                ()=>SelectEffect(VideoEffect.Adaptive,true),wand.Enabled && width<=1920 && height<=1080);
            var strength=new ToolStripMenuItem($"{I18n.Get("Detailedness ·", "aca7afa4c971")} {prefs.VideoStrength} %"){Enabled=wand.Enabled};
            foreach(int level in new[]{25,50,75,100})
            {
                var item=new ToolStripMenuItem($"{level} %"){Checked=prefs.VideoStrength==level};
                item.Click+=(_,_)=>Change(p=>p with{VideoStrength=level,VideoLight=false,EnhanceVideo=true});
                strength.DropDownItems.Add(item);
            }
            menu.Items.Add(strength);
            Add(I18n.Get("Reduce noise", "64b997515746"),prefs.VideoDenoise,()=>Change(p=>p with{VideoDenoise=!p.VideoDenoise,VideoLight=false,EnhanceVideo=true}),wand.Enabled);
            Add(I18n.Get("Allow text AI for video without image enhancement", "87b0e04f0e9c"),prefs.ParallelVideoAndText,
                ()=>Change(p=>p with{ParallelVideoAndText=!p.ParallelVideoAndText}),LocalSessionGuard.SettingsAvailable);
            Add(I18n.Get("Smoothing movement · Display sync", "f7a858dc7678"),prefs.VideoSmooth && player?.RtxBound!=true && player?.Effect is not (VideoEffect.AmdFrc or VideoEffect.Motion),
                ()=>Change(p=>p with{VideoSmooth=!p.VideoSmooth,VideoLight=false,EnhanceVideo=true}),wand.Enabled && player?.RtxBound!=true && player?.Effect is not (VideoEffect.AmdFrc or VideoEffect.Motion));
        }
        menu.Items.Add(new ToolStripSeparator());
        Add(I18n.Get("Showing the Magic Wand in the picture", "435a90e301a7"),prefs.WandOverlay,()=>Change(p=>p with{WandOverlay=!p.WandOverlay}));
        if(useLayer && layer is {Visible:true})menu.Show(new Point(layer.Right+4,layer.Top));
        else menu.Show(options,new Point(0,options.Height));
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && player is {Enhanced:false})player.ReleaseEnhancement();
        if(disposing){rtxProbe?.Cancel();overlayClock.Dispose();meter?.Dispose();layer?.Dispose();viewport.SizeChanged-=Align;menu.Dispose();tips.Dispose();}
        base.Dispose(disposing);
    }
}