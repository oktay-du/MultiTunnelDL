using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record DlnaLibraryCatalog(string? Id,uint UpdateId,DlnaLibraryFile[] Files);
public sealed record DlnaLibraryChangeRequest(string Id,string[]? AddItems=null,string[]? AddPaths=null,
    string[]? RemoveIds=null,string? Revision=null,bool Confirm=false);
public sealed record DlnaLibraryChangeReview(string Revision,string Id,uint UpdateId,
    DlnaLibraryFile[] Add,DlnaLibraryFile[] Remove,DlnaLibraryFile[] Result);

internal sealed partial class DlnaLibraryServer
{
    private sealed class Asset
    {
        internal readonly FileInput Input;
        internal readonly FileStream Stream;
        internal readonly string Path,Tag;
        internal readonly EmbeddedArtwork? Artwork;
        private readonly object gate=new();
        private readonly CancellationTokenSource stop=new();
        private int users;
        private bool retired,cancellationFinished,disposed;
        internal Asset(FileInput input,FileStream stream,string path,string tag,EmbeddedArtwork? artwork)
        {Input=input;Stream=stream;Path=path;Tag=tag;Artwork=artwork;}
        internal AssetLease? Acquire()
        {
            lock(gate)
            {
                if(retired)return null;
                users++;
                return new(this,stop.Token);
            }
        }
        internal void Release()
        {
            lock(gate)
            {
                users--;
                if(retired&&cancellationFinished&&users==0)DisposeCore();
            }
        }
        private void DisposeCore()
        {
            if(disposed)return;
            disposed=true;try{Stream.Dispose();}finally{stop.Dispose();}
        }
        internal void Retire()
        {
            lock(gate){if(retired)return;retired=true;}
            try{stop.Cancel();}catch(ObjectDisposedException){}
            finally
            {
                lock(gate){cancellationFinished=true;if(users==0)DisposeCore();}
            }
        }
    }
    private sealed class AssetLease(Asset asset,CancellationToken token):IDisposable
    {
        private int released;
        internal FileInput Input=>asset.Input;
        internal FileStream Stream=>asset.Stream;
        internal string Tag=>asset.Tag;
        internal EmbeddedArtwork? Artwork=>asset.Artwork;
        internal CancellationToken Token=>token;
        public void Dispose(){if(Interlocked.Exchange(ref released,1)==0)asset.Release();}
    }
    private sealed record Catalog(Asset[] Assets,DlnaLibraryEntry[] Entries,uint UpdateId);
    private readonly object catalogGate=new();
    private Catalog catalog=new([],[],1);
    private bool catalogClosed;
    private Catalog CatalogSnapshot(){lock(catalogGate)return catalog;}
    private AssetLease? AcquireAsset(Func<Asset,bool> predicate)
    {
        lock(catalogGate)return catalogClosed?null:catalog.Assets.FirstOrDefault(predicate)?.Acquire();
    }
    private Asset OpenAsset(FileInput file,CancellationToken token)
    {
        var stream=LocalShareFiles.Open(file.Path,true);
        try
        {
            if(stream.Length!=file.Bytes||File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks!=file.Modified||
                LocalShareFiles.SampleSha256(stream)!=file.Sample)throw new IOException(I18n.Diagnostic("A media file has been changed.", "fc38ea7e28f3"));
            EmbeddedArtwork? image=null;
            if(file.IncludeArtwork)
            {
                try
                {
                    var found=MediaEmbeddedArtwork.Read(file.Path,token);
                    if(found is {Bytes.Length:<=4194304,Mime:"image/jpeg" or "image/png"})image=found;
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException){}
            }
            token.ThrowIfCancellationRequested();
            return new(file,stream,root+"media/"+file.Id,"\""+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))+"\"",image);
        }
        catch{stream.Dispose();throw;}
    }
    private Catalog BuildCatalog(Asset[] assets,uint updateId)
    {
        DlnaLibraryEntry[] entries=assets.Select(asset=>new DlnaLibraryEntry(asset.Input.Id,asset.Input.Name,asset.Input.Mime,
            asset.Input.Bytes,"http://"+host+asset.Path,asset.Input.StreamingMime==null?null:
                [new(asset.Input.StreamingMime,"http://"+host+root+"stream/"+asset.Input.Id,DlnaLiveTranscode.Protocol(asset.Input.StreamingMime))],
                asset.Input.Metadata,asset.Artwork==null?null:"http://"+host+root+"artwork/"+asset.Input.Id)).ToArray();
        return new(assets,entries,updateId);
    }
    private void CloseCatalog()
    {
        Asset[] assets;
        lock(catalogGate){catalogClosed=true;assets=catalog.Assets;}
        foreach(var asset in assets)asset.Retire();
    }
    internal (uint UpdateId,FileInput[] Files,DlnaStreamingOptions Streaming,bool IncludeMetadata,bool IncludeArtwork) ReviewCatalog()
    {
        lock(catalogGate)
        {
            if(catalogClosed)throw new IOException(I18n.Diagnostic("The private media library was terminated.", "31ddcca987ec"));
            return(catalog.UpdateId,catalog.Assets.Select(asset=>asset.Input).ToArray(),streaming,includeMetadata,includeArtwork);
        }
    }
    internal DlnaLibraryCatalog PublicCatalog()
    {
        var snapshot=CatalogSnapshot();
        return new(Id,snapshot.UpdateId,snapshot.Assets.Select(asset=>PublicFile(asset.Input,asset.Artwork!=null)).ToArray());
    }
    internal static DlnaLibraryFile PublicFile(FileInput file)=>PublicFile(file,false);
    private static DlnaLibraryFile PublicFile(FileInput file,bool hasArtwork)=>new(file.Id,file.Name,file.Mime,file.Bytes,file.StreamingMime,file.Metadata,hasArtwork);
    internal DlnaLibraryCatalog UpdateCatalog(uint expected,FileInput[] additions,string[] removals,CancellationToken token)
    {
        var staged=new List<Asset>();
        bool committed=false;
        try
        {
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            foreach(var input in additions)
            {
                token.ThrowIfCancellationRequested();
                staged.Add(OpenAsset(input,opening.Token));
            }
            token.ThrowIfCancellationRequested();
            if(!Permitted())throw new IOException(I18n.Diagnostic("The private media library was revoked.", "4dbc513f0aa2"));
            Asset[] removed;
            Catalog next;
            lock(catalogGate)
            {
                if(catalogClosed||lifetime.IsCancellationRequested||catalog.UpdateId!=expected)
                    throw new IOException(I18n.Diagnostic("The media library has been changed since the preview.", "b7704a512315"));
                token.ThrowIfCancellationRequested();
                var ids=removals.ToHashSet(StringComparer.Ordinal);
                removed=catalog.Assets.Where(item=>ids.Contains(item.Input.Id)).ToArray();
                if(removed.Length!=ids.Count)throw new IOException(I18n.Diagnostic("A selected media file is no longer shared.", "0cad937ac332"));
                var assets=catalog.Assets.Where(item=>!ids.Contains(item.Input.Id)).Concat(staged).ToArray();
                if(assets.Length>32||assets.Select(item=>item.Input.Id).Distinct(StringComparer.Ordinal).Count()!=assets.Length||
                    assets.Select(item=>item.Input.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=assets.Length)
                    throw new FormatException(I18n.Diagnostic("Share a maximum of 32 different media files.", "ab6508d6f662"));
                next=BuildCatalog(assets,unchecked(catalog.UpdateId+1));
                catalog=next;committed=true;
            }
            // The removed URL stops resolving before its in-progress transfers are interrupted.
            foreach(var asset in removed)asset.Retire();
            return new(Id,next.UpdateId,next.Assets.Select(asset=>PublicFile(asset.Input,asset.Artwork!=null)).ToArray());
        }
        finally
        {
            if(!committed)foreach(var asset in staged)asset.Retire();
        }
    }
}
