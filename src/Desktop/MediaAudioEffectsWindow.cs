using MultiTunnelDL.Core;

internal static class MediaAudioEffectsWindow
{
    internal static void Show(Form owner,string context,TheaterPlayer? player,Action<string> feedback)
    {
        var current=Engine.MediaAudioPreferences(context);
        var options=current.Options;
        var original=player?.CurrentAudioEffects;
        bool previewActive=false,saved=false;
        using var form=new Form();
        string name=context switch{"music"=>I18n.Get("Music", "8ff931605795"),"speech"=>I18n.Get("Audiobook and Podcast", "53db34543620"),"radio"=>"Radio",_=>I18n.Get("Film and television", "a9d0239c57c0")};
        ServicesWindow.Style(form,(I18n.Get("Sound improvement ·", "9d9e5c4b42a1") + " ")+name,new Size(845,665));
        form.FormBorderStyle=FormBorderStyle.Sizable;
        var grid=ServicesWindow.Grid(form,10);
        grid.AutoScroll=true;
        grid.RowStyles[2].Height=110;
        var enable=new CheckBox{Text=I18n.Get("Turn on sound improvement", "088f53d555e4"),Checked=options.Enabled,AutoSize=true};
        ServicesWindow.Row(grid,I18n.Get("Sound profile", "ac147dce4bce"),enable,0);
        var presets=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Equalizer default", "c8ac12f088a3")};
        presets.Items.AddRange([I18n.Get("Own settings", "20e975664de9"),"Neutral","Language","Bass",I18n.Get("Clear heights", "a1ed0ac87af9"),I18n.Get("Cinema", "6e16ea985bbe"),I18n.Get("Night", "0af3584be783")]);
        presets.SelectedIndex=0;ServicesWindow.Row(grid,I18n.Get("Pre-set setting", "9ee0b3c28402"),presets,1);
        var frequencies=MediaAudioEffects.Frequencies;
        var bands=new NumericUpDown[10];
        var gains=options.BandValues();
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=5,RowCount=2};
        for(int i=0;i<5;i++)panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,20));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent,50));panel.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        for(int i=0;i<bands.Length;i++)
        {
            string label=frequencies[i]>=1000?$"{frequencies[i]/1000} kHz":frequencies[i]+" Hz";
            var group=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoSize=true};
            group.Controls.Add(new Label{Text=label,AutoSize=true});
            bands[i]=new NumericUpDown{Minimum=-12,Maximum=12,Increment=1,Value=gains[i],Width=70,
                AccessibleName="Equalizer "+label+" in dB"};
            group.Controls.Add(bands[i]);panel.Controls.Add(group,i%5,i/5);
        }
        ServicesWindow.Row(grid,"Equalizer · dB",panel,2);
        var preamp=new NumericUpDown{Minimum=-18,Maximum=6,Value=options.PreampDb,Width=110,AccessibleName=I18n.Get("Pre-amplification in dB", "9eb91bdf900f")};
        ServicesWindow.Row(grid,I18n.Get("Pre-amplification (dB)", "67a9c0953b9b"),preamp,3);
        var dynamics=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Dynamikkompression"};
        dynamics.Items.AddRange([I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Night · quiet peaks", "374866bcdae1"),I18n.Get("Language · Comprehensibility", "f1b93a8a01ba")]);
        dynamics.SelectedIndex=options.Dynamics switch{"night"=>1,"speech"=>2,_=>0};
        ServicesWindow.Row(grid,I18n.Get("Dynamics", "21d60c22e6a5"),dynamics,4);
        var limiter=new CheckBox{Text=I18n.Get("Limiting the maximum height", "87190782400e"),AutoSize=true,Checked=options.Limiter};
        ServicesWindow.Row(grid,"Limiter",limiter,5);
        var replay=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="ReplayGain"};
        replay.Items.AddRange([I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Loudness per title", "c68869445b80"),I18n.Get("Loudness per album", "6d2526cb958a")]);
        replay.SelectedIndex=options.ReplayGain switch{"track"=>1,"album"=>2,_=>0};
        ServicesWindow.Row(grid,I18n.Get("ReplayGain (stored values)", "062625b23a84"),replay,6);
        var stereo=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Output channels", "53eb9baaecfd")};
        stereo.Items.AddRange([I18n.Get("Original channels", "152c1acb224d"),"Stereo","Mono"]);
        stereo.SelectedIndex=options.Channels switch{"stereo"=>1,"mono"=>2,_=>0};
        var balance=new NumericUpDown{Minimum=-100,Maximum=100,Value=options.Balance,Width=100,
            AccessibleName=I18n.Get("Balance · left minus 100, right plus 100", "3bbae8b40084")};
        var channels=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        stereo.Width=240;stereo.Dock=DockStyle.None;channels.Controls.AddRange([stereo,new Label{Text="Balance",AutoSize=true},balance]);
        ServicesWindow.Row(grid,I18n.Get("Channels", "d459d5e6a2b8"),channels,7);
        stereo.SelectedIndexChanged+=(_,_)=>{
            balance.Enabled=stereo.SelectedIndex!=2;
            if(!balance.Enabled)balance.Value=0;
        };
        balance.Enabled=stereo.SelectedIndex!=2;
        presets.SelectedIndexChanged+=(_,_)=>{
            if(presets.SelectedIndex==0)return;
            int[] values=presets.SelectedIndex switch
            {
                2=>[-6,-4,-2,0,1,2,3,2,0,-2],
                3=>[4,4,3,1,0,0,0,0,1,0],
                4=>[-1,0,0,0,0,1,2,3,3,2],
                5=>[3,2,1,0,-1,0,1,2,1,0],
                6=>[-3,-2,-1,0,1,1,2,1,-1,-2],
                _=>new int[10]
            };
            for(int i=0;i<values.Length;i++)bands[i].Value=values[i];
            preamp.Value=presets.SelectedIndex==1?0:-3;
            dynamics.SelectedIndex=presets.SelectedIndex switch{2=>2,6=>1,_=>0};
            limiter.Checked=true;enable.Checked=true;
        };
        MediaAudioEffects Draft()=>new(enable.Checked,bands.Select(control=>(int)control.Value).ToArray(),
            (int)preamp.Value,dynamics.SelectedIndex switch{1=>"night",2=>"speech",_=>"off"},limiter.Checked,
            replay.SelectedIndex switch{1=>"track",2=>"album",_=>"no"},
            stereo.SelectedIndex switch{1=>"stereo",2=>"mono",_=>"original"},(int)balance.Value);
        var tryPanel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        var preview=MainWindow.Button(I18n.Get("Listening", "b9a431acfcf3"));
        preview.Enabled=player!=null&&player.AudioContext==context;
        preview.Click+=(_,_)=>{
            try{player!.SetAudioEffects(Draft());previewActive=true;feedback(player.AudioEffectsStatus);}
            catch(Exception error)when(error is not OutOfMemoryException){feedback(I18n.Get("Sound profile could not be applied.", "2d5207d98da0"));}
        };
        var reset=MainWindow.Button(I18n.Get("Back to the original", "8941c97ac276"));
        reset.Click+=(_,_)=>{
            presets.SelectedIndex=1;
            foreach(var band in bands)band.Value=0;
            preamp.Value=0;dynamics.SelectedIndex=0;enable.Checked=false;
            balance.Value=0;stereo.SelectedIndex=0;replay.SelectedIndex=0;
        };
        tryPanel.Controls.AddRange([preview,reset]);
        ServicesWindow.Row(grid,I18n.Get("Preview", "69337f6de914"),tryPanel,8);
        var apply=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);apply.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(form,grid,apply,9);
        try
        {
            if(form.ShowDialog(owner)!=DialogResult.OK)return;
            var result=Engine.ChangeMediaAudioPreferences(new(context,Draft(),current.Revision,true));
            saved=true;
            if(player!=null&&player.AudioContext==context)
            {
                try{player.SetAudioEffects(result.Options);feedback(player.AudioEffectsStatus+(" " + I18n.Get("· Stored.", "77d5e267903a")));}
                catch(Exception error)when(error is not OutOfMemoryException){feedback(I18n.Get("The current player has rejected it.", "215089acce57"));}
            }
            else feedback(I18n.Get("Sound profile for the integrated player.", "78e8c356289c"));
        }
        finally
        {
            if(!saved&&previewActive&&player!=null&&original!=null)
            {
                try{player.SetAudioEffects(original);}
                catch(Exception error)when(error is not OutOfMemoryException){feedback(I18n.Get("The previous sound profile could not be restored.", "498e6fa2ae69"));}
            }
        }
    }
}
