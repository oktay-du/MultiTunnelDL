using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

// No network probes, job changes or host routing changes. Only the last hop sets the market.
internal sealed record MovieRoute(string Id,string Name,string Country,bool Vpn,bool Reachable,bool Recent,
    bool Premium,bool Shared,double Speed,int Ping,int Jitter)
{
    internal string Display=>(Country.Length==0?"Country unknown":Country)+" · "+Name;
    internal string Detail=>Display+(Reachable?" · achievable":" · Unchecked")+
        (Ping==int.MaxValue?"":$" · {Ping} ms")+(Speed>0?$" · {Speed*8/1_000_000:N1} Mbit/s":"");

    internal static MovieRoute? Select(MovieRoute[] routes,string[] countries,string manual="",string market="")
    {
        if(market!="" && countries.Length>0 && !countries.Contains(market))return null;
        var eligible=routes.Where(x=>market!=""?x.Country==market:countries.Length==0 || countries.Contains(x.Country));
        if(manual!="")return eligible.FirstOrDefault(x=>x.Id==manual);
        return eligible.Where(x=>x.Vpn)
            .OrderByDescending(x=>x.Reachable || x.Recent)
            .ThenByDescending(x=>x.Premium).ThenBy(x=>x.Shared)
            .ThenByDescending(x=>x.Recent)
            .ThenByDescending(x=>x.Speed).ThenBy(x=>x.Ping).ThenBy(x=>x.Jitter)
            .ThenBy(x=>x.Id,StringComparer.Ordinal).FirstOrDefault();
    }
}

public sealed partial class Engine
{
    internal static string MovieCountry(Profile profile)
    {
        Profile exit;
        try{exit=profile.Type==Transport.ChainProfileType?Transport.ReadChain(profile)[^1]:profile;}
        catch(Exception e) when(e is FormatException or System.Text.Json.JsonException or IndexOutOfRangeException or IOException or ArgumentException){return "";}
        string country=exit.Country??RouteRegions.Infer(exit.Name);
        // Recognise WireGuard filenames with a country and city code. Do not infer from content language or the first hop.
        if(country.Length==0 && exit.Type is "sing-box/wireguard" or "xray/wireguard" or "upstream/awg" or "sing-box/openvpn-client")
        {
            var match=Regex.Match(exit.Name,@"(?i)^(?:surfshark[ \-_]+)?([a-z]{2})[-_][a-z]{3}(?:[-_.\s(]|$)",RegexOptions.CultureInvariant);
            if(match.Success)country=match.Groups[1].Value;
        }
        if(country.Length==0 && profile.Type==Transport.ChainProfileType)country=profile.Country??"";
        try{return RouteRegions.ValidateCountry(country).ToUpperInvariant();}
        catch(FormatException){return "";}
    }

    private static bool EligibleExternalProfile(Profile p)=>p.Enabled && !p.TorrentOnly &&
        p.Id is not (NativeWindowsRoute or DirectRoute or LauncherWindowsVpn or ByeDpiBrowserRoute) &&
        p.Type is not ("tor" or "direct") && p.Health is "Reachable" or "Unchecked";

    internal MovieRoute[] MovieRoutes()
    {
        lock(gate)
        {
            return DownloadCandidates().OfType<Profile>().Where(EligibleExternalProfile).DistinctBy(p=>p.Id)
                .Select(p=>new MovieRoute(p.Id,p.Name,MovieCountry(p),IsLauncherProtocol(p),
                    p.Health=="Reachable",!string.IsNullOrEmpty(RecentExit(p)),p.FreeTier==false,
                    p.PublicSource??p.SourceName!=null,p.MeasuredDownload??p.BytesPerSecond??0,
                    p.Latency??int.MaxValue,p.JitterMs??int.MaxValue)).ToArray();
        }
    }

    private static void RequireMovieRoute(Profile? p,string id,string country)
    {
        if(p==null || !EligibleExternalProfile(p) || p.Id!=id || MovieCountry(p)!=country)
            throw new IOException(I18n.Diagnostic("Tunnel or country of origin has changed. Please select the provider again.", "98cbec5f637a"));
    }

    internal bool CanOpenMovie(string id,string country)=>MovieRoutes().Any(x=>x.Id==id && x.Country==country);
}
