using MultiTunnelDL.Core;

internal sealed class PlayerGpuSetup : Form
{
    private readonly PlaybackAdapters.Device? device;
    private readonly CheckBox dlss=new(){Name="InstallDLSS",AutoSize=true,Text="NVIDIA DLSS"};
    private readonly CheckBox mfg=new(){Name="InstallStreamline",AutoSize=true,Text=I18n.Get("Streamline and MFG Unlocker 1.7.2", "00fd8c72c62f")};
    private readonly CheckBox nr=new(){Name="InstallNeural",AutoSize=true,Text="Neural Rendering 310.9.16"};
    private readonly CheckBox skip=new(){AutoSize=true,Text=I18n.Get("Do not ask again when I open the effects menu", "97d8032fe25a")};
    private readonly Label core=MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private readonly Label result=MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private readonly Button install=MainWindow.Button(I18n.Get("Download selected components", "9f39366f0b25"),true);
    private readonly Button check=MainWindow.Button(I18n.Get("Check GPU", "17e57ac6a558"));
    private readonly Button close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
    private readonly ProgressBar progress=new(){Style=ProgressBarStyle.Marquee,Height=5,Dock=DockStyle.Top};
    private bool busy,canDlss,canMfg,canNr;
    internal VideoRtx.Capabilities? Verified {get;private set;}
    internal bool Changed {get;private set;}
    internal static bool Missing(PlaybackAdapters.Device? gpu)=>gpu is {Nvidia:true,RtxSeries:>=20} &&
        (!VideoRtx.NeuralInstalled || gpu.RtxSeries==40 && (!VideoRtx.StreamlineInstalled || !VideoRtx.HasMfgMeasurement(gpu)));

