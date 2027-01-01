namespace MultiTunnelDL.Core;

/// <summary>Only non-secret, typed values with an equivalent control. Never execute a foreign setting.</summary>
public sealed record AppSettingPreset(int App, string Key, string Target, int Value, string Label, bool Commented = false)
{
    public string Program => AppReferenceCatalog.Find("#"+App).Single().Name;
    public string Title => Program+" · "+Label+(Commented?" (auskommentiert)":"");

    private static readonly AppSettingPreset[] Choices =
    [
        new(1,"engine.maxConcurrentDownloads","Parallel",10,"10 simultaneous downloads"),
        new(8,"maxConcurrentDownloads","Parallel",3,"3 simultaneous downloads"),
        new(9,"max-concurrent-downloads","Parallel",6,"6 simultaneous downloads"),
        new(11,"max-concurrent-downloads","Parallel",5,"5 simultaneous downloads"),
        new(18,"download.maxConcurrentDownloads","Parallel",4,"4 simultaneous downloads"),
        new(23,"max_concurrent_downloads","Parallel",1,"1 Download at the moment"),
        new(24,"max_active_downloads","Parallel",3,"3 simultaneous downloads"),
        new(48,"app_settings.advanced.max_concurrent_downloads","Parallel",2,"2 simultaneous downloads"),
        new(1,"app.autofillClipboardLinks","ClipboardSuggestions",1,"Suggest left-handed"),
        new(14,"settings.monitor_clipboard","ClipboardSuggestions",0,"Link proposals from"),
        new(24,"capture_clipboard","ClipboardSuggestions",0,"Link proposals from"),
        new(1,"speedLimit.alt.download","DownloadLimitKiB",512,"Alternatives Limit 512 KiB/s"),
        new(1,"speedLimit.base.download","DownloadLimitKiB",0,"No common limit"),
        new(9,"max-overall-download-limit","DownloadLimitKiB",0,"No common limit"),
        new(11,"max-overall-download-limit","DownloadLimitKiB",0,"No common limit"),
        new(11,"auto-file-renaming","FileCollision",0,"Rename the same file names"),
        new(1,"remote-time","HttpUseServerFileTime",0,"Server time from"),
        new(9,"remote-time","HttpUseServerFileTime",0,"Server time from"),
        new(11,"remote-time","HttpUseServerFileTime",1,"Server time on"),
        new(19,"remote-time","HttpUseServerFileTime",1,"Server time on"),
        new(11,"continue","HttpResume",1,"Verified resumption"),
        new(13,"download_segments","HttpConnections",5,"5 HTTP connections per file"),
        new(18,"download.maxConnectionsPerDownload","HttpConnections",4,"4 HTTP connections per file"),
        new(23,"default_segments","HttpConnections",8,"8 HTTP connections per file"),
        new(1,"engine.seedRatio","TorrentAutoSeedRatioPercent",100,"Seeding target 100 %"),
        new(9,"seed-ratio","TorrentAutoSeedRatioPercent",200,"Seeding target 200 %"),
        new(11,"seed-ratio","TorrentAutoSeedRatioPercent",200,"Seeding target 200 %"),
        new(18,"torrent.seedRatioPercent","TorrentAutoSeedRatioPercent",0,"No relative objective"),
        new(1,"enable-peer-exchange","TorrentPeerExchange",1,"PEX an"),
        new(9,"enable-peer-exchange","TorrentPeerExchange",1,"PEX an"),
        new(11,"enable-peer-exchange","TorrentPeerExchange",1,"PEX an"),
        new(19,"enable-peer-exchange","TorrentPeerExchange",1,"PEX an"),
        new(9,"enable-dht","TorrentDht",1,"DHT an"),
        new(11,"enable-dht","TorrentDht",1,"DHT an"),
        new(19,"enable-dht","TorrentDht",1,"DHT an"),
        new(41,"ParRepair","UsenetPar2Repair",1,"PAR2 repair"),
        new(41,"Server2.Connections","UsenetConnections",4,"Server 2 · 4 connections",true),
        new(41,"Server3.Connections","UsenetConnections",1,"Server 3 · 1 connection",true)
    ];

    public static AppSettingPreset[] Find(string? filter = null)
    {
        var term=filter?.Trim() ?? "";
        return Choices.Where(x=>term.Length==0 || x.Target.Contains(term,StringComparison.OrdinalIgnoreCase) ||
            x.Key.Contains(term,StringComparison.OrdinalIgnoreCase) || x.Title.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}
