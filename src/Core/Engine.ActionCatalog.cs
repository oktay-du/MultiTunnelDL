using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record DesktopAction(string Id,string Label,string Section,string Keywords,string? ReadCommand=null)
{
    public override string ToString()=>Section+"   ·   "+Label;

    // Shared, static help for the action picker, CLI, API and MCP. Never include
    // a query, a file, a destination or any other value taken from the session.
    public string[] Steps=>Id switch
    {
        "new"=>["Insert links and open the link collector.",
            "Ctrl+F filters the list. Enter to the table. Ctrl+spacebar changes a tick.",
            "Also, hidden selections count. Select “Deselect hidden ones” if necessary. Ctrl+Z in the table restores the last selection.",
            "Check selection preview and only then take it to the queue."],
        "queue"=>["Select the order and open the download details.",
            "Under \"Attachment and Connection\" pause first. Select and assign an assignable route. Continuing is a step of its own.",
            "In a conflict of objectives, “later” is the safe return. Replacement and skipping need confirmation.",
            "For a finished file, insert the reference value under ‘Check file’ and select ‘Checksum only’. A hit alone does not occupy any malware freedom."],
        "search"=>["Open search sources. Filter the provider or network and check the hooks.",
            "Select the category and search text. In the source status, Ctrl+Shift+H only stops the display. F5 updates it once.",
            "Select ‘check and accept content’ for an NCB hit. After expiration, ‘retrieve the content’ can renew the preview with the same file and route."],
        "library"=>["Control file and source. Start playback explicitly.",
            "Before an export, preview destination folders and helper files. A local export doesn't publish anything.",
            "If the check is incomplete, return with “Do not release”."],
        "bridge"=>["Select the desired media service.","Check address and assigned route. Enter access data only in the designated field."],
        "devices"=>["Open LocalSend, Quick Share, AirDrop, Miracast, Wi-Fi Direct, Bluetooth, Windows Sharing, DLNA or Playback Devices.",
            "Select the adapter and the remote location for a home network transmission. Check file list or message.",
            "Check the comparison code or fingerprint and confirm the transmission, and the recipient decides on acceptance."],
        "bandwidth"=>["View distribution and boundaries.","Compare the pace and priority for the desired job. Change one limit at a time."],
        "notices"=>["Search for the affected order in the course.","Compare error reason and time. Ctrl+Shift+I opens the last status message in supported dialogs."],
        "chat"=>["For a private note, select the local area. Ctrl+L focuses on the input field. Enter saves the note to the profile.",
            "In the public area, check the transmission targets first. Input sends the message there.",
            "Ctrl+switch+L jumps to the selection in the course. Enter opens the line for reading. F5 updates when the display is stopped."],
        "tunnels"=>["Compare the desired order and its assigned route.","The list of saved profiles alone does not show an active connection. Change to the order in the download details."],
        "archive"=>["Select archive. Start with the first for multiple parts.","Check destination path and free memory. Enter passwords only in the protected input field."],
        "import"=>["Select torrent or NCB file.","In the torrent file selection, search for a part of the path with Ctrl+F. Switch to the next hit with F3.",
            "Ctrl+A marks the visible files. Ctrl+Shift+A removes their ticks. Check number and size before transfer."],
        "create"=>["Select only own or shared content.","Check the file list and tracker. Create and distribute separately."],
        "bigly"=>["Select BiglyBT profile for preview.","Check file destinations and network restrictions."],
        "opennap"=>["Select server and room.","Check destination and path before transfer. Sharing only explicitly selected files."],
        "winmx"=>["Select the server list and network.","Before you take, compare source and file size with the hit."],
        "ares"=>["Open Ares-Link in the preview.","Differentiate between file and chat room."],
        "fasttrack"=>["Check the file link.","Specify an independently known SHA-256 value before launch, if available."],
        "help"=>["F1 opens the keyboard commands in supported windows.","Select the area and search for an action. F6 changes control group, Switch+F6 goes back."],
        "cover"=>["Enter the title and additional text.","Read the preview and save the title image as your own file."],
        "notes"=>["Select instructions or accompanying text.","Search for a term and read the original reference. A summary serves as a reading aid."],
        "ai-guide"=>["Select a use case and read the requirements.","Open the example and try it with the included test data. The AI switches are under General."],
        "vision"=>["Open the picture and select a section.","Select ‘Read identifier’ for a printed identifier. Compare the result with the original."],
        "accessibility"=>["Adjust font size, focus frame and movement.","Go through the inputs with Tab and Switch+Tab. F6 changes entire areas in supported dialogs.",
            "Check input opens a test panel for keyboard, mouse, touch, pen and the activated controller. To check scaling, move the window to another monitor."],
        "theater"=>["Select the station, media library or document in the home cinema.",
            "For video, check the original. F8 switches to the improvement or withdraws a waiting GPU request."],
        "settings"=>["Under General, manage the local and online AI separately.",
            "Local profiles are selected at the next normal program start, save input beforehand and close MultiTunnelDL completely.",
            "Before the application, Ctrl and Plus increase the font. Ctrl+0 restores the output size.",
            "Under General → Inactivity and login are Off, Lock Only Settings, Lock Entire App and End App to Choice.",
            "Boss Key hides and locks app windows. The common download limit is preset to 1 Mbit/s. Ctrl+Shift+B can be switched on in the app.",
            "Boss Mode will stop MultiTunnelDL, and the autostart will pause until you open the app yourself and log into this profile.",
            "The lock keeps downloads running, only the app lock and quit ask about 30 seconds before.",
            "Create a recovery code in the open password profile and keep it separately, and after reset only the new code will apply."],
        "plugins"=>["Select extension and check origin and version.","Control settings before the first use."],
        "accounts"=>["Select the appropriate service.","Save access only in the intended input field."],
        _=>[]
    };
}
public sealed record ActionOverview(DesktopAction[] Actions,int Waiting,int Running,int Finished,int Failed,
    int Conflicts,string? SuggestedAction,string? Explanation);

