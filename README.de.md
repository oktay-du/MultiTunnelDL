# MultiTunnelDL

[![Latest release](https://img.shields.io/github/v/release/oktay-du/MultiTunnelDL)](https://github.com/oktay-du/MultiTunnelDL/releases/latest) [![Downloads](https://img.shields.io/github/downloads/oktay-du/MultiTunnelDL/total)](https://github.com/oktay-du/MultiTunnelDL/releases) [![Windows installer](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml/badge.svg?branch=main)](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml) [![Security policy](https://img.shields.io/badge/security-policy-475569)](https://github.com/oktay-du/MultiTunnelDL/security/policy)

**Für jeden Download die Verbindung wählen**

Lade eine Datei über einen VPN-Tunnel und eine andere direkt herunter. In der Warteschlange siehst du den Fortschritt und den Zielordner für jeden Auftrag.

[Windows x64 · EXE](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/MultiTunnelDL-0.8.42-x64.exe) · [Debian · DEB](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/multitunneldl_0.8.42-5_amd64.deb)

[Projektseite](https://oktay-du.github.io/MultiTunnelDL/) · [Release v0.8.42-build.5](https://github.com/oktay-du/MultiTunnelDL/releases/tag/v0.8.42-build.5) · [SHA-256](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/SHA256SUMS.txt) · [English](README.md)

[![MultiTunnelDL · Windows](docs/images/mt-view-1.png)](https://oktay-du.github.io/MultiTunnelDL/#tour)

## Funktionen

<details>
<summary>Links sammeln, Downloads planen und Bandbreite begrenzen</summary>

<p>Füge mehrere Links ein, filtere nach Anbieter oder Dateiendung und prüfe die Zielordner. Die Warteschlange verarbeitet HTTP- und HTTPS-Dateien, FTP- und FTPS-Transfers sowie HLS-Streams. Doppelte Links überspringt die App. Im Wochenplan legst du Zeitfenster und Geschwindigkeiten für Up- und Downloads fest. Du kannst laufende Aufträge auslaufen lassen oder aktive Übertragungen anhalten.</p>
</details>

<details>
<summary>Pro Datei einen Tunnel wählen und auf Downloadlimits reagieren</summary>

<p>Du kannst eine Verbindung fest zuweisen oder die App aus den erlaubten Routen wählen lassen. Erkennt sie bei einem unterstützten kostenlosen HTTP-Download ohne Anmeldung ein Startproblem, einen Engpass oder ein erreichtes Kontingent, kann die optionale Automatik eine Route pausieren und einen anderen Tunnel versuchen. Der Auftrag kann auch warten. Downloads mit Konto oder verbindlicher Route sind ausgenommen. Die Kontingente und Wartezeiten des Anbieters gelten weiterhin.</p>
</details>

<details>
<summary>VPN-Profile importieren und öffentliche Listen durchsuchen</summary>

<p>Der Quellenbrowser liest unterstützte Feeds, GitHub-Listen und ausgewählte öffentliche Anbieterseiten aus. Er sammelt passende VPN- und Proxyprofile zur Prüfung und unterscheidet direkte Importe, manuelle Downloads, Kontozugänge und Web-Proxys. Eigene Profile bleiben separat. Ein Eintrag in einer öffentlichen Liste sagt nichts über die Zuverlässigkeit des Anbieters aus.</p>
</details>

<details>
<summary>BitTorrent, Magnetlinks und einzelne Dateien</summary>

<p>Öffne eine lokale Torrent-Datei im Format BitTorrent v1 oder füge einen Magnetlink oder eine Torrent-URL ein. Bei gleichen Dateinamen helfen Pfad und Größe bei der Auswahl. Du siehst den Status von Trackern und Übertragungen. Für das Weiterverteilen kannst du Dauer, Uploadrate und Verhältnis von gesendeten zu empfangenen Daten festlegen. I2P-Torrents nutzen eine eigene Verbindung.</p>
</details>

<details>
<summary>Usenet, NZB-Feeds und externe Programme</summary>

<p>Prüfe NZB-Einträge aus einem Newznab-Indexer oder einem unterstützten HTTPS-Feed. Filtere Titel und lege Prüfzeiten fest. Übergib einen ausgewählten Auftrag an ein eingerichtetes SABnzbd oder NZBGet und verfolge den gemeldeten Fortschritt. Der externe Client benötigt eigenen Usenet-Zugang. Die Übergabe einer NZB-Datei allein bestätigt den Übertragungsweg der Artikel nicht.</p>
</details>

<details>
<summary>Klassische Tauschbörsen und Freigaben im Heimnetz</summary>

<p>Bei eD2k und Kad stellst du Suche, Übertragung und eingehende Anfragen getrennt ein. Hinzu kommen Werkzeuge für Gnutella und OpenNap. Für WinMX, Ares und FastTrack stehen ausgewählte Such- und Netzwerkfunktionen mit eingerichteten Gegenstellen bereit. Der Umfang hängt vom Protokoll und von erreichbaren Teilnehmern ab. Im Heimnetz kannst du private FTP- oder FTPS-Freigaben vor dem Öffnen prüfen.</p>
</details>

<details>
<summary>Frei empfangbares Fernsehen, Internetradio und Aufnahmen</summary>

<p>Prüfe M3U- und HLS-Listen, durchsuche öffentliche Quellen für frei empfangbare Sender und Internetradio und ordne den Sendern Programmführer zu. Der Windows-Player bietet Aufnahmen, einen Miniplayer und eine Suche in Untertiteln. Die Wiedergabe hängt vom Sender und den installierten Komponenten ab. Manche Quellen benötigen zusätzlich yt-dlp oder FFmpeg. Beachte die Rechte für Empfang und Aufnahmen.</p>
</details>

<details>
<summary>Streaming-DLLs, Video-Upscaling und GPU-Effekte</summary>

<p>Der integrierte Streamingplayer prüft eine bestimmte Version von <code>libmpv-2.dll</code>. Diese DLL fehlt im Windows-Paket Build 5. Für die vollständige Wiedergabe ist die passende Komponente erforderlich. Die Grafikeinstellungen bieten Optionen für das Hochskalieren von Videos und die Berechnung von Zwischenbildern. Für NVIDIA DLSS und Streamline müssen GPU, Treiber, Laufzeitdateien und das Zusatzprogramm VideoRTX zusammenpassen. Eine DLL allein aktiviert die Effekte nicht.</p>
</details>

<details>
<summary>CLI, MCP und zentrale KI-Steuerung im Heimnetz</summary>

<p>Im Windows-Installationsordner zeigt <code>&amp; ".\dist\Windows\multitunneldl-cli.exe" schema</code> die Befehle. <code>&amp; ".\dist\Windows\multitunneldl-cli.exe" status</code> liest Warteschlange und Profilstatus. <code>&amp; ".\dist\Windows\multitunneldl-cli.exe" mcp</code> startet den lokalen MCP-Server über die Standardein- und -ausgabe. Ein KI-Client kann mit <code>playlist_preview</code> den Text einer Senderliste prüfen, ohne die Sender zu kontaktieren. Unter Debian heißen die Aufrufe <code>multitunneldl commands</code> und <code>multitunneldl mcp</code>. Dort übernimmt die CLI Downloads und MCP bietet Vorschauen.</p>
<p><strong>Ein KI-Client für die Suite.</strong> Die optionale SharedApps-Anbindung von <a href="https://github.com/oktay-du/SharedSetup">SharedSetup</a> bündelt die lokalen Werkzeuge. Mit <code>apps_find</code> und der App-Kennung <code>multitunneldl</code> findest du die Funktionen. Im Heimnetz wählst du einen gekoppelten Windows-PC ausdrücklich aus, um den App-Status abzurufen oder einen Start anzufordern. Freigaben und Bestätigungen am Zielrechner gelten weiterhin. Die einzelnen MCP-Werkzeuge der App bleiben lokal.</p>
</details>

## Windows

Öffne die EXE und bestätige in SharedSetup den Zielordner und die Lizenzen. Für ein Update schließt du die App und öffnest die neue EXE. Desktop, CLI und MCP sind im selben Paket enthalten. Wenn du keine Netzwerkverwaltung brauchst, entferne das Häkchen bei „SharedSetup Network“. Die Option richtet einen Autostart für dein Benutzerkonto ein.

Füge zuerst einen Link ein, wähle den Zielordner und prüfe die Route. Ein Download über eine direkte Verbindung nutzt keinen VPN-Tunnel.

Starte die Befehle einzeln in PowerShell im Installationsordner. Die zweite Zeile startet den MCP-Server.

```powershell
& ".\dist\Windows\multitunneldl-cli.exe" schema
& ".\dist\Windows\multitunneldl-cli.exe" mcp
```

## Debian

Die native x64-CLI lädt Dateien direkt oder über einen HTTP-Proxy. MCP unterstützt unter anderem die Vorschau von Wiedergabelisten. Windows-Tunneltreiber und Desktop sind nicht enthalten.

```sh
sudo apt install ./multitunneldl_0.8.42-5_amd64.deb
multitunneldl commands
multitunneldl mcp
```

[Debian · CLI & MCP](packaging-deb/HOWTO.md)

<details>
<summary>Mit CLI oder MCP installieren und aktualisieren</summary>

Prüfe im Downloadordner den Plan für einen leeren Zielordner.

```powershell
$setup = ".\MultiTunnelDL-0.8.42-x64.exe"
$ziel = "$env:LOCALAPPDATA\Programs\MultiTunnelDL"
$env:SHAREDSETUP_REPORT = "$env:TEMP\mt-plan.txt"
Start-Process $setup -Wait -ArgumentList "--plan install `"$ziel`" --no-network"
Get-Content $env:SHAREDSETUP_REPORT
```

Erst nach Prüfung und Zustimmung zu den Lizenzen im Assistenten ausführen.

```powershell
Start-Process $setup -Wait -PassThru -ArgumentList "--apply install `"$ziel`" --confirm --accept --no-network"
```

Für ein Update verwende den registrierten Ordner und ersetze in beiden Befehlen `install` durch `update`. Starte für MCP die Setup-EXE mit `--setup-mcp`. `setup_plan` zeigt die Aktion an. `setup_install` / `setup_update` führen sie nach lokaler Bestätigung aus.

</details>

<details>
<summary>Quellcode und Paketbau</summary>

Alle Windows-Releases verwenden SharedSetup. Für den Paketbau gelten die versionierten Vorgaben im [SharedSetup catalog](https://github.com/oktay-du/SharedSetup/tree/fa5fb37b516e22ccc8295265cbfc7be0e0c46109/catalog). Der Debian-Build liest seine Abhängigkeiten mit `SHAREDSETUP_COMMIT=fa5fb37b516e22ccc8295265cbfc7be0e0c46109`.

[Source build](source/BUILD.md)

</details>

[License](LICENSE) · [Issues](https://github.com/oktay-du/MultiTunnelDL/issues) · [Security](https://github.com/oktay-du/MultiTunnelDL/security/policy)
