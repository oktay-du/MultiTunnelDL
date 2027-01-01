using MultiTunnelDL.Core;

internal sealed partial class EnhancementWand
{
    private WandPreset attempted;
    private bool manualEffect;

    private void ResetProfile(TheaterPlayer current)
    {
        current.CinemaDeband=false;
        manualEffect=false;attempted=WandPreset.None;privacyPoll=0;
        current.SetPreset(WandPreset.None);
        if(current.HasVideo)current.ChooseEffect(VideoEffect.Adaptive);
    }

    private void AutoProfile(TheaterPlayer current,AiPreferences prefs)
    {
        var options=DesktopAppearance.Current;
        if(manualEffect || (WandProfiles.Profile(options)==1 && options.WandTarget==0) || reduced || prefs.LocalDisabled ||
           prefs.VideoLight || !prefs.EnhanceVideo || current.Comparing || LocalSessionGuard.Covered ||
           PlaybackPriority.Draining || !wand.Enabled)return;
        var preset=current.SourcePreset;
        if(preset==attempted)return;
        if(preset==WandPreset.None){
            attempted=preset;
            if(current.Preset!=WandPreset.None){
                ResetProfile(current);
                Apply(true,prefs);
            }
            return;
        }
        if(current.RtxSupport is not {} caps){
            if(rtxProbe==null)ProbeRtx(true);
            return;
        }
        // A failed worker must not start again every polling interval.
        attempted=preset;
        var stack=WandProfiles.Select(preset,caps);
        double rate=WandProfiles.Rate(options,current.SourceRate,current.DisplayRate);
        stack=WandProfiles.NativeRate(stack,caps,current.SourceRate,rate);
        if(stack==VideoEffect.Adaptive && rate>current.SourceRate+.001)
            stack=VideoEffect.LocalFrames;
        if(options.RtxProfile==8)stack&=TheaterPlayer.Scalers;
        else if(rate<=current.SourceRate+.001)
            stack&=~TheaterPlayer.Generators;
        if(stack==VideoEffect.Adaptive || !current.SupportsEffect(stack)){
            message(I18n.Get("GPU scaling not available · previous image filter remains active.", "6eff6ce61686"));
            return;
        }
        current.ChooseEffect(stack);
        current.SetPreset(preset);
        if(!Apply(true,prefs)){
            current.SetPreset(WandPreset.None);
            current.ChooseEffect(VideoEffect.Adaptive);
            if(Apply(true,prefs))message(I18n.Get("GPU profile not available · automatic image enhancement active.", "6bf52dbcf6d1"));
        }
    }

