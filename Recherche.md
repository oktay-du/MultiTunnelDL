# Quellen und Formate für MultiTunnelDL

## Name

**MultiTunnelDL** bezeichnet mehrere Tunnel und den Downloadzweck. **TunneledDLM** ist die zweite Wahl. GitHub-Reposuche und indexierte Websuche ergaben am 8. Dezember 2026 für beide Schreibweisen keinen exakten Treffer. Der API-Aufruf auf `oktay-du/multitunneldl` ergab HTTP 404. Der Check erfasst öffentlich auffindbare Projekte.

| Vorschlag | Ergebnis |
| --- | --- |
| MultiTunnelDL | Erklärt die Hauptfunktion am deutlichsten |
| TunneledDLM | Passend, aber DLM ist weniger geläufig |
| TunnelQueue | Kein exakter Repo-Namenstreffer, betont die Warteschlange |
| RouteQueue | Kein exakter Repo-Namenstreffer, lässt VPN und Download offen |
| LinkRoutes | Kein exakter Repo-Namenstreffer, klingt nach Link-Routing |
| RouteStream | Kein exakter Repo-Namenstreffer, klingt nach Streaming |
| RouteFetch | Vorhandenes Projekt. [GitHub](https://github.com/TitaniteScale/routefetch) |
| TunnelFetch | Vorhandenes Projekt und npm-Paket. [GitHub](https://github.com/latentharbor/tunnelfetch) |
| ProxyFetch | Mehrere vorhandene Repos. [GitHub-Beispiel](https://github.com/qwenister/proxyfetch) |
| FetchPool | Mehrere vorhandene Projekte. [GitHub-Beispiel](https://github.com/DarkAxi0m/fetchPool) |

## Proxy- und VPN-Quellen

| Quelle | Inhalt und Verwendung |
| --- | --- |
| TheSpeedX | Textdateien für HTTP, SOCKS4 und SOCKS5 mit Adresse und Port. Der Dateiname benennt das Protokoll. HTTP und SOCKS5 sind als Schnellimport verfügbar. [PROXY-List](https://github.com/TheSpeedX/PROXY-List) |
| Stormsia | Proxy-Verzeichnis mit HTTP und SOCKS. Unterstützt Rohtext und JSON-Export. Die App nutzt den Rohtext, prüft Einträge selbst und übernimmt keine veröffentlichten Verfügbarkeitswerte. [Dashboard](https://stormsia.github.io/proxy-list/) · [Repository](https://github.com/stormsia/proxy-list) |
| gfpcom | Sammelfeeds für HTTP(S), SOCKS, VLESS, Trojan, Shadowsocks und weitere Formate. SOCKS5 ist als Schnellimport verfügbar. Andere kompatible Raw-Listen und lokale Dateien können separat importiert werden. [Formate und Feed-Links](https://github.com/gfpcom/free-proxy-list#-direct-download-links) |
| auto-ovpn | Bereitet OpenVPN-Dateien als einzelne Profile auf. Eine rohe .ovpn-Datei kann direkt über ihren GitHub-Raw-Link geladen oder lokal per Drag-and-drop importiert werden, wenn sie die unterstützten Inline-Optionen nutzt. [auto-ovpn](https://github.com/9xN/auto-ovpn) |
| VPNGate Scraper API | Verzeichnis mit herunterladbaren VPN-Gate-OpenVPN-Dateien. Die geprüfte HTML-Seite meldete eine Aktualisierung vom 19. Oktober 2026. Die aktuelle Erreichbarkeit der Server ist separat zu prüfen. [VPNGate Scraper API](https://bagussatoto.github.io/Vpngate-Scraper-API/) |
| VpnHood | Eigenständige .NET-VPN-Engine mit eigenen Servern und Zugriffsschlüsseln. Kompatible HTTP-/SOCKS-Endpunkte lassen sich verwenden, wenn ein von dir eingerichteter VpnHood-Dienst einen solchen Endpunkt bereitstellt. [VpnHood](https://github.com/vpnhood/VpnHood) |
| Nebula VPN | Eigenständiger Client und Infrastrukturprojekt mit VLESS REALITY, XHTTP, Hysteria2 und WireGuard. Einzelprofile dieser Protokolle passen zum Import, wenn sie in einem unterstützten Format vorliegen. [Nebula VPN](https://github.com/Parsabrg/nebula-vpn) |
| Telegram | Die gezeigten Links mit `/proxy` und `/webproxy` leiten Telegram-Verkehr weiter. MTProto bietet keinen allgemeinen HTTP-/SOCKS-Downloadpfad. [Telegram MTProxy](https://core.telegram.org/proxy) |

## NPVT und Beispielprofile

Alle sechs bereitgestellten Dateien tragen den Marker NPVT1. Sie enthielten 38, 1, 1, 15, 7 und 5 Profileinträge. Der lokale Import speicherte 64 Profile und erkannte drei Duplikate. Aus den zwei beigefügten Textlisten kamen 16 weitere Profile hinzu und 41 wurden als bereits vorhanden erkannt. Der Offline-Konfigurationscheck von Xray hat 71 der insgesamt 80 akzeptiert. Die neun verbleibenden Profile nutzen VLESS ohne geeignete Transportverschlüsselung und stehen zum Export bereit. Die enthaltenen VPN-Server wurden bei dieser Prüfung nicht kontaktiert.

Die beigefügte Index.html ist für Offline-Konvertierung am PC geeignet. Die Tabellen in MultiTunnelDL stammen aus dem MIT-lizenzierten Upstream-Stand. NPVT1-Container mit einem Passwort, Ablauf oder Gerätebindung werden im eingebauten Import abgewiesen. [NPVT Terminal Converter](https://github.com/TheLouisMahdi/npvt-terminal-converter) · [Formatübersicht](https://github.com/TheLouisMahdi/npvt-terminal-converter/blob/main/docs/NPVS.md)

## Download-Manager

| Projekt | Relevanter Vergleich |
| --- | --- |
| JDownloader | Hoster-Plug-ins, Queue und Parallelitätslimits. MultiTunnelDL speichert Limits pro Domain und Verbindung und verarbeitet direkte Links. [JDownloader Support](https://support.jdownloader.org/en/knowledgebase/article/simultaneous-downloads-connections-chunks) |
| Hiddify und aria2 | Hiddify zeigt den Profilimport und die Trennung zwischen Oberfläche und Protokoll-Core. aria2 zeigt eine schlanke CLI. MultiTunnelDL verwendet eine native WinForms-Oberfläche und einen eigenen Scheduler mit JSON-CLI. [Hiddify Core](https://hiddify.com/core/) · [aria2](https://github.com/aria2/aria2) |
| Gopeed | HTTP(S), FTP, HLS, BitTorrent, Magnet und ed2k. Die Technikvorlage für die Bandbreite der Downloadtypen. [Gopeed](https://github.com/GopeedLab/gopeed) |
| MisterDownloadManager | Rust-Downloader mit CLI, Fortsetzen, Integritätsprüfung und Zeitplänen. MultiTunnelDL hat einen ETag-geprüften HTTP-Resume und SHA-1-Stückprüfung für BitTorrent v1. [Architektur](https://github.com/anefzaoui/misterdownloadmanager/blob/main/docs/ARCHITECTURE.md) |
| Prism | Browserintegration, segmentierte Transfers, HLS/DASH, FTP/FTPS, BitTorrent und Automation. MultiTunnelDL zählt parallele Aufträge pro Host und nimmt eine Route pro Auftrag. [Prism](https://github.com/FortoGraphy/prism-download-manager) |
| OmniGet | Dienste- und Kurs-Extraktoren, lokaler MCP-Server und Medienwerkzeuge. MultiTunnelDL stellt den lokalen Download-Workflow als CLI und über MCP bereit. [OmniGet](https://github.com/tonhowtf/omniget) |

## Suche, Medienverwaltung und Usenet

| Projekt | Rolle und Anbindung in MultiTunnelDL 0.2 |
| --- | --- |
| qBittorrent | Vollständiger BitTorrent-Client. MultiTunnelDL sucht über seine lokale WebUI in den aktivierten Plugins und kann Treffer an die qBittorrent-Queue übergeben. [qBittorrent](https://github.com/qbittorrent/qBittorrent) · [WebUI API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-(qBittorrent-5.0)) |
| qBittorrent Search Plugins | Python-Suchplugins laufen in der separat eingerichteten qBittorrent-Instanz. MultiTunnelDL ruft deren Treffer über die API ab. Unabhängig davon unterstützt es Torznab/Newznab. [Plugin-Verzeichnis](https://github.com/qbittorrent/search-plugins/wiki/Unofficial-search-plugins) |
| RFab | Referenz für parallele Torrent-Suche, Trefferzusammenführung und Sortierung. MultiTunnelDL fasst eigene konfigurierbare Quellen nach Link oder Infohash zusammen und verwendet vorhandene Seederzahlen. RFab bezeichnet seine Bewertung als KI-Qualitätsbewertung. [RFab-Suche](https://rfab.ai/torrent-search) |
| Radarr | Verwaltet Filme und sendet Releases an Clients. MultiTunnelDL verwendet die Film-Metadatensuche. Die Übergabe eines ausgewählten Treffers an qBittorrent, SABnzbd oder NZBGet ist davon unabhängig. [Radarr](https://github.com/Radarr/Radarr) · [API](https://radarr.video/docs/api/) |
| Ombi | Medienanfragen für Plex, Emby und Jellyfin. Die Filmtitelsuche ist anbindbar. Genehmigungen, Benutzerverwaltung und die Medienbibliothek bleiben im verbundenen Dienst. [Ombi](https://github.com/Ombi-app/Ombi) · [Such-Controller](https://github.com/Ombi-app/Ombi/blob/develop/src/Ombi/Controllers/V1/SearchController.cs) |
| CouchPotato | Archivierter automatischer Film-Downloader. Eine bestehende Bibliothek ist über die Titel und IMDb-IDs durchsuchbar. [CouchPotatoServer](https://github.com/CouchPotato/CouchPotatoServer) |
| AIOStreams und Comet | Bündeln Streaming-, Debrid- und Suchquellen im Stremio-Format. MultiTunnelDL liest HTTP- und Magnet-Treffer eines konfigurierten Stream-Endpunkts anhand einer IMDb-ID. Die Anbieter bleiben separat konfiguriert. [AIOStreams](https://github.com/Viren070/AIOStreams) · [Comet](https://github.com/g0ldyy/comet) |
| autobrr | Automatisiert Releases über unter anderem IRC, RSS, Torznab und Newznab. Gemeinsame Feeds sind direkt nutzbar. Auf demselben Windows-PC kann eine autobrr-Exec-Aktion die MultiTunnelDL-CLI mit dem Download-Link aufrufen. [autobrr](https://github.com/autobrr/autobrr) · [Feed-Konfiguration](https://autobrr.com/configuration/feeds) |
| NZBHydra2 | Meta-Suchdienst für mehrere Usenet-Indexer. Die konkrete Newznab-API fungiert in MultiTunnelDL als Quelle. [NZBHydra2](https://github.com/theotherp/nzbhydra2) |
| SABnzbd und NZBGet | Laden Usenet-Artikel über NNTP und übernehmen Verarbeitung und Prüfung. MultiTunnelDL kann geprüfte NZB-Dateien über deren APIs einreichen. Das bei GitHub verlinkte ursprüngliche NZBGet-Repo ist archiviert. [SABnzbd](https://github.com/sabnzbd/sabnzbd) · [SABnzbd-API](https://sabnzbd.org/wiki/advanced/api) · [Ursprüngliches NZBGet-Repo](https://github.com/nzbget/nzbget) · [NZBGet-API](https://nzbget.com/documentation/api/append/) |
| PCJones Usenet-Guide | Deutschsprachige Einführung zu Usenet-Provider, Indexer, NZB und Client. Der Guide ist keine Such-API. [Usenet-Guide](https://github.com/PCJones/usenet-guide) |
| Real-Debrid und AllDebrid | Unterstützte Hoster-Links in direkte Download-Links umwandeln. MultiTunnelDL lädt über die bereits zugelassene Verbindung weiter. Live-Prüfungen erfordern ein eigenes Konto. [Real-Debrid API](https://api-2.real-debrid.com/) · [AllDebrid API](https://docs.alldebrid.com/) |

Die RFab-Dateien wurden statisch untersucht. Die Windows-Datei hat einen PE-Header und eine gültige Authenticode-Signatur von **The Pragmatist Foundation**. Die Linux-Datei hat einen Linux-ELF-Header mit AppImage-Typ-2-Markierung. Beide Dateien blieben unausgeführt und unverändert.

## Hiddify 6.0 Beta und MultiTunnelDL 0.6

| Beta-Funktion | Umsetzung in MultiTunnelDL |
| --- | --- |
| Leak- und Dienstetests | IPv4, IPv6, HTTPS-Erreichbarkeit und eine DoH-Testanfrage durch das gewählte Profil. Ohne Direktabfrage, mit optionaler IP zum Vergleich. Eigenständige Leckprüfungen für System-DNS, Browser-WebRTC und externe Torrent-Clients bleiben offen. [Release v6.0.0](https://github.com/hiddify/hiddify-app/releases/tag/v6.0.0) · [Leak-Test-Quellmodule](https://github.com/hiddify/hiddify-app/tree/v6.0.0/lib/features/leak_test) |
| Automatische Auswahl und Protokolle | Sechs Ziele legen die Reihenfolge verfügbarer Downloads-Routen fest. Jitter wird per HTTP gemessen. Protokoll-/Transportfilter begrenzen die Auswahl vor dem Verbindungsstart. [Auto-Select-Seite](https://github.com/hiddify/hiddify-app/blob/v6.0.0/lib/features/settings/overview/sections/auto_select_page.dart) |
| Geräteinfo / Subscription-User-Agent | Die App kann für Abonnementabrufe einen eigenen User-Agent und optional eine separat je Anbieter-Domain abgeleitete ID senden. Ein Zurücksetzen rotiert die IDs. [Release v6.0.0](https://github.com/hiddify/hiddify-app/releases/tag/v6.0.0) |
| Profil teilen | Eigene passwortverschlüsselte Datei mit kopierbarem Text und optionalem QR-Code. Hiddify-spezifische Tarntexte, Schlüssel und Gerätekopplung sind ein anderes Format. [Release v6.0.0](https://github.com/hiddify/hiddify-app/releases/tag/v6.0.0) |
| Kill Switch, Kette, TLS und Inbound | App-eigener Kill Switch mit Einstellungsseite und verschlüsseltes Relay für unterstützte öffentliche Proxys. Region, DNS und App-Zuweisungen bleiben nutzbar. Systemweiter Firewall-/TUN-Schutz, LAN-Freigabe, native WARP/Psiphon-Ketten und Chrome-/Mozilla-Root-Auswahl bleiben Hiddify-Funktionen. [Kettenmodell](https://github.com/hiddify/hiddify-app/blob/v6.0.0/lib/features/chain/model/chain_enum.dart) · [Release v6.0.0](https://github.com/hiddify/hiddify-app/releases/tag/v6.0.0) |

## Newsserver und Hiddify in Version 0.5

- Hiddify unterscheidet die Routing-Region von der Psiphon-Serverregion und bietet unterschiedliche Ketten- und Transportoptionen. Die Region in MultiTunnelDL verwendet dieselben acht Werte. Sie beeinflusst die Reihenfolge geschützter Routen für Länder-Domains. Die allgemeine Präferenz für Ausgangsländer ist separat und gilt für andere Ziele. [Regionsmodell](https://github.com/hiddify/hiddify-app/blob/main/lib/core/model/region.dart) · [Routing-Einstellungen](https://github.com/hiddify/hiddify-app/blob/main/lib/features/settings/overview/sections/routing_options_page.dart) · [Kettenmodell](https://github.com/hiddify/hiddify-app/blob/main/lib/features/chain/model/chain_enum.dart)
- Der Abgleich umfasste die betroffenen Quellmodule und Release-Hinweise von v5.9.15 sowie v6.0.0. Die Hiddify-Profile mit WARP-Registrierung, Psiphon, AmneziaWG, MASQUE und dem eigenen Fragment-/Noise-Verhalten führen zu einem externen Hiddify-Proxy, sofern dort das entsprechende geschützte Profil aktiv ist. Die direkte Serverless-Variante liefert keinen VPN-Ausgang. [Hiddify v5.9.15](https://github.com/hiddify/hiddify-app/releases/tag/v5.9.15) · [Hiddify v6.0.0](https://github.com/hiddify/hiddify-app/releases/tag/v6.0.0) · [Free-Profile-Dokumentation](https://hiddify.com/app/Free-profiles-in-Hiddify-app/)
- Patterniha und Anonymous lieferten beim Abruf Listen mit Share-Links. Mahsa lieferte eine Liste mit acht Raw-GitHub-Quellen. WARP & Psiphon lieferte Konfigurationsobjekte für den Hiddify-Core. Die Prüfung hat Inhalte gelesen und die Typen ermittelt. Ein Verbindungsversuch mit bereitgestellten Schlüsseln oder Endpunkten war dafür nicht erforderlich. [Patterniha](https://raw.githubusercontent.com/patterniha/Free-Configs/refs/heads/main/configs.txt) · [Anonymous](https://raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/refs/heads/main/configs/proxy_configs.txt) · [Mahsa](https://raw.githubusercontent.com/hiddify/hiddify-app/refs/heads/main/test.configs/mahsa) · [WARP & Psiphon](https://raw.githubusercontent.com/hiddify/hiddify-app/refs/heads/main/test.configs/warp) · [Anonymous Serverless](https://raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/refs/heads/main/configs/hiddify/Anonymous_Serverless.jsonc)
- Für den internen NZB-Modus übernimmt MultiTunnelDL TLS, Authentifizierung, Artikelabruf und yEnc-Decodierung. Ein externer Client ist weiterhin für PAR2, Entpacken und andere Nachbearbeitung verfügbar. [NNTP](https://datatracker.ietf.org/doc/html/rfc3977) · [NNTP-Authentifizierung](https://datatracker.ietf.org/doc/html/rfc4643)

## Dateifreigabe in Version 0.4

| Projekt | Einbindungsmöglichkeit |
| --- | --- |
| LimeWire | Gehosteter Dateispeicher mit Agent-Schlüssel, Dateiliste, Upload, Freigabelink und Löschen. MultiTunnelDL nutzt Streamable HTTP über ein festes Verbindungsprofil. Das GitHub-Repository liefert Client-Konfigurationen. [LimeWire MCP](https://limewire.com/mcp) · [Offizielles Repository](https://github.com/LimeWireOfficial/limewire-mcp) |
| OnionShare | Geeignet für eine eigenständige Tor-Freigabe ohne Cloud-Konto. Die CLI bietet Senden, Empfangen, gespeicherte Onion-Adressen und automatische Abschaltung. Eine spätere Anbindung könnte die externe CLI starten und den laufenden Freigabestatus anzeigen. MultiTunnelDL unterstützt bereits direkte Dateiziele auf `.onion` über Tor. [OnionShare](https://github.com/onionshare/onionshare) · [CLI und dauerhaft gespeicherte Onion-Adressen](https://docs.onionshare.org/2.7.1/en/advanced.html) |
| GarlicShare | Kleiner Go-Uploader, der einen eigenen Onion-Dienst für die Datei startet und optional einen Schlüssel verlangt. Für denselben Anwendungsfall bietet OnionShare zusätzlich Empfang und gespeicherte Freigaben. GarlicShare bleibt separat. [GarlicShare](https://github.com/R4yGM/garlicshare) |
| P2P-Gist | Eine Referenzliste mit eigenständigen Werkzeugen und unterschiedlichen Protokollen. WebRTC- und LAN-Tools bräuchten jeweils eine eigene, verifizierbare Routenbindung. Ein Browser-Link allein transportiert ihre Dateiübertragung nicht in den MultiTunnelDL-Tunnel. [P2P-Übersicht](https://gist.github.com/SMUsamaShah/fd6e275e44009b72f64d0570256bb3b2) |

## Konten, Browser und Tor in Version 0.3

| Referenz | Umsetzung |
| --- | --- |
| JDownloader | Eigene Kontonutzungsregeln geben einem zum Zielhost passenden Premiumkonto Vorrang. Multihoster erhalten ihre Liste unterstützter Hoster aus der Anbieter-API. Der Download und die Anmeldung verwenden dasselbe zugewiesene Verbindungsprofil. [JDownloader-Kontenregeln](https://support.jdownloader.org/en/knowledgebase/article/account-manager-account-useage-rule-disable-free-download) · [Multihoster](https://support.jdownloader.org/en/knowledgebase/article/multihoster-troubleshooting) |
| OmniGet und Kodi ResolveURL | Separate Anbieteradapter für Anmeldung, Status, unterstützte Hoster und direkte Download-URLs. HTTP Basic und manuell eingetragene Cookies sind auf ihren exakten HTTPS-Host beschränkt. [OmniGet](https://github.com/tonhowtf/omniget) · [ResolveURL für Kodi](https://github.com/Gujal00/ResolveURL) |
| Direkte Hoster | Keep2Share, FileBoom und TezFiles verwenden die jeweiligen JSON-Endpunkte der Keep2Share-API-Familie. 1fichier verwendet den API-Endpunkt für einen Download-Token. [Keep2Share-API](https://keep2share.github.io/api/) · [1fichier-API-Referenzclient](https://github.com/pocketvince/1fichier.com_api/blob/main/1fichier) |
| Multihoster und Usenet | Real-Debrid, AllDebrid und Premiumize lösen unterstützte Hosterlinks auf. SABnzbd und NZBGet sind dagegen NZB-Ziele. Deren Newsserver-Konten und NNTP-Verbindungen werden im jeweiligen Client verwaltet. [Real-Debrid](https://api-2.real-debrid.com/) · [AllDebrid](https://docs.alldebrid.com/) · [Premiumize](https://www.premiumize.me/api) |
| Videoerkennung | Die Browser-Erweiterung zeigt sichtbare Medien-URLs und auf Wunsch beobachtete Medienanfragen im gewählten Tab. Direkte URLs und HLS-Listen können an den Downloader übergeben werden. [Video Download Helper](https://microsoftedge.microsoft.com/addons/detail/video-download-helper/jmkaglaafmhbcpleggkmaliipiilhldn) · [Cococu](https://microsoftedge.microsoft.com/addons/detail/videodownloader-cococu/hcppimlenafppomfhfmlfckomalgmmga) · [Easy Video Downloader](https://microsoftedge.microsoft.com/addons/detail/easy-video-downloader/aedmbndhebgfjdjafolibjbpahnbchkk) |
| Kürzel und Weiterleitungen | Die native App prüft HTTP-Weiterleitungen und einfache HTML-Meta-Refresh-Ziele. FastForward, QuickPass und Unshorten.It demonstrieren weiterreichende, teils seitenspezifische Verfahren. Timer, Skript-Abläufe und Community-Dienste sind keine Voraussetzung für die eingebaute Linkprüfung. [FastForward](https://fastforward.team/) · [FastForward-Quellcode](https://github.com/FastForwardTeam/FastForward) · [QuickPass](https://github.com/Cho0/QuickPass) · [Unshorten.It](https://unshorten.it/) |
| Portables Tor | Das offizielle Windows-x64 Expert Bundle 16.0.3 wird mit fest hinterlegter SHA-256-Prüfsumme geladen und lokal entpackt. Das Paket für die Entwicklung wurde auch gegen die offizielle OpenPGP-Signatur geprüft. Die App generiert eine Konfiguration für Standardbetrieb, obfs4, Snowflake oder eigene Bridges. [Tor Expert Bundle 16.0.3](https://dist.torproject.org/torbrowser/16.0.3/) · [Tor Bridges](https://support.torproject.org/tor-browser/circumvention/using-bridges/) |

## Restriktive Netze und Windows-App-Auswahl

- Hiddify kombiniert je nach Region unterschiedliche Protokolle, frei bereitgestellte Profile und unter anderem WARP beziehungsweise Psiphon. MultiTunnelDL übernimmt die app-eigene Auswahl von Profilen, überprüfbare Erreichbarkeit, konfigurierbares DoH im Tunnel und den Import unterstützter Profile. WARP-Registrierung und Psiphon benötigen weiterhin einen passenden externen Client oder ein bereitgestelltes Profil. [Hiddify Free Profiles](https://hiddify.com/app/Free-profiles-in-Hiddify-app/)
- Tor dokumentiert Bridges und alternative Transporte als Antwort auf Netzsperren. MultiTunnelDL bindet den laufenden Tor-Client mit den dort gewählten Bridges lokal an. Die Onion-Anfrage erreicht den Tor-SOCKS-Port ohne System-DNS für den Zielnamen. [Tor Bridges](https://support.torproject.org/tor-browser/circumvention/using-bridges/)
- JumpJump bietet eine App-Auswahlliste für Split Tunneling. Eine unabhängige Funktionsprüfung beschreibt diese für Windows und Android und nennt fehlende öffentliche Protokolldetails. MultiTunnelDL verwendet stattdessen lokale, dauerhaft pro Programm zuweisbare HTTP-Proxys. [JumpJump](https://jumpjump.io/) · [Funktionsprüfung](https://www.tomsguide.com/computing/vpns/jumpjump-vpn-review)
