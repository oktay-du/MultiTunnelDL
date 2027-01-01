using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class AirPlayHapTransport
{
    internal sealed record LegacyReply(int Status,Dictionary<string,string> Headers,byte[] Body);
    internal async Task<LegacyReply> LegacyExchange(string method,string target,Dictionary<string,string>? extra,
        CancellationToken token,byte[]? body=null,string? contentType=null)
    {
        if(disposed)throw new ObjectDisposedException(nameof(AirPlayHapTransport));
        if(writer!=null||reader!=null||method is not ("OPTIONS" or "ANNOUNCE" or "SETUP" or "RECORD" or "FLUSH" or "SET_PARAMETER" or "TEARDOWN")||
            target!="*"&&!target.StartsWith("rtsp://"+LocalAddress+"/",StringComparison.Ordinal)||
            target.Length>256||target.Any(ch=>char.IsControl(ch)||char.IsWhiteSpace(ch))||
            body?.Length>256*1024||contentType?.Any(char.IsControl)==true)
            throw new FormatException(I18n.Diagnostic("Invalid Legacy RAOP tax request.", "ca21fc02c618"));
        int sequence=rtspSequence++;
        var text=new StringBuilder(method).Append(' ').Append(target).Append(" RTSP/1.0\r\nCSeq: ").Append(sequence)
            .Append("\r\nUser-Agent: MultiTunnelDL/1.0\r\nClient-Instance: ").Append(rtspIdentifier).Append("\r\nDACP-ID: ")
            .Append(rtspIdentifier).Append("\r\nActive-Remote: ").Append(activeRemote).Append("\r\n");
        if(rtspSession!=null)text.Append("Session: ").Append(rtspSession).Append("\r\n");
        foreach(var field in extra??new Dictionary<string,string>())
        {
            if(field.Key is not ("Transport" or "Apple-Challenge" or "Authorization" or "RTP-Info" or "Range")||
                field.Value.Length>4096||field.Value.Any(ch=>ch<32||ch>126))throw new FormatException(I18n.Diagnostic("Invalid RAOP control field.", "4211849ecc41"));
            text.Append(field.Key).Append(": ").Append(field.Value).Append("\r\n");
        }
        if(body!=null)text.Append("Content-Type: ").Append(contentType??"application/octet-stream").Append("\r\n");
        text.Append("Content-Length: ").Append(body?.Length??0).Append("\r\n\r\n");
        await Write(Encoding.ASCII.GetBytes(text.ToString()),token).ConfigureAwait(false);
        if(body is {Length:>0})await Write(body,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
        for(int attempt=0;attempt<4;attempt++)
        {
            string[] status=(await Line(token).ConfigureAwait(false)).Split(' ',3,StringSplitOptions.RemoveEmptyEntries);
            if(status.Length<2||status[0]!="RTSP/1.0"||!int.TryParse(status[1],NumberStyles.None,CultureInfo.InvariantCulture,out int code)||
                code is <100 or >599)throw new IOException(I18n.Diagnostic("Invalid RAOP-RTSP response.", "213ae883b3fa"));
            var headers=await Headers(token).ConfigureAwait(false);
            if(!headers.TryGetValue("CSeq",out string? marker)||!int.TryParse(marker,NumberStyles.None,CultureInfo.InvariantCulture,out int returned)||returned!=sequence)
                throw new IOException(I18n.Diagnostic("The RAOP response is part of another RTSP request.", "85e8929a5414"));
            byte[] response=await ReplyBody(headers,token).ConfigureAwait(false);
            if(code<200)continue;
            if(code is >=200 and <300&&headers.TryGetValue("Session",out var value))
            {
                string id=value.Split(';',2)[0].Trim();
                if(id.Length is <1 or >128||id.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch is not ('-' or '_'))||
                    rtspSession!=null&&rtspSession!=id)throw new IOException(I18n.Diagnostic("Invalid RAOP session identifier.", "6a26ff2cbedb"));
                rtspSession=id;
            }
            return new(code,headers,response);
        }
        throw new IOException(I18n.Diagnostic("Too many RAOP RTSP intermediate messages.", "8900f216cd74"));
    }
    internal bool LegacyHasSession=>rtspSession!=null;
}
