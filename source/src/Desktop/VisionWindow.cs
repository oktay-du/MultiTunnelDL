using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class VisionWindow : Form
{
    private readonly Button caption=new(){Text=I18n.Get("Description of the picture", "18069cacc96c"),Name="visionCaption",AutoSize=true,Enabled=false,
        AccessibleDescription=I18n.Get("Describe the original image locally with Qwen3-VL via Ollama.", "eae956accb20")};
    private readonly PictureBox left=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,AccessibleName="Original"};
    private readonly PictureBox right=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,AccessibleName=I18n.Get("Edited preview", "5a6a73ba3cf0")};
    private readonly Button choose=new(){Text=I18n.Get("Image or video …", "c783661405c5"),AutoSize=true};
    private readonly Button motion=new(){Text="Videovorschau …",AutoSize=true,Name="visionMotion",Enabled=false};
    private readonly Button frame=new(){Text=I18n.Get("Reading the individual picture", "ad43f1a64273"),AutoSize=true,Enabled=false};
    private readonly NumericUpDown seconds=new(){Minimum=0,Maximum=604800,DecimalPlaces=2,Width=104,
        AccessibleName=I18n.Get("Position in video in seconds", "7282351aee89"),Enabled=false};
    private readonly ComboBox mode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=202,AccessibleName=I18n.Get("Calculation path", "92eae6d4f33b")};
    private readonly Button similar=new(){Text=I18n.Get("Similar pictures …", "5dea8f8b34e2"),AutoSize=true,Enabled=false,
        AccessibleDescription=I18n.Get("Compare the color distribution in up to 32 self-selected images.", "2e0e79143719")};
    private readonly Button enhance=new(){Text=I18n.Get("2x increase", "3ef061c604b6"),AutoSize=true,Enabled=false};
    private readonly Button cutout=new(){Text=I18n.Get("Exemptions", "433f11a0698a"),AutoSize=true,Enabled=false,
        AccessibleDescription=I18n.Get("Make the background of the same color transparent from the edge.", "2aa34476f512")};
    private readonly Button region=new(){AutoSize=true,Enabled=false,Text=I18n.Get("Section …", "b914718d0bf8"),Name="visionArea",
        AccessibleDescription=I18n.Get("Cut, cover an area black or choose coherent colors.", "81a45e0a6f67")};
    private readonly Button read=new(){Text=I18n.Get("Recognising text", "258f8bc49d9a"),AutoSize=true,Enabled=false,
        AccessibleDescription=I18n.Get("Read text of the entire original with Windows OCR. No image is transferred.", "82d82ce30517")};
    private readonly Button readArea=new(){Text="Textbereich …",AutoSize=true,Enabled=false,Name="visionOcrArea",
        AccessibleDescription=I18n.Get("Mark a section of the original or set it to four pixel values, just read this area with Windows OCR.", "4ae87821aeb3")};
    private readonly Button identifier=new(){Text=I18n.Get("Identification …", "1b8812b35684"),Name="visionIdentifier",AutoSize=true,Enabled=false,
        AccessibleDescription=I18n.Get("Select a single line from the original. Read large printed identifiers locally without OCR language packet.", "4413e19f70fa")};
    private PixelBox? suggestedId;
    private readonly Button colours=new(){Text=I18n.Get("Reading the colors …", "e6cdc5ec4ea1"),AutoSize=true,Enabled=false,Name="visionColours",
        AccessibleDescription=I18n.Get("Read color, brightness and opacity in nine areas of the original.", "e5ca706cd160")};
    private readonly Button languages=new(){Text=I18n.Get("Loading OCR languages", "8a88adaf960a"),AutoSize=true,Name="visionLanguages",
        AccessibleDescription=I18n.Get("Lists only locally available recognition languages.", "2bf2425a7ca5")};
    private readonly ComboBox language=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=175,Name="visionLanguage",
        AccessibleName="Erkennungssprache"};
    private readonly Button analyze=new(){AutoSize=true,Name="visionAnalyze",Text=I18n.Get("Evaluating text …", "bc4fe32183f9"),Enabled=false};
    private bool recognized;
    private readonly Button save=new(){Text=I18n.Get("Store as PNG …", "7c7f16224dd6"),AutoSize=true,Enabled=false};
    private readonly Button stop=new(){Text=I18n.Get("Cancel", "f7ff1178af20"),AutoSize=true,Enabled=false};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(875,0),UseMnemonic=false};
    private readonly TextBox words=new(){ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
        Dock=DockStyle.Fill,AccessibleName=I18n.Get("Recognised text", "93fc76954c71"),PlaceholderText=I18n.Get("Text from the image is only displayed here.", "6681204f50ed")};
    private VisionFrame? source;
    private string? film;
    private CancellationTokenSource? active;

    internal VisionWindow(string? video=null,int positionMs=0)
    {
        ServicesWindow.Style(this,I18n.Get("Image and text · Local", "fcd4f606ba5f"),new Size(945,690));
        MinimumSize=new Size(470,390);
        FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=7,Dock=DockStyle.Fill,Padding=new Padding(12)};
        for(int i=0;i<7;i++)root.RowStyles.Add(i==3||i==5?new RowStyle(SizeType.Percent,i==3?72:28):new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var fileBar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        fileBar.Controls.AddRange([choose,new Label{Text="Videoposition (s)",AutoSize=true,Padding=new Padding(6)},seconds,frame]);
        fileBar.Controls.Add(motion);
        fileBar.Controls.Add(similar);
        motion.Click+=(_,_)=>{
            if(film==null || AiPreferences.Load().LocalDisabled)return;
            using var view=new MotionWindow(film,decimal.ToInt32(seconds.Value*1000m),
                new[]{"cpu","winml","directx","auto"}[mode.SelectedIndex]);
            WindowsImageOptions.ShowChild(this,view);
        };
        root.Controls.Add(fileBar,0,0);
        var tools=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        mode.Items.AddRange(["CPU · intern","Windows ML · CPU","Windows ML · DirectX",I18n.Get("DirectX with CPU replacement", "e75dafb72210")]);
        mode.SelectedIndex=0;
        tools.Controls.AddRange([mode,enhance,cutout,region,save,stop]);
        var ocrBar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        language.Items.Add(I18n.Get("Automatic", "4c2a3993c15d"));
        language.SelectedIndex=0;
        language.Enabled=languages.Enabled=!AiPreferences.Load().LocalDisabled;
        ocrBar.Controls.AddRange([languages,language,read,readArea,identifier,analyze,colours,caption]);
        caption.Click+=async (_,_)=>{
            if(source==null || OfflineTestGuard.IsSealed || active!=null)return;
            var original=source;
            var progress=new Progress<string>(line=>{if(!IsDisposed && active!=null)status.Text=line;});
            await Work(ct=>{
                using var bitmap=BitmapFrom(original);
                using var stream=new MemoryStream();
                bitmap.Save(stream,ImageFormat.Png);
                return LocalAiBridge.DescribeImage(stream.ToArray(),ct,progress).GetAwaiter().GetResult();
            },text=>{
                words.AccessibleName=I18n.Get("Local AI image description for control", "27c406bf97d6");
                words.Text=text;
                recognized=true;
                status.Text=I18n.Get("Image description supports · Qwen3-VL locally · Check AI information on the original.", "c089218ab565");
            });
        };
        root.Controls.Add(ocrBar,0,2);
        root.Controls.Add(tools,0,1);
        var images=new TableLayoutPanel{ColumnCount=2,RowCount=1,Dock=DockStyle.Fill};
        images.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));images.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        images.Controls.Add(left,0,0);images.Controls.Add(right,1,0);
        root.Controls.Add(images,0,3);
        root.Controls.Add(status,0,4);
        root.Controls.Add(words,0,5);
        var close=new Button{AutoSize=true,Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel};
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        var support=new Button{Text=I18n.Get("AI functions …", "97b764bb4588"),AutoSize=true};
        var shield=new CheckBox{Text=I18n.Get("Hide windows while recording", "15a41c88a748"),AutoSize=true,AccessibleDescription=I18n.Get("Limits the recording of this window and its image and text dialogs for supported Windows recordings.", "ece906dfbe59")};
        var click=new Button{Text="Click to Do …",AutoSize=true,Enabled=!OfflineTestGuard.IsSealed && !AiPreferences.Load().OnlineDisabled,AccessibleDescription=I18n.Get("Opens the Windows screen analysis after confirmation.", "a9babdcd6f7c")};
        choose.Name="visionSource";mode.Name="visionMode";frame.Name="visionStill";
        enhance.Name="visionEnhance";cutout.Name="visionCutout";similar.Name="visionCompare";
        read.Name="visionOcr";words.Name="visionOutput";save.Name="visionSave";stop.Name="visionCancel";
        support.Name="showAi";
        DesktopAccess.Identify(shield,"visionPrivacy",I18n.Get("Hide windows while recording", "15a41c88a748"));
        DesktopAccess.Identify(click,"clickToDo","Click to Do");
        actions.Controls.AddRange([support,shield,click,close]);
        support.Click+=(_,_)=>{using var capabilities=new WindowsAiWindow();capabilities.ShowDialog(this);};
        bool adjusting=false;
        shield.CheckedChanged+=(_,_)=>{
            if(adjusting)return;
            if(WindowsImageOptions.TryShield(this,shield.Checked))
                status.Text=shield.Checked?I18n.Get("This window is hidden in supported shots, and other windows remain visible.", "597d6c8bea07"):I18n.Get("Hide out during recordings.", "eda45bce55c6");
            else
            {
                adjusting=true;shield.Checked=!shield.Checked;adjusting=false;
                status.Text=I18n.Get("Windows could not confirm the change in recording protection.", "6ab32e4c0ab0");
            }
            click.Enabled=!shield.Checked && !OfflineTestGuard.IsSealed && !AiPreferences.Load().OnlineDisabled;
        };
        HandleCreated+=(_,_)=>{
            if(shield.Checked && !WindowsImageOptions.TryShield(this,true)){
                adjusting=true;shield.Checked=false;adjusting=false;
                status.Text=I18n.Get("Window protection not confirmed after rebuild.", "c150a9dfb08f");
            }
        };
        click.Click+=(_,_)=>status.Text=WindowsImageOptions.OfferClickToDo(this);
        root.Controls.Add(actions,0,6);
        CancelButton=close;
        DesktopAccess.Status(status,"visionStatus",I18n.Get("Image processing", "ee588e74c30f"));
        DesktopAccess.Dialog(this,root,new Size(960,675),fileBar,tools,ocrBar,words,actions);
        status.Text=I18n.Get("On the left, on the right, the preview. Every action uses the original.", "c5b9f7c1f0da");
        choose.Click+=async (_,_)=>{
            using var dialog=new OpenFileDialog{Filter="Images and videos|*.png;*.bmp;*.jpg;*.jpeg;*.mp4;*.avi;*.mkv;*.mov;*.m4v;*.webm;*.wmv"};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            seconds.Value=0;
            await SelectFile(dialog.FileName);
        };
        frame.Click+=async (_,_)=>{if(film!=null)await SelectFile(film);};
        stop.Click+=(_,_)=>active?.Cancel();
        enhance.Click+=async (_,_)=>{
            if(source==null)return;
            var original=source;
            string backend=new[]{"cpu","winml","directx","auto"}[mode.SelectedIndex];
            SetImage(right,null);
            var progress=new Progress<string>(line=>{if(!IsDisposed && active!=null)status.Text=line;});
            await Work(ct=>backend is "auto" or "directx"
                ? JarvisGpu.Run(new("image-enhance"),progress,
                    t=>Task.Run(()=>LocalVision.Enhance(original,backend,t),t),ct).GetAwaiter().GetResult()
                : LocalVision.Enhance(original,backend,ct),result=>{
                SetImage(right,BitmapFrom(result.Frame));
                string name=result.Backend switch{"winml"=>"Windows ML · CPU","directx"=>"Windows ML · "+ComputeWindow.AdapterText(result.Adapter),_=>"CPU · intern"};
                status.Text=$"{name} · {original.Width} × {original.Height} → {result.Frame.Width} × {result.Frame.Height} Pixel. {result.Notice}";
                right.AccessibleDescription=status.Text;
            });
        };
        cutout.Click+=async (_,_)=>{
            if(source==null)return;
            var original=source;
            SetImage(right,null);
            await Work(ct=>LocalForeground.Separate(original,24,ct),result=>{
                SetImage(right,BitmapFrom(result));
                status.Text=I18n.Get("Same colored areas on the edge were previewed transparently.", "c0c0c59d08ae");
                right.AccessibleDescription=status.Text;
            });
        };
        region.Click+=async (_,_)=>{
            if(source==null || AiPreferences.Load().LocalDisabled)return;
            var original=source;
            using var dialog=new PictureAreaWindow(original);
            if(WindowsImageOptions.ShowChild(this,dialog)!=DialogResult.OK)return;
            var area=dialog.Area;string operation=dialog.Operation;int tolerance=dialog.Tolerance;
            SetImage(right,null);
            await Work(ct=>PictureArea.Apply(original,area,operation,tolerance,ct),result=>{
                SetImage(right,BitmapFrom(result));
                status.Text=operation switch{
                    "cover"=>I18n.Get("Preview with black area. Check the saved copy before sharing.", "635821ed8965"),
                    "isolate"=>I18n.Get("The colored area is taken over from the center of the frame.", "2c295adc4a43"),
                    _=>$"{I18n.Get("A detail with", "f4881dcd8b36")} {result.Width} × {result.Height} {I18n.Get("Pixels. The original is preserved.", "f81e27fa80bc")}"
                };
                right.AccessibleDescription=status.Text;
            });
        };
        similar.Click+=async (_,_)=>{
            if(source==null)return;
            using var dialog=new OpenFileDialog{Title=I18n.Get("Select up to 32 comparison images", "7f0e541dcc2e"),Filter="Images|*.png;*.bmp;*.jpg;*.jpeg",Multiselect=true};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            var original=source;
            var selection=dialog.FileNames;
            await Work(ct=>ImageComparison.Rank(original,selection,LoadBitmap,ct),matches=>{
                recognized=false;
                words.AccessibleName=I18n.Get("Comparison of the color distribution", "6db0342a8e72");
                words.Text=I18n.Get("Color similarity does not provide evidence for identical files.", "197cdedb6985")+Environment.NewLine+
                    string.Join(Environment.NewLine,matches.Select(x=>x.ToString()));
                status.Text=$"{matches.Count(x=>x.Score.HasValue)} von {matches.Length} {I18n.Get("Compared images. F6 moves to the list.", "394bf06c315f")}";
            });
        };
        colours.Click+=async (_,_)=>{
            if(source==null)return;
            var original=source;
            await Work(_=>new ImageComparison(original).ReadColours(),text=>{
                using var reader=new ReadingWindow(text){Text=I18n.Get("Colours in the original", "b7eb0dedfad9")};
                WindowsImageOptions.ShowChild(this,reader);
                status.Text=I18n.Get("Color overview of the original with nine areas.", "385b31df3867");
            });
        };
        languages.Click+=async (_,_)=>{
            await Work(_=>LocalVision.InstalledLanguages(),tags=>{
                string? previous=language.SelectedItem as string;
                language.Items.Clear();language.Items.Add(I18n.Get("Automatic", "4c2a3993c15d"));language.Items.AddRange(tags);
                language.SelectedIndex=Math.Max(0,language.Items.IndexOf(previous??""));
                status.Text=tags.Length==0?I18n.Get("No OCR language available. Select ‘Identification ...’ for a printed number.", "3c1826e85783"):
                    $"{tags.Length} {I18n.Get("local OCR languages available. Automatically use the profile language or the first available language.", "1c991c2736a6")}";
            });
        };
        analyze.Click+=(_,_)=>{
            if(!recognized || string.IsNullOrWhiteSpace(words.Text))return;
            if(AiPreferences.Load().LocalDisabled){status.Text=I18n.Get("Local AI is deactivated.", "5f417dee1912");return;}
            using var dialog=new TextLabWindow(null,words.Text);
            WindowsImageOptions.ShowChild(this,dialog);
        };
        identifier.Click+=async (_,_)=>{
            if(source==null || active!=null || AiPreferences.Load().LocalDisabled)return;
            var original=source;
            using var pick=new PictureAreaWindow(original,true,suggestedId);
            if(WindowsImageOptions.ShowChild(this,pick)!=DialogResult.OK)return;
            var area=pick.Area;
            recognized=false;
            words.Clear();
            words.AccessibleName=I18n.Get("Checking identifier", "87446396de35");
            await Work(ct=>PrintedIdentifier.Read(PictureArea.Apply(original,area,"crop",0,ct),ct),result=>{
                words.Text=result;
                recognized=!result.Contains('?');
                status.Text=recognized?I18n.Get("Local character comparison. Compare before using with the original, especially 0 and O.", "0641f6a41003"):
                    I18n.Get("Insecure signs are marked with ?. Choose a clearer cutout.", "efaffdfaa9b3");
            });
        };
        read.Click+=async (_,_)=>await RecognizeText(false);
        readArea.Click+=async (_,_)=>await RecognizeText(true);
        save.Click+=(_,_)=>{
            if(right.Image==null)return;
            using var dialog=new SaveFileDialog{Filter="PNG|*.png",FileName="Vorschau.png",DefaultExt="png"};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            try{WriteCopy(right.Image,dialog.FileName);status.Text=I18n.Get("New PNG file saved.", "786f9d9f8605");}
            catch(Exception e){status.Text=I18n.Display(e.Message);}
        };
        if(video!=null)
        {
            seconds.Value=Math.Clamp(positionMs/1000m,0,seconds.Maximum);
            Shown+=async (_,_)=>await SelectFile(video);
        }
        FormClosing+=(_,_)=>active?.Cancel();
    }

    private async Task RecognizeText(bool selection)
    {
        if(source is not {} original || active!=null)return;
        if(AiPreferences.Load().LocalDisabled){status.Text=I18n.Get("Local AI is deactivated.", "5f417dee1912");return;}
        PixelBox? area=null;
        if(selection)
        {
            using var picker=PictureAreaWindow.ForText(original);
            if(WindowsImageOptions.ShowChild(this,picker)!=DialogResult.OK)return;
            area=picker.Area;
        }
        string tag=language.SelectedIndex<=0?"":language.Text;
        recognized=false;
        words.Clear();
        words.AccessibleName=area==null?I18n.Get("Recognized text of the original", "c1619f06a394"):I18n.Get("Recognized text of the marked area", "6f56f010a5d0");
        await Work(ct=>{
            AiPreferences.RequireLocal();
            var input=area==null?original:PictureArea.Apply(original,area,"crop",0,ct);
            ct.ThrowIfCancellationRequested();
            return LocalVision.Recognize(input,tag);
        },text=>{
            recognized=!string.IsNullOrWhiteSpace(text);
            words.Text=text;
            string part=area==null?"Original":$"Section {area.Width} × {area.Height} Pixel";
            status.Text=recognized?
                $"{I18n.Get("Windows Text Recognition ·", "10af2ba4721e")} {part} · {text.Length} {I18n.Get("With F6 to the text, then Ctrl+Shift+R to read.", "663e942c8f4d")}":
                $"{I18n.Get("No text recognized.", "23fb1e1788d7")} {part}{I18n.Get("Check language, contrast and image section.", "4edd986e3f27")}";
        });
    }

    internal void Example(string operation)
    {
        AiPreferences.RequireLocal();
        Text=I18n.Get("Image and text · Example", "dbe6ecccd8b3");
        // Data is created in memory. Opening a sample never starts capture, OCR or a device probe.
        Controls.Find("showAi",true).Single().Enabled=false;
        using var bitmap=new Bitmap(460,240,PixelFormat.Format32bppArgb);
        using(var g=Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            using var dark=new SolidBrush(Color.FromArgb(25,41,63));
            using var accent=new SolidBrush(Color.FromArgb(26,200,167));
            using var heading=new Font("Segoe UI",17,FontStyle.Bold,GraphicsUnit.Pixel);
            using var number=new Font("Segoe UI",52,FontStyle.Bold,GraphicsUnit.Pixel);
            g.FillRectangle(dark,24,24,412,192);
            g.FillRectangle(accent,24,24,9,192);
            g.DrawString(I18n.Get("TRADE NUMBER", "e88fd03db9dc"),heading,accent,62,61);
            g.DrawString("MT-2048",number,Brushes.White,58,92);
        }
        source=FromBitmap(bitmap);
        suggestedId=new PixelBox(46,90,380,85);
        SetImage(left,BitmapFrom(source));
        left.AccessibleName=I18n.Get("Example card with shipment number MT-2048", "00e8f80cbe2b");
        enhance.Enabled=region.Enabled=cutout.Enabled=read.Enabled=readArea.Enabled=identifier.Enabled=similar.Enabled=colours.Enabled=true;
        caption.Enabled=!OfflineTestGuard.IsSealed && !AiPreferences.Load().LocalDisabled;
        mode.SelectedIndex=operation switch{"winml"=>1,"directx"=>2,_=>0};
        Control target=operation switch{
            "shield"=>Controls.Find("visionPrivacy",true).Single(),
            "cutout"=>cutout,
            "ocr"=>identifier,
            "sample"=>read,
            _=>enhance
        };
        status.Text=operation switch{
            "shield"=>I18n.Get("The spacebar will deliberately turn the window guard on or off, while other windows remain visible.", "f89a2d62f7b3"),
            "sample"=>I18n.Get("Reading a single map locally or confirming Click to Do separately, the Windows call can include the entire screen.", "c038f71b81a7"),
            "cutout"=>I18n.Get("“Remove” removes the white border of the card in the preview.", "c51e39b637dc"),
            "ocr"=>I18n.Get("“Identification ...” reads the number without a language pack. “Recognize text” reads the original. “Text area ...” reads an excerpt with Windows OCR.", "291f8b8f635c"),
            _=>(I18n.Get("“2x increase” counts with", "b6029a4340f5") + " ")+mode.Text+I18n.Get("The result appears on the right.", "a35c14653e2e")
        };
        Shown+=(_,_)=>target.Select();
    }

    private async Task SelectFile(string file)
    {
        bool image=Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".jpeg" or ".bmp" or ".png";
        int ms=decimal.ToInt32(seconds.Value*1000m);
        film=image?null:file;
        suggestedId=null;
        recognized=false;
        left.AccessibleName="Original";
        words.AccessibleName=I18n.Get("Recognised text", "93fc76954c71");
        source=null;
        SetImage(left,null);SetImage(right,null);words.Clear();
        await Work(_=>image?LoadBitmap(file):LocalVision.ReadStill(file,ms),picture=>{
            SetImage(left,BitmapFrom(picture));
            source=picture;
            status.Text=$"{(image?I18n.Get("Picture", "375e84034b8f"):I18n.Get("Single image", "c668d9eaa53c"))} · {picture.Width} × {picture.Height} Pixel.";
            string description=AiPreferences.Load().LocalDisabled?I18n.Get("Local AI is deactivated.", "5f417dee1912"):new ImageComparison(picture).Description;
            status.Text+=$" {description}.";
            left.AccessibleDescription=status.Text;
        },localAnalysis:false);
    }

    private async Task Work<T>(Func<CancellationToken,T> operation,Action<T> display,bool localAnalysis=true)
    {
        if(active!=null)return;
        using var cts=new CancellationTokenSource();
        active=cts;
        // Assign a destination before disabling the invoking control. If the user
        // moves away from Cancel during a long operation, respect that later choice.
        Control? origin=DesktopAccess.Descendants(this).FirstOrDefault(c=>c.Focused);
        bool reading=origin==read || origin==readArea || origin==identifier;
        stop.Enabled=true;
        bool moved=origin!=null && (reading || origin==languages || origin==enhance || origin==colours ||
            origin==cutout || origin==region || origin==frame || origin==choose) && stop.Focus();
        identifier.Enabled=colours.Enabled=motion.Enabled=languages.Enabled=language.Enabled=analyze.Enabled=false;
        caption.Enabled=false;
        choose.Enabled=enhance.Enabled=region.Enabled=cutout.Enabled=similar.Enabled=frame.Enabled=read.Enabled=readArea.Enabled=save.Enabled=seconds.Enabled=mode.Enabled=false;
        status.Text=I18n.Get("Local processing is ongoing …", "5792882fbe4d");
        try
        {
            T value=await Task.Run(()=>operation(cts.Token),cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(localAnalysis)AiPreferences.RequireLocal();
            if(!IsDisposed)display(value);
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("processing discontinued.", "6bb603453fb4");}
        catch(Exception e){if(!IsDisposed)status.Text=e is FormatException or NotSupportedException or InvalidDataException
                ?e.Message:I18n.Get("The media or Windows component could not load.", "9e655bfb3f70");}
        finally
        {
            active=null;
            if(!IsDisposed)
            {
                choose.Enabled=mode.Enabled=true;
                frame.Enabled=seconds.Enabled=film!=null;
                enhance.Enabled=region.Enabled=cutout.Enabled=read.Enabled=readArea.Enabled=identifier.Enabled=similar.Enabled=colours.Enabled=source!=null && !AiPreferences.Load().LocalDisabled;
                languages.Enabled=language.Enabled=!AiPreferences.Load().LocalDisabled;
                caption.Enabled=source!=null && language.Enabled && !OfflineTestGuard.IsSealed;
                analyze.Enabled=recognized && language.Enabled;
                motion.Enabled=film!=null && language.Enabled;
                save.Enabled=right.Image!=null;
                if(moved && stop.Focused)
                {
                    if(reading && words.TextLength!=0 && !cts.IsCancellationRequested && language.Enabled)
                    {
                        words.Select(0,0);
                        words.Focus();
                        words.ScrollToCaret();
                    }
                    else if(origin is { CanFocus:true })origin.Focus();
                    else choose.Focus();
                }
                stop.Enabled=false;
            }
        }
    }

    internal static void WriteCopy(Image image,string file)
    {
        using var encoded=new MemoryStream();
        image.Save(encoded,ImageFormat.Png);
        encoded.Position=0;
        LocalVision.SaveCopy(encoded,file);
    }
    private static VisionFrame LoadBitmap(string file)
    {
        using var stream=LocalVision.OpenImage(file);
        using var picture=Image.FromStream(stream,false,false);
        LocalVision.ValidateSize(picture.Width,picture.Height);
        using var source=new Bitmap(picture.Width,picture.Height,PixelFormat.Format32bppArgb);
        using(var canvas=Graphics.FromImage(source))canvas.DrawImageUnscaled(picture,0,0);
        return FromBitmap(source);
    }
    internal static VisionFrame FromBitmap(Bitmap source)
    {
        var data=source.LockBits(new Rectangle(0,0,source.Width,source.Height),ImageLockMode.ReadOnly,source.PixelFormat);
        try
        {
            var pixels=new byte[source.Width*source.Height*4];
            for(int y=0;y<source.Height;y++)Marshal.Copy(data.Scan0+y*data.Stride,pixels,y*source.Width*4,source.Width*4);
            return new(source.Width,source.Height,pixels);
        }
        finally{source.UnlockBits(data);}
    }

    internal static Bitmap BitmapFrom(VisionFrame frame)
    {
        var result=new Bitmap(frame.Width,frame.Height,PixelFormat.Format32bppArgb);
        try
        {
            var data=result.LockBits(new Rectangle(0,0,result.Width,result.Height),ImageLockMode.WriteOnly,result.PixelFormat);
            try
            {
                for(int y=0;y<result.Height;y++)Marshal.Copy(frame.Bgra,y*result.Width*4,data.Scan0+y*data.Stride,result.Width*4);
            }
            finally{result.UnlockBits(data);}
            return result;
        }
        catch{result.Dispose();throw;}
    }
    private static void SetImage(PictureBox box,Image? replacement)
    {
        var old=box.Image;box.Image=replacement;old?.Dispose();
        box.AccessibleDescription=null;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && !IsDisposed)
        {
            active?.Cancel();
            SetImage(left,null);
            SetImage(right,null);
        }
        base.Dispose(disposing);
    }
}
