namespace MultiTunnelDL.Core;

public sealed record AppleUsbAppArchive(string Identifier,string Name,string Version,string Build,AppleAfcEntry? File=null);
public sealed record AppleUsbArchiveList(string Serial,AppleUsbAppArchive[] Archives);
public sealed record AppleUsbAppActionRequest(string Serial,string Action,string Identifier,string? PairRecordPath=null,
    string ArchiveType="all",bool ReplaceExisting=false,bool Confirm=false,string? Revision=null);
public sealed record AppleUsbAppActionReview(string Revision,string Serial,string Action,string Identifier,AppleUsbApp? Installed,
    AppleUsbAppArchive? Archive,string ArchiveType,bool ReplaceExisting);

internal sealed partial class AppleUsbSession
{
    private static string BundleId(string identifier)
    {
        if(identifier.Length is <1 or >256||!identifier.All(ch=>char.IsAsciiLetterOrDigit(ch)||ch is '.' or '-')||
            identifier is "." or ".."||identifier.StartsWith('.')||identifier.EndsWith('.')||identifier.Contains("..",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Select a valid Apple App Bundle ID.", "138ea082a2b2"));
        return identifier;
    }
    internal async Task<AppleUsbArchiveList> AppArchives(CancellationToken token)
    {
        await using var proxy=await StartService("com.apple.mobile.installation_proxy",token).ConfigureAwait(false);
        await Send(proxy,new(){{"Command","LookupArchives"}},token).ConfigureAwait(false);
        var archived=new Dictionary<string,AppleUsbAppArchive>(StringComparer.Ordinal);
        bool complete=false;
        for(int message=0;message<512;message++)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            var reply=await Receive(proxy,token).ConfigureAwait(false);Check(reply);
            if(AppleUsbMux.Value(reply,"LookupResult") is Dictionary<string,object?> values)
                foreach(var item in values)
                {
                    string id;
                    try{id=BundleId(item.Key);}
                    catch(FormatException){continue;}
                    if(item.Value is not Dictionary<string,object?> metadata)continue;
                    string name=AppleUsbMux.String(metadata,"CFBundleDisplayName");
                    if(name.Length==0)name=AppleUsbMux.String(metadata,"CFBundleName");
                    archived[id]=new(id,TvLibrary.Title(name.Length==0?id:name,160),
                        TvLibrary.Title(AppleUsbMux.String(metadata,"CFBundleShortVersionString"),64),
                        TvLibrary.Title(AppleUsbMux.String(metadata,"CFBundleVersion"),64));
                    if(archived.Count>10000)throw new IOException(I18n.Diagnostic("The Apple app archive list is too big.", "418f7c1f646b"));
                }
            if(AppleUsbMux.String(reply,"Status")=="Complete"){complete=true;break;}
        }
        if(!complete)throw new IOException(I18n.Diagnostic("The Apple device does not report a complete archive list.", "1b8ede93948b"));
        if(archived.Count==0)return new(device.Serial,[]);
        var result=archived.Values.OrderBy(value=>value.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        try
        {
            await using var afc=await OpenAfc(null,token).ConfigureAwait(false);
            for(int index=0;index<result.Length;index++)
            {
                var item=result[index];
                string path="/ApplicationArchives/"+item.Identifier+".zip";
                // Archive metadata is still meaningful when AFC cannot expose the ZIP.
                AppleAfcEntry? file=await afc.Find(path,token).ConfigureAwait(false);
                result[index]=item with{File=file is {Kind:"file",Bytes:>=0}?file:null};
            }
        }
        catch(IOException)when(allowed()&&!token.IsCancellationRequested){}
        return new(device.Serial,result);
    }
    internal async Task<(bool Applied,string? Error)> AppAction(string action,string identifier,string archiveType,
        Action sent,Action<string,int?> progress,CancellationToken token)
    {
        identifier=BundleId(identifier);
        var options=new Dictionary<string,object?>();
        string command=action switch{"uninstall"=>"Uninstall","archive"=>"Archives","restore"=>"Restore","delete-archive"=>"RemoveArchive",
            _=>throw new FormatException(I18n.Diagnostic("Unknown Apple app action.", "e3bec5772897"))};
        if(archiveType is not ("all" or "application" or "documents"))
            throw new FormatException(I18n.Diagnostic("Select a supported archive type.", "f5986e3b7f11"));
        if(action=="archive")options["SkipUninstall"]=true;
        if(action is "archive" or "restore")
        {
            if(archiveType=="application")options["ArchiveType"]="ApplicationOnly";
            else if(archiveType=="documents")options["ArchiveType"]="DocumentsOnly";
        }
        await using var proxy=await StartService("com.apple.mobile.installation_proxy",token).ConfigureAwait(false);
        if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
        token.ThrowIfCancellationRequested();sent();
        await Send(proxy,new(){{"Command",command},{"ApplicationIdentifier",identifier},{"ClientOptions",options}},token).ConfigureAwait(false);
        for(int message=0;message<4096;message++)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Apple device access has been revoked.", "33b92326f14a"));
            var reply=await Receive(proxy,token).ConfigureAwait(false);
            string error=AppleUsbMux.String(reply,"Error");
            if(error.Length>0)return(false,TvLibrary.Title(error+" · "+AppleUsbMux.String(reply,"ErrorDescription"),240));
            string status=AppleUsbMux.String(reply,"Status");long percent=AppleUsbMux.Number(reply,"PercentComplete");
            progress(TvLibrary.Title(status,80),percent is >=0 and <=100?(int)percent:null);
            if(status=="Complete")return(true,null);
            if(status=="Failure"||AppleUsbMux.String(reply,"Result")=="Failure")return(false,"The Apple device has rejected the app action.");
        }
        throw new IOException(I18n.Diagnostic("The Apple app action does not report a closure.", "f35ddecb0ca4"));
    }
}
