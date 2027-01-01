using MultiTunnelDL.Core;
using System.Security.Cryptography;

internal static partial class ReviewChecks
{
    private static async Task<string> Ask(Func<Task> callback)
    {
        try{await callback();}
        catch(ReleaseReviewNeeded e){return e.Revision;}
        throw new IOException("Missing decision for unknown content");
    }
    private static async Task Denied(Func<Task> callback)
    {
        try{await callback();}
        catch(ReleaseReviewNeeded){throw new IOException("Tried to override a known alert");}
        catch(IOException){return;}
        throw new IOException("Missing enforcement");
    }

    internal static async Task Release(string folder)
    {
        var ct=CancellationToken.None;
        string source=Path.Combine(folder,"source.zip"),other=Path.Combine(folder,"extra.bin"),
            unpacked=Path.Combine(folder,"unpacked"),target=Path.Combine(unpacked,"target.bin");
        Directory.CreateDirectory(unpacked);
        byte[] input=[4,5,6,7,8],output=[51,52,53];
        await File.WriteAllBytesAsync(source,input);
        await File.WriteAllBytesAsync(target,output);
        await File.WriteAllBytesAsync(other,[9,8,7,6]);
        var checksum=Convert.ToHexStringLower(SHA256.HashData(input));
        var origin=Job("archive",source);
        origin.Archive=new("finished",unpacked)
        {
            InputReceipts=[new("source.zip","finished",unpacked,1,0,0,3,DateTimeOffset.UtcNow){SourceDigests=[checksum]}]
        };
        var file=Job("output",target);
        var third=Job("third",other);
        await using(var engine=Start(origin,file,third))
        {
            Need(!engine.RequireReleaseReview,"unexpected default");
            var view=await engine.InspectContent(new(file.Id),ct);
            var key=view.Identity.Key;
            engine.SetReleaseReview(true);
            var revision=await Ask(()=>engine.PrepareContentShares(file.Id,key,["gnutella"],ct));
            await Ask(()=>engine.AddEd2kShares([other],ct,revision));
            await engine.ScanFile(file.Id,(_,_)=>Task.FromResult("no-findings"),ct);
            var fresh=await Ask(()=>engine.AddEd2kShares([target],ct,revision));
            Need(fresh!=revision,"decision reused beyond scope");
            var grant=engine.ApproveContentTarget(file.Id,key,"ed2k",true,fresh);
            Need(engine.ContentGrants().Length==1,"explicit one-use");
            await engine.ScanFile(origin.Id,(_,_)=>Task.FromResult("alert-or-error"),ct);
            await Denied(()=>engine.RunContentGrant(grant.Id,ct));
            Need(engine.Ed2kShares().Length==0 && engine.ContentGrants().Length==0,"late alert");
            await Denied(()=>engine.PrepareContentShares(file.Id,key,["gnutella"],ct,fresh));
            engine.SetReleaseReview(false);
            await Denied(()=>engine.AddGnutellaShares([target],ct));
            await Denied(()=>engine.AddEd2kShares([source],ct));
            engine.SetTaskChecksum(third.Id,"SHA256:"+new string('a',64));
            await Denied(()=>engine.AddEd2kShares([other],ct));
            engine.SetTaskChecksum(third.Id,null);
            engine.SetReleaseReview(true);
            var ticket=await Ask(()=>engine.AddGnutellaShares([other],ct));
            await File.WriteAllBytesAsync(other,[9,8,7,7]);
            await Ask(()=>engine.AddGnutellaShares([other],ct,ticket));
            await engine.ScanFile(third.Id,(_,_)=>Task.FromResult("no-findings"),ct);
            await engine.AddGnutellaShares([other],ct);
            Need(engine.GnutellaShares().Single().Path==other,"no-finding path");
        }
        await using(var restored=new Engine(false,false,offlineFixture:true))
        {
            Need(restored.RequireReleaseReview,"persistence");
            File.Delete(source);
            await Denied(()=>restored.AddEd2kShares([target],ct));
            Need(restored.Ed2kShares().Length==0,"lost archive finding");
        }
        Console.WriteLine("Release: mandatory integrity, grant invalidation, hash-specific exception, vault persistence, archive and output gating passed.");
    }
}
