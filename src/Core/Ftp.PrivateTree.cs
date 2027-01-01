namespace MultiTunnelDL.Core;

internal static partial class Ftp
{
    internal static string PrivateTreeChild(PrivateFtpProfile profile,string root,string relative)=>
        PrivateResource(profile,relative==""?root:root.TrimEnd('/')+"/"+LocalSendProtocol.RelativeName(relative));
    internal static string PrivateParent(string path)=>path.LastIndexOf('/')<=0?"/":path[..path.LastIndexOf('/')];

    internal sealed partial class PrivateSession
    {
        internal async Task<PrivateFtpEntry[]> ReadTree(string requested,CancellationToken token)
        {
            string root=PrivateResource(profile,requested);
            string? modified=null;
            if(root!=profile.Root)
            {
                var parent=await List(PrivateParent(root),token,true).ConfigureAwait(false);
                var entry=parent.Entries.SingleOrDefault(item=>item.Path==root);
                if(entry==null||!entry.Directory)throw new IOException(I18n.Diagnostic("The FTP source folder is not available.", "77845de95254"));
                modified=entry.Modified;
            }
            var result=new List<PrivateFtpEntry>{new(root,"",true,null,modified)};
            var pending=new Stack<(string Path,string Relative)>();pending.Push((root,""));
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
            while(pending.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();RequireActive();
                var listing=await List(folder.Path,token,true).ConfigureAwait(false);
                foreach(var item in listing.Entries)
                {
                    string name=LocalSendProtocol.RelativeName(folder.Relative==""?item.Name:folder.Relative+"/"+item.Name);
                    string path=PrivateTreeChild(profile,root,name);
                    if(result.Count>=1024||!names.Add(name)||!item.Directory&&item.Bytes==null||item.Path!=path)
                        throw new IOException(I18n.Diagnostic("The FTP folder is too large, ambiguous or contains files without size.", "d750b1907363"));
                    result.Add(item with{Name=name,Path=path});
                    if(item.Directory)pending.Push((path,name));
                }
            }
            return result.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
        }
        internal async Task EnsureNewTreeTarget(string path,CancellationToken token)
        {
            path=PrivateResource(profile,path);
            if(path==profile.Root)throw new FormatException(I18n.Diagnostic("Select a new FTP subfolder.", "d5a924e321e8"));
            var parent=await List(PrivateParent(path),token,true).ConfigureAwait(false);
            if(parent.Entries.Any(item=>item.Name.Equals(path.Split('/')[^1],StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("The FTP target is already in place.", "a2d3a96d1b64"));
        }
        internal async Task CreateTreeFolder(string path,CancellationToken token)
        {
            await EnsureNewTreeTarget(path,token).ConfigureAwait(false);RequireActive();
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await Command(control,"MKD "+path,257,deadline.Token).ConfigureAwait(false);
        }
        internal async Task PublishTree(string stage,string target,CancellationToken token)
        {
            stage=PrivateResource(profile,stage);target=PrivateResource(profile,target);
            await EnsureNewTreeTarget(target,token).ConfigureAwait(false);RequireActive();
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                await Command(control,"RNFR "+stage,350,deadline.Token).ConfigureAwait(false);
            }
            // A compatible private receiver may review the entire folder and
            // verify its staged file hashes before acknowledging publication.
            await Command(control,"RNTO "+target,250,token).ConfigureAwait(false);
        }
    }
}
