using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record LookupAnswer(InspectionResult Result,DateTimeOffset? RetryAfter=null);

internal static class FileReportProvider
{
    internal const string Endpoint="https://www.virustotal.com/api/v3/files/";
    internal static bool ValidKey(string value)=>value.Length==64 && value.All(char.IsAsciiHexDigit);
    internal static DateTimeOffset? ValidUntil(InspectionResult? saved,DateTimeOffset now)
    {
        if(saved==null || saved.CheckedAt>now)return null;
        var lifetime=saved.Status switch
        {
            "unknown"=>TimeSpan.FromMinutes(30),
            "detected" or "suspicious" or "no-findings"=>TimeSpan.FromHours(6),
            _=>TimeSpan.Zero
        };
        var expires=saved.CheckedAt+lifetime;
        return now<expires?expires:null;
    }

    internal static async Task<LookupAnswer> Lookup(HttpClient client,string hash,string token,DateTimeOffset now,CancellationToken stop)
    {
        if(!ValidKey(hash)||!ValidKey(token))throw new FormatException(I18n.Diagnostic("Invalid SHA-256 or invalid API key.", "b1d3e10c741d"));
        using var request=new HttpRequestMessage(HttpMethod.Get,Endpoint+hash.ToLowerInvariant());
        request.Options.Set(Transport.NoRedirect,true);
        request.Headers.Add("x-apikey",token);
        request.Headers.Accept.ParseAdd("application/json");
        LookupAnswer State(string code)=>new(new(code,now));
        try
        {
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            if(response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var retry=response.Headers.RetryAfter;
                var delay=retry?.Delta??(retry?.Date-now)??TimeSpan.FromMinutes(1);
                if(delay<TimeSpan.FromSeconds(60))delay=TimeSpan.FromSeconds(60);
                DateTimeOffset until=delay>DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delay;
                return new(new(response.StatusCode==HttpStatusCode.TooManyRequests?"limited":"error",now),until);
            }
            if(response.StatusCode==HttpStatusCode.NotFound)return State("unknown");
            if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)return State("denied");
            if(response.StatusCode!=HttpStatusCode.OK)return State("error");
            const int maximum=4*1024*1024;
            if(response.Content.Headers.ContentLength>maximum)return State("error");
            await response.Content.LoadIntoBufferAsync(maximum,stop).ConfigureAwait(false);
            using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop).ConfigureAwait(false),
                new JsonDocumentOptions{MaxDepth=48,AllowDuplicateProperties=false});
            var data=document.RootElement.GetProperty("data");
            if(data.GetProperty("type").GetString()!="file" ||
               !hash.Equals(data.GetProperty("id").GetString(),StringComparison.OrdinalIgnoreCase))return State("error");
            var attrs=data.GetProperty("attributes");
            if(attrs.TryGetProperty("sha256",out var sha) && !hash.Equals(sha.GetString(),StringComparison.OrdinalIgnoreCase))
                return State("error");
            if(!attrs.TryGetProperty("last_analysis_stats",out var stats) || !attrs.TryGetProperty("last_analysis_date",out var date))
                return State("unknown");
            var at=DateTimeOffset.FromUnixTimeSeconds(date.GetInt64());
            if(at>now.AddMinutes(5))return State("error");
            int Count(string key)
            {
                var number=stats.GetProperty(key).GetInt32();
                return number is >=0 and <=100000?number:throw new FormatException();
            }
            int bad=Count("malicious"),warn=Count("suspicious");
            int evaluated=bad+warn+Count("undetected")+Count("harmless");
            var status=bad>0?"detected":warn>0?"suspicious":evaluated==0?"unknown":"no-findings";
            return new(new(status,now,at,bad,warn,evaluated));
        }
        catch(Exception e)when(e is HttpRequestException or IOException or FormatException or ArgumentException or
            JsonException or KeyNotFoundException or InvalidOperationException or OverflowException)
        {stop.ThrowIfCancellationRequested();return State("error");}
    }
}
