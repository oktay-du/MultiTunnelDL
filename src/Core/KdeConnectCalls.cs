using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdeCallEvent(string Id,string Event,string Contact,string Number,DateTimeOffset Started,DateTimeOffset Updated,bool PlayerPauseRequested=false);
public sealed record KdeCallListRequest(string Session,bool Confirm=false);
public sealed record KdeCallMuteRequest(string Session,string Call,string? Revision=null,bool Confirm=false);
public sealed record KdeCallMuteReview(string Revision,string Session,string Peer,string Fingerprint,KdeCallEvent Call);

internal sealed partial class KdeConnectSession
{
    private sealed record CallState(string Identity,KdeCallEvent View);
    private readonly List<CallState> calls=[];
    private void ClearCalls()
    {
        lock(gate){calls.Clear();status=status with{CallCount=0,Ringing=false};}
    }
    private void UpdateCallStatus()
    {
        status=status with{CallCount=calls.Count,Ringing=calls.Any(item=>item.View.Event=="ringing")};
    }
    private void RefreshCalls()
    {
        lock(gate)
        {
            var now=DateTimeOffset.UtcNow;
            for(int i=0;i<calls.Count;i++)
                if(calls[i].View.Event is ("ringing" or "talking")&&now-calls[i].View.Updated>
                    (calls[i].View.Event=="ringing"?TimeSpan.FromMinutes(3):TimeSpan.FromHours(2)))
                    calls[i]=calls[i] with{View=calls[i].View with{Event="expired",Updated=now}};
            calls.RemoveAll(item=>now-item.View.Updated>TimeSpan.FromHours(8));
            UpdateCallStatus();
        }
    }
    private void ReceiveCall(KdePacket packet)
    {
        if(packet.Size.HasValue)return;
        string kind=packet.Text("event");
        if(kind is not ("ringing" or "talking" or "missedCall"))return;
        string contact=TvLibrary.Title(packet.Text("contactName"),120),number=TvLibrary.Title(packet.Text("phoneNumber"),80);
        string identity=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(number.Length>0?number:contact)));
        string? pauseId=null;
        lock(gate)
        {
            if(!status.Paired)return;
            int previous=calls.FindLastIndex(item=>item.Identity==identity&&item.View.Event is ("ringing" or "talking"));
            DateTimeOffset now=DateTimeOffset.UtcNow;
            if(previous<0&&kind=="talking"&&!packet.Flag("isCancel"))
                previous=calls.FindLastIndex(item=>item.Identity==identity&&item.View.Event=="ended"&&now-item.View.Updated<TimeSpan.FromSeconds(10));
            if(packet.Flag("isCancel"))
            {
                if(previous>=0&&calls[previous].View.Event==kind)
                    calls[previous]=calls[previous] with{View=calls[previous].View with{Event="ended",Updated=now}};
            }
            else if(previous>=0)
            {
                var item=calls[previous];
                calls[previous]=item with{View=item.View with{Event=kind,Updated=now,Contact=contact,Number=number}};
            }
            else
            {
                var item=new KdeCallEvent(Guid.NewGuid().ToString("N"),kind,contact,number,now,now);
                calls.Add(new(identity,item));
                if(calls.Count>32)calls.RemoveAt(0);
                if(kind is ("ringing" or "talking")&&review.PausePlayerOnCall)pauseId=item.Id;
            }
            UpdateCallStatus();
        }
        if(pauseId!=null&&player?.Invoke() is {Playing:true} playing&&playerCommand?.Invoke(Id,playing,"pause",null)==true)
            lock(gate)
            {
                int index=calls.FindIndex(item=>item.View.Id==pauseId);
                if(index>=0)calls[index]=calls[index] with{View=calls[index].View with{PlayerPauseRequested=true}};
            }
    }
    internal KdeCallEvent[] CallEvents(KdeCallListRequest request)
    {
        RequireSession(request.Session);
        if(!review.ReceiveCalls||!request.Confirm||!View().Paired)throw new FormatException(I18n.Diagnostic("Confirm call events of the paired device.", "05b847ee7a91"));
        lock(gate)return calls.Select(item=>item.View).OrderByDescending(item=>item.Updated).ToArray();
    }
    internal KdeCallMuteReview CallMuteReview(KdeCallMuteRequest request)
    {
        RequireCapability(request.Session,KdeConnectWire.TelephonyMute);
        if(!review.ReceiveCalls)throw new FormatException(I18n.Diagnostic("Call events are disabled in this session.", "dc1a76e8f480"));
        lock(gate)
        {
            var ringing=calls.Where(item=>item.View.Event=="ringing").ToArray();
            if(!status.Paired||ringing.Length!=1||ringing[0].View.Id!=request.Call)
                throw new IOException(I18n.Diagnostic("The ringing opposite is no longer clear.", "1f80dbbaf975"));
            var call=ringing[0].View;
            string fingerprint=status.Fingerprint!;
            string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Session=Id,Fingerprint=fingerprint,call.Id,call.Event,call.Contact,call.Number,call.Started
            })));
            return new(revision,Id,status.RemoteName??status.Peer!,fingerprint,call);
        }
    }
    internal async Task<bool> MuteCall(KdeCallMuteRequest request,CancellationToken token)
    {
        var selection=CallMuteReview(request);
        if(!request.Confirm||selection.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Reconfirm the ringing counterpart.", "92d24f9b95ca"));
        await Write(KdeConnectWire.TelephonyMute,new{},token).ConfigureAwait(false);return true;
    }
}
