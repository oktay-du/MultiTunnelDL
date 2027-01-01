using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

// DFS can redirect an I/O operation to a different server. Every storage
// target must already be an explicitly selected, saved private SMB profile.
// A referral supplies only a namespace mapping, never an address or credential.
internal static class SmbDfsAccess
{
    private sealed record Candidate(SmbProfile Service,string Path,SmbResolvedTarget[] Chain);
    internal sealed record Resolved(SmbSession Session,string Path,SmbWire.Opened? Opened,SmbResolvedTarget[] Chain,
        Func<bool> Allowed):IAsyncDisposable
    {
        internal SmbResolvedTarget Target=>Chain[^1];
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }

    internal static string NamespacePath(SmbProfile service,string path)=>
        "\\"+service.Server+"\\"+service.Share+(path.Length==0?"":"\\"+path.Replace('/','\\'));

    private static SmbResolvedTarget Target(SmbProfile service,string path)=>
        new(service.Id,service.Peer,service.Server,service.Share,path);

    internal static async Task<SmbDfsResult> Query(SmbProfile service,LocalLink link,IPAddress peer,string path,
        bool requireEncryption,bool allowLegacy,Func<bool> allowed,CancellationToken token)
    {
        string requested=NamespacePath(service,SmbClient.Resource(service,path));
        await using var ipc=await SmbSession.Connect(link,peer,service.Port,"IPC$",service.Server,service.User,service.Domain,
            service.Secret,allowLegacy,requireEncryption,service.ServerId,allowed,token,ipc:true,
            authentication:service.Authentication,allowWindowsAuthentication:service.AllowWindowsAuthentication).ConfigureAwait(false);
        byte[] reply=await ipc.DfsReferral(requested,token).ConfigureAwait(false);
        return SmbDfs.Parse(requested,reply);
    }

    internal static async Task<Resolved> Open(SmbProfile root,LocalLink initialLink,IPAddress initialPeer,
        SmbProfile[] approved,string path,bool directory,bool upload,Func<SmbProfile,bool> allowed,CancellationToken token)
    {
        path=SmbClient.Resource(root,path);
        var queue=new Queue<Candidate>();
        queue.Enqueue(new(root,path,[Target(root,path)]));
        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Exception? last=null;
        for(int attempt=0;queue.Count>0&&attempt<12;attempt++)
        {
            token.ThrowIfCancellationRequested();
            if(!allowed(root))throw new OperationCanceledException(I18n.Diagnostic("The SMB release has been changed.", "8fd3e182441c"));
            var candidate=queue.Dequeue();var service=candidate.Service;
            if(!visited.Add(service.Id+"\0"+candidate.Path)||candidate.Chain.Length>5)continue;
            LocalLink? link=null;IPAddress? peer=null;
            SmbSession? session=null;
            bool retained=false;
            bool policy()=>allowed(root)&&allowed(service);
            bool permit()=>policy()&&link?.Available()==true;
            bool encryption=root.RequireEncryption||service.RequireEncryption;
            bool legacy=root.AllowLegacy&&service.AllowLegacy&&!encryption;
            try
            {
                if(!allowed(service))throw new IOException(I18n.Diagnostic("A confirmed DFS profile has been changed.", "9a13ae688835"));
                link=service.Id==root.Id?initialLink:LocalLink.Select(service.Adapter,service.AdapterId);
                peer=service.Id==root.Id?initialPeer:link.Peer(service.Peer);
                var effective=service with{RequireEncryption=encryption,AllowLegacy=legacy};
                session=await SmbClient.Open(effective,link,peer,policy,token).ConfigureAwait(false);
                SmbWire.Opened? opened=null;
                if(approved.Length>0)
                {
                    // Resolve before any write. For a preflight upload, only
                    // the parent directory's attributes are needed.
                    opened=await session.OpenFile(upload?SmbClient.Parent(candidate.Path):candidate.Path,
                        upload||directory,false,token,attributesOnly:upload).ConfigureAwait(false);
                    if(upload)
                    {await session.Close(opened.FileId,token).ConfigureAwait(false);opened=null;}
                }
                if(!directory)await session.AttachChannels(effective,token).ConfigureAwait(false);
                if(!session.AnyChannelAvailable)throw new IOException(I18n.Diagnostic("No confirmed SMB channel is reachable.", "eb5d86f5ad39"));
                var resolvedSession=session;
                retained=true;
                return new(resolvedSession,candidate.Path,opened,candidate.Chain,()=>policy()&&resolvedSession.AnyChannelAvailable);
            }
            catch(SmbSession.SmbStatusException error)when(error.Status==SmbWire.PathNotCovered&&approved.Length>0&&
                link!=null&&peer!=null&&permit()&&!token.IsCancellationRequested)
            {
                if(session!=null){await session.DisposeAsync().ConfigureAwait(false);session=null;}
                try
                {
                    var referral=await Query(service,link,peer,candidate.Path,encryption,legacy,permit,token).ConfigureAwait(false);
                    string prefix=NamespacePath(service,"");
                    if(!referral.Matched.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                        referral.Matched.Length>prefix.Length&&referral.Matched[prefix.Length]!='\\')
                        throw new IOException(I18n.Diagnostic("The DFS reference does not match the requested namespace.", "c7007196d63c"));
                    int added=0;
                    foreach(var target in referral.Targets.Where(target=>target.StorageServer||target.ReferralServer))
                    {
                        foreach(var next in approved.Where(profile=>profile.Server.Equals(target.Server,StringComparison.OrdinalIgnoreCase)&&
                            profile.Share.Equals(target.Share,StringComparison.OrdinalIgnoreCase)))
                        {
                            if(!allowed(next)||candidate.Chain.Length>=5)continue;
                            string nextPath;
                            try{nextPath=SmbClient.Resource(next,target.Path);}
                            catch(FormatException){continue;}
                            if(visited.Contains(next.Id+"\0"+nextPath))continue;
                            if(queue.Count>=24)break;
                            queue.Enqueue(new(next,nextPath,[..candidate.Chain,Target(next,nextPath)]));added++;
                        }
                    }
                    if(added==0)last=new IOException(I18n.Diagnostic("The DFS reference does not have a suitable confirmed target profile.", "e5d9889dc51d"));
                }
                catch(Exception failure)when(!token.IsCancellationRequested&&failure is IOException or SocketException or FormatException or OperationCanceledException)
                {last=failure;}
            }
            catch(Exception failure)when(candidate.Chain.Length>1&&!token.IsCancellationRequested&&
                failure is IOException or SocketException or FormatException or OperationCanceledException)
            {last=failure;}
            finally
            {
                if(!retained&&session!=null)await session.DisposeAsync().ConfigureAwait(false);
            }
        }
        throw new IOException(I18n.Diagnostic("No confirmed DFS target could be used.", "1660bfd44214"),last);
    }
}
