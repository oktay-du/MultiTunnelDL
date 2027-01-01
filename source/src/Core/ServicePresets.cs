namespace MultiTunnelDL.Core;

public sealed record ServicePreset(string Name,string Kind,string Endpoint,string Credential,string? Hint=null);

public sealed partial class Engine
{
    // Editable starting points for explicitly configured services. No connection is made while displaying a preset.
    public static ServicePreset[] ServicePresets()=>
    [
        new("Prowlarr","prowlarr","http://127.0.0.1:9696/","API keys","Active indexers can be included in the joint search."),
        new("Sonarr","sonarr","http://127.0.0.1:8989/","API keys"),
        new("Radarr","radarr","http://127.0.0.1:7878/","API keys"),
        new("Lidarr","lidarr","http://127.0.0.1:8686/","API keys"),
        new("Readarr","readarr","http://127.0.0.1:8787/","API keys"),
        new("Kodi","kodi","http://127.0.0.1:8080/","Password","Set up JSON-RPC web server in Kodi."),
        new("Jellyfin","jellyfin","http://127.0.0.1:8096/","API keys","User ID optional."),
        new("Emby","emby","http://127.0.0.1:8096/","API keys","User ID optional."),
        new("Plex","plex","http://127.0.0.1:32400/","Plex-Token"),
        new("Home Assistant","home-assistant","http://127.0.0.1:8123/","Zugriffstoken"),
        new("OwnTone","owntone","http://127.0.0.1:3689/","Optional HTTP Basic Password","Enter the address of the existing OwnTone server. Manage library and multiroom output."),
        new("Navidrome / OpenSubsonic","subsonic","http://127.0.0.1:4533/","Password or API key","If you have a password, enter the username; if you have an API key, leave the user field blank if the server supports this OpenSubsonic extension."),
        new("Subsonic / Airsonic","subsonic","http://127.0.0.1:4040/","Password","Provide the username and address of the existing music server."),
        new("Google Cast","cast","","SHA-256 fingerprint","Enter private device IP and port 8009, check certificate."),
        new("AirPlay","airplay","","","Enter Private Device IP and AirPlay HTTP port."),
        new("AirPlay 1 / RAOP","raop","","","Enter private device IP, RTSP port (mostly 5000), home network adapter and optional device password."),
        new("DLNA","dlna","","","Enter the recipient's private AVTransport control address."),
        new("NZBGet","nzbget","http://127.0.0.1:6789/","Password","Enter the username separately."),
        new("SABnzbd","sabnzbd","http://127.0.0.1:8080/","API keys"),
        new("qBittorrent","qbittorrent","http://127.0.0.1:8080/","Password","Enter the username separately."),
        new("Deluge","deluge","http://127.0.0.1:8112/","WebUI password"),
        new("NZBGeek","newznab","https://api.nzbgeek.info/api","API keys"),
        new("NZBFinder","newznab","https://nzbfinder.ws/api","API keys"),
        new("a.b.NZB","newznab","https://abnzb.com/api","API keys"),
        new("Newznab","newznab","","API keys"),
        new("Torznab","torznab","","API keys"),
        new("Torrent-RSS","torrent-rss","","Optional access token"),
        new("Real-Debrid","real-debrid","","API-Token"),
        new("AllDebrid","alldebrid","","API-Token")
    ];
}
