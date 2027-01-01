using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// A donor is untrusted. The receiving protocol is the sole authority for range sizes and cryptographic proofs.
internal sealed record RangeDonor(string Path,long Size,Func<bool> Current,Usenet.DecodedRange? News=null,string? Sha256=null)
{
    internal async Task<FileStream?> Open(CancellationToken token)
    {
        if(!Current())return null;
        try
        {
            var stream=LocalShareFiles.Open(Path,true);
            try
            {
                bool ok=stream.Length>0 && stream.Length<=Size && (News==null ||
                    News.Available<=stream.Length && await News.Verify(stream,token).ConfigureAwait(false));
                if(ok && Sha256!=null)
                {
                    ok=stream.Length==Size && Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false))
                        .Equals(Sha256,StringComparison.OrdinalIgnoreCase);
                    stream.Position=0;
                }
                if(ok && Current())return stream;
                stream.Dispose();
            }
            catch{stream.Dispose();throw;}
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException){}
        return null;
    }

    internal async Task<long> CopyPrefix(FileStream output,long verified,long unit,
        Func<int,ReadOnlyMemory<byte>,CancellationToken,Task<bool>> verify,CancellationToken token)
    {
        if(unit<=0 || unit>16L*1024*1024 || verified<0 || verified>=Size || verified%unit!=0)return verified;
        await using var input=await Open(token);
        if(input==null || input.Length<=verified)return verified;
        input.Position=verified;
        var data=new byte[(int)Math.Min(Size-verified,unit)];
        while(verified<Size && Current())
        {
            token.ThrowIfCancellationRequested();
            int length=(int)Math.Min(unit,Size-verified);
            if((News?.Available??input.Length)-verified<length)break;
            var piece=data.AsMemory(0,length);
            try{await input.ReadExactlyAsync(piece,token).ConfigureAwait(false);}
            catch(IOException){break;}
            if(!await verify(checked((int)(verified/unit)),piece,token).ConfigureAwait(false) || !Current())break;
            output.Position=verified;
            try{await output.WriteAsync(piece,token).ConfigureAwait(false);}
            catch{output.SetLength(verified);throw;}
            verified+=length;
        }
        return verified;
    }

    internal Task<long> Ed2k(FileStream output,long verified,byte[][] parts,CancellationToken token)=>
        CopyPrefix(output,verified,Ed2kFile.PartSize,(index,bytes,_)=>{
            if(index>=parts.Length)return Task.FromResult(false);
            var md4=new Md4();md4.Append(bytes.Span);
            return Task.FromResult(CryptographicOperations.FixedTimeEquals(md4.Finish(),parts[index]));
        },token);

    internal Task<long> Thex(FileStream output,long verified,GnutellaThex tree,string root,CancellationToken token)
    {
        if(Size!=tree.Size || !tree.Root.Equals(root,StringComparison.OrdinalIgnoreCase))return Task.FromResult(verified);
        return CopyPrefix(output,verified,tree.RangeBytes,async(index,bytes,ct)=>{
            using var input=new MemoryStream(bytes.ToArray(),false);
            return tree.Matches(index,await GnutellaThex.HashRegion(input,bytes.Length,ct).ConfigureAwait(false));
        },token);
    }
}

public sealed record LocalRangeRequest(string Id,string? Revision=null,string? Choice=null);
public sealed record LocalRangeChoice(string Key,string Source,string File,long Size,long Available,bool Selected);
public sealed record LocalRangeView(string Revision,bool Editable,bool Attached,LocalRangeChoice[] Options);
internal sealed record RangeBinding(string SourceId,string Key);

public sealed partial class Engine
{
    private static (long Size,string Name) RangeDestination(DownloadItem t)
    {
        if(Protection(t)!="local" || t.SharingStopped)return default;
        if(t.Kind=="ed2k")
        {
            var file=Ed2kFile.Parse(t.Url);
            return (file.Size,file.Name);
        }
        if(t.Kind=="gnutella")
        {
            var file=Gnutella.Parse(t.Url);
            if(file.TigerRoot!=null)return (file.Size,file.Name);
        }
        if(t.Kind=="torrent" && TorrentBytes(t) is {} bytes)
        {
            var meta=Torrent.InspectProfileMetainfo(bytes,t.TorrentPreferV2);
            if(!meta.Private && meta.Files.Files.Length==1)return (meta.Length,meta.Files.Files[0].Path);
        }
        return default;
    }

