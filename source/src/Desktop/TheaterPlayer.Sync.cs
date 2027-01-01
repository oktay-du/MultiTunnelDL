using System.Globalization;

internal sealed partial class TheaterPlayer
{
    private static string Seconds(int ms)=>(ms/1000d).ToString("0.000",CultureInfo.InvariantCulture);
    internal int AudioMs=>(int)Math.Round(Number("audio-delay")*1000)-correction;
    internal int CaptionMs=>(int)Math.Round(Number("sub-delay")*1000);
    internal void SetTiming(int sound,int captions)
    {
        Apply("audio-delay",Seconds(sound+correction));
        Apply("sub-delay",Seconds(captions));
    }
    internal static async void Timing(Form owner,TheaterPlayer? current,Action<string> report,NumericUpDown? external=null)
    {
        if(current is not {Ready:true} p || p.handle==0){report(I18n.Get("First start the playback.", "8d13dc6c775e"));return;}
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Sound and subtitles", "225cda01af5c"),new Size(620,355));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        dialog.MinimumSize=new Size(510,350);
        var stack=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,
            WrapContents=false,Padding=new Padding(12)};
        stack.Controls.Add(new Label{Text=I18n.Get("Negative values play sooner, positive ones later. Changes are immediately audible or visible.", "a795c1e5e003"),
            MaximumSize=new Size(530,0),AutoSize=true,Margin=new Padding(6)});
        var monitor=new Label{AutoSize=true,Margin=new Padding(6)};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(7)};
        dialog.Controls.AddRange([stack,actions]);
        NumericUpDown Pair(string title,int initial,int limit,Action<int> apply)
        {
            stack.Controls.Add(new Label{Text=title+" (ms)",AutoSize=true,Margin=new Padding(6)});
            var row=new FlowLayoutPanel{AutoSize=true,WrapContents=false};
            stack.Controls.Add(row);
            var value=new NumericUpDown{Minimum=-limit,Maximum=limit,Increment=1,Value=Math.Clamp(initial,-limit,limit),
                Width=96,AccessibleName=title+(" " + I18n.Get("In milliseconds", "b11d95ed58e1"))};
            var slider=new TrackBar{Minimum=-3000,Maximum=3000,SmallChange=10,LargeChange=100,TickFrequency=500,
                Value=Math.Clamp(initial,-3000,3000),Width=236,AccessibleName=title+(" " + I18n.Get("Fine adjusting", "cfb21f4434de"))};
            var minus=MainWindow.Button("−50");var plus=MainWindow.Button("+50");
            minus.AccessibleName=title+(" " + I18n.Get("50 milliseconds earlier", "ebba3334d37f"));plus.AccessibleName=title+(" " + I18n.Get("50 milliseconds later", "7b037ab345d5"));
            row.Controls.AddRange([minus,slider,plus,value]);
            minus.Click+=(_,_)=>value.Value=Math.Max(-limit,value.Value-50);
            plus.Click+=(_,_)=>value.Value=Math.Min(limit,value.Value+50);
            slider.Scroll+=(_,_)=>value.Value=slider.Value;
            value.ValueChanged+=(_,_)=>{
                if(p.handle==0)return;
                slider.Value=Math.Clamp((int)value.Value,-3000,3000);
                try{apply((int)value.Value);}
                catch(IOException){monitor.Text=I18n.Get("Offset not available for this track.", "a9fa549924f6");}
            };
            return value;
        }
        var audio=Pair("Ton",p.AudioMs,60000,v=>p.Apply("audio-delay",Seconds(v+p.correction)));
        var text=Pair(I18n.Get("Subtitles", "7618f19c5dfa"),external==null?p.CaptionMs:(int)external.Value,600000,v=>{
            p.Apply("sub-delay",Seconds(v));
            if(external!=null && !external.IsDisposed)external.Value=v;
        });
        stack.Controls.Add(monitor);
        var reset=MainWindow.Button(I18n.Get("Reset", "1ba0463c46e6"));reset.Click+=(_,_)=>audio.Value=text.Value=0;
        var finish=MainWindow.Button(I18n.Get("Finished", "25d52d7e8665"),true);finish.DialogResult=DialogResult.OK;
        actions.Controls.AddRange([reset,finish]);dialog.AcceptButton=dialog.CancelButton=finish;
        using var timer=new System.Windows.Forms.Timer{Interval=500};
        timer.Tick+=(_,_)=>{
            if(p.handle==0 || !p.Ready){dialog.Close();return;}
            monitor.Text=p.HasVideo && p.Value("avsync").Length!=0?
                $"{I18n.Get("Image/Sound Deviation in the Player", "795892b3820f")}  {p.Number("avsync")*1000:+0;-0;0} {I18n.Get("ms · Skipped images", "76479a3fc741")}  {p.Number("frame-drop-count"):0}":
                I18n.Get("The offset applies to the current reproduction.", "da0b197b572f");
        };
        timer.Start();
        await SettingsNavigator.Edit(owner,dialog,I18n.Get("Video tools", "48e7d1d39c10"));
    }

    internal string DisplayInfo=>Value("hwdec-current") is {Length:>0} decoder && decoder!="no"?
        "Hardware · "+decoder:I18n.Get("Software decoding", "29c542061e84");
    private double lastDrops;
    private int slowFrames;
    internal bool NeedsLighterFilter()
    {
        var dropped=Number("frame-drop-count");
        var lag=Math.Abs(Number("avsync"));
        bool slow=dropped-lastDrops>=4 || lag>0.125 && Value("avsync")!="" && AudioMs==0;
        lastDrops=dropped;
        slowFrames=slow && !Flag("pause") && !Flag("paused-for-cache") && !Flag("seeking")?slowFrames+1:0;
        if(slowFrames<3)return false;
        slowFrames=0;
        return true;
    }
}
