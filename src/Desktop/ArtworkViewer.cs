using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MultiTunnelDL.Core;

internal static class Artwork
{
    internal static bool Supports(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp";
    internal static string? Cover(string media,bool background)
    {
        if(Supports(media))return media;
        string? folder=Path.GetDirectoryName(media);
        if(string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(media) || media.StartsWith(@"\\") || media.StartsWith("//"))return null;
        string stem=Path.Combine(folder,Path.GetFileNameWithoutExtension(media));
        string[] choices=background?[stem+"-fanart",stem+"-backdrop",Path.Combine(folder,"fanart"),Path.Combine(folder,"backdrop")]:
            [stem+"-poster",stem,Path.Combine(folder,"poster"),Path.Combine(folder,"folder"),Path.Combine(folder,"cover")];
        foreach(var label in choices)
            foreach(var ext in new[]{".jpg",".png",".jpeg",".bmp"})
                if(File.Exists(label+ext))return label+ext;
        return null;
    }

    internal static Bitmap Fit(Image source,int width,int height)
    {
        if(source.Width>16384 || source.Height>16384 || (long)source.Width*source.Height>40_000_000)
            throw new FormatException(I18n.Get("Image too big for the local display.", "6549d8c9450c"));
        var scale=Math.Min(1,Math.Min((double)width/source.Width,(double)height/source.Height));
        var copy=new Bitmap(Math.Max(1,(int)Math.Round(source.Width*scale)),Math.Max(1,(int)Math.Round(source.Height*scale)),PixelFormat.Format32bppArgb);
        try
        {
            using var g=Graphics.FromImage(copy);
            g.CompositingMode=CompositingMode.SourceCopy;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(source,new Rectangle(0,0,copy.Width,copy.Height));
            return copy;
        }
        catch{copy.Dispose();throw;}
    }

    internal static Bitmap Load(string path,int width=4096,int height=4096)
    {
        using var file=LocalVision.OpenImage(path);
        using var source=Image.FromStream(file,false,true);
        return Fit(source,width,height);
    }
    private sealed record CoverCacheRow(long Length,long Modified,EmbeddedArtwork? Artwork);
    private static readonly Dictionary<string,CoverCacheRow> EmbeddedCache=new(StringComparer.OrdinalIgnoreCase);
    private static readonly object EmbeddedGate=new();
    private static string? embeddedProfile;
    internal static Bitmap? LoadEmbedded(string path,int width,int height,CancellationToken token)
    {
        if(!MediaEmbeddedArtwork.Supports(path))return null;
        TvLibrary.Require();string profile=Storage.Root;
        string full=LocalShareFiles.ValidatePath(path);
        var file=new FileInfo(full);long length=file.Length,modified=file.LastWriteTimeUtc.Ticks;
        CoverCacheRow? cached;
        lock(EmbeddedGate)
        {
            if(embeddedProfile!=profile){EmbeddedCache.Clear();embeddedProfile=profile;}
            cached=EmbeddedCache.GetValueOrDefault(full);
            if(cached!=null && (cached.Length!=length || cached.Modified!=modified)){EmbeddedCache.Remove(full);cached=null;}
        }
        EmbeddedArtwork? art=cached==null?MediaEmbeddedArtwork.Read(full,token):cached.Artwork;
        token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
        if(cached==null)
        {
            file.Refresh();
            if(file.Length!=length || file.LastWriteTimeUtc.Ticks!=modified)return null;
            if(art==null || art.Bytes.Length<=4*1024*1024)
                lock(EmbeddedGate)
                {
                    if(embeddedProfile==profile)
                    {
                        while(EmbeddedCache.Count!=0 && (EmbeddedCache.Count>=48 ||
                            EmbeddedCache.Values.Sum(row=>(long)(row.Artwork?.Bytes.Length??0))+(art?.Bytes.Length??0)>16*1024*1024))
                            EmbeddedCache.Remove(EmbeddedCache.Keys.First());
                        EmbeddedCache[full]=new(length,modified,art);
                    }
                }
        }
        if(art==null)return null;
        using var memory=new MemoryStream(art.Bytes,false);
        using var source=Image.FromStream(memory,false,true);
        return Fit(source,width,height);
    }
    internal static Bitmap? LocalMediaPicture(string media,string? path,int width,int height,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(path!=null)
            try{return Load(path,width,height);}
            catch(Exception error)when(error is IOException or FormatException or ArgumentException or UnauthorizedAccessException){}
        try
        {
            var embedded=LoadEmbedded(media,width,height,token);
            if(embedded!=null)return embedded;
            if(Path.GetExtension(media).Equals(".pdf",StringComparison.OrdinalIgnoreCase))
            {
                using var reader=new LibraryReader(media,token);
                using var page=VisionWindow.BitmapFrom(reader.PdfImage(0,token));
                return Fit(page,width,height);
            }
        }
        catch(Exception error)when(error is IOException or FormatException or ArgumentException or UnauthorizedAccessException or InvalidOperationException){}
        return null;
    }

    internal static readonly SemaphoreSlim Gpu=new(1,1);
    internal static async Task<(Bitmap Image,string Detail)> Enlarge(Bitmap original,string mode,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        if(original.Width>4096 || original.Height>4096 || (long)original.Width*original.Height>4096L*2160)
            throw new FormatException(I18n.Get("For double magnification please select an image up to 4K.", "dfe55b14c51f"));
        // A caller may close the window while waiting for the GPU.
        using var source=original.PixelFormat==PixelFormat.Format32bppArgb?(Bitmap)original.Clone():Fit(original,original.Width,original.Height);
        await Gpu.WaitAsync(token).ConfigureAwait(false);
        (Bitmap Image,string Detail)? result=null;
        try{
            async Task<bool> Process(CancellationToken ct){
                result=await Task.Run(()=>EnlargeTiles(source,mode,ct),ct).ConfigureAwait(false);
                return true;
            }
            if(mode is "auto" or "directx")
                await JarvisGpu.Run(new("image-enhance"),null,Process,token).ConfigureAwait(false);
            else await Process(token).ConfigureAwait(false);
            return result!.Value;
        }
        catch{result?.Image.Dispose();throw;}
        finally{Gpu.Release();}
    }

    // Each output pixel depends on a 3x3 input neighbourhood. Supply a one-pixel
    // border and discard its output so edges and transparency agree across tiles.
    private static (Bitmap Image,string Detail) EnlargeTiles(Bitmap source,string mode,CancellationToken token)
    {
        var bounds=new Rectangle(0,0,source.Width,source.Height);
        var target=new Bitmap(bounds.Width*2,bounds.Height*2,PixelFormat.Format32bppArgb);
        try
        {
            var backends=new HashSet<string>();
            var data=target.LockBits(new Rectangle(Point.Empty,target.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try
            {
                for(int y=0;y<bounds.Height;y+=768)
                for(int x=0;x<bounds.Width;x+=1024)
                {
                    token.ThrowIfCancellationRequested();
                    var part=Rectangle.Intersect(bounds,new Rectangle(x,y,1024,768));
                    var area=Rectangle.Intersect(bounds,Rectangle.Inflate(part,1,1));
                    using var tile=source.Clone(area,PixelFormat.Format32bppArgb);
                    var result=LocalVision.Enhance(VisionWindow.FromBitmap(tile),mode,token);
                    backends.Add(result.Backend switch{
                        "winml"=>"Windows ML · CPU",
                        "directx"=>"Windows ML · "+ComputeWindow.AdapterText(result.Adapter),
                        _=>"CPU"
                    });
                    var frame=result.Frame;
                    int first=((y-area.Y)*frame.Width+(x-area.X))*8;
                    for(int row=0;row<part.Height*2;row++)
                        System.Runtime.InteropServices.Marshal.Copy(frame.Bgra,first+row*frame.Width*4,
                            data.Scan0+(2*y+row)*data.Stride+x*8,part.Width*8);
                }
            }
            finally{target.UnlockBits(data);}
            token.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            return (target,$"{string.Join(" / ",backends)} · {target.Width} × {target.Height}");
        }
        catch{target.Dispose();throw;}
    }
}

internal sealed class ArtworkViewer : Form
{
    private readonly PictureBox view=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.FromArgb(12,12,16),TabStop=true};
    private readonly EnhancementWand wand;
    private bool upscale,split;
    private readonly ComboBox device=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=130,AccessibleName=I18n.Get("Calculation path", "92eae6d4f33b")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,Padding=new Padding(5,7,5,4)};
    private readonly Button save=MainWindow.Button(I18n.Get("Keep a copy …", "02252a2bfd8a"));
    private readonly Bitmap original;
    private readonly bool saveOriginal;
    private Bitmap? improved;
    private string hardware="";
    private CancellationTokenSource? work;
    private int generation;

    internal ArtworkViewer(string file):this(Artwork.Load(file),Path.GetFileName(file)){}
    internal ArtworkViewer(Bitmap ownedImage,string title,bool saveOriginal=false)
    {
        original=ownedImage;this.saveOriginal=saveOriginal;
        ServicesWindow.Style(this,title,new Size(980,640));
        FormBorderStyle=FormBorderStyle.Sizable;
        WindowState=FormWindowState.Normal;MaximizeBox=true;MinimumSize=new Size(470,330);KeyPreview=true;
        var overlay=new FlowLayoutPanel{AutoSize=true,BackColor=BackColor,Dock=DockStyle.Bottom,Padding=new Padding(6)};
        wand=new EnhancementWand(view,overlay,text=>status.Text=text,async enabled=>{upscale=enabled;await Toggle();},compare=>{
            split=compare;
            status.Text=compare?I18n.Get("Left Original · right 2× · Switch+F8 ends the comparison", "bf34f5560751"):hardware;
            view.Invalidate();
        });
        view.Paint+=DrawComparison;
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Click+=(_,_)=>Close();
        device.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),"DirectX","Windows ML","CPU"]);device.SelectedIndex=0;
        var ocr=MainWindow.Button(I18n.Get("Recognize the text …", "c41e8c13aa05"));
        var gear=MainWindow.Button("⚙");gear.AccessibleName="Bildeinstellungen";
        gear.Click+=(_,_)=>wand.MenuOptions();
        overlay.Controls.AddRange([gear,device,ocr,save,close,status]);
        Controls.Add(view);Controls.Add(overlay);
        var enable=!AiPreferences.Load().LocalDisabled;
        device.Enabled=ocr.Enabled=enable;
        view.Image=original;view.AccessibleName=title;
        DesktopAccess.Status(status,"imageEnhancement",I18n.Get("Displayed image version", "3eca61f62410"));
        Original();

        device.SelectedIndexChanged+=async (_,_)=>{
            view.Image=original;improved?.Dispose();improved=null;
            if(upscale)await Toggle();
        };
        save.Click+=(_,_)=>{
            if(view.Image is not Bitmap current)return;
            using var picker=new SaveFileDialog{Filter="PNG image|*.png",DefaultExt="png",FileName=upscale?I18n.Get("Preview 2x.png", "643e0d3c3a28"):I18n.Get("Single image.png", "a764bb4cdbf4")};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            try
            {
                using var bytes=new MemoryStream();
                current.Save(bytes,ImageFormat.Png);
                LocalVision.SaveCopy(bytes,picker.FileName);
                status.Text=I18n.Get("PNG copy is stored.", "bc148aa80869");
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){status.Text=I18n.Get("Please select a new filename.", "94b1845e4f99");}
        };
        ocr.Click+=async (_,_)=>{
            if(work!=null)return;
            using var cts=work=new CancellationTokenSource();
            try
            {
                using var input=Artwork.Fit(original,1920,1080);
                var text=await Task.Run(()=>LocalVision.Recognize(VisionWindow.FromBitmap(input)),cts.Token);
                if(IsDisposed || cts.IsCancellationRequested || LocalSessionGuard.Covered)return;
                using var result=new ReadingWindow(text){Text=I18n.Get("Recognized text · original image", "e40daab479a2")};
                WindowsImageOptions.ShowChild(this,result);
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Get("No text recognition available.", "103421245867");}
            finally{if(ReferenceEquals(cts,work))work=null;}
        };
        KeyDown+=(_,e)=>{
            if(wand.HandleKey(e))return;
            if(e.KeyCode==Keys.Escape){Close();e.SuppressKeyPress=true;}
            if(e.KeyCode==Keys.F11){WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;e.SuppressKeyPress=true;}
        };
        FormClosed+=(_,_)=>{generation++;work?.Cancel();view.Image=null;original.Dispose();improved?.Dispose();};
    }

    private void DrawComparison(object? sender,PaintEventArgs args)
    {
        if(!split || improved==null || view.Image!=improved)return;
        var client=view.ClientRectangle;
        float ratio=Math.Min((float)client.Width/improved.Width,(float)client.Height/improved.Height);
        int width=(int)(improved.Width*ratio),height=(int)(improved.Height*ratio);
        if(width<2 || height<1)return;
        var rect=new Rectangle((client.Width-width)/2,(client.Height-height)/2,width,height);
        int middle=rect.Left+width/2;
        var g=args.Graphics;
        var state=g.Save();
        try
        {
            g.SetClip(new Rectangle(rect.Left,rect.Top,width/2,height),CombineMode.Intersect);
            using var background=new SolidBrush(view.BackColor);
            g.FillRectangle(background,rect);
            g.DrawImage(original,rect);
        }
        finally{g.Restore(state);}
        g.DrawLine(Pens.Black,middle-1,rect.Top,middle-1,rect.Bottom-1);
        g.DrawLine(Pens.White,middle,rect.Top,middle,rect.Bottom-1);
    }

    void Original()
    {
        split=false;view.Image=original;save.Enabled=saveOriginal;wand.UpdateState(true,false);
        status.Text=$"{I18n.Get("Original view ·", "299e8084ca04")} {original.Width} × {original.Height}";
    }
    async Task Toggle()
    {
        split=false;save.Enabled=false;
        int request=++generation;
        work?.Cancel();
        if(!upscale){Original();return;}
        wand.UpdateState(true,false,true);
        using var cts=work=new CancellationTokenSource();
        try
        {
            if(improved==null)
            {
                status.Text=I18n.Get("Create a local preview …", "ab929160b69d");
                var mode=device.SelectedIndex switch{1=>"directx",2=>"winml",3=>"cpu",_=>"auto"};
                var result=await Artwork.Enlarge(original,mode,cts.Token);
                if(request!=generation || IsDisposed || cts.IsCancellationRequested){result.Image.Dispose();return;}
                (improved,hardware)=result;
            }
            AiPreferences.RequireLocal();
            view.Image=improved;status.Text=hardware;save.Enabled=true;wand.UpdateState(true,true);
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(IsDisposed || request!=generation)return;
            upscale=false;Original();
            status.Text=ex is FormatException && (long)original.Width*original.Height>4096L*2160?
                I18n.Get("For double magnification please select an image up to 4K.", "dfe55b14c51f"):I18n.Get("The magnification is not available on this computation path.", "547d2f7e3a6b");
        }
        finally{if(ReferenceEquals(cts,work))work=null;}
    }
}
