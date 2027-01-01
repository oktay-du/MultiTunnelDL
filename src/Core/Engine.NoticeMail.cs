using System.Net.Mail;
using System.Net.Security;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public NoticeMailState NoticeMail()
    {
        lock(gate) return new(state.MailRelay!=null,state.MailRelay?.Route,[..state.NoticeDeliveries]);
    }

    // This account sends to itself only. It is stored in the protected profile, never in exported settings or command replies.
    public void ConfigureNoticeMail(string host,string address,string password,string route)
    {
        var account=new NoticeAccount(host.Trim(),address.Trim(),password,route);
        _=ValidatedRelay(account);
        lock(gate)
        {
            if(!RouteProfiles().Any(x=>x.Id==route && x.Enabled && x.Type!="tor"))
                throw new FormatException(I18n.Diagnostic("Select an active tunnel profile.", "2bf5ae44559f"));
            SetNoticeAccount(account);
        }
    }

    private static Uri ValidatedRelay(NoticeAccount account)
    {
        if(string.IsNullOrWhiteSpace(account.Route)||account.Route==DirectRoute ||
            account.Server.Length>253 || !account.Server.Contains('.') || account.Server.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('.' or '-')) ||
            Uri.CheckHostName(account.Server)!=UriHostNameType.Dns || account.Secret.Length is <1 or >512 || account.Secret.Any(char.IsControl) ||
            account.Address.Length is <3 or >254 || account.Address.Any(c=>c<=32||c>=127||c is '<' or '>' or '"' or '\\') ||
            !MailAddress.TryCreate(account.Address,out var parsed) || parsed.Address!=account.Address)
            throw new FormatException(I18n.Diagnostic("Specify SMTP hostname, own email address, app password and fixed tunnel route.", "90020c1b2d32"));
        var uri=new Uri("https://"+account.Server+":465/");
        if(Services.Local(uri) || IsOnion(uri.IdnHost) || IsI2p(uri.IdnHost))
            throw new FormatException(I18n.Diagnostic("The mail service requires an external DNS name.", "cae8214b5ff2"));
        return uri;
    }

    private void SetNoticeAccount(NoticeAccount? next)
    {
        var old=state.MailRelay;
        state.MailRelay=next;
        try{Storage.Save(state);}
        catch{state.MailRelay=old;throw;}
    }

    public void RemoveNoticeMail(){lock(gate)SetNoticeAccount(null);}

    public Task<NoticeDelivery> SendNotice(NoticeMailAction input,CancellationToken token)
    {
        OfflineTestGuard.RequireLive();
        return DeliverNotice(input,null,async(account,item,ct)=>{
            var endpoint=ValidatedRelay(account);
            await ThroughService<bool>(endpoint,(_,_,_)=>throw new IOException(I18n.Diagnostic("No direct mail connection.", "bc8ba7aa27d9")),ct,
                requiredRoute:account.Route,protectedOperation:async(transport,timeout)=>{
                    await using var socket=await transport.OpenTarget(endpoint.IdnHost,465,timeout);
                    await using var tls=new SslStream(socket,leaveInnerStreamOpen:true);
                    await tls.AuthenticateAsClientAsync(Transport.TlsOptions(endpoint.IdnHost),timeout);
                    await SubmitMail(tls,account,item,timeout);
                    return true;
                });
        },token);
    }

    internal async Task<NoticeDelivery> DeliverNotice(NoticeMailAction input,NoticeAccount? fixture,
        Func<NoticeAccount,NoticeEntry,CancellationToken,Task> send,CancellationToken token)
    {
        NoticeEntry item;
        NoticeAccount account;
        lock(gate)
        {
            if(!input.Confirm)throw new FormatException(I18n.Diagnostic("To send, explicitly confirm the individual event.", "1de0295f8169"));
            account=state.MailRelay??fixture??throw new FormatException(I18n.Diagnostic("No mail account set up.", "65add781017b"));
            _=ValidatedRelay(account);
            if(IsQuiet(state.Notices,DateTimeOffset.Now))throw new FormatException(I18n.Diagnostic("The rest period is active.", "296b1bc6fb33"));
            item=Notices(true).Entries.SingleOrDefault(e=>e.Sequence==input.Sequence)
                ??throw new FormatException(I18n.Diagnostic("No subscribed event with this number.", "766983924963"));
            if(item.Mail is not ("none" or "rejected"))
                throw new FormatException(I18n.Diagnostic("The transmission has already begun, not a double message.", "972793f4e966"));
            token.ThrowIfCancellationRequested();
            StoreReceipt("prepared");
        }
        try{await send(account,item,token);}
        catch(MailRejectedException){lock(gate)return StoreReceipt("rejected");}
        catch(Exception ex) when(ex is IOException or OperationCanceledException or FormatException or System.Security.Authentication.AuthenticationException or System.Net.Sockets.SocketException or InvalidOperationException)
        {lock(gate)return StoreReceipt("unknown");}
        lock(gate)return StoreReceipt("accepted");

        NoticeDelivery StoreReceipt(string status)
        {
            var receipt=new NoticeDelivery(input.Sequence,status,DateTimeOffset.UtcNow);
            var old=state.NoticeDeliveries;
            state.NoticeDeliveries=[..old.Where(x=>x.Sequence!=input.Sequence).TakeLast(TaskEventLimit-1),receipt];
            try{Storage.Save(state);}
            catch{state.NoticeDeliveries=old;throw;}
            return receipt;
        }
    }

    private sealed class MailRejectedException():IOException(I18n.Diagnostic("The SMTP service has refused the transmission.", "cd2901078bd5"));

    internal static async Task SubmitMail(Stream stream,NoticeAccount account,NoticeEntry item,CancellationToken token)
    {
        using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,leaveOpen:true);
        async Task<string> Reply(int expected)
        {
            var reply=new StringBuilder();
            char[] ch=new char[1];
            for(int lines=0;lines<32;lines++)
            {
                var line=new StringBuilder();
                while(true)
                {
                    if(await reader.ReadAsync(ch.AsMemory(),token)!=1 || line.Length>=1024)throw new IOException(I18n.Diagnostic("SMTP response incomplete.", "df68802dc9d4"));
                    if(ch[0]=='\n')break;
                    line.Append(ch[0]);
                }
                string text=line.ToString().TrimEnd('\r');
                if(text.Length<3 || !int.TryParse(text[..3],out var code))throw new IOException(I18n.Diagnostic("SMTP response invalid.", "2f7e6e189dae"));
                if(code>=400 && code<=599)throw new MailRejectedException();
                if(code!=expected || text.Length>3 && text[3] is not (' ' or '-'))throw new IOException(I18n.Diagnostic("Unexpected SMTP response.", "a66bd2d8662a"));
                reply.AppendLine(text.Length<=4?"":text[4..]);
                if(text.Length<=3 || text[3]==' ')return reply.ToString();
            }
            throw new IOException(I18n.Diagnostic("Too many SMTP response lines.", "a23f28e6ddd7"));
        }
        async Task<string> Send(string line,int expected)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(line+"\r\n"),token);
            await stream.FlushAsync(token);
            return await Reply(expected);
        }
        await Reply(220);
        string capabilities=await Send("EHLO client.invalid",250);
        if(!capabilities.Split('\n').Any(line=>line.StartsWith("AUTH ",StringComparison.OrdinalIgnoreCase) &&
            line.Trim().Split(' ').Contains("PLAIN",StringComparer.OrdinalIgnoreCase)))throw new MailRejectedException();
        var auth=Encoding.UTF8.GetBytes("\0"+account.Address+"\0"+account.Secret);
        try{await Send("AUTH PLAIN "+Convert.ToBase64String(auth),235);}
        finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(auth);}
        await Send("MAIL FROM:<"+account.Address+">",250);
        await Send("RCPT TO:<"+account.Address+">",250);
        await Send("DATA",354);
        var stamp=item.At.UtcDateTime.ToString("r",System.Globalization.CultureInfo.InvariantCulture);
        await Send($"From: {account.Address}\r\nTo: {account.Address}\r\nDate: {stamp}\r\nSubject: MultiTunnelDL - {item.Kind}\r\n"+
            $"Message-ID: <{item.Sequence}.{item.At.UtcTicks}@client.invalid>\r\nContent-Type: text/plain; charset=us-ascii\r\n\r\n"+
            $"MultiTunnelDL\r\nEvent {item.Sequence} - {item.Kind}\r\n{stamp}\r\n.",250);
        // The final 250 is acceptance by this server. A missing QUIT reply cannot invalidate it.
    }
}
