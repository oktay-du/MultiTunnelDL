# MultiTunnelDL 0.8.36 · Matrix

Ausgangspunkt waren 316 Aufnahmen der Version 0.8.35. Aufgefallen sind weiße Bildlaufleisten, helle Restflächen hinter Spaltenköpfen, uneinheitliche Auswahlfelder und zu breite Aktionsleisten. Die Änderungen betreffen unter anderem Suche, Mediathek, Netzwerkeinstellungen, Listen und Formulare. Zusätzliche Kategorien der Mediathek stehen unter „Weitere Kategorien“.

Für die Windows-Oberfläche wurde ein isoliertes Wine-Testprofil mit Beispieldaten verwendet. Die Prüfung umfasst auch das Verkleinern auf 940 × 590 und die Rückkehr zur größeren Ansicht. Lange Formulare können dabei horizontal und vertikal scrollen. Native Eingabezustände, Windows-Systemdialoge und die Skalierung auf dem Zielgerät können abweichen.

Die Tests des gemeinsamen Kerns und der Anbindungen bestanden in 108 Offline-Fällen, 25 GPU-Regeltests und zehn Tests der Studio-Brücke. Es gab keinen Test an echter GPU-Hardware oder mit produktiven Konten.

## Verlauf vor 0.8.36

# MultiTunnelDL 0.8.35 · Matrix

Privater Windows-x64-Teststand. Der Build wurde mit .NET 10 für Windows erstellt. Compilerwarnungen wurden als Fehler behandelt. Die Oberfläche lief mit isolierten Testdaten unter Wine.

- Das Vergleichsprofil enthält alle 65 zuvor erfassten Seiten und 19 weitere. Die Übersicht gruppiert die 84 Seiten in zwölf Bereiche.
- Im Durchlauf unter Wine wurden die Seiten, Register und befüllten, aktiven Dropdowns mit Bildschirmfotos protokolliert. Elf Unterformulare wurden über ihre Schaltflächen geöffnet und über „Zurück“ verlassen. Darunter waren NZB-Indexer, RSS-Feed, Usenet-Server, Tracker, Paketregeln, Mediengerät, AirPlay-Gruppen, WinMX, Ares, LocalSend und Hoster-Katalog. Für diese Aufrufe gab es jeweils nur das Hauptfenster.
- Lokale Tests des gemeinsamen Kerns und der Anbindungen bestanden in 108 Offline-Fällen, 25 GPU-Regeltests und zehn Tests der Studio-Brücke.
- Die Tests decken keine echte Windows-Installation, Hardwarebeschleunigung, produktiven Logins, verbundenen Geräte oder sämtliche datenabhängigen Menüs ab. Der abgeschottete Test verwendet für die Einrichtung eines Mediengeräts eine leere Adapterliste. Vollbild und Miniplayer verfügen weiterhin über eine eigene Anzeige.

Beim Wechsel zwischen eingebettetem Heimkino, Vollbild und Miniplayer konnte das Bildschirm-Overlay einen Fensterkonflikt auslösen. Nach der Korrektur liefen drei vollständige Wechsel unter Wine ohne laufenden Videostream durch.

## Verlauf vor 0.8.35

# MultiTunnelDL 0.8.34 · Matrix

Privater Windows-x64-Teststand mit separatem grafischen Updater. Die bisherige Testhistorie steht weiter unten und bezieht sich auf ältere Versionen.

Der Windows-Build wurde aus Linux mit .NET SDK 10.0.405 und als Fehler behandelten Compilerwarnungen erstellt. Die Windows-Oberfläche lief unter Wine mit Testprofilen. Die lokale Linux-Prüfung umfasste 108 Offline-Fälle und 25 GPU-Planungstests. Die Releasequelle wurde mit synthetischen Antworten und signiertem Testpaket geprüft. Es gibt keine freigegebene Onlinequelle. Ein Test auf dem Windows-Laptop, echte GPU-Last, Bildschirmleser und vollständige DPI-Prüfungen stehen aus.

## Frühere Prüfergebnisse

# MultiTunnelDL 0.8.33 · privater Teststand vom 28.12.2026

