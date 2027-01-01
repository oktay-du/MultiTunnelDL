using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record TaskRouteRequest(string Id,string? Revision=null,string? Choice=null);
public sealed record TaskRouteOption(string Key,bool Selected,bool Offline,bool Slow,bool Active,
    string Evidence,bool Eligible)
{
    // Human-readable profile labels, accounts and addresses are desktop-only.
    [JsonIgnore] public IntakeRoute Local {get;init;}=null!;
}
public sealed record TaskRouteView(string Status,string Assignment,string Revision,bool Editable,TaskRouteOption[] Options);

public sealed partial class Engine
{
    public void SetReviewedTransferState(string id,string revision,string action)
    {
        lock(gate)
        {
            var current=TaskRoutes(new(id));
            if(current.Revision!=revision)throw new FormatException(I18n.Diagnostic("The mandate has changed.", "fcac4da200f5"));
            bool valid=action switch{
                "pause"=>current.Status is "waiting" or "running",
                "resume"=>current.Status=="paused" && (current.Assignment=="automatic" ||
                    current.Options.Any(x=>x.Selected && x.Eligible)),
                _=>false
            };
            if(!valid)throw new FormatException(I18n.Diagnostic("The order is not ready for this action.", "76226bcf45a9"));
            JobAction(id,action);
        }
    }

    // Stable order and an optimistic concurrency check prevent applying a different profile
    // after the list was rearranged. A pinned route change never resumes a paused job.
    public TaskRouteView TaskRoutes(TaskRouteRequest request)
    {
        lock(gate)
        {
            int index=state.Jobs.FindIndex(j=>j.Id==request.Id);
            if(index<0)throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var view=Read(state.Jobs[index]);
            if(request.Choice==null && request.Revision==null)return view;
            if(!view.Editable)throw new FormatException(I18n.Diagnostic("Stop the job first and update the display.", "f0efc85d9652"));
            if(request.Revision!=view.Revision)throw new FormatException(I18n.Diagnostic("The route selection has changed. Please check again.", "433c4ef58311"));
            var choice=view.Options.SingleOrDefault(o=>o.Key==request.Choice);
            if(choice is not {Eligible:true})throw new FormatException(I18n.Diagnostic("This route cannot be assigned here.", "6415be5def5e"));
            if(choice.Selected)return view;
            StoreDownloadRoute(index,choice.Local.Id,false);
            return Read(state.Jobs[index]);
        }

        TaskRouteView Read(DownloadItem job)
        {
            var status=TaskStatus(job);
            bool editable=status=="paused" && !running.ContainsKey(job.Id);
            var rows=status is "finished" or "conflict" or "skipped"?Array.Empty<IntakeRoute>():
                DownloadRouteOptions(job.Id).OrderBy(r=>r.Id,StringComparer.Ordinal).ToArray();
            var choices=rows.Select((r,i)=>{
                bool allowed=r.Id is not (DirectRoute or NativeWindowsRoute or LauncherWindowsVpn);
                string evidence=r.Capability?.Status switch{"ok"=>"confirmed","failed"=>"failed",_=>"unknown"};
                return new TaskRouteOption($"r{i+1}",r.Id==job.RequiredRoute,r.Offline,r.Slow,r.InUse,
                    evidence,allowed && !r.Offline && evidence!="failed"){Local=r};
            }).ToArray();
            string mode=job.RequiredRoute switch{
                null=>"automatic",DirectRoute or NativeWindowsRoute or LauncherWindowsVpn=>"windows",
                _ when !choices.Any(o=>o.Selected && !o.Offline)=>"unavailable",_=>"pinned"
            };
            var byId=state.Profiles.ToLookup(p=>p.Id,StringComparer.Ordinal);
            // Never build a second serialized copy of all private profile data.
            static string Digest(string value)
            {
                var bytes=System.Runtime.InteropServices.MemoryMarshal.AsBytes(value.AsSpan());
                return Convert.ToHexString(SHA256.HashData(bytes));
            }
            var stamp=JsonSerializer.SerializeToUtf8Bytes(new{
                job.Id,job.Kind,job.RequiredRoute,status,editable,
                Options=choices.Select(o=>new{o.Key,o.Local.Id,o.Local.Name,o.Local.Account,o.Evidence,o.Eligible,o.Offline,
                    Profile=byId[o.Local.Id].Select(p=>new{p.Type,Fingerprint=Digest(p.Data),p.Enabled})})
            });
            string revision;
            try{revision=Convert.ToHexString(SHA256.HashData(stamp));}
            finally{CryptographicOperations.ZeroMemory(stamp);}
            return new(status,mode,revision,editable,choices);
        }
    }
}