    private async void TuneRtx(TheaterPlayer current)
    {
        var theme=DesktopAppearance.Current;
        using var dialog=new Form{
            Text=I18n.Get("GPU · Quality and latency", "b0d7c5140f78"),StartPosition=FormStartPosition.CenterParent,
            ShowInTaskbar=false,MinimizeBox=false,MaximizeBox=false,AutoScaleMode=AutoScaleMode.Dpi,
            BackColor=theme.Canvas,ForeColor=theme.Text,ClientSize=new Size(650,Math.Min(760,Math.Max(440,Screen.FromControl(this).WorkingArea.Height-100))),
            MinimumSize=new Size(380,330),Font=Font
        };
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,ColumnCount=2,Padding=new Padding(14)};
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,40));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,60));
        dialog.Controls.Add(panel);
        int row=0;
        void Line(Control child,string? name=null)
        {
            child.Margin=new Padding(4,6,4,6);
            child.Dock=DockStyle.Fill;
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if(name!=null){
                panel.Controls.Add(new Label{Text=name,Dock=DockStyle.Fill,AutoSize=true,TextAlign=ContentAlignment.MiddleLeft},0,row);
                child.AccessibleName=name.Replace("&","");
                panel.Controls.Add(child,1,row++);
            }else{
                panel.Controls.Add(child,0,row++);
                panel.SetColumnSpan(child,2);
            }
        }
        ComboBox Choices(string name,int index,params string[] options){
            var input=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,BackColor=theme.Surface,ForeColor=theme.Text};
            input.Items.AddRange(options);
            input.SelectedIndex=Math.Clamp(index,0,options.Length-1);
            Line(input,name);
            return input;
        }
        var profile=Choices(I18n.Get("& Profile", "df72f99a99a2"),WandProfiles.Profile(theme),WandProfiles.Names);
        var hint=new Label{AutoSize=true,ForeColor=theme.Muted};
        Line(hint);
        CheckBox Flag(string text,bool flag){
            var item=new CheckBox{AutoSize=true,Checked=flag,Text=text};
            Line(item);
            return item;
        }
        NumericUpDown Frequency(string name,int selected,int min){
            var input=new NumericUpDown{Minimum=min,Maximum=500,Value=Math.Clamp(selected,min,500),
                BackColor=theme.Surface,ForeColor=theme.Text};
            Line(input,name);
            return input;
        }
        var detect=Flag(I18n.Get("Automatically detecting screen frequency", "fd2528d93ab7"),theme.WandDetectHz);
        var hz=Frequency(I18n.Get("Manual / Replacement in Hz", "1a11d2936144"),theme.WandMonitorHz,24);
        var match=Flag(I18n.Get("Adjust frame rate to the screen", "22430292fa09"),theme.WandMatchHz);
        var beyond=Flag(I18n.Get("Allow intermediate images over the screen frequency", "ed2afe69cd87"),theme.WandBeyondHz);
        var target=Frequency(I18n.Get("Target in fps · 0 for 2x", "74e587d0e3ae"),theme.WandTarget,0);
        var reserve=Flag(I18n.Get("Free GPU performance for higher image quality", "4a3a0005b43a"),theme.WandHeadroom);
        var reduce=Flag(I18n.Get("Reduce image quality during persistent overload", "59d7955f6303"),theme.WandReduce);
        var pace=Flag(I18n.Get("Prefer uniform image spacings", "744d0139aa3c"),theme.WandPacing);
        var sync=Flag(I18n.Get("Automatically synchronize sound and image", "12e647189adc"),theme.WandSync);
        var cuts=Flag(I18n.Get("Repress intermediate images at scene changes", "18f1daa4c99e"),theme.WandCutGuard);
        var output=Choices(I18n.Get("& expenditure", "d84a2e7be9d3"),theme.RtxOutput,I18n.Get("As source · to 1080p", "487625526ef7"),"720p","1080p");
        var stride=Choices(I18n.Get("Improving &Improving Images", "5e8d366f97b1"),theme.RtxStride,I18n.Get("Automatic · every third to every third", "06055cc5d318"),I18n.Get("Each image", "f9308bd7c1f1"),I18n.Get("Every second image", "50db09617d2b"),I18n.Get("Every third image", "fb6d3e443843"));
        var budget=new NumericUpDown{Minimum=20,Maximum=160,Increment=5,Value=Math.Clamp(theme.RtxBudget,20,160),
            BackColor=theme.Surface,ForeColor=theme.Text,Enabled=true};
        Line(budget,I18n.Get("Latency target in ms", "2d6bfa12bb78"));
        var nr=Choices("&Neural Rendering",theme.NrQuality,I18n.Get("Full resolution", "24423c7ec05a"),I18n.Get("Quality · 67 %", "1c02188aebf5"),I18n.Get("Balanced · 58 %", "48271760d327"),"Tempo · 50 %");
        var sr=Choices(I18n.Get("&Scaling", "f32fda0825f4"),theme.DlssQuality?1:0,I18n.Get("Power · 2x", "96b84780fdc9"),I18n.Get("Quality · 1.5x", "e9500db51648"));
        var srModel=Choices(I18n.Get("DLSS and model", "15f4d0fe17a7"),theme.RtxSrModel,I18n.Get("Automatic", "4c2a3993c15d"),"J","K","L","M");
        var nrModel=Choices(I18n.Get("NR-Net&z", "82c63d5ed790"),theme.RtxNrModel,I18n.Get("Automatic", "4c2a3993c15d"),"A · Legacy","B · Small FP8");
        var fgModel=Choices("&Frame Generation",theme.RtxFgLite?1:0,"Standard",I18n.Get("Lite · faster", "fa181878b57d"));
        void ProfileChanged(){
            bool custom=profile.SelectedIndex==1;
            target.Enabled=custom;
            reduce.Enabled=reserve.Enabled=!custom;
            match.Enabled=profile.SelectedIndex is 3 or 5;
            output.Enabled=stride.Enabled=nr.Enabled=sr.Enabled=nrModel.Enabled=fgModel.Enabled=custom;
            hint.Text=profile.SelectedIndex switch{
                1=>I18n.Get("Own target rate with activated frame generation. maximum of six output images per source image.", "7f62435c0f01"),
                2=>I18n.Get("Film character with double frame rate and high level of detail.", "97e73c6d2e09"),
                3=>I18n.Get("Liquid camera pans at about 60 to 75 fps.", "b27b1b1ea7d8"),
                4=>I18n.Get("Fast movement with up to three images per source image at 50 fps.", "0e1f865f7d92"),
                5=>I18n.Get("Short computing time for TV and broadcasts. 50 fps up to 100 fps.", "145beb14d73a"),
                6=>I18n.Get("Full detail level with original frame rate. GPU takes priority for image quality.", "11c026960c56"),
                7=>I18n.Get("The target is the screen frequency. Scaling starts at power.", "782654f2b3a4"),
                8=>I18n.Get("Scaling without neural rendering or intermediate images.", "efa0a85bdfe4"),
                _=>I18n.Get("The automatic system uses at most twice the source frame rate. A film with 24 fps reaches up to 48 fps, live TV with 50 fps up to 100 fps.", "137b0322d012")
            };
        }
        profile.SelectedIndexChanged+=(_,_)=>ProfileChanged();
        ProfileChanged();
        Line(new Label{Text=I18n.Get("Selection applies to switched-on effects. A fixed NVIDIA driver profile can overwrite DLSS and FG.", "a78af35b7677"),AutoSize=true,ForeColor=theme.Muted});
        var noise=Choices(I18n.Get("Noise reduction · strength", "3037cb52a060"),theme.RtxDenoise,I18n.Get("Light", "c3513ea20695"),I18n.Get("Resources", "6604277e642c"),"Stark");
        Line(new Label{Text=I18n.Get("Activate via \"Reduction of Noise\" in the Magic Wand. Easily gets more film grain.", "89270f69f319"),AutoSize=true,ForeColor=theme.Muted});
        var deband=new CheckBox{Checked=theme.RtxDeband,AutoSize=true,Text=I18n.Get("Reduce color levels in smooth surfaces (debanding)", "2de135f8fc58")};
        Line(deband);
        var prediction=new CheckBox{Checked=theme.PredictMotion,AutoSize=true,Text=I18n.Get("Predict movement from the previous pair of images", "d77d894cb108")};
        Line(prediction);
        Line(new Label{Text=I18n.Get("The automatic system selects scaling and NR level. The manual values apply to the user. In case of severe overload, the player protects the playback. At 2×, an intermediate image is calculated per image pair. NVIDIA MFG 3× and 4× are manually selectable in the GPU menu. A scaler must be active for a higher output than the source.", "ad98327b8c39"),AutoSize=true,ForeColor=theme.Muted});
        var path=new Label{AutoSize=true,BackColor=theme.Surface,Padding=new Padding(9),MinimumSize=new Size(0,74)};
        Line(path);
        void RefreshStatus(){
            string active=current.RtxPath;
            string info=active!=""?active+Environment.NewLine+current.EffectInfo():
                current.RtxBound?current.EffectInfo():rtxProbe!=null?I18n.Get("Check the available video effects …", "3d8533c95706"):
                I18n.Get("Activate the image enhancement on the magic wand, and here you can see the resolution of each step.", "5a33da746ba6");
            var preview=theme with{RtxProfile=profile.SelectedIndex,WandTarget=(int)target.Value,WandDetectHz=detect.Checked,
                WandMonitorHz=(int)hz.Value,WandBeyondHz=beyond.Checked,WandMatchHz=match.Checked};
            double display=current.DisplayRate;
            double monitor=WandProfiles.MonitorHz(preview,display);
            string source=detect.Checked && display>=20?"erkannt":detect.Checked?I18n.Get("Replacement", "69220205e0bf"):"manuell";
            double rate=WandProfiles.Rate(preview,current.SourceRate,display);
            info=$"{I18n.Get("Screen", "13cae1916493")} {monitor:0.##} Hz ({source}{I18n.Get(") · Source", "84000f5dcfc8")} {current.SourceRate:0.##} {I18n.Get("fps · Target", "dcd2930874cd")} {rate:0.##} fps"+Environment.NewLine+info;
            if(!current.Enhanced)info+=(" " + I18n.Get("· Improvement of the image", "54db85345fec"));
            if(path.Text!=info)path.Text=info;
        }
        using var tick=new System.Windows.Forms.Timer{Interval=750};
        tick.Tick+=(_,_)=>RefreshStatus();
        RefreshStatus();tick.Start();
        var apply=new Button{Text=I18n.Get("Apply", "936378b371b9"),AutoSize=true,FlatStyle=FlatStyle.Flat,BackColor=theme.Selected};
        var close=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,FlatStyle=FlatStyle.Flat,DialogResult=DialogResult.Cancel};
        var actions=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
        actions.Controls.AddRange([close,apply]);Line(actions);
        dialog.AcceptButton=apply;dialog.CancelButton=close;
        apply.Click+=(_,_)=>{
            var next=DesktopAppearance.Current with{
                WandDetectHz=detect.Checked,WandMonitorHz=(int)hz.Value,WandMatchHz=match.Checked,WandBeyondHz=beyond.Checked,
                WandTarget=(int)target.Value,WandHeadroom=reserve.Checked,WandReduce=reduce.Checked,WandPacing=pace.Checked,
                WandSync=sync.Checked,WandCutGuard=cuts.Checked,
                RtxStride=stride.SelectedIndex,RtxOutput=output.SelectedIndex,RtxProfile=profile.SelectedIndex,RtxBudget=(int)budget.Value,NrQuality=nr.SelectedIndex,
                RtxDeband=deband.Checked,RtxDenoise=noise.SelectedIndex,RtxSrModel=srModel.SelectedIndex,RtxNrModel=nrModel.SelectedIndex,RtxFgLite=fgModel.SelectedIndex==1,
                DlssQuality=sr.SelectedIndex==1,PredictMotion=prediction.Checked};
            try{
                DesktopAppearance.Save(next);
                if(current==player){
                    current.CinemaDeband=false;
                    current.ConfigureRtx(next);
                    if(next.RtxProfile!=1 || (next.WandTarget>0 && !manualEffect)){
                        ResetProfile(current);
                        if(current.Enhanced)Apply(true,AiPreferences.Load());
                    }else{
                        attempted=WandPreset.None;
                        current.SetPreset(WandPreset.None);
                    }
                }
                RefreshStatus();
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                MessageBox.Show(dialog,I18n.Get("The settings could not be saved.", "80d370597004"),dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        };
        await SettingsNavigator.Edit(this,dialog,I18n.Get("Video tools", "48e7d1d39c10"));
    }
}