Grundlage ist der Cloud-Quellstand vom 22.12.2026. Die Versionsnummer blieb erhalten. Die Pakete sind unvollständige Testfassungen ohne Installer und enthalten keine Modellgewichte. Vor einem Test echte Daten sichern und eine getrennte Testumgebung verwenden.

## Ergebnis

| Prüfung | Befund |
| --- | --- |
| Windows x64 mit SDK 10.0.405 | Desktop, CLI, API und Recovery unter Linux für Windows kompiliert. Die vier Ausgaben nutzen dieselbe Core.dll. Compilerwarnungen sind offen. |
| Windows-Laufzeit | Hier fehlen Windows und GPU. Start, Installer, Treiber, VideoScale-Paketierung mit MakePri, Windows-KI und GPU sind ungeprüft. |
| Linux x64 | .NET 10, derselbe Quellkern mit eigener Zielplattform, sechs freigegebene Aktionen. Keine Freigabe für Desktop, echte Profile, Tunnel oder Live-Downloads. |
| CLI und MCP | Test mit leerem Datenverzeichnis bestanden. Mit echtem Modell bestanden acht MCP-Aufrufe einschließlich Fehlerfällen. |
| Linux-Offline-Tests | 98 von 108 bestanden, 10 fehlgeschlagen, 0 mit Zeitüberschreitung. |
| Statische Offline-Prüfung | Fehlgeschlagen. Im originalen und im bearbeiteten Stand je 49 Meldungen, nach Dateiname und Art gleich verteilt. Zwei Bind-Aufrufe und 47 Hinweise auf potenziell ungeschützte Ein- oder Ausgabe sind zu prüfen. |

## Lokale KI

Die Prüfsummen von Phi-3 Mini 4K Instruct Q4 und llama.cpp b13171 wurden geprüft. Auf der CPU lief das Modell lokal ohne Modellserver. Über CLI und MCP lautete die Antwort auf die Frage nach der Hauptstadt Frankreichs „Paris“. Bei der Zusammenfassung ergänzte das Modell eine eintägige Pause, obwohl der Testtext nur die Abfahrt am Samstag und die Ankunft am Sonntag erwähnte. Der Test prüft bei Zusammenfassungen nur, ob Text zurückkommt. Aussagen vor der Weiterverwendung prüfen.

## Noch offen

Fehlgeschlagene Fälle insgesamt (10)

- `acceptance-matrix`
- `action-list`
- `content-export`
- `content-package`
- `local-users`
- `local-vision`
- `nzb-feeds`
- `overlay`
- `profile-fido`
- `search-workflow`

Betroffen sind unter anderem Windows-Benutzerkonten, Laufwerkspfade, OCR, native Bibliotheken sowie Such- und Aktionsabläufe. Die Linux-Offline-Tests verwenden einen nur im versiegelten Testprozess gültigen Schlüssel. Sie bestätigen keine Windows-Profilverschlüsselung. Die beiden simulierten I2P-Fälle mit einer Wartezeit von mindestens einer Minute erhielten im abschließenden Lauf wie alle anderen Fälle 160 Sekunden Zeit.

## Tests wiederholen

Die Befehle aus STEUERUNG.md gelten im Quellordner. In der entpackten Linux-Vorschau im Verzeichnis Linux mit .NET 10 beginnen.

```sh
dotnet ./multitunneldl-cli.dll capabilities
MULTITUNNELDL_DATA="$(mktemp -d)" python3 tools/control_smoke.py ./multitunneldl-cli.dll
```

Für die optionale Modellprüfung nach der Einrichtung aus STEUERUNG.md im selben Verzeichnis ausführen.

```sh
python3 tools/control_smoke.py ./multitunneldl-cli.dll --model
```

Unter Windows im Verzeichnis Windows mit der .NET Desktop Runtime 10 x64 beginnen. Für die optionale API wird die ASP.NET Core Runtime 10 x64 gebraucht.

```powershell
.\multitunneldl-cli.exe capabilities
```

Der vorbereitete CI-Workflow wurde nur lokal auf seine YAML-Syntax geprüft. Es gab keine Veröffentlichung und keinen Lauf bei GitHub.
