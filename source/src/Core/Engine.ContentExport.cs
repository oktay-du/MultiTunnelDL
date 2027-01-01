using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record ContentExportRequest(string Id,string ExpectedKey,string Target="all",
    string? PackageRevision=null,bool Extracted=false,bool Preview=false,bool? Recovery=null)
{
    public string? ExpectedPreview {get;init;}
}

public sealed record ContentExportResult(string StableId,string Identity,bool Preview,string[] Files,
    string[] Reused,string[] Notes,long TotalBytes)
{
    public string PreviewRevision {get;init;}="";
    public RecoveryEstimate? Recovery {get;init;}
    public string RelativeDirectory=>"Releases/"+StableId;
    [JsonIgnore] public string? LocalDirectory {get;init;}
}

public sealed partial class Engine
{
    private sealed record ExportSet(DownloadItem Anchor,ContentIdentity Identity,Dictionary<string,string> Paths,
        DownloadItem[] Members,bool Selected,string[] Origins);
    private async Task<ExportSet> IdentifyExport(ContentExportRequest request,CancellationToken token)
    {
        var job=ContentJob(request.Id);
        RequireBundleAnchor(job);
        if(request.PackageRevision!=null)
        {
            if(request.PackageRevision.Length!=64 || job.SelectedPackage?.Key!=request.ExpectedKey)
                throw new IOException(I18n.Diagnostic("Packet selection changed. Check again first.", "9b420520a134"));
            ExportSet? package=null;
            await ReviewPackage(new(request.Id,"slots",request.Extracted,ExpectedRevision:request.PackageRevision),[],token,
                (identity,sources)=>package=new(job,identity,sources.ToDictionary(s=>s.Option.Name,s=>s.Path,StringComparer.Ordinal),
                    sources.Select(s=>s.Job).DistinctBy(j=>j.Id).ToArray(),true,sources.Select(s=>SafeExportOrigin(s.Job)).ToArray()))
                .ConfigureAwait(false);
            return package??throw new IOException(I18n.Diagnostic("The stored package could not be checked.", "5ad1bab0905f"));
        }
        if(request.Extracted || job.ContentProof is not {} proof || proof.Identity.Key!=request.ExpectedKey || proof.Path!=job.File)
            throw new IOException(I18n.Diagnostic("First, check the file or full package locally.", "e3a4e2be3f70"));
        var content=await ContentFiles.Identify(job,token).ConfigureAwait(false);
        if(content.Key!=request.ExpectedKey)throw new IOException(I18n.Diagnostic("Modified file. No export.", "cbc3bd3ff0ce"));
        await ConfirmOrigin(job,content,token).ConfigureAwait(false);
        var paths=content.Files.ToDictionary(f=>f.Name,f=>content.Package?Path.Combine(job.File,f.Name):job.File,StringComparer.Ordinal);
        return new(job,content,paths,[job],false,[SafeExportOrigin(job)]);
    }

    private static string SafeExportOrigin(DownloadItem source)
    {
        string id=ContentNetwork(source.Kind,source.Url);
        return id=="http" || ContentNetworks.Any(n=>n.Id==id) ? id : "other";
    }

