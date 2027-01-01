using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record TvRepositoryRequest(string Address,string Route,string Origin="Kodi");
public sealed record TvRepositoryEntry(string Id,string Name,string Kind,string Address);
public sealed record TvRepositoryPage(string Revision,string Origin,string Address,TvRepositoryEntry[] Entries);
public sealed record TvRepositoryPreviewRequest(string RepositoryRevision,string Entry);
public sealed record TvRepositoryImportPreview(string Id,TvImportReview Review);
public sealed record TvRepositoryImportRequest(string Id,string Revision,string[] Selected,bool Confirm=false);

public sealed partial class Engine
{
    private sealed record RemoteRepository(string Root,string Route,TvRepositoryPage Page,DateTimeOffset Until);
    private sealed record RemoteTvPayload(string Root,string Id,string Origin,Uri Address,Uri BaseAddress,bool Archive,byte[] Bytes,
        TvImportReview Review,DateTimeOffset Until);
    private readonly Dictionary<string,RemoteRepository> tvRepositories=[];
    private readonly SemaphoreSlim tvRepositoryWork=new(1,1);
    private RemoteTvPayload? remoteTvPayload;

    private static bool RepositoryAddress(string? value,out Uri address)
    {
        if(!TvLibrary.PublicList(value,out address) || address.Query!="" || address.AbsoluteUri.Length>4096)return false;
        return true;
    }
    private static string? RepositoryKind(Uri address)
    {
        string name=Path.GetFileName(address.AbsolutePath).ToLowerInvariant();
        if(name is "addons.xml" or "addons.xml.gz" or "addon.xml" || address.AbsolutePath.EndsWith('/'))return "Repository";
        if(name.EndsWith(".zip",StringComparison.Ordinal))return "ZIP";
        if(name is "settings.xml" or "baked_in.json" or "playlists.json" or "sources.json" or "presets.json" or "channels.json" or "iptv.json" ||
            name.StartsWith("instance-settings",StringComparison.Ordinal) && name.EndsWith(".xml",StringComparison.Ordinal))return "Configuration";
        if(name.EndsWith(".m3u",StringComparison.Ordinal) || name.EndsWith(".m3u8",StringComparison.Ordinal) ||
            name.EndsWith(".m3u.gz",StringComparison.Ordinal) || name.EndsWith(".m3u8.gz",StringComparison.Ordinal) ||
            name.EndsWith(".pls",StringComparison.Ordinal) || name.EndsWith(".pls.gz",StringComparison.Ordinal) ||
            name.EndsWith(".xspf",StringComparison.Ordinal) || name.EndsWith(".xspf.gz",StringComparison.Ordinal))return "Playlist";
        if(name.EndsWith(".xml",StringComparison.Ordinal) || name.EndsWith(".xml.gz",StringComparison.Ordinal) ||
            name.EndsWith(".xmltv",StringComparison.Ordinal) || name.EndsWith(".xmltv.gz",StringComparison.Ordinal))return "EPG";
        return null;
    }

    private void RequireRepositoryRoute(string route)
    {
        TvLibrary.Require();
        lock(gate)
        {
            RequireNetworkAction("https","fetch");
            if(string.IsNullOrWhiteSpace(route) || route==DirectRoute ||
                !DownloadCandidates().Any(p=>p!=null && p.Id==route && !p.TorrentOnly))
                throw new FormatException(I18n.Diagnostic("Select an active protected tunnel for the online sources.", "00c3701d328d"));
        }
    }

    private async Task<BroadcastResponse> ReadRepository(Uri address,string route,int cap,CancellationToken token,bool asset=false)
    {
        RequireRepositoryRoute(route);
        var result=await ThroughService<BroadcastResponse>(address,(_,_,_)=>throw new IOException(),token,route,
            TimeSpan.FromMinutes(2),jobRoute:true,protectedOperation:(transport,ct)=>
                BroadcastRead(transport.Client,address,cap,ct,allowHttp:true)).ConfigureAwait(false);
        if(!RepositoryAddress(result.Address.AbsoluteUri,out _) && !(asset && TvLibrary.Public(result.Address.AbsoluteUri,out _)))
            throw new IOException(I18n.Diagnostic("The final source address contains unsupported parameters.", "d3d33e1d767a"));
        return result;
    }

