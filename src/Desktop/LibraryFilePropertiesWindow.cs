using MultiTunnelDL.Core;

internal sealed class LibraryFilePropertiesWindow : Form
{
    private readonly Engine engine;
    private readonly string id;
    private readonly CancellationTokenSource lifetime;
    private readonly ListView details=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        Name="libraryProperties",AccessibleName=I18n.Get("File properties and tested media tracks", "9fa83869668e")};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=32,AutoEllipsis=true,UseMnemonic=false,
        Name="libraryPropertyStatus",AccessibleName=I18n.Get("File verification status", "5c17d85f8290")};
    private readonly Button hash=MainWindow.Button(I18n.Get("Calculate the checksum", "acc1272172c9"));
    private readonly Button signature=MainWindow.Button(I18n.Get("Check for signature", "15f64d406285"));
    private readonly Button refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
    private readonly Button cancel=MainWindow.Button(I18n.Get("Test to be terminated", "bcf78512bf76"));
    private CancellationTokenSource? operation;
    private LibraryFileProperties? current;

    internal LibraryFilePropertiesWindow(Engine engine,string id,CancellationToken parent)
    {
        this.engine=engine;this.id=id;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(parent);
        ServicesWindow.Style(this,"Dateieigenschaften",new Size(880,650));
        details.Columns.Add(I18n.Get("Characteristics", "f854eeb77d90"),245);details.Columns.Add(I18n.Get("Value", "7e347daa5ec7"),570);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=50,AutoScroll=true,WrapContents=false};
        var copy=MainWindow.Button(I18n.Get("Copying the choice", "338c696f0603"));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        refresh.Name="libraryPropertyRefresh";hash.Name="libraryPropertyHash";signature.Name="libraryPropertySignature";
        cancel.Name="libraryPropertyCancel";copy.Name="libraryPropertyCopy";close.Name="libraryPropertyClose";
        buttons.Controls.AddRange([refresh,hash,signature,cancel,copy,close]);
        Controls.AddRange([details,status,buttons]);
        cancel.Enabled=false;
        refresh.Click+=async(_,_)=>await Read(false,false);
        hash.Click+=async(_,_)=>await Read(true,false);
        signature.Click+=async(_,_)=>await Read(true,true);
        cancel.Click+=(_,_)=>operation?.Cancel();
        copy.Click+=(_,_)=>{
            if(details.SelectedItems.Count==0)return;
            Clipboard.SetText(string.Join(Environment.NewLine,details.SelectedItems.Cast<ListViewItem>()
                .Select(row=>row.Text+"  "+row.SubItems[1].Text)));
        };
        close.Click+=(_,_)=>Close();
        CancelButton=close;
        Shown+=async(_,_)=>await Read(false,false);
    }

    private async Task Read(bool checksum,bool verify)
    {
        if(operation!=null||lifetime.IsCancellationRequested)return;
        using var request=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation=request;
        refresh.Enabled=hash.Enabled=signature.Enabled=false;cancel.Enabled=true;
        status.Text=checksum?I18n.Get("The file is read in full …", "33d08e80215e"):I18n.Get("File properties are read …", "5553620fd491");
        try
        {
            var result=await Task.Run(()=>engine.InspectLibraryFile(new(id,true,checksum,verify),request.Token),request.Token);
            if(IsDisposed||request.IsCancellationRequested)return;
            current=result;Render(result);
            status.Text=I18n.Get("File properties updated.", "130b0858c193");
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Examination terminated.", "fb92ff6b7bd6");}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed)
            {
                details.Items.Clear();current=null;
                status.Text=error is FormatException&&!error.Message.Contains("://")?error.Message:"The file could not be checked.";
            }
        }
        finally
        {
            operation=null;
            if(!IsDisposed)
            {
                refresh.Enabled=hash.Enabled=true;signature.Enabled=current is {Package:false};cancel.Enabled=false;
            }
        }
    }

    private void Render(LibraryFileProperties data)
    {
        details.BeginUpdate();
        try
        {
            details.Items.Clear();
            void Add(string label,object? value)
            {
                if(value==null||value is string {Length:0})return;
                var text=Convert.ToString(value,System.Globalization.CultureInfo.CurrentCulture)??"";
                details.Items.Add(new ListViewItem([label,text]));
            }
            Add(I18n.Get("File name", "9b5378efc9fc"),data.Name);Add(I18n.Get("Category", "52f2a87a419c"),data.Category);Add(I18n.Get("File content", "078167d6c796"),data.Extension);
            Add(I18n.Get("File format detected", "a2abd243f446"),data.Media?.Container??data.DetectedFormat??"Unknown");
            Add(I18n.Get("File size (byte)", "9842d00f9ce5"),data.Bytes.ToString("N0"));Add(I18n.Get("Amended", "d63c93a908a9"),data.ModifiedUtc.ToLocalTime().ToString("g"));
            if(data.Package)Add("Paketdateien",data.Members?.ToString()??I18n.Get("If the package is fully checked", "6b465d343e71"));
            Add(data.Package?I18n.Get("Package identity", "f4a3c0b325c1"):"SHA-256",data.Package?data.Identity:data.Sha256);
            if(data.Integrity is {} integrity)
                Add(I18n.Get("Predefined checksum", "a121dd962e16"),integrity.Matches switch{true=>I18n.Get("Agrees", "6700f192d434"),false=>I18n.Get("Derogation", "f172ef3a1ad1"),null=>I18n.Get("No specification", "43ba5afcf27c")});
            if(data.Signature is {} sign)
                Add(I18n.Get("Windows Signature Check (local)", "208cc4711289"),sign.Status switch
                {
                    "trusted-local"=>I18n.Get("Locally trustworthy", "8b2d31147d65"),"unsigned"=>I18n.Get("No signature found", "1d64512042b9"),
                    "bad-digest"=>I18n.Get("Signature does not match file", "58e7021cf9c9"),"distrusted"=>I18n.Get("Explicitly rejected", "78066d848d53"),
                    "expired"=>I18n.Get("Expired", "8e93f2e8507d"),"untrusted"=>I18n.Get("Trust chain not confirmed", "9ec44767f7db"),"unsupported"=>I18n.Get("Format not supported", "de76514cd2a7"),
                    _=>I18n.Get("Test not available", "da525537f173")
                });
            if(data.Software is {} software)
            {
                Add(I18n.Get("Architecture", "f00ea7eeb549"),software.Architecture);Add(I18n.Get("File type", "6f1810fe7d81"),software.Library?"DLL":I18n.Get("Windows program", "c6796b62736c"));
                Add("Verwalteter Code",software.Managed?I18n.Get("Yes", "cde9e58a9a4e"):I18n.Get("No", "90ebc1bde6f3"));Add(I18n.Get("Product (file resource)", "84230dc7ca71"),software.Product);
                Add("Produktversion",software.ProductVersion);Add("Dateiversion",software.FileVersion);
                Add("Herausgeberangabe (Dateiressource)",software.Publisher);Add(I18n.Get("Description", "e9262f007dfb"),software.Description);
            }
            if(data.Media is {} media)
            {
                Add("Mediendauer",media.Seconds is double duration?TimeSpan.FromSeconds(duration).ToString(@"hh\:mm\:ss"):null);
                Add("Gesamtbitrate",media.Bitrate is long rate?$"{rate/1000d:N1} kbit/s":null);
                foreach(var tag in media.Tags??new Dictionary<string,string>())Add(tag.Key,tag.Value);
                foreach(var stream in media.Streams)
                {
                    string heading=stream.Kind switch{"video"=>I18n.Get("Picture", "375e84034b8f"),"audio"=>"Ton","subtitle"=>I18n.Get("Subtitles", "7618f19c5dfa"),_=>"Spur"};
                    string label=heading+" "+stream.Index;
                    Add(label,stream.Codec+(stream.Profile!=null?" · "+stream.Profile:""));
                    Add(label+(" " + I18n.Get("· Dissolution", "05a889254ade")),stream.Width.HasValue&&stream.Height.HasValue?$"{stream.Width} × {stream.Height}":null);
                    Add(label+(" " + I18n.Get("· Image rate", "d3db2e344c6b")),stream.FrameRate is double fps?$"{fps:0.###} fps":null);
                    Add(label+" · Bitrate",stream.Bitrate is long bitrate?$"{bitrate/1000d:N1} kbit/s":null);
                    Add(label+(" " + I18n.Get("·Sampling rate", "f39ab8fd9f90")),stream.SampleRate is int sample?$"{sample:N0} Hz":null);
                    Add(label+(" " + I18n.Get("· Colour space", "1700f1268a9e")),stream.ColorPrimaries);Add(label+" · Transferfunktion",stream.ColorTransfer);
                    Add(label+" · Pixelformat",stream.PixelFormat);Add(label+" · Bittiefe",stream.BitDepth);
                    Add(label+(" " + I18n.Get("· Sound channels", "b535c7dfaf37")),stream.ChannelLayout??stream.Channels?.ToString());
                    Add(label+(" " + I18n.Get("· Language", "12412d6d9a2d")),stream.Language);Add(label+(" " + I18n.Get("· Title", "059b8196bed7")),stream.Title);
                    Add(label+(" " + I18n.Get("· Markings", "35695eee7f84")),string.Join(" · ",new[]{
                        stream.Default?"Standard":null,stream.Forced?I18n.Get("Enforced", "62a5ab50a9a5"):null,
                        stream.AttachedPicture?I18n.Get("Embedded cover", "bce145c92edb"):null,stream.AudioDescription?I18n.Get("Audio description", "a91beb2910d6"):null,
                        stream.HearingImpaired?I18n.Get("Hearing impaired frame", "301ef0916a18"):null}.OfType<string>()));
                }
            }
            Add(I18n.Get("Media audit", "32f875e643fb"),data.MediaStatus);
        }
        finally{details.EndUpdate();}
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        lifetime.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing&&!IsDisposed){lifetime.Cancel();lifetime.Dispose();}
        base.Dispose(disposing);
    }
}