    internal static Button Entry(){
        var button=MainWindow.Button(I18n.Get("GPU and effects …", "33d0435fff0a"));
        button.Name="PlayerGpuSetup";
        button.AccessibleDescription=I18n.Get("Set up or review DLSS, Streamline, Multi Frame Generation and Neural Rendering", "ba49f8f737d6");
        button.Click+=(_,_)=>{
            if(MainWindow.OpenSection(button,I18n.Get("GPU and effects", "9f7c504d5c4a")))return;
            if(!LocalSessionGuard.SettingsAvailable)return;
            using var dialog=new PlayerGpuSetup(PlaybackAdapters.Select(DesktopAppearance.Current.PlaybackAdapter));
            dialog.ShowDialog(button.FindForm());
        };
        return button;
    }
    internal PlayerGpuSetup(PlaybackAdapters.Device? gpu)
    {
        device=gpu;
        ServicesWindow.Style(this,I18n.Get("Magic Wand · GPU components", "71bf2d180a2c"),new Size(680,523));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(480,400);
        var layout=new TableLayoutPanel{ColumnCount=1,Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(18)};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        void Add(Control control,int margin=6){
            control.Margin=new Padding(0,margin,0,4);
            layout.RowStyles.Add(new(SizeType.AutoSize));
            layout.Controls.Add(control,0,layout.RowCount++);
        }
        var theme=DesktopAppearance.Current;
        var heading=MainWindow.MakeLabel(gpu?.Name??I18n.Get("No hardware GPU detected", "ddc617e50208"),theme.Text);
        heading.Font=new Font(Font,FontStyle.Bold);
        Add(heading);Add(core);Add(dlss,12);
        Add(mfg,14);
        Add(MainWindow.MakeLabel(I18n.Get("RTX 40 only. Includes Streamline 2.14.16 and a community add-on for 3× and 4× frame generation.", "0fdc7b79cdb2"),theme.Muted),0);
        Add(nr,12);
        Add(MainWindow.MakeLabel(I18n.Get("Optional modified, unsigned DLL from RankFTW. No license was included. Select only if you have permission to use it.", "95689d31c1e0"),theme.Muted),0);
        Add(MainWindow.MakeLabel(I18n.Get("Selected packages download directly from GitHub. SHA-256 checks verify their contents. The GPU test may show two images.", "7cfb31678aac"),theme.Text),12);
        skip.Checked=theme.SkipGpuSetup;
        skip.CheckedChanged+=(_,_)=>{
            if(!TopLevel && LocalSessionGuard.SettingsAvailable && skip.Checked!=DesktopAppearance.Current.SkipGpuSetup)
                try{DesktopAppearance.Save(DesktopAppearance.Current with{SkipGpuSetup=skip.Checked});}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){result.Text=I18n.Display(e.Message);}
        };
        Add(skip,10);Add(progress);Add(result);
        result.AccessibleRole=AccessibleRole.StatusBar;
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top,WrapContents=true};
        buttons.Controls.AddRange([install,check,close]);
        Add(buttons,10);
        layout.SizeChanged+=(_,_)=>{
            foreach(Control c in layout.Controls)
                if(c is Label or CheckBox)c.MaximumSize=new Size(Math.Max(300,layout.ClientSize.Width-58),0);
        };
        Controls.Add(layout);
        CancelButton=close;
        close.Click+=(_,_)=>Close();
        FormClosing+=(_,e)=>{
            if(busy && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;return;}
            if(skip.Checked!=DesktopAppearance.Current.SkipGpuSetup && LocalSessionGuard.SettingsAvailable){
                try{DesktopAppearance.Save(DesktopAppearance.Current with{SkipGpuSetup=skip.Checked});}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){result.Text=I18n.Get("The selection could not be saved.", "1b8e571350d3");}
            }
        };
        dlss.CheckedChanged+=(_,_)=>Buttons();
        mfg.CheckedChanged+=(_,_)=>Buttons();
        nr.CheckedChanged+=(_,_)=>Buttons();
        install.Click+=async (_,_)=>await Run(true,true);
        check.Click+=async (_,_)=>await Run(false,true);
        Buttons();
        Shown+=async (_,_)=>await Run(false,false);
    }
    private void Buttons(){
        progress.Visible=busy;
        close.Enabled=!busy;
        skip.Enabled=!busy;
        check.Enabled=!busy && device!=null && LocalSessionGuard.SettingsAvailable && !AiPreferences.Load().LocalDisabled;
        install.Enabled=check.Enabled && (dlss.Checked || mfg.Checked || nr.Checked);
    }
    private async Task Inspect(){
        var state=await Task.Run(VideoRtx.InspectPackages);
        if(IsDisposed)return;
        bool allowed=LocalSessionGuard.SettingsAvailable && !AiPreferences.Load().LocalDisabled;
        bool rtx=device is {Nvidia:true,RtxSeries:>=20};
        string Label(VideoRtx.ComponentState state) => state switch
        {
            VideoRtx.ComponentState.Verified => I18n.Get("Verified", "db2c6cfa22de"),
            VideoRtx.ComponentState.Mismatch => I18n.Get("Checksum mismatch", "4670ff3f22ae"),
            _ => I18n.Get("Not installed", "63aef12149fa")
        };
        core.Text = "VideoRTX · " + Label(state.Player) + "    GITC · " + Label(state.Helper);
        void Status(CheckBox box,string title,bool applies,VideoRtx.ComponentState info)
        {
            box.Text = title + " · " + (applies ? Label(info) : I18n.Get("Not required", "5a8db9da6166"));
            box.Enabled = applies && allowed && info == VideoRtx.ComponentState.Missing;
            box.Checked = box == dlss && box.Enabled;
        }
        Status(dlss,"NVIDIA DLSS",rtx,state.Dlss);
        Status(mfg,I18n.Get("Streamline and MFG Unlocker", "775235f1c90b"),
            rtx && device!.RtxSeries == 40 && state.Dlss != VideoRtx.ComponentState.Mismatch,state.Streamline);
        Status(nr,"Neural Rendering · RankFTW",rtx && state.Helper != VideoRtx.ComponentState.Mismatch,state.Neural);
        canDlss=dlss.Enabled;canMfg=mfg.Enabled;canNr=nr.Enabled;
        result.Text = !allowed ? I18n.Get("Local AI or settings are blocked.", "1fc87636a3bc") :
            !rtx ? I18n.Get("No NVIDIA additions are provided for this GPU.", "6ef62e4d68e4") :
            state.Player != VideoRtx.ComponentState.Verified || state.Helper != VideoRtx.ComponentState.Verified ?
            I18n.Get("You can download the files now. Playback requires a verified VideoRTX worker. Neural rendering also requires GITC.", "529d9f8b460d") :
            I18n.Get("Select Check GPU to see which effects are available.", "f32c7b84514b");
    }
    private async Task Run(bool setup,bool probe){
        if(busy)return;
        bool wantDlss=dlss.Enabled && dlss.Checked, wantMfg=mfg.Enabled && mfg.Checked, wantNr=nr.Enabled && nr.Checked;
        busy=true;
        dlss.Enabled=mfg.Enabled=nr.Enabled=false;
        Buttons();
        try{
            if(setup){
                Verified=null;
                foreach(bool stream in new[]{true,false}){
                    if(!(stream ? wantMfg || wantDlss : wantNr))continue;
                    result.Text=stream?I18n.Get("Downloading NVIDIA components …", "9613878bcf9b"):I18n.Get("Downloading Neural Rendering …", "b6d92eadcc39");
                    await VideoRtx.InstallPackage(stream,stream && !wantMfg);
                    Changed=true;
                }
            }
            result.Text=I18n.Get("Local files are checked …", "fd3edefebca8");
            await Inspect();
            if (setup && !File.Exists(Path.Combine(AppContext.BaseDirectory,"MultiTunnelDL.VideoRTX.exe"))) return;
            if(!probe || IsDisposed || !LocalSessionGuard.SettingsAvailable || AiPreferences.Load().LocalDisabled)return;
            dlss.Enabled=mfg.Enabled=nr.Enabled=false;
            result.Text=I18n.Get("Testing the GPU. Keep this window in the foreground.", "65b05baed40f");
            Verified=await VideoRtx.ProbeDevice(CancellationToken.None,device);
            if(!IsDisposed)result.Text=Verified.Detail+(device?.RtxSeries==40 && VideoRtx.StreamlineInstalled && !Verified.Mfg3 && !Verified.Mfg4?
                (" " + I18n.Get("· MFG 3×/4× could not confirm an output.", "9182715be8c3")):"");
        }catch(Exception ex) when(ex is not OutOfMemoryException){
            if(IsDisposed)return;
            if(Changed)try{await Inspect();}catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
            result.Text=ex switch{
                InvalidDataException=>I18n.Get("The checksum is not correct. Please check the program package.", "3130b2ef686b"),
                UnauthorizedAccessException=>I18n.Get("Check local AI and write privileges.", "4b14428aa4ea"),
                FileNotFoundException=>I18n.Get("A setup file is missing in the program folder.", "2746c69ac993"),
                IOException {Message:"space"}=>I18n.Get("There is no free storage for installation.", "59905f3cd1dd"),
                _=>I18n.Get("Failed to set up or check. Check program folder, write privileges and GitHub connection.", "f0dcc862d233")};
        }finally{
            busy=false;
            if(!IsDisposed){
                dlss.Enabled=canDlss;mfg.Enabled=canMfg;nr.Enabled=canNr;
                Buttons();
            }
        }
    }
}
