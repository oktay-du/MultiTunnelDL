using System.IO.Pipes;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record Reply(bool Ok, object? Result, string? Error = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ErrorCode = null);

public static class Commands
{
    private static readonly JsonSerializerOptions InputJson = new(Storage.Json)
    { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };

    public static object Schema => new
    {
        version = 1,
        sharedSetupV3 = LocalAiBridge.SharedSetupV3Status,
        appVersion = typeof(Commands).Assembly.GetName().Version!.ToString(3),
        dataDirectory = "%LOCALAPPDATA%\\MultiTunnelDL",
        protocol = "JSON per command on stdout. Exit 0 on success, 1 on command error, 130 on interrupt.",
        commands = new[]
        {
            new { usage = "capabilities", description = "Discover the platform and shared CLI/MCP operations." },
            new { usage = "status", description = "Read settings, jobs and profile health without profile credentials." },
            new { usage = "add <url> [url...]", description = "Enqueue HTTP(S), HLS, FTP(S), remote .torrent and magnet jobs, ignoring duplicate links." },
            new { usage = "torrent <file> [file...]", description = "Enqueue local BitTorrent v1 metadata files." },
            new { usage = "run", description = "Start the queue and wait until idle, blocked, paused or rate limited." },
            new { usage = "pause", description = "Pause assigning new downloads. Active downloads continue." },
            new { usage = "queue-stop | queue-stop-after <id|off>", description = "Pause active transfers or set a persistent queue stop marker." },
            new { usage = "weekly-queue [off | \"Monday 08:00-18:00 [download-kib] [upload-kib]\" ...]", description = "Set local-time windows for automatic queue starts and optional download and upload limits." },
            new { usage = "link-filters [off | \"host: example.org\" \"ext: .exe\" ...]", description = "Read or replace exclusion rules for new links and downloads." },
            new { usage = "torrent-rss | torrent-rss set <service> <route> <minutes> <include> <exclude|-> <true|false> [rule-name] | torrent-rss refresh <service> [rule-name] | torrent-rss remove <service> [rule-name]", description = "Schedule and filter saved HTTPS Torrent RSS/Atom sources over a fixed protected route." },
            new { usage = "par2-repair <volume.par2> [volume.par2 ...]", description = "Verify PAR2 and reconstruct supported files into a new folder alongside the volume." },
            new { usage = "ed2k-file <path> [ed2k-link]", description = "Build or verify an eD2k file link using a local file, without contacting any server." },
            new { usage = "opennap-serve <index-port> <data-port> [files...] | opennap status | opennap share <file> | opennap unshare <name> | opennap search <host:port> <nick> <query>", description = "Run or use an OpenNap hub and local share catalog." },
            new { usage = "opennap send <endpoint> <nick> <room> <message> [secret-file]", description = "Send one explicit room message and report a matching server echo or an unconfirmed write." },
            new { usage = "profile-list-run <source-id> <run-id>", description = "Read one stored profile list refresh with its content revision." },
            new { usage = "task-transport <task-id> <run-id>", description = "Read one stored or active download transport attempt." },
            new { usage = "usenet-attempt <task-id> <attempt-id>", description = "Read one stored or active native Usenet attempt." },
            new { usage = "opennap downloads [json] | opennap download-receipt <id>", description = "Read stored transfer receipts, optionally matching one reviewed download revision." },
            new { usage = "opennap download-preview <json>", description = "Review a selected OpenNap hit, destination and expected checksums without connecting to a server." },
            new { usage = "opennap download <json> [secret-file]", description = "Download a selected OpenNap hit to a new local path using the original server." },
            new { usage = "opennap uploads [offset limit] | opennap uploads-json <json> | opennap upload <receipt-id>", description = "Read the saved OpenNap upload history without starting the server." },
            new { usage = "opennap cancel-upload <reservation-id>", description = "Remove one still-pending OpenNap upload reservation." },
            new { usage = "opennap stop-upload <id>", description = "Request cancellation of one active OpenNap upload and retain its receipt." },
            new { usage = "opennap upload-options [<per-user> <rate-kib>]", description = "Read or change the running OpenNap server's upload limits and recent observations." },
            new { usage = "opennap wsx preview <file> [--include-ip] | opennap wsx import <file> <preview-sha256> [--include-ip] <line>... | opennap wsx list | opennap wsx remove <id>", description = "Preview local WinMX files and save explicitly selected OpenNap servers and groups." },
            new { usage = "opennap wsx import-reviewed <json> | opennap wsx history", description = "Save checked WSX lines with the reviewed catalog revision and read local import receipts." },
            new { usage = "opennap wsx export-preview <json> | opennap wsx export <json>", description = "Review or export saved OpenNap servers and groups as a local WSX file." },
            new { usage = "opennap wsx meta <id>", description = "Ask one saved OpenNap META server for its target address over the protected route." },
            new { usage = "winmx wpn status | winmx wpn operation <id> | winmx wpn stop <id>", description = "Read a live or stored WinMX operation by ID, or cancel an active operation." },
            new { usage = "winmx wpn config | winmx wpn config on <primary> <nick> | winmx wpn config off | winmx wpn check | winmx wpn search <term> [--grouped] | winmx wpn rooms | winmx wpn preview <json> | winmx wpn download <json> | winmx wpn verify <json>", description = "Connect as a secondary to a saved WinMX primary. Read results or download one selected file over the protected legacy route." },
            new { usage = "winmx chat status [after] | winmx chat join <room> | winmx chat send <session-id> <text> [delivery-id] | winmx chat delivery <session-id> <delivery-id> | winmx chat leave <session-id>", description = "Join a selected WPN chat with the running desktop or CLI service. Read room state and new messages, send one message explicitly, or leave." },
            new { usage = "ares select-sources <json> | ares queue-selected <json>", description = "Build an Ares file link from an explicit ordered subset of its existing TCP sources." },
            new { usage = "ares verify <json>", description = "Compare a selected local file with an Ares file link and optional SHA-256 without contacting peers." },
            new { usage = "ares inspect <arlnk>", description = "Decode an Ares file or room link locally and report its metadata." },
            new { usage = "fasttrack config | fasttrack config on [<ip:port> [nickname]] | fasttrack config off", description = "Save or read the selected KaZaA / FastTrack supernode." },
            new { usage = "fasttrack status | fasttrack check", description = "Read adapter status or check the single configured supernode over the protected VPN." },
            new { usage = "fasttrack search <query> [all|audio|video|images|documents|software] | fasttrack locate <hash-or-link>", description = "Search FastTrack and return links for the standard download intake." },
            new { usage = "fasttrack verify <json>", description = "Verify a local file against a FastTrack ID or link and optional SHA-256." },
            new { usage = "fasttrack queue <link-or-hash> [--sha256 <digest>]", description = "Stage one FastTrack source paused using the protected download policy." },
            new { usage = "fasttrack inspect <sig2dat-or-magnet>", description = "Read the file name, length and legacy FastTrack identifier locally." },
            new { usage = "fasttrack inspect-export <text>", description = "Preview KaZaA links and K-Sig text, HTML or BBCode exports without opening them." },
            new { usage = "fasttrack inspect-export-file <path>", description = "Read links from one local K-Sig HTML or text export." },
            new { usage = "fasttrack import-preview <path> | fasttrack import-queue <json>", description = "Review a local K-Sig export or DAT metadata and stage explicitly selected rows with a matching digest." },
            new { usage = "fasttrack inspect-dat <path>", description = "Read the checksum-validated metadata footer of one local KaZaA DAT file." },
            new { usage = "fasttrack inspect-ip-filter <path>", description = "Preview IPv4 ranges, filter levels and line errors in a local legacy IP list." },
            new { usage = "fasttrack identify-file <path>", description = "Calculate the legacy FastTrack file identifier and report the number of sampled bytes." },
            new { usage = "ares config | ares config on <supernode> <nick> | ares config off | ares check | ares search <term> | ares resolve <arlnk> [term]", description = "Choose one Ares supernode and use the protected route for an explicit login or search." },
            new { usage = "ares chat status [after] | ares chat join <arlnk> | ares chat send <session-id> <text> [delivery-id] | ares chat delivery <session-id> <delivery-id> | ares chat leave <session-id>", description = "Use a selected Ares room with the running desktop or CLI service. The room link must contain one public IPv4 endpoint." },
            new { usage = "opennap browse <ip:port> <nick> <user> | opennap presence <ip:port> <nick> <user> [user...] | opennap rooms <ip:port> <nick> [room]", description = "Inspect files, hotlist notifications, rooms and room members on one OpenNap server." },
            new { usage = "connection-sources [configured] | connection-export <new.tsv> | connection-routes | connection-jobs", description = "Inspect protocol endpoints, route evidence and sources used by download jobs." },
            new { usage = "ed2k-bootstrap [tcp|kad] [apply [--host-vpn]]", description = "Preview or apply eMule Security lists over a protected VPN." },
            new { usage = "peer-ingress", description = "Show current eD2k, Kad and Gnutella ingress evidence without a probe." },
            new { usage = "ed2k-roles", description = "Read saved eD2k role and route permissions offline." },
            new { usage = "set ed2k-{search-servers|search-kad|transfer|resolve-servers|resolve-kad|receive} <true|false>", description = "Change one eD2k role. The master switch still applies." },
            new { usage = "set ed2k-{search-path|receive-path} <inherit|app|host>", description = "Choose a protected route per role." },
            new { usage = "ed2k-check [tcp|kad]", description = "Check configured eD2k TCP and Kad UDP endpoints over the protected VPN." },
            new { usage = "ed2k-shares publications [<json>] | ed2k-shares publication <id> | ed2k-shares verify <path>", description = "Read publication rounds or check an explicitly selected eD2k share against its saved size and digest." },
            new { usage = "ed2k-shares uploads [offset limit] | ed2k-shares uploads-query <json> | ed2k-shares upload <id> | ed2k-shares cancel <queue-id>", description = "Read upload attempts or remove one waiting eD2k reservation." },
            new { usage = "ed2k-shares list|status|stop | ed2k-shares preview <folder> | ed2k-shares add <file> [file...] | ed2k-shares remove <file> | ed2k-shares link <file> | ed2k-shares start <upload-kib> [server|kad <forwarded-port> <observer-route>]", description = "Serve selected eD2k shares directly, via LowID, or via Kad with an existing protected TCP port forward." },
            new { usage = "ed2k-verification <task-id> <run-id>", description = "Read a stored eD2k verification run by its transport run ID." },
            new { usage = "ed2k-diagnostics <id>", description = "Read eD2k verified parts and the saved download verification totals." },
            new { usage = "gnutella config | gnutella config <on|off> [app-vpn|windows-vpn] [ip:port...] | gnutella status | gnutella check", description = "Configure Gnutella peers and the protected VPN route, read the local status or check configured ultrapeers." },
            new { usage = "gnutella push routes | gnutella push off | gnutella push on [bind|<forwarded-tcp-port> <observer-route>]", description = "Configure Gnutella callbacks over the protected VPN or reuse the saved setup." },
            new { usage = "gnutella oob config | gnutella oob off | gnutella oob on [<forwarded-udp-port> <observer-route>]", description = "Configure token-verified UDP search results on an existing protected Windows-VPN port forward." },
            new { usage = "queue-batch <operation-id>", description = "Read one stored URL batch receipt by its client operation ID." },
            new { usage = "queue-preview <json> | queue-links <json>", description = "Review a URL batch without contacting sources, or add it paused. Pass expectedRevision to bind the preview and operationId to safely repeat a saved request." },
            new { usage = "fasttrack-transfer <task-id> <run-id>", description = "Read a FastTrack transfer by transport run ID, including peer attempts and the final file check." },
            new { usage = "ares-transfer <task-id> <run-id>", description = "Read one Ares transfer by its protocol or transport run ID." },
            new { usage = "gnutella-transfer <task-id> <run-id>", description = "Read Gnutella peer and Mojito evidence for one download transport run." },
            new { usage = "gnutella-shares publications [json] | gnutella-shares publication <id>", description = "Read per-ultrapeer publication attempts, QRP evidence and the number of result entries sent." },
            new { usage = "gnutella-shares uploads [offset limit] | gnutella-shares upload <receipt-id>", description = "Read saved Gnutella file and THEX upload receipts." },
            new { usage = "gnutella-shares list|status|stop | gnutella-shares add <file> [file...] | gnutella-shares remove|link|verify <id> | gnutella-shares start <port> <observer-route> <upload-kib> [direct|publish]", description = "Manage selected Gnutella files and serve them through an existing, confirmed VPN port forward." },
            new { usage = "gnutella mojito config | gnutella mojito config off | gnutella mojito config on [manual|downloads] [ip:port...] | gnutella mojito check | gnutella mojito lookup file <sha1> [filename] | gnutella mojito lookup <push|node> <client-id|node-id>", description = "Query the Mojito DHT over protected UDP and prepare file links." },
            new { usage = "serve", description = "Keep a headless engine running for local CLI and MCP commands until standard input closes." },
            new { usage = "mcp", description = "Serve the discoverable automation tools over JSON-RPC on standard input and output." },
            new { usage = "set ed2k-downloads <true|false>", description = "Enable eD2k transfers over the configured launcher VPN." },
            new { usage = "torrent-file-details <id>", description = "Read per-file selection, progress and verified source for one public or I2P torrent." },
            new { usage = "torrent-peer-details <id>", description = "Show verified bytes by reachable peers for an active torrent transfer." },
            new { usage = "torrent-verification <task-id> <run-id>", description = "Read one active or saved Torrent piece verification receipt." },
            new { usage = "torrent-diagnostics <id> | torrent-incoming-status <id>", description = "Read verified pieces, peers, tracker replies and server retry deadlines, webseeds and verified incoming handshakes." },
            new { usage = "set torrent-utp <true|false>", description = "Allow experimental outbound µTP fallback on an approved UDP tunnel." },
            new { usage = "set nntp-connections <1..8>", description = "Set the number of connections used for different files within one NZB." },
            new { usage = "qbit-plugin-install <client> <https-url.py> | deluge-plugin-install <client> <package.egg>", description = "Import an explicitly selected third-party package into the configured external torrent client." },
            new { usage = "qbit-plugin-preview <plugin.py|archive.zip> [sha256] | qbit-plugin-package <client> <plugin.py|archive.zip> [sha256]", description = "Import local Python search plugins through the configured qBittorrent client." },
            new { usage = "set download-limit-kib <0..1000000>", description = "Set the shared bandwidth limit for the built-in downloader. 0 disables it." },
            new { usage = "set <http-connections|http-download-user-agent|http-download-headers|http-use-server-time|hls-connections|hls-segment-retries|hls-live-minutes|hls-ffmpeg> <value>", description = "Configure download connections, origin-scoped headers, timestamps, HLS/DASH segment retries, HLS live duration or a local muxer." },
            new { usage = "set http-tls-exceptions <off|https://host[:port],...>", description = "Default off. Ignore certificate chain and host name for anonymous HTTPS file requests to exact origins. No redirects or accounts. May allow tampered files." },
            new { usage = "task-limit <id> <0..1000000>", description = "Set the bandwidth limit for one task, in addition to the global limit." },
            new { usage = "task-statistics <id>", description = "Read measured transfer rates and per-task history." },
            new { usage = "task-checksum <id> <checksum> | task-events", description = "Set the verification checksum or read task events." },
            new { usage = "posting-simulation <json>", description = "Offline simulation only. Preview with permission allowed, then confirm revision and rightsConfirmed. No real posting or provider." },
            new { usage = "sharing-stop <json>", description = "Stop local sharing for id, including pending permits. Unlock only with explicit unlock and the returned revision. Never removes copied files." },
            new { usage = "torrent-https <json>", description = "List eligible HTTPS jobs by name and length for a public torrent. Set choice with revision only on explicit approval, or off to detach. No fetch until resumed." },
            new { usage = "task-routes <json>", description = "Review saved routes with id. To pin an eligible route, pause the task and submit id, revision and choice. Never starts a transfer." },
            new { usage = "local-ranges <json>", description = "Select a local donor for verified ranges of a paused transfer. Preview with id, set choice and revision after approval, or off to detach." },
            new { usage = "sharing-status JOB", description = "Show target decisions and documented bytes. No probes and no client launch." },
            new { usage = "sharing-rules [set <json>]", description = "Review or edit this local profile's future rules. Fields revision, source, category, target, mode (ask, private, automatic). Automatic requires rightsConfirmed and exact selection." },
            new { usage = "recovery-options [JOB] | recovery-options set <json>", description = "Review or update PAR2 settings with revision, optional jobId and policy (enabled, percent, limitMiB). Null job policy restores inheritance." },
            new { usage = "content-export <json>", description = "Export checked local files under Freigaben. Required id and expectedKey. Optional target all/manifest/network/par2, preview, recovery, packageRevision and extracted. Never posts or uploads." },
            new { usage = "content-package <json>", description = "Choose local files by opaque IDs. JSON fields: id, action (options, preview, save, forget, relocation-preview, slots), extracted, choices, expectedRevision. Use savedRevision as expectedRevision without choices for slots (local network evidence) or relocation-preview (local destination and rollback simulations). No network access, file moves or publication." },
            new { usage = "integrations", description = "Show the unified features, helper configuration and open capabilities." },
            new { usage = "app-references [name or topic]", description = "Read the built-in app comparison, implementation status, sources and acceptance criteria. Does not inspect the PC." },
            new { usage = "app-options [text] | app-audit <report.html>", description = "Search the local options guide or count report entries. No network or script execution." },
            new { usage = "nzb-feeds [templates | stop <id>]", description = "List status only or show the optional RSS and weekly schedule templates. Stop prevents the next automated poll, leaving queued jobs alone." },
            new { usage = "app-presets [text]", description = "List native setting templates including inactive examples. Does not change settings." },
            new { usage = "source-lists [id ...]", description = "List private source presets or compare multiple versions of one protocol. No addresses or network requests." },
            new { usage = "ares dht list | ares dht bootstrap <saved-id> [--addresses] | ares dht sources <saved-id> <sha1> [--addresses]", description = "List saved IDs or query one saved Ares DHT contact via protected UDP. Sources sends the file hash only when Ares is enabled." },
            new { usage = "winmx wpn caches | winmx wpn cache <saved-id> <7950|7951|7952> [--addresses]", description = "List IDs or explicitly read one saved cache through a protected transport. Never selects a primary." },
            new { usage = "local-source-preview <file> [--addresses]", description = "Review local tracker TXT, Kad JSON/DAT or server.met. No network. Show addresses only if requested." },
            new { usage = "content-grants [run <id> | revoke <id>]", description = "List permissions or use one desktop-approved single-target grant. Run may offer a file. Revoke leaves prior and unrelated shares alone." },
            new { usage = "local-users | --local-user <id> <command>", description = "Show local user IDs or select an unprotected profile at process startup. Password profiles require desktop login and do not accept automation. No in-process account switching." },
            new { usage = "local-security", description = "Read KDF, FIDO2 and recovery policy only. Does not query devices, enroll keys or expose profile settings." },
            new { usage = "file-reviews", description = "Show aggregate local review counts. No file names, hashes, scans, service requests or keys." },
            new { usage = "content-index", description = "Compute missing local identities for completed library jobs without sharing or searching." },
            new { usage = "media-bridge TARGET [LOCAL_ROOT REMOTE_ROOT] | media-service NAME | media-import ID TARGET DESTINATION confirm", description = "Read queue or import history, explicitly check one service or verify an imported file. No deletion." },
            new { usage = "ui-map", description = "Read stable Windows control IDs, roles and confirmation hints. No live view or execution." },
            new { usage = "ai-privacy", description = "Read the current profile's online and local AI blocks. Only desktop settings can change them." },
            new { usage = "text-collection JSON", description = "Search up to 12 texts supplied as texts, query and optional question flag. Document and line are one-based. UTF-16 offsets are local to each original string." },
            new { usage = "transcript-find JSON", description = "Find captions in supplied text. Pass format (srt, vtt, lrc), text, query and optional delayMs or question. Returns timestamps and cue numbers only." },
            new { usage = "ocr-languages", description = "List locally available Windows OCR language tags. No installation." },
            new { usage = "ocr-find -", description = "Read UTF-8 JSON from stdin. width, height, gray8 (Base64, 45000 pixels max), query and optional language. Returns 1-based line numbers only." },
            new { usage = "playlist-preview -", description = "Preview M3U or HLS from UTF-8 stdin without opening any links. 512 KiB maximum." },
            new { usage = "tv-sources [offset]", description = "List 50 saved TV, radio and XMLTV sources offline, without their URLs." },
            new { usage = "tv-channels [sourceId|all] [offset]", description = "List cached channels with current and next programme." },
            new { usage = "tv-programme sourceId channelId [offset]", description = "Read a cached XMLTV schedule, 50 entries per page." },
            new { usage = "tv-signal-review requestJson", description = "Review one selected public station, route and height before checking its signal." },
            new { usage = "tv-signal-check confirmedRequestJson", description = "Check the reviewed station using the selected protected route and report format and transport programme metadata." },
            new { usage = "tv-event-alternatives requestJson", description = "Review cached simultaneous versions of an exact selected programme." },
            new { usage = "tv-event-groups", description = "List manually linked programme groups." },
            new { usage = "tv-event-group-review requestJson", description = "Review a group of explicitly selected simultaneous broadcasts." },
            new { usage = "tv-event-group-save confirmedRequestJson", description = "Save a reviewed programme group." },
            new { usage = "tv-event-group-remove confirmedRequestJson", description = "Remove a reviewed manual programme group." },
            new { usage = "tv-find queryJson [offset]", description = "Search cached television and radio programmes by text, language, country and time, offline." },
            new { usage = "tv-rules [offset]", description = "List saved recording rules offline." },
            new { usage = "tv-rule-preview ruleId [offset]", description = "Preview the next seven days of cached matches without scheduling recordings." },
            new { usage = "tv-rule-review requestJson", description = "Review a new or changed recording rule." },
            new { usage = "tv-rule-save confirmedRequestJson", description = "Save an explicitly reviewed recording rule." },
            new { usage = "tv-rule-state confirmedRequestJson", description = "Enable, pause or remove a reviewed recording rule." },
            new { usage = "tv-reminders [offset]", description = "List local programme reminders and their delivery status." },
            new { usage = "tv-reminder-review requestJson", description = "Review the exact cached programme and reminder time." },
            new { usage = "tv-reminder-save confirmedRequestJson", description = "Save a confirmed programme reminder." },
            new { usage = "tv-reminder-remove confirmedRequestJson", description = "Remove a confirmed programme reminder." },
            new { usage = "tv-preferences", description = "Read preferred TV audio, subtitle languages and countries." },
            new { usage = "tv-preferences-save confirmedRequestJson", description = "Save reviewed TV language and country preferences." },
            new { usage = "tv-guide-mapping sourceId stationId", description = "Read the current cached guide mapping and available guide IDs." },
            new { usage = "tv-guide-fallbacks sourceId stationId", description = "Read a station's ordered secondary programme guides." },
            new { usage = "tv-guide-fallback-review requestJson", description = "Preview gap filling by proposed programme guides using local cached schedules." },
            new { usage = "tv-guide-fallback-save confirmedRequestJson", description = "Save the confirmed order and mappings for secondary guides." },
            new { usage = "tv-guide-candidates sourceId stationId [guideId]", description = "Find matching cached XMLTV channel identifiers." },
            new { usage = "tv-guide-compare requestJson", description = "Compare two cached XMLTV schedules with UTC time differences, conflicting entries and a correction suggestion." },
            new { usage = "tv-guide-conflict-review requestJson", description = "Inspect stored alternatives for one conflicting programme and review a selected candidate or reset." },
            new { usage = "tv-guide-conflict-save confirmedRequestJson", description = "Save the explicitly reviewed local programme choice or reset it." },
            new { usage = "tv-guide-review requestJson", description = "Review a guide mapping and its cached programme preview." },
            new { usage = "tv-guide-save confirmedRequestJson", description = "Save an explicitly reviewed programme-guide mapping." },
            new { usage = "tv-source-policy sourceId", description = "Read saved activation and automatic refresh settings for one source." },
            new { usage = "tv-reception sourceId stationId", description = "Read station reception preference and revision." },
            new { usage = "tv-reception-save confirmedRequestJson", description = "Save reviewed automatic reception and station priority." },
            new { usage = "tv-source-policy-save confirmedRequestJson", description = "Update a reviewed source's activation or refresh policy." },
            new { usage = "tv-capacity-review requestJson", description = "Review local reception limits for a source provider group or tuner." },
            new { usage = "tv-capacity-save confirmedRequestJson", description = "Save a reviewed reception capacity." },
            new { usage = "tv-source-refresh-review requestJson", description = "Review a protected source refresh without starting a connection." },
            new { usage = "tv-source-refresh confirmedRequestJson", description = "Compare or refresh one source over its confirmed protected tunnel." },
            new { usage = "tv-sources-refresh-review requestJson", description = "Review multiple source routes and availability without connecting." },
            new { usage = "tv-sources-refresh confirmedRequestJson", description = "Compare or refresh reviewed sources with bounded concurrency and individual results." },
            new { usage = "tv-import-preview fileOrDirectory [local|kodi] [offset]", description = "Inspect explicitly selected local sender and guide files without importing them." },
            new { usage = "tv-import-save confirmedRequestJson", description = "Import selected sources from the exact reviewed local package." },
            new { usage = "tv-hdhomerun-review requestJson", description = "Review a local HDHomeRun lineup and selected private adapter without contacting the tuner." },
            new { usage = "tv-hdhomerun-import confirmedRequestJson", description = "Save a confirmed local HDHomeRun lineup." },
            new { usage = "tv-repository-browse requestJson", description = "Inspect a selected public Kodi or Free-TV repository through a protected route." },
            new { usage = "tv-repository-preview requestJson", description = "Retrieve and inspect one selected repository file without importing it." },
            new { usage = "tv-repository-import confirmedRequestJson", description = "Import selected sources from the exact cached remote package." },
            new { usage = "tv-favorite sourceId stationId", description = "Read a station's favorite state and revision." },
            new { usage = "tv-favorite-save confirmedRequestJson", description = "Change a reviewed station's favorite state." },
            new { usage = "tv-recordings [offset]", description = "List saved recordings with their capture status and review revision." },
            new { usage = "tv-recording-titles taskId [offset]", description = "Read saved radio title markers." },
            new { usage = "tv-record-preview requestJson", description = "Review a source, channel, route and recording time offline." },
            new { usage = "tv-record-schedule confirmedRequestJson", description = "Schedule a recording after confirming the exact preview revision." },
            new { usage = "tv-record-stop taskId revision", description = "Pause the reviewed recording and retain any partial file." },
            new { usage = "tv-record-time-review requestJson", description = "Review a new time window for an unstarted recording." },
            new { usage = "tv-record-continue-review requestJson", description = "Review continuation of an interrupted recording as a linked new part." },
            new { usage = "tv-record-continue confirmedRequestJson", description = "Schedule the reviewed continuation without replacing earlier data." },
            new { usage = "tv-record-time-save confirmedRequestJson", description = "Apply a reviewed time change to the existing recording task." },
            new { usage = "tv-record-partial-preview taskId", description = "Review an incomplete recording before preserving it with a distinct filename." },
            new { usage = "tv-record-partial-save taskId revision", description = "Preserve the reviewed incomplete recording without marking it as complete." },
            new { usage = "library-editions itemId [offset]", description = "List saved related releases using the same local grouping as the theater view." },
            new { usage = "library-file-properties requestJson", description = "Read a selected local item's format, media or software metadata, and optional full checksum or local signature." },
            new { usage = "podcasts | podcast-episodes feedId", description = "List saved podcast subscriptions or their cached episodes." },
            new { usage = "podcast-review|podcast-save requestJson", description = "Review or save a protected podcast feed and optional refresh schedule." },
            new { usage = "podcast-refresh|podcast-remove requestJson", description = "Refresh or remove a confirmed subscription using its current revision." },
            new { usage = "podcast-import-review|podcast-import requestJson", description = "Review or import selected feeds from an existing local OPML file." },
            new { usage = "podcast-download-review|podcast-download requestJson", description = "Review or queue one confirmed cached podcast media version." },
            new { usage = "theater-metadata itemId", description = "Inspect saved media metadata and its revision without file paths." },
            new { usage = "theater-metadata-save confirmedRequestJson", description = "Change reviewed title metadata; omitted fields remain as saved." },
            new { usage = "theater-artwork", description = "Read the online artwork preference and revision." },
            new { usage = "theater-artwork-save confirmedRequestJson", description = "Confirm an online artwork preference change." },
            new { usage = "theater-reader-info itemId [offset]", description = "Inspect pages of a local PDF, EPUB, CBZ, CBR, CB7, FB2 or text document." },
            new { usage = "theater-reader-text itemId pageIndex [offset]", description = "Read a bounded local text section chosen by its item and page." },
            new { usage = "theater-reader-layout itemId pageIndex [offset]", description = "Read local formatted book layout, typography and embedded resource descriptors." },
            new { usage = "theater-reader-ocr itemId pageIndex [language]", description = "Recognize text in one selected local image page when local AI is enabled." },
            new { usage = "desktop-media-review requestJson", description = "Review opening a completed local file in the internal player, reader or image viewer." },
            new { usage = "desktop-broadcast-review requestJson", description = "Review one or two cached TV/radio stations and their chosen routes." },
            new { usage = "desktop-broadcast-open confirmedRequestJson", description = "Open the reviewed station or two-station view on the running desktop." },
            new { usage = "watch-titles [offset]", description = "List saved remote-title bookmarks without contacting any provider." },
            new { usage = "watch-title-review requestJson", description = "Review a title for the local watch list." },
            new { usage = "watch-title-save confirmedRequestJson", description = "Add the reviewed title to the local watch list." },
            new { usage = "watch-title-remove confirmedRequestJson", description = "Remove the selected reviewed title from the local watch list." },
            new { usage = "desktop-media-open confirmedRequestJson", description = "Submit an explicitly reviewed local media action to the visible desktop." },
            new { usage = "media-playlists [offset]", description = "List named local playback queues and their review revisions." },
            new { usage = "media-chapters ID", description = "Inspect embedded chapters and a matching local CUE file." },
            new { usage = "media-artwork-info ID", description = "Inspect embedded artwork in a completed local media file without extracting it." },
            new { usage = "document-metadata ID", description = "Inspect locally embedded book or comic metadata and cover availability." },
            new { usage = "media-bookmarks ID", description = "Read bookmarks for the current file identity." },
            new { usage = "media-bookmark-save confirmedRequestJson", description = "Save or remove a reviewed media bookmark." },
            new { usage = "windows-media-mode", description = "Read Windows media control visibility and its revision." },
            new { usage = "windows-media-mode-save confirmedRequestJson", description = "Set optional system media controls and metadata visibility." },
            new { usage = "media-playback-options", description = "Read local audio speeds, repeat, shuffle and spoken-media seek settings." },
            new { usage = "media-playback-options-save confirmedRequestJson", description = "Save reviewed local playback preferences." },
            new { usage = "media-audio-effects video|music|speech|radio", description = "Read one local audio filter profile." },
            new { usage = "media-audio-effects-save confirmedRequestJson", description = "Save the reviewed equalizer and audio processing profile." },
            new { usage = "media-playlist-save confirmedRequestJson", description = "Create, rename or replace a local playback queue." },
            new { usage = "media-playlist-remove confirmedRequestJson", description = "Remove a reviewed playback queue without removing its files." },
            new { usage = "theater-services", description = "List configured theater services without addresses or credentials." },
            new { usage = "theater-browse name [routeId]", description = "Load devices and media from one explicitly selected service." },
            new { usage = "theater-catalog confirmedRequestJson", description = "Browse or search the selected Jellyfin, Emby or Plex library with pagination." },
            new { usage = "theater-catalog-action-review requestJson", description = "Review a visible media item's favourite or watched status change." },
            new { usage = "theater-catalog-action confirmedRequestJson", description = "Apply and verify the selected media user's confirmed state change." },
            new { usage = "owntone-browse requestJson", description = "Read the selected OwnTone player, outputs, queue and paged library." },
            new { usage = "owntone-control confirmedRequestJson", description = "Apply a confirmed action against a current reviewed OwnTone snapshot." },
            new { usage = "subsonic-browse confirmedRequestJson", description = "Browse or search an approved Subsonic/OpenSubsonic music library." },
            new { usage = "subsonic-lyrics confirmedRequestJson", description = "Read the lyrics for an explicitly selected reviewed music track." },
            new { usage = "subsonic-control confirmedRequestJson", description = "Apply a reviewed favorite, rating, playlist or queue operation." },
            new { usage = "subsonic-artwork confirmedRequestJson", description = "Read one exact reviewed music server cover." },
            new { usage = "subsonic-download confirmedRequestJson", description = "Download an approved original music file into the chosen local folder." },
            new { usage = "subsonic-download-status", description = "Read local Subsonic download progress." },
            new { usage = "subsonic-download-stop confirmedRequestJson", description = "Cancel the exact Subsonic music file download." },
            new { usage = "dlna-library-review requestJson", description = "Review selected local media for a time-limited private DLNA library." },
            new { usage = "dlna-library-start confirmedRequestJson", description = "Start the explicitly reviewed DLNA media library for one private receiver." },
            new { usage = "dlna-library-status", description = "Read the current media library server's status and transferred bytes." },
            new { usage = "dlna-library-catalog", description = "Read current shared media object IDs and the library update ID." },
            new { usage = "dlna-library-change-review requestJson", description = "Review file additions and revocations for the active DLNA library." },
            new { usage = "dlna-library-change confirmedRequestJson", description = "Update the reviewed active DLNA library and revoke removed media URLs." },
            new { usage = "dlna-library-stop confirmedRequestJson", description = "Revoke the exact temporary DLNA library." },
            new { usage = "daap-library-review requestJson", description = "Review a temporary private DAAP audio library, explicit HTTP consent, selected tracks and receiver." },
            new { usage = "daap-library-start confirmedRequestJson", description = "Start the exact reviewed DAAP music library on the selected private adapter." },
            new { usage = "daap-library-status", description = "Read the active DAAP library address, track count, sessions and transferred bytes." },
            new { usage = "daap-library-catalog", description = "Read active DAAP track and playlist IDs and catalog revision." },
            new { usage = "daap-library-change-review requestJson", description = "Review track additions and revocations for the active DAAP library." },
            new { usage = "daap-library-change confirmedRequestJson", description = "Apply the reviewed DAAP catalog changes and revoke removed tracks." },
            new { usage = "daap-library-playlist-review requestJson", description = "Review a new, reordered, edited or removed private DAAP playlist." },
            new { usage = "daap-library-playlist-apply confirmedRequestJson", description = "Publish the exact confirmed playlist and increment the DAAP catalog revision." },
            new { usage = "daap-library-credentials confirmedRequestJson", description = "Read current temporary library credentials locally after confirmation." },
            new { usage = "daap-library-stop confirmedRequestJson", description = "Stop the exact DAAP library and all its active sessions." },
            new { usage = "mpd-library-queue", description = "Read the local music queue, track IDs and playback state of the active MPD library." },
            new { usage = "mpd-library-action-review requestJson", description = "Review a local MPD queue, playback, seek, volume or option action." },
            new { usage = "mpd-library-action confirmedRequestJson", description = "Apply the exact reviewed and confirmed local MPD action." },
            new { usage = "slim-library-queue", description = "Read the Squeezebox player, queue and current revision." },
            new { usage = "slim-library-action confirmedRequestJson", description = "Apply a confirmed local Squeezebox queue or playback action using its current revision." },
            new { usage = "dlna-client-review confirmedRequestJson", description = "Read one selected private DLNA media server description." },
            new { usage = "dlna-client-libraries", description = "List saved DLNA media libraries." },
            new { usage = "dlna-client-search confirmedRequestJson", description = "Search selected saved DLNA libraries concurrently." },
            new { usage = "home-media-search confirmedRequestJson", description = "Search selected private DLNA, DAAP, MPD and Lyrion libraries together." },
            new { usage = "dlna-client-save confirmedRequestJson", description = "Save a reviewed DLNA library under a chosen name." },
            new { usage = "dlna-client-open confirmedRequestJson", description = "Revalidate and open a saved DLNA library." },
            new { usage = "dlna-client-forget confirmedRequestJson", description = "Remove a saved DLNA library." },
            new { usage = "dlna-client-select confirmedRequestJson", description = "Open a reviewed ContentDirectory endpoint and inspect capabilities." },
            new { usage = "dlna-client-browse confirmedRequestJson", description = "Page through or search the selected private DLNA library." },
            new { usage = "dlna-client-version confirmedRequestJson", description = "Read the selected private DLNA library's system update ID." },
            new { usage = "dlna-client-download confirmedRequestJson", description = "Download the exact reviewed media resource into a local folder." },
            new { usage = "dlna-client-play confirmedRequestJson", description = "Open the exact reviewed DLNA resource in the integrated player." },
            new { usage = "dlna-client-artwork confirmedRequestJson", description = "Fetch the exact reviewed private DLNA cover, optionally save it to a new local file." },
            new { usage = "dlna-client-status", description = "Read the DLNA library transfer progress." },
            new { usage = "dlna-client-stop confirmedRequestJson", description = "Cancel the selected local DLNA library transfer." },
            new { usage = "ipa-inspect confirmedRequestJson", description = "Inspect a local IPA or completed IPA download, its metadata and SHA-256." },
            new { usage = "ipa-download confirmedRequestJson", description = "Queue a selected HTTPS IPA download, optionally with SHA-256." },
            new { usage = "ipa-export confirmedRequestJson", description = "Copy a reviewed IPA byte-for-byte to a selected local folder after rechecking SHA-256." },
            new { usage = "apple-usb-list confirmedRequestJson", description = "List USB-connected Apple devices using the existing local Apple Mobile Device Service." },
            new { usage = "apple-usb-info confirmedRequestJson", description = "Read basic information from one existing paired Apple device over USB." },
            new { usage = "apple-usb-apps confirmedRequestJson", description = "Read installed user apps from one existing paired Apple USB device." },
            new { usage = "apple-usb-archives confirmedRequestJson", description = "Read legacy application archives from the exact selected paired Apple USB device." },
            new { usage = "apple-usb-app-action-review confirmedRequestJson", description = "Review the selected user app or legacy archive before a native device management action." },
            new { usage = "apple-usb-app-action confirmedRequestJson", description = "Start a reviewed and confirmed app removal, non-uninstalling archive, restore or archive removal." },
            new { usage = "apple-usb-files confirmedRequestJson", description = "Browse the selected Apple USB media filesystem via AFC." },
            new { usage = "apple-usb-download confirmedRequestJson", description = "Copy the exact selected Apple USB file into a local destination." },
            new { usage = "apple-usb-upload-review confirmedRequestJson", description = "Review a local file and new Apple media or app-document destination." },
            new { usage = "apple-usb-upload confirmedRequestJson", description = "Upload and read back the exact reviewed local file before publication." },
            new { usage = "apple-usb-edit-review confirmedRequestJson", description = "Review creating a directory, renaming or removing one Apple file or empty directory." },
            new { usage = "apple-usb-edit confirmedRequestJson", description = "Apply the exact reviewed Apple file action." },
            new { usage = "apple-usb-tree-review confirmedRequestJson", description = "Review a recursive Apple USB folder transfer." },
            new { usage = "apple-usb-tree confirmedRequestJson", description = "Start the exact reviewed recursive folder transfer." },
            new { usage = "apple-usb-history", description = "Read local Apple USB file and folder transfer history." },
            new { usage = "apple-usb-install confirmedRequestJson", description = "Transfer a checked IPA and request installation on the selected Apple device." },
            new { usage = "apple-usb-status", description = "Read the current USB file transfer or device installation status." },
            new { usage = "apple-usb-stop confirmedRequestJson", description = "Cancel the current selected Apple USB operation." },
            new { usage = "apple-mirror-tools [libUsbPath]", description = "Read local Apple USB video dependency availability." },
            new { usage = "apple-mirror-start confirmedRequestJson", description = "Open the selected paired Apple USB device screen in the desktop player with optional local recording." },
            new { usage = "apple-mirror-status", description = "Read local USB screen playback and media counters." },
            new { usage = "apple-mirror-stop confirmedRequestJson", description = "Stop Apple USB screen playback." },
            new { usage = "automation-browse requestJson", description = "Load a named Arr service's library, queue or history." },
            new { usage = "automation-search-review requestJson", description = "Review a search for an exact Arr library item." },
            new { usage = "automation-search confirmedRequestJson", description = "Send a reviewed search command to an Arr service." },
            new { usage = "prowlarr-import-review requestJson", description = "Review selected configured Prowlarr indexers for native search." },
            new { usage = "prowlarr-import confirmedRequestJson", description = "Import the reviewed Prowlarr indexers into the native search catalog." },
            new { usage = "theater-preview requestJson", description = "Review a device action using a previously loaded service and local station IDs." },
            new { usage = "theater-media-inspect localItemId", description = "Inspect the actual local media codecs and duration for a subsequent reviewed device transfer." },
            new { usage = "theater-send confirmedRequestJson", description = "Send an explicitly confirmed, reviewed playback action." },
            new { usage = "theater-preparations", description = "List running local media conversions for device playback." },
            new { usage = "theater-preparation-cancel confirmedRequestJson", description = "Cancel an exact, confirmed local media preparation." },
            new { usage = "theater-server-play-review requestJson", description = "Review opening one title from a previously loaded media-server library." },
            new { usage = "theater-server-play confirmedRequestJson", description = "Submit the approved media-server title to the visible internal player." },
            new { usage = "cast-certificate-review privateAddress --confirm", description = "Inspect the certificate of one explicitly selected local Cast endpoint." },
            new { usage = "cast-certificate-review confirmedRequestJson", description = "Inspect the Cast certificate via the explicitly selected private adapter." },
            new { usage = "theater-device-review confirmedRequestJson", description = "Review a discovered AirPlay, Cast or DLNA playback endpoint on the selected adapter." },
            new { usage = "airplay-sap-review requestJson", description = "Review a local FairPlay sender-authentication component for one saved AirPlay device." },
            new { usage = "airplay-sap-configure confirmedRequestJson", description = "Save or disable the exact reviewed local FairPlay component." },
            new { usage = "airplay-remote-review requestJson", description = "Review a media command to one paired Apple receiver on its selected adapter." },
            new { usage = "airplay-remote-command confirmedRequestJson", description = "Execute the reviewed media command using the authenticated AirPlay 2 MediaRemote channel." },
            new { usage = "airplay-pairing-review service", description = "Review a saved AirPlay endpoint and local pairing status without a network call." },
            new { usage = "airplay-pairing-begin confirmedRequestJson", description = "Request the PIN from the exact reviewed AirPlay device." },
            new { usage = "airplay-pairing-finish confirmedRequestJson", description = "Complete the pending pairing using a PIN in a local file identified by pinFile." },
            new { usage = "airplay-pairing-cancel confirmedRequestJson", description = "Cancel an exact pending AirPlay pairing." },
            new { usage = "airplay-pairing-forget confirmedRequestJson", description = "Forget the reviewed local AirPlay credentials." },
            new { usage = "airplay-group-review requestJson", description = "Review two to eight buffered AirPlay playback revisions for a common PTP start." },
            new { usage = "airplay-group-start confirmedRequestJson", description = "Start a confirmed group of paired private receivers on one shared timeline." },
            new { usage = "airplay-groups", description = "List current AirPlay groups and sender positions without contacting devices." },
            new { usage = "airplay-group-command confirmedRequestJson", description = "Pause, synchronize resume or seek, change volume, or stop an exact AirPlay group." },
            new { usage = "theater-relays", description = "List local DLNA file sessions without revealing their media URLs." },
            new { usage = "nearby-peer requestJson", description = "Review the TLS fingerprint of an explicitly selected private LocalSend peer." },
            new { usage = "nearby-peers", description = "List saved LocalSend peers and their explicitly pinned certificate fingerprints." },
            new { usage = "nearby-peer-review requestJson", description = "Review a saved LocalSend peer's address and certificate change." },
            new { usage = "nearby-peer-save confirmedRequestJson", description = "Save a confirmed LocalSend peer without connecting." },
            new { usage = "nearby-peer-remove confirmedRequestJson", description = "Remove one confirmed saved LocalSend peer." },
            new { usage = "nearby-discover confirmedRequestJson", description = "Discover LocalSend devices over one explicitly selected private adapter using a bounded multicast exchange." },
            new { usage = "nearby-send-review requestJson", description = "Review selected files, folders or one text message (text), adapter, receiver and TLS fingerprint without sending." },
            new { usage = "nearby-send confirmedRequestJson", description = "Send explicitly confirmed local files, folders or one text message to a pinned LocalSend receiver." },
            new { usage = "nearby-status", description = "Read the current LocalSend transfer progress." },
            new { usage = "nearby-stop confirmedRequestJson", description = "Cancel one exact LocalSend transfer." },
            new { usage = "nearby-history", description = "Read local LocalSend transfer receipts." },
            new { usage = "windows-share-review requestJson", description = "Review selected local files and optional text for the Windows Share picker." },
            new { usage = "windows-share-open confirmedRequestJson", description = "Request the visible desktop's Windows Share picker with user confirmation." },
            new { usage = "nearby-receive-review requestJson", description = "Review a time-limited private LocalSend receive session and its destination." },
            new { usage = "nearby-receive-start confirmedRequestJson", description = "Start a reviewed receive session for one selected private sender." },
            new { usage = "nearby-receive-status", description = "Read the pending offer and receive progress." },
            new { usage = "nearby-receive-approve confirmedRequestJson", description = "Accept selected file IDs or reject the exact reviewed incoming offer." },
            new { usage = "nearby-receive-stop confirmedRequestJson", description = "Close the exact running receive session." },
            new { usage = "quick-share-discover confirmedRequestJson", description = "Discover visible Quick Share services over mDNS on one chosen private adapter." },
            new { usage = "quick-share-direct-owner-adapters", description = "List idle WLAN adapters eligible for a temporary direct group." },
            new { usage = "quick-share-direct-adapters", description = "List prepared secondary WLAN adapters for direct group joining." },
            new { usage = "quick-share-review requestJson", description = "Review files, folders or one text message for an encrypted Quick Share transfer. Choose resume, nativeResume or connectionsResume for file continuation." },
            new { usage = "quick-share-start confirmedRequestJson", description = "Start the reviewed Quick Share negotiation and wait for code comparison." },
            new { usage = "quick-share-status", description = "Read Quick Share sending progress and pending comparison code." },
            new { usage = "quick-share-code confirmedRequestJson", description = "Confirm the comparison code displayed by the selected peer." },
            new { usage = "quick-share-stop confirmedRequestJson", description = "Cancel the exact Quick Share transfer." },
            new { usage = "quick-share-history", description = "Read Quick Share send and receive receipts." },
            new { usage = "quick-share-receive-review requestJson", description = "Review a temporary Quick Share receiver. Choose resume, nativeResume or connectionsResume to allow continuation of accepted file offers." },
            new { usage = "quick-share-receive-start confirmedRequestJson", description = "Start the confirmed exact private Quick Share receiver." },
            new { usage = "quick-share-receive-status", description = "Read Quick Share receive progress and pending file offer." },
            new { usage = "quick-share-receive-approve confirmedRequestJson", description = "Accept or reject an exact Quick Share file offer after comparison." },
            new { usage = "quick-share-receive-stop confirmedRequestJson", description = "Close the exact Quick Share receiver." },
            new { usage = "huawei-share-review requestJson", description = "Review Huawei Share files and the exact local IPv4 receiver." },
            new { usage = "huawei-share-start confirmedRequestJson", description = "Start encrypted Huawei Share sending after reviewing the selected files." },
            new { usage = "huawei-share-status", description = "Read the Huawei Share recipient key and sending progress." },
            new { usage = "huawei-share-key confirmedRequestJson", description = "Approve the exact Huawei Share peer key for this transfer." },
            new { usage = "huawei-share-stop confirmedRequestJson", description = "Cancel the exact Huawei Share transfer." },
            new { usage = "huawei-share-history", description = "Read Huawei Share delivery receipts." },
            new { usage = "huawei-receive-review requestJson", description = "Review an exact Huawei Share receive session and local destination." },
            new { usage = "huawei-receive-start confirmedRequestJson", description = "Open a bounded Huawei Share listener for a selected private sender." },
            new { usage = "huawei-receive-status", description = "Read Huawei Share incoming offer and progress." },
            new { usage = "huawei-receive-approve confirmedRequestJson", description = "Accept or reject the currently displayed Huawei offer and peer key." },
            new { usage = "huawei-receive-stop confirmedRequestJson", description = "Close the exact Huawei Share receiving session." },
            new { usage = "xiaomi-qr-send-review requestJson", description = "Review a legacy ShareMe QR send to an exact local receiver." },
            new { usage = "xiaomi-qr-send-start confirmedRequestJson", description = "Send the reviewed local files over ShareMe QR compatibility." },
            new { usage = "xiaomi-qr-send-status", description = "Read ShareMe sender progress." },
            new { usage = "xiaomi-qr-send-stop confirmedRequestJson", description = "Cancel the selected ShareMe sender." },
            new { usage = "xiaomi-qr-review requestJson", description = "Review the optional legacy ShareMe QR receiver and destination." },
            new { usage = "xiaomi-qr-start confirmedRequestJson", description = "Start one exact legacy ShareMe reception." },
            new { usage = "xiaomi-qr-status", description = "Read ShareMe offer and receive progress." },
            new { usage = "xiaomi-qr-code sessionId", description = "Get the QR payload without WLAN credentials for the selected active ShareMe listener." },
            new { usage = "xiaomi-qr-approve confirmedRequestJson", description = "Accept or reject the exact ShareMe file offer." },
            new { usage = "xiaomi-qr-stop confirmedRequestJson", description = "Close the exact ShareMe receiver." },
            new { usage = "xiaomi-qr-history", description = "Read local ShareMe receiving receipts." },
            new { usage = "xiaomi-lyra-identities", description = "Read available Xiaomi Lyra sending and receiving identities." },
            new { usage = "xiaomi-lyra-login-review requestJson", description = "Review the selected Xiaomi region, protected route and identity registrations." },
            new { usage = "xiaomi-lyra-login-start confirmedRequestJson", description = "Start explicit Xiaomi QR authorization and device registration. The QR appears in the desktop account dialog." },
            new { usage = "xiaomi-lyra-login-status", description = "Read Xiaomi account authorization progress without credentials or QR data." },
            new { usage = "xiaomi-lyra-login-stop confirmedRequestJson", description = "Stop one exact Xiaomi account authorization session." },
            new { usage = "xiaomi-lyra-import confirmedRequestJson", description = "Import a user's existing registered Lyra identity from a selected local folder." },
            new { usage = "xiaomi-lyra-forget confirmedRequestJson", description = "Remove one selected local Lyra identity." },
            new { usage = "xiaomi-lyra-send-review requestJson", description = "Review the exact selected Lyra peer and outgoing files." },
            new { usage = "xiaomi-lyra-send-start confirmedRequestJson", description = "Start a reviewed account-authenticated Lyra file transfer." },
            new { usage = "xiaomi-lyra-receive-review requestJson", description = "Review a bounded Lyra receiver and its private endpoint and destination." },
            new { usage = "xiaomi-lyra-receive-start confirmedRequestJson", description = "Open a reviewed account-authenticated Lyra receiving session." },
            new { usage = "xiaomi-lyra-status", description = "Read Lyra file offer, authenticated device ID and progress." },
            new { usage = "xiaomi-lyra-approve confirmedRequestJson", description = "Accept or reject the exact displayed Lyra offer." },
            new { usage = "xiaomi-lyra-stop confirmedRequestJson", description = "Stop the selected Lyra session." },
            new { usage = "xiaomi-lyra-history", description = "Read local Xiaomi Lyra file-transfer receipts." },
            new { usage = "xiaomi-mirror-review requestJson", description = "Review a Xiaomi desktop or app projection and the exact local device." },
            new { usage = "xiaomi-mirror-open confirmedRequestJson", description = "Open the reviewed Xiaomi screen on the desktop player." },
            new { usage = "xiaomi-mirror-status", description = "Read the authenticated Xiaomi screen and media state." },
            new { usage = "xiaomi-mirror-input confirmedRequestJson", description = "Send a confirmed pointer, Android key, text, app resize or release to the active screen." },
            new { usage = "xiaomi-mirror-stop confirmedRequestJson", description = "Close the exact Xiaomi screen session." },
            new { usage = "xiaomi-clipboard-review requestJson", description = "Review exact local Xiaomi clipboard peer, selected text/HTML and files or receive folder." },
            new { usage = "xiaomi-clipboard-start confirmedRequestJson", description = "Start a reviewed single-publication Xiaomi clipboard exchange." },
            new { usage = "xiaomi-clipboard-status", description = "Read Xiaomi clipboard offer and progress without exposing content." },
            new { usage = "xiaomi-clipboard-approve confirmedRequestJson", description = "Accept or reject the exact clipboard offer." },
            new { usage = "xiaomi-clipboard-read confirmedRequestJson", description = "Read the explicitly approved received clipboard content from the current session." },
            new { usage = "xiaomi-clipboard-stop confirmedRequestJson", description = "Stop the exact exchange or forget the current received clipboard content." },
            new { usage = "xiaomi-clipboard-history", description = "Read local clipboard transfer receipts without retaining private text or HTML." },
            new { usage = "xiaomi-camera-review requestJson", description = "Review Xiaomi distributed camera peer, camera identity, resolution and recording limits." },
            new { usage = "xiaomi-camera-inspect confirmedRequestJson", description = "Read the selected authenticated phone's camera hardware inventory." },
            new { usage = "xiaomi-camera-open confirmedRequestJson", description = "Open the selected phone camera in the internal desktop player after local confirmation." },
            new { usage = "xiaomi-camera-status", description = "Read camera connection, frame and recording telemetry." },
            new { usage = "xiaomi-camera-stop confirmedRequestJson", description = "Close the exact current phone camera preview." },
            new { usage = "mta-bluetooth-review confirmedRequestJson", description = "Read the explicitly selected MTA Bluetooth device and public key." },
            new { usage = "mta-pairing-start confirmedRequestJson", description = "Receive a short-lived BLE connection offer from an exact MTA device." },
            new { usage = "mta-pairing-status", description = "Read MTA pairing status without WLAN credentials." },
            new { usage = "mta-pairing-stop confirmedRequestJson", description = "Stop or discard the selected Bluetooth pairing." },
            new { usage = "mta-send-review requestJson", description = "Review MTA files or text for a selected local receiver." },
            new { usage = "mta-send-start confirmedRequestJson", description = "Start the reviewed MTA sender on an existing local connection." },
            new { usage = "mta-group-owner-adapters", description = "Read readiness of the uniquely idle WLAN radio for a temporary private MTA group." },
            new { usage = "mta-group-send-review requestJson", description = "Review a private group owner, confirmed BLE recipient and selected files or text." },
            new { usage = "mta-group-send-start confirmedRequestJson", description = "Open the exact reviewed private group, hand over generated credentials to the selected BLE device and send." },
            new { usage = "mta-group-adapters", description = "List local secondary WLAN adapter readiness without a radio scan." },
            new { usage = "mta-group-review requestJson", description = "Review a temporary MTA group association on a separate configured adapter." },
            new { usage = "mta-group-start confirmedRequestJson", description = "Join the reviewed group and receive the file offer on that adapter." },
            new { usage = "mta-receive-review requestJson", description = "Review a bounded MTA receive session for a selected sender and local folder." },
            new { usage = "mta-receive-start confirmedRequestJson", description = "Start a reviewed encrypted MTA receiving session." },
            new { usage = "mta-status", description = "Read MTA connection, key, offer and file progress." },
            new { usage = "mta-key confirmedRequestJson", description = "Confirm the exact presented TLS fingerprint." },
            new { usage = "mta-approve confirmedRequestJson", description = "Accept or reject the exact displayed MTA offer." },
            new { usage = "mta-stop confirmedRequestJson", description = "Cancel the selected MTA session." },
            new { usage = "mta-history", description = "Read local MTA delivery receipts." },
            new { usage = "device-share-diagnostics", description = "Read current device share stages, transport, counters and observed changes without network activity." },
            new { usage = "device-link-adapters", description = "Read active private IPv4 and scoped link-local IPv6 adapter addresses without discovering peers." },
            new { usage = "airdrop-radio", description = "Read existing AWDL adapter and WLAN hardware compatibility without changing drivers or network settings." },
            new { usage = "airdrop-native-cards", description = "List the already dedicated AWDL radio cards and matching backends." },
            new { usage = "airdrop-monitor-cards", description = "List already configured, disconnected WLAN monitor adapters on AWDL social channels; no radio mode changes." },
            new { usage = "airdrop-native-review requestJson", description = "Review a dedicated radio or existing raw radio process, local Wintun DLL, channel plan and lifetime." },
            new { usage = "airdrop-native-start confirmedRequestJson", description = "Start the reviewed AWDL link and its temporary private IPv6 adapter." },
            new { usage = "airdrop-native-status", description = "Read active AWDL link, peer and transfer status." },
            new { usage = "airdrop-native-stop confirmedRequestJson", description = "Stop the selected owned AWDL link." },
            new { usage = "airdrop-setup", description = "Read the official pinned AWDL installer and its download status." },
            new { usage = "airdrop-setup-download confirmedRequestJson", description = "Queue the official AWDL installer with its published SHA-256." },
            new { usage = "airdrop-setup-verify confirmedRequestJson", description = "Verify the completed local AWDL installer without starting it." },
            new { usage = "airdrop-wait-adapter confirmedRequestJson", description = "Wait for an existing local AWDL interface; no peer discovery." },
            new { usage = "airdrop-identity-status", description = "Read the local Apple identity fingerprint, expiry and contact count." },
            new { usage = "airdrop-identity-import confirmedRequestJson", description = "Import explicitly selected own PKCS#12, CMS and Apple PKI files into the encrypted app profile." },
            new { usage = "airdrop-identity-forget confirmedRequestJson", description = "Remove the application's saved Apple identity." },
            new { usage = "airdrop-contacts", description = "List saved AirDrop contact names and identifier counts." },
            new { usage = "airdrop-contact-save confirmedRequestJson", description = "Save a local AirDrop contact using hashed identifiers." },
            new { usage = "airdrop-contact-forget confirmedRequestJson", description = "Remove the exact saved AirDrop contact." },
            new { usage = "airdrop-discover confirmedRequestJson", description = "Discover visible AirDrop services on a confirmed local adapter." },
            new { usage = "airdrop-peer confirmedRequestJson", description = "Inspect one specified AirDrop peer and its TLS fingerprint." },
            new { usage = "airdrop-review requestJson", description = "Review selected AirDrop files, folders or links, peer fingerprint and local interface." },
            new { usage = "airdrop-start confirmedRequestJson", description = "Start the exact reviewed AirDrop transfer after explicit confirmation." },
            new { usage = "airdrop-status", description = "Read AirDrop sending progress." },
            new { usage = "airdrop-stop confirmedRequestJson", description = "Cancel one exact AirDrop transfer." },
            new { usage = "airdrop-history", description = "Read AirDrop transfer receipts." },
            new { usage = "airdrop-receive-review requestJson", description = "Review time-limited AirDrop visibility, destination and adapter." },
            new { usage = "airdrop-receive-start confirmedRequestJson", description = "Open the explicitly reviewed temporary AirDrop receiver." },
            new { usage = "airdrop-receive-status", description = "Read AirDrop receive progress and pending consent or approved links." },
            new { usage = "airdrop-receive-approve confirmedRequestJson", description = "Accept or decline an exact reviewed AirDrop offer." },
            new { usage = "airdrop-receive-stop confirmedRequestJson", description = "Close the exact AirDrop receive session." },
            new { usage = "airplay-receive-review requestJson", description = "Review a temporary AirPlay audio, photo and media receiver for one selected source and adapter. Set compatibilityMirror for the compatible Apple receiver, or directMirror and fairPlayHelper for the paired native FairPlay path." },
            new { usage = "airplay-receive-open confirmedRequestJson", description = "Open the reviewed AirPlay receiver in the desktop application." },
            new { usage = "airplay-receive-artwork-export confirmedRequestJson", description = "Save the exact received artwork hash to a new reviewed local image file." },
            new { usage = "airplay-receive-status", description = "Read AirPlay receiving status and pending media consent; pairing PIN stays in the desktop." },
            new { usage = "airplay-receive-approve confirmedRequestJson", description = "Accept or decline an exact pending AirPlay media offer." },
            new { usage = "airplay-receive-stop confirmedRequestJson", description = "Stop the exact AirPlay receive session." },
            new { usage = "airplay-mirror-send-review requestJson", description = "Review direct, FairPlay direct, live HLS or transient-HAP AirPlay screen/camera and audio." },
            new { usage = "airplay-mirror-send-start confirmedRequestJson", description = "Open the reviewed AirPlay capture after the visible desktop confirms it." },
            new { usage = "airplay-mirror-send-status", description = "Read the active AirPlay screen and audio transmission diagnostics." },
            new { usage = "airplay-mirror-send-stop confirmedRequestJson", description = "Stop the exact AirPlay screen transmission." },
            new { usage = "airplay-relay-review requestJson", description = "Review an exact pending AirPlay audio offer and selected DLNA/Cast outputs." },
            new { usage = "airplay-relay-start confirmedRequestJson", description = "Accept and relay the reviewed AirPlay audio to the exact selected private outputs." },
            new { usage = "airplay-relay-status", description = "Read audio relay progress for every selected output." },
            new { usage = "airplay-relay-stop confirmedRequestJson", description = "Stop the exact audio relay." },
            new { usage = "airplay-receive-pairs", description = "Read paired AirPlay controller fingerprints." },
            new { usage = "airplay-receive-forget confirmedRequestJson", description = "Remove an exact inactive AirPlay controller pairing." },
            new { usage = "cdp-discover confirmedRequestJson", description = "Discover visible Windows Nearby Sharing peers on a selected IPv4 link." },
            new { usage = "cdp-review requestJson", description = "Review a Nearby Sharing file or link transfer to a selected device; resume optionally enables authenticated MultiTunnelDL file continuation." },
            new { usage = "cdp-start confirmedRequestJson", description = "Start the exact reviewed Nearby Sharing transfer." },
            new { usage = "cdp-status", description = "Read Nearby Sharing progress and the observed peer certificate fingerprint." },
            new { usage = "cdp-verify confirmedRequestJson", description = "Confirm the observed fingerprint of the exact pending Nearby Sharing sender session." },
            new { usage = "cdp-stop confirmedRequestJson", description = "Cancel the exact Nearby Sharing send session." },
            new { usage = "cdp-history", description = "Read local Windows Nearby Sharing transfer receipts." },
            new { usage = "cdp-receive-review requestJson", description = "Review a temporary private Nearby Sharing receiver and destination; resume optionally permits continuation of confirmed MultiTunnelDL file offers." },
            new { usage = "cdp-receive-start confirmedRequestJson", description = "Open the exact reviewed Nearby Sharing receiver." },
            new { usage = "cdp-receive-status", description = "Read Nearby Sharing receiving progress and the pending files or link." },
            new { usage = "cdp-receive-approve confirmedRequestJson", description = "Accept or decline the exact received Nearby Sharing offer." },
            new { usage = "cdp-receive-stop confirmedRequestJson", description = "Close the exact Nearby Sharing receive session." },
            new { usage = "dlna-receive-review requestJson", description = "Review an exact local DLNA controller, media server and temporary receiver." },
            new { usage = "dlna-receive-open confirmedRequestJson", description = "Open the reviewed DLNA MediaRenderer in the desktop player." },
            new { usage = "dlna-receive-status", description = "Read pending DLNA offers, playback state and device-description address." },
            new { usage = "dlna-receive-approve confirmedRequestJson", description = "Accept or decline the exact DLNA media offer." },
            new { usage = "dlna-receive-control confirmedRequestJson", description = "Control the exact receiver with play, pause, stop, seek, next, previous, volume or mute." },
            new { usage = "dlna-receive-stop confirmedRequestJson", description = "Close the exact temporary DLNA receiver." },
            new { usage = "obex-review requestJson", description = "Review selected local files and one Bluetooth Classic Object Push receiver." },
            new { usage = "obex-start confirmedRequestJson", description = "Start the exact confirmed Bluetooth OBEX transfer." },
            new { usage = "obex-status", description = "Read Bluetooth OBEX sending progress." },
            new { usage = "obex-stop confirmedRequestJson", description = "Cancel the exact Bluetooth OBEX transfer." },
            new { usage = "obex-history", description = "Read local Bluetooth OBEX file receipts." },
            new { usage = "obex-ftp-profiles", description = "List saved Bluetooth OBEX FTP profiles without passwords." },
            new { usage = "obex-ftp-profile-save confirmedRequestJson", description = "Save a Bluetooth file server profile." },
            new { usage = "obex-ftp-profile-forget confirmedRequestJson", description = "Remove a confirmed Bluetooth file server profile." },
            new { usage = "obex-ftp-browse confirmedRequestJson", description = "Read a folder on one exact Bluetooth OBEX FTP service." },
            new { usage = "obex-ftp-action confirmedRequestJson", description = "Start a reviewed Bluetooth file download, upload or object operation." },
            new { usage = "obex-ftp-status", description = "Read current Bluetooth file server progress." },
            new { usage = "obex-ftp-stop confirmedRequestJson", description = "Cancel the exact active Bluetooth file server operation." },
            new { usage = "obex-ftp-history", description = "Read Bluetooth file server operation receipts." },
            new { usage = "obex-ftp-tree-review confirmedRequestJson", description = "Review a complete Bluetooth FTP folder and exact local or remote destination." },
            new { usage = "obex-ftp-tree-start confirmedRequestJson", description = "Transfer the reviewed folder and publish only after complete verification." },
            new { usage = "obex-ftp-share-review requestJson", description = "Review a temporary Bluetooth FTP share for one exact peer and folder." },
            new { usage = "obex-ftp-share-start confirmedRequestJson", description = "Start the reviewed Bluetooth FTP share." },
            new { usage = "obex-ftp-share-status", description = "Read the share status and pending file action." },
            new { usage = "obex-ftp-share-approve confirmedRequestJson", description = "Accept or decline the exact pending Bluetooth FTP file action." },
            new { usage = "obex-ftp-share-stop confirmedRequestJson", description = "Close the exact Bluetooth FTP share." },
            new { usage = "obex-receive-review requestJson", description = "Review one Bluetooth sender, receive duration, limit and local directory." },
            new { usage = "obex-receive-start confirmedRequestJson", description = "Open the exact reviewed Bluetooth Object Push receiver." },
            new { usage = "obex-receive-status", description = "Read the pending Bluetooth file offer and receive progress." },
            new { usage = "obex-receive-approve confirmedRequestJson", description = "Accept or decline the exact pending Bluetooth file." },
            new { usage = "obex-receive-stop confirmedRequestJson", description = "Close the exact Bluetooth OBEX receiver." },
            new { usage = "kde-review requestJson", description = "Review the selected private KDE Connect peer, adapter and receive directory." },
            new { usage = "kde-start confirmedRequestJson", description = "Open the reviewed KDE Connect v8 device connection." },
            new { usage = "kde-status", description = "Read KDE Connect pairing, transfer and battery status." },
            new { usage = "kde-pair confirmedRequestJson", description = "Request pairing on the selected device." },
            new { usage = "kde-pair-confirm confirmedRequestJson", description = "Accept or decline the displayed KDE Connect verification code." },
            new { usage = "kde-unpair confirmedRequestJson", description = "Revoke the current KDE Connect pairing." },
            new { usage = "kde-share-review requestJson", description = "Review the exact local files, text or link for the paired device." },
            new { usage = "kde-share confirmedRequestJson", description = "Send the confirmed KDE Connect offer." },
            new { usage = "kde-approve confirmedRequestJson", description = "Accept or decline a pending KDE Connect offer." },
            new { usage = "kde-ping confirmedRequestJson", description = "Send a ping or request battery status." },
            new { usage = "kde-clipboard-review requestJson", description = "Review the exact clipboard text for a paired KDE Connect device." },
            new { usage = "kde-clipboard-send confirmedRequestJson", description = "Send only the reviewed clipboard text to the paired device." },
            new { usage = "kde-media confirmedRequestJson", description = "List, inspect or control a selected remote MPRIS player." },
            new { usage = "kde-commands confirmedRequestJson", description = "Read a paired device's offered commands and recent output." },
            new { usage = "kde-commands-refresh confirmedRequestJson", description = "Request the paired device's command list." },
            new { usage = "kde-command-review requestJson", description = "Review the exact offered command and device before running it." },
            new { usage = "kde-command-run confirmedRequestJson", description = "Ask the paired device to run the exact reviewed command." },
            new { usage = "kde-volume confirmedRequestJson", description = "Read the paired device's audio outputs and levels." },
            new { usage = "kde-volume-refresh confirmedRequestJson", description = "Request the paired device's audio output list." },
            new { usage = "kde-volume-review requestJson", description = "Review the exact remote audio output and intended volume change." },
            new { usage = "kde-volume-set confirmedRequestJson", description = "Request the reviewed volume, mute or default endpoint change." },
            new { usage = "kde-calls confirmedRequestJson", description = "Read recent call events from the selected paired device." },
            new { usage = "kde-call-mute-review requestJson", description = "Review the one ringing call before requesting silence." },
            new { usage = "kde-call-mute confirmedRequestJson", description = "Ask the paired device to mute the reviewed ringing call." },
            new { usage = "kde-presenter confirmedRequestJson", description = "Move or hide the paired-device presentation pointer." },
            new { usage = "kde-sftp-share-review requestJson", description = "Review selected files for the remote device's browse request." },
            new { usage = "kde-sftp-share-start confirmedRequestJson", description = "Publish the selected read-only files to the paired device temporarily." },
            new { usage = "kde-sftp-share-close confirmedRequestJson", description = "Reject or revoke the paired-device file share." },
            new { usage = "kde-sftp-request confirmedRequestJson", description = "Request a temporary file offer from the paired device." },
            new { usage = "kde-sftp-list confirmedRequestJson", description = "List one offered SFTP directory." },
            new { usage = "kde-sftp-review requestJson", description = "Review a listed remote file." },
            new { usage = "kde-sftp-download confirmedRequestJson", description = "Download the reviewed file." },
            new { usage = "kde-sftp-close confirmedRequestJson", description = "Revoke temporary file browsing." },
            new { usage = "kde-connectivity-request confirmedRequestJson", description = "Request a reported mobile signal update from the paired device." },
            new { usage = "kde-find confirmedRequestJson", description = "Ask the selected paired device to ring." },
            new { usage = "kde-notifications confirmedRequestJson", description = "Read the explicitly enabled, session-local notification list." },
            new { usage = "kde-notification-control confirmedRequestJson", description = "Refresh, dismiss, activate or reply to an exact notification after confirmation." },
            new { usage = "kde-notification-send confirmedRequestJson", description = "Send an explicit MultiTunnelDL notification to the selected paired device." },
            new { usage = "kde-remote-input confirmedRequestJson", description = "Send a confirmed mouse, scroll or keyboard event to the paired device." },
            new { usage = "kde-peers", description = "List saved KDE Connect pairings." },
            new { usage = "kde-forget confirmedRequestJson", description = "Forget a disconnected KDE Connect pairing." },
            new { usage = "kde-history", description = "Read local KDE Connect transfer history." },
            new { usage = "kde-stop confirmedRequestJson", description = "Close the exact KDE Connect session." },
            new { usage = "webdav-server-review requestJson", description = "Review an exact peer, local files, folders and optional receive directory." },
            new { usage = "webdav-server-start confirmedRequestJson", description = "Open a temporary HTTPS WebDAV share to the reviewed peer." },
            new { usage = "webdav-server-status", description = "Read WebDAV share status and pending upload." },
            new { usage = "webdav-server-access confirmedRequestJson", description = "Display the active WebDAV share's temporary credentials locally." },
            new { usage = "webdav-server-approve confirmedRequestJson", description = "Accept or decline an exact pending upload." },
            new { usage = "webdav-server-publish confirmedRequestJson", description = "Publish the exact unlocked staged WebDAV workspace file as a finished download." },
            new { usage = "webdav-server-trees", description = "List complete staged WebDAV folder selections with revision, size and lock state." },
            new { usage = "webdav-server-publish-tree confirmedRequestJson", description = "Publish the exact unlocked staged WebDAV folder as a download package." },
            new { usage = "webdav-server-stop confirmedRequestJson", description = "Close the exact WebDAV share." },
            new { usage = "webdav-probe confirmedRequestJson", description = "Read the TLS certificate of one selected local WebDAV server without credentials." },
            new { usage = "webdav-profiles", description = "List saved WebDAV server profiles without passwords." },
            new { usage = "webdav-profile-save confirmedRequestJson", description = "Save a local WebDAV profile and reviewed certificate fingerprint." },
            new { usage = "webdav-profile-forget confirmedRequestJson", description = "Remove a stored WebDAV profile." },
            new { usage = "webdav-list confirmedRequestJson", description = "List a selected collection on a saved WebDAV server." },
            new { usage = "webdav-edit-review confirmedRequestJson", description = "Inspect exact WebDAV resources before a folder, copy, move, delete, lock or property operation." },
            new { usage = "webdav-edit confirmedRequestJson", description = "Execute the confirmed WebDAV resource operation after rechecking the reviewed state." },
            new { usage = "webdav-remote-locks", description = "Read local active WebDAV lock handles without lock tokens." },
            new { usage = "webdav-file-review requestJson", description = "Review a single WebDAV download or a new upload." },
            new { usage = "webdav-file-start confirmedRequestJson", description = "Start the reviewed WebDAV transfer." },
            new { usage = "webdav-tree-review confirmedRequestJson", description = "Review a complete WebDAV directory transfer, bounded file list and new destination." },
            new { usage = "webdav-tree-start confirmedRequestJson", description = "Start the exact reviewed WebDAV directory transfer and staged publication." },
            new { usage = "webdav-file-status", description = "Read WebDAV file transfer state and progress." },
            new { usage = "webdav-file-stop confirmedRequestJson", description = "Cancel the exact active WebDAV file transfer." },
            new { usage = "webdav-history", description = "Read local WebDAV transfer receipts." },
            new { usage = "smb-probe confirmedRequestJson", description = "Negotiate SMB protocol with one selected private peer without logging in." },
            new { usage = "smb-profiles", description = "List saved SMB share profiles without passwords." },
            new { usage = "smb-profile-save confirmedRequestJson", description = "Save a reviewed SMB share and local credentials." },
            new { usage = "smb-profile-forget confirmedRequestJson", description = "Remove a stored SMB share profile." },
            new { usage = "smb-list confirmedRequestJson", description = "List a selected directory on a saved SMB share." },
            new { usage = "smb-dfs confirmedRequestJson", description = "Read DFS referral targets from a saved SMB peer for manual selection." },
            new { usage = "smb-dfs-policy-review requestJson", description = "Review the exact saved profiles allowed for automatic DFS redirection." },
            new { usage = "smb-dfs-policy-save confirmedRequestJson", description = "Save confirmed DFS target profile IDs without contacting any server." },
            new { usage = "smb-channels-review requestJson", description = "Review additional private SMB3 channel endpoints for the saved server." },
            new { usage = "smb-channels-save confirmedRequestJson", description = "Save confirmed SMB3 channel endpoints without opening connections." },
            new { usage = "smb-review requestJson", description = "Review an exact SMB download or upload to a new file." },
            new { usage = "smb-start confirmedRequestJson", description = "Start the confirmed SMB transfer." },
            new { usage = "smb-tree-review confirmedRequestJson", description = "Review a complete SMB folder transfer and exact resolved server/share/path." },
            new { usage = "smb-tree-start confirmedRequestJson", description = "Start the reviewed SMB directory package transfer with staged publication." },
            new { usage = "smb-status", description = "Read SMB file transfer state, dialect and security." },
            new { usage = "smb-stop confirmedRequestJson", description = "Cancel the exact active SMB transfer." },
            new { usage = "smb-history", description = "Read local SMB transfer history." },
            new { usage = "ssh-file-probe confirmedRequestJson", description = "Read the SSH host key of one selected private server without authentication." },
            new { usage = "ssh-file-profiles", description = "List saved SFTP and SCP profiles without passwords." },
            new { usage = "ssh-file-profile-save confirmedRequestJson", description = "Save SSH credentials and the explicitly confirmed host key." },
            new { usage = "ssh-file-profile-forget confirmedRequestJson", description = "Remove a stored SSH file profile." },
            new { usage = "ssh-file-list confirmedRequestJson", description = "List one directory using SFTP." },
            new { usage = "ssh-file-review requestJson", description = "Review one SFTP or SCP file transfer." },
            new { usage = "ssh-file-start confirmedRequestJson", description = "Start the exact reviewed SSH file transfer." },
            new { usage = "ssh-tree-review confirmedRequestJson", description = "Review an exact SFTP directory tree and new package destination." },
            new { usage = "ssh-tree-start confirmedRequestJson", description = "Start the reviewed SFTP directory transfer with staged publication." },
            new { usage = "ssh-file-status", description = "Read SSH file transfer state and progress." },
            new { usage = "ssh-file-stop confirmedRequestJson", description = "Cancel the exact active SSH file transfer." },
            new { usage = "ssh-file-history", description = "Read local SFTP and SCP transfer history." },
            new { usage = "ftp-share-review requestJson", description = "Review one private FTP or FTPS file share and optional upload destination." },
            new { usage = "ftp-share-start confirmedRequestJson", description = "Open the exact reviewed temporary FTP or FTPS share." },
            new { usage = "ftp-share-status", description = "Read FTP share status and pending upload." },
            new { usage = "ftp-share-access confirmedRequestJson", description = "Display the active FTP share's temporary credentials locally." },
            new { usage = "ftp-share-approve confirmedRequestJson", description = "Accept or decline the exact pending FTP upload." },
            new { usage = "ftp-share-stop confirmedRequestJson", description = "Close the exact active FTP share." },
            new { usage = "ftp-share-history", description = "Read FTP file share transfer receipts." },
            new { usage = "private-ftp-profiles", description = "List saved private FTP and FTPS profiles." },
            new { usage = "private-ftp-probe confirmedRequestJson", description = "Display an untrusted observed FTPS certificate without sending credentials." },
            new { usage = "private-ftp-profile-save confirmedRequestJson", description = "Save a confirmed private FTP profile with selected data mode." },
            new { usage = "private-ftp-profile-forget confirmedRequestJson", description = "Remove a private FTP profile." },
            new { usage = "private-ftp-list confirmedRequestJson", description = "List a selected directory over a saved private FTP connection." },
            new { usage = "private-ftp-review requestJson", description = "Review one private FTP download or upload." },
            new { usage = "private-ftp-start confirmedRequestJson", description = "Start the exact reviewed private FTP transfer." },
            new { usage = "private-ftp-tree-review confirmedRequestJson", description = "Review a bounded FTP/FTPS folder transfer and server rename behavior." },
            new { usage = "private-ftp-tree-start confirmedRequestJson", description = "Start the reviewed private FTP/FTPS directory package transfer." },
            new { usage = "private-ftp-status", description = "Read private FTP transfer status and data mode." },
            new { usage = "private-ftp-stop confirmedRequestJson", description = "Stop the exact private FTP transfer." },
            new { usage = "private-ftp-history", description = "Read local private FTP transfer receipts." },
            new { usage = "smb-share-review requestJson", description = "Review a temporary native SMB file share and optional approved SMB3 channel routes." },
            new { usage = "smb-share-start confirmedRequestJson", description = "Open the exact reviewed SMB share." },
            new { usage = "smb-share-status", description = "Read SMB share connection and pending upload status." },
            new { usage = "smb-share-access confirmedRequestJson", description = "Display the active SMB share's temporary account locally." },
            new { usage = "smb-share-approve confirmedRequestJson", description = "Accept or decline the exact pending SMB file." },
            new { usage = "smb-share-stop confirmedRequestJson", description = "Close the exact active SMB share." },
            new { usage = "smb-share-history", description = "Read local SMB share transfer receipts." },
            new { usage = "nfs-share-review requestJson", description = "Review a temporary private NFSv3 or NFSv4.0 AUTH_SYS TCP export, including ports and UID/GID." },
            new { usage = "nfs-share-start confirmedRequestJson", description = "Open the exact reviewed NFS share using v3 rpcbind and MOUNT or direct v4.0 TCP." },
            new { usage = "nfs-share-status", description = "Read NFS export status, staged files and pending file approval." },
            new { usage = "nfs-share-approve confirmedRequestJson", description = "Accept or decline the exact pending NFS file publication." },
            new { usage = "nfs-share-publish confirmedRequestJson", description = "Finalize an exact fully written staged NFS file after reviewing its revision." },
            new { usage = "nfs-share-stop confirmedRequestJson", description = "Close the exact active NFS share." },
            new { usage = "nfs-share-history", description = "Read local NFS share transfer receipts." },
            new { usage = "ssh-share-runtime", description = "Read the availability of the private SFTP/SCP server runtime." },
            new { usage = "ssh-share-review requestJson", description = "Review a temporary private SFTP/SCP file share, peer, authentication and optional receive directory." },
            new { usage = "ssh-share-start confirmedRequestJson", description = "Open the exact reviewed SFTP/SCP share." },
            new { usage = "ssh-share-status", description = "Read SSH share status, staged files and pending publication." },
            new { usage = "ssh-share-access confirmedRequestJson", description = "Display the temporary SSH share credentials locally." },
            new { usage = "ssh-share-approve confirmedRequestJson", description = "Accept or decline an exact pending SSH file publication." },
            new { usage = "ssh-share-publish confirmedRequestJson", description = "Finalize an exact fully written and closed staged SSH file." },
            new { usage = "ssh-share-stop confirmedRequestJson", description = "Close the exact active SSH share." },
            new { usage = "ssh-share-history", description = "Read local SFTP/SCP share receipts." },
            new { usage = "nfs-probe confirmedRequestJson", description = "Probe NFSv3 through rpcbind or NFSv4.0 directly on one selected private peer." },
            new { usage = "nfs-tls-identity-status", description = "Read the local NFS TLS public fingerprint." },
            new { usage = "nfs-tls-identity confirmedRequestJson", description = "Prepare a local NFS TLS identity after confirmation." },
            new { usage = "nfs-profiles", description = "List stored NFS export profiles." },
            new { usage = "nfs-profile-save confirmedRequestJson", description = "Save a selected NFS export with AUTH_SYS or an explicitly permitted Kerberos identity." },
            new { usage = "nfs-profile-forget confirmedRequestJson", description = "Remove a stored NFS profile." },
            new { usage = "nfs-list confirmedRequestJson", description = "List one directory inside a saved NFS export." },
            new { usage = "nfs-review requestJson", description = "Review one NFS download or a new upload." },
            new { usage = "nfs-start confirmedRequestJson", description = "Start the exact confirmed NFS transfer." },
            new { usage = "nfs-tree-review confirmedRequestJson", description = "Review an NFS directory transfer with file identity, destination and server rename behavior." },
            new { usage = "nfs-tree-start confirmedRequestJson", description = "Start the reviewed NFS directory package transfer." },
            new { usage = "nfs-status", description = "Read active NFS transfer status." },
            new { usage = "nfs-stop confirmedRequestJson", description = "Cancel the exact active NFS transfer." },
            new { usage = "nfs-history", description = "Read local NFS transfer history." },
            new { usage = "syncthing-device", description = "Read the saved local Syncthing device ID." },
            new { usage = "syncthing-identity confirmedRequestJson", description = "Create the local Syncthing device identity if necessary." },
            new { usage = "syncthing-review requestJson", description = "Review one private device, folder and selected files for BEP exchange." },
            new { usage = "syncthing-start confirmedRequestJson", description = "Open the reviewed Syncthing TLS/BEP session." },
            new { usage = "syncthing-status [sessionId]", description = "Read Syncthing connection, index and block progress." },
            new { usage = "syncthing-files [sessionId]", description = "Read available files in the selected peer's folder index." },
            new { usage = "syncthing-sessions", description = "List the independently confirmed Syncthing sessions." },
            new { usage = "syncthing-folders", description = "Read saved continuous synchronization folders and their checkpoint summaries." },
            new { usage = "syncthing-folder-action-review|syncthing-folder-action requestJson", description = "Review or confirm send-only override and receive-only cluster restoration for selected differences." },
            new { usage = "syncthing-versions folderId [offset]", description = "List local archived versions for one saved synchronization folder." },
            new { usage = "syncthing-version-restore-review|syncthing-version-remove-review requestJson", description = "Review a selected local version's restore or removal without changing files." },
            new { usage = "syncthing-version-restore|syncthing-version-remove confirmedRequestJson", description = "Restore or remove the exact reviewed local version after overlapping sessions stop." },
            new { usage = "syncthing-receive-review requestJson", description = "Review exact selected Syncthing files and versions." },
            new { usage = "syncthing-receive confirmedRequestJson", description = "Receive and verify the exact selected Syncthing files." },
            new { usage = "syncthing-stop confirmedRequestJson", description = "Close the exact active Syncthing session." },
            new { usage = "syncthing-history", description = "Read local Syncthing transfer receipts." },
            new { usage = "syncthing-partial-review requestJson", description = "Review locally retained Syncthing partial files for one exact folder scope." },
            new { usage = "syncthing-partial-clear confirmedRequestJson", description = "Clear the exact reviewed app-created partial files after stopping their sessions." },
            new { usage = "webrtc-runtime", description = "Check whether the verified WebRTC library is installed." },
            new { usage = "webrtc-review requestJson", description = "Review an exact private WebRTC peer and direction." },
            new { usage = "webrtc-start confirmedRequestJson", description = "Prepare the reviewed WebRTC offer or answer." },
            new { usage = "webrtc-status", description = "Read connection and file transfer progress." },
            new { usage = "webrtc-description confirmedRequestJson", description = "Export private SDP and fingerprint for the chosen device." },
            new { usage = "webrtc-remote confirmedRequestJson", description = "Set a remote SDP and separately confirmed fingerprint." },
            new { usage = "webrtc-send-review requestJson", description = "Review exact locally selected files to offer." },
            new { usage = "webrtc-send confirmedRequestJson", description = "Offer the reviewed files on the established data channel." },
            new { usage = "webrtc-approve confirmedRequestJson", description = "Accept or decline an exact remote file offer." },
            new { usage = "webrtc-stop confirmedRequestJson", description = "Close the exact active WebRTC session." },
            new { usage = "webrtc-history", description = "Read local WebRTC file transfer receipts." },
            new { usage = "webrtc-media-capture-devices", description = "List local screen and DirectShow capture devices for a reviewed desktop media session." },
            new { usage = "webrtc-media-review requestJson", description = "Review direct H.264/Opus media sending or receiving over one private WebRTC route." },
            new { usage = "webrtc-media-start confirmedRequestJson", description = "Prepare the reviewed private WebRTC media offer or answer." },
            new { usage = "webrtc-media-status", description = "Read WebRTC media status, packet counts and clock synchronization." },
            new { usage = "webrtc-media-description confirmedRequestJson", description = "Export the exact private media SDP and fingerprint locally." },
            new { usage = "webrtc-media-remote confirmedRequestJson", description = "Apply the exact confirmed remote media SDP and fingerprint." },
            new { usage = "webrtc-media-watch confirmedRequestJson", description = "Open the internal desktop player for the exact incoming media session, optionally record its media." },
            new { usage = "webrtc-media-stop confirmedRequestJson", description = "Close the exact WebRTC media session." },
            new { usage = "webrtc-media-history", description = "Read local WebRTC media transfer receipts." },
            new { usage = "webrtc-signal-start confirmedRequestJson", description = "Open temporary TLS signaling for the exact private WebRTC offer." },
            new { usage = "webrtc-signal-status", description = "Read local WebRTC signaling progress without the one-time code." },
            new { usage = "webrtc-signal-discover confirmedRequestJson", description = "Discover the temporary signaling port of the exact selected private peer." },
            new { usage = "webrtc-signal-access confirmedRequestJson", description = "Display the exact private TLS fingerprint, port and one-time connection code." },
            new { usage = "webrtc-signal-connect confirmedRequestJson", description = "Exchange offer and answer using the selected private peer, confirmed TLS fingerprint and one-time code." },
            new { usage = "webrtc-signal-stop confirmedRequestJson", description = "Close the exact temporary WebRTC signaling operation." },
            new { usage = "private-media-profiles", description = "List selected Snapcast, DAAP, MPD, DACP, Roku, SoundBridge and Sonos profiles." },
            new { usage = "private-media-discover confirmedRequestJson", description = "Request bounded local DNS-SD or SSDP media device announcements on one chosen adapter." },
            new { usage = "private-file-discover confirmedRequestJson", description = "Discover one local SMB, NFS, WebDAV, SFTP, FTP or Syncthing protocol on the chosen adapter." },
            new { usage = "device-services-discover confirmedRequestJson", description = "Discover selected local media, file and nearby sharing services together on an explicit adapter." },
            new { usage = "private-media-profile-save confirmedRequestJson", description = "Save a private local media protocol endpoint." },
            new { usage = "private-media-profile-forget confirmedRequestJson", description = "Remove a selected media endpoint profile." },
            new { usage = "private-media-browse confirmedRequestJson", description = "Read the exact selected media device, library and queue." },
            new { usage = "private-media-control confirmedRequestJson", description = "Apply a confirmed action to the reviewed device or item." },
            new { usage = "soundbridge-offer-review requestJson", description = "Review selected local audio or a protected radio station for a SoundBridge device." },
            new { usage = "soundbridge-offer-start confirmedRequestJson", description = "Start the reviewed time-limited SoundBridge audio offer." },
            new { usage = "soundbridge-offer-status", description = "Read the active SoundBridge audio offer and transfer status." },
            new { usage = "soundbridge-offer-stop confirmedRequestJson", description = "Revoke the selected temporary SoundBridge audio offer." },
            new { usage = "private-media-download confirmedRequestJson", description = "Start a reviewed DAAP or Lyrion music download." },
            new { usage = "private-media-play confirmedRequestJson", description = "Open the selected reviewed music track in the internal desktop player." },
            new { usage = "private-media-artwork-export confirmedRequestJson", description = "Read and validate the cover of the selected music title and optionally export to a new local file." },
            new { usage = "private-media-download-status", description = "Read local music transfer progress." },
            new { usage = "private-media-download-stop confirmedRequestJson", description = "Cancel the exact active music transfer." },
            new { usage = "slimproto-player-start confirmedRequestJson", description = "Register a local audio player with the selected private Lyrion server." },
            new { usage = "slimproto-player-status", description = "Read local SlimProto player and audio buffer status." },
            new { usage = "slimproto-player-control confirmedRequestJson", description = "Set local player volume or mute, or disconnect the exact session." },
            new { usage = "snapcast-listen confirmedRequestJson", description = "Receive and play the selected Snapcast stream using Windows audio." },
            new { usage = "snapcast-capabilities", description = "List the local Snapcast audio outputs and available audio codecs." },
            new { usage = "snapcast-listen-status", description = "Read Snapcast codec, clock estimate, volume and playback diagnostics." },
            new { usage = "snapcast-listen-stop confirmedRequestJson", description = "Stop the exact Snapcast audio receiver." },
            new { usage = "snapcast-broadcast-review requestJson", description = "Review a local audio file or pending AirPlay audio offer, adapter and selected Snapcast receivers." },
            new { usage = "snapcast-broadcast-start confirmedRequestJson", description = "Share audio with the exact reviewed private Snapcast receivers." },
            new { usage = "snapcast-broadcast-status", description = "Read broadcast progress and receiver states." },
            new { usage = "snapcast-broadcast-update confirmedRequestJson", description = "Change an approved receiver's volume, mute or latency." },
            new { usage = "snapcast-broadcast-stop confirmedRequestJson", description = "Stop the exact Snapcast audio broadcast." },
            new { usage = "dacp-pair-start confirmedRequestJson", description = "Start a short local PIN pairing window for the selected DACP server." },
            new { usage = "dacp-pair-status", description = "Read active DACP pairing status without secrets." },
            new { usage = "dacp-pair-pin confirmedRequestJson", description = "Read the current four-digit DACP pairing PIN locally." },
            new { usage = "dacp-pair-stop confirmedRequestJson", description = "Stop the exact DACP pairing window." },
            new { usage = "miracast-review requestJson", description = "Review a single connected Miracast source, adapter, port and resolution." },
            new { usage = "miracast-readiness", description = "Read Windows Miracast/WLAN capability, radio status and existing direct interfaces without discovery." },
            new { usage = "miracast-open confirmedRequestJson", description = "Open the reviewed Miracast stream in the desktop player." },
            new { usage = "miracast-status", description = "Read current Miracast transfer diagnostics." },
            new { usage = "miracast-stop confirmedRequestJson", description = "Stop an exact active Miracast session." },
            new { usage = "miracast-input confirmedRequestJson", description = "Send input over the exact authorized Miracast UIBC session." },
            new { usage = "miracast-send-review requestJson", description = "Review screen/camera and optional audio for the exact local Miracast receiver." },
            new { usage = "miracast-send-start confirmedRequestJson", description = "Start the reviewed WFD source capture after visible desktop approval." },
            new { usage = "miracast-send-status", description = "Read the selected format, RTP progress and Miracast source state." },
            new { usage = "miracast-send-stop confirmedRequestJson", description = "End the identified Miracast source session." },
            new { usage = "carlink-devices confirmedRequestJson", description = "List compatible CPC200 USB projection adapters using a selected USB runtime." },
            new { usage = "carlink-microphones confirmedRequestJson", description = "List local audio capture sources for explicit USB projection microphone selection." },
            new { usage = "carlink-review requestJson", description = "Review one USB projection adapter, display format and session options." },
            new { usage = "carlink-open confirmedRequestJson", description = "Open the reviewed USB projection in the desktop player." },
            new { usage = "carlink-status", description = "Read local USB projection and media diagnostics." },
            new { usage = "carlink-input confirmedRequestJson", description = "Send one exact approved USB projection touch or media command." },
            new { usage = "carlink-stop confirmedRequestJson", description = "Stop the exact active USB projection." },
            new { usage = "android-auto-review requestJson", description = "Review a private Android Auto developer endpoint and local device identity." },
            new { usage = "android-auto-usb-devices confirmedRequestJson", description = "List suitable local Android USB or Accessory devices without switching their USB mode." },
            new { usage = "android-auto-microphones confirmedRequestJson", description = "List explicitly requested local audio capture devices for Android Auto." },
            new { usage = "android-auto-open confirmedRequestJson", description = "Open an approved Android Auto developer connection in the desktop player." },
            new { usage = "android-auto-status", description = "Read active Android Auto projection and recording diagnostics." },
            new { usage = "android-auto-artwork confirmedRequestJson", description = "Read the exact current album cover from the opted-in Android Auto session." },
            new { usage = "android-auto-input confirmedRequestJson", description = "Send approved touch, media or microphone controls to the active Android Auto session." },
            new { usage = "android-auto-stop confirmedRequestJson", description = "Stop the exact Android Auto projection." },
            new { usage = "windows-device-discover confirmedRequestJson", description = "Discover selected Windows casting, Wi-Fi Direct, Bluetooth or Bluetooth LE devices for a bounded time." },
            new { usage = "windows-cast-review requestJson", description = "Review one discovered Windows casting device and a local media file." },
            new { usage = "windows-cast-open confirmedRequestJson", description = "Open the reviewed Windows casting session in the desktop app." },
            new { usage = "windows-cast-status", description = "Read Windows casting playback and connection status." },
            new { usage = "windows-cast-control confirmedRequestJson", description = "Play, pause, seek, adjust volume or stop the exact casting session." },
            new { usage = "wifi-direct-review requestJson", description = "Review one discovered Wi-Fi Direct device or a temporary listening session." },
            new { usage = "wifi-direct-open confirmedRequestJson", description = "Open an explicitly approved Wi-Fi Direct session on the desktop." },
            new { usage = "wifi-direct-connect confirmedRequestJson", description = "Open an approved direct device session and wait for the exact endpoint pairs or visible pairing status." },
            new { usage = "wifi-direct-status", description = "Read Wi-Fi Direct status, pairing state and confirmed local endpoint pairs." },
            new { usage = "wifi-direct-control confirmedRequestJson", description = "Approve or decline the exact incoming Wi-Fi Direct offer or stop the identified session." },
            new { usage = "bluetooth-capabilities", description = "Read local Bluetooth radio capabilities and current state." },
            new { usage = "bluetooth-discover confirmedRequestJson", description = "Recognize public nearby Bluetooth LE protocol markers for a bounded duration." },
            new { usage = "bluetooth-wake confirmedRequestJson", description = "Publish a short AirDrop or Quick Share wake signal using the Windows Bluetooth APIs." },
            new { usage = "bluetooth-wake-status", description = "Read the last local Bluetooth wake request result." },
            new { usage = "theater-relay-revoke confirmedRequestJson", description = "End one exact local DLNA file session without contacting its receiver." },
            new { usage = "model-list", description = "Inspect local model readiness and preference without installing anything." },
            new { usage = "model-summary -", description = "Summarize UTF-8 standard input using the profile’s selected local model." },
            new { usage = "model-answer -", description = "Answer a question from UTF-8 standard input locally. No actions or tools." },
            new { usage = "silica-status", description = "Check local Windows model availability without model provisioning." },
            new { usage = "silica-summary -", description = "Read UTF-8 text from standard input for the installed Windows model only." },
            new { usage = "local-auto-summary -", description = "Summarize locally. Allow the signed Phi-3 model if the Windows platform cannot run its own language model. Return actual model and reason." },
            new { usage = "ai-models", description = "Verify the embedded Local2x graph and installed Phi-3 files against the release signatures." },
            new { usage = "ai-summary -", description = "Read up to 6000 characters from UTF-8 stdin. Generate an unverified local Phi-3 summary without tools or network access." },
            new { usage = "ai-compare winml|directx", description = "Compare a synthetic 144 x 96 pattern with the internal CPU. No device or settings changes." },
            new { usage = "text-analysis find|ask QUERY TEXT | text-analysis summary TEXT", description = "Rank lines from explicit input only. Returns UTF-16 offsets and line numbers, no files or actions." },
            new { usage = "ai-features", description = "Local and optional Windows features. Does not query the device." },
            new { usage = "assist TEXT", description = "Rank local command suggestions. No action execution or history." },
            new { usage = "shortcuts [main|lists|search|home-media|editor|player|theater|reader|details|intake|files|conflict|sources|source-status|transfer|chat|profile|all]", description = "Windows keyboard bindings by context, read only." },
            new { usage = "actions [FILTER]", description = "Local action catalogue and private aggregate counts. Never opens or executes a listed action." },
            new { usage = "notices [subscribed|set JSON|mail|send SEQUENCE confirm]", description = "Read local events, subscriptions and quiet hours. Mail requires a configured account and explicit one-event consent." },
            new { usage = "community [home PUBLIC_TARGET_ID|off]", description = "Local summary and optional start room, omitting room names, messages, account names and secrets. Does not join or send." },
            new { usage = "bandwidth [targets | set REVISION down|up global|service|route|exit|job|smart KEY LIMIT_KIB [WEIGHT] | remove REVISION down|up SCOPE KEY]", description = "Shared payload limits. Global and smart use *. Smart uses down and 0 or 1. A zero cap removes that limit. Weights apply to services." },
            new { usage = "network-permissions [set REVISION NETWORK ACTION true|false]", description = "Review all adapter permissions or change one explicitly. Never starts a network service." },
            new { usage = "network-actions", description = "Read per-adapter functions and saved prerequisites without probing or publishing." },
            new { usage = "content-slots <job-id> [search <expected-key>]", description = "Check content locally. Search requires the reviewed key for finished files or SearchRevision for pending candidates. No upload." },
            new { usage = "content-metadata <job-id> <expected-key> <route> <review-id> [...]", description = "Inspect a public torrent or compare up to eight NZB article sets from the latest search via a protected route. No upload." },
            new { usage = "builtin-plugins", description = "List bundled native MultiTunnelDL file plugins and example URLs." },
            new { usage = "builtin-routes", description = "List protected download routes for native plugins in the running application." },
            new { usage = "builtin-preview <plugin|auto> <route> <url>", description = "Review public files with a native plugin in the running instance. Returns file IDs and a five-minute previewId." },
            new { usage = "builtin-queue-json <json>", description = "Stage selected native files paused by previewId and files (array of file IDs). Uses the reviewed route." },
            new { usage = "extension-preview <zip> <source> [route] [--hold]", description = "Preview extension files. With --hold, retain the review in the running instance and pass its previewId to extension-queue-json." },
            new { usage = "extension-queue-json <json>", description = "Stage verified extension file selections paused with optional relative folders." },
            new { usage = "extension-queue <zip> <source> <route> <zero-based-index>", description = "Queue one resolved extension file on the selected app route." },
            new { usage = "extension-update-check <id> <route> [--previews]", description = "Check published extension versions and show their changelog." },
            new { usage = "extension-update-install <id> <route> <tag> <commit> [--previews]", description = "Install a checked update from its confirmed commit." },
            new { usage = "archive-automation [set <json>]", description = "Read or set automatic extraction, additional formats, split ZIP and nested ZIP." },
            new { usage = "extension-history", description = "Read documented past plugin outcomes with their recorded manifest versions." },
            new { usage = "extension-verify-package <id>", description = "Verify the installed ZIP, manifest and script hashes without starting an extension." },
            new { usage = "extension-inventory", description = "Read the local extension catalog and download or hook evidence attributed to the exact installed package." },
            new { usage = "set file-collision <rename|ask|skip> | resolve-conflict <id> <rename|skip|replace>", description = "Configure or resolve destination conflicts." },
            new { usage = "job <pause|retry|resume|remove|remove-files> <id> | jobs-do <pause|resume|remove> <id> [id ...]", description = "Control downloads. Removing an entry preserves finished files. remove-files explicitly deletes an owned finished output." },
            new { usage = "import <file> [file...]", description = "Import one or more local profile files." },
            new { usage = "import -", description = "Import profile material from standard input." },
            new { usage = "import-npv <password-file> <profile-file ...>", description = "Authenticate and import supported NPV profiles with the creator's password from a local file." },
            new { usage = "sources", description = "List the predefined public proxy feeds." },
            new { usage = "source <name|raw-github-url>", description = "Import profiles from a public feed as disabled." },
            new { usage = "telegram-refresh [channel]", description = "Refresh the local cache from public Telegram channel previews through the configured service route." },
            new { usage = "browser-install <persistent|temporary|tor|tor-temporary> <product> | browser-status <mode>", description = "Install or inspect the portable browser in one mode, preserving its user data." },
            new { usage = "domain-filter-check <host-or-url> [browser|tor-browser|web|torrent|news|desktop-apps]", description = "Evaluate the saved app domain filters locally. Defaults to browser." },
            new { usage = "probe [id]", description = "Measure HTTP reachability and latency through routes." },
            new { usage = "probe-many <ping|speed> [profile-id ...]", description = "Measure selected profiles, or all eligible profiles when no IDs are supplied." },
            new { usage = "egress [id]", description = "Check public exit IP through profiles via ipify, grouping recently observed identical IPs." },
            new { usage = "profile <enable|disable|remove> <id>", description = "Control one saved route." },
            new { usage = "profile rename <id> <name>", description = "Rename a saved tunnel without changing its connection." },
            new { usage = "profile enable-healthy", description = "Enable every disabled route with a successful HTTP check." },
            new { usage = "export <id> [config]", description = "Return profile text including credentials. With config, prefer native JSON where available." },
            new { usage = "export <id> --file <path>", description = "Write a profile file locally. Existing files are preserved." },
            new { usage = "set <folder|parallel|per-host|direct|probe-url|core|xray|protocol-tools|slow-kib|tunnel-dns-ip|tunnel-dns-name|clipboard-suggestions> <value>", description = "Update settings. Direct and clipboard suggestions accept true or false." },
            new { usage = "set direct true --allow-public-ip", description = "Allow the public IP as the first route. Direct traffic exposes that IP and may use the system resolver." },
            new { usage = "endpoint <host> <ip|remove>", description = "Map a tunnel hostname to its IP without local DNS lookups." },
            new { usage = "relay <profile-id|none>", description = "Select an encrypted route for public HTTP and SOCKS proxies." },
            new { usage = "limit <domain> <1..32|default>", description = "Set the per-route limit for a domain and its subdomains." },
            new { usage = "app.update.status", description = "Show local version and source." },
            new { usage = "app.update.check", description = "Check the stable Windows release." },
            new { usage = "app.update.install <target> <review_id> --confirmed", description = "Verify and open interactive updater." },
            new { usage = "schema", description = "Read command metadata." },
            new { usage = "mcp", description = "Serve local Model Context Protocol tools over stdio." },
            new { usage = "tor <port> | add-via <profile-id> <link...>", description = "Set up local Tor SOCKS and pin jobs to any saved route." },
            new { usage = "tor-share status | tor-share history [job-id] | tor-share receipt <run-id> | tor-share preview <json> | tor-share start <json> | tor-share stop", description = "Temporarily publish one file from a finished download through an already running protected Tor instance." },
            new { usage = "tor-status | tor-install <file|--official|--bootstrap-direct> | tor-config <port> <none|obfs4|snowflake> <true|false> [vpn-profile] | tor-verify | tor-start | tor-stop | tor-serve", description = "Manage the portable Tor bundle. tor-serve checks the configured route and serves until stdin closes." },
            new { usage = "reassign [job-id] | offline-delete | add-free", description = "Switch active jobs, remove unreachable profiles or add free sources." },
            new { usage = "services | service-add <type> <name> <url> <credential-file|-> [username] | service-remove <name>", description = "Manage indexers and external clients. Use '-' for no credential and debrid URLs." },
            new { usage = "service-presets", description = "List editable preset endpoints for local media services and indexers." },
            new { usage = "service-change-review requestJson | service-change confirmedRequestJson", description = "Review and save a service using an optional local credential file." },
            new { usage = "service-removal-review name | service-removal confirmedRequestJson", description = "Review removal of a configured service." },
            new { usage = "accounts | account-check <name> | account-remove <name> | account-add <provider> <name> <route-id> <credential-file|-> <auto|premium|free> <parallel> <hosts-csv|-> [username-or-news-client]", description = "Manage pinned hoster/debrid accounts and external Usenet clients." },
            new { usage = "account-download <name> <url>", description = "Queue a single URL with a specific account on its fixed route." },
            new { usage = "hoster-rules | hoster-rule set <domain> <guest|account-only> <true|false require-verified> <guest-route|-> <limit|default> [ordered accounts...] | hoster-rule remove <domain>", description = "Manage ordered Hoster rules, protected guest fallback, verification and per-route concurrency." },
            new { usage = "job-decision <id> | account-reset-check <name>", description = "Explain a job's current dispatch with bounded history or reset a stored account check." },
            new { usage = "limewire-upload history [job-id] | limewire-upload receipt <run-id>", description = "Read local upload receipts and observed routes without contacting LimeWire." },
            new { usage = "limewire-status | limewire-transfer | limewire-pending | limewire-resume <revision> | limewire-config <route-id> <credential-file> | limewire-list", description = "Configure LimeWire authentication on a fixed route and list files." },
            new { usage = "limewire-upload preview|reviewed <json>", description = "Review a selected local file or finished job and upload it only with its confirmed revision." },
            new { usage = "limewire-upload <file> | limewire-recover-preview <original-path> <cloud-file-id> | limewire-recover <original-path> <cloud-file-id> [--revision sha256] | limewire-share-job <job-id> | limewire-share <file-id> | limewire-download <file-id> | limewire-delete <file-id>", description = "Explicitly upload, share, download or delete a LimeWire Cloud file." },
            new { usage = "search <query> [service] | search-add <kind> <link> <service>", description = "Search configured services and queue selected hits." },
            new { usage = "search-runs [start <json>|results <id> [offset limit [revision]]|hit <id> <revision> <index> [source-index]|retry <id> [source-id ...]|stop <id>]", description = "Run a background search in the active app and read partial or completed results." },
            new { usage = "azureus-dht suggestions <json>", description = "Read paged BiglyBT swarm suggestions saved with one DHT receipt." },
            new { usage = "azureus-dht receipt <id>", description = "Read one retained DHT receipt by its stable identifier." },
            new { usage = "azureus-dht history [offset limit] | azureus-dht history-json <json>", description = "Read retained receipts for explicitly selected Azureus or BiglyBT DHT queries." },
            new { usage = "media-lookup-start <json>", description = "Start a tracked media lookup using the reviewed title and IMDb queries for their respective sources." },
            new { usage = "media-lookup-preview <json>", description = "Prepare title and IMDb follow-up searches from a metadata result without contacting providers." },
            new { usage = "search-text-preview <text>", description = "Preview the query and filters interpreted from German or English text, without contacting providers." },
            new { usage = "search-sources | search-filtered <json>", description = "List search source IDs or search all or selected sources with category and media filters." },
            new { usage = "search-plan <kind> <link> <service> [category] | search-queue <kind> <link> <service> <route-id|auto> [category]", description = "Preview permitted routes for a search hit or stage it paused on a selected protected route." },
            new { usage = "btsearch-templates | btsearch-preview <file> [sha256]", description = "List saved BTSearch bindings or inspect one local template." },
            new { usage = "btsearch-install <file> <route-id> <sha256> [replaces-sha256]", description = "Install or update a reviewed template on one fixed app route and origin." },
            new { usage = "btsearch-import <file>", description = "Register a BTSearch/OpenSearch template without running a search." },
            new { usage = "torrent-plugins <client> | qbit-search <service> <plugin> <category|all> <query> | biglybt-import <template>", description = "Inspect local Torrent plugins, search with a specific qBittorrent plugin, or import a BiglyBT JSON search template." },
            new { usage = "biglybt-chat inspect <link> [local-port] | biglybt-chat link <public|i2p> <channel> | biglybt-chat open <link> [local-port [--revision <sha256>]]", description = "Preview a BiglyBT chat link or hand the selected link to an existing local BiglyBT instance." },
            new { usage = "i2p-torrent config | i2p-torrent config on [sam-port] | i2p-torrent config off | i2p-torrent config set <json> | i2p-torrent status | i2p-torrent check | i2p-torrent queue <local.torrent|i2p-magnet>", description = "Configure the local SAM bridge, I2P DHT and peer exchange. Open a SAM session explicitly or stage an I2P torrent paused." },
            new { usage = "azureus-dht routes | azureus-dht check <azureus|biglybt> <route> <node:port> | azureus-dht lookup|suggest <azureus|biglybt> <route> <node:port> <infohash>", description = "Check or query one explicit Azureus or BiglyBT DHT node through a protected route." },
            new { usage = "biglybt-swarm preview|queue <json>", description = "Preview or pause one selected swarm using hash, network, optional title and tags." },
            new { usage = "biglybt-swarm preview-batch|queue-batch <json>", description = "Review or queue an ordered batch of selected Public and I2P swarms as paused." },
            new { usage = "biglybt-profile preview <downloads.config> [offset limit [--revision sha256]]", description = "Preview known torrents, saved destinations, categories and verified metadata from a local Vuze or BiglyBT profile." },
            new { usage = "biglybt-profile files <json>", description = "Read the selected and skipped files of one reviewed profile entry." },
            new { usage = "biglybt-templates preview <path> | biglybt-templates import <json>", description = "Review and import selected search templates with a matching file and service revision." },
            new { usage = "biglybt-profile review <json>", description = "Review the selected profile entries, networks, files and destinations before an import." },
            new { usage = "biglybt-profile queue-json <json>", description = "Queue reviewed local profile entries paused with optional file selection overrides." },
            new { usage = "biglybt-profile queue <downloads.config> <saved|default> [--revision sha256] <index:revision[:public|i2p]> [...] ", description = "Queue selected profile entries paused, optionally keeping the original local destinations." },
            new { usage = "biglybt-java [<java.exe>|off]", description = "Read or verify and save a local JDK for BiglyBT regex templates." },
            new { usage = "qbit-wiki <route> | qbit-wiki-probe <route> [id] | qbit-wiki-audit <new-jsonl> <catalog-route> <routes...>", description = "Read the community catalogue and measure public HTTPS endpoints through fixed application routes." },
            new { usage = "inspect-link <url> [route]", description = "Resolve HTTP and HTML refresh redirects through the selected network, without executing page scripts." },
            new { usage = "ftp-directory-routes <folder-url> | ftp-directory <folder-url> <route>", description = "List permitted routes or inspect one explicit FTP/FTPS folder." },
            new { usage = "link-inspection-history [id]", description = "Read saved redirect checks without contacting any target. Receipts omit paths, query strings and handoff references." },
            new { usage = "inspect-link-queue <json>", description = "Queue an inspected download target paused after checking the reviewed route revision." },
            new { usage = "inspect-link-routes <url> | inspect-link-report <url> <route> [--same-origin] [--redact-target]", description = "List permitted routes or keep completed redirect steps when a transition is denied." },
            new { usage = "page-links <https-url>", description = "List downloadable links from one HTTPS page through the selected network." },
            new { usage = "search-presets [save <json>|remove <id> [revision]|start <id> [<json>]]", description = "Store or explicitly run named search filters and source selections. A start can override the saved query." },
            new { usage = "search-runs legacy-plan <json> | search-runs legacy-download <json>", description = "Review and perform a direct WinMX or own OpenNap download using a pinned search source." },
            new { usage = "search-runs plan <json> | search-runs queue <json>", description = "Preview or pause an exact source selected by search run, revision and indices. No link parameter is needed." },
            new { usage = "search-plan-json <json> | search-queue-json <json>", description = "Preview or stage a structured search result. NZB previews can inspect content. Pass nzbReviewId to reuse the approved bytes or expectedNzbSha256 to verify the content." },
            new { usage = "tasks [all|waiting|running|paused|finished|failed] | task <id>", description = "List tasks by state or read one task, its routing decision, observed Usenet sources and active HLS segment progress." },
            new { usage = "package-rules [preview <url> [category]|preview-json <json>|validate <json-file>|apply <json-file>|replace-json <json>]", description = "List, preview, validate or replace the ordered package rules." },
            new { usage = "library [<json>] | content-categories | task-classify <id> <json>", description = "Read completed downloads and categories or update a task's classification." },
            new { usage = "task-classify-batch <json>", description = "Preview or classify selected completed downloads. Pass the preview revision as expectedRevision to apply the reviewed changes." },
            new { usage = "library-views [run <id> [<page-json>] | save <json> | remove <id> [<revision>]]", description = "List, run or change named filters for completed downloads." },
            new { usage = "crawljob-queue <route|auto> <file> [selection-json]", description = "Stage reviewed groups from a local Crawljob paused, optionally using revision and group numbers." },
            new { usage = "browser-capture-policy | browser-capture-preview <url> | browser-capture-set <json> | browser-capture-history [id] | browser-capture-dismiss <id>",
                description = "Read, preview or explicitly update automatic browser intake rules without opening a page." },
            new { usage = "crawljob-preview <file> [selection-json]", description = "Preview Crawljob targets, output names, groups, file revision and optional approved queue plan." },
            new { usage = "archive-extract <json>", description = "Extract a local archive after confirming the exact preview revision." },
            new { usage = "archive-preview <json>", description = "Read an explicitly chosen archive and preview target paths without writing output." },
            new { usage = "archive-task <id> [plan|attempt <attempt-id>|stop|retry [--revision sha256] [--password-file file]]", description = "Read or control archive post-processing. Retry keeps verified existing files." },
            new { usage = "media-resume ID [MS] | media-queue | media-match ID [JSON] | media-frame JSON | media-export ID DIRECTORY confirm", description = "Completed media, local text tracks, timed preview and verified file export. No device sync." },
            new { usage = "task-sidecar <id> [<subtitle|lyrics> <file|from-task|clear|automatic> [value]]", description = "Read or update local subtitle and lyrics file associations of a completed task." },
            new { usage = "hls-run <task-id> <run-id>", description = "Read one saved HLS attempt and its segment and rollback evidence." },
            new { usage = "hls-preview <route> <url> [maximumHeight] [--audio <language>] [--audio-name <name>] [--subtitle <language>] [--subtitle-name <name>] | hls-queue <route|auto> <url> [maximumHeight] [--audio <language>] [--audio-name <name>] [--subtitle <language>] [--subtitle-name <name>] [--revision <sha256>]",
                description = "Preview HLS playlists or stage a paused HLS job. Preview requests playlists only." },
            new { usage = "dash-preview <route> <url> [maximumHeight] [media|audio|subtitle] [--language tag] [--audio-track id] [--period number|all]", description = "Read a static DASH manifest over the selected download route without requesting media segments." },
            new { usage = "dash-queue <route|auto> <url> [media|audio|subtitle] [maximumHeight] [--language tag] [--audio-track id] [--period number|all] [--revision sha256]", description = "Stage a DASH export paused through the regular download queue." },
            new { usage = "check-file <url> [account]", description = "Read file status and metadata without enqueuing or unlocking a file. Follow the selected account route." },
            new { usage = "hoster-catalog [template|preview <file>|import <file>|import-reviewed <json>|rollback] | hoster-rules [export|import <file>]", description = "Inspect, import or roll back a versioned local hoster catalog and merge rule files without replacing existing rules." },
            new { usage = "juicity-proxy <profile> <password-file|off>", description = "Use the Go client with local authentication or the Rust client on loopback." },
            new { usage = "juicity-underlay <profile> [on|off|profile]", description = "Enable or inspect the protected UDP tracker route for Juicity." },
            new { usage = "warp-register --accept-terms", description = "Register a Cloudflare WARP device and import its WireGuard profile as disabled." },
            new { usage = "psiphon-add [auto|country]", description = "Add the public Psiphon profile as disabled, with an optional exit country." },
            new { usage = "chain-add <main-profile> <entry-profile|none> <exit-profile|none>", description = "Save an ordered relay, main and exit combination as its own selectable profile." },
            new { usage = "launcher-layers <base> <warp|none> <psiphon|none> <warp-first|psiphon-first> [--download-pool]", description = "Configure WARP and Psiphon alongside the launcher tunnel." },
            new { usage = "profile-list-preview-json <json> | profile-list-select <json>", description = "List local profile entries with a review revision and import only selected new entries, disabled." },
            new { usage = "profile-lists [<id>] | profile-list-file <file> | profile-list-url <https-url> <route> [label] | profile-list-update <id>", description = "Read profile list provenance and refresh local files or protected HTTPS lists without testing the profiles." },
            new { usage = "profile-list-preview <id> | profile-list-file-preview <file>", description = "Preview local profile list revision, formats and duplicates without importing or probing profiles." },
            new { usage = "profile-list-file <file> [sha256] [--revision sha256] | profile-list-update <id> [sha256] [--revision sha256]", description = "Optionally require the local list preview fingerprint before importing a source." },
            new { usage = "profile-list-check <id>", description = "Explicitly test the next eight pending profiles of a saved list through the protected Windows adapter." },
            new { usage = "route-retry <legacy|countries|off> <maximum> <ordered-country-codes>", description = "Set automatic country fallback for eligible guest downloads." },
            new { usage = "torrent-udp-check <profile> [dht|tracker <host> <port>]", description = "Test DNS by default, or a DHT ping or UDP tracker handshake without sending any torrent identifier." },
            new { usage = "torrent-dht-check <profile> [profile...]", description = "Compare answering DHT nodes along up to three protected application routes." },
            new { usage = "torrent-create <source> <file.torrent> [tracker...]", description = "Create BitTorrent v1 metadata locally without sharing files." },
            new { usage = "torrent-trackers <task> review [<json>] | torrent-trackers <task> apply-review <json>",
                description = "Read redacted tracker addresses or apply a reviewed replacement without announcing." },
            new { usage = "torrent-scrape <task> <tracker>", description = "Read counters from an assigned tracker via the task's protected route." },
            new { usage = "torrent-search-providers | torrent-search-provider <id> <true|false>", description = "Show or toggle the sources used in torrent search." },
            new { usage = "dlc-check <file> <profile>", description = "Confirm DLC key retrieval and count links without downloading or showing them." },
            new { usage = "torrent-route-audit <new-report.jsonl> [profile-id ...]", description = "Test enabled profiles by default, or explicitly selected profiles, for HTTPS, HTTP tracker reachability, DHT and UDP tracker through the protected Windows adapter." },
            new { usage = "torrent-second-route <id> [route|off]", description = "View or set the second protected route for a waiting or paused torrent." },
            new { usage = "torrent-route-activity <id>", description = "Show the verified bytes downloaded by each route in the parallel transfer." },
            new { usage = "i2p-torrent download-receipt <task-id> <run-id>", description = "Read one saved I2P download by its run ID." },
            new { usage = "i2p-torrent seeds | i2p-torrent seed-history [<id>|all [offset limit]] | i2p-torrent seed-history-query <json> | i2p-torrent seed-receipt <run-id> | i2p-torrent seed-status <id> | i2p-torrent seed-local <torrent> <source> <minutes> <uploadKiB> | i2p-torrent seed-job <id> <minutes> <uploadKiB> [ratioPercent] | i2p-torrent seed-stop <local-id>", description = "Start, inspect or stop explicit I2P seeding through the local SAM router." },
            new { usage = "torrent-seeding <id> [minutes uploadKiB [ratioPercent]]", description = "Set the seeding duration, upload speed and optional upload goal. Zero disables the duration or ratio respectively." },
            new { usage = "torrent-auto-seeding [minutes uploadKiB [ratioPercent]]", description = "Set the seeding default for completed public torrents. Use zero minutes to turn off automatic seeding." },
            new { usage = "torrent-incoming [on [profile-id|auto]|off] | torrent-ingress-check <profile-id> [observer-id]", description = "Configure public SOCKS5 BIND for seeding or verify an incoming BitTorrent connection from a second route." },
            new { usage = "route-services [profile-id|windows-adapter ...]", description = "Measure HTTPS, TCP tracker, DHT, UDP tracker and configured NNTP/TLS without queueing a download." },
            new { usage = "tor-layers <vpn|none> <warp|none> <psiphon|none> <warp-first|psiphon-first> [xudp-profile]", description = "Save a separate route for portable Tor. Direct access requires a separate confirmation." },
            new { usage = "nzb-file <client> <path> | nzb-link <client> <link> [source] | torrent-send <client> <link> [--paused] | debrid <client> <link>", description = "Submit a result externally or resolve a supported hoster link." },
            new { usage = "nzb-handoff-receipt <requestId>", description = "Read a stored request receipt without contacting the indexer or the external NZB client." },
            new { usage = "nzb-handoff-json <json>", description = "Submit a selected NZB file or link with a reusable request ID. Use @vpn-nzbget or @vpn-sabnzbd for an isolated local client bound to the news VPN. Waits for completion." },
            new { usage = "nzbget-jobs | nzbget-sync <tracking-id>", description = "List NZBGet submissions with their API handoff route or reconcile one with queue and history." },
            new { usage = "nzb-jobs | nzb-job <tracking-id> | nzb-sync <tracking-id> | nzb-sync-batch <tracking-id> [...] | nzb-preview-sab-id <tracking-id> <external-id> | nzb-link-sab-id <tracking-id> <external-id> [--revision <revision>]",
                description = "List NZBGet and SABnzbd handoffs or reconcile explicitly selected submissions with their clients." },
            new { usage = "nzb-public-indexers", description = "List registration-free NZB providers including disabled entries." },
            new { usage = "nzb-public-set <id> <true|false>", description = "Persistently enable or disable one public NZB search provider." },
            new { usage = "nzb-indexer-check <name>", description = "Check a public or Newznab indexer through the app route." },
            new { usage = "usenet-status | usenet-config <host> <port> <user> <credential-file> <route-id> | usenet-check | usenet-file <path> [--sha256 <digest>] [--paused]", description = "Configure a protected NNTP/TLS connection or queue a local NZB." },
            new { usage = "usenet-preview <path>", description = "Read the file count, posted dates, declared bytes and category from a local NZB." },
            new { usage = "usenet-articles <path> [--sha256 <digest>]", description = "Verify a sample of article bodies from a local NZB with the configured main and Fill servers." },
            new { usage = "usenet-sessions", description = "Read NNTP connection limits and reserved or waiting slots for each provider without opening a connection." },
            new { usage = "usenet-fills | usenet-fill-status | usenet-fill-config <host> <port> <user> <credential-file> <route-id> <connections> | usenet-fill-check [id] | usenet-fill-disable", description = "List backup providers, configure the first entry, or check an individual protected NNTP connection." },
            new { usage = "profile-country <id> <country|auto> | set routing-region <ir|cn|ru|af|id|tr|br|other|auto> | set preferred-country <country|auto>", description = "Confirm the regional source selection or clear it with auto." },
            new { usage = "diagnose <profile> [comparison-ip] | service-check <profile> <https-url> | service-checks <profile> | speed-test <down|up|both> <mib> <count> [profile] | speed-reset", description = "Measure protected egress and throughput without a direct fallback." },
            new { usage = "subscription-import <profile> <https-url> | subscription-id-reset | export-protected <profile> <password-file> <output> | import-protected <profile-file> <password-file>", description = "Import protected subscriptions and share password-encrypted profiles." },
            new { usage = "set <route-goal|probe-interval|speedtest-interval|speedtest-mib|protocol-filter|subscription-user-agent|subscription-device-id> <value>", description = "Set route preferences, measurement intervals and sample size, or subscription identity." },
            new { usage = "apps | app-assign <exe> <profile-id> [port] [launch-at-login] | app-serve | app-launch <id> | app-remove <id>", description = "Persist per-app proxy assignments. App-serve provides the local proxies until stdin closes." },
            new { usage = "apps-driver-export <new-config.json>", description = "Export EXE-to-local-SOCKS5 rules for an independently installed Windows Packet Filter and ProxiFyre." },
            new { usage = "apps-tun-preview", description = "Preview sing-box TUN rules without changing adapters, DNS or Windows firewall policy." },
            new { usage = "apps-protection", description = "Read the IPv4, IPv6 and DNS protection status of assigned desktop applications without changing firewall rules." },
            new { usage = "app-wfp-relay <assignment-id> [loopback-port]", description = "Run a TCP lab relay for one existing EXE assignment. Prints its PID and loopback port and does not install firewall filters." },
            new { usage = "app-rule-data <geoip|geosite> <input.dat> <category> <new-rule-set.json>", description = "Convert one local rules category to the modern sing-box rule-set format without activating routes." },
            new { usage = "host-vpn status | host-vpn audit-programs | host-vpn enable <adapter> [program.exe ...] | host-vpn disable | host-vpn test-block <adapter>", description = "Inspect the Windows underlay and persistent per-program outbound filters. Enable and disable require an elevated prompt." },
            new { usage = "direct-service <http|nzb|torrent|premium|multihoster|tor> <on --allow-public-ip|off> | add-via direct <link ...> | metadata-via <profile|direct> <file ...>", description = "Allow a specific service to use the Windows route and explicitly queue via that route." },
            new { usage = "routing-safety status|safe | routing-safety unsafe --allow-public-ip [--app-vpn-optional] [--physical-underlay]", description = "Control whether the app may offer direct-use exceptions. Physical networking still requires an explicitly allowed adapter." },
            new { usage = "launcher-vpn status | launcher-vpn set <profile|windows-vpn|off> [--require-host-filter] | launcher-vpn connection [--online] | startup-admin <on|off>", description = "Persist launcher VPN protection and inspect the local connection." }
        }
    };

    public static async Task<Reply> Execute(Engine engine, string[] args, CancellationToken token = default)
    {
        try
        {
            object? result = await Dispatch1(engine, args, token);
            return new(true, result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return new(false, null, "Time limit exceeded.", "timeout"); }
        catch (Exception error) when (error is FormatException or IOException or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or HttpRequestException or OverflowException or
            System.ComponentModel.Win32Exception or JsonException or System.Xml.XmlException or System.Security.Cryptography.CryptographicException)
        {
            return CommandFailure(error);
        }
    }

    // Keep list-pattern decision graphs small for Roslyn. Preserve first-match order across groups.
    private static async Task<object?> Dispatch1(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["status"] => PublicStatus(engine.Snapshot()),
            ["nzb-feeds"] => engine.NzbFeedStatuses(),
            ["nzb-feeds","templates"] => NzbFeedRules.Templates(),
            ["nzb-feeds","stop",var feedId] => engine.StopNzbFeed(feedId),
            ["weekly-queue"] => engine.WeeklyQueueWindows(),
            ["weekly-queue", "off"] => engine.SaveWeeklyQueueWindows([]),
            ["weekly-queue", .. var windows] => engine.SaveWeeklyQueueWindows(windows),
            ["link-filters"] => engine.DownloadLinkFilters(),
            ["link-filters", "off"] => engine.SaveDownloadLinkFilters([]),
            ["link-filters", .. var filters] => engine.SaveDownloadLinkFilters(filters),
            ["torrent-rss"] => engine.TorrentRssRules(),
            ["torrent-rss", "set", var service, var route, var minutes, var include, var exclude, var enabled] =>
                engine.SaveTorrentRssRule(service, include, exclude == "-" ? "" : exclude, route, int.Parse(minutes), bool.Parse(enabled)),
            ["torrent-rss", "set", var service, var route, var minutes, var include, var exclude, var enabled, var name] =>
                engine.SaveTorrentRssRule(service, include, exclude == "-" ? "" : exclude, route, int.Parse(minutes), bool.Parse(enabled), name),
            ["torrent-rss", "refresh", var service] => await engine.RefreshTorrentRssRule(service, token),
            ["torrent-rss", "refresh", var service, var name] => await engine.RefreshTorrentRssRule(service, token, name),
            ["torrent-rss", "remove", var service] => engine.RemoveTorrentRssRule(service),
            ["torrent-rss", "remove", var service, var name] => engine.RemoveTorrentRssRule(service, name),
            ["par2-repair", .. var volumes] => await Task.Run(() => Par2Repair.Repair(volumes, token), token),
            ["torrent-file-details", var id] => engine.TorrentFileStatuses(id),
            ["torrent-peer-details", var id] => engine.TorrentPeerStatuses(id),
            ["queue-batch", var id] => engine.QueueBatchReceipt(id),
            ["queue-preview", var input] => await engine.QueueDownloadLinks(ParseOptions<DownloadQueueLinksInput>(input), preview: true, token),
            ["queue-links", var input] => await engine.QueueDownloadLinks(ParseOptions<DownloadQueueLinksInput>(input), preview: false, token),
            ["torrent-diagnostics", var id] => engine.TorrentDiagnosticStatus(id),
            ["torrent-verification", var id, var runId] => engine.TorrentVerificationReceipt(id, runId),
            ["torrent-incoming-status", var id] => engine.TorrentIncomingStatus(id),
            ["qbit-plugin-install", var service, var script] => await engine.InstallQbitSourcePlugin(service, script, token),
            ["qbit-plugin-preview", var package, .. var hash] when hash.Length <= 1 =>
                await Engine.PreviewQbitPythonPackage(Path.GetFullPath(package), hash.SingleOrDefault(), token),
            ["qbit-plugin-package", var service, var package, .. var hash] when hash.Length <= 1 =>
                await engine.InstallQbitPythonPackage(service, Path.GetFullPath(package), token, hash.SingleOrDefault()),
            ["deluge-plugin-install", var service, var file] => await engine.InstallDelugePlugin(service, file, token),
            ["apps-driver-export", var file] => await engine.ExportWindowsAppRouting(file, token),
            ["apps-tun-preview"] => engine.PreviewWindowsAppTunnel(),
            ["apps-protection"] => engine.InspectAppProtection(),
            ["app-rule-data", var kind, var input, var category, var output] => await LegacyRouteData.Export(kind, input, category, output, token),
            ["import-npv", var passwordFile, .. var npvFiles] when npvFiles.Length > 0 =>
                await engine.ImportFiles(npvFiles, npvPassword: await ReadProfilePassword(passwordFile, token)),
            ["browser-status", var mode] => engine.ReadBrowserInstallation(mode),
            ["domain-filter-check", var address] => engine.CheckDomainFilter(address, DomainFilterUse.Browser),
            ["domain-filter-check", var address, var scope] => engine.CheckDomainFilter(address, scope switch
            {
                "browser" => DomainFilterUse.Browser,
                "tor-browser" => DomainFilterUse.Browser | DomainFilterUse.Tor,
                "web" => DomainFilterUse.Web,
                "torrent" => DomainFilterUse.Torrent,
                "news" => DomainFilterUse.News,
                "desktop-apps" => DomainFilterUse.DesktopApps,
                _ => throw new FormatException(I18n.Diagnostic("This filter area is unknown.", "eed7ce00c6d0"))
            }),
            ["browser-install", var mode, var product] => await InstallBrowser(engine, mode, product, token),
            ["telegram-refresh"] => await engine.RefreshTelegramChannels(null, force: true, token),
            ["telegram-refresh", var channel] => await engine.RefreshTelegramChannels(
                Engine.TelegramChannels.FirstOrDefault(source => source.Handle.Equals(channel, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException(I18n.Diagnostic("This source is unknown.", "6fd2a36a8011")), force: true, token),
            ["launcher-vpn", "status"] => engine.LauncherVpnStatus(),
            ["routing-safety", "status"] => engine.RoutingSafety(),
            ["routing-safety", "safe"] => engine.SetRoutingSafety(false, true, false),
            ["routing-safety", "unsafe", "--allow-public-ip", .. var routingFlags]
                when routingFlags.All(flag => flag is "--app-vpn-optional" or "--physical-underlay") =>
                engine.SetRoutingSafety(true, !routingFlags.Contains("--app-vpn-optional"), routingFlags.Contains("--physical-underlay")),
            ["launcher-vpn", "check"] => await engine.CheckLauncherVpn(token),
            ["launcher-vpn", "ip" or "connection"] => await engine.CheckVpnConnection(false, token),
            ["launcher-vpn", "connection", "--online"] => await engine.CheckVpnConnection(true, token),
            ["launcher-vpn", "set", var profile, .. var flags] => ConfigureLauncher(engine, profile, flags),
            ["startup-admin", "on" or "off"] => ConfigureAdmin(engine, args[1] == "on"),
            ["add", .. var urls] => engine.Add(urls),
            ["direct-service", var scope, "on", "--allow-public-ip"] => ConfigureDirect(engine, scope, true),
            ["direct-service", var scope, "off"] => ConfigureDirect(engine, scope, false),
            ["metadata-via", var profile, .. var files] => await EnqueueOnRoute(engine,
                files.Select(file => new DownloadInput(file, Local: true)), profile, token),
            ["stage-browser-link", var link] => engine.StageBrowserLink(link, null),
            ["stage-browser-link", var link, var kind] => engine.StageBrowserLink(link, kind),
            ["stage-download-uri", var target] => engine.StageDownloadUri(target),
            ["stage-shell-input", var target] => engine.StageShellInput(target),
            ["stage-browser-batch", var browserBatch] => engine.StageBrowserBatch(browserBatch),
            ["browser-tasks"] => engine.BrowserTasks(),
            ["browser-download-policy"] => engine.BrowserDownloadCapture(),
            ["browser-capture-policy"] => engine.StoredBrowserDownloadCapture(),
            ["browser-capture-preview", var target] => engine.PreviewBrowserCapture(target),
            ["browser-capture-set", var json] => engine.SaveBrowserDownloadCapture(ParseOptions<BrowserCaptureUpdate>(json)),
            ["browser-capture-history"] => engine.BrowserCaptureReceipts(),
            ["browser-capture-history", var id] => engine.BrowserCaptureReceiptById(id),
            ["browser-capture-dismiss", var id] => engine.DismissBrowserCapture(id),
            ["stage-browser-auto", var link] => engine.StageAutomaticBrowserDownload(link),
            ["stage-browser-auto", var link, var captureId] => engine.StageAutomaticBrowserDownload(link, captureId),
            ["add-metadata-link", var kind, var url] => engine.AddMetadataLink(url, kind),
            ["inspect-link-queue", var input] => await engine.QueueInspectedLink(ParseOptions<LinkInspectionHandoff>(input), token),
            ["inspect-link", var link] => await engine.InspectLink(link, token),
            ["inspect-link", var link, var route] => await engine.InspectLink(link, route, token),
            ["inspect-link-routes", var link] => engine.LinkInspectionRoutes(link),
            ["link-inspection-history"] => engine.LinkInspectionHistory(),
            ["link-inspection-history", var id] => engine.LinkInspectionById(id),
            ["ftp-directory-routes", var address] => engine.FtpDirectoryRoutes(address),
            ["ftp-directory", var address, var route] => await engine.InspectFtpDirectory(address, route, token),
            ["inspect-link-report", var link, var route, .. var flags] when flags.Length <= 2 &&
                flags.Distinct(StringComparer.Ordinal).Count() == flags.Length && flags.All(flag => flag is "--same-origin" or "--redact-target") =>
                await engine.InspectLinkReport(link, route, token, sameOriginOnly: flags.Contains("--same-origin"),
                    redactTarget: flags.Contains("--redact-target")),
            ["page-links", var link] => await engine.DiscoverPageLinks(link, token),
            ["crawljob-queue", var route, var path] => await engine.QueueCrawlImport(Path.GetFullPath(path), route, token),
            ["crawljob-queue", var route, var path, var selection] =>
                await engine.QueueCrawlImport(Path.GetFullPath(path), route, ParseOptions<CrawlImportSelection>(selection), token),
            ["crawljob-preview", var path] => await engine.PreviewCrawlImport(Path.GetFullPath(path), token),
            ["crawljob-preview", var path, var selection] =>
                await engine.PreviewCrawlImport(Path.GetFullPath(path), ParseOptions<CrawlImportSelection>(selection), token),
            _ => await Dispatch2(engine, args, token)
        };

    private static async Task<object?> Dispatch2(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["media-resume",var id] => engine.MediaResume(id),
            ["media-resume",var id,var ms] when int.TryParse(ms,out int value) => engine.MediaResume(id,value),
            ["media-queue"] => engine.MediaQueue(),
            ["media-match",var id] => engine.FindMediaTracks(id,new()),
            ["media-match",var id,var data] => engine.FindMediaTracks(id,ParseOptions<MediaCriteria>(data)),
            ["media-frame",var data] => engine.MediaAt(ParseOptions<MediaPosition>(data)),
            ["media-export",var id,var folder,"confirm"] => await engine.ExportMedia(id,new(folder,true),token),
            ["task-sidecar", var id] => engine.MediaSidecars(id),
            ["task-sidecar", var id, var kind, "file", var sidecar] => engine.UpdateMediaSidecar(id, new(kind, Path: sidecar)),
            ["task-sidecar", var id, var kind, "from-task", var task] => engine.UpdateMediaSidecar(id, new(kind, SourceId: task)),
            ["task-sidecar", var id, var kind, "clear"] => engine.UpdateMediaSidecar(id, new(kind, Clear: true)),
            ["task-sidecar", var id, var kind, "automatic"] => engine.UpdateMediaSidecar(id, new(kind, Automatic: true)),
            ["hls-run", var id, var runId] => engine.HlsRun(id, runId),
            [var hls, var route, var url, .. var hlsOptions] when hls is "hls-preview" or "hls-queue" =>
                await RunHls(engine, route, url, hls == "hls-queue", hlsOptions, token),
            ["dash-preview" or "dash-queue", var route, var url, .. var options] =>
                await RunDash(engine, route, url, args[0] == "dash-queue", options, token),
            ["check-file", var link] => await engine.CheckFileLink(link, null, token),
            ["check-file", var link, var account] => await engine.CheckFileLink(link, account, token),
            ["juicity-proxy", var id, "off"] => engine.SetJuicityProxyPassword(id, null),
            ["juicity-proxy", var id, var file] => engine.SetJuicityProxyPassword(id, await ReadProfilePassword(file, token)),
            ["juicity-underlay", var id] => engine.SetJuicityUnderlay(id),
            ["juicity-underlay", var id, var option] => engine.SetJuicityUnderlay(id, option),
            ["warp-register", "--accept-terms"] => await engine.RegisterWarp(token),
            ["psiphon-add"] => engine.AddPublicPsiphon("auto"),
            ["psiphon-add", var country] => engine.AddPublicPsiphon(country),
            ["chain-add", var main, var entry, var exit] => engine.AddChain(main, entry, exit),
            ["chain-add", var main, var entry, var exit, "--disabled"] => engine.AddChain(main, entry, exit, enabled: false),
            ["profile-lists"] => engine.ProfileLists(),
            ["profile-lists", var listId] => engine.ProfileListDetails(listId),
            ["profile-list-run", var listId, var runId] => engine.ProfileListRunReceipt(listId, runId),
            ["profile-list-preview", var id] => await engine.PreviewProfileList(new(Id: id), token),
            ["profile-list-preview-json", var input] => await engine.PreviewProfileList(ParseOptions<ProfileListPreviewInput>(input), token),
            ["profile-list-select", var input] => await engine.ImportProfileListSelection(ParseOptions<ProfileListSelection>(input), token),
            ["profile-list-file-preview", var file] => await engine.PreviewProfileList(new(Path: file), token),
            ["profile-list-file", var file] => await engine.AddProfileList(file, null, token),
            ["profile-list-file", var file, var sha] => await engine.AddProfileList(file, null, token, expectedSha256: sha),
            ["profile-list-file", var file, "--revision", var revision] => await engine.AddProfileList(file, null, token, expectedRevision: revision),
            ["profile-list-file", var file, var sha, "--revision", var revision] =>
                await engine.AddProfileList(file, null, token, expectedSha256: sha, expectedRevision: revision),
            ["profile-list-url", var address, var route] => await engine.AddProfileList(address, route, token),
            ["profile-list-url", var address, var route, var label] => await engine.AddProfileList(address, route, token, label),
            ["profile-list-update", var listId] => await engine.UpdateProfileList(listId, token),
            ["profile-list-update", var listId, var sha] => await engine.UpdateProfileList(listId, token, sha),
            ["profile-list-update", var listId, "--revision", var revision] => await engine.UpdateProfileList(listId, token, expectedRevision: revision),
            ["profile-list-update", var listId, var sha, "--revision", var revision] => await engine.UpdateProfileList(listId, token, sha, revision),
            ["profile-list-check", var listId] => await engine.CheckProfileListTorrents(listId, token),
            ["route-retry", var mode, var maximum, var countries] => ConfigureRouteRetry(engine, mode, maximum, countries),
            ["launcher-layers", var basis, var warp, var psiphon, "warp-first" or "psiphon-first", .. var options]
                when options is [] or ["--download-pool"] =>
                engine.ApplyLauncherLayers(new(basis, warp == "none" ? "" : warp, psiphon == "none" ? "" : psiphon,
                    args[4] == "warp-first"), requireHostFilter: true, downloadPool: options.Length != 0),
            ["tasks"] => engine.ListTasks(),
            ["tasks", var taskStatus] => engine.ListTasks(taskStatus),
            ["task", var taskId] => engine.TaskDetails(taskId),
            ["tv-record-schedule", var request] => engine.ScheduleReviewedBroadcast(ParseOptions<BroadcastScheduleRequest>(request)),
            ["tv-rule-save",var ruleChange] => engine.SaveReviewedBroadcastRule(ParseOptions<TvRuleChange>(ruleChange)),
            ["tv-rule-state",var ruleState] => engine.ChangeReviewedBroadcastRule(ParseOptions<TvRuleStateChange>(ruleState)),
            ["tv-reminder-save",var reminderChange] => TvLibrary.SaveReminder(ParseOptions<TvReminderChange>(reminderChange)),
            ["tv-reminder-remove",var reminderRemoval] => TvLibrary.RemoveReminder(ParseOptions<TvReminderRemoval>(reminderRemoval)),
            ["tv-preferences-save",var preferencesChange] => TvLibrary.ApplyPreferences(ParseOptions<TvPreferencesChange>(preferencesChange)),
            ["tv-guide-save",var guideChange] => TvLibrary.SaveGuideMap(ParseOptions<TvGuideMapChange>(guideChange)),
            ["tv-guide-compare",var guideComparison] => await Task.Run(()=>TvLibrary.CompareGuides(ParseOptions<TvGuideCompareRequest>(guideComparison),token),token),
            ["tv-guide-conflict-review",var guideConflictReview] => TvLibrary.PreviewGuideConflict(ParseOptions<TvGuideConflictRequest>(guideConflictReview)),
            ["tv-guide-fallbacks",var guideSource,var guideStation] => TvLibrary.GuideFallbacks(guideSource,guideStation),
            ["tv-guide-fallback-review",var guideFallbackReview] => TvLibrary.PreviewGuideFallbacks(ParseOptions<TvGuideFallbackChange>(guideFallbackReview)),
            ["tv-guide-fallback-save",var guideFallbackSave] => TvLibrary.SaveGuideFallbacks(ParseOptions<TvGuideFallbackChange>(guideFallbackSave)),
            ["tv-guide-conflict-save",var guideConflictSave] => TvLibrary.SaveGuideConflict(ParseOptions<TvGuideConflictRequest>(guideConflictSave)),
            ["tv-event-alternatives",var eventReference] => TvLibrary.EventAlternatives(ParseOptions<TvEventReference>(eventReference),token),
            ["tv-event-groups"] => TvLibrary.SavedEventGroups(),
            ["tv-event-group-review",var eventReview] => TvLibrary.PreviewEventGroup(ParseOptions<TvEventGroupChange>(eventReview)),
            ["tv-event-group-save",var eventChange] => TvLibrary.SaveEventGroup(ParseOptions<TvEventGroupChange>(eventChange)),
            ["tv-event-group-remove",var eventRemove] => TvLibrary.RemoveEventGroup(ParseOptions<TvEventGroupRemoval>(eventRemove)),
            ["tv-source-policy-save",var sourceChange] => engine.ChangeReviewedBroadcastSource(ParseOptions<TvSourcePolicyChange>(sourceChange)),
            ["tv-reception",var sourceReception,var stationReception] => TvLibrary.Reception(sourceReception,stationReception),
            ["tv-reception-save",var receptionChange] => TvLibrary.SaveReception(ParseOptions<TvReceptionChange>(receptionChange)),
            ["tv-capacity-save",var capacityChange] => engine.ChangeBroadcastCapacity(ParseOptions<BroadcastCapacityChange>(capacityChange)),
            ["tv-source-refresh-review",var refreshReview] => engine.PreviewBroadcastRefresh(ParseOptions<TvSourceRefreshRequest>(refreshReview)),
            ["tv-source-refresh",var refreshRequest] => await engine.RefreshReviewedBroadcast(ParseOptions<TvSourceRefreshRequest>(refreshRequest),token),
            ["tv-signal-review",var signalReview] => engine.PreviewBroadcastSignal(ParseOptions<TvSignalRequest>(signalReview)),
            ["tv-signal-check",var signalRequest] => await engine.CheckBroadcastSignal(ParseOptions<TvSignalRequest>(signalRequest),token),
            ["tv-sources-refresh-review",var batchSourceReview] => engine.PreviewBroadcastBatch(ParseOptions<TvSourceBatchRequest>(batchSourceReview),token),
            ["tv-sources-refresh",var batchSourceRequest] => await engine.RefreshReviewedBroadcastBatch(ParseOptions<TvSourceBatchRequest>(batchSourceRequest),token),
            ["tv-import-save",var importRequest] => await Task.Run(()=>TvLibrary.ApplyReviewedLocalImport(ParseOptions<TvImportChange>(importRequest),token),token),
            ["tv-hdhomerun-review",var hdhrReview] => TvLibrary.PreviewHdHomeRun(ParseOptions<HdHomeRunLineupRequest>(hdhrReview),token),
            ["tv-hdhomerun-import",var hdhrImport] => TvLibrary.ImportHdHomeRun(ParseOptions<HdHomeRunLineupRequest>(hdhrImport),token),
            ["tv-repository-browse",var repositoryBrowse] => await engine.BrowseTvRepository(ParseOptions<TvRepositoryRequest>(repositoryBrowse),token),
            ["tv-repository-preview",var repositoryPreview] => await engine.PreviewTvRepositoryImport(ParseOptions<TvRepositoryPreviewRequest>(repositoryPreview),token),
            ["tv-repository-import",var repositoryImport] => await engine.ApplyTvRepositoryImport(ParseOptions<TvRepositoryImportRequest>(repositoryImport),token),
            ["tv-favorite-save",var favoriteChange] => TvLibrary.SaveFavorite(ParseOptions<TvFavoriteChange>(favoriteChange)),
            ["tv-record-stop", var recordingId, var revision] => engine.StopReviewedBroadcast(recordingId,revision),
            ["tv-record-time-save",var timeChange] => engine.ApplyReviewedRecordingTime(ParseOptions<BroadcastTimeChange>(timeChange)),
            ["tv-record-continue",var continueRequest] => engine.ContinueReviewedBroadcast(ParseOptions<BroadcastContinuationRequest>(continueRequest)),
            ["tv-record-partial-save", var partialId, var partialRevision] => engine.SaveBroadcastPartial(partialId,partialRevision),
            ["media-playlist-save", var playlistChange] => engine.SaveMediaPlaylist(ParseOptions<MediaPlaylistChange>(playlistChange)),
            ["media-chapters",var chaptersId] => await engine.InspectMediaChapters(chaptersId,token),
            ["media-artwork-info",var artworkId] => Engine.SavedMediaArtwork(artworkId,token),
            ["document-metadata",var documentId] => engine.ReadDocumentInfo(documentId,token),
            ["media-bookmarks",var bookmarksId] => engine.MediaBookmarks(bookmarksId),
            ["media-bookmark-save",var bookmarkChange] => engine.SaveMediaBookmark(ParseOptions<MediaBookmarkChange>(bookmarkChange)),
            ["windows-media-mode"] => Engine.WindowsMediaPreferences(),
            ["windows-media-mode-save",var windowsMediaChange] => engine.ChangeWindowsMediaPreferences(ParseOptions<WindowsMediaModeChange>(windowsMediaChange)),
            ["media-playback-options"] => Engine.MediaPlaybackPreferences(),
            ["media-playback-options-save",var playbackOptionsChange] => Engine.ChangeMediaPlaybackPreferences(ParseOptions<MediaPlaybackOptionsChange>(playbackOptionsChange)),
            ["media-audio-effects",var effectsContext] => Engine.MediaAudioPreferences(effectsContext),
            ["media-audio-effects-save",var effectsChange] => Engine.ChangeMediaAudioPreferences(ParseOptions<MediaAudioEffectsChange>(effectsChange)),
            _ => await Dispatch3(engine, args, token)
        };

    private static async Task<object?> Dispatch3(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["theater-metadata-save",var metadataChange] => engine.UpdateTheaterMetadata(ParseOptions<TheaterMetadataChange>(metadataChange)),
            ["theater-artwork-save",var artworkChange] => Engine.UpdateTheaterArtwork(ParseOptions<TheaterArtworkChange>(artworkChange)),
            ["desktop-media-open",var desktopMedia] => engine.SubmitDesktopMedia(ParseOptions<DesktopMediaRequest>(desktopMedia)),
            ["desktop-broadcast-open",var desktopBroadcast] => engine.SubmitDesktopBroadcast(ParseOptions<DesktopBroadcastRequest>(desktopBroadcast)),
            ["watch-title-save",var watchTitle] => engine.SaveWatchTitle(ParseOptions<WatchTitleChange>(watchTitle)),
            ["watch-title-remove",var watchRemoval] => engine.RemoveWatchTitle(ParseOptions<WatchTitleRemoval>(watchRemoval)),
            ["media-playlist-remove", var playlistRemoval] => engine.RemoveMediaPlaylist(ParseOptions<MediaPlaylistRemoval>(playlistRemoval)),
            ["theater-browse", var theaterName] => await engine.BrowseTheater(theaterName,null,token),
            ["theater-browse", var theaterName, var theaterRoute] => await engine.BrowseTheater(theaterName,theaterRoute,token),
            ["theater-catalog",var catalogRequest] => await engine.BrowseCinemaCatalog(ParseOptions<CinemaCatalogRequest>(catalogRequest),token),
            ["theater-catalog-action-review",var catalogActionReview] => engine.PreviewCinemaCatalogAction(ParseOptions<CinemaCatalogAction>(catalogActionReview)),
            ["theater-catalog-action",var catalogAction] => await engine.ApplyCinemaCatalogAction(ParseOptions<CinemaCatalogAction>(catalogAction),token),
            ["owntone-browse",var ownToneBrowse] => await engine.BrowseOwnTone(ParseOptions<OwnToneBrowseRequest>(ownToneBrowse),token),
            ["owntone-control",var ownToneControl] => await engine.ControlOwnTone(ParseOptions<OwnToneControlRequest>(ownToneControl),token),
            ["subsonic-browse",var subsonicBrowse] => await engine.BrowseSubsonic(ParseOptions<SubsonicBrowseRequest>(subsonicBrowse),token),
            ["subsonic-control",var subsonicControl] => await engine.ControlSubsonic(ParseOptions<SubsonicActionRequest>(subsonicControl),token),
            ["subsonic-artwork",var subsonicArtwork] => await engine.SubsonicArtwork(ParseOptions<SubsonicArtworkRequest>(subsonicArtwork),token),
            ["subsonic-lyrics",var subsonicLyrics] => await engine.ReadSubsonicLyrics(ParseOptions<SubsonicLyricsRequest>(subsonicLyrics),token),
            ["subsonic-download",var subsonicDownload] => engine.StartSubsonicDownload(ParseOptions<SubsonicDownloadRequest>(subsonicDownload)),
            ["subsonic-download-status"] => engine.SubsonicDownloadCurrent(),
            ["subsonic-download-stop",var subsonicStop] => engine.StopSubsonicDownload(ParseOptions<SubsonicDownloadStop>(subsonicStop)),
            ["dlna-library-review",var dlnaLibraryReview] => engine.PreviewDlnaLibrary(ParseOptions<DlnaLibraryRequest>(dlnaLibraryReview)),
            ["dlna-library-start",var dlnaLibraryStart] => await engine.StartDlnaLibrary(ParseOptions<DlnaLibraryRequest>(dlnaLibraryStart),token),
            ["dlna-library-status"] => engine.DlnaLibraryState(),
            ["dlna-library-catalog"] => engine.DlnaLibraryCatalogCurrent(),
            ["dlna-library-change-review",var dlnaChangeReview] => engine.PreviewDlnaLibraryChange(ParseOptions<DlnaLibraryChangeRequest>(dlnaChangeReview)),
            ["dlna-library-change",var dlnaChange] => await engine.ApplyDlnaLibraryChange(ParseOptions<DlnaLibraryChangeRequest>(dlnaChange),token),
            ["dlna-library-stop",var dlnaLibraryStop] => await engine.StopDlnaLibrary(ParseOptions<DlnaLibraryStop>(dlnaLibraryStop),token),
            ["daap-library-review",var daapLibraryReview] => engine.PreviewDaapLibrary(ParseOptions<DaapLibraryRequest>(daapLibraryReview)),
            ["daap-library-start",var daapLibraryStart] => await engine.StartDaapLibrary(ParseOptions<DaapLibraryRequest>(daapLibraryStart),token),
            ["daap-library-status"] => engine.DaapLibraryCurrent(),
            ["daap-library-catalog"] => engine.DaapLibraryCatalogCurrent(),
            ["daap-library-change-review",var daapChangeReview] => engine.PreviewDaapLibraryChange(ParseOptions<DaapLibraryChangeRequest>(daapChangeReview)),
            ["daap-library-change",var daapChange] => await engine.ApplyDaapLibraryChange(ParseOptions<DaapLibraryChangeRequest>(daapChange),token),
            ["daap-library-playlist-review",var daapPlaylistReview] => engine.PreviewDaapPlaylist(ParseOptions<DaapPlaylistRequest>(daapPlaylistReview)),
            ["daap-library-playlist-apply",var daapPlaylistApply] => await engine.ApplyDaapPlaylist(ParseOptions<DaapPlaylistRequest>(daapPlaylistApply),token),
            ["daap-library-credentials",var daapSecret] => engine.DaapLibraryCredentials(ParseOptions<DaapLibraryCredentialRequest>(daapSecret)),
            ["daap-library-stop",var daapLibraryStop] => await engine.StopDaapLibrary(ParseOptions<DaapLibraryStop>(daapLibraryStop),token),
            ["mpd-library-queue"] => engine.MpdLibraryQueueCurrent(),
            ["mpd-library-action-review",var mpdReview] => engine.PreviewMpdQueueAction(ParseOptions<MpdQueueAction>(mpdReview)),
            ["mpd-library-action",var mpdAction] => engine.ApplyMpdQueueAction(ParseOptions<MpdQueueAction>(mpdAction)),
            ["slim-library-queue"] => engine.SlimLibraryQueueCurrent(),
            ["slim-library-action",var slimAction] => await engine.ApplySlimLibraryAction(ParseOptions<SlimLibraryAction>(slimAction),token),
            ["dlna-client-review",var dlnaClientReview] => await engine.ReviewDlnaClient(ParseOptions<DlnaClientReview>(dlnaClientReview),token),
            ["dlna-client-libraries"] => engine.DlnaSavedLibraries(),
            ["dlna-client-search",var dlnaClientSearch] => await engine.SearchDlnaLibraries(ParseOptions<DlnaSearchRequest>(dlnaClientSearch),token),
            ["home-media-search",var homeMediaSearch] => await engine.SearchHomeMedia(ParseOptions<HomeMediaSearchRequest>(homeMediaSearch),token),
            ["dlna-client-save",var dlnaClientSave] => engine.SaveDlnaLibrary(ParseOptions<DlnaSaveLibrary>(dlnaClientSave)),
            ["dlna-client-open",var dlnaClientOpen] => await engine.OpenDlnaLibrary(ParseOptions<DlnaOpenLibrary>(dlnaClientOpen),token),
            ["dlna-client-forget",var dlnaClientForget] => engine.ForgetDlnaLibrary(ParseOptions<DlnaOpenLibrary>(dlnaClientForget)),
            ["dlna-client-select",var dlnaClientSelect] => await engine.SelectDlnaClient(ParseOptions<DlnaClientSelect>(dlnaClientSelect),token),
            ["dlna-client-browse",var dlnaClientBrowse] => await engine.BrowseDlnaClient(ParseOptions<DlnaClientBrowse>(dlnaClientBrowse),token),
            ["dlna-client-version",var dlnaClientVersion] => await engine.CheckDlnaClientVersion(ParseOptions<DlnaClientVersionRequest>(dlnaClientVersion),token),
            ["dlna-client-download",var dlnaClientDownload] => engine.StartDlnaClientDownload(ParseOptions<DlnaClientDownload>(dlnaClientDownload)),
            ["dlna-client-play",var dlnaClientPlay] => engine.SubmitDlnaClientPlay(ParseOptions<DlnaClientPlay>(dlnaClientPlay)),
            ["dlna-client-artwork",var dlnaClientArtwork] => await engine.ExportDlnaClientArtwork(ParseOptions<DlnaClientArtworkRequest>(dlnaClientArtwork),token),
            ["dlna-client-status"] => engine.DlnaClientCurrent(),
            ["dlna-client-stop",var dlnaClientStop] => engine.StopDlnaClientDownload(ParseOptions<PrivateMediaDownloadStop>(dlnaClientStop)),
            ["ipa-inspect",var ipaInspect] => await engine.InspectIpa(ParseOptions<IpaInspectRequest>(ipaInspect),token),
            ["ipa-download",var ipaDownload] => engine.QueueIpa(ParseOptions<IpaDownloadRequest>(ipaDownload)),
            ["ipa-export",var ipaExport] => await engine.ExportIpa(ParseOptions<IpaExportRequest>(ipaExport),token),
            ["apple-usb-list",var appleUsbList] => await engine.AppleUsbList(ParseOptions<AppleUsbListRequest>(appleUsbList),token),
            ["apple-usb-info",var appleUsbInfo] => await engine.AppleUsbInfo(ParseOptions<AppleUsbRequest>(appleUsbInfo),token),
            ["apple-usb-apps",var appleUsbApps] => await engine.AppleUsbApplications(ParseOptions<AppleUsbRequest>(appleUsbApps),token),
            ["apple-usb-archives",var appleUsbArchives] => await engine.AppleUsbArchives(ParseOptions<AppleUsbRequest>(appleUsbArchives),token),
            ["apple-usb-app-action-review",var appleAppReview] => await engine.PreviewAppleAppAction(ParseOptions<AppleUsbAppActionRequest>(appleAppReview),token),
            ["apple-usb-app-action",var appleAppAction] => engine.StartAppleAppAction(ParseOptions<AppleUsbAppActionRequest>(appleAppAction)),
            ["apple-usb-files",var appleUsbFiles] => await engine.AppleUsbFiles(ParseOptions<AppleAfcBrowseRequest>(appleUsbFiles),token),
            ["apple-usb-download",var appleUsbDownload] => engine.StartAppleUsbDownload(ParseOptions<AppleAfcDownloadRequest>(appleUsbDownload)),
            ["apple-usb-upload-review",var appleUsbUploadReview] => await engine.PreviewAppleUpload(ParseOptions<AppleAfcUploadRequest>(appleUsbUploadReview),token),
            ["apple-usb-upload",var appleUsbUpload] => await engine.StartAppleUpload(ParseOptions<AppleAfcUploadRequest>(appleUsbUpload),token),
            ["apple-usb-edit-review",var appleUsbEditReview] => await engine.PreviewAppleEdit(ParseOptions<AppleAfcEditRequest>(appleUsbEditReview),token),
            ["apple-usb-edit",var appleUsbEdit] => await engine.ApplyAppleEdit(ParseOptions<AppleAfcEditRequest>(appleUsbEdit),token),
            ["apple-usb-tree-review",var appleUsbTreeReview] => await engine.PreviewAppleTree(ParseOptions<AppleAfcTreeRequest>(appleUsbTreeReview),token),
            ["apple-usb-tree",var appleUsbTree] => await engine.StartAppleTree(ParseOptions<AppleAfcTreeRequest>(appleUsbTree),token),
            ["apple-usb-history"] => engine.AppleAfcHistory(),
            ["apple-usb-install",var appleUsbInstall] => engine.StartAppleIpaInstall(ParseOptions<AppleIpaInstallRequest>(appleUsbInstall)),
            ["apple-usb-status"] => engine.AppleUsbCurrent(),
            ["apple-usb-stop",var appleUsbStop] => engine.StopAppleUsbTransfer(ParseOptions<PrivateMediaDownloadStop>(appleUsbStop)),
            ["apple-mirror-tools"] => engine.AppleMirrorTools(),
            ["apple-mirror-tools",var appleMirrorLibrary] => engine.AppleMirrorTools(appleMirrorLibrary),
            ["apple-mirror-start",var appleMirrorStart] => engine.SubmitAppleMirror(ParseOptions<AppleMirrorRequest>(appleMirrorStart)),
            ["apple-mirror-status"] => engine.AppleMirrorCurrent(),
            ["apple-mirror-stop",var appleMirrorStop] => engine.StopAppleMirror(ParseOptions<AppleUsbListRequest>(appleMirrorStop)),
            ["automation-browse",var automationBrowse] => await engine.BrowseAutomation(ParseOptions<ArrBrowseRequest>(automationBrowse),token),
            ["automation-search-review",var automationReview] => engine.PreviewAutomationSearch(ParseOptions<ArrSearchRequest>(automationReview)),
            ["automation-search",var automationSearch] => await engine.StartAutomationSearch(ParseOptions<ArrSearchRequest>(automationSearch),token),
            ["prowlarr-import-review",var prowlarrReview] => engine.PreviewProwlarrImport(ParseOptions<ProwlarrImportRequest>(prowlarrReview)),
            ["prowlarr-import",var prowlarrImport] => engine.ApplyProwlarrImport(ParseOptions<ProwlarrImportRequest>(prowlarrImport)),
            ["theater-preview", var theaterRequest] => engine.PreviewTheaterPlayback(ParseOptions<TheaterPlaybackRequest>(theaterRequest)),
            ["theater-media-inspect",var localMedia] => await engine.InspectTheaterMedia(localMedia,token),
            ["library-file-properties",var propertiesRequest] => await engine.InspectLibraryFile(ParseOptions<LibraryFilePropertyRequest>(propertiesRequest),token),
            ["podcasts"] => engine.PodcastSubscriptions(),
            ["podcast-episodes",var podcastFeedId] => engine.PodcastEpisodes(podcastFeedId),
            ["podcast-review",var podcastReview] => engine.PreviewPodcastSubscription(ParseOptions<PodcastSubscriptionChange>(podcastReview)),
            ["podcast-save",var podcastSave] => engine.SavePodcastSubscription(ParseOptions<PodcastSubscriptionChange>(podcastSave)),
            ["podcast-refresh",var podcastRefresh] => await engine.RefreshPodcast(ParseOptions<PodcastRefreshRequest>(podcastRefresh),token),
            ["podcast-remove",var podcastRemove] => engine.RemovePodcastSubscription(ParseOptions<PodcastRefreshRequest>(podcastRemove)),
            ["podcast-import-review",var podcastImportReview] => engine.PreviewPodcastImport(ParseOptions<PodcastImportRequest>(podcastImportReview)),
            ["podcast-import",var podcastImport] => engine.ApplyPodcastImport(ParseOptions<PodcastImportRequest>(podcastImport)),
            ["podcast-download-review",var podcastDownloadReview] => engine.PreviewPodcastDownload(ParseOptions<PodcastDownloadRequest>(podcastDownloadReview)),
            ["podcast-download",var podcastDownload] => await engine.QueuePodcastDownload(ParseOptions<PodcastDownloadRequest>(podcastDownload),token),
            ["theater-send", var confirmedTheater] => await engine.SendReviewedTheater(ParseOptions<TheaterPlaybackRequest>(confirmedTheater),token),
            ["theater-preparations"] => engine.TheaterPreparations(),
            ["theater-preparation-cancel",var preparationRequest] => await engine.CancelTheaterPreparation(ParseOptions<TheaterPreparationCancel>(preparationRequest)),
            ["theater-server-play-review",var serverReview] => engine.PreviewTheaterLibraryPlay(ParseOptions<TheaterLibraryPlayRequest>(serverReview)),
            ["theater-server-play",var serverPlay] => engine.SubmitTheaterLibraryPlay(ParseOptions<TheaterLibraryPlayRequest>(serverPlay)),
            _ => await Dispatch4(engine, args, token)
        };

    private static async Task<object?> Dispatch4(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["cast-certificate-review",var castAddress,"--confirm"] => await engine.ReviewCastCertificate(castAddress,token),
            ["cast-certificate-review",var boundCast] => await engine.ReviewBoundCastCertificate(ParseOptions<BoundCastCertificateRequest>(boundCast),token),
            ["theater-device-review",var theaterDevice] => await engine.ReviewDiscoveredTheater(ParseOptions<DiscoveredTheaterRequest>(theaterDevice),token),
            ["airplay-sap-review",var sapReview] => engine.PreviewAirPlaySap(ParseOptions<AirPlaySapRequest>(sapReview)),
            ["airplay-sap-configure",var sapConfigure] => engine.ConfigureAirPlaySap(ParseOptions<AirPlaySapRequest>(sapConfigure)),
            ["airplay-remote-review",var airPlayRemoteReview] => engine.PreviewAirPlayRemote(ParseOptions<AirPlayRemoteRequest>(airPlayRemoteReview)),
            ["airplay-remote-command",var airPlayRemoteCommand] => await engine.CommandAirPlayRemote(ParseOptions<AirPlayRemoteRequest>(airPlayRemoteCommand),token),
            ["airplay-pairing-review",var airplayService] => engine.PreviewAirPlayPairing(airplayService),
            ["airplay-pairing-begin",var airplayBegin] => await engine.BeginAirPlayPairing(ParseOptions<AirPlayPairingBegin>(airplayBegin),token),
            ["airplay-pairing-finish",var airplayFinish] => await CompleteAirPlayPairing(engine,airplayFinish,token),
            ["airplay-pairing-cancel",var airplayCancel] => engine.CancelAirPlayPairing(ParseOptions<AirPlayPairingCancel>(airplayCancel)),
            ["airplay-pairing-forget",var airplayForget] => engine.ForgetAirPlayPairing(ParseOptions<AirPlayPairingForget>(airplayForget)),
            ["airplay-group-review",var airPlayGroupReview] => engine.PreviewAirPlayGroup(ParseOptions<AirPlayGroupRequest>(airPlayGroupReview)),
            ["airplay-group-start",var airPlayGroupStart] => await engine.StartAirPlayGroup(ParseOptions<AirPlayGroupRequest>(airPlayGroupStart),token),
            ["airplay-groups"] => engine.AirPlayGroups(),
            ["airplay-group-command",var airPlayGroupCommand] => await engine.CommandAirPlayGroup(ParseOptions<AirPlayGroupCommand>(airPlayGroupCommand),token),
            ["theater-relays"] => engine.TheaterRelays(),
            ["nearby-peer",var nearbyPeer] => await engine.ReviewNearbyPeer(ParseOptions<LocalSendPeerRequest>(nearbyPeer),token),
            ["nearby-peers"] => engine.NearbyPeers(),
            ["nearby-peer-review",var nearbyPeerReview] => engine.PreviewNearbyPeerChange(ParseOptions<LocalSendPeerChange>(nearbyPeerReview)),
            ["nearby-peer-save",var nearbyPeerSave] => engine.SaveNearbyPeer(ParseOptions<LocalSendPeerChange>(nearbyPeerSave)),
            ["nearby-peer-remove",var nearbyPeerRemove] => engine.RemoveNearbyPeer(ParseOptions<LocalSendPeerRemove>(nearbyPeerRemove)),
            ["nearby-discover",var discovery] => await engine.DiscoverNearby(ParseOptions<LocalSendDiscoveryRequest>(discovery),token),
            ["nearby-send-review",var nearbyReview] => engine.PreviewNearbySend(ParseOptions<LocalSendRequest>(nearbyReview)),
            ["nearby-send",var nearbySend] => await engine.SendNearby(ParseOptions<LocalSendRequest>(nearbySend),token),
            ["nearby-status"] => engine.NearbyStatus(),
            ["nearby-history"] => engine.NearbyHistory(),
            ["windows-share-review",var shareReview] => engine.PreviewWindowsShare(ParseOptions<WindowsShareRequest>(shareReview)),
            ["windows-share-open",var shareRequest] => engine.SubmitWindowsShare(ParseOptions<WindowsShareRequest>(shareRequest)),
            ["nearby-stop",var nearbyStop] => engine.StopNearbySend(ParseOptions<LocalSendStop>(nearbyStop)),
            ["nearby-receive-review",var nearbyReceiveReview] => engine.PreviewNearbyReceive(ParseOptions<LocalSendReceiveRequest>(nearbyReceiveReview)),
            ["nearby-receive-start",var nearbyReceiveStart] => await engine.StartNearbyReceive(ParseOptions<LocalSendReceiveRequest>(nearbyReceiveStart),token),
            ["nearby-receive-status"] => engine.NearbyReceiveStatus(),
            ["nearby-receive-approve",var nearbyReceiveApproval] => engine.ApproveNearbyReceive(ParseOptions<LocalSendReceiveApproval>(nearbyReceiveApproval)),
            ["nearby-receive-stop",var nearbyReceiveStop] => await engine.StopNearbyReceive(ParseOptions<LocalSendStop>(nearbyReceiveStop),token),
            ["quick-share-discover",var quickDiscover] => await engine.DiscoverQuickShare(ParseOptions<QuickShareDiscoveryRequest>(quickDiscover),token),
            ["quick-share-direct-adapters"] => Engine.QuickShareDirectAdapters(),
            ["quick-share-direct-owner-adapters"] => Engine.QuickShareDirectOwnerAdapters(),
            ["quick-share-review",var quickReview] => engine.PreviewQuickShare(ParseOptions<QuickShareRequest>(quickReview)),
            ["quick-share-start",var quickStart] => engine.StartQuickShare(ParseOptions<QuickShareRequest>(quickStart)),
            ["quick-share-status"] => engine.QuickShareCurrent(),
            ["quick-share-code",var quickCode] => engine.ConfirmQuickShareCode(ParseOptions<QuickShareCode>(quickCode)),
            ["quick-share-stop",var quickStop] => engine.StopQuickShare(ParseOptions<QuickShareStop>(quickStop)),
            ["quick-share-history"] => engine.QuickShareHistory(),
            ["quick-share-receive-review",var quickReceiveReview] => engine.PreviewQuickReceive(ParseOptions<QuickShareReceiveRequest>(quickReceiveReview)),
            ["quick-share-receive-start",var quickReceiveStart] => await engine.StartQuickReceive(ParseOptions<QuickShareReceiveRequest>(quickReceiveStart),token),
            ["quick-share-receive-status"] => engine.QuickReceiveCurrent(),
            ["quick-share-receive-approve",var quickReceiveApprove] => engine.ApproveQuickReceive(ParseOptions<QuickShareReceiveApproval>(quickReceiveApprove)),
            ["quick-share-receive-stop",var quickReceiveStop] => await engine.StopQuickReceive(ParseOptions<QuickShareStop>(quickReceiveStop),token),
            ["huawei-share-review",var huaweiReview] => engine.PreviewHuaweiShare(ParseOptions<HuaweiShareRequest>(huaweiReview)),
            ["huawei-share-start",var huaweiStart] => engine.StartHuaweiShare(ParseOptions<HuaweiShareRequest>(huaweiStart)),
            ["huawei-share-status"] => engine.HuaweiShareCurrent(),
            ["huawei-share-key",var huaweiKey] => engine.ConfirmHuaweiShareKey(ParseOptions<HuaweiShareKeyApproval>(huaweiKey)),
            ["huawei-share-stop",var huaweiStop] => engine.StopHuaweiShare(ParseOptions<LocalSendStop>(huaweiStop)),
            ["huawei-share-history"] => engine.HuaweiShareHistory(),
            ["huawei-receive-review",var huaweiReceiveReview] => engine.PreviewHuaweiReceive(ParseOptions<HuaweiReceiveRequest>(huaweiReceiveReview)),
            ["huawei-receive-start",var huaweiReceiveStart] => engine.StartHuaweiReceive(ParseOptions<HuaweiReceiveRequest>(huaweiReceiveStart)),
            ["huawei-receive-status"] => engine.HuaweiReceiveCurrent(),
            ["huawei-receive-approve",var huaweiReceiveApprove] => engine.ApproveHuaweiReceive(ParseOptions<HuaweiReceiveApproval>(huaweiReceiveApprove)),
            ["huawei-receive-stop",var huaweiReceiveStop] => engine.StopHuaweiReceive(ParseOptions<LocalSendStop>(huaweiReceiveStop)),
            ["xiaomi-qr-send-review",var xiaomiQrSendReview] => engine.PreviewXiaomiQrSend(ParseOptions<XiaomiQrSendRequest>(xiaomiQrSendReview)),
            ["xiaomi-qr-send-start",var xiaomiQrSendStart] => engine.StartXiaomiQrSend(ParseOptions<XiaomiQrSendRequest>(xiaomiQrSendStart)),
            ["xiaomi-qr-send-status"] => engine.XiaomiQrSendCurrent(),
            ["xiaomi-qr-send-stop",var xiaomiQrSendStop] => engine.StopXiaomiQrSend(ParseOptions<LocalSendStop>(xiaomiQrSendStop)),
            ["xiaomi-qr-review",var xiaomiQrReview] => engine.PreviewXiaomiQrReceive(ParseOptions<XiaomiQrReceiveRequest>(xiaomiQrReview)),
            ["xiaomi-qr-start",var xiaomiQrStart] => engine.StartXiaomiQrReceive(ParseOptions<XiaomiQrReceiveRequest>(xiaomiQrStart)),
            ["xiaomi-qr-status"] => engine.XiaomiQrCurrent(),
            ["xiaomi-qr-code",var xiaomiQrId] => engine.XiaomiQrPublicCode(xiaomiQrId),
            ["xiaomi-qr-approve",var xiaomiQrApprove] => engine.ApproveXiaomiQrReceive(ParseOptions<XiaomiQrApproval>(xiaomiQrApprove)),
            ["xiaomi-qr-stop",var xiaomiQrStop] => engine.StopXiaomiQrReceive(ParseOptions<LocalSendStop>(xiaomiQrStop)),
            ["xiaomi-qr-history"] => engine.XiaomiQrHistory(),
            ["xiaomi-lyra-identities"] => new { Send=engine.XiaomiLyraIdentityStatus(false),Receive=engine.XiaomiLyraIdentityStatus(true) },
            ["xiaomi-lyra-login-review",var xiaomiLoginReview] => engine.PreviewXiaomiLyraLogin(ParseOptions<XiaomiLyraLoginRequest>(xiaomiLoginReview)),
            ["xiaomi-lyra-login-start",var xiaomiLoginStart] => engine.StartXiaomiLyraLogin(ParseOptions<XiaomiLyraLoginRequest>(xiaomiLoginStart)),
            ["xiaomi-lyra-login-status"] => engine.XiaomiLyraLoginCurrent(),
            ["xiaomi-lyra-login-stop",var xiaomiLoginStop] => engine.StopXiaomiLyraLogin(ParseOptions<LocalSendStop>(xiaomiLoginStop)),
            ["xiaomi-lyra-import",var lyraImport] => engine.ImportXiaomiLyraIdentity(ParseOptions<XiaomiLyraIdentityImport>(lyraImport)),
            ["xiaomi-lyra-forget",var lyraForget] => engine.ForgetXiaomiLyraIdentity(ParseOptions<XiaomiLyraIdentityForget>(lyraForget)),
            ["xiaomi-lyra-send-review",var lyraSendReview] => engine.PreviewXiaomiLyraSend(ParseOptions<XiaomiLyraSendRequest>(lyraSendReview)),
            ["xiaomi-lyra-send-start",var lyraSendStart] => engine.StartXiaomiLyraSend(ParseOptions<XiaomiLyraSendRequest>(lyraSendStart)),
            ["xiaomi-lyra-receive-review",var lyraReceiveReview] => engine.PreviewXiaomiLyraReceive(ParseOptions<XiaomiLyraReceiveRequest>(lyraReceiveReview)),
            ["xiaomi-lyra-receive-start",var lyraReceiveStart] => engine.StartXiaomiLyraReceive(ParseOptions<XiaomiLyraReceiveRequest>(lyraReceiveStart)),
            ["xiaomi-lyra-status"] => engine.XiaomiLyraCurrent(),
            ["xiaomi-lyra-approve",var lyraApprove] => engine.ApproveXiaomiLyra(ParseOptions<XiaomiLyraApproval>(lyraApprove)),
            ["xiaomi-lyra-stop",var lyraStop] => engine.StopXiaomiLyra(ParseOptions<LocalSendStop>(lyraStop)),
            ["xiaomi-lyra-history"] => engine.XiaomiLyraHistory(),
            ["xiaomi-mirror-review",var xiaomiMirrorReview] => engine.PreviewXiaomiMirror(ParseOptions<XiaomiMirrorRequest>(xiaomiMirrorReview)),
            ["xiaomi-mirror-open",var xiaomiMirrorOpen] => engine.SubmitXiaomiMirror(ParseOptions<XiaomiMirrorRequest>(xiaomiMirrorOpen)),
            ["xiaomi-mirror-status"] => engine.XiaomiMirrorCurrent(),
            ["xiaomi-mirror-input",var xiaomiMirrorInput] => await engine.XiaomiMirrorInput(ParseOptions<XiaomiMirrorInputRequest>(xiaomiMirrorInput),token),
            ["xiaomi-mirror-stop",var xiaomiMirrorStop] => engine.StopXiaomiMirror(ParseOptions<LocalSendStop>(xiaomiMirrorStop)),
            ["xiaomi-clipboard-review",var clipboardReview] => engine.PreviewXiaomiClipboard(ParseOptions<XiaomiClipboardRequest>(clipboardReview)),
            ["xiaomi-clipboard-start",var clipboardStart] => engine.StartXiaomiClipboard(ParseOptions<XiaomiClipboardRequest>(clipboardStart)),
            ["xiaomi-clipboard-status"] => engine.XiaomiClipboardCurrent(),
            ["xiaomi-clipboard-approve",var clipboardApprove] => engine.ApproveXiaomiClipboard(ParseOptions<XiaomiClipboardDecision>(clipboardApprove)),
            ["xiaomi-clipboard-read",var clipboardRead] => engine.ReadXiaomiClipboard(ParseOptions<XiaomiClipboardReadRequest>(clipboardRead)),
            ["xiaomi-clipboard-stop",var clipboardStop] => engine.StopXiaomiClipboard(ParseOptions<LocalSendStop>(clipboardStop)),
            ["xiaomi-clipboard-history"] => engine.XiaomiClipboardHistory(),
            ["xiaomi-camera-review",var xiaomiCameraReview] => engine.PreviewXiaomiCamera(ParseOptions<XiaomiCameraRequest>(xiaomiCameraReview)),
            ["xiaomi-camera-inspect",var xiaomiCameraInspect] => await engine.InspectXiaomiCamera(ParseOptions<XiaomiCameraRequest>(xiaomiCameraInspect),token),
            ["xiaomi-camera-open",var xiaomiCameraOpen] => engine.SubmitXiaomiCamera(ParseOptions<XiaomiCameraRequest>(xiaomiCameraOpen)),
            ["xiaomi-camera-status"] => engine.XiaomiCameraCurrent(),
            ["xiaomi-camera-stop",var xiaomiCameraStop] => engine.StopXiaomiCamera(ParseOptions<LocalSendStop>(xiaomiCameraStop)),
            ["mta-bluetooth-review",var mtaBluetoothReview] => await engine.ReviewMtaBluetooth(ParseOptions<MtaBluetoothReviewRequest>(mtaBluetoothReview),token),
            ["mta-pairing-start",var mtaPairStart] => engine.StartMtaPairing(ParseOptions<MtaPairingRequest>(mtaPairStart)),
            ["mta-pairing-status"] => engine.MtaPairingCurrent(),
            _ => await Dispatch5(engine, args, token)
        };

    private static async Task<object?> Dispatch5(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["mta-pairing-stop",var mtaPairStop] => engine.StopMtaPairing(ParseOptions<LocalSendStop>(mtaPairStop)),
            ["mta-send-review",var mtaSendReview] => engine.PreviewMtaSend(ParseOptions<MtaSendRequest>(mtaSendReview)),
            ["mta-send-start",var mtaSendStart] => engine.StartMtaSend(ParseOptions<MtaSendRequest>(mtaSendStart)),
            ["mta-group-owner-adapters"] => Engine.MtaGroupOwnerAdapters(),
            ["mta-group-send-review",var mtaGroupSendReview] => engine.PreviewMtaGroupSend(ParseOptions<MtaGroupSendRequest>(mtaGroupSendReview)),
            ["mta-group-send-start",var mtaGroupSendStart] => engine.StartMtaGroupSend(ParseOptions<MtaGroupSendRequest>(mtaGroupSendStart)),
            ["mta-group-adapters"] => Engine.MtaGroupAdapters(),
            ["mta-group-review",var mtaGroupReview] => engine.PreviewMtaGroupReceive(ParseOptions<MtaGroupReceiveRequest>(mtaGroupReview)),
            ["mta-group-start",var mtaGroupStart] => engine.StartMtaGroupReceive(ParseOptions<MtaGroupReceiveRequest>(mtaGroupStart)),
            ["mta-receive-review",var mtaReceiveReview] => engine.PreviewMtaReceive(ParseOptions<MtaReceiveRequest>(mtaReceiveReview)),
            ["mta-receive-start",var mtaReceiveStart] => engine.StartMtaReceive(ParseOptions<MtaReceiveRequest>(mtaReceiveStart)),
            ["mta-status"] => engine.MtaShareCurrent(),
            ["mta-key",var mtaKey] => engine.ConfirmMtaKey(ParseOptions<MtaShareKeyApproval>(mtaKey)),
            ["mta-approve",var mtaApprove] => engine.ApproveMtaShare(ParseOptions<MtaShareApproval>(mtaApprove)),
            ["mta-stop",var mtaStop] => engine.StopMtaShare(ParseOptions<LocalSendStop>(mtaStop)),
            ["mta-history"] => engine.MtaShareHistory(),
            ["device-share-diagnostics"] => engine.DeviceShareDiagnostics(),
            ["device-link-adapters"] => Engine.DeviceLinkAdapters(),
            ["airdrop-radio"] => Engine.AirDropRadio(),
            ["airdrop-native-cards"] => Engine.NativeAwdlCards(),
            ["airdrop-monitor-cards"] => Engine.NativeAwdlMonitorCards(),
            ["airdrop-native-review",var nativeAwdlReview] => engine.PreviewNativeAwdl(ParseOptions<NativeAwdlRequest>(nativeAwdlReview)),
            ["airdrop-native-start",var nativeAwdlStart] => await engine.StartNativeAwdl(ParseOptions<NativeAwdlRequest>(nativeAwdlStart),token),
            ["airdrop-native-status"] => engine.NativeAwdlCurrent(),
            ["airdrop-native-stop",var nativeAwdlStop] => await engine.StopNativeAwdl(ParseOptions<NativeAwdlStop>(nativeAwdlStop),token),
            ["airdrop-setup"] => engine.AwdlSetup(),
            ["airdrop-setup-download",var awdlDownload] => engine.QueueAwdlInstaller(ParseOptions<AwdlSetupRequest>(awdlDownload)),
            ["airdrop-setup-verify",var awdlVerify] => await engine.VerifyAwdlInstaller(ParseOptions<AwdlSetupRequest>(awdlVerify),token),
            ["airdrop-wait-adapter",var awdlWait] => await engine.WaitAwdl(ParseOptions<AwdlWaitRequest>(awdlWait),token),
            ["airdrop-identity-status"] => engine.AirDropIdentityStatus(),
            ["airdrop-identity-import",var airDropIdentity] => engine.ImportAirDropIdentity(ParseOptions<AirDropIdentityImport>(airDropIdentity)),
            ["airdrop-identity-forget",var airDropIdentityForget] => engine.ForgetAirDropIdentity(ParseOptions<AirDropIdentityForget>(airDropIdentityForget)),
            ["airdrop-contacts"] => engine.AirDropContacts(),
            ["airdrop-contact-save",var airDropContact] => engine.SaveAirDropContact(ParseOptions<AirDropContactRequest>(airDropContact)),
            ["airdrop-contact-forget",var airDropContactForget] => engine.ForgetAirDropContact(ParseOptions<AirDropContactForget>(airDropContactForget)),
            ["airdrop-discover",var airDropDiscovery] => await engine.DiscoverAirDrop(ParseOptions<AirDropDiscoveryRequest>(airDropDiscovery),token),
            ["airdrop-peer",var airDropPeer] => await engine.InspectAirDropPeer(ParseOptions<AirDropPeerRequest>(airDropPeer),token),
            ["airdrop-review",var airDropReview] => engine.PreviewAirDrop(ParseOptions<AirDropSendRequest>(airDropReview)),
            ["airdrop-start",var airDropStart] => engine.StartAirDrop(ParseOptions<AirDropSendRequest>(airDropStart)),
            ["airdrop-status"] => engine.AirDropCurrent(),
            ["airdrop-stop",var airDropStop] => engine.StopAirDrop(ParseOptions<AirDropStop>(airDropStop)),
            ["airdrop-history"] => engine.AirDropHistory(),
            ["airdrop-receive-review",var airDropReceiveReview] => engine.PreviewAirDropReceive(ParseOptions<AirDropReceiveRequest>(airDropReceiveReview)),
            ["airdrop-receive-start",var airDropReceiveStart] => await engine.StartAirDropReceive(ParseOptions<AirDropReceiveRequest>(airDropReceiveStart),token),
            ["airdrop-receive-status"] => engine.AirDropReceiveCurrent(),
            ["airdrop-receive-approve",var airDropApprove] => engine.ApproveAirDropReceive(ParseOptions<AirDropReceiveApproval>(airDropApprove)),
            ["airdrop-receive-stop",var airDropReceiveStop] => await engine.StopAirDropReceive(ParseOptions<AirDropStop>(airDropReceiveStop),token),
            ["airplay-receive-review",var airPlayReceiveReview] => engine.PreviewAirPlayReceive(ParseOptions<AirPlayReceiveRequest>(airPlayReceiveReview)),
            ["airplay-receive-open",var airPlayReceiveOpen] => engine.SubmitAirPlayReceive(ParseOptions<AirPlayReceiveRequest>(airPlayReceiveOpen)),
            ["airplay-receive-status"] => engine.AirPlayReceiveCurrent(),
            ["airplay-receive-artwork-export",var artworkExport] => engine.ExportAirPlayArtwork(ParseOptions<AirPlayArtworkExport>(artworkExport)),
            ["airplay-mirror-send-review",var mirrorSendReview] => engine.PreviewAirPlayMirrorSend(ParseOptions<AirPlayMirrorSendRequest>(mirrorSendReview)),
            ["airplay-mirror-send-start",var mirrorSendStart] => await engine.StartAirPlayMirrorSend(ParseOptions<AirPlayMirrorSendRequest>(mirrorSendStart),token),
            ["airplay-mirror-send-status"] => engine.AirPlayMirrorSendCurrent(),
            ["airplay-mirror-send-stop",var mirrorSendStop] => engine.StopAirPlayMirrorSend(ParseOptions<AirPlayMirrorSendStop>(mirrorSendStop)),
            ["airplay-receive-approve",var airPlayReceiveApprove] => engine.ApproveAirPlayReceive(ParseOptions<AirPlayReceiveApproval>(airPlayReceiveApprove)),
            ["airplay-receive-stop",var airPlayReceiveStop] => await engine.StopAirPlayReceive(ParseOptions<AirPlayReceiveStop>(airPlayReceiveStop),token),
            ["airplay-relay-review",var airPlayRelayReview] => engine.PreviewAirPlayRelay(ParseOptions<AirPlayRelayRequest>(airPlayRelayReview)),
            ["airplay-relay-start",var airPlayRelayStart] => engine.StartAirPlayRelay(ParseOptions<AirPlayRelayRequest>(airPlayRelayStart)),
            ["airplay-relay-status"] => engine.AirPlayRelayCurrent(),
            ["airplay-relay-stop",var airPlayRelayStop] => engine.StopAirPlayRelay(ParseOptions<PrivateMediaDownloadStop>(airPlayRelayStop)),
            ["airplay-receive-pairs"] => engine.AirPlayReceiverPairs(),
            ["airplay-receive-forget",var airPlayReceiveForget] => engine.ForgetAirPlayReceiverPair(ParseOptions<AirPlayReceiverForget>(airPlayReceiveForget)),
            ["cdp-discover",var cdpDiscover] => await engine.DiscoverCdp(ParseOptions<CdpDiscoveryRequest>(cdpDiscover),token),
            ["cdp-review",var cdpReview] => engine.PreviewCdp(ParseOptions<CdpSendRequest>(cdpReview)),
            ["cdp-start",var cdpStart] => engine.StartCdp(ParseOptions<CdpSendRequest>(cdpStart)),
            ["cdp-status"] => engine.CdpCurrent(),
            ["cdp-verify",var cdpVerify] => engine.VerifyCdp(ParseOptions<CdpVerify>(cdpVerify)),
            ["cdp-stop",var cdpStop] => engine.StopCdp(ParseOptions<CdpStop>(cdpStop)),
            ["cdp-history"] => engine.CdpHistory(),
            ["cdp-receive-review",var cdpReceiveReview] => engine.PreviewCdpReceive(ParseOptions<CdpReceiveRequest>(cdpReceiveReview)),
            ["cdp-receive-start",var cdpReceiveStart] => await engine.StartCdpReceive(ParseOptions<CdpReceiveRequest>(cdpReceiveStart),token),
            ["cdp-receive-status"] => engine.CdpReceiveCurrent(),
            ["cdp-receive-approve",var cdpReceiveApprove] => engine.ApproveCdpReceive(ParseOptions<CdpApproval>(cdpReceiveApprove)),
            ["cdp-receive-stop",var cdpReceiveStop] => await engine.StopCdpReceive(ParseOptions<CdpStop>(cdpReceiveStop),token),
            ["dlna-receive-review",var dlnaReceiveReview] => engine.PreviewDlnaReceive(ParseOptions<DlnaReceiveRequest>(dlnaReceiveReview)),
            ["dlna-receive-open",var dlnaReceiveOpen] => engine.SubmitDlnaReceive(ParseOptions<DlnaReceiveRequest>(dlnaReceiveOpen)),
            ["dlna-receive-status"] => engine.DlnaReceiveCurrent(),
            ["dlna-receive-approve",var dlnaReceiveApprove] => engine.ApproveDlnaReceive(ParseOptions<DlnaReceiveApproval>(dlnaReceiveApprove)),
            ["dlna-receive-control",var dlnaReceiveControl] => engine.ControlDlnaReceive(ParseOptions<DlnaReceiveControl>(dlnaReceiveControl)),
            ["dlna-receive-stop",var dlnaReceiveStop] => await engine.StopDlnaReceive(ParseOptions<DlnaReceiveStop>(dlnaReceiveStop),token),
            ["obex-review",var obexReview] => engine.PreviewObex(ParseOptions<ObexSendRequest>(obexReview)),
            ["obex-start",var obexStart] => engine.StartObex(ParseOptions<ObexSendRequest>(obexStart)),
            ["obex-status"] => engine.ObexCurrent(),
            ["obex-stop",var obexStop] => engine.StopObex(ParseOptions<ObexStop>(obexStop)),
            ["obex-history"] => engine.ObexHistory(),
            ["obex-ftp-profiles"] => engine.ObexFtpProfiles(),
            ["obex-ftp-profile-save",var obexFtpSave] => engine.SaveObexFtp(ParseOptions<ObexFtpProfileRequest>(obexFtpSave)),
            ["obex-ftp-profile-forget",var obexFtpForget] => engine.ForgetObexFtp(ParseOptions<ObexFtpForget>(obexFtpForget)),
            ["obex-ftp-browse",var obexFtpBrowse] => await engine.BrowseObexFtp(ParseOptions<ObexFtpBrowseRequest>(obexFtpBrowse),token),
            ["obex-ftp-action",var obexFtpAction] => engine.StartObexFtp(ParseOptions<ObexFtpActionRequest>(obexFtpAction)),
            ["obex-ftp-status"] => engine.ObexFtpCurrent(),
            ["obex-ftp-stop",var obexFtpStop] => engine.StopObexFtp(ParseOptions<ObexFtpStop>(obexFtpStop)),
            ["obex-ftp-history"] => engine.ObexFtpHistory(),
            ["obex-ftp-tree-review",var obexTreeReview] => await engine.PreviewObexFtpTree(ParseOptions<ObexFtpTreeRequest>(obexTreeReview),token),
            ["obex-ftp-tree-start",var obexTreeStart] => await engine.StartObexFtpTree(ParseOptions<ObexFtpTreeRequest>(obexTreeStart),token),
            ["obex-ftp-share-review",var obexShareReview] => engine.PreviewObexFtpShare(ParseOptions<ObexFtpShareRequest>(obexShareReview)),
            ["obex-ftp-share-start",var obexShareStart] => await engine.StartObexFtpShare(ParseOptions<ObexFtpShareRequest>(obexShareStart),token),
            ["obex-ftp-share-status"] => engine.ObexFtpShareCurrent(),
            ["obex-ftp-share-approve",var obexShareApprove] => engine.ApproveObexFtpShare(ParseOptions<ObexFtpShareApproval>(obexShareApprove)),
            ["obex-ftp-share-stop",var obexShareStop] => await engine.StopObexFtpShare(ParseOptions<ObexFtpShareStop>(obexShareStop),token),
            ["kde-review",var kdeReview] => engine.PreviewKde(ParseOptions<KdeConnectRequest>(kdeReview)),
            ["kde-start",var kdeStart] => await engine.StartKde(ParseOptions<KdeConnectRequest>(kdeStart),token),
            ["kde-status"] => engine.KdeCurrent(),
            ["kde-pair",var kdePair] => await engine.PairKde(ParseOptions<KdeConnectPairAction>(kdePair),token),
            ["kde-pair-confirm",var kdePairConfirm] => await engine.ConfirmKdePair(ParseOptions<KdeConnectPairAction>(kdePairConfirm),token),
            _ => await Dispatch6(engine, args, token)
        };

    private static async Task<object?> Dispatch6(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["kde-unpair",var kdeUnpair] => await engine.UnpairKde(ParseOptions<KdeConnectStop>(kdeUnpair),token),
            ["kde-share-review",var kdeShareReview] => engine.PreviewKdeShare(ParseOptions<KdeConnectShareRequest>(kdeShareReview)),
            ["kde-share",var kdeShare] => await engine.SendKde(ParseOptions<KdeConnectShareRequest>(kdeShare),token),
            ["kde-approve",var kdeApprove] => engine.ApproveKde(ParseOptions<KdeConnectApproval>(kdeApprove)),
            ["kde-ping",var kdePing] => await engine.PingKde(ParseOptions<KdeConnectPing>(kdePing),token),
            ["kde-clipboard-review",var kdeClipboardReview] => engine.PreviewKdeClipboard(ParseOptions<KdeClipboardRequest>(kdeClipboardReview)),
            ["kde-clipboard-send",var kdeClipboardSend] => await engine.SendKdeClipboard(ParseOptions<KdeClipboardRequest>(kdeClipboardSend),token),
            ["kde-media",var kdeMedia] => await engine.ControlKdeMedia(ParseOptions<KdeMediaRequest>(kdeMedia),token),
            ["kde-commands",var kdeCommands] => engine.KdeCommands(ParseOptions<KdeCommandListRequest>(kdeCommands)),
            ["kde-commands-refresh",var kdeCommandsRefresh] => await engine.RefreshKdeCommands(ParseOptions<KdeCommandListRequest>(kdeCommandsRefresh),token),
            ["kde-command-review",var kdeCommandReview] => engine.PreviewKdeCommand(ParseOptions<KdeCommandRequest>(kdeCommandReview)),
            ["kde-command-run",var kdeCommandRun] => await engine.RunKdeCommand(ParseOptions<KdeCommandRequest>(kdeCommandRun),token),
            ["kde-volume",var kdeVolume] => engine.KdeVolume(ParseOptions<KdeVolumeListRequest>(kdeVolume)),
            ["kde-volume-refresh",var kdeVolumeRefresh] => await engine.RefreshKdeVolume(ParseOptions<KdeVolumeListRequest>(kdeVolumeRefresh),token),
            ["kde-volume-review",var kdeVolumeReview] => engine.PreviewKdeVolume(ParseOptions<KdeVolumeRequest>(kdeVolumeReview)),
            ["kde-volume-set",var kdeVolumeSet] => await engine.SetKdeVolume(ParseOptions<KdeVolumeRequest>(kdeVolumeSet),token),
            ["kde-calls",var kdeCalls] => engine.KdeCalls(ParseOptions<KdeCallListRequest>(kdeCalls)),
            ["kde-call-mute-review",var kdeCallMuteReview] => engine.PreviewKdeCallMute(ParseOptions<KdeCallMuteRequest>(kdeCallMuteReview)),
            ["kde-call-mute",var kdeCallMute] => await engine.MuteKdeCall(ParseOptions<KdeCallMuteRequest>(kdeCallMute),token),
            ["kde-presenter",var kdePresenter] => await engine.SendKdePresenter(ParseOptions<KdePresenterRequest>(kdePresenter),token),
            ["kde-sftp-share-review",var kdeSftpShareReview] => engine.PreviewKdeSftpShare(ParseOptions<KdeSftpShareRequest>(kdeSftpShareReview)),
            ["kde-sftp-share-start",var kdeSftpShareStart] => await engine.StartKdeSftpShare(ParseOptions<KdeSftpShareRequest>(kdeSftpShareStart),token),
            ["kde-sftp-share-close",var kdeSftpShareClose] => await engine.CloseKdeSftpShare(ParseOptions<KdeSftpClose>(kdeSftpShareClose),token),
            ["kde-sftp-request",var kdeSftpRequest] => await engine.RequestKdeSftp(ParseOptions<KdeSftpRequest>(kdeSftpRequest),token),
            ["kde-sftp-list",var kdeSftpList] => await engine.ListKdeSftp(ParseOptions<KdeSftpListRequest>(kdeSftpList),token),
            ["kde-sftp-review",var kdeSftpReview] => engine.PreviewKdeSftp(ParseOptions<KdeSftpFileRequest>(kdeSftpReview)),
            ["kde-sftp-download",var kdeSftpDownload] => await engine.DownloadKdeSftp(ParseOptions<KdeSftpFileRequest>(kdeSftpDownload),token),
            ["kde-sftp-close",var kdeSftpClose] => engine.CloseKdeSftp(ParseOptions<KdeSftpClose>(kdeSftpClose)),
            ["kde-connectivity-request",var kdeConnectivity] => await engine.RequestKdeConnectivity(ParseOptions<KdeConnectivityRequest>(kdeConnectivity),token),
            ["kde-find",var kdeFind] => await engine.FindKdeDevice(ParseOptions<KdeFindRequest>(kdeFind),token),
            ["kde-notifications",var kdeNotifications] => engine.KdeNotifications(ParseOptions<KdeNotificationList>(kdeNotifications)),
            ["kde-notification-control",var kdeNotificationControl] => await engine.KdeNotificationControl(ParseOptions<KdeNotificationCommand>(kdeNotificationControl),token),
            ["kde-notification-send",var kdeNotificationSend] => await engine.SendKdeNotification(ParseOptions<KdeNotificationPost>(kdeNotificationSend),token),
            ["kde-remote-input",var kdeRemoteInput] => await engine.SendKdeRemoteInput(ParseOptions<KdeRemoteInputRequest>(kdeRemoteInput),token),
            ["kde-peers"] => engine.KdePeers(),
            ["kde-forget",var kdeForget] => engine.ForgetKde(ParseOptions<KdeConnectForget>(kdeForget)),
            ["kde-history"] => engine.KdeHistory(),
            ["kde-stop",var kdeStop] => await engine.StopKde(ParseOptions<KdeConnectStop>(kdeStop),token),
            ["webdav-server-review",var webDavReview] => engine.PreviewWebDavServer(ParseOptions<WebDavServerRequest>(webDavReview)),
            ["webdav-server-start",var webDavStart] => await engine.StartWebDavServer(ParseOptions<WebDavServerRequest>(webDavStart),token),
            ["webdav-server-status"] => engine.WebDavCurrent(),
            ["webdav-server-access",var webDavAccess] => engine.WebDavAccess(ParseOptions<WebDavServerAccess>(webDavAccess)),
            ["webdav-server-approve",var webDavApprove] => engine.ApproveWebDav(ParseOptions<WebDavApproval>(webDavApprove)),
            ["webdav-server-publish",var webDavPublish] => await engine.PublishWebDav(ParseOptions<WebDavPublish>(webDavPublish),token),
            ["webdav-server-trees"] => engine.WebDavStagedTrees(),
            ["webdav-server-publish-tree",var webDavPublishTree] => await engine.PublishWebDavTree(ParseOptions<WebDavPublishTree>(webDavPublishTree),token),
            ["webdav-server-stop",var webDavStop] => await engine.StopWebDavServer(ParseOptions<WebDavStop>(webDavStop),token),
            ["webdav-probe",var webDavProbe] => await engine.ProbeWebDav(ParseOptions<WebDavPeerRequest>(webDavProbe),token),
            ["webdav-profiles"] => engine.WebDavProfiles(),
            ["webdav-profile-save",var webDavProfile] => engine.SaveWebDavProfile(ParseOptions<WebDavProfileRequest>(webDavProfile)),
            ["webdav-profile-forget",var webDavForget] => engine.ForgetWebDavProfile(ParseOptions<WebDavForget>(webDavForget)),
            ["webdav-list",var webDavList] => await engine.ListWebDav(ParseOptions<WebDavListRequest>(webDavList),token),
            ["webdav-edit-review",var webDavEditReview] => await engine.PreviewWebDavEdit(ParseOptions<WebDavEditRequest>(webDavEditReview),token),
            ["webdav-edit",var webDavEdit] => await engine.ExecuteWebDavEdit(ParseOptions<WebDavEditRequest>(webDavEdit),token),
            ["webdav-remote-locks"] => engine.WebDavRemoteLocks(),
            ["webdav-file-review",var webDavFileReview] => engine.PreviewWebDavFile(ParseOptions<WebDavFileRequest>(webDavFileReview)),
            ["webdav-file-start",var webDavFileStart] => engine.StartWebDavFile(ParseOptions<WebDavFileRequest>(webDavFileStart)),
            ["webdav-tree-review",var webDavTreeReview] => await engine.PreviewWebDavTree(ParseOptions<WebDavTreeRequest>(webDavTreeReview),token),
            ["webdav-tree-start",var webDavTreeStart] => await engine.StartWebDavTree(ParseOptions<WebDavTreeRequest>(webDavTreeStart),token),
            ["webdav-file-status"] => engine.WebDavFileCurrent(),
            ["webdav-file-stop",var webDavFileStop] => engine.StopWebDavFile(ParseOptions<WebDavStop>(webDavFileStop)),
            ["webdav-history"] => engine.WebDavHistory(),
            ["smb-probe",var smbProbe] => await engine.ProbeSmb(ParseOptions<SmbProbeRequest>(smbProbe),token),
            ["smb-profiles"] => engine.SmbProfiles(),
            ["smb-profile-save",var smbProfile] => engine.SaveSmbProfile(ParseOptions<SmbProfileRequest>(smbProfile)),
            ["smb-profile-forget",var smbForget] => engine.ForgetSmbProfile(ParseOptions<SmbForget>(smbForget)),
            ["smb-list",var smbList] => await engine.ListSmb(ParseOptions<SmbListRequest>(smbList),token),
            ["smb-dfs",var smbDfs] => await engine.SmbDfsReferrals(ParseOptions<SmbDfsRequest>(smbDfs),token),
            ["smb-dfs-policy-review",var smbDfsPolicyReview] => engine.PreviewSmbDfsPolicy(ParseOptions<SmbDfsPolicyRequest>(smbDfsPolicyReview)),
            ["smb-dfs-policy-save",var smbDfsPolicySave] => engine.SaveSmbDfsPolicy(ParseOptions<SmbDfsPolicyRequest>(smbDfsPolicySave)),
            ["smb-channels-review",var smbChannelsReview] => engine.PreviewSmbChannels(ParseOptions<SmbChannelPolicyRequest>(smbChannelsReview)),
            ["smb-channels-save",var smbChannelsSave] => engine.SaveSmbChannels(ParseOptions<SmbChannelPolicyRequest>(smbChannelsSave)),
            ["smb-review",var smbReview] => engine.PreviewSmb(ParseOptions<SmbFileRequest>(smbReview)),
            ["smb-start",var smbStart] => engine.StartSmb(ParseOptions<SmbFileRequest>(smbStart)),
            ["smb-tree-review",var smbTreeReview] => await engine.PreviewSmbTree(ParseOptions<SmbTreeRequest>(smbTreeReview),token),
            ["smb-tree-start",var smbTreeStart] => await engine.StartSmbTree(ParseOptions<SmbTreeRequest>(smbTreeStart),token),
            ["smb-status"] => engine.SmbCurrent(),
            ["smb-stop",var smbStop] => engine.StopSmb(ParseOptions<SmbStop>(smbStop)),
            ["smb-history"] => engine.SmbHistory(),
            ["ssh-file-probe",var sshFileProbe] => await engine.ProbeSshFile(ParseOptions<SshFileProbeRequest>(sshFileProbe),token),
            ["ssh-file-profiles"] => engine.SshFileProfiles(),
            ["ssh-file-profile-save",var sshFileProfile] => engine.SaveSshFileProfile(ParseOptions<SshFileProfileRequest>(sshFileProfile)),
            ["ssh-file-profile-forget",var sshFileForget] => engine.ForgetSshFileProfile(ParseOptions<SshFileForget>(sshFileForget)),
            ["ssh-file-list",var sshFileList] => await engine.ListSshFiles(ParseOptions<SshFileListRequest>(sshFileList),token),
            ["ssh-file-review",var sshFileReview] => engine.PreviewSshFile(ParseOptions<SshFileRequest>(sshFileReview)),
            ["ssh-file-start",var sshFileStart] => engine.StartSshFile(ParseOptions<SshFileRequest>(sshFileStart)),
            ["ssh-tree-review",var sshTreeReview] => await engine.PreviewSshTree(ParseOptions<SshTreeRequest>(sshTreeReview),token),
            ["ssh-tree-start",var sshTreeStart] => await engine.StartSshTree(ParseOptions<SshTreeRequest>(sshTreeStart),token),
            ["ssh-file-status"] => engine.SshFileCurrent(),
            ["ssh-file-stop",var sshFileStop] => engine.StopSshFile(ParseOptions<SshFileStop>(sshFileStop)),
            ["ssh-file-history"] => engine.SshFileHistory(),
            ["ftp-share-review",var ftpShareReview] => engine.PreviewFtpShare(ParseOptions<FtpShareRequest>(ftpShareReview)),
            ["ftp-share-start",var ftpShareStart] => await engine.StartFtpShare(ParseOptions<FtpShareRequest>(ftpShareStart),token),
            ["ftp-share-status"] => engine.FtpShareCurrent(),
            ["ftp-share-access",var ftpShareAccess] => engine.FtpShareCredentials(ParseOptions<FtpShareAccess>(ftpShareAccess)),
            ["ftp-share-approve",var ftpShareApprove] => engine.ApproveFtpShare(ParseOptions<FtpShareApproval>(ftpShareApprove)),
            ["ftp-share-stop",var ftpShareStop] => await engine.StopFtpShare(ParseOptions<FtpShareStop>(ftpShareStop),token),
            ["ftp-share-history"] => engine.FtpShareHistory(),
            ["private-ftp-profiles"] => engine.PrivateFtpProfiles(),
            ["private-ftp-probe",var privateFtpProbe] => await engine.ProbePrivateFtp(ParseOptions<PrivateFtpProbeRequest>(privateFtpProbe),token),
            ["private-ftp-profile-save",var privateFtpProfile] => engine.SavePrivateFtpProfile(ParseOptions<PrivateFtpProfileRequest>(privateFtpProfile)),
            ["private-ftp-profile-forget",var privateFtpForget] => engine.ForgetPrivateFtpProfile(ParseOptions<PrivateFtpForget>(privateFtpForget)),
            ["private-ftp-list",var privateFtpList] => await engine.ListPrivateFtp(ParseOptions<PrivateFtpListRequest>(privateFtpList),token),
            ["private-ftp-review",var privateFtpReview] => engine.PreviewPrivateFtp(ParseOptions<PrivateFtpRequest>(privateFtpReview)),
            ["private-ftp-start",var privateFtpStart] => engine.StartPrivateFtp(ParseOptions<PrivateFtpRequest>(privateFtpStart)),
            ["private-ftp-tree-review",var privateFtpTreeReview] => await engine.PreviewPrivateFtpTree(ParseOptions<PrivateFtpTreeRequest>(privateFtpTreeReview),token),
            _ => await Dispatch7(engine, args, token)
        };

    private static async Task<object?> Dispatch7(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["private-ftp-tree-start",var privateFtpTreeStart] => await engine.StartPrivateFtpTree(ParseOptions<PrivateFtpTreeRequest>(privateFtpTreeStart),token),
            ["private-ftp-status"] => engine.PrivateFtpCurrent(),
            ["private-ftp-stop",var privateFtpStop] => engine.StopPrivateFtp(ParseOptions<PrivateFtpStop>(privateFtpStop)),
            ["private-ftp-history"] => engine.PrivateFtpHistory(),
            ["smb-share-review",var smbShareReview] => engine.PreviewSmbShare(ParseOptions<SmbShareRequest>(smbShareReview)),
            ["smb-share-start",var smbShareStart] => await engine.StartSmbShare(ParseOptions<SmbShareRequest>(smbShareStart),token),
            ["smb-share-status"] => engine.SmbShareCurrent(),
            ["smb-share-access",var smbShareAccess] => engine.SmbShareAccess(ParseOptions<SmbShareAccess>(smbShareAccess)),
            ["smb-share-approve",var smbShareApprove] => engine.ApproveSmbShare(ParseOptions<PrivateShareApproval>(smbShareApprove)),
            ["smb-share-stop",var smbShareStop] => await engine.StopSmbShare(ParseOptions<SmbShareStop>(smbShareStop),token),
            ["smb-share-history"] => engine.SmbShareHistory(),
            ["nfs-share-review",var nfsShareReview] => engine.PreviewNfsShare(ParseOptions<NfsShareRequest>(nfsShareReview)),
            ["nfs-share-start",var nfsShareStart] => await engine.StartNfsShare(ParseOptions<NfsShareRequest>(nfsShareStart),token),
            ["nfs-share-status"] => engine.NfsShareCurrent(),
            ["nfs-share-approve",var nfsShareApprove] => engine.ApproveNfsShare(ParseOptions<PrivateShareApproval>(nfsShareApprove)),
            ["nfs-share-publish",var nfsSharePublish] => await engine.PublishNfsShare(ParseOptions<NfsSharePublish>(nfsSharePublish),token),
            ["nfs-share-stop",var nfsShareStop] => await engine.StopNfsShare(ParseOptions<NfsShareStop>(nfsShareStop),token),
            ["nfs-share-history"] => engine.NfsShareHistory(),
            ["ssh-share-runtime"] => Engine.SshShareRuntimeAvailable(),
            ["ssh-share-review",var sshShareReview] => engine.PreviewSshShare(ParseOptions<SshShareRequest>(sshShareReview)),
            ["ssh-share-start",var sshShareStart] => await engine.StartSshShare(ParseOptions<SshShareRequest>(sshShareStart),token),
            ["ssh-share-status"] => engine.SshShareCurrent(),
            ["ssh-share-access",var sshShareAccess] => engine.SshShareAccess(ParseOptions<SshShareAccess>(sshShareAccess)),
            ["ssh-share-approve",var sshShareApprove] => engine.ApproveSshShare(ParseOptions<PrivateShareApproval>(sshShareApprove)),
            ["ssh-share-publish",var sshSharePublish] => await engine.PublishSshShare(ParseOptions<SshSharePublish>(sshSharePublish),token),
            ["ssh-share-stop",var sshShareStop] => await engine.StopSshShare(ParseOptions<SshShareStop>(sshShareStop),token),
            ["ssh-share-history"] => engine.SshShareHistory(),
            ["nfs-probe",var nfsProbe] => await engine.ProbeNfs(ParseOptions<NfsProbeRequest>(nfsProbe),token),
            ["nfs-tls-identity-status"] => engine.NfsTlsIdentityStatus(),
            ["nfs-tls-identity",var nfsIdentity] => engine.PrepareNfsTlsIdentity(ParseOptions<NfsTlsIdentityRequest>(nfsIdentity)),
            ["nfs-profiles"] => engine.NfsProfiles(),
            ["nfs-profile-save",var nfsProfile] => engine.SaveNfsProfile(ParseOptions<NfsProfileRequest>(nfsProfile)),
            ["nfs-profile-forget",var nfsForget] => engine.ForgetNfsProfile(ParseOptions<NfsForget>(nfsForget)),
            ["nfs-list",var nfsList] => await engine.ListNfs(ParseOptions<NfsListRequest>(nfsList),token),
            ["nfs-review",var nfsReview] => engine.PreviewNfs(ParseOptions<NfsFileRequest>(nfsReview)),
            ["nfs-start",var nfsStart] => engine.StartNfs(ParseOptions<NfsFileRequest>(nfsStart)),
            ["nfs-tree-review",var nfsTreeReview] => await engine.PreviewNfsTree(ParseOptions<NfsTreeRequest>(nfsTreeReview),token),
            ["nfs-tree-start",var nfsTreeStart] => await engine.StartNfsTree(ParseOptions<NfsTreeRequest>(nfsTreeStart),token),
            ["nfs-status"] => engine.NfsCurrent(),
            ["nfs-stop",var nfsStop] => engine.StopNfs(ParseOptions<NfsStop>(nfsStop)),
            ["nfs-history"] => engine.NfsHistory(),
            ["syncthing-device"] => engine.OwnSyncthingDevice(),
            ["syncthing-identity",var syncthingIdentity] => engine.PrepareSyncthingIdentity(ParseOptions<SyncthingIdentityRequest>(syncthingIdentity)),
            ["syncthing-review",var syncthingReview] => engine.PreviewSyncthing(ParseOptions<SyncthingRequest>(syncthingReview)),
            ["syncthing-start",var syncthingStart] => await engine.StartSyncthing(ParseOptions<SyncthingRequest>(syncthingStart),token),
            ["syncthing-status"] => engine.SyncthingCurrent(),
            ["syncthing-status",var syncthingSession] => engine.SyncthingCurrent(syncthingSession),
            ["syncthing-files"] => engine.SyncthingFiles(),
            ["syncthing-files",var syncthingFileSession] => engine.SyncthingFiles(syncthingFileSession),
            ["syncthing-sessions"] => engine.SyncthingSessions(),
            ["syncthing-folders"] => engine.SyncthingFolderViews(),
            ["syncthing-folder-action-review",var folderActionReview] => engine.PreviewSyncthingFolderAction(ParseOptions<SyncthingFolderActionRequest>(folderActionReview)),
            ["syncthing-folder-action",var folderAction] => await engine.ApplySyncthingFolderAction(ParseOptions<SyncthingFolderActionRequest>(folderAction),token),
            ["syncthing-versions",var versionFolder] => engine.SyncthingVersions(versionFolder,0),
            ["syncthing-versions",var versionFolder,var versionOffset] => engine.SyncthingVersions(versionFolder,int.Parse(versionOffset)),
            ["syncthing-version-restore-review",var versionRestoreReview] => engine.PreviewSyncthingVersion(ParseOptions<SyncthingVersionRequest>(versionRestoreReview)),
            ["syncthing-version-remove-review",var versionRemoveReview] => engine.PreviewSyncthingVersion(ParseOptions<SyncthingVersionRequest>(versionRemoveReview),true),
            ["syncthing-version-restore",var versionRestore] => await engine.RestoreSyncthingVersion(ParseOptions<SyncthingVersionRequest>(versionRestore),token),
            ["syncthing-version-remove",var versionRemove] => await engine.RemoveSyncthingVersion(ParseOptions<SyncthingVersionRequest>(versionRemove),token),
            ["syncthing-receive-review",var syncthingReceiveReview] => engine.PreviewSyncthingReceive(ParseOptions<SyncthingReceiveRequest>(syncthingReceiveReview)),
            ["syncthing-receive",var syncthingReceive] => await engine.ReceiveSyncthing(ParseOptions<SyncthingReceiveRequest>(syncthingReceive),token),
            ["syncthing-stop",var syncthingStop] => await engine.StopSyncthing(ParseOptions<SyncthingStop>(syncthingStop),token),
            ["syncthing-history"] => engine.SyncthingHistory(),
            ["syncthing-partial-review",var syncthingPartialReview] => engine.PreviewSyncthingPartial(ParseOptions<SyncthingPartialRequest>(syncthingPartialReview)),
            ["syncthing-partial-clear",var syncthingPartialClear] => await engine.ClearSyncthingPartial(ParseOptions<SyncthingPartialRequest>(syncthingPartialClear),token),
            ["webrtc-runtime"] => Engine.WebRtcRuntimeAvailable(),
            ["webrtc-review",var rtcReview] => engine.PreviewWebRtc(ParseOptions<WebRtcRequest>(rtcReview)),
            ["webrtc-start",var rtcStart] => await engine.StartWebRtc(ParseOptions<WebRtcRequest>(rtcStart),token),
            ["webrtc-status"] => engine.WebRtcCurrent(),
            ["webrtc-description",var rtcDescription] => engine.WebRtcDescription(ParseOptions<WebRtcAccess>(rtcDescription)),
            ["webrtc-remote",var rtcRemote] => await engine.WebRtcRemote(ParseOptions<WebRtcRemoteRequest>(rtcRemote),token),
            ["webrtc-send-review",var rtcSendReview] => engine.PreviewWebRtcSend(ParseOptions<WebRtcSendRequest>(rtcSendReview)),
            ["webrtc-send",var rtcSend] => engine.SendWebRtc(ParseOptions<WebRtcSendRequest>(rtcSend)),
            ["webrtc-approve",var rtcApprove] => engine.ApproveWebRtc(ParseOptions<WebRtcApproval>(rtcApprove)),
            ["webrtc-stop",var rtcStop] => await engine.StopWebRtc(ParseOptions<WebRtcStop>(rtcStop),token),
            ["webrtc-history"] => engine.WebRtcHistory(),
            ["webrtc-media-capture-devices"] => await engine.ReadWebRtcCaptureDevices(token),
            ["webrtc-media-review",var rtcMediaReview] => engine.PreviewWebRtcMedia(ParseOptions<WebRtcMediaRequest>(rtcMediaReview)),
            ["webrtc-media-start",var rtcMediaStart] => await engine.StartWebRtcMedia(ParseOptions<WebRtcMediaRequest>(rtcMediaStart),token),
            ["webrtc-media-status"] => engine.WebRtcMediaCurrent(),
            ["webrtc-media-description",var rtcMediaDescription] => engine.WebRtcMediaDescription(ParseOptions<WebRtcAccess>(rtcMediaDescription)),
            ["webrtc-media-remote",var rtcMediaRemote] => await engine.WebRtcMediaRemote(ParseOptions<WebRtcRemoteRequest>(rtcMediaRemote),token),
            ["webrtc-media-watch",var rtcMediaWatch] => engine.WatchWebRtcMedia(ParseOptions<WebRtcMediaWatch>(rtcMediaWatch)),
            ["webrtc-media-stop",var rtcMediaStop] => await engine.StopWebRtcMedia(ParseOptions<WebRtcStop>(rtcMediaStop),token),
            ["webrtc-media-history"] => engine.WebRtcMediaHistory(),
            ["webrtc-signal-start",var rtcSignalStart] => await engine.StartWebRtcSignal(ParseOptions<WebRtcSignalRequest>(rtcSignalStart),token),
            ["webrtc-signal-status"] => engine.WebRtcSignalCurrent(),
            ["webrtc-signal-discover",var rtcSignalDiscover] => await engine.DiscoverWebRtcSignal(ParseOptions<WebRtcSignalDiscoverRequest>(rtcSignalDiscover),token),
            ["webrtc-signal-access",var rtcSignalAccess] => engine.WebRtcSignalAccess(ParseOptions<WebRtcSignalAccess>(rtcSignalAccess)),
            ["webrtc-signal-connect",var rtcSignalConnect] => await engine.ConnectWebRtcSignal(ParseOptions<WebRtcSignalConnect>(rtcSignalConnect),token),
            ["webrtc-signal-stop",var rtcSignalStop] => await engine.StopWebRtcSignal(ParseOptions<WebRtcSignalStop>(rtcSignalStop),token),
            ["private-media-profiles"] => engine.PrivateMediaProfiles(),
            ["private-media-discover",var mediaDiscover] => await engine.DiscoverPrivateMedia(ParseOptions<PrivateMediaDiscoverRequest>(mediaDiscover),token),
            ["private-file-discover",var fileDiscover] => await engine.DiscoverPrivateFiles(ParseOptions<PrivateFileDiscoverRequest>(fileDiscover),token),
            ["device-services-discover",var deviceDiscover] => await engine.DiscoverDeviceServices(ParseOptions<DeviceDiscoveryRequest>(deviceDiscover),token),
            ["private-media-profile-save",var mediaSave] => engine.SavePrivateMediaProfile(ParseOptions<PrivateMediaProfileRequest>(mediaSave)),
            ["private-media-profile-forget",var mediaForget] => engine.ForgetPrivateMediaProfile(ParseOptions<PrivateMediaForget>(mediaForget)),
            ["private-media-browse",var mediaBrowse] => await engine.BrowsePrivateMedia(ParseOptions<PrivateMediaBrowseRequest>(mediaBrowse),token),
            ["private-media-control",var mediaControl] => await engine.ControlPrivateMedia(ParseOptions<PrivateMediaAction>(mediaControl),token),
            ["soundbridge-offer-review",var soundbridgeReview] => engine.PreviewSoundBridgeOffer(ParseOptions<SoundBridgeOfferRequest>(soundbridgeReview)),
            ["soundbridge-offer-start",var soundbridgeStart] => await engine.StartSoundBridgeOffer(ParseOptions<SoundBridgeOfferRequest>(soundbridgeStart),token),
            ["soundbridge-offer-status"] => engine.SoundBridgeOfferCurrent(),
            ["soundbridge-offer-stop",var soundbridgeStop] => await engine.StopSoundBridgeOffer(ParseOptions<PrivateMediaDownloadStop>(soundbridgeStop),token),
            ["private-media-download",var mediaDownload] => engine.StartPrivateMediaDownload(ParseOptions<PrivateMediaDownloadRequest>(mediaDownload)),
            ["private-media-play",var mediaPlay] => engine.SubmitPrivateMediaPlay(ParseOptions<PrivateMediaPlayRequest>(mediaPlay)),
            ["private-media-artwork-export",var mediaArtwork] => await engine.ExportPrivateMediaArtwork(ParseOptions<PrivateMediaArtworkRequest>(mediaArtwork),token),
            _ => await Dispatch8(engine, args, token)
        };

    private static async Task<object?> Dispatch8(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["private-media-download-status"] => engine.PrivateMediaDownloadCurrent(),
            ["private-media-download-stop",var mediaStop] => engine.StopPrivateMediaDownload(ParseOptions<PrivateMediaDownloadStop>(mediaStop)),
            ["slimproto-player-start",var slimProtoStart] => engine.StartSlimProto(ParseOptions<SlimProtoPlayerRequest>(slimProtoStart)),
            ["slimproto-player-status"] => engine.SlimProtoCurrent(),
            ["slimproto-player-control",var slimProtoControl] => engine.ControlSlimProto(ParseOptions<SlimProtoPlayerAction>(slimProtoControl)),
            ["snapcast-listen",var snapListen] => engine.StartSnapcastListen(ParseOptions<SnapcastListenRequest>(snapListen)),
            ["snapcast-capabilities"] => engine.SnapcastCapabilities(),
            ["snapcast-listen-status"] => engine.SnapcastListenCurrent(),
            ["snapcast-listen-stop",var snapStop] => engine.StopSnapcastListen(ParseOptions<SnapcastListenStop>(snapStop)),
            ["snapcast-broadcast-review",var snapBroadcastReview] => engine.PreviewSnapcastBroadcast(ParseOptions<SnapcastBroadcastRequest>(snapBroadcastReview)),
            ["snapcast-broadcast-start",var snapBroadcastStart] => engine.StartSnapcastBroadcast(ParseOptions<SnapcastBroadcastRequest>(snapBroadcastStart)),
            ["snapcast-broadcast-status"] => engine.SnapcastBroadcastCurrent(),
            ["snapcast-broadcast-update",var snapBroadcastUpdate] => await engine.UpdateSnapcastBroadcast(ParseOptions<SnapcastBroadcastUpdate>(snapBroadcastUpdate)),
            ["snapcast-broadcast-stop",var snapBroadcastStop] => engine.StopSnapcastBroadcast(ParseOptions<PrivateMediaDownloadStop>(snapBroadcastStop)),
            ["dacp-pair-start",var dacpPairStart] => await engine.StartDacpPair(ParseOptions<DacpPairRequest>(dacpPairStart),token),
            ["dacp-pair-status"] => engine.DacpPairCurrent(),
            ["dacp-pair-pin",var dacpPin] => engine.DacpPairPin(ParseOptions<DacpPairAccess>(dacpPin)),
            ["dacp-pair-stop",var dacpPairStop] => await engine.StopDacpPair(ParseOptions<DacpPairStop>(dacpPairStop),token),
            ["obex-receive-review",var obexReceiveReview] => engine.PreviewObexReceive(ParseOptions<ObexReceiveRequest>(obexReceiveReview)),
            ["obex-receive-start",var obexReceiveStart] => await engine.StartObexReceive(ParseOptions<ObexReceiveRequest>(obexReceiveStart),token),
            ["obex-receive-status"] => engine.ObexReceiveCurrent(),
            ["obex-receive-approve",var obexApprove] => engine.ApproveObexReceive(ParseOptions<ObexApproval>(obexApprove)),
            ["obex-receive-stop",var obexReceiveStop] => await engine.StopObexReceive(ParseOptions<ObexStop>(obexReceiveStop),token),
            ["miracast-review",var miracastReview] => engine.PreviewMiracast(ParseOptions<MiracastReceiveRequest>(miracastReview)),
            ["miracast-readiness"] => await Task.Run(Engine.MiracastReadiness,token),
            ["miracast-open",var miracastOpen] => engine.SubmitMiracast(ParseOptions<MiracastReceiveRequest>(miracastOpen)),
            ["miracast-status"] => engine.MiracastCurrent(),
            ["miracast-stop",var miracastStop] => engine.StopMiracast(ParseOptions<MiracastStopRequest>(miracastStop)),
            ["miracast-input",var miracastInput] => await engine.SendMiracastInput(ParseOptions<MiracastInputRequest>(miracastInput),token),
            ["miracast-send-review",var miracastSendReview] => engine.PreviewMiracastSend(ParseOptions<MiracastSendRequest>(miracastSendReview)),
            ["miracast-send-start",var miracastSendStart] => await engine.StartMiracastSend(ParseOptions<MiracastSendRequest>(miracastSendStart),token),
            ["miracast-send-status"] => engine.MiracastSendCurrent(),
            ["miracast-send-stop",var miracastSendStop] => engine.StopMiracastSend(ParseOptions<MiracastSendStop>(miracastSendStop)),
            ["carlink-devices",var carlinkDevices] => await engine.CarlinkDevices(ParseOptions<CarlinkUsbListRequest>(carlinkDevices),token),
            ["carlink-microphones",var carlinkMics] => await engine.ReadCarlinkMicrophones(ParseOptions<CarlinkMicrophoneListRequest>(carlinkMics),token),
            ["carlink-review",var carlinkReview] => engine.PreviewCarlink(ParseOptions<CarlinkRequest>(carlinkReview)),
            ["carlink-open",var carlinkOpen] => engine.SubmitCarlink(ParseOptions<CarlinkRequest>(carlinkOpen)),
            ["carlink-status"] => engine.CarlinkCurrent(),
            ["carlink-input",var carlinkInput] => await engine.CarlinkInput(ParseOptions<CarlinkInputRequest>(carlinkInput),token),
            ["carlink-stop",var carlinkStop] => engine.StopCarlink(ParseOptions<CarlinkStop>(carlinkStop)),
            ["android-auto-review",var androidAutoReview] => engine.PreviewAndroidAuto(ParseOptions<AndroidAutoRequest>(androidAutoReview)),
            ["android-auto-usb-devices",var androidAutoUsb] => await engine.ReadAndroidAutoUsb(ParseOptions<AndroidAutoUsbListRequest>(androidAutoUsb),token),
            ["android-auto-microphones",var androidAutoMics] => await engine.ReadCarlinkMicrophones(ParseOptions<CarlinkMicrophoneListRequest>(androidAutoMics),token),
            ["android-auto-open",var androidAutoOpen] => engine.SubmitAndroidAuto(ParseOptions<AndroidAutoRequest>(androidAutoOpen)),
            ["android-auto-status"] => engine.AndroidAutoCurrent(),
            ["android-auto-artwork",var androidAutoArtwork] => engine.AndroidAutoCurrentArtwork(ParseOptions<AndroidAutoArtworkRequest>(androidAutoArtwork)),
            ["android-auto-input",var androidAutoInput] => await engine.AndroidAutoInput(ParseOptions<AndroidAutoInputRequest>(androidAutoInput),token),
            ["android-auto-stop",var androidAutoStop] => engine.StopAndroidAuto(ParseOptions<AndroidAutoStop>(androidAutoStop)),
            ["windows-device-discover",var windowsDiscovery] => await engine.DiscoverWindowsDevices(ParseOptions<WindowsDeviceDiscovery>(windowsDiscovery),token),
            ["windows-cast-review",var castReview] => engine.PreviewWindowsCast(ParseOptions<WindowsCastRequest>(castReview)),
            ["windows-cast-open",var castOpen] => engine.SubmitWindowsCast(ParseOptions<WindowsCastRequest>(castOpen)),
            ["windows-cast-status"] => engine.WindowsCastCurrent(),
            ["windows-cast-control",var castControl] => engine.ControlWindowsCast(ParseOptions<WindowsCastControl>(castControl)),
            ["wifi-direct-review",var directReview] => engine.PreviewWindowsDirect(ParseOptions<WindowsDirectRequest>(directReview)),
            ["wifi-direct-open",var directOpen] => engine.SubmitWindowsDirect(ParseOptions<WindowsDirectRequest>(directOpen)),
            ["wifi-direct-connect",var directConnect] => await engine.ConnectWindowsDirect(ParseOptions<WindowsDirectRequest>(directConnect),token),
            ["wifi-direct-status"] => engine.WindowsDirectCurrent(),
            ["wifi-direct-control",var directControl] => engine.ControlWindowsDirect(ParseOptions<WindowsDirectControl>(directControl)),
            ["bluetooth-capabilities"] => await engine.BluetoothCapabilities(token),
            ["bluetooth-discover",var bleDiscover] => await engine.DiscoverBluetooth(ParseOptions<BluetoothNearbyRequest>(bleDiscover),token),
            ["bluetooth-wake",var bleWake] => await engine.WakeBluetooth(ParseOptions<BluetoothWakeRequest>(bleWake),token),
            ["bluetooth-wake-status"] => engine.BluetoothWakeStatus(),
            ["theater-relay-revoke",var relayRequest] => await engine.RevokeTheaterRelay(ParseOptions<TheaterRelayRevoke>(relayRequest),token),
            ["task-transport", var taskId, var runId] => engine.DownloadTransportReceipt(taskId, runId),
            ["usenet-attempt", var taskId, var attemptId] => engine.UsenetAttemptReceipt(taskId, attemptId),
            ["task-classify", var taskId, var classification] => engine.SetTaskClassification(taskId, ParseOptions<TaskClassification>(classification)),
            ["task-classify-batch", var batch] => engine.ClassifyLibraryDownloads(ParseOptions<LibraryClassificationUpdate>(batch)),
            ["content-categories"] => engine.KnownContentCategories(),
            ["library"] => engine.LibraryDownloads(),
            ["library", var filter] => engine.LibraryDownloads(ParseOptions<LibraryQuery>(filter)),
            ["library-views"] => engine.LibraryViews(),
            ["library-views", "run", var id, .. var page] when page.Length <= 1 =>
                engine.RunLibraryView(id, page.Length == 1 ? ParseOptions<LibraryViewPage>(page[0]) : null),
            ["library-views", "save", var view] => engine.SaveLibraryView(ParseOptions<LibraryViewUpdate>(view)),
            ["library-views", "remove", var id, var revision] => engine.RemoveLibraryView(id, revision),
            ["library-views", "remove", var id] => engine.RemoveLibraryView(id),
            ["package-rules"] => engine.PackageRules(),
            ["package-rules", "replace-json", var json] => engine.ReplacePackageRules(json),
            ["package-rules", "preview-json", var preview] =>
                await engine.PreviewPackageRuleForLink(ParseOptions<PackageRulePreviewInput>(preview), token),
            ["package-rules", "preview", var candidate, .. var category] when category.Length <= 1 =>
                await engine.PreviewPackageRuleForLink(candidate, category.SingleOrDefault(), token),
            ["package-rules", "validate" or "apply", var rulesFile] =>
                await LoadPackageRules(engine, rulesFile, save: args[1] == "apply", token),
            ["task-statistics", var taskId] => engine.TaskStatistics(taskId),
            ["task-events"] => engine.TaskEvents(0, 250),
            ["task-checksum", var taskId, var checksum] => SetChecksum(engine, taskId, checksum),
            ["ed2k-file", var file] => await Ed2kFile.Read(Path.GetFullPath(file), null, token),
            ["ed2k-file", var file, var link] => await Ed2kFile.Read(Path.GetFullPath(file), link, token),
            ["ed2k-bootstrap", "tcp"] => await engine.FetchEd2kBootstrapLists(token, withKad:false),
            ["ed2k-bootstrap", "kad"] => await engine.FetchEd2kBootstrapLists(token, withServers:false),
            ["ed2k-bootstrap", "tcp", "apply"] => await engine.ApplyEd2kBootstrapLists(token, withKad:false),
            ["ed2k-bootstrap", "kad", "apply"] => await engine.ApplyEd2kBootstrapLists(token, withServers:false),
            ["ed2k-bootstrap", "tcp", "apply", "--host-vpn"] => await engine.ApplyEd2kBootstrapLists(token, true, withKad:false),
            ["ed2k-bootstrap", "kad", "apply", "--host-vpn"] => await engine.ApplyEd2kBootstrapLists(token, true, withServers:false),
            ["ed2k-bootstrap"] => await engine.FetchEd2kBootstrapLists(token),
            ["ed2k-bootstrap", "apply"] => await engine.ApplyEd2kBootstrapLists(token),
            ["ed2k-bootstrap", "apply", "--host-vpn"] => await engine.ApplyEd2kBootstrapLists(token, useHostVpn: true),
            ["peer-ingress"] => engine.PeerIngressStatus(),
            ["ed2k-roles"] => engine.Ed2kRoles(),
            ["ed2k-check"] => await engine.CheckEd2kNetwork(token),
            ["ed2k-check", "tcp"] => await engine.CheckEd2kNetwork(token, checkKad: false),
            ["ed2k-check", "kad"] => await engine.CheckEd2kNetwork(token, checkTcp: false),
            ["ed2k-shares", "list"] => engine.Ed2kShares(),
            ["ed2k-shares", "status"] => engine.Ed2kShareStatus(),
            ["ed2k-shares", "cancel", var id] => new { cancelled = engine.CancelWaitingEd2kUpload(id) },
            ["ed2k-shares", "publications"] => engine.Ed2kPublicationHistory(),
            ["ed2k-shares", "publications", var query] => ReadEd2kPublications(ParseOptions<Ed2kPublicationQuery>(query), engine),
            ["ed2k-shares", "publication", var id] => engine.Ed2kPublication(id),
            ["ed2k-shares", "verify", var path] => await engine.VerifyEd2kShare(path, token),
            ["ed2k-shares", "uploads"] => engine.Ed2kUploads(),
            ["ed2k-shares", "uploads-query", var query] => engine.QueryEd2kUploads(ParseOptions<Ed2kUploadQuery>(query)),
            ["ed2k-shares", "upload", var id] => engine.Ed2kUpload(id),
            ["ed2k-shares", "uploads", var offset, var limit] => engine.Ed2kUploads(int.Parse(offset), int.Parse(limit)),
            ["ed2k-shares", "preview", var directory] => PreviewEd2kShares(directory),
            ["ed2k-shares", "add", .. var selected] => await engine.AddEd2kShares(selected, token),
            ["ed2k-shares", "remove", var path] => RemoveEd2kShare(engine, path),
            ["ed2k-shares", "link", var path] => new { link = engine.Ed2kShareLink(path) },
            ["ed2k-shares", "start", var limit] => StartEd2kSharing(engine, int.Parse(limit)),
            ["ed2k-shares", "start", var limit, "server"] => StartEd2kSharing(engine, int.Parse(limit), publishOnServer: true),
            ["ed2k-shares", "start", var limit, "kad", var port, var observer] =>
                StartEd2kKadSharing(engine, int.Parse(limit), int.Parse(port), observer),
            _ => await Dispatch9(engine, args, token)
        };

    private static async Task<object?> Dispatch9(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["ed2k-shares", "stop"] => await StopEd2kSharing(engine),
            ["ed2k-diagnostics", var id] => engine.Ed2kDiagnosticStatus(id),
            ["ed2k-verification", var id, var runId] => engine.Ed2kVerificationReceipt(id, runId),
            ["gnutella-transfer", var id, var runId] => engine.GnutellaRunReceipt(id, runId),
            ["ares-transfer", var id, var runId] => engine.AresRunReceipt(id, runId),
            ["fasttrack-transfer", var id, var runId] => engine.FastTrackRun(id, runId),
            ["gnutella-shares", "list"] => engine.GnutellaShares(),
            ["gnutella-shares", "verify", var id] => await engine.CheckGnutellaShare(id, token),
            ["gnutella-shares", "status"] => engine.GetGnutellaSharingStatus(),
            ["gnutella-shares", "publications"] => engine.GnutellaPublications(new()),
            ["gnutella-shares", "publications", var query] => engine.GnutellaPublications(ParseOptions<GnutellaPublicationQuery>(query)),
            ["gnutella-shares", "publication", var id] => engine.GnutellaPublication(id),
            ["gnutella-shares", "uploads"] => engine.GnutellaUploads(),
            ["gnutella-shares", "upload", var id] => engine.GnutellaUpload(id),
            ["gnutella-shares", "uploads", var offset, var limit] => engine.GnutellaUploads(int.Parse(offset), int.Parse(limit)),
            ["gnutella-shares", "add", .. var paths] => await engine.AddGnutellaShares(paths, token),
            ["gnutella-shares", "remove", var id] => new { removed = engine.RemoveGnutellaShare(id) },
            ["gnutella-shares", "link", var id] => new { link = engine.GnutellaShareLink(id) },
            ["gnutella-shares", "start", var port, var observer, var limit] =>
                engine.StartGnutellaSharing(int.Parse(port), observer, int.Parse(limit)),
            ["gnutella-shares", "start", var port, var observer, var limit, "direct" or "publish"] =>
                engine.StartGnutellaSharing(int.Parse(port), observer, int.Parse(limit), publish: args[5] == "publish"),
            ["gnutella-shares", "stop"] => await StopGnutellaSharing(engine),
            ["gnutella", "config"] => engine.GetGnutellaSettings(),
            ["gnutella", "config", ("on" or "off") and var enabled, ("app-vpn" or "windows-vpn") and var route, .. var peers] =>
                engine.SetGnutellaSettings(enabled == "on", peers, useHostVpn: route == "windows-vpn"),
            ["gnutella", "config", "on", .. var peers] => engine.SetGnutellaSettings(true, peers),
            ["gnutella", "config", "off", .. var peers] => engine.SetGnutellaSettings(false, peers),
            ["gnutella", "status"] => engine.GetGnutellaStatus(),
            ["gnutella", "check"] => await engine.CheckGnutella(token),
            ["gnutella", "push", "routes"] => engine.GnutellaPushObserverRoutes(),
            ["gnutella", "push", "off"] => engine.SetGnutellaPush(false),
            ["gnutella", "push", "on"] => engine.SetGnutellaPush(true),
            ["gnutella", "push", "on", "bind"] => engine.SetGnutellaPush(true, useSocksBind: true),
            ["gnutella", "push", "on", var port, var observer] => engine.SetGnutellaPush(true, int.Parse(port), observer, useSocksBind: false),
            ["gnutella", "oob", "config"] => engine.GetGnutellaSettings().Oob ?? new(false),
            ["gnutella", "oob", "off"] => engine.SetGnutellaOob(false),
            ["gnutella", "oob", "on"] => engine.SetGnutellaOob(true),
            ["gnutella", "oob", "on", var port, var observer] => engine.SetGnutellaOob(true, int.Parse(port), observer),
            ["gnutella", "mojito", "config"] => engine.GetGnutellaSettings().Mojito ?? new(false, []),
            ["gnutella", "mojito", "config", "off"] => engine.SetGnutellaMojito(false),
            ["gnutella", "mojito", "config", "on", ("manual" or "downloads") and var mode, .. var nodes] =>
                engine.SetGnutellaMojito(true, nodes.Length == 0 ? null : nodes, mode == "downloads"),
            ["gnutella", "mojito", "config", "on", .. var nodes] =>
                engine.SetGnutellaMojito(true, nodes.Length == 0 ? null : nodes),
            ["gnutella", "mojito", "check"] => await engine.CheckGnutellaMojito(token),
            ["gnutella", "mojito", "lookup", var kind, var identity] => await engine.LookupGnutellaMojito(kind, identity, token),
            ["gnutella", "mojito", "lookup", "file", var identity, var name] =>
                await engine.LookupGnutellaMojito("file", identity, token, name),
            ["task-limit", var taskId, var limit] => new { downloadLimitKiB = engine.SetTaskDownloadLimitKiB(taskId, int.Parse(limit)) },
            ["resolve-conflict", var id, "rename" or "skip" or "replace"] => await engine.ResolveDestinationConflict(id, args[2], token),
            ["add-via", Engine.DirectRoute, .. var urls] => await EnqueueOnRoute(engine,
                urls.Select(url => new DownloadInput(url)), Engine.DirectRoute, token),
            ["add-via", var profile, .. var urls] => engine.AddVia(profile, urls),
            ["tor", var port] => engine.AddTor(int.Parse(port)),
            ["tor-status"] => engine.TorStatus(),
            ["tor-share", "status"] => engine.TorShare(),
            ["tor-share", "receipt", var id] => engine.TorShareReceiptById(id),
            ["tor-share", "history"] => engine.TorShareHistory(),
            ["tor-share", "history", var jobId] => engine.TorShareHistory(jobId),
            ["tor-share", "preview", var input] => engine.PreviewTorShare(ParseOptions<TorShareInput>(input)),
            ["tor-share", "start", var input] => engine.StartTorShare(ParseOptions<TorShareInput>(input)),
            ["tor-share", "stop"] => await engine.StopTorShare(token),
            ["tor-layers", var basis, var warp, var psiphon, "warp-first" or "psiphon-first", .. var bridge] when bridge.Length <= 1 =>
                engine.ConfigureTorLayers(engine.TorStatus().Settings,
                    new(basis == "none" ? "" : basis, warp == "none" ? "" : warp, psiphon == "none" ? "" : psiphon,
                        args[4] == "warp-first", bridge.FirstOrDefault() ?? "")),
            ["tor-config", var port, var bridge, var startup] => engine.SaveTor(new(int.Parse(port), bridge, "", bool.Parse(startup))),
            ["tor-config", var port, var bridge, var startup, var upstream] =>
                engine.SaveTor(new(int.Parse(port), bridge, "", bool.Parse(startup), upstream)),
            ["tor-start"] => engine.StartPortableTor(),
            ["tor-verify"] => await engine.VerifyPortableTor(token),
            ["tor-stop"] => engine.StopPortableTor(),
            ["tor-install", var bundle] => await engine.InstallPortableTor(
                bundle is "--official" or "--bootstrap-direct" ? null : bundle, bundle == "--bootstrap-direct", token),
            ["offline-delete"] => engine.DeleteOffline(),
            ["add-free"] => await engine.AddFree(),
            ["reassign"] => engine.Reassign(null),
            ["reassign", var job] => engine.Reassign(job),
            ["services"] => engine.ListServices(),
            ["service-presets"] => Engine.ServicePresets(),
            ["service-change-review",var serviceReview] => await ReviewedServiceChange(engine,serviceReview,false,token),
            ["service-change",var serviceChange] => await ReviewedServiceChange(engine,serviceChange,true,token),
            ["service-removal-review",var serviceName] => engine.PreviewServiceRemoval(serviceName),
            ["service-removal",var serviceRemoval] => engine.ApplyServiceRemoval(ParseOptions<ServiceRemovalRequest>(serviceRemoval)),
            ["accounts"] => engine.Accounts(),
            ["account-check", var name] => await engine.ProbeAccount(name, token),
            ["account-remove", var name] => engine.DeleteAccount(name),
            ["account-download", var name, var link] => engine.AddWithAccount(name, link),
            ["account-reset-check", var name] => engine.ResetAccountCheck(name),
            ["hoster-rules"] => engine.HosterRules(),
            ["hoster-rules", "export"] => engine.ExportHosterRules(),
            ["hoster-rules", "import", var path] => await ReadHosterFile(path, source => engine.ImportHosterRules(source, token)),
            ["hoster-catalog"] => engine.HosterCatalog(),
            ["hoster-catalog", "preview", var path] => await engine.ReviewHosterCatalog(path, token),
            ["hoster-catalog", "import-reviewed", var input] => await engine.ImportReviewedHosterCatalog(ParseOptions<HosterCatalogUpdate>(input), token),
            ["hoster-catalog", "template"] => engine.HosterCatalogTemplate(),
            ["hoster-catalog", "import", var path] => await ReadHosterFile(path, source => engine.ImportHosterCatalog(source, token)),
            ["hoster-catalog", "rollback"] => engine.RollbackHosterCatalog(),
            ["hoster-rule", "set", var domain, "guest" or "account-only", var verified, var route, var limit, .. var accounts] =>
                engine.SaveHosterRule(domain, accounts, args[3] == "guest", bool.Parse(verified), route == "-" ? null : route,
                    limit == "default" ? null : int.Parse(limit)),
            ["hoster-rule", "remove", var domain] => engine.RemoveHosterRule(domain),
            ["job-decision", var id] => engine.JobDecision(id),
            ["limewire-status"] => engine.LimeWireStatus(),
            ["limewire-transfer"] => engine.LimeWireTransfer(),
            _ => await Dispatch10(engine, args, token)
        };

    private static async Task<object?> Dispatch10(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["limewire-upload", "history"] => engine.LimeWireUploadHistory(),
            ["limewire-upload", "history", var jobId] => engine.LimeWireUploadHistory(jobId),
            ["limewire-upload", "receipt", var runId] => engine.LimeWireUploadReceiptById(runId),
            ["limewire-pending"] => engine.LimeWirePendingUploads(),
            ["limewire-resume", var revision] => await engine.ResumeLimeWireUpload(revision, token),
            ["limewire-recover-preview", var path, var cloudId] => engine.PreviewLimeWireRecovery(Path.GetFullPath(path), cloudId),
            ["limewire-recover", var path, var cloudId, "--revision", var revision] =>
                await engine.RecoverLimeWireUpload(Path.GetFullPath(path), cloudId, token, revision),
            ["limewire-recover", var path, var cloudId] => await engine.RecoverLimeWireUpload(Path.GetFullPath(path), cloudId, token),
            ["limewire-config", var route, var credential] => engine.ConfigureLimeWire(route, await ReadCredential(credential, token)),
            ["limewire-list"] => await engine.LimeWireCloud(token),
            ["limewire-upload", "preview", var review] => await engine.PreviewLimeWireUpload(ParseOptions<LimeWireUploadReviewInput>(review), token),
            ["limewire-upload", "reviewed", var upload] => await engine.UploadReviewedLimeWire(ParseOptions<LimeWireUploadReviewInput>(upload), token),
            ["limewire-upload", var path] => await engine.LimeWireUpload(path, null, token),
            ["limewire-share-job", var id] => await engine.LimeWireUpload("", id, token),
            ["limewire-share", var id] => await engine.LimeWireShare(id, token),
            ["limewire-download", var id] => await engine.LimeWireDownload(id, token),
            ["limewire-delete", var id] => await engine.LimeWireDelete(id, token),
            ["account-add", var provider, var name, var route, var secret, var plan, var parallel, var hosts, .. var options]
                when options.Length <= 1 => engine.SaveAccount(name, provider, route, await ReadCredential(secret, token),
                    options.FirstOrDefault() ?? "", hosts == "-" ? [] : hosts.Split(',', StringSplitOptions.RemoveEmptyEntries),
                    plan, int.Parse(parallel), true, options.FirstOrDefault() ?? ""),
            ["service-add", var kind, var name, var url, var credential, .. var user] when user.Length <= 1 =>
                engine.SaveService(name, kind, url, await ReadCredential(credential, token), user.FirstOrDefault() ?? ""),
            ["service-remove", var name] => engine.RemoveService(name),
            ["search", var term] => AutomationSearchLinks.Protect(await engine.Search(term, token: token)),
            ["btsearch-templates"] => engine.BtSearchTemplates(),
            ["btsearch-routes"] => engine.BtSearchRoutes(),
            ["btsearch-preview", var template, .. var hash] when hash.Length <= 1 =>
                await Engine.PreviewBtSearch(template, hash.SingleOrDefault(), token),
            ["btsearch-install", var template, var route, var hash, .. var previous] when previous.Length <= 1 =>
                await engine.InstallReviewedBtSearch(new(template, route, hash, previous.SingleOrDefault()), token),
            ["btsearch-import", var file] => await engine.ImportBtSearch(file, token),
            ["torrent-search-providers"] => engine.TorrentSearchProviders(),
            ["torrent-search-provider", var id, var enabled] => engine.SetTorrentSearchProvider(id, bool.Parse(enabled)),
            ["search", var term, var source] => AutomationSearchLinks.Protect(await engine.Search(term, source, token)),
            ["torrent-plugins", var client] => await engine.TorrentPlugins(client, token),
            ["qbit-wiki", var route] => await engine.QbitWikiCatalog(route, token),
            ["qbit-wiki-probe", var route, .. var entry] when entry.Length <= 1 =>
                await engine.ProbeQbitWiki(route, entry.FirstOrDefault(), token),
            ["qbit-wiki-audit", var file, var catalogRoute, .. var routes] =>
                await engine.AuditQbitWiki(file, catalogRoute, routes, token),
            ["qbit-wiki-search", var route, var website, var term] => await engine.SearchQbitWiki(route, website, term, token),
            ["qbit-plugin", var client, var pluginId, var enabled] when enabled is "enable" or "disable" =>
                await engine.SetQbitPlugin(client, pluginId, enabled == "enable", token),
            ["deluge-plugin", var client, var pluginId, var enabled] when enabled is "enable" or "disable" =>
                await engine.SetDelugePlugin(client, pluginId, enabled == "enable", token),
            ["qbit-search", var source, var plugin, var category, var term] => await engine.Search(term, source, token, plugin, category),
            ["biglybt-chat", "inspect", var link] => BiglyBtChat.Preview(link),
            ["biglybt-chat", "inspect", var link, var port] => BiglyBtChat.Preview(link, int.Parse(port)),
            ["biglybt-chat", "link", var chatNetwork, var channel] => BiglyBtChat.Create(chatNetwork, channel),
            ["biglybt-chat", "open", .. var arguments] => await OpenBiglyBtChat(arguments, token),
            ["i2p-torrent", "config"] => engine.GetI2pSettings(),
            ["i2p-torrent", "config", "on"] => engine.SetI2pTorrentSettings(true),
            ["i2p-torrent", "config", "on", var samPort] => engine.SetI2pTorrentSettings(true, int.Parse(samPort)),
            ["i2p-torrent", "config", "off"] => engine.SetI2pTorrentSettings(false),
            ["i2p-torrent", "config", "set", var options] => engine.UpdateI2pTorrentSettings(ParseOptions<I2pTorrentSettingsUpdate>(options)),
            ["i2p-torrent", "status"] => engine.GetI2pTorrentStatus(),
            ["i2p-torrent", "check"] => await engine.CheckI2pTorrentRouter(token),
            ["i2p-torrent", "queue", var torrentReference] => await engine.QueueI2pTorrent(torrentReference, token),
            ["i2p-torrent", "queue-magnet", var i2pLink] => await engine.QueueI2pMagnet(i2pLink, token),
            ["i2p-torrent", "seeds"] => engine.I2pTorrentSeeds(),
            ["i2p-torrent", "seed-receipt", var id] => engine.I2pSeedReceipt(id),
            ["i2p-torrent", "download-receipt", var id, var runId] => engine.I2pTorrentDownloadReceipt(id, runId),
            ["i2p-torrent", "seed-history"] => engine.I2pSeedHistory(),
            ["i2p-torrent", "seed-history-query", var query] => engine.QueryI2pSeedHistory(ParseOptions<I2pSeedHistoryQuery>(query)),
            ["i2p-torrent", "seed-history", var id] => engine.I2pSeedHistory(id == "all" ? null : id),
            ["i2p-torrent", "seed-history", var id, var offset, var limit] =>
                engine.I2pSeedHistory(id == "all" ? null : id, int.Parse(offset), int.Parse(limit)),
            ["i2p-torrent", "seed-status", var id] => engine.I2pTorrentSeeding(id),
            ["i2p-torrent", "seed-local", var torrent, var source, var minutes, var limit] => new
            {
                id = await engine.SeedLocalI2pTorrent(torrent, source, int.Parse(minutes), int.Parse(limit), token)
            },
            ["i2p-torrent", "seed-job", var id, var minutes, var limit] => engine.ConfigureI2pTorrentSeeding(id, int.Parse(minutes), int.Parse(limit)),
            ["i2p-torrent", "seed-job", var id, var minutes, var limit, var ratio] => engine.ConfigureI2pTorrentSeeding(id, int.Parse(minutes), int.Parse(limit), int.Parse(ratio)),
            ["i2p-torrent", "seed-stop", var id] => new { stopped = engine.StopLocalI2pTorrentSeed(id) },
            ["azureus-dht", "routes"] => engine.AzureusDhtRoutes(),
            ["azureus-dht", "receipt", var receiptId] => engine.AzureusDhtReceipt(receiptId),
            ["azureus-dht", "suggestions", var input] => engine.BiglyBtStoredSuggestions(ParseOptions<BiglyBtStoredSuggestionQuery>(input)),
            ["azureus-dht", "history"] => engine.AzureusDhtReceipts(),
            ["azureus-dht", "history-json", var history] => engine.AzureusDhtReceipts(ParseOptions<AzureusDhtHistoryQuery>(history)),
            ["azureus-dht", "history", var offset, var limit] => engine.AzureusDhtReceipts(int.Parse(offset), int.Parse(limit)),
            ["azureus-dht", "check", var network, var route, var node] => await engine.QueryAzureusDht(network, route, node, null, token),
            ["azureus-dht", "lookup", var network, var route, var node, var infoHash] => await engine.QueryAzureusDht(network, route, node, infoHash, token),
            ["azureus-dht", "suggest", var network, var route, var node, var infoHash] => await engine.SuggestBiglyBtSwarms(network, route, node, infoHash, token),
            ["biglybt-swarm", "preview", var selection] => engine.ReviewBiglyBtSwarm(ParseOptions<BiglyBtSwarmSelection>(selection)),
            ["biglybt-swarm", "queue", var selection] => await engine.QueueBiglyBtSwarm(ParseOptions<BiglyBtSwarmSelection>(selection), token),
            ["biglybt-swarm", "preview-batch", var batch] => engine.ReviewBiglyBtSwarmBatch(ParseOptions<BiglyBtSwarmBatchInput>(batch)),
            ["biglybt-swarm", "queue-batch", var batch] => await engine.QueueBiglyBtSwarmBatch(ParseOptions<BiglyBtSwarmBatchInput>(batch), token),
            ["biglybt-templates", "preview", var path] => await engine.ReviewBiglyBtTemplates(path, token),
            ["biglybt-templates", "import", var input] => await engine.ImportReviewedBiglyBtTemplates(ParseOptions<BiglyBtTemplateImportInput>(input), token),
            ["biglybt-import", var template] => await engine.ImportBiglyBtTemplates(template, token),
            ["biglybt-profile", "files", var profileFiles] => await Engine.PreviewBiglyBtProfileFiles(ParseOptions<BiglyBtProfileFileInput>(profileFiles), token),
            ["biglybt-profile", "review", var review] => await Engine.ReviewBiglyBtProfileSelection(ParseOptions<BiglyBtProfileQueueInput>(review), token),
            ["biglybt-profile", "preview", var profileFile] => await Engine.PreviewBiglyBtProfile(profileFile, 0, 50, token),
            ["biglybt-profile", "preview", var profileFile, var offset, var limit] =>
                await Engine.PreviewBiglyBtProfile(profileFile, int.Parse(offset), int.Parse(limit), token),
            ["biglybt-profile", "preview", var profileFile, var offset, var limit, "--revision", var revision] =>
                await Engine.PreviewBiglyBtProfile(profileFile, int.Parse(offset), int.Parse(limit), token, revision),
            ["biglybt-profile", "queue-json", var profile] => await engine.QueueBiglyBtProfile(ParseOptions<BiglyBtProfileQueueInput>(profile), token),
            ["biglybt-profile", "queue", var profileFile, ("saved" or "default") and var destinations, "--revision", var revision, .. var selected] =>
                await engine.QueueBiglyBtProfile(profileFile, selected.Select(ParseBiglyBtSelection).ToArray(), destinations == "saved", token, revision),
            ["biglybt-profile", "queue", var profileFile, ("saved" or "default") and var destinations, .. var selected] =>
                await engine.QueueBiglyBtProfile(profileFile, selected.Select(ParseBiglyBtSelection).ToArray(), destinations == "saved", token),
            ["biglybt-java"] => engine.GetSettings().BiglyBtJavaPath,
            ["biglybt-java", var path] => await engine.SaveBiglyBtJavaPath(path == "off" ? "" : path, token),
            _ => await Dispatch11(engine, args, token)
        };

    private static async Task<object?> Dispatch11(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["gopeed-manifests"] => engine.GopeedManifests(),
            ["integrations"] => engine.Integrations(),
            ["app-references", .. var words] => AppReferenceCatalog.Find(string.Join(" ", words)),
            ["app-options", .. var optionTerms] => LocalAppAudit.FindOption(string.Join(" ", optionTerms)),
            ["app-presets", .. var presetTerms] => AppSettingPreset.Find(string.Join(" ",presetTerms)),
            ["content-grants"] => engine.ContentGrants(),
            ["content-grants","run",var grantId] => await engine.RunContentGrant(grantId,token),
            ["content-grants","revoke",var grantId] => new {removed=engine.RevokeContentGrant(grantId)},
            ["local-users"] => LocalUsers.Status(),
            ["local-security"] => LocalUsers.SecurityPolicy(),
            ["file-reviews"] => engine.FileReviewSummary(),
            ["content-index"] => await engine.IndexCompletedContent(token),
            ["posting-simulation",var argumentpostingsimulation] => await engine.SimulatePosting(ParseOptions<PostingSimulationRequest>(argumentpostingsimulation),token),
            ["sharing-stop",var argumentsharingstop] => engine.ChangeSharingStop(ParseOptions<SharingStopRequest>(argumentsharingstop)),
            ["torrent-https",var argumenttorrenthttps] => engine.TorrentHttps(ParseOptions<TorrentHttpsRequest>(argumenttorrenthttps)),
            ["task-routes",var routeRequest] => engine.TaskRoutes(ParseOptions<TaskRouteRequest>(routeRequest)),
            ["local-ranges",var argumentlocalranges] => engine.LocalRanges(ParseOptions<LocalRangeRequest>(argumentlocalranges)),
            ["sharing-status",var sharingJob] => engine.SharingStatus(sharingJob),
            ["sharing-rules"] => engine.SharingRules(),
            ["sharing-rules","set",var editRule] => engine.ChangeSharingRule(ParseOptions<SharingEdit>(editRule)),
            ["recovery-options"] => engine.RecoveryOptions(),
            ["recovery-options",var recoveryJob] => engine.RecoveryOptions(recoveryJob),
            ["recovery-options","set",var recoveryRequest] => engine.ChangeRecoveryOptions(ParseOptions<RecoveryUpdate>(recoveryRequest)),
            ["content-export", var exportRequest] => await engine.ExportContent(ParseOptions<ContentExportRequest>(exportRequest), token),
            ["content-package", var packageRequest] => await engine.ContentPackage(ParseOptions<ContentPackageRequest>(packageRequest), token),
            ["media-bridge",var name] => engine.MediaBridge(new(name)),
            ["media-bridge",var name,var folder,var mapped] => engine.MediaBridge(new(name,folder,mapped)),
            ["media-service",var name] => await engine.MediaServiceCheck(name,token),
            ["media-import",var id,var target,var file,"confirm"] => await engine.ConfirmMediaImport(id,new(target,file,true),token),
            ["ui-map"] => DesktopGuide.Map(),
            ["ai-privacy"] => AiPreferences.Load(),
            ["text-collection",var collectionSearch] => ReadingCollection.Find(ParseOptions<CollectionRequest>(collectionSearch),token),
            ["transcript-find",var transcript] => MediaTranscript.Lookup(ParseOptions<TranscriptQuery>(transcript),token),
            ["ocr-languages"] => await OcrSearch.Languages(token),
            ["ocr-find",var ocrJson] => await OcrSearch.Find(ParseOptions<OcrFindRequest>(ocrJson),token),
            ["ai-compare",var targetDevice] => await LocalCompute.Compare(new(targetDevice),token),
            ["text-analysis","ask",var question,var sample] => LocalReading.Analyze(new("ask",sample,question),token),
            ["text-analysis","find",var query,var sample] => LocalReading.Analyze(new("find",sample,query)),
            ["text-analysis","summary",var sample] => LocalReading.Analyze(new("summary",sample)),
            ["ai-features"] => LocalAssistance.Features(),
            ["assist",var text] => Engine.Suggest(text),
            ["shortcuts"] => KeyboardGuide.List(),
            ["shortcuts",var area] => KeyboardGuide.List(area),
            ["actions"] => engine.ActionList(),
            ["actions",var filter] => engine.ActionList(filter),
            ["notices"] => engine.Notices(),
            ["notices","subscribed"] => engine.Notices(true),
            ["notices","set",var data] => engine.ConfigureNotices(ParseOptions<NoticePreferences>(data)),
            ["notices","mail"] => engine.NoticeMail(),
            ["notices","send",var seq,"confirm"] when long.TryParse(seq,out long number) => await engine.SendNotice(new(number,true),token),
            ["community"] => engine.Community(),
            ["community","home", var id] => engine.SelectCommunityHome(id == "off" ? null : id),
            ["bandwidth"] => engine.Bandwidth(),
            ["bandwidth","targets"] => engine.BandwidthTargets(),
            ["bandwidth","set",var revision,var direction,var scope,var key,var limit] =>
                engine.ChangeBandwidth(new(revision,direction,scope,key,int.Parse(limit))),
            ["bandwidth","set",var revision,var direction,var scope,var key,var limit,var weight] =>
                engine.ChangeBandwidth(new(revision,direction,scope,key,int.Parse(limit),int.Parse(weight))),
            ["bandwidth","remove",var revision,var direction,var scope,var key] =>
                engine.ChangeBandwidth(new(revision,direction,scope,key,Remove:true)),
            ["network-permissions"] => engine.NetworkActionSettings(),
            ["network-permissions","set",var revision,var network,var action,var allow] when allow is "true" or "false" =>
                engine.ChangeNetworkActions(new(revision,[new(network,action,allow=="true")])),
            ["network-actions"] => engine.SlotCapabilities(),
            ["content-slots", var id] => await engine.InspectContent(new(id), token),
            ["content-slots", var id, "search", var expected] => await engine.InspectContent(new(id, expected, true), token),
            ["content-metadata", var id, var expected, var route, .. var ids] =>
                await engine.ReviewContentMetadata(new(id, expected, route, ids), token),
            ["builtin-plugins"] => Engine.BuiltinPlugins(),
            ["builtin-routes"] => engine.BuiltinRoutes(),
            ["builtin-preview", var plugin, var route, var source] => await engine.PreviewBuiltin(new(plugin, source, route), token),
            ["builtin-queue-json", var input] => await engine.QueueBuiltin(ParseOptions<BuiltinQueueInput>(input), token),
            ["extension-inventory"] => engine.ExtensionInventory(),
            ["extension-verify-package", var id] => await engine.VerifyExtensionPackage(id, token),
            ["extension-history"] => engine.ExtensionHistory(),
            ["archive-extract", var input] => await engine.ExtractLocalArchive(ParseOptions<ArchiveExtractInput>(input), token),
            ["archive-preview", var input] => await engine.PreviewLocalArchive(ParseOptions<ArchivePreviewInput>(input), token),
            ["archive-task", var id] => engine.ArchiveWorkStatus(id),
            ["archive-task", var id, "plan"] => engine.PreviewArchiveWork(id),
            ["archive-task", var id, "attempt", var attemptId] => engine.ArchiveAttemptReceipt(id, attemptId),
            ["archive-task", var id, "stop"] => engine.ChangeArchiveWork(id, "stop"),
            ["archive-task", var id, "retry", .. var archiveOptions] => await RetryArchiveWork(engine, id, archiveOptions, token),
            ["archive-automation"] => engine.ArchiveAutomation(),
            ["archive-automation", "set", var options] => engine.UpdateArchiveAutomation(ParseOptions<ArchiveAutomationUpdate>(options)),
            ["gopeed-settings", var plugin] => engine.GopeedSettings(plugin),
            ["gopeed-settings", var plugin, var settingsFile] => await engine.SetGopeedSettingsFromFile(plugin, settingsFile, token),
            ["gopeed-preview", var archive, var url] => await engine.PreviewGopeed(archive, url, null, token),
            ["gopeed-preview", var archive, var url, var route] => await engine.PreviewGopeed(archive, url, route, token),
            ["extension-preview", var archive, var url, "--hold"] => await engine.PreviewExtensionTransfer(archive, url, null, token),
            ["extension-preview", var archive, var url, var route, "--hold"] => await engine.PreviewExtensionTransfer(archive, url, route, token),
            ["extension-preview", var archive, var url] => await engine.PreviewExtensionTransfer(archive, url, null, token, hold: false),
            ["extension-preview", var archive, var url, var route] => await engine.PreviewExtensionTransfer(archive, url, route, token, hold: false),
            ["extension-queue-json", var input] => await engine.QueueExtensionTransfer(ParseOptions<ExtensionQueueInput>(input), token),
            ["extension-queue", var archive, var url, var route, var index] => await engine.QueuePluginFiles(
                archive, url, route, [int.Parse(index, System.Globalization.CultureInfo.InvariantCulture)], null, token),
            ["extension-update-check", var plugin, var route, .. var channel] when channel is [] or ["--previews"] =>
                await engine.CheckPluginUpdate(plugin, route, channel.Length != 0, token),
            ["extension-update-install", var plugin, var route, var tag, var commit, .. var channel] when channel is [] or ["--previews"] =>
                await InstallCheckedPluginUpdate(engine, plugin, route, tag, commit, channel.Length != 0, token),
            ["gopeed-manifest-import", var path] => await engine.ImportGopeedManifests(path, token),
            ["gopeed-manifest", var manifest, var state] when state is "enable" or "disable" or "remove" =>
                engine.SetGopeedManifest(manifest, state == "remove" ? null : state == "enable"),
            ["gopeed-manifest-match", var link, .. var labels] when labels.Length <= 1 =>
                engine.MatchGopeedManifests(link, labels.FirstOrDefault()),
            ["search-add", var kind, var link, var source] => await engine.AddSearchHit(kind, link, source, token),
            ["search-text-preview", var text] => SearchText.Preview(text),
            _ => await Dispatch12(engine, args, token)
        };

    private static async Task<object?> Dispatch12(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["media-lookup-preview", var input] => engine.PreviewMediaLookup(ParseOptions<MediaLookupInput>(input)),
            ["media-lookup-start", var input] => engine.StartMediaLookup(ParseOptions<MediaLookupStart>(input)),
            ["search-sources"] => engine.SearchSources(),
            ["search-filtered", var filter] => await engine.SearchFiltered(ParseOptions<SearchQuery>(filter), token),
            ["search-presets"] => engine.SearchPresets(),
            ["search-presets", "save", var preset] => engine.SaveSearchPreset(ParseOptions<SearchPresetUpdate>(preset)),
            ["search-presets", "remove", var presetId, .. var revision] when revision.Length <= 1 => engine.RemoveSearchPreset(presetId, revision.SingleOrDefault()),
            ["search-presets", "start", var presetId] => engine.StartSearchPreset(presetId, new()),
            ["search-presets", "start", var presetId, var input] => engine.StartSearchPreset(presetId, ParseOptions<SearchPresetStart>(input)),
            ["search-runs"] => engine.SearchRuns(),
            ["search-runs", "start", var filter] => engine.StartSearchRun(ParseOptions<SearchQuery>(filter)),
            ["search-runs", "results", var id] => engine.SearchRunResults(id),
            ["search-runs", "results", var id, var offset, var limit] => engine.SearchRunResults(id, int.Parse(offset), int.Parse(limit)),
            ["search-runs", "results", var id, var offset, var limit, var revision] =>
                engine.SearchRunResults(id, int.Parse(offset), int.Parse(limit), long.Parse(revision)),
            ["search-runs", "hit", var id, var revision, var index] => engine.ReadSearchRunHit(id, long.Parse(revision), int.Parse(index)),
            ["search-runs", "hit", var id, var revision, var index, var source] =>
                engine.ReadSearchRunHit(id, long.Parse(revision), int.Parse(index), int.Parse(source)),
            ["search-runs", "plan", var selection] => await engine.PlanSearchRunDownload(ParseOptions<SearchRunTransferInput>(selection), token),
            ["search-runs", "queue", var selection] => await engine.QueueSearchRunDownload(ParseOptions<SearchRunTransferInput>(selection), token),
            ["search-runs", "legacy-plan", var input] => engine.PlanSearchRunLegacy(ParseOptions<SearchRunLegacyInput>(input)),
            ["search-runs", "legacy-download", var input] => await engine.DownloadSearchRunLegacy(ParseOptions<SearchRunLegacyInput>(input), token),
            ["search-runs", "stop", var id] => await engine.StopSearchRun(id),
            ["search-runs", "retry", var id, .. var sources] => engine.RetrySearchRun(id, sources.Length == 0 ? null : sources),
            ["search-plan-json", var input] => await engine.PlanSearchDownload(ParseOptions<SearchTransferInput>(input), token),
            ["search-queue-json", var input] => await engine.QueueSearchDownload(ParseOptions<SearchTransferInput>(input), token),
            ["search-plan", var kind, var link, var source, .. var category] when category.Length <= 1 =>
                await engine.PlanSearchDownload(kind, link, source, category.SingleOrDefault(), token),
            ["search-queue", var kind, var link, var source, var route, .. var category] when category.Length <= 1 =>
                await engine.QueueSearchDownload(kind, link, source, route, category.SingleOrDefault(), token),
            ["nzb-file", var service, var path] => await engine.NzbFile(service, path, token),
            ["nzb-handoff-json", var input] => await engine.SubmitExternalNzb(ParseOptions<ExternalNzbRequest>(input), token),
            ["nzb-link", var service, var link, .. var source] when source.Length <= 1 =>
                await engine.NzbLink(service, link, source.FirstOrDefault(), token),
            ["nzbget-jobs"] => engine.NzbGetJobs(),
            ["nzbget-sync", var trackingId] => await engine.RefreshNzbGetJob(trackingId, token),
            ["nzb-jobs"] => engine.ExternalNzbJobs(),
            ["nzb-job", var id] => engine.ExternalNzbJobById(id),
            ["nzb-handoff-receipt", var id] => engine.ExternalNzbReceipt(id),
            ["nzb-sync", var trackingId] => await engine.RefreshExternalNzbJob(trackingId, token),
            ["nzb-sync-batch", .. var trackingIds] => await engine.RefreshExternalNzbJobs(trackingIds, token),
            ["nzb-preview-sab-id", var trackingId, var externalId] => await engine.PreviewSabNzbLink(trackingId, externalId, token),
            ["nzb-link-sab-id", var trackingId, var externalId, "--revision", var revision] => await engine.LinkSabNzbJob(trackingId, externalId, token, revision),
            ["nzb-link-sab-id", var trackingId, var externalId] => await engine.LinkSabNzbJob(trackingId, externalId, token),
            ["debrid", var service, var link] => await engine.Debrid(service, link, token),
            ["torrent-send", var service, var link] => await engine.TorrentHandoff(service, link, token),
            ["torrent-send", var service, var link, "--paused"] => await engine.TorrentHandoff(service, link, token, paused: true),
            ["torrent-send", ..] => throw new FormatException("torrent-send <client> <link> [--paused]"),
            ["apps"] => engine.Apps(),
            ["app-assign", var exe, var profile, .. var options] when options.Length <= 2 => engine.AssignApp(exe, profile,
                options.Length > 0 ? int.Parse(options[0]) : 0, options.Length > 1 && bool.Parse(options[1])),
            ["app-launch", var id] => engine.LaunchApp(id),
            ["app-remove", var id] => engine.RemoveApp(id),
            ["torrent", .. var paths] when paths.Length > 0 => await engine.AddTorrentFiles(paths),
            ["run"] => await engine.RunUntilIdle(token),
            ["pause"] => engine.Queue(false),
            ["queue-stop"] => engine.PauseActiveQueue(),
            ["queue-stop-after", var id] => engine.StopAfterTask(id == "off" ? null : id),
            ["job", "pause" or "retry" or "resume" or "remove", var id] => engine.JobAction(id, args[1]),
            ["job", "remove-files", var id] => engine.DeleteOwnedTaskOutput(id),
            ["jobs-do", "pause" or "resume" or "remove", .. var ids] => engine.TaskBatchAction(ids, args[1]),
            ["import", .. var paths] when paths.Length > 0 => await engine.ImportFiles(paths),
            ["import-text", var content] => engine.Import([(content, "stdin.txt")]),
            ["source", var link] => await engine.ImportSource(link),
            ["sources"] => Engine.Sources,
            ["probe"] => await engine.Probe(null),
            ["probe", var id] => await engine.Probe(id),
            ["probe-many", "ping" or "speed", .. var ids] => await engine.ProbeProfiles(
                ids.Length == 0 ? null : ids, speed: args[1] == "speed", cancellation: token),
            ["egress"] => await engine.Probe(null, exitAddress: true),
            ["egress", var id] => await engine.Probe(id, exitAddress: true),
            ["profile", "enable" or "disable" or "remove", var id] => engine.ProfileAction(id, args[1]),
            ["profile", "rename", var id, var name] => engine.RenameProfile(id, name),
            ["profile", "enable-healthy"] => engine.EnableHealthy(),
            ["profile-country", var profile, var country] => engine.ProfileCountry(profile, country),
            ["usenet-status"] => engine.UsenetStatus(),
            ["usenet-sessions"] => engine.UsenetSessionUsage(),
            ["usenet-config", var host, var port, var user, var credential, var route] =>
                engine.ConfigureUsenet(host, int.Parse(port), user, await ReadCredential(credential, token), route),
            ["usenet-check"] => await engine.CheckUsenet(token),
            ["usenet-fills"] => engine.UsenetFills(),
            ["nzb-public-indexers"] => engine.PublicNzbIndexers(),
            ["nzb-public-set", var publicId, var enabled] => engine.SetPublicNzbIndexer(publicId, bool.Parse(enabled)),
            ["nzb-indexer-check", var indexerName] => await engine.CheckNzbIndexer(indexerName, token),
            ["usenet-fill-status"] => engine.UsenetFillStatus(),
            ["usenet-fill-config", var host, var port, var user, var credential, var route, var connections] =>
                engine.ConfigureUsenetFill(host, int.Parse(port), user, await ReadCredential(credential, token), route, int.Parse(connections)),
            ["usenet-fill-check"] => await engine.CheckUsenetFill(token),
            ["usenet-fill-check", var fillId] => await engine.CheckUsenetFill(fillId, token),
            ["usenet-fill-disable"] => engine.DisableUsenetFill(),
            ["usenet-preview", var path] => await Engine.PreviewLocalNzb(Path.GetFullPath(path), token),
            ["usenet-file", var path] => await engine.AddLocalNzb(path, token),
            ["usenet-file", var path, "--paused"] => await engine.AddLocalNzb(path, token, paused: true),
            ["usenet-file", var path, "--sha256", var sha] => await engine.AddLocalNzb(path, token, sha),
            ["usenet-file", var path, "--sha256", var sha, "--paused"] => await engine.AddLocalNzb(path, token, sha, paused: true),
            ["usenet-articles", var path, "--sha256", var sha] => await engine.CheckLocalNzbArticles(path, token, sha),
            ["usenet-articles", var path] => await engine.CheckLocalNzbArticles(path, token),
            ["diagnose", var route, .. var baseline] when baseline.Length <= 1 =>
                await engine.Diagnose(route, baseline.FirstOrDefault(), token),
            ["service-checks", var route] => await engine.CheckDiagnosticServices(route, token),
            ["torrent-udp-check", var route] => await engine.CheckTorrentUdp(route, token),
            ["torrent-ingress-check", var route] => await engine.CheckIncomingPeer(route, null, token),
            ["torrent-ingress-check", var route, var observer] => await engine.CheckIncomingPeer(route, observer, token),
            ["torrent-dht-check", var route] => await engine.CheckTorrentDht(route, token),
            ["torrent-dht-check", .. var routes] => await engine.CheckTorrentDhtRoutes(routes, token),
            ["torrent-scrape", var id, var tracker] => await engine.ScrapeTaskTracker(id, tracker, token),
            _ => await Dispatch13(engine, args, token)
        };

    private static async Task<object?> Dispatch13(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["torrent-second-route", var id] => engine.TorrentSecondRoute(id),
            ["torrent-second-route", var id, var route] => engine.SetTorrentSecondRoute(id, route == "off" ? null : route),
            ["torrent-route-activity", var id] => engine.TorrentRouteActivity(id),
            ["torrent-seeding", var id] => engine.TorrentSeeding(id),
            ["torrent-seeding", var id, var minutes, var upload] => engine.ConfigureTorrentSeeding(id, int.Parse(minutes), int.Parse(upload)),
            ["torrent-seeding", var id, var minutes, var upload, var ratio] => engine.ConfigureTorrentSeeding(id, int.Parse(minutes), int.Parse(upload), int.Parse(ratio)),
            ["torrent-auto-seeding"] => TorrentAutoSeeding(engine),
            ["torrent-auto-seeding", var minutes, var upload] => TorrentAutoSeeding(engine, int.Parse(minutes), int.Parse(upload)),
            ["torrent-auto-seeding", var minutes, var upload, var ratio] => TorrentAutoSeeding(engine, int.Parse(minutes), int.Parse(upload), int.Parse(ratio)),
            ["torrent-incoming"] => TorrentIncoming(engine),
            ["torrent-incoming", "on"] => TorrentIncoming(engine, true),
            ["torrent-incoming", "on", var route] => TorrentIncoming(engine, true, route),
            ["torrent-incoming", "off"] => TorrentIncoming(engine, false),
            ["torrent-create", var source, var destination, .. var trackers] =>
                await Engine.CreateTorrent(source, destination, trackers, false, token),
            ["dlc-check", var file, var route] => new { links = (await engine.ReadDlc(file, token, route)).Length },
            ["route-services", "--nntp", var server, var newsPort, .. var routes] =>
                await engine.CheckRouteServices(routes, token, server, int.Parse(newsPort)),
            ["route-services", .. var routes] => await engine.CheckRouteServices(routes, token),
            ["route-services-interval"] => engine.IdleServiceProbeMinutes(),
            ["route-services-interval", var minutes] => engine.SetIdleServiceProbeMinutes(int.Parse(minutes)),
            ["tracker-sources"] => engine.TorrentTrackerSources(),
            ["connection-sources"] => engine.ConnectionSources(),
            ["connection-sources", "configured"] => engine.ConnectionSources(includeReference: false),
            ["connection-export", var catalog] => engine.ExportConnectionCatalog(catalog),
            ["opennap", "status" or "upload-options"] => engine.OpenNapView(),
            ["opennap", "uploads"] => engine.OpenNapUploads(),
            ["opennap", "uploads-json", var query] => engine.QueryOpenNapUploads(ParseOptions<OpenNapUploadQuery>(query)),
            ["opennap", "upload", var id] => engine.OpenNapUpload(id),
            ["opennap", "cancel-upload", var id] => new { cancelled = engine.CancelOpenNapReservation(id) },
            ["opennap", "stop-upload", var id] => new { stopRequested = engine.StopOpenNapUpload(id) },
            ["opennap", "uploads", var offset, var limit] => engine.OpenNapUploads(int.Parse(offset), int.Parse(limit)),
            ["opennap", "send", var endpoint, var nick, var room, var message, .. var password] when password.Length <= 1 =>
                await engine.SendOpenNapRoomMessage(endpoint, nick, password.Length == 0 ? engine.OpenNapOwnPassword(endpoint) :
                    await ReadProfilePassword(password[0], token), room, message, token),
            ["opennap", "upload-options", var perUser, var rate] => engine.ChangeOpenNapUploadOptions(new(int.Parse(perUser), int.Parse(rate))),
            ["opennap", "share", var path] => await engine.OpenNapShareFile(path, token),
            ["opennap", "unshare", var name] => engine.OpenNapRemoveFile(name),
            ["opennap", "search", var endpoint, var nick, var query] => await engine.SearchOpenNap(endpoint, nick, null, query, token),
            ["opennap", "downloads"] => engine.OpenNapDownloads(new()),
            ["opennap", "downloads", var options] => engine.OpenNapDownloads(ParseOptions<OpenNapDownloadQuery>(options)),
            ["opennap", "download-receipt", var id] => engine.OpenNapDownloadReport(id),
            ["opennap", "download-preview", var input] => engine.PreviewOpenNapDownload(ParseOptions<OpenNapDownloadInput>(input)),
            ["opennap", "download", var input, .. var secret] when secret.Length <= 1 =>
                await engine.DownloadSelectedOpenNap(ParseOptions<OpenNapDownloadInput>(input), token,
                    secret.Length == 0 ? null : await ReadProfilePassword(secret[0], token)),
            ["opennap", "wsx", "preview", var path] => await engine.PreviewWinMxWsx(path, false, token),
            ["opennap", "wsx", "preview", var path, "--include-ip"] => await engine.PreviewWinMxWsx(path, true, token),
            ["opennap", "wsx", "import", var path, var hash, "--include-ip", .. var lines] =>
                await engine.ImportWinMxWsx(path, hash, lines.Select(int.Parse).ToArray(), true, token),
            ["opennap", "wsx", "import", var path, var hash, .. var lines] =>
                await engine.ImportWinMxWsx(path, hash, lines.Select(int.Parse).ToArray(), false, token),
            ["opennap", "wsx", "list"] => engine.OpenNapServers(),
            ["opennap", "wsx", "history"] => engine.WinMxWsxImports(),
            ["opennap", "wsx", "import-reviewed", var input] => await engine.ImportWinMxWsx(ParseOptions<WinMxWsxImportRequest>(input), token),
            ["opennap", "wsx", "export-preview", var input] => engine.PreviewWinMxWsxExport(ParseOptions<WinMxWsxExportInput>(input)),
            ["opennap", "wsx", "export", var input] => await engine.ExportWinMxWsx(ParseOptions<WinMxWsxExportInput>(input), token),
            ["opennap", "wsx", "remove", var server] => new { removed = engine.RemoveOpenNapServer(server) },
            ["opennap", "wsx", "meta", var server] => await engine.ResolveOpenNapMetaServer(server, token),
            ["opennap", "browse", var endpoint, var nick, var user] =>
                await engine.BrowseOpenNap(endpoint, nick, engine.OpenNapOwnPassword(endpoint), user, token),
            ["opennap", "presence", var endpoint, var nick, .. var users] =>
                await engine.OpenNapPresenceSnapshot(endpoint, nick, engine.OpenNapOwnPassword(endpoint), users, token),
            ["opennap", "rooms", var endpoint, var nick] =>
                await engine.OpenNapRooms(endpoint, nick, engine.OpenNapOwnPassword(endpoint), token),
            ["opennap", "rooms", var endpoint, var nick, var room] =>
                await engine.OpenNapRoomMembers(endpoint, nick, engine.OpenNapOwnPassword(endpoint), room, token),
            ["winmx", "wpn", "status"] => engine.GetWinMxWpnStatus(),
            ["ares","dht","list"] => engine.DiscoverySummary(Engine.AresDhtRole),
            ["ares","dht","bootstrap",var id] => (await engine.QueryAresDht(id,token)).Summary(),
            ["ares","dht","bootstrap",var id,"--addresses"] => await engine.QueryAresDht(id,token),
            ["ares","dht","sources",var id,var hash] => (await engine.QueryAresDhtSources(id,hash,token)).Summary(),
            ["ares","dht","sources",var id,var hash,"--addresses"] => await engine.QueryAresDhtSources(id,hash,token),
            ["winmx", "wpn", "caches"] => engine.DiscoverySummary(Engine.WinMxCacheRole),
            ["winmx", "wpn", "cache", var cacheId, var port] when int.TryParse(port,out int cachePort) =>
                (await engine.QueryWinMxCache(cacheId,cachePort,token)).Summary(),
            ["winmx", "wpn", "cache", var cacheId, var port, "--addresses"] when int.TryParse(port,out int selectedPort) =>
                await engine.QueryWinMxCache(cacheId,selectedPort,token),
            ["winmx", "wpn", "operation", var id] => engine.WinMxWpnOperation(id),
            ["winmx", "wpn", "stop", var id] => engine.StopWinMxWpnOperation(id),
            ["winmx", "wpn", "config"] => engine.GetWinMxWpnSettings(),
            ["winmx", "wpn", "config", "on", var primary, var nick] => engine.SetWinMxWpnSettings(true, primary, nick),
            ["winmx", "wpn", "config", "off"] => engine.SetWinMxWpnSettings(false),
            ["winmx", "wpn", "check"] => await engine.CheckWinMxWpn(token),
            ["winmx", "wpn", "search", var query] => await engine.SearchWinMxWpn(query, token),
            ["winmx", "wpn", "search", var query, "--grouped"] => await engine.SearchWinMxWpnGroups(query, token),
            ["winmx", "wpn", "rooms"] => await engine.WinMxWpnRooms(token),
            ["winmx", "wpn", "preview", var options] => engine.PreviewWinMxWpnDownload(ParseOptions<WinMxWpnDownloadInput>(options)),
            ["winmx", "wpn", "download", var options] => await engine.DownloadWinMxWpn(ParseOptions<WinMxWpnDownloadInput>(options), token),
            ["winmx", "wpn", "verify", var options] => await Engine.VerifyWinMxWpnFile(ParseOptions<WinMxWpnVerifyInput>(options), token),
            ["winmx", "chat", "status"] => engine.WinMxChatStatus(),
            ["winmx", "chat", "status", var after] when long.TryParse(after, out long sequence) => engine.WinMxChatStatus(sequence),
            ["winmx", "chat", "join", var room] => engine.JoinWinMxChat(room),
            ["winmx", "chat", "send", var session, var message] => engine.QueueWinMxChat(session, message),
            ["winmx", "chat", "send", var session, var message, var delivery] => engine.QueueWinMxChat(session, message, delivery),
            ["winmx", "chat", "delivery", var session, var delivery] => engine.WinMxChatDelivery(session, delivery),
            ["winmx", "chat", "leave", var session] => await engine.LeaveWinMxChat(session),
            ["ares", "inspect", var arlnk] => AresLink.Preview(arlnk),
            ["fasttrack", "config"] => engine.GetFastTrackSettings(),
            ["fasttrack", "config", "on"] => engine.SetFastTrackSettings(true),
            ["fasttrack", "config", "on", var supernode] => engine.SetFastTrackSettings(true, supernode),
            ["fasttrack", "config", "on", var supernode, var nickname] => engine.SetFastTrackSettings(true, supernode, nickname),
            ["fasttrack", "config", "off"] => engine.SetFastTrackSettings(false),
            ["fasttrack", "status"] => engine.GetFastTrackStatus(),
            ["fasttrack", "verify", var input] => await Engine.VerifyFastTrackFile(ParseOptions<FastTrackVerifyInput>(input), token),
            ["fasttrack", "check"] => await engine.CheckFastTrack(token),
            ["fasttrack", "search", var fastQuery] => await engine.SearchFastTrack(fastQuery, null, token),
            ["fasttrack", "search", var fastQuery, var realm] => await engine.SearchFastTrack(fastQuery, realm, token),
            ["fasttrack", "locate", var fastReference] => await engine.LocateFastTrack(fastReference, token),
            ["fasttrack", "queue", var queuedFastTrack] => await engine.QueueFastTrack(queuedFastTrack, token),
            ["fasttrack", "queue", var queuedFastTrack, "--sha256", var sha] => await engine.QueueFastTrack(queuedFastTrack, token, sha256: sha),
            ["fasttrack", "inspect", var legacyLink] => FastTrackLink.Preview(legacyLink),
            ["fasttrack", "inspect-export", var legacyExport] => FastTrackLink.PreviewExport(legacyExport),
            ["fasttrack", "inspect-export-file", var legacyExportFile] => await FastTrackLink.PreviewExportFile(legacyExportFile, token),
            ["fasttrack", "import-preview", var path] => await Engine.PreviewFastTrackImport(path, token),
            ["fasttrack", "import-queue", var input] => await engine.QueueFastTrackImport(ParseOptions<FastTrackImportInput>(input), token),
            ["fasttrack", "inspect-dat", var legacyDat] => await FastTrackDat.PreviewFile(legacyDat, token),
            ["fasttrack", "inspect-ip-filter", var ipFilterPath] => await LegacyIpFilter.PreviewFile(ipFilterPath, token),
            ["fasttrack", "identify-file", var identifyPath] => await FastTrackIdentity.ReadFile(identifyPath, token),
            _ => await Dispatch14(engine, args, token)
        };

    private static async Task<object?> Dispatch14(Engine engine, string[] args, CancellationToken token) =>
        args switch
        {
            ["ares", "config"] => engine.GetAresSettings(),
            ["ares", "config", "on", var supernode, var nick] => engine.SetAresSettings(true, supernode, nick),
            ["ares", "config", "off"] => engine.SetAresSettings(false),
            ["ares", "check"] => await engine.CheckAresSupernode(token),
            ["ares", "select-sources", var input] => Engine.SelectAresSources(ParseOptions<AresSourceSelection>(input)),
            ["ares", "queue-selected", var input] => await engine.QueueAresSourceSelection(ParseOptions<AresSourceSelection>(input), token),
            ["ares", "verify", var input] => await Engine.VerifyAresFile(ParseOptions<AresFileVerifyInput>(input), token),
            ["ares", "search", var term] => await engine.SearchAres(term, token),
            ["ares", "resolve", var link, .. var term] when term.Length <= 1 => await engine.FindAresFileSources(link, term.FirstOrDefault(), token),
            ["ares", "chat", "status"] => engine.AresChatStatus(),
            ["ares", "chat", "status", var after] when long.TryParse(after, out long sequence) => engine.AresChatStatus(sequence),
            ["ares", "chat", "join", var arlnk] => engine.JoinAresChat(arlnk),
            ["ares", "chat", "send", var session, var message] => engine.QueueAresChat(session, message),
            ["ares", "chat", "send", var session, var message, var delivery] => engine.QueueAresChat(session, message, delivery),
            ["ares", "chat", "delivery", var session, var delivery] => engine.AresChatDelivery(session, delivery),
            ["ares", "chat", "leave", var session] => await engine.LeaveAresChat(session),
            ["connection-routes"] => engine.ConnectionRoutes(),
            ["connection-jobs"] => engine.ConnectionTaskSourceRows(),
            ["tracker-library"] => engine.TorrentTrackerLibrary(),
            ["torrent-trackers", var torrentJob] => engine.TaskTrackers(torrentJob),
            ["torrent-trackers", var torrentJob, "review"] => engine.ReviewTaskTrackers(torrentJob),
            ["torrent-trackers", var torrentJob, "review", var update] =>
                engine.ReviewTaskTrackers(torrentJob, ParseOptions<TorrentTrackerReviewInput>(update)),
            ["torrent-trackers", var torrentJob, "apply-review", var update] =>
                engine.ReviewTaskTrackers(torrentJob, ParseOptions<TorrentTrackerReviewInput>(update), apply: true),
            ["torrent-trackers", var torrentJob, "set", .. var addresses] => engine.SetTaskTrackers(torrentJob, addresses),
            ["torrent-trackers", var torrentJob, "reset"] => engine.SetTaskTrackers(torrentJob, null),
            ["torrent-trackers", var torrentJob, "activity"] => engine.TaskTrackerActivity(torrentJob),
            ["torrent-trackers", var torrentJob, "announce", var tracker] => await engine.ReannounceTaskTracker(torrentJob, tracker, token),
            ["tracker-import-torrents", .. var torrentFiles] when torrentFiles.Length > 0 =>
                await engine.ImportTorrentTrackers(torrentFiles, token),
            ["tracker-source-add", var address, var sourceRoute, var mode] when mode is "manual" or "daily" =>
                engine.AddTorrentTrackerSource(address, sourceRoute == "auto" ? null : sourceRoute, mode == "daily"),
            ["tracker-source-refresh", var sourceId] => await engine.RefreshTorrentTrackerSource(sourceId, token),
            ["tracker-source-remove", var sourceId] => DropTrackerSource(engine, sourceId),
            ["torrent-udp-check", var route, "dht" or "tracker", var host, var udpPort] =>
                await engine.CheckTorrentUdp(route, token, args[2], host, int.Parse(udpPort)),
            ["service-check", var route, var target] => await engine.CheckService(route, target, token),
            ["speed-test", var direction, var quantity, var count, .. var route] when route.Length <= 1 =>
                await engine.MeasureSpeed(direction, int.Parse(quantity), int.Parse(count), route.FirstOrDefault(), token),
            ["speed-reset"] => engine.ResetSpeed(),
            ["subscription-import", var route, var uri] => await engine.ImportSubscription(uri, route, token),
            ["subscription-id-reset"] => engine.ResetSubscriptionId(),
            ["export-protected", var id, var password, var output] =>
                await WriteProtected(engine, id, await ReadProfilePassword(password, token), output, token),
            ["import-protected", var path, var password] =>
                await engine.ImportProtectedFile(path, await ReadProfilePassword(password, token), token),
            ["export", var id] => engine.Export(id, true),
            ["export", var id, "config"] => engine.Export(id, false),
            ["set", "direct", "true", "--allow-public-ip"] => Set(engine, "direct", "true"),
            ["set", "direct", var value] when bool.TryParse(value, out var direct) && direct =>
                throw new FormatException(I18n.Diagnostic("Direct traffic reveals your public IP. Confirm with set direct true --allow-public-ip.", "926ea9f72028")),
            ["set", var key, var value] => Set(engine, key, value),
            ["endpoint", var host, var ip] => Endpoint(engine, host, ip),
            ["relay", var id] => Relay(engine, id),
            ["limit", var host, var value] => Limit(engine, host, value),
            _ => throw new FormatException(I18n.Diagnostic("Unknown command or false arguments. See schema.", "1fb52d6f2979"))
        };

    public static async Task<Reply> OpenBiglyBtChatLocally(string[] arguments, CancellationToken token)
    {
        try { return new(true, await OpenBiglyBtChat(arguments, token)); }
        catch (Exception error) when (error is IOException or FormatException or OverflowException)
        { return CommandFailure(error); }
    }

    private static Task<BiglyBtChatHandoff> OpenBiglyBtChat(string[] arguments, CancellationToken token) => arguments switch
    {
        [var link] => BiglyBtChat.Open(link, BiglyBtChat.DefaultPort, token),
        [var link, var port] => BiglyBtChat.Open(link, int.Parse(port), token),
        [var link, var port, "--revision", var revision] => BiglyBtChat.Open(link, int.Parse(port), token, revision),
        _ => throw new FormatException(I18n.Diagnostic("Enter the chat link and optionally the local BiglyBT port and revision.", "afeb742f82e8"))
    };

    public static async Task<Reply> ExtractSavedArchive(string json, CancellationToken token)
    {
        try { return new(true, await Engine.ExtractSavedArchive(ParseOptions<ArchiveExtractInput>(json), token)); }
        catch (Exception error) when (error is FormatException or IOException or InvalidOperationException or UnauthorizedAccessException)
        { return CommandFailure(error); }
    }

    public static async Task<Reply?> ReadSavedQuery(string[] args, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            object? result = args switch
            {
                ["status"] => PublicStatus(Engine.SavedSnapshot()),
                ["job-decision", var id] => Engine.SavedTaskDetails(id).Decision,
                ["services"] => Engine.SavedServices(),
                ["service-presets"] => Engine.ServicePresets(),
                ["usenet-status"] => Engine.SavedUsenetStatus(),
                ["usenet-sessions"] => Engine.SavedUsenetSessionUsage(),
                ["search-sources"] => Engine.GetSavedSearchSources(),
                ["search-presets"] => Engine.SavedSearchPresets(),
                ["extension-verify-package", var id] => await Engine.VerifySavedExtensionPackage(id, token),
                ["accounts"] => Engine.SavedAccounts(),
                ["hoster-rules"] => Engine.SavedHosterRules(),
                ["hoster-rules", "export"] => new HosterRulesFile(1, Engine.SavedHosterRules()),
                ["tasks"] => Engine.ListSavedTasks(),
                ["tasks", var status] => Engine.ListSavedTasks(status),
                ["task", var id] => Engine.SavedTaskDetails(id),
                ["task-transport", var id, var runId] => Engine.SavedDownloadTransportReceipt(id, runId),
                ["usenet-attempt", var id, var attemptId] => Engine.SavedUsenetAttemptReceipt(id, attemptId),
                ["archive-task", var id, "plan"] => Engine.PreviewSavedArchiveWork(id),
                ["archive-task", var id, "attempt", var attemptId] => Engine.SavedArchiveAttemptReceipt(id, attemptId),
                ["task-statistics", var id] => Engine.SavedTaskStatistics(id),
                ["torrent-diagnostics", var id] => Engine.SavedTorrentDiagnostics(id),
                ["torrent-verification", var id, var runId] => Engine.SavedTorrentVerificationReceipt(id, runId),
                ["limewire-upload", "preview", var review] => await Engine.PreviewSavedLimeWireUpload(ParseOptions<LimeWireUploadReviewInput>(review), token),
                ["ed2k-diagnostics", var id] => Engine.SavedEd2kDiagnosticStatus(id),
                ["ed2k-verification", var id, var runId] => Engine.SavedEd2kVerificationReceipt(id, runId),
                ["gnutella-transfer", var id, var runId] => Engine.SavedGnutellaRunReceipt(id, runId),
                ["ares-transfer", var id, var runId] => Engine.SavedAresRunReceipt(id, runId),
                ["fasttrack-transfer", var id, var runId] => Engine.SavedFastTrackRun(id, runId),
                ["fasttrack", "import-preview", var path] => await Engine.PreviewFastTrackImport(path, token),
                ["ares", "select-sources", var input] => Engine.SelectAresSources(ParseOptions<AresSourceSelection>(input)),
                ["ares", "verify", var input] => await Engine.VerifyAresFile(ParseOptions<AresFileVerifyInput>(input), token),
                ["azureus-dht", "receipt", var receiptId] => Engine.SavedAzureusDhtReceipt(receiptId),
                ["azureus-dht", "suggestions", var input] => Engine.SavedBiglyBtStoredSuggestions(ParseOptions<BiglyBtStoredSuggestionQuery>(input)),
                ["azureus-dht", "history"] => Engine.SavedAzureusDhtReceipts(),
                ["azureus-dht", "history-json", var history] => Engine.SavedAzureusDhtReceipts(ParseOptions<AzureusDhtHistoryQuery>(history)),
                ["azureus-dht", "history", var offset, var limit] => Engine.SavedAzureusDhtReceipts(int.Parse(offset), int.Parse(limit)),
                ["task-events"] => Engine.SavedTaskEvents(0, 250),
                ["biglybt-swarm", "preview", var selection] => Engine.PreviewBiglyBtSwarm(ParseOptions<BiglyBtSwarmSelection>(selection)),
                ["biglybt-swarm", "preview-batch", var batch] => Engine.PreviewSavedBiglyBtSwarmBatch(ParseOptions<BiglyBtSwarmBatchInput>(batch)),
                ["content-categories"] => Engine.SavedContentCategories(),
                ["winmx", "wpn", "verify", var options] => await Engine.VerifyWinMxWpnFile(ParseOptions<WinMxWpnVerifyInput>(options), token),
                ["library"] => Engine.SavedLibraryDownloads(),
                ["library", var filter] => Engine.SavedLibraryDownloads(ParseOptions<LibraryQuery>(filter)),
                ["media-lookup-preview", var input] => Engine.PreviewSavedMediaLookup(ParseOptions<MediaLookupInput>(input)),
                ["profile-lists"] => Engine.SavedProfileLists(),
                ["profile-list-preview-json", var input] => await Engine.PreviewSavedProfileList(ParseOptions<ProfileListPreviewInput>(input), token),
                ["profile-list-preview", var id] => await Engine.PreviewSavedProfileList(new(Id: id), token),
                ["profile-list-file-preview", var file] => await Engine.PreviewSavedProfileList(new(Path: file), token),
                ["profile-lists", var listId] => Engine.SavedProfileListDetails(listId),
                ["profile-list-run", var listId, var runId] => Engine.SavedProfileListRunReceipt(listId, runId),
                ["opennap", "downloads"] => Engine.SavedOpenNapDownloads(new()),
                ["opennap", "downloads", var options] => Engine.SavedOpenNapDownloads(ParseOptions<OpenNapDownloadQuery>(options)),
                ["opennap", "download-receipt", var id] => Engine.SavedOpenNapDownloadReport(id),
                ["opennap", "download-preview", var input] => Engine.PreviewSavedOpenNapDownload(ParseOptions<OpenNapDownloadInput>(input)),
                ["queue-batch", var id] => Engine.SavedQueueBatchReceipt(id),
                ["link-inspection-history"] => Engine.SavedLinkInspections(),
                ["link-inspection-history", var id] => Engine.SavedLinkInspectionById(id),
                ["library-views"] => Engine.SavedLibraryViews(),
                ["library-views", "run", var id, .. var page] when page.Length <= 1 =>
                    Engine.RunSavedLibraryView(id, page.Length == 1 ? ParseOptions<LibraryViewPage>(page[0]) : null),
                ["package-rules"] => Storage.Read().PackageRules.ToArray(),
                ["package-rules", "preview-json", var preview] =>
                    await Engine.PreviewSavedPackageRule(ParseOptions<PackageRulePreviewInput>(preview), token),
                ["package-rules", "preview", var link, .. var categories] when categories.Length <= 1 =>
                    await Engine.PreviewSavedPackageRule(new(link, categories.SingleOrDefault()), token),
                ["package-rules", "validate", var path] => Engine.ParseSavedPackageRules(await ReadPackageRules(path, token)),
                ["tor-share", "receipt", var id] => Engine.SavedTorShareReceipt(id),
                ["tor-share", "history"] => Engine.SavedTorShareHistory(),
                ["tor-share", "history", var jobId] => Engine.SavedTorShareHistory(jobId),
                ["tor-share", "preview", var input] => Engine.PreviewSavedTorShare(ParseOptions<TorShareInput>(input)),
                ["limewire-status"] => Engine.SavedLimeWireStatus(),
                ["limewire-upload", "history"] => Engine.SavedLimeWireUploadHistory(),
                ["limewire-upload", "history", var jobId] => Engine.SavedLimeWireUploadHistory(jobId),
                ["limewire-upload", "receipt", var runId] => Engine.SavedLimeWireUploadReceipt(runId),
                ["limewire-pending"] => Engine.SavedLimeWirePendingUploads(),
                ["limewire-recover-preview", var path, var cloudId] => Engine.PreviewSavedLimeWireRecovery(Path.GetFullPath(path), cloudId),
                ["limewire-recover", var path, var cloudId, "--revision", var revision] =>
                    Engine.SavedLimeWireRecoveryReplay(Path.GetFullPath(path), cloudId, revision),
                ["browser-capture-policy"] => Storage.Read().BrowserDownloadCapture,
                ["browser-capture-history"] => Engine.SavedBrowserCaptureReceipts(),
                ["browser-capture-history", var id] => Engine.SavedBrowserCaptureReceiptById(id),
                ["browser-capture-dismiss", var id] => new BrowserCaptureDismissal(Engine.SavedBrowserCaptureReceiptById(id), false, true),
                ["browser-capture-preview", var target] => Engine.PreviewSavedBrowserCapture(target),
                ["btsearch-templates"] => Engine.SavedBtSearchTemplates(),
                ["btsearch-routes"] => Engine.SavedBtSearchRoutes(),
                ["i2p-torrent", "seeds"] => Engine.GetSavedI2pTorrentSeeds(),
                ["biglybt-profile", "files", var profileFiles] => await Engine.PreviewBiglyBtProfileFiles(ParseOptions<BiglyBtProfileFileInput>(profileFiles), token),
                ["biglybt-profile", "review", var review] => await Engine.ReviewBiglyBtProfileSelection(ParseOptions<BiglyBtProfileQueueInput>(review), token),
                ["i2p-torrent", "seed-receipt", var id] => Engine.SavedI2pSeedReceipt(id),
                ["hls-run", var id, var runId] => Engine.SavedHlsRun(id, runId),
                ["i2p-torrent", "download-receipt", var id, var runId] => Engine.SavedI2pTorrentDownloadReceipt(id, runId),
                ["i2p-torrent", "seed-history"] => Engine.GetSavedI2pSeedHistory(),
                ["i2p-torrent", "seed-history-query", var query] => Engine.QuerySavedI2pSeedHistory(ParseOptions<I2pSeedHistoryQuery>(query)),
                ["i2p-torrent", "seed-history", var id] => Engine.GetSavedI2pSeedHistory(id == "all" ? null : id),
                ["i2p-torrent", "seed-history", var id, var offset, var limit] =>
                    Engine.GetSavedI2pSeedHistory(id == "all" ? null : id, int.Parse(offset), int.Parse(limit)),
                ["i2p-torrent", "seed-status", var id] => Engine.GetSavedI2pTorrentSeeding(id),
                ["gnutella-shares", "verify", var id] => await Engine.CheckSavedGnutellaShare(id, token),
                ["gnutella-shares", "publications"] => Engine.SavedGnutellaPublications(new()),
                ["gnutella-shares", "publications", var query] => Engine.SavedGnutellaPublications(ParseOptions<GnutellaPublicationQuery>(query)),
                ["gnutella-shares", "publication", var id] => Engine.SavedGnutellaPublication(id),
                ["gnutella-shares", "uploads"] => Engine.SavedGnutellaUploads(),
                ["gnutella-shares", "upload", var id] => Engine.SavedGnutellaUpload(id),
                ["gnutella-shares", "uploads", var offset, var limit] => Engine.SavedGnutellaUploads(int.Parse(offset), int.Parse(limit)),
                ["winmx", "wpn", "operation", var id] => Engine.SavedWinMxWpnOperation(id),
                ["fasttrack", "verify", var input] => await Engine.VerifyFastTrackFile(ParseOptions<FastTrackVerifyInput>(input), token),
                ["winmx", "wpn", "preview", var options] => Engine.PreviewSavedWinMxWpnDownload(ParseOptions<WinMxWpnDownloadInput>(options)),
                ["opennap", "wsx", "history"] => Engine.SavedWinMxWsxImports(),
                ["opennap", "wsx", "preview", var path] => await Engine.PreviewSavedWinMxWsx(path, false, token),
                ["opennap", "wsx", "preview", var path, "--include-ip"] => await Engine.PreviewSavedWinMxWsx(path, true, token),
                ["opennap", "wsx", "export-preview", var input] => Engine.PreviewSavedWinMxWsxExport(ParseOptions<WinMxWsxExportInput>(input)),
                ["opennap", "uploads"] => Engine.SavedOpenNapUploads(),
                ["opennap", "uploads-json", var query] => Engine.QuerySavedOpenNapUploads(ParseOptions<OpenNapUploadQuery>(query)),
                ["opennap", "upload", var id] => Engine.SavedOpenNapUpload(id),
                ["opennap", "stop-upload", var id] => NoActiveOpenNapUpload(id),
                ["opennap", "uploads", var offset, var limit] => Engine.SavedOpenNapUploads(int.Parse(offset), int.Parse(limit)),
                ["ed2k-shares", "list"] => Engine.SavedEd2kShares(),
                ["ed2k-shares", "status" or "stop"] => Engine.SavedEd2kShareStatus(),
                ["ed2k-shares", "link", var path] => new { link = Engine.SavedEd2kShareLink(path) },
                ["ed2k-shares", "preview", var directory] => PreviewEd2kShares(directory),
                ["ed2k-shares", "publications"] => Engine.SavedEd2kPublicationHistory(),
                ["ed2k-shares", "publications", var query] => ReadEd2kPublications(ParseOptions<Ed2kPublicationQuery>(query), null),
                ["ed2k-shares", "publication", var id] => Engine.SavedEd2kPublication(id),
                ["ed2k-shares", "verify", var path] => await Engine.VerifySavedEd2kShare(path, token),
                ["ed2k-shares", "uploads"] => Engine.SavedEd2kUploads(),
                ["ed2k-shares", "uploads-query", var query] => Engine.QuerySavedEd2kUploads(ParseOptions<Ed2kUploadQuery>(query)),
                ["ed2k-shares", "upload", var id] => Engine.SavedEd2kUpload(id),
                ["ed2k-shares", "uploads", var offset, var limit] => Engine.SavedEd2kUploads(int.Parse(offset), int.Parse(limit)),
                ["nzb-jobs"] => Engine.SavedExternalNzbJobs(),
                ["nzb-job", var id] => Engine.SavedExternalNzbJobById(id),
                ["nzb-handoff-receipt", var id] => Engine.SavedExternalNzbReceipt(id),
                ["nzbget-jobs"] => Engine.SavedNzbGetJobs(),
                _ => null
            };
            return result is null ? null : new(true, result);
        }
        catch (Exception error) when (error is FormatException or IOException or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or OverflowException or JsonException)
        {
            return CommandFailure(error);
        }
    }

    public static Reply? ChangeSavedSearchPreset(string[] args)
    {
        if (args is not ["search-presets", "save" or "remove", ..]) return null;
        try
        {
            object changed = args switch
            {
                [_, "save", var input] => Engine.SaveStoredSearchPreset(ParseOptions<SearchPresetUpdate>(input)),
                [_, "remove", var id, .. var revision] when revision.Length <= 1 => Engine.RemoveStoredSearchPreset(id, revision.SingleOrDefault()),
                _ => throw new FormatException(I18n.Diagnostic("Use Search Presets Save or Remove.", "51e06b3e5fed"))
            };
            return new(true, changed);
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or JsonException)
        { return CommandFailure(error); }
    }

    public static Reply? ChangeSavedLibrary(string[] args)
    {
        if (args is not (["library-views", "save" or "remove", ..] or ["task-classify-batch", ..])) return null;
        try
        {
            object result = args switch
            {
                [_, "save", var view] => Engine.SaveStoredLibraryView(ParseOptions<LibraryViewUpdate>(view)),
                [_, "remove", var id, var revision] => Engine.RemoveStoredLibraryView(id, revision),
                [_, "remove", var id] => Engine.RemoveStoredLibraryView(id),
                ["task-classify-batch", var batch] => Engine.ClassifySavedLibraryDownloads(ParseOptions<LibraryClassificationUpdate>(batch)),
                ["task-classify-batch", ..] => throw new FormatException(I18n.Diagnostic("Task-classify-batch <json>.", "4489164ff7b5")),
                _ => throw new FormatException(I18n.Diagnostic("Library Views Save <Json> or Library Views Remove <ID>", "a7db07601f9e"))
            };
            return new(true, result);
        }
        catch (Exception error) when (error is FormatException or IOException or InvalidOperationException or UnauthorizedAccessException or JsonException)
        { return CommandFailure(error); }
    }

    private static Ed2kPublicationPage ReadEd2kPublications(Ed2kPublicationQuery query, Engine? engine) =>
        engine is null ? Engine.SavedEd2kPublicationHistory(query.RunId, query.Offset, query.Limit) :
            engine.Ed2kPublicationHistory(query.RunId, query.Offset, query.Limit);

    private static object NoActiveOpenNapUpload(string id)
    {
        _ = Engine.OpenNapActiveUploadKey(id);
        return new { stopRequested = false };
    }

    private static Reply CommandFailure(Exception error)
    {
        if (error is MediaLookupChangedException) return new(false, null, error.Message, "media_lookup_changed");
        if (error is ProfileListChangedException list) return new(false, new { list.CurrentSha256 }, list.Message, "profile_list_changed");
        if (error is ProfileListReviewChangedException profileReview)
            return new(false, new { profileReview.CurrentRevision, profileReview.CurrentSha256 }, profileReview.Message, "profile_list_review_changed");
        if (error is TorSharePreviewChangedException) return new(false, null, error.Message, "tor_share_preview_changed");
        if (error is TorrentTrackerRevisionException trackers)
            return new(false, new { trackers.CurrentRevision }, trackers.Message, "torrent_tracker_revision_changed");
        if (error is DownloadQueueOperationConflictException operation)
            return new(false, new { operation.OperationId }, operation.Message, "queue_operation_conflict");
        if (error is DownloadQueueRevisionException queue)
            return new(false, new { queue.CurrentRevision }, queue.Message, "download_queue_revision_changed");
        if (error is IDownloadQueueSelectionProblem selection)
            return new(false, new { selection.Input, selection.Detail }, error.Message, selection.Code);
        if (error is BrowserCaptureClosedException capture) return new(false, new { capture.CaptureId }, capture.Message, "browser_capture_closed");
        if (error is BrowserCaptureConflictException) return new(false, null, error.Message, "browser_capture_conflict");
        if (error is ArchivePreviewChangedException archive) return new(false, new { archive.CurrentRevision }, archive.Message, "archive_preview_changed");
        if (error is ArchiveRetryRevisionException retry) return new(false, new { retry.CurrentRevision, retry.ArchiveName }, retry.Message, "archive_retry_revision_changed");
        if (error is I2pSeedHistoryChangedException seedHistory)
            return new(false, new { seedHistory.CurrentRevision }, seedHistory.Message, "i2p_seed_history_changed");
        if (error is LegacyRoomDeliveryConflictException roomDelivery)
            return new(false, new { roomDelivery.DeliveryId }, roomDelivery.Message, "legacy_room_delivery_conflict");
        if (error is OpenNapDownloadChangedException openNap)
            return new(false, new { openNap.CurrentRevision }, openNap.Message, "opennap_download_changed");
        if (error is OpenNapChecksumException checksum)
            return new(false, new { checksum.Algorithm, checksum.Expected, checksum.Actual }, checksum.Message, "opennap_checksum_mismatch");
        if (error is Ed2kUploadHistoryChangedException e2Uploads)
            return new(false, new { e2Uploads.CurrentRevision }, error.Message, "ed2k_upload_history_changed");
        if (error is OpenNapUploadHistoryChangedException uploads)
            return new(false, new { uploads.CurrentRevision }, uploads.Message, "opennap_upload_history_changed");
        if (error is AzureusDhtHistoryChangedException history)
            return new(false, new { history.CurrentRevision }, history.Message, "azureus_dht_history_changed");
        if (error is BiglyBtTemplateChangedException biglyBtTemplate)
            return new(false, new { biglyBtTemplate.CurrentRevision }, biglyBtTemplate.Message, "biglybt_template_changed");
        if (error is BiglyBtProfileEntryChangedException entry)
            return new(false, new { entry.Index, entry.CurrentRevision }, entry.Message, "biglybt_profile_entry_changed");
        if (error is BiglyBtProfileSelectionChangedException profileSelection)
            return new(false, new { profileSelection.CurrentRevision }, profileSelection.Message, "biglybt_profile_selection_changed");
        if (error is BiglyBtProfileRevisionException profile) return new(false, new { profile.CurrentRevision }, profile.Message, "biglybt_profile_revision_changed");
        if (error is BiglyBtSwarmSourceException) return new(false, null, error.Message, "biglybt_swarm_not_in_receipt");
        if (error is BiglyBtSwarmRevisionException) return new(false, null, error.Message, "biglybt_swarm_revision_changed");
        if (error is BiglyBtChatRevisionException) return new(false, null, error.Message, "biglybt_chat_revision_changed");
        if (error is BiglyBtChatTransferException handoff)
            return new(false, new { handoff.Phase, handoff.RequestState, handoff.RequestSentAt }, handoff.Message, handoff.Code);
        if (error is LimeWireUploadChangedException) return new(false, null, error.Message, "limewire_upload_revision_changed");
        if (error is LimeWireResumeChangedException) return new(false, null, error.Message, "limewire_resume_changed");
        if (error is LimeWireRecoveryChangedException) return new(false, null, error.Message, "limewire_recovery_changed");
        if (error is LinkInspectionReferenceExpiredException) return new(false, null, error.Message, "link_inspection_reference_expired");
        if (error is LinkInspectionRouteChangedException) return new(false, null, error.Message, "link_inspection_route_changed");
        if (error is NzbIndexerException indexer) return new(false, indexer.Failure, error.Message, indexer.Failure.Code);
        if (error is TorrentClientException torrentClient) return new(false, null, error.Message, torrentClient.Code);
        if (error is NzbHandoffConflictException) return new(false, null, error.Message, "nzb_handoff_conflict");
        if (error is NzbRevisionChangedException) return new(false, null, error.Message, "nzb_revision_changed");
        if (error is IndexerNzbReviewException nzbReview) return new(false, null, error.Message, nzbReview.Code);
        if (error is NzbMetadataTimeoutException nzbTimeout)
            return new(false, new { nzbTimeout.Phase }, nzbTimeout.Message, NzbMetadataTimeoutException.Code);
        if (error is FtpChannelException ftp) return new(false, ftp.Issue, ftp.Message, ftp.Issue.Code);
        if (error is HosterCatalogReviewChangedException catalog)
            return new(false, new { catalog.CurrentRevision }, catalog.Message, "hoster_catalog_review_changed");
        if (error is FastTrackImportChangedException fastTrackImport)
            return new(false, new { fastTrackImport.CurrentSha256 }, fastTrackImport.Message, "fasttrack_import_changed");
        if (error is AresSourceSelectionChangedException aresSelection)
            return new(false, new { aresSelection.CurrentRevision }, error.Message, "ares_source_selection_changed");
        if (error is WinMxWsxImportChangedException wsxImport)
            return new(false, new { wsxImport.CurrentRevision }, error.Message, "wsx_import_revision_changed");
        if (error is WinMxWsxExportChangedException wsx)
            return new(false, new { wsx.CurrentSha256 }, wsx.Message, "wsx_export_changed");
        if (error is WinMxWpnTransferException wpn)
            return new(false, wpn.Verification, wpn.Message, wpn.Code);
        if (error is LibraryViewRevisionException view)
            return new(false, new { view.Scope, view.CurrentRevision }, view.Message, "library_view_revision_changed");
        if (error is LibraryClassificationConflictException classification)
            return new(false, new { classification.CurrentRevision, classification.MissingId }, classification.Message, "library_revision_stale");
        if (error is SearchPresetRevisionException preset)
            return new(false, new { preset.CurrentRevision }, preset.Message, "search_preset_revision_changed");
        if (error is SearchRunLegacyChangedException legacy)
            return new(false, new { legacy.CurrentRevision }, legacy.Message, "search_legacy_review_changed");
        if (error is SearchRunRevisionException revision)
            return new(false, new { revision.RequestedRevision, revision.CurrentRevision }, revision.Message, "search_revision_unavailable");
        string code = error switch
        {
            FormatException or ArgumentException or JsonException or OverflowException => "invalid_arguments",
            FileNotFoundException or DirectoryNotFoundException => "not_found",
            UnauthorizedAccessException => "access_denied",
            HttpRequestException => "remote_error",
            _ => "operation_failed"
        };
        return new(false, null, error.Message, code);
    }

    private static async Task<GnutellaSharingStatus> StopGnutellaSharing(Engine engine)
    {
        await engine.StopGnutellaSharing();
        return engine.GetGnutellaSharingStatus();
    }

    private static BiglyBtProfileSelection ParseBiglyBtSelection(string value)
    {
        string[] fields = value.Split(':');
        if (fields.Length is not (2 or 3) || !int.TryParse(fields[0], out int index))
            throw new FormatException(I18n.Diagnostic("Selected profile entries as number:Specify revision. Optionally attach the public or i2p import network.", "125ec7d998c3"));
        return new(index, fields[1], fields.Length == 3 ? fields[2] : null);
    }

    private static object PreviewEd2kShares(string directory)
    {
        var files = Ed2kShareFiles.PreviewFolder(directory);
        return new { files = files.Take(Ed2kShareFiles.Maximum).ToArray(), truncated = files.Length > Ed2kShareFiles.Maximum };
    }

    private static Ed2kShare[] RemoveEd2kShare(Engine engine, string path)
    {
        engine.RemoveEd2kShare(path);
        return engine.Ed2kShares();
    }

    private static Ed2kSharingStatus StartEd2kSharing(Engine engine, int uploadKiB, bool publishOnServer = false)
    {
        engine.StartEd2kSharing(uploadKiB, publishOnServer);
        return engine.Ed2kShareStatus();
    }

    private static async Task<Ed2kSharingStatus> StopEd2kSharing(Engine engine)
    {
        await engine.StopEd2kSharing();
        return engine.Ed2kShareStatus();
    }

    private static Ed2kSharingStatus StartEd2kKadSharing(Engine engine, int uploadKiB, int port, string observer)
    {
        engine.StartEd2kKadSharing(uploadKiB, port, observer);
        return engine.Ed2kShareStatus();
    }

    private static object TorrentIncoming(Engine engine, bool? enabled = null, string? route = null)
    {
        var settings = engine.GetSettings();
        if (enabled is { } allow)
        {
            if (route is not null && route != "auto" && !engine.Snapshot().Profiles.Any(profile => profile.Id == route && profile.Type != "tor"))
                throw new FormatException(I18n.Diagnostic("Unknown torrent reception route.", "9c4f03d3dc8c"));
            settings.TorrentIncomingPeers = allow;
            if (route is not null) settings.TorrentIncomingRoute = route == "auto" ? "" : route;
            engine.Configure(settings);
        }
        return new { enabled = settings.TorrentIncomingPeers, route = settings.TorrentIncomingRoute };
    }

    private static object TorrentAutoSeeding(Engine engine, int? minutes = null, int? upload = null, int? ratioPercent = null)
    {
        var settings = engine.GetSettings();
        if (minutes.HasValue && upload.HasValue)
        {
            settings.TorrentAutoSeedMinutes = minutes.Value;
            settings.TorrentAutoSeedUploadKiB = upload.Value;
            if (ratioPercent is int ratio) settings.TorrentAutoSeedRatioPercent = ratio;
            engine.Configure(settings);
        }
        return new { minutes = settings.TorrentAutoSeedMinutes, uploadKiB = settings.TorrentAutoSeedUploadKiB,
            ratioPercent = settings.TorrentAutoSeedRatioPercent };
    }

    private static async Task<BrowserInstallation> InstallBrowser(Engine engine, string mode, string product, CancellationToken token)
    {
        var current = engine.ReadBrowserInstallation(mode);
        if (mode is "persistent" or "tor" && current is not null && current.Product != product)
            throw new IOException(I18n.Diagnostic("Before changing the browser, reset the permanently stored profile.", "fece07d6511e"));
        var package = await engine.LatestBrowserPackage(product, token);
        var binary = await engine.InstallBrowserPackage(package, token);
        return engine.SaveBrowserInstallation(mode, package, binary);
    }

    private static object DropTrackerSource(Engine engine, string id)
    {
        engine.RemoveTorrentTrackerSource(id);
        return engine.TorrentTrackerSources();
    }

    private static async Task<T> ReadHosterFile<T>(string path, Func<Stream, Task<T>> read)
    {
        await using var stream = File.OpenRead(path);
        return await read(stream);
    }

    internal static T ParseOptions<T>(string json) where T : class
    {
        if (json.Length > 65536) throw new FormatException(I18n.Diagnostic("The JSON options are too big.", "f268e7077845"));
        try
        {
            return JsonSerializer.Deserialize<T>(json, InputJson) ?? throw new FormatException(I18n.Diagnostic("Enter the options as a JSON object.", "8210893d75e5"));
        }
        catch (JsonException error) { throw new FormatException(I18n.Diagnostic("Invalid JSON options.", "0ce2605b0313"), error); }
    }

    private static EngineView PublicStatus(EngineView snapshot) => snapshot with
    {
        Jobs = snapshot.Jobs.Select(job => job with { Url = AutomationSearchLinks.Display(job.Url, job.Kind) }).ToArray()
    };

    private static async Task<PackageRule[]> LoadPackageRules(Engine engine, string path, bool save, CancellationToken token)
    {
        var rules = engine.ParsePackageRules(await ReadPackageRules(path, token));
        if (save) engine.SetPackageRules(rules);
        return rules;
    }

    private static async Task<string> ReadPackageRules(string path, CancellationToken token)
    {
        await using var file = LocalShareFiles.Open(path);
        var bytes = await Torrent.ReadBounded(file, 262144, token, "Package rules may comprise up to 256 KiB.");
        using var reader = new StreamReader(new MemoryStream(bytes, writable: false));
        return await reader.ReadToEndAsync(token);
    }

    private static async Task<ArchiveTaskView> RetryArchiveWork(Engine engine, string id, string[] options, CancellationToken token)
    {
        (string? revision, string? file) = options switch
        {
            [] => (null, null),
            ["--revision", var expected] => (expected, null),
            ["--password-file", var path] => (null, path),
            ["--revision", var expected, "--password-file", var path] => (expected, path),
            ["--password-file", var path, "--revision", var expected] => (expected, path),
            _ => throw new FormatException(I18n.Diagnostic("Options are --revision and --password-file, each with one value.", "ff4143e5be79"))
        };
        var password = file is null ? null : await Engine.ReadArchivePassword(file, token);
        token.ThrowIfCancellationRequested();
        return engine.ChangeArchiveWork(id, "retry", password, revision);
    }

    private static async Task<object> RunHls(Engine engine, string route, string url, bool queue, string[] options, CancellationToken token)
    {
        int? height = null;
        string? audio = null, audioName = null, revision = null, subtitle=null,subtitleName=null;
        int start = 0;
        if (options.Length > 0 && !options[0].StartsWith("--", StringComparison.Ordinal))
        {
            height = ParseMediaHeight(options[0]);
            start = 1;
        }
        for (int index = start; index < options.Length; index += 2)
        {
            if (index + 1 >= options.Length || options[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new FormatException(I18n.Diagnostic("For an HLS option, the value is missing.", "a7e30f1fa798"));
            if (options[index] == "--audio" && audio is null) audio = options[index + 1];
            else if (options[index] == "--audio-name" && audioName is null) audioName = options[index + 1];
            else if (options[index] == "--revision" && queue && revision is null) revision = options[index + 1];
            else if(options[index]=="--subtitle" && subtitle==null)subtitle=options[index+1];
            else if(options[index]=="--subtitle-name" && subtitleName==null)subtitleName=options[index+1];
            else throw new FormatException(I18n.Diagnostic("HLS supports --audio, --audio-name, --subtitle, --subtitle-name and once in a row --revision.", "dc7442fa4b19"));
        }
        return queue ? await engine.QueueHls(url, route, height, token, audio, revision, audioName,subtitle,subtitleName) :
            await engine.PreviewHls(url, route, height, token, audio, audioName,subtitle,subtitleName);
    }

    private static async Task<object> RunDash(Engine engine, string route, string url, bool queue, string[] options, CancellationToken token)
    {
        string? language = null;
        string? audioTrack=null;
        string? revision = null;
        int? period = null;
        bool allPeriods = false;
        int firstFlag = Array.FindIndex(options, value => value.StartsWith("--", StringComparison.Ordinal));
        if (firstFlag >= 0)
        {
            for (int index = firstFlag; index < options.Length; index += 2)
            {
                if (index + 1 >= options.Length) throw new FormatException(I18n.Diagnostic("For a DASH option, the value is missing.", "a9b293f0a043"));
                var value = options[index + 1];
                switch (options[index])
                {
                    case "--language" when language is null:
                        language = value;
                        break;
                    case "--audio-track" when audioTrack is null:
                        audioTrack=Dash.AudioSelection(value)??throw new FormatException(I18n.Diagnostic("Indicate a DASH audio track identifier.", "3505073f511c"));
                        break;
                    case "--period" when period is null && !allPeriods && value.Equals("all", StringComparison.OrdinalIgnoreCase):
                        allPeriods = true;
                        break;
                    case "--period" when period is null && !allPeriods && int.TryParse(value, out int parsed):
                        period = Dash.PeriodNumber(parsed);
                        break;
                    case "--revision" when queue && revision is null:
                        revision = Dash.ExpectedRevision(value);
                        break;
                    default:
                        throw new FormatException(I18n.Diagnostic("DASH supports --language, --audio-track, --period and once in a row revision.", "59d362d829b4"));
                }
            }
            options = options[..firstFlag];
        }
        (string? Output, int? Height) selection = (queue, options) switch
        {
            (_, []) => (null, null),
            (true, [var output]) => (output, null),
            (true, [var output, var height]) => (output, ParseMediaHeight(height)),
            (false, ["media" or "audio" or "subtitle"]) => (options[0], null),
            (false, [var height]) => (null, ParseMediaHeight(height)),
            (false, [var height, var output]) => (output, ParseMediaHeight(height)),
            _ => throw new FormatException(I18n.Diagnostic("Specify DASH output, resolution limit and optionally --language <language code>.", "e70032f8130a"))
        };
        return queue ? await engine.QueueDash(url, route, selection.Output, selection.Height, token, language, period, allPeriods, revision,audioTrack) :
            await engine.PreviewDash(url, route, selection.Height, token, selection.Output, language, period, allPeriods,audioTrack);
    }

    private static int ParseMediaHeight(string value) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int height) && height <= 8640
            ? height : throw new FormatException(I18n.Diagnostic("The resolution limit shall be between 0 and 8640 pixels.", "12c2bcba22d6"));

    private static object ConfigureLauncher(Engine engine, string profile, string[] flags)
    {
        bool require = flags.Contains("--require-host-filter");
        var positional = flags.Where(flag => flag != "--require-host-filter").ToArray();
        if (positional.Length > 1 || flags.Length > 2) throw new FormatException(I18n.Diagnostic("Too many launcher VPN options.", "d32d79d26543"));
        var isp = positional.FirstOrDefault() ?? "";
        return engine.SetLauncherVpn(profile == "off" ? "" : profile, isp == "-" ? "" : isp, require);
    }

    private static object ConfigureRouteRetry(Engine engine, string mode, string maximum, string countries)
    {
        var settings = engine.GetSettings();
        settings.RouteRetryMode = mode;
        settings.RouteRetryCountries = Engine.ParseRetryCountries(countries);
        settings.RouteRetryLimit = int.Parse(maximum);
        engine.Configure(settings);
        return new { mode, settings.RouteRetryLimit, settings.RouteRetryCountries };
    }

    private static object ConfigureAdmin(Engine engine, bool enabled)
    {
        engine.SetAdminStartup(enabled);
        return new { startAsAdministrator = enabled };
    }

    private static object ConfigureDirect(Engine engine, string scope, bool allow)
    {
        engine.SetDirectService(scope, allow);
        return new { service = scope, allowed = allow };
    }

    private static async Task<GopeedManifest> InstallCheckedPluginUpdate(Engine engine, string id, string route, string tag,
        string commit, bool preview, CancellationToken token)
    {
        var offer = await engine.CheckPluginUpdate(id, route, preview, token);
        if (offer.Tag != tag || !string.Equals(offer.Commit, commit, StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The confirmed update is no longer the current offer.", "189e8de5952b"));
        return await engine.InstallPluginUpdate(offer, route, token);
    }

    private static object SetChecksum(Engine engine, string id, string checksum)
    {
        engine.SetTaskChecksum(id, checksum);
        return engine.TaskDetails(id);
    }

    private static async Task<object> EnqueueOnRoute(Engine engine, IEnumerable<DownloadInput> inputs, string route, CancellationToken token)
    {
        var drafts = await engine.PrepareDownloads(inputs, token);
        return engine.QueuePreparedDownloads(drafts, Enumerable.Repeat<string?>(route, drafts.Length).ToArray());
    }

    private static async Task<string> ReadCredential(string path, CancellationToken token)
    {
        if (path == "-") return "";
        await using var stream = File.OpenRead(path);
        return System.Text.Encoding.UTF8.GetString(await Torrent.ReadBounded(stream, 8192, token)).Trim().TrimStart('\uFEFF');
    }

    private static async Task<ServiceView> CompleteAirPlayPairing(Engine engine,string json,CancellationToken token)
    {
        var request=ParseOptions<AirPlayPairingFinish>(json);
        if(!request.Confirm || string.IsNullOrWhiteSpace(request.PinFile))
            throw new FormatException(I18n.Diagnostic("Confirm the link and select the local PIN file.", "e7a59157189d"));
        await using var input=LocalShareFiles.Open(request.PinFile,true);
        byte[] bytes=await Torrent.ReadBounded(input,128,token).ConfigureAwait(false);
        try
        {
            string pin=new System.Text.UTF8Encoding(false,true).GetString(bytes).Trim().TrimStart('\uFEFF');
            return await engine.FinishAirPlayPairing(request,pin,token).ConfigureAwait(false);
        }
        finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);}
    }

    private static async Task<object> ReviewedServiceChange(Engine engine,string json,bool apply,CancellationToken token)
    {
        var request=ParseOptions<ServiceChangeRequest>(json);
        string credential="";
        if(request.CredentialFile is {Length:>0} file && file!="-")
        {
            await using var input=LocalShareFiles.Open(file,true);
            byte[] bytes=await Torrent.ReadBounded(input,8192,token).ConfigureAwait(false);
            try{credential=new System.Text.UTF8Encoding(false,true).GetString(bytes).Trim().TrimStart('\uFEFF');}
            finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);}
        }
        token.ThrowIfCancellationRequested();
        if(apply)return engine.ApplyServiceChange(request,credential);
        return engine.PreviewServiceChange(request,credential);
    }

    public static async Task<Reply> ReviewSavedTorrentTrackers(string id, string? json, bool apply)
    {
        try
        {
            var request = json is null ? null : ParseOptions<TorrentTrackerReviewInput>(json);
            return new(true, await Engine.ReviewSavedTaskTrackers(id, request, apply));
        }
        catch (Exception error) when (error is FormatException or IOException or ArgumentException or JsonException)
        { return CommandFailure(error); }
    }

    public static async Task<Reply> QueueSavedLinks(string json, bool preview, CancellationToken token)
    {
        try { return new(true, await Engine.QueueSavedDownloadLinks(ParseOptions<DownloadQueueLinksInput>(json), preview, token)); }
        catch (Exception error) when (error is FormatException or IOException or ArgumentException or JsonException or OperationCanceledException)
        { return CommandFailure(error); }
    }

    public static async Task<Reply> ExportSavedWsx(string json, CancellationToken token)
    {
        try { return new(true, await Engine.ExportSavedWinMxWsx(ParseOptions<WinMxWsxExportInput>(json), token)); }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        { return CommandFailure(error); }
    }

    private static async Task<object> WriteProtected(Engine engine, string id, string password, string path, CancellationToken token)
    {
        var encrypted = engine.ExportProtected(id, password);
        path = Path.GetFullPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, encrypted, token);
            File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return new { path };
    }

    private static async Task<string> ReadProfilePassword(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return System.Text.Encoding.UTF8.GetString(await Torrent.ReadBounded(stream, 4096, token))
            .TrimStart('\uFEFF').TrimEnd('\r', '\n');
    }

    private static object Set(Engine engine, string key, string value)
    {
        var settings = engine.GetSettings();
        switch (key)
        {
            case "folder": settings.Folder = Path.GetFullPath(value); break;
            case "parallel": settings.Parallel = int.Parse(value); break;
            case "per-host": settings.PerHost = int.Parse(value); break;
            case "direct": settings.Direct = bool.Parse(value); break;
            case "probe-url": settings.ProbeUrl = value; break;
            case "core": settings.CorePath = value.Length == 0 ? "" : Path.GetFullPath(value); break;
            case "xray": settings.XrayPath = value.Length == 0 ? "" : Path.GetFullPath(value); break;
            case "protocol-tools": settings.ProtocolToolsPath = value.Length == 0 ? "" : Path.GetFullPath(value); break;
            case "slow-kib": settings.SlowKiB = int.Parse(value); break;
            case "download-limit-kib": settings.DownloadLimitKiB = int.Parse(value); break;
            case "hls-max-height": settings.HlsMaximumHeight = int.Parse(value); break;
            case "hls-segment-retries": settings.HlsSegmentRetries = int.Parse(value); break;
            case "hls-connections": settings.HlsConnections = int.Parse(value); break;
            case "http-connections": settings.HttpConnections = int.Parse(value); break;
            case "hls-live-minutes": settings.HlsLiveMinutes = int.Parse(value); break;
            case "hls-ffmpeg": settings.HlsFfmpegPath = value; break;
            case "http-download-user-agent": settings.HttpDownloadUserAgent = value; break;
            case "http-download-headers": settings.HttpDownloadHeaders = value; break;
            case "http-tls-exceptions": settings.HttpCertificateExceptionOrigins =
                value.Equals("off", StringComparison.OrdinalIgnoreCase) ? "" : HttpCertificateExceptions.Normalize(value); break;
            case "http-use-server-time": settings.HttpUseServerFileTime = bool.Parse(value); break;
            case "file-collision": settings.FileCollision = value; break;
            case "weekly-pause-transfers": settings.WeeklyPauseTransfers = bool.Parse(value); break;
            case "tunnel-dns-ip": settings.TunnelDnsAddress = value; break;
            case "tunnel-dns-name": settings.TunnelDnsName = value; break;
            case "torrent-dht": settings.TorrentDht = bool.Parse(value); break;
            case "torrent-window": settings.TorrentRequestWindow = int.Parse(value); break;
            case "torrent-udp-trackers": settings.TorrentUdpTrackers = bool.Parse(value); break;
            case "torrent-peer-exchange": settings.TorrentPeerExchange = bool.Parse(value); break;
            case "torrent-utp": settings.TorrentUtp = bool.Parse(value); break;
            case "ed2k-search-servers": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { SearchServers = bool.Parse(value) }; break;
            case "ed2k-search-kad": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { SearchKad = bool.Parse(value) }; break;
            case "ed2k-transfer": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { Download = bool.Parse(value) }; break;
            case "ed2k-resolve-servers": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { ResolveServers = bool.Parse(value) }; break;
            case "ed2k-resolve-kad": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { ResolveKad = bool.Parse(value) }; break;
            case "ed2k-receive": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { Receive = bool.Parse(value) }; break;
            case "ed2k-search-path": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { SearchHost = Ed2kAccess.ParseRoute(value) }; break;
            case "ed2k-receive-path": settings.Ed2kAccess = Ed2kAccess.Read(settings) with { ReceiveHost = Ed2kAccess.ParseRoute(value) }; break;
            case "ed2k-downloads": settings.Ed2kDownloads = bool.Parse(value); break;
            case "ftp-resume": settings.FtpResume = bool.Parse(value); break;
            case "nntp-connections": settings.UsenetConnections = int.Parse(value); break;
            case "torrent-extra-trackers": settings.TorrentExtraTrackers = value.Split('\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
            case "clipboard-suggestions": settings.ClipboardSuggestions = bool.Parse(value); break;
            case "routing-region":
                var region = value.Trim().ToLowerInvariant();
                settings.RoutingRegionConfirmed = region != "auto";
                settings.RoutingRegion = settings.RoutingRegionConfirmed ? region : "other";
                break;
            case "preferred-country": settings.PreferredCountry = RouteRegions.ValidateCountry(value); break;
            case "route-goal": settings.RouteGoal = value.Trim().ToLowerInvariant(); break;
            case "probe-interval": settings.ProbeIntervalMinutes = int.Parse(value); break;
            case "speedtest-interval": settings.SpeedProbeIntervalMinutes = int.Parse(value); break;
            case "speedtest-mib": settings.SpeedProbeMiB = int.Parse(value); break;
            case "protocol-filter": settings.ProtocolFilter = value; break;
            case "subscription-user-agent": settings.SubscriptionUserAgent = value; break;
            case "subscription-device-id": settings.SubscriptionDeviceId = bool.Parse(value); break;
            default: throw new FormatException(I18n.Diagnostic("Unknown attitude.", "4b469cd51143"));
        }
        return engine.Configure(settings);
    }

    private static object Limit(Engine engine, string host, string value)
    {
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new FormatException(I18n.Diagnostic("Invalid hostname.", "5b9f4f7f87e3"));
        var settings = engine.GetSettings();
        var asciiHost = Uri.CheckHostName(host) == UriHostNameType.Dns
            ? new System.Globalization.IdnMapping().GetAscii(host).ToLowerInvariant() : host;
        if (value == "default") settings.HostLimits.Remove(asciiHost);
        else settings.HostLimits[asciiHost] = int.Parse(value);
        return engine.Configure(settings);
    }

    private static object Endpoint(Engine engine, string host, string ip)
    {
        if (Uri.CheckHostName(host) != UriHostNameType.Dns) throw new FormatException(I18n.Diagnostic("Invalid endpoint hostname.", "db10f80b868d"));
        var settings = engine.GetSettings();
        host = new System.Globalization.IdnMapping().GetAscii(host);
        if (ip == "remove") settings.EndpointAddresses.Remove(host);
        else settings.EndpointAddresses[host] = ip;
        return engine.Configure(settings);
    }

    private static object Relay(Engine engine, string id)
    {
        if (id != "none" && !engine.Snapshot().Profiles.Any(profile => profile.Id == id))
            throw new FormatException(I18n.Diagnostic("Unknown profile ID.", "471c1dabc00e"));
        var settings = engine.GetSettings();
        settings.RelayProfile = id == "none" ? "" : id;
        return engine.Configure(settings);
    }

    public static async Task Listen(Engine engine, CancellationToken token)
    {
        var clients = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                clients.RemoveAll(task => task.IsCompleted);
                if (clients.Count >= 8) { await Task.WhenAny(clients).WaitAsync(token); continue; }
                OfflineTestGuard.RequireLive();
                var pipe = new NamedPipeServerStream(Storage.Instance, PipeDirection.InOut, 8,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(token); }
                catch { await pipe.DisposeAsync(); throw; }
                clients.Add(HandleClient(engine, pipe, token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { await Task.WhenAll(clients); }
    }

    private static async Task HandleClient(Engine engine, NamedPipeServerStream pipe, CancellationToken lifetime)
    {
        await using (pipe)
        {
            try
            {
                var args = await Read<string[]>(pipe, lifetime);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                var disconnected = UntilCommandDisconnect(pipe, request);
                try
                {
                    var reply = await Execute(engine, args, request.Token);
                    await Write(pipe, reply, request.Token);
                }
                finally
                {
                    await request.CancelAsync();
                    await disconnected;
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or JsonException) { }
        }
    }

    private static async Task UntilCommandDisconnect(NamedPipeServerStream pipe, CancellationTokenSource request)
    {
        try
        {
            // The pipe carries one command. EOF or extra incoming data ends this request.
            await pipe.ReadExactlyAsync(new byte[1], request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
        catch (IOException) { }
        await request.CancelAsync();
    }

    public static async Task<Reply> Send(string[] args, CancellationToken token)
    {
        OfflineTestGuard.RequireLive();
        await using var pipe = new NamedPipeClientStream(".", Storage.Instance, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(2500, token);
        await Write(pipe, args, token);
        return await Read<Reply>(pipe, token);
    }

    private static async Task<T> Read<T>(Stream stream, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token);
        var size = BitConverter.ToInt32(prefix);
        if (size is <= 0 or > 24 * 1024 * 1024) throw new IOException(I18n.Diagnostic("Invalid message size.", "0a5e1e54a60d"));
        var data = new byte[size];
        await stream.ReadExactlyAsync(data, token);
        return JsonSerializer.Deserialize<T>(data, Storage.Json) ?? throw new IOException(I18n.Diagnostic("Invalid message.", "ff964adb286c"));
    }

    private static async Task Write<T>(Stream stream, T data, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Storage.Json);
        await stream.WriteAsync(BitConverter.GetBytes(bytes.Length), token);
        await stream.WriteAsync(bytes, token);
    }
}