public sealed partial class Engine
{
    private static readonly DesktopAction[] ActionsForDesktop=[
        new("new","Adding links","Downloads","Link collector Link list Package Recording Ctrl L hidden selection preview"),
        new("queue","Show queues","Downloads","Start Pause Download Error Replace Target Conflict Skip Route Assign SHA-256 Checksum","tasks"),
        new("search","Search for multiple sources","Downloads","Torrent Usenet eD2k Kad Indexer Filter NCB Preview expired retrieve"),
        new("library","Library and Player","Media","Release files Music Album Film Subtitles Lyrics Apple Devices Export","media-queue"),
        new("theater","Home cinema, media library and document readers","Media","TV Radio IPTV EPG Station Recording Program Reminder Multiple view Film Series Cover Books Comics Manga EPUB PDF CBZ CBR CB7 Reading Position Devices Cast AirPlay Kodi Prowlarr","tv-sources"),
        new("bridge","Media and indexers","Media","Sonarr Radarr Lidarr Import Prowlarr Jackett NZBHydra2","media-bridge sonarr"),
        new("devices","Devices & Releases","Files","LocalSend Quick Share Nearby Windows Release AirDrop AWDL Miracast Wi-Fi Direct Bluetooth BLE Close-range screen mirroring AirPlay Chromecast DLNA OwnTone KDE Connect WebDAV SMB SFTP SCP FTP FTPS NFS Syncthing WebRTC Snapcast DAAP MPD DACP Roku ECP Files Folder Send text link","nearby-status"),
        new("bandwidth","Allocate bandwidth","Downloads","Speed Bandwidth Upload Limit Priority Weight Route","bandwidth"),
        new("notices","Events and notifications","History","Email SMTP Rest Time Error Status History","notices"),
        new("chat","Chat and sharing","Community","Rooms Matrix participants Send destinations note locally draft course","community"),
        new("tunnels","Tunnels and routes","Connection","VPN WARP Profile"),
        new("archive","Selecting the Archive","Files","Unpacking RAR ZIP"),
        new("import","Opening up metadata","Files","Torrent Magnet NZB Collection File Selection Path import items"),
        new("create","Creating Torrent","Files","BitTorrent file"),
        new("bigly","BiglyBT profile","Networks","Vuze I2P"),
        new("opennap","OpenNap open","Networks","Napster"),
        new("winmx","Opening WinMX","Networks","WPN"),
        new("ares","Ares Open","Networks","Galaxy"),
        new("fasttrack","Opening FastTrack","Networks","KaZaA K-Lite"),
        new("help","Tastaturbefehle","Options","F1 Shortcuts Windows Android Apple","shortcuts"),
        new("cover","Designing the cover","Media","Cover Album Audiobook Poster Podcast Template Create cover image locally PNG"),
        new("notes","Searching text and summarizing","Files","Local accompanying file Summary Text search instructions NFO LRC SRT Checksum"),
        new("ai-guide","AI functions and examples","Options","Artificial Intelligence Data Protection Windows AI Phi Silica Aion Instruct Copilot Recall Example Microsoft Windows ML","ai-features"),
        new("vision","Processing image and text locally","Media","KI OCR Identifier Shipment Number Click to Do Text Recognition Detection Enlarge Image Improvement Video Single Image Freeze Background Comparison DirectX Windows ML Coloring Blackness"),
        new("accessibility","Bedienhilfen","Options","Accessibility Keyboard Focus F6 Contrast Text Size Read Voice Output Voice Scaling Touch Motion Subtitle Check Entry Test Surface Monitor Change DPI XInput"),
        new("settings","General settings","Options","Subject Colors Change Profile Change Password Recovery Code One-time code Session Inactivity Screen Lock Time Limit Windows Hello Boss Key Boss Mode Autostart"),
        new("plugins","Extensions","Options","Plugins Module"),
        new("accounts","Accounts","Options","Host access")
    ];

    private static string NormalizeAction(string text)
    {
        string value=text.ToLowerInvariant().Replace("ä","ae").Replace("ö","oe").Replace("ü","ue").Replace("ß","ss");
        return new string(value.Normalize(NormalizationForm.FormD).Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark &&
            char.IsLetterOrDigit(c)).ToArray());
    }

    public ActionOverview ActionList(string? filter=null)
    {
        if(filter?.Length>160)throw new FormatException(I18n.Diagnostic("Enter a maximum of 160 characters for the action search.", "f14a8e8c65db"));
        var tokens=(filter??"").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(NormalizeAction).ToArray();
        var actions=ActionsForDesktop.Where(item=>{
            string full=NormalizeAction(item.Id+" "+item.Label+" "+item.Section+" "+item.Keywords);
            return tokens.All(t=>full.Contains(t,StringComparison.Ordinal));
        }).ToArray();
        lock(gate)
        {
            int Count(string status)=>state.Jobs.Count(j=>TaskStatus(j)==status);
            int conflicts=Count("conflict"),failed=Count("failed");
            return new(actions,Count("waiting"),Count("running"),Count("finished"),failed,conflicts,
                conflicts>0?"queue":failed>0?"notices":null,conflicts>0?"Check name conflicts in the queue.":
                failed>0?"Check failed orders in the course of events.":null);
        }
    }
}
