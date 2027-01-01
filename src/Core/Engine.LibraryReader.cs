namespace MultiTunnelDL.Core;

internal static partial class TheaterCatalog
{
    internal static ReaderProgress ReaderPosition(string id,LibraryReader document,bool reverseDefault=false)
    {
        lock(Gate)
        {
            var data=Read();
            if(data.ReaderPositions.TryGetValue(id,out var previous) && previous.Bytes==document.Bytes && previous.Modified==document.Modified)
                return previous with{Position=Math.Clamp(previous.Position,0,document.Count-1),Zoom=Math.Clamp(previous.Zoom,50,250)};
            return new(document.Bytes,document.Modified,0,Reverse:reverseDefault);
        }
    }
    internal static void SaveReaderPosition(string id,ReaderProgress progress)
    {
        lock(Gate)
        {
            var data=Read();
            data.ReaderPositions[id]=progress;
            Save(data);
        }
    }
}

public sealed partial class Engine
{
    private static string ReaderFile(DownloadItem? task,string id)
    {
        string path=task!=null && task.Status=="Finished" && task.File!=""?task.File:
            id.StartsWith("file-",StringComparison.Ordinal)?TheaterCatalog.PlaybackFile(id):
            throw new FormatException(I18n.Diagnostic("Select a completely stored book, comic or text file.", "815bc9479e93"));
        if(!LibraryReader.Supports(path))throw new FormatException(I18n.Diagnostic("This file format is not available in the internal reader.", "a2152acb9982"));
        return LocalShareFiles.ValidatePath(path);
    }
    internal LibraryReader OpenLibraryReader(string id,CancellationToken token)
    {
        string path;
        lock(gate)path=ReaderFile(state.Jobs.FirstOrDefault(j=>j.Id==id),id);
        TvLibrary.Require();
        return new(path,token);
    }
    internal void SaveLibraryReaderProgress(string root,string id,LibraryReader document,int page,int zoom,bool reverse)
    {
        TvLibrary.Require(root);
        if(page<0 || page>=document.Count || zoom is <50 or >250)throw new FormatException(I18n.Diagnostic("Check the reading position.", "fe2c42b2bb96"));
        lock(gate)
        {
            string path=ReaderFile(state.Jobs.FirstOrDefault(j=>j.Id==id),id);
            var info=new FileInfo(path);
            if(info.Length!=document.Bytes || info.LastWriteTimeUtc.Ticks!=document.Modified)
                throw new IOException(I18n.Diagnostic("The document has been changed. The reading position has not been adopted.", "930172c61ff3"));
            TheaterCatalog.SaveReaderPosition(id,new(document.Bytes,document.Modified,page,zoom,reverse,document.Count,DateTimeOffset.UtcNow));
        }
    }
    private static LibraryReader OpenSavedLibraryReader(string id,CancellationToken token)
    {
        TvLibrary.Require();
        return new(ReaderFile(Storage.Read().Jobs.FirstOrDefault(j=>j.Id==id),id),token);
    }
    public static LibraryReaderInfo SavedReaderInfo(string id,int offset,CancellationToken token)
    {
        if(offset<0)throw new FormatException(I18n.Diagnostic("Indicate the valid page number.", "5a831639bbdc"));
        using var reader=OpenSavedLibraryReader(id,token);
        var progress=TheaterCatalog.ReaderPosition(id,reader);
        return new(id,reader.Format,reader.Count,reader.Pages(offset),progress.Position,
            offset<reader.Count-100?offset+100:null);
    }
    public static LibraryDocumentInfo SavedDocumentInfo(string id,CancellationToken token)
    {
        string profile=Storage.Root;
        using var reader=OpenSavedLibraryReader(id,token);
        bool cover=reader.CoverAvailable || reader.Format=="EPUB" && reader.Cover(token)!=null;
        token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
        return new(id,reader.Format,reader.Count,reader.Metadata,cover);
    }
    internal LibraryDocumentInfo ReadDocumentInfo(string id,CancellationToken token)
    {
        string profile=Storage.Root;
        using var reader=OpenLibraryReader(id,token);
        bool cover=reader.CoverAvailable || reader.Format=="EPUB" && reader.Cover(token)!=null;
        token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
        return new(id,reader.Format,reader.Count,reader.Metadata,cover);
    }
    public static LibraryReaderText SavedReaderText(string id,int index,int offset,CancellationToken token)
    {
        if(offset<0)throw new FormatException(I18n.Diagnostic("Indicate the valid text section.", "8a53362e8a5b"));
        using var reader=OpenSavedLibraryReader(id,token);
        var page=reader.Text(index,token);
        if(page.Image)return new(id,index,page.Title,null,true,null);
        string text=page.Text??"";
        if(offset>=text.Length)return new(id,index,page.Title,"",false,null);
        if(offset>0 && char.IsLowSurrogate(text[offset]))throw new FormatException(I18n.Diagnostic("Invalid start of text.", "1b1c7ee1a809"));
        int count=Math.Min(12000,text.Length-offset);
        if(offset+count<text.Length && char.IsHighSurrogate(text[offset+count-1]))count--;
        return new(id,index,page.Title,text.Substring(offset,count),false,offset+count<text.Length?offset+count:null);
    }
    public static LibraryReaderLayout SavedReaderLayout(string id,int index,int offset,CancellationToken token)
    {
        if(offset<0)throw new FormatException(I18n.Diagnostic("Indicate the valid layout position.", "264a2c197c44"));
        string profile=Storage.Root;
        using var reader=OpenSavedLibraryReader(id,token);
        var item=reader.Text(index,token);
        var layout=reader.Layout(index);
        if(layout==null)return new(id,index,item.Title,null);
        var selected=new List<ReaderLayoutBlock>();int budget=24_000;
        foreach(var block in layout.Blocks.Skip(offset).Take(20))
        {
            token.ThrowIfCancellationRequested();
            int size=block.Runs.Sum(run=>run.Text.Length);
            if(selected.Count>0&&size>budget)break;
            selected.Add(block);budget-=Math.Min(size,budget);
        }
        TvLibrary.Require(profile);
        int next=offset+selected.Count;
        return new(id,index,item.Title,layout with{Blocks=selected.ToArray()},layout.Blocks.Length,
            next<layout.Blocks.Length?next:null);
    }
    public static LibraryReaderText SavedReaderOcr(string id,int index,string language,CancellationToken token)
    {
        AiPreferences.RequireLocal();
        using var reader=OpenSavedLibraryReader(id,token);
        var page=reader.Text(index,token);
        if(!page.Image)throw new FormatException(I18n.Diagnostic("For text pages, use the normal document text.", "319a236fb0d7"));
        var frame=reader.Format=="PDF"?reader.PdfImage(index,token):LocalVision.DecodeLocalImage(reader.Image(index,token));
        token.ThrowIfCancellationRequested();
        string text=LocalVision.Recognize(frame,language);
        token.ThrowIfCancellationRequested();
        return new(id,index,page.Title,text,true,null);
    }
}
