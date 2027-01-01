using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

public sealed record TorrentHttpsRequest(string Id,string? Revision=null,string? Choice=null);
internal sealed record HttpsBinding(string SourceId,int Index,string Version);
public sealed record TorrentHttpsChoice(string Key,string File,string Domain,long Length,bool Selected);
public sealed record TorrentHttpsView(string Revision,bool Editable,bool Attached,TorrentHttpsChoice[] Options);

public sealed partial class Engine
{
    private static bool DirectCandidate(DownloadItem job)
    {
        if(job.Kind!="http" || job.Total is not >0 || job.Plugin!=null || job.Builtin!=null || job.BrowserOrigin!=null ||
            job.SelectedProvider!=null || job.SharingStopped || Protection(job)!="local" ||
            !Uri.TryCreate(job.Url,UriKind.Absolute,out var uri) || !PublicPluginUrl(uri) || uri.Query!="" ||
            uri.AbsolutePath.EndsWith('/') || uri.Fragment!="" || uri.UserInfo!="" || uri.Scheme!="https")return false;
        return job.ResumeTag==null || EntityTagHeaderValue.TryParse(job.ResumeTag,out var tag) && !tag.IsWeak && tag.Tag!="*";
    }

    private bool AllowDirect(DownloadItem t,DownloadItem source)=>
        t.Kind=="torrent" && !t.SharingStopped && !Confidential(t) && DirectCandidate(source) &&
        t.TorrentSelection==null && string.IsNullOrEmpty(t.AccountName) && t.BiglyBtProfile==null &&
        (source.RequiredRoute==null || source.RequiredRoute==t.RequiredRoute) &&
        !PrivateTarget(t,"https") && !PrivateTarget(source,"torrent") &&
        NetworkPermits(state.Settings,"https","fetch") && NetworkPermits(state.Settings,"https","sources") &&
        NetworkPermits(state.Settings,"torrent","sources") && NetworkPermits(state.Settings,"torrent","fetch");

    private static string BindingVersion(DownloadItem t,DownloadItem source,string hash,int index)=>
        SearchSourceRevision(new {t.Id,source=source.Id,source.Url,source.ResumeTag,source.Total,source.RequiredRoute,
            torrentRoute=t.RequiredRoute,hash,index,t.SharingRevision,from=source.SharingRevision});

    // Only references an existing job. The candidate URL never enters public torrent metadata.
    public TorrentHttpsView TorrentHttps(TorrentHttpsRequest request)
    {
        lock(gate)
        {
            var job=state.Jobs.Find(j=>j.Id==request.Id && j.Kind=="torrent")??throw new IOException(I18n.Diagnostic("Torrent order is missing.", "0105ecda2210"));
            bool editable=!running.ContainsKey(job.Id) && !IsLibraryDownload(job);
            var matches=new Dictionary<string,HttpsBinding>();
            var choices=new List<TorrentHttpsChoice>();
            if(job.TorrentData!=null && !IsLibraryDownload(job) && Protection(job)=="local" &&
                TorrentBytes(job) is {} data)
            {
                var info=Torrent.InspectProfileMetainfo(data,job.TorrentPreferV2);
                if(!info.Private)
                {
                    var bySize=info.Files.Files.Where(f=>f.Length>0).ToLookup(f=>f.Length);
                    foreach(var source in state.Jobs.Where(s=>AllowDirect(job,s)))
                    {
                        foreach(var f in bySize[source.Total!.Value])
                        {
                            if(!Path.GetFileName(f.Path).Equals(TaskName(source),StringComparison.OrdinalIgnoreCase))continue;
                            var key=BindingVersion(job,source,info.Files.InfoHash,f.Index);
                            var binding=new HttpsBinding(source.Id,f.Index,key);
                            if(!matches.TryAdd(key,binding))continue;
                            choices.Add(new(key,f.Path,new Uri(source.Url).IdnHost,f.Length,job.HttpsMirror==binding));
                            if(choices.Count>=64)break;
                        }
                        if(choices.Count>=64)break;
                    }
                }
            }
            var revision=SearchSourceRevision(new {job.Id,job.HttpsMirror,options=choices.Select(c=>c.Key)});
            if(request.Choice==null)return new(revision,editable,job.HttpsMirror!=null,choices.ToArray());
            if(!editable || request.Revision!=revision)throw new IOException(I18n.Diagnostic("First pause torrent and reopen selection.", "234d1c0e4281"));
            var newBinding=request.Choice=="off"?null:matches.GetValueOrDefault(request.Choice) ??
                throw new IOException(I18n.Diagnostic("Assignment is no longer available.", "420986f42bb7"));
            var prior=job.HttpsMirror;
            job.HttpsMirror=newBinding;
            try{Storage.Save(state);}catch{job.HttpsMirror=prior;throw;}
            return TorrentHttps(new(request.Id));
        }
    }

    private Torrent.DirectSource? ResolveDirect(DownloadItem t)
    {
        if(t.HttpsMirror is not {} link || state.Jobs.Find(s=>s.Id==link.SourceId) is not {} source)return null;
        try
        {
            if(!AllowDirect(t,source) || Protection(t)!="local" || TorrentBytes(t) is not {} data)return null;
            var meta=Torrent.InspectProfileMetainfo(data,t.TorrentPreferV2);
            if(meta.Private || (uint)link.Index>=(uint)meta.Files.Files.Length || meta.Files.Files[link.Index].Length!=source.Total)return null;
            bool Current()
            {
                lock(gate)return state.Jobs.Contains(t) && state.Jobs.Contains(source) && t.HttpsMirror==link &&
                    AllowDirect(t,source) && BindingVersion(t,source,meta.Files.InfoHash,link.Index)==link.Version;
            }
            return Current()?new(meta.Files.InfoHash,link.Index,source.Total!.Value,new(source.Url),source.ResumeTag,Current):null;
        }
        catch(Exception error) when(ContentError(error)){return null;}
    }
}

