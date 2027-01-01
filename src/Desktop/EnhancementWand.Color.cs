using MultiTunnelDL.Core;

internal sealed partial class EnhancementWand
{
    private async void ColorDialog(TheaterPlayer current)
    {
        if(current!=player || !wand.Enabled || AiPreferences.Load().LocalDisabled || LocalSessionGuard.Covered)return;
        var theme=DesktopAppearance.Current;
        var initial=current.Colors;
        var priorLook=current.Look;
        bool live=current.RtxBound && current.Enhanced && current.Effect!=VideoEffect.LocalFrames;
        var screen=Screen.FromControl(viewport).WorkingArea;
        using var box=new Form{
            Text=I18n.Get("Colours and sharpness", "2c4965583a2e"),StartPosition=FormStartPosition.Manual,
            BackColor=theme.Canvas,ForeColor=theme.Text,Font=Font,ShowInTaskbar=false,
            MinimizeBox=false,MaximizeBox=false,AutoScaleMode=AutoScaleMode.None,
            MinimumSize=new Size(340,320)};
        int Px(int n)=>n*viewport.DeviceDpi/96;
        int width=Math.Min(screen.Width,Px(476)),height=Math.Min(screen.Height,Px(680));
        box.Bounds=new Rectangle(screen.Right-width,screen.Top+(screen.Height-height)/2,width,height);
        var host=new Panel{Dock=DockStyle.Fill,AutoScroll=true};
        var layout=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=3,Padding=new Padding(Px(12))};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        host.Controls.Add(layout);box.Controls.Add(host);
        int row=0;
        void Full(Control c){
            layout.Controls.Add(c,0,row++);
            layout.SetColumnSpan(c,3);
        }
        var info=new Label{AutoSize=true,MaximumSize=new Size(width-Px(66),0),ForeColor=theme.Muted,
            Text=live?I18n.Get("Live preview on video. Temperature left for cooler light.", "abba2deec85b"):I18n.Get("When the image filter is transferred, it is activated and the color regulators apply in addition to the selected image filter.", "43ebeef6c84d")};
        Full(info);
        var look=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Bildfilter",
            Dock=DockStyle.Top,BackColor=theme.Surface,ForeColor=theme.Text};
        foreach(var mode in Enum.GetValues<PictureLook>())look.Items.Add(TheaterPlayer.LookName(mode));
        look.SelectedIndex=(int)priorLook;
        Full(look);
        var values=initial.Values;
        var names=new[]{I18n.Get("Colour temperature", "06f33ee32ca9"),"Rot",I18n.Get("Green", "995223df54c6"),I18n.Get("Blue", "8d55f705cf2b"),I18n.Get("Saturation", "36b84f2a02a8"),I18n.Get("Contradiction", "f857e3bb4870"),I18n.Get("Brightness", "00b737a90a4a"),"Gamma",I18n.Get("Sharpness", "2e73b4abff82")};
        var sliders=new TrackBar[values.Length];
        bool resetting=false;
        void Preview(){
            if(!live || resetting || current!=player || !current.RtxBound || LocalSessionGuard.Covered)return;
            current.PreviewTone((PictureLook)look.SelectedIndex,VideoTone.From(values));
        }
        look.SelectedIndexChanged+=(_,_)=>Preview();
        for(int i=0;i<names.Length;i++){
            int index=i;
            var label=new Label{Text=names[i],AutoSize=true,Anchor=AnchorStyles.Left};
            var track=new TrackBar{Minimum=i==8?0:-100,Maximum=100,Value=values[i],SmallChange=1,LargeChange=10,
                TickStyle=TickStyle.None,AutoSize=false,Height=Px(34),MinimumSize=new Size(Px(80),Px(32)),
                Dock=DockStyle.Fill,AccessibleName=names[i],BackColor=theme.Canvas};
            var number=new NumericUpDown{Minimum=track.Minimum,Maximum=track.Maximum,Value=values[i],Width=Px(74),
                Anchor=AnchorStyles.Right,AccessibleName=names[i]+(" " + I18n.Get("as a number", "62f93c56047f")),BackColor=theme.Surface,ForeColor=theme.Text};
            sliders[i]=track;
            track.ValueChanged+=(_,_)=>{
                values[index]=track.Value;
                if(number.Value!=track.Value)number.Value=track.Value;
                Preview();
            };
            number.ValueChanged+=(_,_)=>track.Value=(int)number.Value;
            layout.Controls.Add(label,0,row);layout.Controls.Add(track,1,row);layout.Controls.Add(number,2,row++);
        }
        var remember=new CheckBox{Text=I18n.Get("Save controllers as standard", "fd122e174afe"),AutoSize=true,Enabled=LocalSessionGuard.SettingsAvailable};
        Full(remember);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        Full(actions);
        Button Action(string title){
            var b=new Button{Text=title,AutoSize=true,BackColor=theme.Selected,FlatStyle=FlatStyle.Flat};
            actions.Controls.Add(b);return b;
        }
        var reset=Action("Originalfarben");
        var save=Action(I18n.Get("Apply", "936378b371b9"));
        var cancel=Action(I18n.Get("Cancel", "f7ff1178af20"));
        box.AcceptButton=save;box.CancelButton=cancel;
        cancel.DialogResult=DialogResult.Cancel;
        reset.Click+=(_,_)=>{
            resetting=true;
            look.SelectedIndex=(int)PictureLook.Neutral;
            foreach(var slider in sliders)slider.Value=0;
            resetting=false;Preview();
        };
        bool committed=false;
        save.Click+=(_,_)=>{
            if(current!=player || LocalSessionGuard.Covered || AiPreferences.Load().LocalDisabled){box.Close();return;}
            var tone=VideoTone.From(values);
            if(remember.Checked){
                if(!LocalSessionGuard.SettingsAvailable)return;
                try{DesktopAppearance.Save(DesktopAppearance.Current with{VideoColors=tone});}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                    info.Text=I18n.Get("Save failed. Remove the tick for this playback.", "ad3862151fd3");return;
                }
            }
            current.PreviewTone((PictureLook)look.SelectedIndex,tone);
            committed=current.RtxBound || Apply(true,AiPreferences.Load() with{VideoLight=false,EnhanceVideo=true});
            if(committed)box.DialogResult=DialogResult.OK;
            else info.Text=I18n.Get("The image filter is not available for this reproduction.", "569f945cbeed");
        };
        try{await SettingsNavigator.Edit(viewport,box,I18n.Get("Video tools", "48e7d1d39c10"));}
        finally{if(!committed && player==current)current.PreviewTone(priorLook,initial);}
    }
}

internal sealed partial class TheaterPlayer
{
    internal void PreviewTone(PictureLook look,VideoTone tone)
    {
        Look=look;
        SetColors(tone);
        rtx?.UpdateLook(look);
    }
    private sealed partial class RtxStream
    {
        internal void UpdateLook(PictureLook look)=>controls=(controls&~56)|((int)look<<3);
    }
}