    public async Task<TvRepositoryPage> BrowseTvRepository(TvRepositoryRequest request,CancellationToken token)
    {
        RequireRepositoryRoute(request.Route);
        if(request.Origin is not ("Kodi" or "Free TV") || !RepositoryAddress(request.Address,out var address))
            throw new FormatException(I18n.Diagnostic("Specify a public Kodi or Free TV address without additional parameters.", "a34d7a7827b2"));
        string root=Storage.Root;
        string? kind=RepositoryKind(address);
        TvRepositoryEntry[] rows;
        if(kind is "ZIP" or "Playlist" or "EPG" or "Configuration")
            rows=[RepositoryEntry(address,kind,Path.GetFileName(address.AbsolutePath))];
        else
        {
            var result=await ReadRepository(address,request.Route,4*1024*1024,token).ConfigureAwait(false);
            address=result.Address;
            rows=RepositoryEntries(address,result.Bytes,token);
            if(rows.Length==0)throw new IOException(I18n.Diagnostic("No usable repository or list files were found in this overview.", "4f3a82a82289"));
        }
        lock(gate)
        {
            TvLibrary.Require(root);
            RequireRepositoryRoute(request.Route);
            var now=DateTimeOffset.UtcNow;
            if(remoteTvPayload?.Until<=now)remoteTvPayload=null;
            foreach(string key in tvRepositories.Where(pair=>pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())
                tvRepositories.Remove(key);
            if(tvRepositories.Count>=12)tvRepositories.Remove(tvRepositories.MinBy(pair=>pair.Value.Until).Key);
            var page=new TvRepositoryPage(Guid.NewGuid().ToString("N"),request.Origin,address.AbsoluteUri,rows);
            tvRepositories[page.Revision]=new(root,request.Route,page,now.AddMinutes(15));
            return page;
        }
    }

    private static TvRepositoryEntry RepositoryEntry(Uri address,string kind,string label)=>
        new(TvLibrary.Hash(address.AbsoluteUri),TvLibrary.Title(label,150) is {Length:>0} title?title:address.IdnHost,kind,address.AbsoluteUri);

    private static TvRepositoryEntry[] RepositoryEntries(Uri address,byte[] bytes,CancellationToken token)
    {
        if(bytes.Length>1 && bytes[0]==31 && bytes[1]==139)
        {
            using var raw=new MemoryStream(bytes,false);
            using var gzip=new GZipStream(raw,CompressionMode.Decompress);
            bytes=TvLibrary.Limited(gzip,8*1024*1024,token);
        }
        var entries=new Dictionary<string,TvRepositoryEntry>(StringComparer.Ordinal);
        void Add(string? link,string? title=null)
        {
            token.ThrowIfCancellationRequested();
            if(entries.Count>=512 || string.IsNullOrWhiteSpace(link) || link.Length>4096 ||
                link.StartsWith("../",StringComparison.Ordinal) || !Uri.TryCreate(address,link,out var resolved) ||
                resolved.Scheme!=address.Scheme || resolved.Authority!=address.Authority || resolved==address ||
                !RepositoryAddress(resolved.AbsoluteUri,out _) || RepositoryKind(resolved) is not {} kind)return;
            var row=RepositoryEntry(resolved,kind,title??Path.GetFileName(resolved.AbsolutePath.TrimEnd('/')));
            entries.TryAdd(row.Id,row);
        }
        string path=Path.GetFileName(address.AbsolutePath);
        bool xml=path.EndsWith(".xml",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xml.gz",StringComparison.OrdinalIgnoreCase);
        if(xml)
        {
            using var input=new MemoryStream(bytes,false);
            using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                MaxCharactersInDocument=8*1024*1024});
            var document=XDocument.Load(reader);
            var addons=document.Root?.Name.LocalName=="addon"?new[]{document.Root}:document.Root?.Elements()
                .Where(element=>element.Name.LocalName=="addon").Take(512).ToArray()??[];
            foreach(var addon in addons)
            {
                token.ThrowIfCancellationRequested();
                if(addon==null)continue;
                string id=(string?)addon.Attribute("id")??"",version=(string?)addon.Attribute("version")??"";
                string name=(string?)addon.Attribute("name")??id;
                if(path.StartsWith("addons.xml",StringComparison.OrdinalIgnoreCase) && RepositoryPart(id,false) && RepositoryPart(version,true))
                    Add(id+"/"+id+"-"+version+".zip",name+" "+version);
                foreach(var extension in addon.Elements().Where(element=>element.Name.LocalName=="extension" &&
                    (string?)element.Attribute("point")=="xbmc.addon.repository"))
                    foreach(var endpoint in extension.Descendants().Where(element=>element.Name.LocalName is "info" or "datadir").Take(16))
                        Add(endpoint.Value.Trim(),name+" · "+endpoint.Name.LocalName);
            }
        }
        else
        {
            string html;
            try{html=new UTF8Encoding(false,true).GetString(bytes);}
            catch(DecoderFallbackException){html=Encoding.Latin1.GetString(bytes);}
            foreach(Match match in Regex.Matches(html,@"\bhref\s*=\s*(?:""(?<url>[^""]+)""|'(?<url>[^']+)')",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,TimeSpan.FromSeconds(2)))
            {
                Add(WebUtility.HtmlDecode(match.Groups["url"].Value));
                if(entries.Count>=512)break;
            }
        }
        return entries.Values.OrderBy(row=>row.Kind=="Repository"?0:1).ThenBy(row=>row.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool RepositoryPart(string value,bool version)=>value.Length is >0 and <=128 && value is not ("." or "..") &&
        value.All(character=>char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' || version && character=='+');

    public async Task<TvRepositoryImportPreview> PreviewTvRepositoryImport(TvRepositoryPreviewRequest request,CancellationToken token)
    {
        await tvRepositoryWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RemoteRepository repository;TvRepositoryEntry entry;
            lock(gate)
            {
                TvLibrary.Require();
                if(!tvRepositories.TryGetValue(request.RepositoryRevision,out var found) || found.Root!=Storage.Root ||
                    found.Until<=DateTimeOffset.UtcNow)throw new FormatException(I18n.Diagnostic("Reload the source overview.", "68c33166946e"));
                repository=found;
                entry=repository.Page.Entries.FirstOrDefault(row=>row.Id==request.Entry)
                    ??throw new FormatException(I18n.Diagnostic("Select a file from the source overview.", "09f656c7658f"));
                if(entry.Kind=="Repository")throw new FormatException(I18n.Diagnostic("First open the selected repository overview.", "08711135d1c6"));
                remoteTvPayload=null;
            }
            var address=new Uri(entry.Address);
            int limit=entry.Kind switch{"Playlist"=>TvLibrary.PlayMax,"Configuration"=>2*1024*1024,_=>32*1024*1024};
            var result=await ReadRepository(address,repository.Route,limit,token,asset:true).ConfigureAwait(false);
            var baseAddress=new Uri(result.Address.GetLeftPart(UriPartial.Path));
            var reviewed=await Task.Run(()=>TvLibrary.PreviewRemoteImport(result.Bytes,address,baseAddress,repository.Page.Origin,
                entry.Kind=="ZIP",token),token).ConfigureAwait(false);
            lock(gate)
            {
                TvLibrary.Require(repository.Root);
                if(!tvRepositories.TryGetValue(repository.Page.Revision,out var current) || current!=repository)
                    throw new FormatException(I18n.Diagnostic("The source overview has been changed.", "715744fa56c5"));
                string id=Guid.NewGuid().ToString("N");
                remoteTvPayload=new(repository.Root,id,repository.Page.Origin,address,baseAddress,entry.Kind=="ZIP",result.Bytes,reviewed,
                    DateTimeOffset.UtcNow.AddMinutes(10));
                return new(id,reviewed);
            }
        }
        finally{tvRepositoryWork.Release();}
    }

    public async Task<TvImport> ApplyTvRepositoryImport(TvRepositoryImportRequest request,CancellationToken token)
    {
        await tvRepositoryWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RemoteTvPayload payload;
            lock(gate)
            {
                TvLibrary.Require();
                if(remoteTvPayload?.Until<=DateTimeOffset.UtcNow)remoteTvPayload=null;
                if(!request.Confirm || remoteTvPayload is not {} found || found.Id!=request.Id || found.Root!=Storage.Root ||
                    found.Until<=DateTimeOffset.UtcNow || found.Review.Revision!=request.Revision ||
                    request.Selected==null || request.Selected.Length==0)
                    throw new FormatException(I18n.Diagnostic("Re-check the selected sources and confirm the adoption.", "c1248c28347e"));
                payload=found;remoteTvPayload=null;
            }
            return await Task.Run(()=>TvLibrary.ApplyRemoteImport(payload.Bytes,payload.Address,payload.BaseAddress,payload.Origin,payload.Archive,
                request.Revision,request.Selected,token),token).ConfigureAwait(false);
        }
        finally{tvRepositoryWork.Release();}
    }
}