    public async Task<ContentExportResult> ExportContent(ContentExportRequest request,CancellationToken cancellation=default)
    {
        if(request==null || string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.ExpectedKey) ||
            request.Target is not ("all" or "manifest" or "par2") && !ContentExportFormats.Networks.Contains(request.Target))
            throw new FormatException(I18n.Diagnostic("Select the verified file, identifier and valid export destination.", "ca508d5d6932"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellation);
        var token=stop.Token;
        await contentWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async ()=>
            {
                var permissions=NetworkActionSettings();
                var set=await IdentifyExport(request,token).ConfigureAwait(false);
                return await ExportChecked(request,set,permissions,token).ConfigureAwait(false);
            },token).ConfigureAwait(false);
        }
        finally{contentWork.Release();}
    }

    private async Task<ContentExportResult> ExportChecked(ContentExportRequest request,ExportSet set,NetworkPermissions permissions,CancellationToken token)
    {
        bool Allowed(string id)=>permissions.Networks[id].Single(a=>a.Id=="export").Enabled;
        bool Wanted(string id)=>(request.Target=="all" || request.Target==id) && Allowed(id);
        if(request.Target is not ("all" or "manifest" or "par2") && !Allowed(request.Target))
            throw new IOException(I18n.Diagnostic("Selected export under network functions blocked.", "aa19f197a1ec"));
        var job=set.Anchor;
        var output=new ContentExportFormats(set.Identity,set.Origins);
        var notes=new List<string>();
        output.Ids(false,false);
        foreach(string id in ContentExportFormats.Networks.Where(Wanted))
        {
            token.ThrowIfCancellationRequested();
            bool supplied;
            try
            {
                supplied=id switch {
                    "torrent"=>await ExportSwarm(set,output,notes,token).ConfigureAwait(false),
                    "usenet"=>!set.Selected && job.Kind=="usenet" && job.NzbData is {Length: >0 and <=5600000} nzb &&
                        job.UsenetMetrics is {} metrics && output.NewsIndex(Convert.FromBase64String(nzb),metrics),
                    _=>output.Links(id) };
            }
            catch(Exception error) when(ContentError(error) || error is System.Xml.XmlException or KeyNotFoundException)
            { supplied=false; }
            if(!supplied)
            {
                if(request.Target==id)throw new IOException($"{id} {I18n.Diagnostic("· No complete and relayable metadata for this goal.", "b08e47d38615")}");
                notes.Add(id+" · No complete, suitable release file");
            }
        }
        if(request.Target=="all")
            foreach(string id in ContentExportFormats.Networks.Where(id=>!Allowed(id)))notes.Add(id+" · Export blocked");
        string stable=ContentFiles.Hex(SHA256.HashData(output.Files["manifest.json"]));
        string folder=ExportDirectory(stable);
        if(set.Paths.Values.Any(f=>ContentRelocation.Covers(folder,f)) ||
            set.Identity.Package && !set.Selected && ContentRelocation.Covers(job.File,folder))
            throw new IOException(I18n.Diagnostic("The source package and the export folder must not overlap.", "edf84ffd70f4"));
        var settings=RecoveryOptions(job.Id);
        bool enabled=request.Target=="par2" || (request.Recovery??(request.Target=="all" && settings.Effective.Enabled));
        var plan=await RecoveryPreview(set,stable,settings.Effective with {Enabled=enabled},token).ConfigureAwait(false);
        if(plan.Enabled && plan.Reason.Length>0)notes.Add(plan.Reason);
        if(request.Target=="par2" && !plan.Supported && !request.Preview)throw new IOException(plan.Reason);
        var recoveryFiles=plan.Supported?new[]{Par2Repair.IndexName,plan.VolumeName}:Array.Empty<string>();
        var result=new ContentExportResult(stable,set.Identity.Key,request.Preview,output.Files.Keys.Concat(recoveryFiles).Order(StringComparer.Ordinal).ToArray(),
            plan.Reused?recoveryFiles:[],notes.ToArray(),output.Files.Values.Sum(v=>v.LongLength)+plan.ExtraBytes){Recovery=plan};
        // Bind the confirmation to the actual output. Free space is rechecked separately.
        var revision=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
            request.Id, request.Target, request.PackageRevision, request.Extracted, result.StableId,
            Policy=settings.Revision, Permissions=permissions.Revision, plan.Enabled, plan.Supported,
            plan.Reused, plan.BlockSize, plan.RepairBlocks, plan.ExtraBytes,
            Artifacts=output.Files.OrderBy(pair=>pair.Key,StringComparer.Ordinal)
                .Select(pair=>new {pair.Key, Digest=ContentFiles.Hex(SHA256.HashData(pair.Value))})
        });
        result=result with {PreviewRevision=ContentFiles.Hex(SHA256.HashData(revision))};
        if(request.ExpectedPreview is {} expected && result.PreviewRevision!=expected)
            throw new IOException(I18n.Diagnostic("The export has changed since the preview, so please check again.", "3f7e00ed293a"));
        void Recheck()
        {
            token.ThrowIfCancellationRequested();
            if(settings.Revision!=RecoveryOptions(job.Id).Revision || permissions.Revision!=PermissionRevision(state.Settings) || CurrentContentJob(job).SelectedPackage!=job.SelectedPackage)
                throw new IOException(I18n.Diagnostic("Modified authorization or selection. Check again.", "03a39fb49637"));
            foreach(var member in set.Members)RequireBundleAnchor(CurrentContentJob(member));
            foreach(var file in set.Identity.Files)
            {
                var info=new FileInfo(LocalShareFiles.ValidatePath(set.Paths[file.Name]));
                if(info.Length!=file.Length || info.LastWriteTimeUtc!=file.ModifiedUtc)throw new IOException(I18n.Diagnostic("Source file modified.", "127c4fdbbada"));
            }
        }
        if(request.Preview){lock(gate)Recheck();return result;}
        var artifacts=output.Files.ToDictionary();
        RecoveryReceipt? receipt=null;
        if(plan.Supported && !plan.Reused)
        {
            if(!plan.SpaceAvailable)throw new IOException(I18n.Diagnostic("Wait for free storage. Continue without repair files or share memory.", "1999c7eb583e"));
            var generated=Par2Repair.Generate(set.Identity,set.Paths,plan,token);
            artifacts.Add(Par2Repair.IndexName,generated.Index);
            artifacts.Add(plan.VolumeName,generated.Volume);
            receipt=new(stable,plan.BlockSize,plan.RepairBlocks,ContentFiles.Hex(SHA256.HashData(generated.Index)),
                ContentFiles.Hex(SHA256.HashData(generated.Volume)));
            result=result with {Recovery=plan with {ReconstructionVerified=true}};
        }
        return await WriteExport(result,folder,artifacts,Recheck,receipt,token).ConfigureAwait(false);
    }

    private static async Task<bool> ExportSwarm(ExportSet set,ContentExportFormats output,List<string> notes,CancellationToken token)
    {
        if(set.Selected)return false;
        var job=set.Anchor;
        var link=job.ContentProof?.Torrent;
        byte[]? data=job.Kind=="torrent"?TorrentBytes(job):link?.Stored;
        if(data==null && link!=null)
        {
            await using var stream=LocalShareFiles.Open(link.Path);
            data=await Torrent.ReadBounded(stream,Torrent.MaxMetadata,token).ConfigureAwait(false);
        }
        if(data==null)return false;
        string hash=await VerifyContentPieces(job.File,set.Identity,data,
            job.Kind=="torrent"?job.TorrentPreferV2:link?.InfoHash.Length==64,token).ConfigureAwait(false);
        if(job.Kind!="torrent" && hash!=link?.InfoHash)return false;
        output.Magnet(MagnetFor(hash));
        try{if(output.TorrentFile(data,hash))return true;}
        catch(Exception ex)when(ContentError(ex) || ex is KeyNotFoundException){ }
        notes.Add("Only the tested magnet is exportable, and additional torrent fields have been retained.");
        return true;
    }

    // A draft has no link extensions. A repeated export appends only missing files.
    // Existing files are never opened for writing, including hard links.
    private async Task<ContentExportResult> WriteExport(ContentExportResult result,string folder,
        IReadOnlyDictionary<string,byte[]> output,Action recheck,RecoveryReceipt? receipt,CancellationToken token)
    {
        string parent=Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(LocalShareFiles.ValidateLocalOutputDirectory(parent));
        LocalShareFiles.ValidatePath(parent);
        var draft=Path.Combine(parent,".partial-"+Guid.NewGuid().ToString("N"));
        var ready=new List<(string Temp,string Final)>();
        var added=new List<string>();
        var reused=new List<string>(result.Reused);
        Directory.CreateDirectory(draft);
        bool published=false;
        try
        {
            foreach(var (name,bytes) in output.OrderBy(pair=>pair.Key=="manifest.json"))
            {
                token.ThrowIfCancellationRequested();
                string path=Path.Combine(folder,name);
                if(File.Exists(path))
                {
                    await using var original=LocalShareFiles.Open(path);
                    if(original.Length!=bytes.Length ||
                        !(await SHA256.HashDataAsync(original,token).ConfigureAwait(false)).SequenceEqual(SHA256.HashData(bytes)))
                        throw new IOException($"{I18n.Diagnostic("Existing file is different ·", "f885b357e00a")} {name}{I18n.Diagnostic("No overwriting.", "3622d65965c9")}");
                    reused.Add(name);
                    continue;
                }
                if(Directory.Exists(path))throw new IOException(I18n.Diagnostic("The file name is occupied by a directory.", "d5d7eafde7ba"));
                string tmp=Path.Combine(draft,name+".part");
                await using var writer=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                ready.Add((tmp,path));
                await writer.WriteAsync(bytes,token).ConfigureAwait(false);
                await writer.FlushAsync(token).ConfigureAwait(false);
            }
            lock(gate)
            {
                recheck();
                LocalShareFiles.ValidateLocalOutputDirectory(folder);
                LocalShareFiles.ValidatePath(draft);
                if(Directory.Exists(folder) && !reused.Contains("manifest.json") && Directory.EnumerateFileSystemEntries(folder).Any())
                    throw new IOException(I18n.Diagnostic("The destination folder does not belong to this export.", "6ce00835f942"));
                Directory.CreateDirectory(folder);
                foreach(var file in ready)
                {
                    File.Move(file.Temp,file.Final);
                    added.Add(file.Final);
                }
                if(receipt!=null)SavePrepared(receipt);
                published=true;
            }
            return result with {LocalDirectory=folder,Reused=reused.ToArray()};
        }
        finally
        {
            if(!published)
            {
                foreach(string path in added)TryRemove(path);
                foreach(var pair in ready)TryRemove(pair.Temp);
            }
            try {Directory.Delete(draft);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ }
            static void TryRemove(string path)
            {
                try{File.Delete(path);}
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){ }
            }
        }
    }
}
