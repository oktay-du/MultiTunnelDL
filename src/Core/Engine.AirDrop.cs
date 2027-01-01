using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record AirDropDiscoveryRequest(string Adapter,string? AdapterId=null,int Seconds=10,bool AllowLan=false,bool Confirm=false,bool Wake=false,
    bool UseAppleIdentity=false);
public sealed record AirDropPeerRequest(string Adapter,string Receiver,int Port=8770,string? AdapterId=null,bool AllowLan=false,
    bool Confirm=false,int? Flags=null,bool UseAppleIdentity=false);
public sealed record AirDropSendRequest(string Adapter,string Receiver,int Port,string Fingerprint,string? AdapterId=null,
    string Name="MultiTunnelDL",string[]? Items=null,string[]? Paths=null,string[]? Folders=null,string[]? Links=null,
    int? ReceiverFlags=null,string Format="auto",string Framing="auto",bool AllowLan=false,string? Revision=null,bool Confirm=false,bool UseAppleIdentity=false);
public sealed record AirDropSendReview(string Revision,string Adapter,string AdapterId,string Receiver,int Port,string Fingerprint,
    AirDropFileOffer[] Offers,LocalSendFile[] Files,string[] Folders,string[] Links,long Bytes,string Format,string Framing,bool UseAppleIdentity=false);
public sealed record AirDropSendStatus(string? Id=null,string State="idle",string? Receiver=null,string? File=null,long Bytes=0,
    long TotalBytes=0,int Completed=0,int Total=0,string? Issue=null);