    private bool AllowedRange(DownloadItem target,DownloadItem source)
    {
        string to=PermissionNetwork(ContentNetwork(target.Kind,target.Url));
        string from=PermissionNetwork(ContentNetwork(source.Kind,source.Url));
        return target.Id!=source.Id && !running.ContainsKey(source.Id) &&
            !PrivateTarget(target,from) && !PrivateTarget(source,to) && Protection(source)=="local" &&
            NetworkPermits(state.Settings,to,"fetch") && NetworkPermits(state.Settings,from,"sources") &&
            NetworkPermits(state.Settings,to,"identity") && NetworkPermits(state.Settings,from,"identity");
    }

    private (LocalRangeChoice Choice,RangeDonor Donor)? RangeOffer(DownloadItem t,DownloadItem from,long size,string name)
    {
        if(from.Kind is not ("gnutella" or "ed2k" or "torrent" or "http" or "ftp" or "ftps" or "usenet" or "ares" or "fasttrack") ||
            string.IsNullOrEmpty(from.File) || !AllowedRange(t,from))return null;
        bool done=IsLibraryDownload(from);
        string path=from.File;
        if(!done && (!MatchesStagingName(from,path) || from.Status!="Paused"))return null;
        if(done && !from.OwnedOutput)return null;
        Usenet.DecodedRange? news=null;
        if(from.Kind=="usenet")
        {
            news=Usenet.DecodedCandidate(from,name,size);
            if(news==null)return null;
            path=news.Path;
        }
        else
        {
            if(from.Total!=size || !TaskName(from).Equals(name,StringComparison.OrdinalIgnoreCase))return null;
        }
        path=LocalShareFiles.ValidatePath(path);
        long actual=new FileInfo(path).Length;
        long available=news?.Available??actual;
        if(actual>size || available>actual)return null;
        if(available<=0 || available>size || done && available!=size ||
            string.Equals(path,t.File,StringComparison.OrdinalIgnoreCase))return null;
        var revision=SearchSourceRevision(new {t.Id,t.Url,t.TorrentData,t.SharingRevision,size,name,source=from.Id,
            path,origin=from.Url,from.Total,from.CompletedAt,fromRevision=from.SharingRevision,available});
        bool Current()
        {
            lock(gate)return state.Jobs.Contains(t) && state.Jobs.Contains(from) && t.Donor?.Key==revision &&
                AllowedRange(t,from) && !Confidential(t);
        }
        return (new(revision,ContentNetwork(from.Kind,from.Url),name,size,available,t.Donor?.Key==revision),
            new(path,size,Current,news));
    }

