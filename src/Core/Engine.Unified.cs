namespace MultiTunnelDL.Core;

public sealed record FeatureGroup(string Name,
    [property:System.Text.Json.Serialization.JsonIgnore] string[] References, string Available,
    [property:System.Text.Json.Serialization.JsonIgnore] string Pending, string[] Actions);
public sealed record BrowserTaskSummary(string Id, string Name, string Kind, string Status, long Bytes, long? Total);
public sealed record BrowserTaskPage(bool Desktop, string Version, BrowserTaskSummary[] Downloads);
public sealed record IntegrationOverview(bool YoutubeEnabled, bool YtDlp, bool Ffmpeg, bool Deno,
    bool BrowserIntake, DateTimeOffset? LastBrowserContact, FeatureGroup[] Features);

public sealed partial class Engine
{
    private DateTimeOffset? lastBrowserContact;

    public BrowserTaskPage BrowserTasks()
    {
        lock (gate)
        {
            lastBrowserContact = DateTimeOffset.UtcNow;
            // Browser clients only see browser-originated jobs. No paths, URLs, credentials or transfer errors.
            var rows = state.Jobs.Where(j => j.BrowserOrigin != null).OrderByDescending(j => j.BrowserOrigin!.StagedAt)
                .Take(150).Select(j => new BrowserTaskSummary(j.Id, BrowserLabel(j), j.Kind, j.Status, j.Bytes, j.Total)).ToArray();
            return new(AcceptBrowserIntake, typeof(Engine).Assembly.GetName().Version?.ToString(3) ?? "", rows);
        }
        static string BrowserLabel(DownloadItem j)
        {
            string name = j.Status == "Finished" ? Path.GetFileName(j.File) : j.BrowserOrigin?.Host ?? j.Kind;
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['?', '#', '@', '/', '\\', ':']) >= 0) return j.Kind;
            return new string(name.Where(c => !char.IsControl(c)).Take(150).ToArray());
        }
    }

    public IntegrationOverview Integrations()
    {
        static bool LocalTool(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { return File.Exists(LocalShareFiles.ValidatePath(path)); }
            catch (Exception e) when (ContentError(e)) { return false; }
        }
        YouTubeOptions video;
        string? mux;
        DateTimeOffset? contact;
        lock (gate) { video = state.YouTube; mux = state.Settings.HlsFfmpegPath; contact = lastBrowserContact; }
        return new(video.Enabled, LocalTool(video.Executable), LocalTool(video.FfmpegExecutable) || LocalTool(mux),
            LocalTool(video.DenoExecutable), BrowserDownloadCapture().Enabled, contact, FeatureGroups());
    }

    public static FeatureGroup[] FeatureGroups() =>
    [
        new("Video and browser", ["Mister Download Manager", "rayburst-connect", "Apocalipse Download Manager", "Chrome", "Edge", "Brave"],
            "Side links, image selection and media in the active tab, transfer with domain and file filters, browser jobs, YouTube single video, HLS and DASH.",
            "Set up and signed updates of utilities, full playlists, multipage galleries, Firefox and remote control via mobile device.",
            ["new", "page", "Browser", "Plugins", "HTTP", "Downloads"]),
        new("Packages, archives and hosts", ["JDownloader 2", "Gopeed", "OmniGet", "Ghost Downloader 3"],
            "Links collectors, crawl jobs, packages, hoster accounts, built-in extensions, ZIP, TAR, RAR and 7z depending on format.",
            "Check additional hosts and package rules individually. Don't require any plugin compatibility.",
            ["new", "import", "Plugins", "Accounts", "archive", "Downloads"]),
        new("Multiple sources and Metalink", ["Motrix", "aria2", "aria2-next", "imFile Desktop", "GDownload", "hydra", "Ketch"],
            "HTTP sub-areas, resumption, HTTPS sources from metalink, checksums, FTP, magnet and torrent, CLI and local API.",
            "SFTP, multiple metalink mirrors in the same job, Aria2-RPC compatibility and device synchronization.",
            ["new", "import", "HTTP", "FTP / FTPS", "Torrent", "eD2k"]),
        new("Queues and connections", ["curl", "AB Download Manager", "FluxDown", "rayburst", "Mister Download Manager"],
            "HTTP, FTP and FTPS, schedules, priorities, transmission limits, protected routes and queues.",
            "SCP, SFTP and other curl protocols as well as profile-specific schedules.",
            ["new", "queue", "Downloads", "HTTP", "FTP / FTPS", "tunnels"]),
        new("Streaming and audio", ["Varia", "FlameGet", "Ghost Downloader 3", "rayburst", "FluxDown", "yt-dlp", "FFmpeg"],
            "HLS, DASH, time-limited HLS live recording, track selection and merging with local FFmpeg.",
            "General yt-dlp websites, separate audio export profiles and additional video sources.",
            ["new", "page", "HTTP", "Plugins", "library"]),
        new("Cloud shares", ["GeZi-downloader", "YunGet", "gezi-quark-downloader-main", "LimeWire"],
            "Public direct links, hoster accounts, cloud sharing of LimeWire and file selection for supported extensions.",
            "Own adapters for Quark, UC, Aliyun Drive, Xunlei and Baidu with login, file tree and resumption.",
            ["new", "cloud", "Accounts", "Plugins"]),
        new("Torrents, magnets and seeding", ["qBittorrent", "qBittorrent Enhanced Edition", "Deluge", "µTorrent", "PikaTorrent", "BATorrent", "Motrix"],
            "Magnet, V1/V2, Tracker, DHT, Webseeds, Bit checker, search provider, file selection and seeding. Library shows web vouchers.",
            "Advanced peer rules, playback during loading, poster view and full client parity.",
            ["new", "import", "search", "Torrent", "create", "library", "Plugins"]),
        new("BiglyBT, Vuze and I2P", ["BiglyBT", "Vuze", "Azureus"],
            "Profile import, torrent diagnosis, I2P torrents, SAM, peer exchange and I2P seeding separate from the public network.",
            "Interoperability and additional swarming and chat functions in the respective network are decreasing.",
            ["bigly", "Torrent", "I2P", "library"]),
        new("eMule and Gnutella", ["eMule", "eDonkey", "LimeWire 4.16.7", "LimeWire Classic", "GDownload", "Gopeed"],
            "eD2k links and collections, Kad and Gnutella searches, downloads, shares and sources per file.",
            "Publications and counterparts are confirmed separately per network.",
            ["search", "import", "eD2k", "Gnutella", "library"]),
        new("Rooms and file networks", ["Napster Music Community", "OpenNap", "WinMX", "Ares", "KaZaA P2P", "Kazaa Media Desktop", "K-Lite", "KLR"],
            "OpenNap servers and shares, WinMX WPN, Ares and FastTrack through their own dialogs.",
            "Native uploads for WPN, Ares and FastTrack, additional room functions and independent counterparts.",
            ["search", "opennap", "winmx", "ares", "fasttrack", "chat", "library"]),
        new("Usenet and repair", ["NZBGet", "SABnzbd"],
            "Internal NCB engine, indexer, replacement server, yEnc and PAR2. External clients are optional.",
            "Live proof of each external route and posting with confirmed article IDs.",
            ["new", "import", "search", "NZB", "library"]),
        new("Tunnels and secure browsing", ["Hiddify", "Tor Browser", "JumpJumpVPN", "Psiphon3"],
            "Profile import, tunnel management, proxy browser and separate routes. No additional programs are started automatically.",
            "JumpJumpVPN as its own provider and full compatibility with foreign clients. Browser profiles do not replace a tested Tor browser installation.",
            ["tunnels", "browser", "VPN", "Proxy"])
    ];
}