public sealed partial class Engine
{
    private sealed record AirDropSelection(WindowsShareSelection Source,string Name);
    private sealed record AirDropDraft(AirDropSendReview View,LocalLink Link,IPAddress Peer,AirDropSelection[] Files,string Name,string Profile,
        AirDropAppleIdentity? Identity);
    private sealed class AirDropOperation(string id,CancellationTokenSource cancellation)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Cancellation=cancellation;
        internal Task? Work;
    }
    private AirDropOperation? airDropOperation;
    private AirDropSendStatus airDropSendStatus=new();
    private AirDropReceiver? airDropReceiver;
    private readonly SemaphoreSlim airDropReceiveActions=new(1,1);
    private sealed record AirDropReceiveDraft(AirDropReceiveReview View,LocalLink Link,IPAddress? Sender,string Directory,
        string? SenderFingerprint,string Profile,AirDropAppleIdentity? Identity,AirDropContact[] Contacts);

    public static LocalLinkAdapter[] DeviceLinkAdapters()
    {
        TvLibrary.Require();
        return LocalLink.Adapters();
    }
    public static AirDropRadioStatus AirDropRadio()
    {
        TvLibrary.Require();
        return WindowsRadioInventory.AirDrop();
    }
    private static LocalLink AirDropLink(string adapter,string? adapterId,bool allowLan)
    {
        var link=LocalLink.Select(adapter,adapterId);
        bool awdl=NativeAwdlProvider.IsLink(link.View);
        if(!awdl && !allowLan)throw new FormatException(I18n.Diagnostic("Select IPv6 AWDL interface or explicitly allow LAN-compatible AirDrop mode.", "30a3bb898fc2"));
        if(link.IsIpv6 && !link.Address.IsIPv6LinkLocal)throw new FormatException(I18n.Diagnostic("AirDrop requires a local IPv6 address.", "f8bd7e2f4ce3"));
        return link;
    }
    public async Task<AirDropPeer[]> DiscoverAirDrop(AirDropDiscoveryRequest request,CancellationToken token)
    {
        TvLibrary.Require();RequireNetworkAction("https","fetch");
        if(offlineFixture || !request.Confirm || request.Seconds is <3 or >30)throw new FormatException(I18n.Diagnostic("Confirm the local AirDrop device search.", "676f034bc3ef"));
        var link=AirDropLink(request.Adapter,request.AdapterId,request.AllowLan);
        string profile=Storage.Root;
        AirDropAppleIdentity? identity;AirDropContact[] contacts;
        lock(gate){identity=AirDropIdentity(state,request.UseAppleIdentity);contacts=state.AirDropContacts.ToArray();}
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!operation.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==profile && AllowsNetworkAction("https","fetch")&&AirDropIdentityCurrent(identity);
        using var beacon=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        var wake=request.Wake?TryBluetoothWake("airdrop",request.Seconds,beacon.Token):null;
        AirDropPeer[] candidates;
        try{candidates=await AirDropMdns.Discover(link,request.Seconds,Allowed,operation.Token).ConfigureAwait(false);}
        finally
        {
            await beacon.CancelAsync().ConfigureAwait(false);
            if(wake!=null)await wake.ConfigureAwait(false);
        }
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var slots=new SemaphoreSlim(4,4);
        async Task<AirDropPeer?> Inspect(AirDropPeer candidate)
        {
            try
            {
                await slots.WaitAsync(timeout.Token).ConfigureAwait(false);
                try{return await AirDropTransport.Inspect(link,candidate,Allowed,timeout.Token,identity,contacts).ConfigureAwait(false);}
                finally{slots.Release();}
            }
            catch(Exception error)when(error is IOException or FormatException or System.Net.Sockets.SocketException or
                System.Security.Authentication.AuthenticationException or OperationCanceledException){return null;}
        }
        var found=await Task.WhenAll(candidates.Select(Inspect)).ConfigureAwait(false);
        operation.Token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
        if(!Allowed())throw new IOException(I18n.Diagnostic("AirDrop device detection has been terminated.", "a83d142781c5"));
        return found.OfType<AirDropPeer>().OrderBy(peer=>peer.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    public async Task<AirDropPeer> InspectAirDropPeer(AirDropPeerRequest request,CancellationToken token)
    {
        TvLibrary.Require();RequireNetworkAction("https","fetch");
        if(offlineFixture || !request.Confirm || request.Port is <1 or >65535)
            throw new FormatException(I18n.Diagnostic("Confirm the individual AirDrop item.", "0b2e557b702c"));
        var link=AirDropLink(request.Adapter,request.AdapterId,request.AllowLan);
        var peer=link.Peer(request.Receiver);
        string profile=Storage.Root;
        AirDropAppleIdentity? identity;AirDropContact[] contacts;
        lock(gate){identity=AirDropIdentity(state,request.UseAppleIdentity);contacts=state.AirDropContacts.ToArray();}
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!operation.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==profile && AllowsNetworkAction("https","fetch")&&AirDropIdentityCurrent(identity);
        var result=await AirDropTransport.Inspect(link,new(peer.ToString(),request.Port,"",request.Flags),Allowed,operation.Token,identity,contacts).ConfigureAwait(false);
        TvLibrary.Require(profile);return result;
    }

    private static AirDropDraft ReviewAirDrop(State state,AirDropSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("File sharing is locked in the network functions.", "fce49f6a3544"));
        var link=AirDropLink(request.Adapter,request.AdapterId,request.AllowLan);
        var peer=link.Peer(request.Receiver);
        if(request.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid AirDrop port.", "5bca449b7d98"));
        string fingerprint=LocalSendProtocol.Pin(request.Fingerprint),name=AirDropProtocol.DisplayName(request.Name,60);
        var identity=AirDropIdentity(state,request.UseAppleIdentity);
        string[] links=(request.Links??[]).Select(AirDropProtocol.Link).Distinct(StringComparer.Ordinal).ToArray();
        if(request.Format is not ("auto" or "gzip" or "dvzip") || request.Framing is not ("auto" or "chunked" or "length"))
            throw new FormatException(I18n.Diagnostic("Invalid AirDrop archive format or HTTP data frame.", "87b0e27fff98"));
        string format=request.Format=="auto"?(request.ReceiverFlags is {} flag && (flag&AirDropProtocol.DvZipFlag)==0?"gzip":"dvzip"):request.Format;
        string framing=request.Framing=="auto"?(format=="dvzip"?"length":"chunked"):request.Framing;
        if(format=="gzip" && framing=="length")throw new FormatException(I18n.Diagnostic("For streamed Gzip archives, select the Chunk Frame.", "dd4e16d098de"));
        int inputs=(request.Items?.Length??0)+(request.Paths?.Length??0)+(request.Folders?.Length??0);
        if(links.Length>AirDropProtocol.MaxLinks || inputs>AirDropProtocol.MaxOffers ||
            (links.Length==0)==(inputs==0) || (request.Links?.Length??0)>AirDropProtocol.MaxLinks)
            throw new FormatException(I18n.Diagnostic("Select files and folders or up to 16 links.", "ec7af0f0f036"));
        if(links.Length>0 && request.ReceiverFlags is {} flags && (flags&AirDropProtocol.LinkFlag)==0)
            throw new IOException(I18n.Diagnostic("The counterpart does not report direct AirDrop link release.", "94354307ac3d"));
        var sources=new List<AirDropSelection>();var offers=new List<AirDropFileOffer>();
        var directoryNames=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes=0;
        void Add(WindowsShareSelection file,string relative)
        {
            relative=AirDropProtocol.SafePath(relative);
            if(file.Bytes>AirDropProtocol.MaxFileBytes || file.Bytes>AirDropProtocol.MaxBytes-bytes ||
                sources.Count>=AirDropProtocol.MaxFiles || !paths.Add(file.Path) || !names.Add(relative))
                throw new FormatException(I18n.Diagnostic("Exceeded duplicate AirDrop file or size/number limit.", "a49606a866dc"));
            sources.Add(new(file,relative));bytes+=file.Bytes;
        }
        if((request.Items?.Length??0)+(request.Paths?.Length??0)>0)
        {
            foreach(var file in ReviewWindowsShare(state,new(request.Items,request.Paths)).Files)
            {
                string relative=AirDropProtocol.SafeName(Path.GetFileName(file.Path));
                if(!roots.Add(relative))throw new FormatException(I18n.Diagnostic("Double AirDrop target names.", "9aa8e70f305f"));
                Add(file,relative);offers.Add(AirDropProtocol.Offer(relative,file.Bytes));
            }
        }
        foreach(string folder in request.Folders??[])
        {
            string root=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(folder));
            string title=AirDropProtocol.SafeName(Path.GetFileName(root));
            if(!roots.Add(title))throw new FormatException(I18n.Diagnostic("Double AirDrop target names.", "9aa8e70f305f"));
            long prior=bytes;
            foreach(var member in LocalSendProtocol.FolderMembers(root))
            {
                string relative=AirDropProtocol.SafePath(member.Name);
                if(member.Directory)
                {
                    if(directoryNames.Count>=AirDropProtocol.MaxFiles || !directoryNames.Add(relative))
                        throw new FormatException(I18n.Diagnostic("Double or too large AirDrop folder.", "118f00349002"));
                    continue;
                }
                using var file=LocalShareFiles.Open(member.Path,true);
                Add(new("path-"+TvLibrary.Hash(file.Name.ToUpperInvariant()),file.Name,file.Length,
                    File.GetLastWriteTimeUtc(file.Name).Ticks,LocalShareFiles.SampleSha256(file)),relative);
            }
            offers.Add(AirDropProtocol.Offer(title,bytes-prior,directory:true));
        }
        if(directoryNames.Overlaps(names))throw new FormatException(I18n.Diagnostic("An AirDrop target name is both file and folder.", "050afce1b8df"));
        var files=sources.OrderBy(file=>file.Name,StringComparer.Ordinal).ToArray();
        string[] directories=directoryNames.Order(StringComparer.Ordinal).ToArray();
        var listed=offers.OrderBy(offer=>offer.Path,StringComparer.Ordinal).ToArray();
        string profile=Storage.Root;
        string revision=BroadcastRevision(new{Profile=profile,link.View.Id,Adapter=link.Address.ToString(),link.Index,link.View.PrefixLength,
            Receiver=peer.ToString(),request.Port,Fingerprint=fingerprint,Name=name,Files=files,Folders=directories,Links=links,Format=format,Framing=framing,
            AppleIdentity=identity?.Fingerprint});
        return new(new(revision,link.Address.ToString(),link.View.Id,peer.ToString(),request.Port,fingerprint,listed,
            files.Select(file=>new LocalSendFile(file.Source.Id,file.Name,file.Source.Bytes)).ToArray(),directories,links,bytes,format,framing,identity!=null),
            link,peer,files,name,profile,identity);
    }
    public static AirDropSendReview SavedAirDropReview(AirDropSendRequest request)=>ReviewAirDrop(Storage.Read(),request).View;
    public AirDropSendReview PreviewAirDrop(AirDropSendRequest request)
    {lock(gate)return ReviewAirDrop(state,request).View;}
    public AirDropSendStatus AirDropCurrent()
    {TvLibrary.Require();lock(gate)return airDropSendStatus;}
    public AirDropReceipt[] AirDropHistory()
    {TvLibrary.Require();lock(gate)return state.AirDropHistory.OrderByDescending(receipt=>receipt.Finished).ToArray();}
    public static AirDropReceipt[] SavedAirDropHistory()
    {TvLibrary.Require();return Storage.Read().AirDropHistory.OrderByDescending(receipt=>receipt.Finished).ToArray();}
    public AirDropSendStatus StartAirDrop(AirDropSendRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("AirDrop is turned off in offline mode.", "d64cf89e36f1"));
        lock(gate)
        {
            var draft=ReviewAirDrop(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm AirDrop file list, counterpart and fingerprint.", "6d5cc85b5088"));
            if(airDropOperation!=null)throw new IOException(I18n.Diagnostic("There is already an AirDrop transmission.", "a0c366762e83"));
            var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            cancellation.CancelAfter(TimeSpan.FromHours(4));
            var operation=new AirDropOperation(Guid.NewGuid().ToString("N"),cancellation);
            airDropOperation=operation;
            airDropSendStatus=new(operation.Id,"checking",draft.View.Receiver,TotalBytes:draft.View.Bytes,Total:draft.Files.Length);
            operation.Work=Task.Run(()=>RunAirDrop(operation,draft));
            return airDropSendStatus;
        }
    }
    public bool StopAirDrop(AirDropStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the AirDrop cancellation.", "1d588f9d71ae"));
        AirDropOperation? operation;
        lock(gate)operation=airDropOperation?.Id==request.Id?airDropOperation:null;
        if(operation==null)return false;
        try{operation.Cancellation.Cancel();return true;}
        catch(ObjectDisposedException){return false;}
    }
    private async Task RunAirDrop(AirDropOperation operation,AirDropDraft draft)
    {
        var token=operation.Cancellation.Token;var started=DateTimeOffset.UtcNow;
        var opened=new List<(AirDropSelection File,FileStream Content)>();
        var results=draft.Files.ToDictionary(file=>file.Name,file=>new LocalSendFileResult(file.Source.Id,file.Name,file.Source.Bytes,0,"pending"),StringComparer.Ordinal);
        string outcome="failed";string? issue=null;
        bool Allowed()=>!token.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==draft.Profile &&
            !lifetime.IsCancellationRequested && AllowsNetworkAction("https","offer")&&AirDropIdentityCurrent(draft.Identity);
        using var watchStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var radio=NativeAwdlProvider.KeepActive(draft.Link,Allowed,watchStop.Token);
        var guard=Task.Run(async ()=>
        {
            try
            {
                while(!watchStop.IsCancellationRequested && Allowed() && draft.Link.Available())
                    await Task.Delay(1000,watchStop.Token).ConfigureAwait(false);
                if(!watchStop.IsCancellationRequested)await operation.Cancellation.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        });
        long lastUpdate=0;
        void Progress(string stage,string? file,long count)
        {
            if(file!=null && results.TryGetValue(file,out var item))
                results[file]=item with{State="sending",SentBytes=count};
            long now=Environment.TickCount64;
            if(stage=="sending" && file!=null && count!=results[file].Bytes && now-lastUpdate<120)return;
            lastUpdate=now;
            lock(gate)if(airDropOperation==operation)
                airDropSendStatus=new(operation.Id,stage,draft.View.Receiver,file,results.Values.Sum(item=>item.SentBytes),draft.View.Bytes,
                    results.Values.Count(item=>item.State!="pending" && item.SentBytes==item.Bytes),results.Count);
        }
        try
        {
            foreach(var selection in draft.Files)
            {
                token.ThrowIfCancellationRequested();
                if(!Allowed())throw new OperationCanceledException();
                var file=LocalShareFiles.Open(selection.Source.Path,true);
                bool kept=false;
                try
                {
                    if(file.Length!=selection.Source.Bytes || File.GetLastWriteTimeUtc(file.Name).Ticks!=selection.Source.Modified ||
                        LocalShareFiles.SampleSha256(file)!=selection.Source.Sample)
                        throw new IOException(I18n.Diagnostic("A checked AirDrop file has been changed.", "70fc5308362e"));
                    opened.Add((selection,file));kept=true;
                }
                finally{if(!kept)file.Dispose();}
            }
            Progress("connecting",null,0);
            var transfer=await AirDropTransport.Send(draft.Link,draft.Peer,draft.View.Port,draft.View.Fingerprint,draft.Name,
                draft.View.Offers,draft.View.Links,opened.Select(item=>new AirDropArchive.Source(item.File.Name,item.Content,item.File.Source.Bytes)).ToArray(),
                draft.View.Folders,draft.View.Format,draft.View.Framing,Allowed,Progress,token,draft.Identity).ConfigureAwait(false);
            outcome=transfer.Accepted?"sent":"rejected";
            if(transfer.Accepted)
                foreach(string file in results.Keys.ToArray())
                    results[file]=results[file] with{SentBytes=results[file].Bytes,State="sent",Sha256=transfer.Hashes.GetValueOrDefault(file)};
        }
        catch(OperationCanceledException){outcome=token.IsCancellationRequested?"cancelled":"timed-out";issue="AirDrop transmission has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"The confirmed AirDrop connection could not be used.";}
        finally
        {
            await watchStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await radio.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var item in opened)item.Content.Dispose();
            foreach(string file in results.Keys.ToArray())
                if(results[file].State is "pending" or "sending")results[file]=results[file] with
                    {State=results[file].SentBytes==0?"not-sent":"sent-unconfirmed"};
            var receipt=new AirDropReceipt(operation.Id,"send",draft.View.Receiver,outcome,started,DateTimeOffset.UtcNow,results.Values.ToArray(),
                outcome=="sent"?draft.View.Links.Length:0,issue,outcome=="sent"?draft.View.Folders.Length:0);
            try
            {
                lock(gate)
                {
                    if(airDropOperation==operation)
                    {
                        airDropOperation=null;
                        airDropSendStatus=new(operation.Id,outcome,draft.View.Receiver,Bytes:receipt.Files.Sum(item=>item.SentBytes),
                            TotalBytes:draft.View.Bytes,Completed:receipt.Files.Count(item=>item.State=="sent"),Total:receipt.Files.Length,Issue:issue);
                        if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                            _=TrySaveBoundedHistory(state.AirDropHistory,receipt,128,value=>state.AirDropHistory=value);
                    }
                }
            }
            finally{operation.Cancellation.Dispose();}
        }
    }

    private static AirDropReceiveDraft ReviewAirDropReceive(State state,AirDropReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("File reception is locked in the network functions.", "9687d87a44e2"));
        var link=AirDropLink(request.Adapter,request.AdapterId,request.AllowLan);
        IPAddress? sender=string.IsNullOrWhiteSpace(request.Sender)?null:link.Peer(request.Sender);
        string name=AirDropProtocol.DisplayName(request.Name,60);
        if(request.Port is <0 or >65535 || request.Minutes is <1 or >120 ||
            request.MaximumBytes is <1 or >AirDropProtocol.MaxBytes)
            throw new FormatException(I18n.Diagnostic("Check AirDrop port, reception time and storage limit.", "cd66e41a68c7"));
        if(!request.Discovery && sender==null)throw new FormatException(I18n.Diagnostic("For manual AirDrop, select a single transmitter.", "2c5d9b708117"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new IOException(I18n.Diagnostic("The selected AirDrop reception folder is not available.", "a09aff3121a6"));
        if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<request.MaximumBytes)
            throw new IOException(I18n.Diagnostic("The reception limit is higher than the free memory.", "d597c3ed449c"));
        string? fingerprint=string.IsNullOrWhiteSpace(request.SenderFingerprint)?null:LocalSendProtocol.Pin(request.SenderFingerprint);
        var identity=AirDropIdentity(state,request.UseAppleIdentity||request.ContactsOnly);
        var contacts=state.AirDropContacts.ToArray();
        if(request.ContactsOnly&&contacts.Length==0)throw new FormatException(I18n.Diagnostic("Create at least one AirDrop contact for the contact release.", "b580eb21e44a"));
        string profile=Storage.Root;
        string revision=BroadcastRevision(new{Profile=profile,link.View.Id,Adapter=link.Address.ToString(),link.Index,link.View.PrefixLength,
            Sender=sender?.ToString(),Directory=directory,Name=name,request.Port,request.Minutes,request.MaximumBytes,request.Discovery,
            request.AllowLan,Fingerprint=fingerprint,request.ContactsOnly,AppleIdentity=identity?.Fingerprint,
            Contacts=request.ContactsOnly?contacts:[]});
        return new(new(revision,link.Address.ToString(),link.View.Id,sender?.ToString(),name,request.Port,request.Minutes,
            request.MaximumBytes,request.Discovery,request.AllowLan,fingerprint!=null,request.ContactsOnly,identity!=null),
            link,sender,directory,fingerprint,profile,identity,contacts);
    }
    public static AirDropReceiveReview SavedAirDropReceive(AirDropReceiveRequest request)=>ReviewAirDropReceive(Storage.Read(),request).View;
    public AirDropReceiveReview PreviewAirDropReceive(AirDropReceiveRequest request)
    {lock(gate)return ReviewAirDropReceive(state,request).View;}
    public AirDropReceiveStatus AirDropReceiveCurrent()
    {TvLibrary.Require();AirDropReceiver? receiver;lock(gate)receiver=airDropReceiver;return receiver?.View()??new();}
    public async Task<AirDropReceiveStatus> StartAirDropReceive(AirDropReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("AirDrop is turned off in offline mode.", "d64cf89e36f1"));
        await airDropReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AirDropReceiveDraft draft;AirDropReceiver? old;
            lock(gate)
            {
                draft=ReviewAirDropReceive(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)
                    throw new FormatException(I18n.Diagnostic("Re-check and confirm the AirDrop reception release.", "cf54ad3739eb"));
                if(airDropReceiver?.Active==true)throw new IOException(I18n.Diagnostic("There is already an AirDrop reception session.", "f2fbd2bd7757"));
                old=airDropReceiver;airDropReceiver=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","fetch")&&AirDropIdentityCurrent(draft.Identity);
            var receiver=new AirDropReceiver(draft.View,draft.Link,draft.Sender,draft.SenderFingerprint,draft.Directory,Allowed,
                (file,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,file.Path,
                    new LocalSendIncomingFile(TvLibrary.Hash(file.Name),file.Name,file.Bytes,"application/octet-stream",null),
                    file.Hash,null,"airdrop","AirDrop",ct),
                (relative,ct)=>PublishAirDropDirectory(draft,relative,ct),
                receipt=>
                {
                    lock(gate)
                        if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                            _=TrySaveBoundedHistory(state.AirDropHistory,receipt,128,value=>state.AirDropHistory=value);
                },lifetime.Token,draft.Identity,draft.Contacts);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("AirDrop release has been revoked.", "b90b2208b9cf"));
                    airDropReceiver=receiver;
                }
                return receiver.View();
            }
            catch{await receiver.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{airDropReceiveActions.Release();}
    }
    private void PublishAirDropDirectory(AirDropReceiveDraft draft,string relative,CancellationToken token)
    {
        lock(gate)
        {
            TvLibrary.Require(draft.Profile);RequireNetworkAction("https","fetch");token.ThrowIfCancellationRequested();
            string target=LocalShareFiles.ValidateLocalOutputDirectory(draft.Directory);
            if(target!=draft.Directory || !Directory.Exists(target))throw new IOException(I18n.Diagnostic("AirDrop reception folder has been changed.", "cb4142c91493"));
            foreach(string segment in AirDropProtocol.SafePath(relative).Split('/'))
            {
                token.ThrowIfCancellationRequested();target=LocalShareFiles.ValidateLocalOutputDirectory(Path.Combine(target,segment));
                Directory.CreateDirectory(target);LocalShareFiles.ValidatePath(target);
            }
        }
    }
    public bool ApproveAirDropReceive(AirDropReceiveApproval request)
    {
        TvLibrary.Require();AirDropReceiver? receiver;lock(gate)receiver=airDropReceiver;
        return receiver?.Approve(request)??throw new FormatException(I18n.Diagnostic("No active AirDrop offer.", "375bbaac6510"));
    }
    public async Task<bool> StopAirDropReceive(AirDropStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the AirDrop reception stop.", "c874af35af30"));
        await airDropReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AirDropReceiver? receiver;
            lock(gate)
            {
                receiver=airDropReceiver;
                if(receiver?.Id!=request.Id)return false;
                airDropReceiver=null;
            }
            await receiver!.DisposeAsync().ConfigureAwait(false);return true;
        }
        finally{airDropReceiveActions.Release();}
    }
    private async Task FinishAirDrop()
    {
        Task? send;lock(gate)send=airDropOperation?.Work;
        if(send!=null)await send.ConfigureAwait(false);
        await airDropReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            AirDropReceiver? receiver;
            lock(gate){receiver=airDropReceiver;airDropReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{airDropReceiveActions.Release();}
    }
}
