using MultiTunnelDL.Core;

internal sealed class LibraryReaderWindow : Form
{
    private readonly Engine engine;
    private readonly string id,profile;
    private readonly int? requestedPage;
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? pageWork;
    private LibraryReader? document;
    private readonly Panel stage=new(){Dock=DockStyle.Fill};
    private readonly ReaderLayoutControl layout=new(){Visible=false};
    private ReaderLayoutPage? activeLayout;
    private readonly Panel images=new(){Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.Black};
    private readonly PictureBox picture=new(){SizeMode=PictureBoxSizeMode.Zoom,AccessibleName=I18n.Get("Image page of the document", "359973a571ca")};
    private readonly TextBox text=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
        WordWrap=true,AccessibleName="Dokumenttext"};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=36,AutoEllipsis=true,UseMnemonic=false,
        TextAlign=ContentAlignment.MiddleLeft};
    private readonly NumericUpDown number=new(){Minimum=1,Maximum=1,Width=90,AccessibleName=I18n.Get("Page or chapter number", "72c6349fbcad")};
    private readonly NumericUpDown zoom=new(){Minimum=50,Maximum=250,Increment=10,Value=100,Width=88,AccessibleName=I18n.Get("Increase in percentage", "95987b8a4e41")};
    private readonly CheckBox reverse=new(){Text=I18n.Get("To the left, to the right", "76dcfae3ec9f"),AccessibleName=I18n.Get("Reading direction to the right and left", "6406cc3c9c5f"),AutoSize=true};
    private readonly CheckBox fit=new(){Text=I18n.Get("Adapting to windows", "7e0783764140"),Checked=true,AutoSize=true};
    private readonly System.Windows.Forms.Timer saveTimer=new(){Interval=600};
    private readonly System.Windows.Forms.Timer guard=new(){Interval=500};
    private Button previous=null!,next=null!,enhance=null!,readImage=null!,layoutMode=null!;
    private Bitmap? original,improved;
    private Font? readerFont;
    private int page,generation;
    private bool binding,showImproved,closing;
    private bool loadedPage;

    internal LibraryReaderWindow(Engine engine,string id,string title,bool manga,int? requestedPage=null)
    {
        this.engine=engine;this.id=id;this.requestedPage=requestedPage;profile=Storage.Root;
        ServicesWindow.Style(this,title,new Size(940,730));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(420,390);MaximizeBox=true;KeyPreview=true;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(5)};
        Button Add(string name,Action action)
        {
            var button=MainWindow.Button(name);
            button.Click+=(_,_)=>action();bar.Controls.Add(button);return button;
        }
        previous=Add(I18n.Get("Previous", "f8a752613ad3"),()=>ChangePage(-1));
        next=Add(I18n.Get("Next", "5b5def32655b"),()=>ChangePage(1));
        Add(I18n.Get("Content …", "81975838acc0"),ShowContents);
        layoutMode=Add(I18n.Get("Text view", "8d9f962431f0"),ToggleLayout);layoutMode.Visible=false;
        bar.Controls.AddRange([number,new Label{Text="Zoom (%)",AutoSize=true,Padding=new Padding(0,9,0,0)},zoom,fit,reverse]);
        enhance=Add(I18n.Get("Improve the image", "ef2e6c3fa813"),()=>_ = Improve());
        readImage=Add(I18n.Get("Recognize the picture text …", "c0047595b7e8"),()=>_=ReadImage());
        var close=Add(I18n.Get("Close", "b808f6e97075"),Close);CancelButton=close;
        images.Controls.Add(picture);
        stage.Controls.AddRange([images,text,layout]);Controls.AddRange([stage,status,bar]);
        DesktopAccess.Status(status,"readerStatus",I18n.Get("Reading position and reader status", "eef15aeda836"));
        reverse.Checked=manga;
        number.ValueChanged+=(_,_)=>{if(!binding && document!=null)_=LoadPage((int)number.Value-1);};
        zoom.ValueChanged+=(_,_)=>{if(!binding)ApplyZoom();};
        fit.CheckedChanged+=(_,_)=>{FitPicture();layout.SetZoom((int)zoom.Value,fit.Checked);};
        reverse.CheckedChanged+=(_,_)=>{if(!binding)ScheduleSave();};
        images.SizeChanged+=(_,_)=>FitPicture();
        saveTimer.Tick+=(_,_)=>{saveTimer.Stop();SavePosition();};
        guard.Tick+=(_,_)=>{if(LocalSessionGuard.Covered)Close();};
        KeyDown+=(_,e)=>
        {
            int delta=e.KeyData switch
            {
                Keys.PageDown=>1,Keys.PageUp=>-1,
                Keys.Right when picture.Visible=>reverse.Checked?-1:1,
                Keys.Left when picture.Visible=>reverse.Checked?1:-1,_=>0
            };
            if(delta!=0){ChangePage(delta);e.SuppressKeyPress=true;}
            else if(e.KeyData==(Keys.Control|Keys.Home)){_ = LoadPage(0);e.SuppressKeyPress=true;}
            else if(e.KeyData==(Keys.Control|Keys.End) && document!=null){_=LoadPage(document.Count-1);e.SuppressKeyPress=true;}
            else if(e.KeyCode==Keys.F8 && enhance.Enabled){_=Improve();e.SuppressKeyPress=true;}
            else if(e.KeyData==Keys.F1){KeyboardCommands.Help(this,"reader");e.SuppressKeyPress=true;}
        };
        previous.Enabled=next.Enabled=enhance.Enabled=readImage.Enabled=false;
        text.Visible=images.Visible=layout.Visible=false;status.Text=I18n.Get("Document is opened …", "b5945f14109c");
        Shown+=async (_,_)=>await Open(manga);
        FormClosed+=(_,_)=>Finish();
        guard.Start();
    }
    private async Task Open(bool manga)
    {
        try
        {
            var token=lifetime.Token;
            var opened=await Task.Run(()=>engine.OpenLibraryReader(id,token),token);
            if(closing || token.IsCancellationRequested){opened.Dispose();return;}
            document=opened;
            var saved=TheaterCatalog.ReaderPosition(id,opened,manga);
            binding=true;
            try
            {
                number.Maximum=opened.Count;zoom.Value=saved.Zoom;
                reverse.Checked=saved.Reverse;
            }
            finally{binding=false;}
            await LoadPage(requestedPage??saved.Position);
        }
        catch(Exception failure) when(failure is not OutOfMemoryException)
        {
            if(!closing)status.Text=failure switch
            {
                OperationCanceledException=>I18n.Get("Opening is ended.", "f8a52b90ad45"),
                ArchivePasswordException=>I18n.Get("The comic archive requires a password, and the archive function allows it to be opened.", "cfade9148590"),
                _=>I18n.Get("This document could not be opened in the internal reader.", "4390f7247762")
            };
        }
    }
    private void ChangePage(int step)
    {
        if(document==null)return;
        int target=Math.Clamp(page+step,0,document.Count-1);
        if(target!=page)_=LoadPage(target);
    }
    private async Task LoadPage(int target)
    {
        if(document==null || closing || target<0 || target>=document.Count)return;
        var book=document;
        int revision=++generation;
        pageWork?.Cancel();pageWork?.Dispose();
        pageWork=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token=pageWork.Token;
        loadedPage=false;page=target;previous.Enabled=target>0;next.Enabled=target<book.Count-1;
        binding=true;
        try{number.Value=target+1;}finally{binding=false;}
        enhance.Enabled=readImage.Enabled=false;
        status.Text=$"{I18n.Get("Loading", "dfe149f6951e")} {target+1} von {book.Count} …";
        Bitmap? bitmap=null;Dictionary<string,Bitmap>? assets=null;ReaderEmbeddedFontData[] fontAssets=[];
        try
        {
            var item=await Task.Run(()=>book.Text(target,token),token);
            var pageLayout=book.Layout(target);
            if(pageLayout!=null)
            {
                assets=await Task.Run(()=>LayoutImages(book,target,pageLayout,token),token);
                fontAssets=await Task.Run(()=>LayoutFonts(book,target,pageLayout,token),token);
            }
            if(item.Image)
            {
                bitmap=await Task.Run(()=>{
                    if(book.Format=="PDF")return VisionWindow.BitmapFrom(book.PdfImage(target,token));
                    byte[] data=book.Image(target,token);
                    using var input=new MemoryStream(data,false);
                    using var decoded=Image.FromStream(input,false,true);
                    return Artwork.Fit(decoded,4096,4096);
                },token);
            }
            if(closing || token.IsCancellationRequested || revision!=generation)return;
            ClearPictures();layout.ClearPage();layout.Visible=false;activeLayout=pageLayout;layoutMode.Visible=pageLayout!=null;layoutMode.Text=I18n.Get("Text view", "8d9f962431f0");
            if(pageLayout!=null)
            {
                var owned=assets!;assets=null;layout.LoadLayout(pageLayout,owned,fontAssets,OpenLayoutMedia);
                text.Text=item.Text??"";text.Visible=false;images.Visible=false;layout.Visible=true;layout.BringToFront();
                layout.SetZoom((int)zoom.Value,fit.Checked);
            }
            else if(bitmap!=null)
            {
                original=bitmap;bitmap=null;picture.Image=original;
                text.Clear();text.Visible=false;images.Visible=true;images.BringToFront();FitPicture();
                enhance.Enabled=!AiPreferences.Load().LocalDisabled;
                readImage.Enabled=enhance.Enabled;
            }
            else
            {
                images.Visible=false;text.Text=item.Text??"";text.Visible=true;text.BringToFront();
                ApplyZoom();text.SelectionStart=0;text.ScrollToCaret();
            }
            loadedPage=true;
            status.Text=$"{item.Title} · {page+1} / {book.Count}";
            ScheduleSave();
        }
        catch(Exception)
        {
            if(!closing && revision==generation && !token.IsCancellationRequested)
            {
                status.Text=I18n.Get("This page could not be read. Select other page.", "54c5a9dadee8");
                ClearPictures();layout.ClearPage();activeLayout=null;layoutMode.Visible=false;layout.Visible=false;text.Clear();images.Visible=false;text.Visible=false;
            }
        }
        finally{bitmap?.Dispose();if(assets!=null)foreach(var asset in assets.Values)asset.Dispose();}
    }
    private static ReaderEmbeddedFontData[] LayoutFonts(LibraryReader book,int page,ReaderLayoutPage layout,CancellationToken token)
    {
        var result=new List<ReaderEmbeddedFontData>();long bytes=0;
        foreach(var face in (layout.Fonts??[]).Take(32))
        {
            token.ThrowIfCancellationRequested();
            if(face.Resource.Bytes>32*1024*1024-bytes)continue;
            try
            {
                var font=book.LayoutFont(page,face,token);
                if(bytes+font.Bytes.Length<=32*1024*1024){result.Add(font);bytes+=font.Bytes.Length;}
            }
            catch(Exception error) when(error is FormatException or IOException or ArgumentException or NotSupportedException){}
        }
        return result.ToArray();
    }
    private static Dictionary<string,Bitmap> LayoutImages(LibraryReader book,int page,ReaderLayoutPage layout,CancellationToken token)
    {
        var result=new Dictionary<string,Bitmap>(StringComparer.Ordinal);
        long pixels=0;
        try
        {
            foreach(var resource in layout.Blocks.Select(block=>block.Resource).OfType<ReaderLayoutResource>()
                .Where(resource=>resource.Kind=="image").DistinctBy(resource=>resource.Id).Take(128))
            {
                token.ThrowIfCancellationRequested();
                if(pixels>=32_000_000)break;
                Bitmap? bitmap=null;
                try
                {
                    byte[] bytes=book.LayoutImage(page,resource.Id,token);
                    if(resource.Format=="webp")bitmap=VisionWindow.BitmapFrom(LocalVision.DecodeLocalImage(bytes));
                    else
                    {
                        using var input=new MemoryStream(bytes,false);
                        using var decoded=Image.FromStream(input,false,true);
                        bitmap=Artwork.Fit(decoded,2048,2048);
                    }
                    long area=(long)bitmap.Width*bitmap.Height;
                    if(area>32_000_000-pixels)continue;
                    result.Add(resource.Id,bitmap);pixels+=area;bitmap=null;
                }
                catch(Exception error)when(error is IOException or ArgumentException or FormatException or NotSupportedException){}
                finally{bitmap?.Dispose();}
            }
            return result;
        }
        catch{foreach(var item in result.Values)item.Dispose();throw;}
    }
    private void ToggleLayout()
    {
        if(activeLayout==null||!loadedPage)return;
        bool plain=layout.Visible;layout.Visible=!plain;text.Visible=plain;
        layoutMode.Text=plain?I18n.Get("Layout view", "f27700a1f586"):I18n.Get("Text view", "8d9f962431f0");
        if(plain){text.BringToFront();ApplyZoom();text.Focus();}
        else{layout.BringToFront();layout.SetZoom((int)zoom.Value,fit.Checked);layout.Focus();}
    }
    private void OpenLayoutMedia(ReaderLayoutResource resource)
    {
        if(document==null||closing||!loadedPage||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        ReaderLayoutPlayback.Show(this,document,page,resource,lifetime.Token);
    }
    private void ApplyZoom()
    {
        if(text.Visible)
        {
            var font=new Font(Font.FontFamily,Math.Clamp(Font.Size*(float)zoom.Value/100,6,36));
            text.Font=font;readerFont?.Dispose();readerFont=font;
        }
        FitPicture();layout.SetZoom((int)zoom.Value,fit.Checked);ScheduleSave();
    }
    private void FitPicture()
    {
        if(picture.Image is not {} image || !images.Visible)return;
        double scale=fit.Checked?Math.Min((double)Math.Max(1,images.ClientSize.Width-20)/image.Width,
            (double)Math.Max(1,images.ClientSize.Height-20)/image.Height):1;
        scale*=((double)zoom.Value/100);
        picture.Size=new Size((int)Math.Clamp(image.Width*scale,1,12000),(int)Math.Clamp(image.Height*scale,1,12000));
        picture.Location=new Point(Math.Max(0,(images.ClientSize.Width-picture.Width)/2),Math.Max(0,(images.ClientSize.Height-picture.Height)/2));
    }
    private async Task Improve()
    {
        if(original==null || !loadedPage || closing)return;
        if(improved!=null)
        {
            showImproved=!showImproved;picture.Image=showImproved?improved:original;
            enhance.Text=showImproved?"✨ Original":I18n.Get("Improve the image", "ef2e6c3fa813");FitPicture();return;
        }
        int revision=generation;
        var token=pageWork?.Token??lifetime.Token;
        enhance.Enabled=false;
        Bitmap? result=null;
        try
        {
            var value=await Artwork.Enlarge(original,"auto",token);
            result=value.Image;
            if(closing || token.IsCancellationRequested || revision!=generation)return;
            improved=result;result=null;showImproved=true;picture.Image=improved;
            enhance.Text="✨ Original";FitPicture();status.Text=$"{I18n.Get("Side", "e45a825b2f9a")} {page+1} · {value.Detail}";
        }
        catch(Exception error) when(error is IOException or FormatException or ArgumentException or OperationCanceledException or InvalidOperationException)
        {if(!closing && revision==generation && !token.IsCancellationRequested)status.Text=I18n.Get("The original image remains visible.", "9bed98e8005f");}
        finally
        {
            result?.Dispose();
            if(!closing && revision==generation)enhance.Enabled=original!=null && !AiPreferences.Load().LocalDisabled;
        }
    }
    private void ClearPictures()
    {
        picture.Image=null;original?.Dispose();improved?.Dispose();original=improved=null;
        showImproved=false;enhance.Text=I18n.Get("Improve the image", "ef2e6c3fa813");
    }
    private async Task ReadImage()
    {
        if(document==null || original==null || !loadedPage || closing)return;
        int revision=generation,selectedPage=page;
        var book=document;
        readImage.Enabled=false;
        try
        {
            using var options=new Form();
            ServicesWindow.Style(options,I18n.Get("Language of text recognition", "415ad020bb05"),new Size(425,168));
            var languages=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("OCR language", "f304cd21b994")};
            languages.Items.Add(I18n.Get("Automatic", "4c2a3993c15d"));
            try{languages.Items.AddRange(LocalVision.InstalledLanguages().Cast<object>().ToArray());}
            catch(Exception failure) when(failure is IOException or FormatException or NotSupportedException){}
            languages.SelectedIndex=0;
            var start=MainWindow.Button(I18n.Get("Recognising text", "258f8bc49d9a"),true);start.DialogResult=DialogResult.OK;start.Dock=DockStyle.Bottom;
            options.AcceptButton=start;options.Controls.AddRange([languages,start]);
            if(options.ShowDialog(this)!=DialogResult.OK)return;
            string language=languages.SelectedIndex==0?"":languages.Text;
            var token=pageWork?.Token??lifetime.Token;
            status.Text=I18n.Get("Local text recognition …", "b2803f491854");
            string recognized=await Task.Run(()=>
            {
                var frame=book.Format=="PDF"?book.PdfImage(selectedPage,token):LocalVision.DecodeLocalImage(book.Image(selectedPage,token));
                token.ThrowIfCancellationRequested();
                return LocalVision.Recognize(frame,language);
            },token);
            if(closing || token.IsCancellationRequested || revision!=generation)return;
            using var result=new Form();
            ServicesWindow.Style(result,(I18n.Get("Recognized text · page", "0c3166d0dbd6") + " ")+(page+1),new Size(720,520));
            result.FormBorderStyle=FormBorderStyle.Sizable;
            var output=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                AccessibleName=I18n.Get("Locally recognized image text", "0d844f31326c"),Text=recognized};
            output.SelectionStart=0;
            var done=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));done.Dock=DockStyle.Bottom;done.DialogResult=DialogResult.Cancel;
            result.CancelButton=done;result.Controls.AddRange([output,done]);result.ShowDialog(this);
            status.Text=$"{I18n.Get("Side", "e45a825b2f9a")} {page+1} · {book.Count} {I18n.Get("Sides", "d79c018994ca")}";
        }
        catch(Exception failure) when(failure is not OutOfMemoryException)
        {if(!closing && generation==revision)status.Text=I18n.Get("Local text recognition is not available for this page.", "96a7a4a024f0");}
        finally{if(!closing && generation==revision)readImage.Enabled=original!=null && !AiPreferences.Load().LocalDisabled;}
    }
    private void ShowContents()
    {
        if(document==null)return;
        using var list=new Form();
        ServicesWindow.Style(list,I18n.Get("Content", "3cc46559245d"),new Size(540,490));
        list.FormBorderStyle=FormBorderStyle.Sizable;
        var choices=new ListBox{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Chapters and pages", "b4f7a6441cac"),DisplayMember=nameof(LibraryReaderPage.Title)};
        choices.Items.AddRange(document.Pages(0,document.Count).Cast<object>().ToArray());choices.SelectedIndex=page;
        var pick=MainWindow.Button(I18n.Get("Open", "bc385a30b537"),true);pick.DialogResult=DialogResult.OK;pick.Dock=DockStyle.Bottom;
        choices.DoubleClick+=(_,_)=>{if(choices.SelectedIndex>=0)list.DialogResult=DialogResult.OK;};
        list.AcceptButton=pick;list.Controls.AddRange([choices,pick]);
        if(list.ShowDialog(this)==DialogResult.OK && choices.SelectedItem is LibraryReaderPage selected)_=LoadPage(selected.Index);
    }
    private void ScheduleSave()
    {
        if(!loadedPage || closing)return;
        saveTimer.Stop();saveTimer.Start();
    }
    private void SavePosition()
    {
        if(document==null || !loadedPage || LocalSessionGuard.Covered)return;
        try{engine.SaveLibraryReaderProgress(profile,id,document,page,(int)zoom.Value,reverse.Checked);}
        catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException)
        {if(!closing)status.Text=I18n.Get("It was not possible to store the reading position.", "7672ef9530a1");}
    }
    private void Finish()
    {
        if(closing)return;
        closing=true;guard.Stop();saveTimer.Stop();SavePosition();
        lifetime.Cancel();pageWork?.Cancel();pageWork?.Dispose();
        ClearPictures();layout.ClearPage();readerFont?.Dispose();
        guard.Dispose();saveTimer.Dispose();
        var book=document;document=null;
        if(book!=null)_=Task.Run(book.Dispose);
        lifetime.Dispose();
    }
}
