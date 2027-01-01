using System.Globalization;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class LocalUpnpEvents(LocalLink link,IPAddress controller,Func<bool> allowed,
    Func<string,(long Revision,string Body)> snapshot,CancellationToken owner)
{
    private sealed class Subscription(string id,string service,Uri address,DateTimeOffset until)
    {
        internal readonly string Id=id,Service=service;
        internal readonly Uri Address=address;
        internal DateTimeOffset Until=until;
        internal long Revision=-1;
        internal uint Sequence;
        internal bool Pending=true;
        internal string? LastBody;
        internal int Failures;
        internal DateTimeOffset NextAttempt;
    }
    private readonly object gate=new();
    private readonly Dictionary<string,Subscription> subscriptions=new(StringComparer.Ordinal);
    internal sealed record Reply(int Code,string? Id=null,int Seconds=0,bool Initial=false);
    internal Reply Subscribe(string verb,string service,IReadOnlyDictionary<string,string> headers)
    {
        DateTimeOffset now=DateTimeOffset.UtcNow;
        string? id=headers.GetValueOrDefault("SID"),callback=headers.GetValueOrDefault("CALLBACK"),nt=headers.GetValueOrDefault("NT");
        int seconds=300;string? requested=headers.GetValueOrDefault("TIMEOUT");
        if(requested!=null && !requested.Equals("Second-infinite",StringComparison.OrdinalIgnoreCase))
        {
            if(!requested.StartsWith("Second-",StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(requested.AsSpan(7),NumberStyles.None,CultureInfo.InvariantCulture,out seconds))return new(412);
            seconds=Math.Clamp(seconds,5,300);
        }
        lock(gate)
        {
            Expire(now);
            if(verb=="UNSUBSCRIBE")
            {
                if(callback!=null || nt!=null || id==null || !subscriptions.TryGetValue(id,out var current) || current.Service!=service)
                    return new(412);
                subscriptions.Remove(id);return new(200);
            }
            if(id!=null)
            {
                if(callback!=null || nt!=null || !subscriptions.TryGetValue(id,out var current) || current.Service!=service)return new(412);
                current.Until=now.AddSeconds(seconds);return new(200,id,seconds);
            }
            if(subscriptions.Count>=16 || nt?.Equals("upnp:event",StringComparison.OrdinalIgnoreCase)!=true ||
                callback is not {Length:>2 and <=1024} || callback[0]!='<' || callback[^1]!='>' ||
                !Uri.TryCreate(callback[1..^1],UriKind.Absolute,out var uri) || uri.Scheme!="http" || uri.AbsolutePath.Length>512)return new(412);
            try{_=LocalPeerMedia.Address(link,controller,uri.AbsoluteUri);}
            catch(FormatException){return new(412);}
            id="uuid:"+Guid.NewGuid().ToString("D");
            subscriptions.Add(id,new(id,service,uri,now.AddSeconds(seconds)));return new(200,id,seconds,true);
        }
    }
    internal void Activate(string id)
    {lock(gate)if(subscriptions.TryGetValue(id,out var subscription))subscription.Pending=false;}
    private void Expire(DateTimeOffset now)
    {
        foreach(string id in subscriptions.Where(pair=>pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())
            subscriptions.Remove(id);
    }
    internal async Task Work()
    {
        try
        {
            while(allowed() && !owner.IsCancellationRequested)
            {
                Subscription[] active;
                lock(gate)
                {
                    var now=DateTimeOffset.UtcNow;Expire(now);
                    active=subscriptions.Values.Where(item=>!item.Pending&&item.NextAttempt<=now).ToArray();
                }
                // Event snapshots are taken outside the subscription lock.
                // One callback per subscription may be in flight at a time.
                foreach(var group in active.GroupBy(item=>item.Service))
                {
                    var current=snapshot(group.Key);
                    using var parallel=new SemaphoreSlim(4,4);
                    await Task.WhenAll(group.Where(item=>item.Revision!=current.Revision).Select(async item=>
                    {
                        await parallel.WaitAsync(owner).ConfigureAwait(false);
                        try{await Notify(item,current).ConfigureAwait(false);}
                        finally{parallel.Release();}
                    })).ConfigureAwait(false);
                }
                await Task.Delay(350,owner).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        finally{lock(gate)subscriptions.Clear();}
    }
    private async Task Notify(Subscription item,(long Revision,string Body) current)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var token=timeout.Token;uint sequence;
        lock(gate)
        {
            if(!subscriptions.TryGetValue(item.Id,out var registered) || registered!=item || item.Until<=DateTimeOffset.UtcNow)return;
            if(item.LastBody==current.Body){item.Revision=current.Revision;return;}
            sequence=item.Sequence;
        }
        bool Current()
        {
            lock(gate)return subscriptions.GetValueOrDefault(item.Id)==item&&item.Until>DateTimeOffset.UtcNow;
        }
        try
        {
            OfflineTestGuard.RequireLive();
            using var client=new HttpClient(new SocketsHttpHandler
            {
                UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(3),
                ConnectCallback=async (context,ct)=>
                {
                    if(!allowed() || !Current() || context.DnsEndPoint.Port!=item.Address.Port ||
                        !IPAddress.TryParse(context.DnsEndPoint.Host.Replace("%25","%",StringComparison.Ordinal),out var target) ||
                        !link.IsPeer(target,controller))throw new IOException(I18n.Diagnostic("UPnP event target has been changed.", "86db2b2e89a2"));
                    return await link.Connect(controller,item.Address.Port,ct).ConfigureAwait(false);
                }
            }){Timeout=Timeout.InfiniteTimeSpan};
            using var message=new HttpRequestMessage(new HttpMethod("NOTIFY"),item.Address)
            {Content=new StringContent(current.Body,Encoding.UTF8,"text/xml")};
            message.Headers.TryAddWithoutValidation("NT","upnp:event");message.Headers.TryAddWithoutValidation("NTS","upnp:propchange");
            message.Headers.TryAddWithoutValidation("SID",item.Id);message.Headers.TryAddWithoutValidation("SEQ",sequence.ToString(CultureInfo.InvariantCulture));
            if(!allowed()||!Current())return;
            lock(gate)item.Sequence=sequence==uint.MaxValue?1:sequence+1;
            using var response=await client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.PreconditionFailed)
            {lock(gate)if(subscriptions.GetValueOrDefault(item.Id)==item)subscriptions.Remove(item.Id);return;}
            if(!response.IsSuccessStatusCode)throw new IOException(I18n.Diagnostic("UPnP event was rejected.", "fd4e686c74f9"));
            lock(gate)if(subscriptions.GetValueOrDefault(item.Id)==item)
            {item.Revision=current.Revision;item.LastBody=current.Body;item.Failures=0;item.NextAttempt=default;}
        }
        catch(Exception error)when(error is IOException or HttpRequestException or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            lock(gate)if(subscriptions.GetValueOrDefault(item.Id)==item)
            {
                if(item.Until<=DateTimeOffset.UtcNow)subscriptions.Remove(item.Id);
                else
                {
                    item.Failures=Math.Min(5,item.Failures+1);
                    item.NextAttempt=DateTimeOffset.UtcNow.AddSeconds(Math.Min(30,1<<item.Failures));
                }
            }
        }
    }
}
