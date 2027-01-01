using System.Globalization;
using System.Text;
using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    private readonly Dictionary<string,string> originalCaptions=new(StringComparer.Ordinal);
    private TheaterCaptionStyle currentCaptionStyle=new();
    private (string Uri,Action<string> Report)? pendingCaption;
    private static readonly string[] CaptionProperties=["sub-font","sub-font-size","sub-pos","sub-color","sub-back-color",
        "sub-border-color","sub-border-size","sub-ass-override"];

    private void InitializeCaptions()
    {
        foreach(string key in CaptionProperties)
        {
            string value=Value(key);
            if(value!="")originalCaptions[key]=value;
        }
        try
        {
            currentCaptionStyle=TheaterCatalog.CaptionPreferences();
            liveCaptionStyle=currentCaptionStyle;
            if(currentCaptionStyle.Enabled)ApplyCaptionStyle(currentCaptionStyle);
        }
        catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or
            System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException){}
    }
    private int ApplyCaptionStyle(TheaterCaptionStyle style)
    {
        liveCaptionStyle=style;
        if(handle==0)return 0;
        string background=style.Contrast switch{"high" or "yellow"=>"#FF000000","dark"=>"#B0000000",_=>"#00000000"};
        string color=style.Contrast=="yellow"?"#FFFFFF00":"#FFFFFFFF";
        var values=new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["sub-font"]=style.Font,["sub-font-size"]=style.Size.ToString(CultureInfo.InvariantCulture),
            ["sub-pos"]=style.Position.ToString(CultureInfo.InvariantCulture),["sub-color"]=color,
            ["sub-back-color"]=background,["sub-border-color"]="#FF000000",
            ["sub-border-size"]=style.Outline.ToString(CultureInfo.InvariantCulture),
            ["sub-ass-override"]=style.ForceAss?"force":"yes"
        };
        int applied=0;
        foreach(var (key,value) in style.Enabled?values:originalCaptions)
            if(set(handle,key,value)>=0)applied++;
        return applied;
    }
    internal async void CaptionOptions(Form owner,Action<string> report)
    {
        var original=TheaterCatalog.CaptionPreferences();
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Subtitle presentation", "16eae67abf7f"),new Size(680,450));
        var grid=ServicesWindow.Grid(dialog,9);
        grid.RowStyles[7].Height=60;
        var enabled=new CheckBox{Text=I18n.Get("Use your own subtitle presentation", "47edbfd04a72"),Checked=original.Enabled,AutoSize=true};
        var font=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=250,AccessibleName="Untertitelschrift"};
        font.Items.AddRange(["Segoe UI","Arial","Verdana","Tahoma","Consolas"]);
        font.SelectedIndex=Math.Max(0,font.Items.IndexOf(original.Font));
        var size=new NumericUpDown{Minimum=16,Maximum=96,Value=Math.Clamp(original.Size,16,96),Width=100,AccessibleName=I18n.Get("Subtitle size", "32b1e80743cb")};
        var position=new NumericUpDown{Minimum=0,Maximum=100,Value=Math.Clamp(original.Position,0,100),Width=100,
            AccessibleName=I18n.Get("Subtitle item 0 above and 100 below", "f0563bc53514")};
        var contrast=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=250,AccessibleName="Untertitelkontrast"};
        contrast.Items.AddRange(["Standard",I18n.Get("Dark background", "33180f3eff11"),I18n.Get("High contrast", "925d7dad2119"),I18n.Get("Yellow on black", "563b6182d772")]);
        string[] presets=["standard","dark","high","yellow"];
        contrast.SelectedIndex=Math.Max(0,Array.IndexOf(presets,original.Contrast));
        var outline=new NumericUpDown{Minimum=0,Maximum=8,Value=Math.Clamp(original.Outline,0,8),Width=100,
            AccessibleName=I18n.Get("Border of subtitles", "4235f275f61e")};
        var force=new CheckBox{Text=I18n.Get("Override Embedded ASS Subtitles", "9fa3735fbe79"),Checked=original.ForceAss,AutoSize=true};
        TheaterCaptionStyle Current()=>new(enabled.Checked,font.Text,(int)size.Value,(int)position.Value,presets[contrast.SelectedIndex],
            (int)outline.Value,force.Checked);
        var preview=new Label{Text=I18n.Get("An example line for the subtitles", "55da91e202a4"),Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,
            BackColor=Color.Black,ForeColor=Color.White,AccessibleName=I18n.Get("Preview of the subtitle design", "40eb8d7d3c3f")};
        Font? sampleFont=null;
        void Update()
        {
            var style=Current();
            foreach(var control in new Control[]{font,size,position,contrast,outline,force})control.Enabled=style.Enabled;
            preview.ForeColor=style.Contrast=="yellow"?Color.Yellow:Color.White;
            var nextFont=new Font(style.Font,Math.Clamp(style.Size/2f,10,26));
            preview.Font=nextFont;sampleFont?.Dispose();sampleFont=nextFont;
            int count=ApplyCaptionStyle(style);
            if(count==0 && style.Enabled)report(I18n.Get("The player could not apply the subtitle design yet.", "c64e6040bc67"));
        }
        enabled.CheckedChanged+=(_,_)=>Update();
        font.SelectedIndexChanged+=(_,_)=>Update();size.ValueChanged+=(_,_)=>Update();position.ValueChanged+=(_,_)=>Update();
        contrast.SelectedIndexChanged+=(_,_)=>Update();outline.ValueChanged+=(_,_)=>Update();force.CheckedChanged+=(_,_)=>Update();
        ServicesWindow.Row(grid,I18n.Get("Appearance", "1da7a3b4eea2"),enabled,0);
        ServicesWindow.Row(grid,I18n.Get("Written", "196a947aaf1c"),font,1);
        ServicesWindow.Row(grid,I18n.Get("Font size", "bfd07028d68d"),size,2);
        ServicesWindow.Row(grid,"Position (0–100)",position,3);
        ServicesWindow.Row(grid,I18n.Get("Contradiction", "f857e3bb4870"),contrast,4);
        ServicesWindow.Row(grid,I18n.Get("Border", "735895b13ab4"),outline,5);
        ServicesWindow.Row(grid,I18n.Get("ASS style", "569fe71c6887"),force,6);
        grid.Controls.Add(preview,0,7);grid.SetColumnSpan(preview,2);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,save,8);
        try
        {
            Update();
            if(await SettingsNavigator.Edit(owner,dialog,I18n.Get("Video tools", "48e7d1d39c10"))==DialogResult.OK)
            {
                var style=Current();
                TheaterCatalog.SetCaptionPreferences(style);
                currentCaptionStyle=style;
                report(ApplyCaptionStyle(style)>0?I18n.Get("Subtitle representation is stored.", "b1632cef6f72"):I18n.Get("The current track does not yet support this option.", "0568ba573929"));
            }
            else ApplyCaptionStyle(original);
        }
        finally{sampleFont?.Dispose();}
    }
    internal void AddCaption(Form owner,Action<string> report)
    {
        if(handle==0 || externalCaptions.Count>=16 || pendingCaption!=null)
            throw new FormatException(I18n.Get("In this reproduction, a maximum of 16 additional subtitle tracks can be opened.", "9d263515f36d"));
        using var picker=new OpenFileDialog{Filter="Untertitel (*.srt;*.vtt;*.sup)|*.srt;*.vtt;*.sup",CheckFileExists=true,RestoreDirectory=true};
        if(picker.ShowDialog(owner)!=DialogResult.OK)return;
        string path=picker.FileName;
        if(Path.GetExtension(path).Equals(".sup",StringComparison.OrdinalIgnoreCase))
        {
            using var input=LocalShareFiles.Open(path);
            if(input.Length is <13 or >64*1024*1024)throw new FormatException(I18n.Get("The image track is too large for reproduction.", "150ccf8074f9"));
            byte[] bitmap=new byte[checked((int)input.Length)];input.ReadExactly(bitmap);
            CaptionPgs.Validate(bitmap);
            OpenLocalCaption(bitmap,".sup",report);
            return;
        }
        if(Path.GetExtension(path).ToLowerInvariant() is not (".srt" or ".vtt"))
            throw new FormatException(I18n.Get("Select a local SRT or VTT file.", "00e69c6706af"));
        var timeline=MediaTimeline.Load(path);
        var content=new StringBuilder();
        static string Stamp(long milliseconds)
        {
            var time=TimeSpan.FromMilliseconds(milliseconds);
            return FormattableString.Invariant($"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00},{time.Milliseconds:000}");
        }
        int index=0;
        foreach(var cue in timeline.Lines)
        {
            content.AppendLine((++index).ToString(CultureInfo.InvariantCulture));
            content.Append(Stamp(cue.StartMs)).Append(" --> ").AppendLine(Stamp(cue.EndMs));
            content.AppendLine(string.Join("\n",cue.Text.ReplaceLineEndings("\n").Split('\n',StringSplitOptions.RemoveEmptyEntries))).AppendLine();
        }
        byte[] bytes=Encoding.UTF8.GetBytes(content.ToString());
        if(bytes.Length>4*1024*1024)throw new FormatException(I18n.Get("The text track is too large for reproduction.", "56835bd8656e"));
        OpenLocalCaption(bytes,".srt",report);
    }
    private void OpenLocalCaption(byte[] bytes,string extension,Action<string> report)
    {
        SelectLiveCaption(0);
        string uri="mtdl://subtitle-"+Guid.NewGuid().ToString("N")+extension;
        externalCaptions[uri]=bytes;
        pendingCaption=(uri,report);
        try{CommandAsync(2,"sub-add",uri,"select");}
        catch{pendingCaption=null;externalCaptions.TryRemove(uri,out _);throw;}
        report(I18n.Get("Local subtitle track will open.", "e9a6e38faf4c"));
    }
    private void CompleteCaption(bool success)
    {
        if(pendingCaption is not {} pending)return;
        pendingCaption=null;
        if(!success)externalCaptions.TryRemove(pending.Uri,out _);
        pending.Report(success?I18n.Get("Local subtitle track selected.", "1d900ba57823"):I18n.Get("The subtitle track could not be opened.", "172f26f6bb7f"));
    }
}
