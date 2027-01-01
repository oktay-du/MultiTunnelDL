using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record RecoverySettings(string Revision,RecoveryPolicy Profile,RecoveryPolicy? Override)
{
    public RecoveryPolicy Effective=>Override??Profile;
}
public sealed record RecoveryUpdate(string Revision,RecoveryPolicy? Policy,string? JobId=null);
internal sealed record RecoveryReceipt(string Folder,int BlockSize,int Blocks,string IndexDigest,string VolumeDigest);

public sealed partial class Engine
{
    public RecoverySettings RecoveryOptions(string? jobId=null)
    {
        lock(gate)
        {
            var policy=state.RecoveryDefaults??new RecoveryPolicy();
            var local=jobId==null ? null : ContentJob(jobId).RecoveryOverride;
            var revision=ContentFiles.Hex(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{policy,local,jobId})));
            return new(revision,policy,local);
        }
    }

    public RecoverySettings ChangeRecoveryOptions(RecoveryUpdate request)
    {
        if(request?.Policy==null && request?.JobId==null)throw new FormatException(I18n.Diagnostic("Profile specifications are missing.", "ec2397509d3d"));
        if(request!.Policy is {} supplied)Par2Repair.Validate(supplied);
        lock(gate)
        {
            var before=RecoveryOptions(request.JobId);
            if(request.Revision!=before.Revision)throw new IOException(I18n.Diagnostic("Repair specifications have been changed. Reopen.", "e1ea98ae870a"));
            var job=request.JobId==null?null:state.Jobs.Single(j=>j.Id==request.JobId);
            try
            {
                if(job==null)state.RecoveryDefaults=request.Policy!;
                else job.RecoveryOverride=request.Policy;
                Storage.Save(state);
            }
            catch
            {
                if(job==null)state.RecoveryDefaults=before.Profile;
                else job.RecoveryOverride=before.Override;
                throw;
            }
            return RecoveryOptions(request.JobId);
        }
    }

    internal static string ExportDirectory(string id)=>LocalShareFiles.ValidateLocalOutputDirectory(Path.Combine(Storage.Root,"Shares",id));

    private async Task<RecoveryEstimate> RecoveryPreview(ExportSet set,string stable,RecoveryPolicy policy,CancellationToken token)
    {
        var folder=ExportDirectory(stable);
        var drive=new DriveInfo(Path.GetPathRoot(folder)!);
        var estimate=Par2Repair.Estimate(set.Identity,policy,drive.AvailableFreeSpace);
        if(!estimate.Supported)return estimate;
        RecoveryReceipt? receipt;
        lock(gate)receipt=state.RecoveryReceipts.Find(r=>r.Folder==stable && r.BlockSize==estimate.BlockSize && r.Blocks==estimate.RepairBlocks);
        if(receipt==null)return estimate;
        var volumeSize=(estimate.BlockSize+68L)*estimate.RepairBlocks;
        async Task<bool> Verified(string file,long length,string digest)
        {
            string path=Path.Combine(folder,file);
            if(!File.Exists(path))return false;
            await using var input=LocalShareFiles.Open(path);
            return input.Length==length && ContentFiles.Hex(await SHA256.HashDataAsync(input,token).ConfigureAwait(false))==digest;
        }
        if(await Verified(Par2Repair.IndexName,estimate.ExtraBytes-volumeSize,receipt.IndexDigest).ConfigureAwait(false) &&
            await Verified(estimate.VolumeName,volumeSize,receipt.VolumeDigest).ConfigureAwait(false))
            return estimate with {Reused=true,ReconstructionVerified=true,EstimatedSeconds=0};
        return estimate;
    }

    private void SavePrepared(RecoveryReceipt receipt)
    {
        var old=state.RecoveryReceipts;
        state.RecoveryReceipts=[receipt,..old.Where(r=>r.Folder!=receipt.Folder || r.Blocks!=receipt.Blocks || r.BlockSize!=receipt.BlockSize).Take(255)];
        try{Storage.Save(state);}
        catch{state.RecoveryReceipts=old;throw;}
    }

    // Called with the content semaphore held. The prepared PAR2 files never become part of the shared payload.
    private async Task PrepareReleaseHelpers(DownloadItem job,ContentIdentity identity,CancellationToken token,bool? recovery=null)
    {
        if(!CanBundle(job))return;
        var paths=identity.Files.ToDictionary(f=>f.Name,f=>identity.Package?Path.Combine(job.File,f.Name):job.File,StringComparer.Ordinal);
        var set=new ExportSet(job,identity,paths,[job],false,[SafeExportOrigin(job)]);
        await ExportChecked(new(job.Id,identity.Key,"manifest",Recovery:recovery??RecoveryOptions(job.Id).Effective.Enabled),
            set,NetworkActionSettings(),token).ConfigureAwait(false);
    }
}
