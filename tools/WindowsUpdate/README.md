# MultiTunnelDL für Windows x64 installieren und aktualisieren

Die Datei heißt `MultiTunnelDL-<Version>-x64.exe`. Zu jedem Windows-Release gehört genau eine kombinierte Installer- und Update-EXE. Sie enthält den Starter, die Programme, die Medienkomponenten und die lokale .NET-10-Laufzeit. Der Updater selbst nutzt .NET Framework 4.8. Optionale Modelle, Treiber und externe Dienste werden separat verwaltet.

## Auf dem Laptop

1. MultiTunnelDL einschließlich CLI, MCP und API schließen. Die EXE unter demselben Benutzerkonto starten.
2. Den erkannten Ordner prüfen. Für ein Update den bisherigen Ordner mit `dist` oder `Windows` auswählen und auf „Update installieren“ klicken. Für die Erstinstallation einen neuen oder leeren Ordner angeben und bestätigen.
3. Über „MultiTunnelDL starten.exe“ starten. Den bisherigen Datenpfad und gegebenenfalls `MULTITUNNELDL_DATA` beibehalten.

Der Updater merkt sich den Installationsort unter `%LOCALAPPDATA%\MultiTunnelDL-Setup\install.txt`. Über `--root` kann die App einen Pfad vorschlagen. Verknüpfungen sind optional. Eigene Dateien bleiben erhalten. Abweichende oder gesperrte Programmdateien stoppen den Vorgang. Ersetzte Programme liegen im angezeigten Unterordner `Safety…`. Bei Schreibfehlern versucht der Updater die Änderungen zurückzunehmen. Nach einem Stromausfall kann eine manuelle Wiederherstellung nötig sein. Benutzerdaten separat sichern.

## Lokaler Release-Build

Benötigt werden Linux x64, .NET SDK 10, Python mit cryptography und OpenSSL 3. Für `Build-Desktops.sh` die folgenden Umgebungsvariablen als absolute Pfade setzen.

- `MTDL_NET48_REFS` verweist auf Microsoft.NETFramework.ReferenceAssemblies.net48.1.0.3.nupkg.
- `MTDL_SIGNING_KEY` verweist auf die private 32-Byte-Schlüsseldatei außerhalb des Projekts. Den Schlüssel niemals einchecken oder mitliefern.
- `MTDL_RELEASE_HISTORY` verweist auf das lokale Archiv der früheren Versionen. Die historischen ZIP-Prüfsummen bis 0.8.36 stehen in build.py. Ab 0.8.37 archiviert der Release-Build die geprüfte EXE automatisch unter `Matrix-<Version>/`. Bereits archivierte EXEs bleiben erhalten. Für einen geänderten Release eine neue Produktversion verwenden. Der Folge-Build verifiziert diese EXEs und übernimmt die Dateiprüfsummen für beide Ordnerstrukturen.

Die Produktversion kommt aus Directory.Build.props. Den Build mit `bash Build-Desktops.sh /pfad/zu/laufzeiten` ausführen. Das Paket wird vor dem Signieren auf private Daten geprüft. Beide Desktoparchive, die EXE und SHA256SUMS.txt werden erst nach erfolgreicher Prüfung der EXE nach dist übernommen. Der Aufruf veröffentlicht nichts.

Check.cs als separates .NET-10-Testprogramm mit AssemblyName DownloadIntake gegen den portablen Core und BouncyCastle.Cryptography bauen. Aus dist/Windows mit der signierten EXE und zwei entbehrlichen entpackten Testinstallationen starten, zuerst das klassische Paket und dann die Desktop-Ausgabe. Die Tests verändern beide Kopien und prüfen auch eine frische Installation. Vor einer öffentlichen Freigabe zusätzlich unter nativem Windows testen.

## Spätere Freigabe

Die Ed25519-Projektsignatur AV-WIN64-1 ist unabhängig von Windows Authenticode. Der öffentliche Schlüssel in public.hex muss mit AppUpdate.cs übereinstimmen. Nur nach einer ausdrücklichen Freigabe die geprüfte EXE in einem unveröffentlichten Entwurf zum passenden Tag vX.Y.Z bereitstellen. Der genehmigte Tag-Workflow prüft Dateinamen, Signatur, Prüfsumme, Anwendungsversion und Laufzeit vor dem Ergänzen des Entwurfs. Der private Signaturschlüssel bleibt lokal.
