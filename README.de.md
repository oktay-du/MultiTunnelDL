# MultiTunnelDL

[![Latest release](https://img.shields.io/github/v/release/oktay-du/MultiTunnelDL)](https://github.com/oktay-du/MultiTunnelDL/releases/latest) [![Downloads](https://img.shields.io/github/downloads/oktay-du/MultiTunnelDL/total)](https://github.com/oktay-du/MultiTunnelDL/releases) [![Windows installer](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml/badge.svg?branch=main)](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml) [![Security policy](https://img.shields.io/badge/security-policy-475569)](https://github.com/oktay-du/MultiTunnelDL/security/policy)

**Für jeden Download die Verbindung wählen**

Lade eine Datei über einen VPN-Tunnel und eine andere direkt herunter. In der Warteschlange siehst du den Fortschritt und den Zielordner für jeden Auftrag.

[Windows x64 · EXE](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/MultiTunnelDL-0.8.42-x64.exe) · [Debian · DEB](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/multitunneldl_0.8.42-5_amd64.deb)

[Projektseite](https://oktay-du.github.io/MultiTunnelDL/) · [Release v0.8.42-build.5](https://github.com/oktay-du/MultiTunnelDL/releases/tag/v0.8.42-build.5) · [SHA-256](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/SHA256SUMS.txt) · [English](README.md)

[![MultiTunnelDL · Windows](docs/images/mt-view-1.png)](https://oktay-du.github.io/MultiTunnelDL/#tour)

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
