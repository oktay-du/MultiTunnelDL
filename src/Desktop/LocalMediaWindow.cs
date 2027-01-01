using MultiTunnelDL.Core;

internal sealed class LocalMediaWindow : Form
{
    readonly ComboBox mode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
    readonly ComboBox language=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
    readonly Label detail=new(){AutoSize=true,MaximumSize=new Size(480,0),Padding=new Padding(0,8,0,10)};
    readonly TextBox status=new(){Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
    readonly Button run=new(){Text=I18n.Get("Select the file …", "b1897ca551d8"),AutoSize=true};
    readonly Button stop=new(){Text=I18n.Get("Cancel", "f7ff1178af20"),AutoSize=true,Enabled=false};
    readonly string[] actions=["speech","cutout","scale","erase"];
    readonly string[] languages=["de","en","tr","fr","es","it"];
    CancellationTokenSource? pending;
    const string Images="Images|*.jpg;*.jpeg;*.png;*.bmp;*.webp";
    internal LocalMediaWindow()
    {
        IDisposable? surface=null;
        Shown+=(_,_)=>surface??=LocalAiBridge.OpenSurface();
        VisibleChanged+=(_,_)=>{if(!Visible)LocalAiBridge.ReleaseIdle();};
        Disposed+=(_,_)=>surface?.Dispose();
        ServicesWindow.Style(this,I18n.Get("Image and Language · Local GPU", "abdf0702b139"),new Size(560,410));
        MinimumSize=new Size(420,350);
        var panel=new TableLayoutPanel{ColumnCount=1,RowCount=7,Dock=DockStyle.Fill,Padding=new Padding(16),AutoScroll=true};
        for(int i=0;i<7;i++)panel.RowStyles.Add(new RowStyle(i==5?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(panel);
        mode.Items.AddRange([I18n.Get("Language in text · Whisper Tiny", "954e0bc23127"),I18n.Get("Subject to release · U2-NetP", "7f32b63ae263"),I18n.Get("Enlarge image 2× · SESR", "b4f07e3cc0cf"),I18n.Get("Remove the object · LaMa", "b1d4ae5ea110")]);
        language.Items.AddRange([I18n.Get("German", "801cfe0fa118"),I18n.Get("English", "983ea57f2212"),I18n.Get("Turkish", "72908fba92a5"),I18n.Get("French", "be9fb855d369"),I18n.Get("Spanish", "6e3815e97afa"),I18n.Get("Italian", "491dc64a66bf")]);
        language.SelectedIndex=0;
        mode.SelectedIndexChanged+=(_,_)=>{
            LocalAiBridge.ReleaseIdle();
            language.Enabled=mode.SelectedIndex==0;
            detail.Text=mode.SelectedIndex switch{
                0=>I18n.Get("Select audio or video file. The text is stored locally as TXT.", "3de7510c7fcb"),
                1=>I18n.Get("The main subject remains visible. The background becomes transparent.", "96c38b94846a"),
                2=>I18n.Get("The PNG file has twice the width and height.", "eb9b8b50caa3"),
                _=>I18n.Get("Choose photo and black and white masks, and replace white areas.", "642d302421c4")
            };
        };
        mode.SelectedIndex=0;
        DesktopAccess.Identify(mode,"mediaMode",I18n.Get("Task", "5683517b480b"));
        DesktopAccess.Identify(language,"mediaLanguage",I18n.Get("Spoken language", "bf5142138605"));
        DesktopAccess.Identify(status,"mediaResult",I18n.Get("Processing", "8a23436be0ec"));
        panel.Controls.Add(new Label{Text=I18n.Get("Task", "5683517b480b"),AutoSize=true},0,0);
        panel.Controls.Add(mode,0,1);
        panel.Controls.Add(new Label{Text=I18n.Get("Spoken language", "bf5142138605"),AutoSize=true},0,2);
        panel.Controls.Add(language,0,3);
        panel.Controls.Add(detail,0,4);
        status.Text=I18n.Get("The original file is retained. Images up to 16 megapixels. Models are checked at launch.", "96522324e7ac");
        panel.Controls.Add(status,0,5);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        bar.Controls.AddRange([run,stop]);
        panel.Controls.Add(bar,0,6);
        run.Click+=async (_,_)=>await Run();
        stop.Click+=(_,_)=>pending?.Cancel();
        FormClosing+=(_,e)=>{if(pending!=null){pending.Cancel();e.Cancel=true;}};
    }
    async Task Run()
    {
        if(pending!=null)return;
        string op=actions[mode.SelectedIndex];
        bool audio=op=="speech";
        using var open=new OpenFileDialog{Title=I18n.Get("Select local file", "8548b4f51415"),RestoreDirectory=true,
            Filter=audio?"Audio or video|*.wav;*.mp3;*.m4a;*.flac;*.ogg;*.opus;*.mp4;*.mkv;*.mov;*.webm;*.aac":Images};
        if(open.ShowDialog(this)!=DialogResult.OK)return;
        string? option=audio?languages[language.SelectedIndex]:null;
        if(op=="erase"){
            using var mask=new OpenFileDialog{Title=I18n.Get("Selecting Black and White Mask", "5edfc3f932d5"),RestoreDirectory=true,Filter=Images};
            if(mask.ShowDialog(this)!=DialogResult.OK)return;
            option=mask.FileName;
        }
        using var save=new SaveFileDialog{Title=I18n.Get("Save in new file", "a58870c27a5d"),RestoreDirectory=true,
            InitialDirectory=Path.GetDirectoryName(open.FileName),FileName=Path.GetFileNameWithoutExtension(open.FileName)+"-"+op,
            Filter=audio?"Text|*.txt":"PNG|*.png",DefaultExt=audio?"txt":"png",OverwritePrompt=false};
        if(save.ShowDialog(this)!=DialogResult.OK)return;
        if(File.Exists(save.FileName)){status.Text=I18n.Get("This file already exists. Please choose a new name.", "7f24c3a862f8");return;}
        using var cancel=pending=new CancellationTokenSource();
        mode.Enabled=language.Enabled=run.Enabled=false;
        stop.Enabled=true;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        using var timer=new System.Windows.Forms.Timer{Interval=1000};
        string stage=I18n.Get("Local processing is ongoing", "3580e3943e6a");
        var progress=new Progress<string>(line=>{
            if(!IsDisposed && pending==cancel)status.Text=stage=line;
        });
        timer.Tick+=(_,_)=>status.Text=$"{stage} · {elapsed.Elapsed:hh\\:mm\\:ss}";
        status.Text=I18n.Get("Files and model are checked …", "761b3097a768");
        timer.Start();
        try{
            var output=await LocalAiBridge.Media(op,open.FileName,save.FileName,option,cancel.Token,progress);
            status.Text=$"{I18n.Get("Finished in", "4d8bad7f0625")} {elapsed.Elapsed.TotalSeconds:F1} s\r\n{output}";
        }catch(OperationCanceledException){status.Text=I18n.Get("Canceled.", "f629eb18bf7f");}
        catch(Exception e) when(e is not OutOfMemoryException){
            status.Text=e is FormatException or NotSupportedException?e.Message:I18n.Get("Check local files, write privileges and model package.", "bdb31bc62998");
        }finally{
            timer.Stop();pending=null;run.Enabled=mode.Enabled=true;language.Enabled=audio;stop.Enabled=false;
        }
    }
}
