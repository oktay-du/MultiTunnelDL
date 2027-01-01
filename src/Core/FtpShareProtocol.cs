using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class FtpShareProtocol
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    internal static async Task<(string Command,string Argument)> Read(Stream stream,CancellationToken token)
    {
        // Reading exactly through CRLF also keeps AUTH TLS upgrades free of
        // buffered plaintext, leaving the first TLS record in the socket.
        using var line=new MemoryStream();byte[] one=new byte[1];
        while(line.Length<4096)
        {
            await stream.ReadExactlyAsync(one,token).ConfigureAwait(false);
            if(one[0]==10)
            {
                byte[] bytes=line.ToArray();
                if(bytes.Length==0||bytes[^1]!=13)throw new IOException(I18n.Diagnostic("Invalid FTP line termination.", "9aa0b57c83d4"));
                string value=Utf8.GetString(bytes,0,bytes.Length-1);
                if(value.Any(char.IsControl))throw new IOException(I18n.Diagnostic("FTP command contains control characters.", "7133e6766f64"));
                int space=value.IndexOf(' ');
                string command=(space<0?value:value[..space]).ToUpperInvariant();
                if(command.Length is <2 or >8 || !command.All(char.IsAsciiLetter))throw new IOException(I18n.Diagnostic("Invalid FTP command.", "9a1d20c40586"));
                return(command,space<0?"":value[(space+1)..]);
            }
            line.WriteByte(one[0]);
        }
        throw new IOException(I18n.Diagnostic("FTP command is too long.", "532ac613bd9f"));
    }
    internal static ValueTask Reply(Stream stream,int code,string message,CancellationToken token)=>
        stream.WriteAsync(Encoding.UTF8.GetBytes(code.ToString(CultureInfo.InvariantCulture)+" "+message+"\r\n"),token);
    internal static async Task Features(Stream stream,bool tls,CancellationToken token,bool active=false)
    {
        string[] features=tls?["AUTH TLS","PBSZ","PROT","UTF8","EPSV","PASV","MLST type*;size*;modify*;","SIZE","MDTM","REST STREAM"]:
            ["UTF8","EPSV","PASV","MLST type*;size*;modify*;","SIZE","MDTM","REST STREAM"];
        if(active)features=[..features,"EPRT"];
        await stream.WriteAsync(Encoding.ASCII.GetBytes("211-Features\r\n "+string.Join("\r\n ",features)+"\r\n211 End\r\n"),token).ConfigureAwait(false);
    }
    internal static IPEndPoint ActiveEndpoint(string command,string argument,LocalLink link,IPAddress controlPeer)
    {
        IPAddress address;int port;
        if(command=="PORT")
        {
            if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("PORT requires IPv4.", "4c30ac13b9a1"));
            string[] parts=argument.Split(',');
            if(parts.Length!=6)throw new FormatException(I18n.Diagnostic("Invalid FTP-PORT address.", "45f127157433"));
            byte[] numbers=new byte[6];
            for(int i=0;i<numbers.Length;i++)
                if(parts[i].Length is <1 or >3||!parts[i].All(char.IsAsciiDigit)||
                    !byte.TryParse(parts[i],NumberStyles.None,CultureInfo.InvariantCulture,out numbers[i]))
                    throw new FormatException(I18n.Diagnostic("Invalid FTP-PORT address.", "45f127157433"));
            address=new(numbers.AsSpan(0,4));port=numbers[4]*256+numbers[5];
        }
        else if(command=="EPRT")
        {
            if(argument.Length is <7 or >128||argument[0]<'!'||argument[0]>'~'||char.IsAsciiDigit(argument[0]))
                throw new FormatException(I18n.Diagnostic("Invalid FTP-EPRT address.", "f9496f574b91"));
            string[] fields=argument.Split(argument[0]);
            if(fields.Length!=5||fields[0]!=""||fields[4]!=""||fields[1]!=(link.IsIpv6?"2":"1")||
                !IPAddress.TryParse(fields[2],out var parsed)||parsed.AddressFamily!=link.Family||
                !int.TryParse(fields[3],NumberStyles.None,CultureInfo.InvariantCulture,out port))
                throw new FormatException(I18n.Diagnostic("Invalid FTP-EPRT address.", "f9496f574b91"));
            address=parsed;
        }
        else throw new FormatException(I18n.Diagnostic("Invalid active FTP command.", "c583960f73ee"));
        if(port is <1024 or >65535||!link.IsPeer(address,controlPeer))
            throw new FormatException(I18n.Diagnostic("The active FTP data path must use the same confirmed private counterpart and an unprivileged port.", "3b2389110e2f"));
        return new(link.Peer(address.ToString()),port);
    }
    internal static string PathName(string current,string argument)
    {
        if(argument.Length>2048 || argument.Contains('\\') || argument.Any(char.IsControl))throw new FormatException("Invalid FTP resource path.");
        var names=argument.StartsWith('/')?new List<string>():current.Length==0?new List<string>():current.Split('/').ToList();
        foreach(string part in argument.Split('/'))
        {
            if(part.Length==0||part==".")continue;
            if(part==".."){if(names.Count>0)names.RemoveAt(names.Count-1);continue;}
            names.Add(LocalSendProtocol.FileName(part));
            if(names.Count>16)throw new FormatException(I18n.Diagnostic("FTP path depth is too large.", "3cc00c971184"));
        }
        return string.Join("/",names);
    }
    internal static string Display(string name)=>"/"+name;
    internal static string Machine(WebDavLocalEntry entry,bool full=false)
    {
        string time=entry.Modified>0?new DateTime(entry.Modified,DateTimeKind.Utc).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture):"";
        return "type="+(entry.Directory?"dir":"file")+";"+(entry.Directory?"":"size="+entry.Bytes.ToString(CultureInfo.InvariantCulture)+";")+
            (time.Length==0?"":"modify="+time+";")+" "+(full?Display(entry.Name):entry.Name.Split('/')[^1]);
    }
    internal static string LongList(WebDavLocalEntry entry)
    {
        var time=entry.Modified>0?new DateTime(entry.Modified,DateTimeKind.Utc):new DateTime(2000,1,1,0,0,0,DateTimeKind.Utc);
        string date=time.ToString("MMM dd yyyy",CultureInfo.InvariantCulture);
        return (entry.Directory?"dr-xr-xr-x":"-r--r--r--")+" 1 mtdl mtdl "+entry.Bytes.ToString(CultureInfo.InvariantCulture)+" "+
            date+" "+entry.Name.Split('/')[^1];
    }
}
