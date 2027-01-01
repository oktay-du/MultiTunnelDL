using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdeNotificationList(string Session,bool Confirm=false);
public sealed record KdeNotificationView(string Id,string Revision,string Application,string Title,string Text,DateTimeOffset Time,
    bool Clearable,bool CanReply,string[] Actions,bool Silent);
public sealed record KdeNotificationCommand(string Session,string Command,string? Id=null,string? Revision=null,string? Value=null,bool Confirm=false);
public sealed record KdeNotificationPost(string Session,string Title,string Text,bool Confirm=false);

internal sealed partial class KdeConnectSession
{
    private sealed record NotificationEntry(KdeNotificationView View,string? ReplyId);
    private readonly Dictionary<string,NotificationEntry> notifications=new(StringComparer.Ordinal);
    private readonly Dictionary<string,KdeNotificationView> postedNotifications=new(StringComparer.Ordinal);
    private bool notificationRequested;
    private static string? NotificationIdentifier(string value,int maximum=512)=>
        value.Length>0&&value.Length<=maximum&&!value.Any(char.IsControl)?value:null;
    internal KdeNotificationView[] Notifications()
    {
        RequireSession(Id);
        if(!review.ReceiveNotifications||!View().Paired)return [];
        lock(gate)return notifications.Values.Select(entry=>entry.View).OrderByDescending(entry=>entry.Time).ToArray();
    }
    private void ClearNotificationState()
    {
        lock(gate)
        {
            notifications.Clear();postedNotifications.Clear();notificationRequested=false;
            status=status with{Notifications=0};
        }
    }
    private async Task RequestNotificationList(CancellationToken token,bool force=false)
    {
        if(!review.ReceiveNotifications||!remoteIncoming.Contains(KdeConnectWire.NotificationRequest,StringComparer.Ordinal))return;
        lock(gate)
        {
            if(notificationRequested&&!force)return;
            notificationRequested=true;
        }
        await Write(KdeConnectWire.NotificationRequest,new{request=true},token).ConfigureAwait(false);
    }
    private void ReceiveNotification(KdePacket packet)
    {
        string? id=NotificationIdentifier(packet.Text("id"));
        if(id==null)return;
        lock(gate)
        {
            if(packet.Flag("isCancel"))
            {
                notifications.Remove(id);status=status with{Notifications=notifications.Count};return;
            }
            string application=TvLibrary.Title(packet.Text("appName"),128);
            string title=TvLibrary.Title(packet.Text("title"),256);
            string body=TvLibrary.Title(packet.Text("text"),4096);
            if(body.Length==0)body=TvLibrary.Title(packet.Text("ticker"),4096);
            string? reply=NotificationIdentifier(packet.Text("requestReplyId"));
            string[] actions=packet.Body.TryGetProperty("actions",out var choices)&&choices.ValueKind==JsonValueKind.Array?
                choices.EnumerateArray().Take(16).Where(value=>value.ValueKind==JsonValueKind.String)
                    .Select(value=>NotificationIdentifier(value.GetString()??"",160)).OfType<string>().Distinct(StringComparer.Ordinal).ToArray():[];
            var time=DateTimeOffset.UtcNow;
            if(long.TryParse(packet.Text("time"),NumberStyles.None,CultureInfo.InvariantCulture,out long milliseconds)&&
                milliseconds>0&&milliseconds<=time.AddMinutes(5).ToUnixTimeMilliseconds())time=DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
            string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {Session=Id,Notification=id,Application=application,Title=title,Body=body,Time=time,Clearable=packet.Flag("isClearable"),Reply=reply,Actions=actions},Storage.Json)));
            notifications[id]=new(new(id,revision,application,title,body,time,packet.Flag("isClearable"),reply!=null,actions,packet.Flag("silent")),reply);
            if(notifications.Count>128)notifications.Remove(notifications.MinBy(item=>item.Value.View.Time).Key);
            status=status with{Notifications=notifications.Count};
        }
    }
    internal async Task<bool> NotificationControl(KdeNotificationCommand request,CancellationToken token)
    {
        if(!request.Confirm||!review.ReceiveNotifications)throw new FormatException(I18n.Diagnostic("Confirm KDE Connect notification action.", "4dd779806ebf"));
        if(request.Command=="refresh")
        {
            RequireCapability(request.Session,KdeConnectWire.NotificationRequest);
            await RequestNotificationList(token,true).ConfigureAwait(false);return true;
        }
        string packet=request.Command switch
        {
            "dismiss"=>KdeConnectWire.NotificationRequest,"action"=>KdeConnectWire.NotificationAction,
            "reply"=>KdeConnectWire.NotificationReply,_=>throw new FormatException(I18n.Diagnostic("Select notification action.", "c8fa5a33c761"))
        };
        RequireCapability(request.Session,packet);
        NotificationEntry entry;
        lock(gate)
        {
            if(request.Id==null||!notifications.TryGetValue(request.Id,out var current)||request.Revision!=current.View.Revision)
                throw new FormatException(I18n.Diagnostic("Select the current notification again.", "38c8b8a95515"));
            entry=current;
        }
        switch(request.Command)
        {
            case "dismiss":
                if(!entry.View.Clearable)throw new FormatException(I18n.Diagnostic("This notification cannot be closed.", "0455edb09e05"));
                await Write(packet,new{cancel=entry.View.Id},token).ConfigureAwait(false);
                lock(gate){if(notifications.GetValueOrDefault(entry.View.Id)==entry)notifications.Remove(entry.View.Id);status=status with{Notifications=notifications.Count};}
                break;
            case "action":
                if(!entry.View.Actions.Contains(request.Value,StringComparer.Ordinal))throw new FormatException("Select a offered notification action.");
                await Write(packet,new{key=entry.View.Id,action=request.Value},token).ConfigureAwait(false);
                break;
            case "reply":
                if(entry.ReplyId==null||string.IsNullOrWhiteSpace(request.Value)||Encoding.UTF8.GetByteCount(request.Value)>8192)
                    throw new FormatException(I18n.Diagnostic("Enter a response text for this notification.", "831c6a027296"));
                await Write(packet,new{requestReplyId=entry.ReplyId,message=request.Value},token).ConfigureAwait(false);
                break;
        }
        return true;
    }
    internal async Task<bool> SendNotification(KdeNotificationPost request,CancellationToken token)
    {
        RequireCapability(request.Session,KdeConnectWire.Notification);
        if(!review.ShareNotifications||!request.Confirm||string.IsNullOrWhiteSpace(request.Title)||
            Encoding.UTF8.GetByteCount(request.Title)>512||Encoding.UTF8.GetByteCount(request.Text)>8192)
            throw new FormatException(I18n.Diagnostic("Confirm the title and text of your own MultiTunnelDL notification.", "3c815f44643b"));
        string id="mtdl-"+Guid.NewGuid().ToString("N");
        var item=new KdeNotificationView(id,id,"MultiTunnelDL",request.Title,request.Text,DateTimeOffset.UtcNow,true,false,[],false);
        await WriteNotification(item,false,token).ConfigureAwait(false);
        lock(gate)
        {
            postedNotifications[id]=item;
            if(postedNotifications.Count>64)postedNotifications.Remove(postedNotifications.MinBy(value=>value.Value.Time).Key);
        }
        return true;
    }
    private Task WriteNotification(KdeNotificationView notification,bool silent,CancellationToken token)=>Write(KdeConnectWire.Notification,new
    {
        id=notification.Id,appName=notification.Application,title=notification.Title,text=notification.Text,
        ticker=notification.Title+": "+notification.Text,isClearable=true,silent,time=notification.Time.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)
    },token);
    private async Task ReceiveNotificationRequest(KdePacket packet)
    {
        if(packet.Size.HasValue)return;
        string? cancel=NotificationIdentifier(packet.Text("cancel"));
        if(cancel!=null)
        {
            bool removed;lock(gate)removed=postedNotifications.Remove(cancel);
            if(removed)await Write(KdeConnectWire.Notification,new{id=cancel,isCancel=true},stop.Token).ConfigureAwait(false);
        }
        if(packet.Flag("request"))
        {
            KdeNotificationView[] items;lock(gate)items=postedNotifications.Values.ToArray();
            foreach(var item in items)await WriteNotification(item,true,stop.Token).ConfigureAwait(false);
        }
    }
}