    // OpenNap and WPN store full-file receipts separately from the transfer queue.
    // Only an authenticated whole-file receipt can participate, and we rehash the opened handle.
    private IEnumerable<(LocalRangeChoice Choice,RangeBinding Binding,RangeDonor Donor)> ReceiptOffers(DownloadItem target,long size,string name)
    {
        var items=state.OpenNapDownloads.Where(r=>r.Outcome=="saved" && (r.FullHashVerified || r.ExpectedSha256Verified) &&
                r.AnnouncedBytes==size && r.WrittenBytes==size)
            .Select(r=>(Network:"opennap",r.Id,Path:r.Destination,Sha:r.Sha256))
            .Concat(state.WinMxWpnHistory.Where(r=>r.Phase=="finished" && r.Download is {ExpectedSha256Verified:true} d && d.Bytes==size)
                .Select(r=>(Network:"winmx",r.Id,Path:r.Download!.File,Sha:(string?)r.Download.Sha256)));
        foreach(var item in items)
        {
            if(item.Sha is not {Length:64} sha || !sha.All(char.IsAsciiHexDigit) || string.IsNullOrEmpty(item.Path) ||
                !name.Equals(Path.GetFileName(item.Path),StringComparison.OrdinalIgnoreCase))continue;
            bool Allowed()=>!target.SharingStopped && !PrivateTarget(target,item.Network) &&
                NetworkPermits(state.Settings,target.Kind,"fetch") && NetworkPermits(state.Settings,target.Kind,"identity") &&
                NetworkPermits(state.Settings,item.Network,"sources") && NetworkPermits(state.Settings,item.Network,"identity") &&
                !state.Jobs.Any(j=>InShareScope(j,item.Path) && (j.SharingStopped || Protection(j)!="local"));
            if(!Allowed())continue;
            try{if(new FileInfo(LocalShareFiles.ValidatePath(item.Path)).Length!=size)continue;}
            catch(Exception ex)when(ContentError(ex)){continue;}
            var key=SearchSourceRevision(new {job=target.Id,target.Url,target.TorrentData,target.SharingRevision,item.Network,item.Id,item.Path,sha});
            bool Current()
            {
                lock(gate)return target.Donor?.Key==key && state.Jobs.Contains(target) && Allowed() &&
                    (item.Network=="winmx"?state.WinMxWpnHistory.Any(x=>x.Id==item.Id && x.Download?.Sha256==sha):
                        state.OpenNapDownloads.Any(x=>x.Id==item.Id && x.Sha256==sha));
            }
            yield return(new(key,item.Network,name,size,size,target.Donor?.Key==key),
                new(item.Network+"/"+item.Id,key),new(item.Path,size,Current,Sha256:sha));
        }
    }

    public LocalRangeView LocalRanges(LocalRangeRequest request)
    {
        lock(gate)
        {
            var t=state.Jobs.Find(j=>j.Id==request.Id && j.Kind is "torrent" or "gnutella" or "ed2k") ??
                throw new IOException(I18n.Diagnostic("As a destination, select eD2k, Gnutella with Tiger root or public torrent.", "4b633194a7bc"));
            bool editable=!running.ContainsKey(t.Id) && !IsLibraryDownload(t);
            var (size,name)=RangeDestination(t);
            var choices=new List<LocalRangeChoice>();
            var bindings=new Dictionary<string,RangeBinding>();
            if(size>0 && !IsLibraryDownload(t))
                foreach(var source in state.Jobs)
                {
                    try
                    {
                        if(RangeOffer(t,source,size,name) is not {} pair)continue;
                        if(bindings.TryAdd(pair.Choice.Key,new(source.Id,pair.Choice.Key)))choices.Add(pair.Choice);
                        if(choices.Count>=64)break;
                    }
                    catch(Exception e) when(ContentError(e)){}
                }
            if(size>0 && !IsLibraryDownload(t) && choices.Count<64)
                foreach(var pair in ReceiptOffers(t,size,name).Take(64-choices.Count))
                    if(bindings.TryAdd(pair.Choice.Key,pair.Binding))choices.Add(pair.Choice);
            var revision=SearchSourceRevision(new {t.Id,t.Donor,keys=bindings.Keys});
            if(request.Choice==null)return new(revision,editable,t.Donor!=null,choices.ToArray());
            if(!editable || request.Revision!=revision)throw new IOException(I18n.Diagnostic("Changed source or destination. Pause first and reopen.", "7230cf2812bf"));
            var value=request.Choice=="off"?null:bindings.GetValueOrDefault(request.Choice)??
                throw new IOException(I18n.Diagnostic("No suitable source.", "21bec9440ebc"));
            var old=t.Donor;
            t.Donor=value;
            try{Storage.Save(state);}catch{t.Donor=old;throw;}
            return LocalRanges(new(t.Id));
        }
    }

    private RangeDonor? ResolveDonor(DownloadItem t)
    {
        lock(gate)
        {
            if(t.Donor is not {} saved)return null;
            try
            {
                var (size,name)=RangeDestination(t);
                if(size>0 && saved.SourceId.Contains('/'))
                    return ReceiptOffers(t,size,name).FirstOrDefault(x=>x.Binding==saved).Donor;
                if(state.Jobs.Find(j=>j.Id==saved.SourceId) is not {} from)return null;
                return size>0 && RangeOffer(t,from,size,name) is {} pair && pair.Choice.Selected?pair.Donor:null;
            }
            catch(Exception e)when(ContentError(e)){return null;}
        }
    }
}
