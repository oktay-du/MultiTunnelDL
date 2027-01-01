# MultiTunnelDL 0.8.42 für Windows x64

Diese private Quellübergabe enthält den Entwicklungsstand mit SharedSetup-v3-Client. Die 20 Einträge in `CHANGES-v3.json` beschreiben den Unterschied zum früheren App-Stand. `SHA256SUMS` erfasst alle übrigen Dateien dieser Übergabe. Die Versionsquelle ist `Directory.Build.props` (Element `Version`). Das Feld `Version` in `packaging/multitunneldl.json` muss übereinstimmen.

## Voraussetzungen für den fertigen App-Ordner

In einen kurzen, leeren Pfad entpacken. Den vollständigen Baum einschließlich versteckter Dateien beibehalten. Aus dem Verzeichnis mit dieser Datei arbeiten. Die Eingaben als unveränderte Archive im benachbarten Ordner `..\BuildInputs` bereitstellen.

* PowerShell 7 und .NET SDK 10.0.405 x64 mit `dotnet` im Suchpfad. Für NuGet werden die offiziellen Pakete oder ein bereits gefüllter Cache benötigt. Die fünf Projekt-Lockdateien in `packaging/locks` gelten für diesen win-x64-Befehl. Die Wiederherstellung erfolgt im gesperrten Modus.
* Reguläres CPython 3.14.11 x64 mit GIL und experimentellem JIT. Der Windows-Python-Launcher muss dafür `py -3.14` auflösen. Alternativ direkt die entsprechende python.exe verwenden. Der App-Build benötigt nur die Python-Standardbibliothek.
* [ASP.NET Core Runtime 10.0.16 x64](https://builds.dotnet.microsoft.com/dotnet/aspnetcore/Runtime/10.0.16/aspnetcore-runtime-10.0.16-win-x64.zip) unter dem Namen `aspnetcore-runtime.zip`.
* [Windows Desktop Runtime 10.0.16 x64](https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.zip) unter dem Namen `windowsdesktop.zip`.
* [.NET Framework 4.8 Referenzassemblies 1.0.3](https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/1.0.3/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg) unter dem Namen `Microsoft.NETFramework.ReferenceAssemblies.net48.1.0.3.nupkg`.

Die drei öffentlichen Archive sind externe Build-Eingaben. Die SHA-512-Werte der Laufzeiten stehen in `tools/package_desktops.py`, der SHA-256-Wert des Referenzpakets in `tools/WindowsStart/pack.py`. Der Build prüft diese Werte vor der Verwendung. Die Medienressourcen in `tools/WindowsStart/Medien-x64.zip` und die benötigten nativen DLLs in `src/Core` sind mitgelieferte Eingaben. Hinweise und Lizenzen stehen in `THIRD_PARTY.md`, `docs/native-licenses.md` und `licenses/`. Optionale Modelle, Dienste, Treiber und SDKs für separate native Neubauten gehören nicht zum App-Build.

## Build für den Installer-Chat

```powershell
$ErrorActionPreference = 'Stop'
$env:MTDL_RUNTIME_ZIPS = (Resolve-Path '..\BuildInputs').Path
$env:MTDL_NET48_REFS = (Resolve-Path '..\BuildInputs\Microsoft.NETFramework.ReferenceAssemblies.net48.1.0.3.nupkg').Path
$env:MTDL_PYTHON_JIT = '1'
py -3.14 -ISB .\tools\python314.py tools/build_windows_payload.py
if ($LASTEXITCODE -ne 0) { throw 'MultiTunnelDL-Build fehlgeschlagen' }
```

Der Befehl erzeugt ausschließlich den unsignierten Windows-App-Ordner und das separate Inventar. Er verlangt ein leeres oder fehlendes `dist/Windows` und ein noch nicht vorhandenes `dist/SharedSetupInput`. Für einen zweiten Build neu entpacken. Der Helfer nutzt die vorhandenen Projektfunktionen für Desktop, Starter, Laufzeiten und Datenschutzprüfung. Er prüft die vier Programme, das Profil, die Lizenzpfade, die Laufzeitdateien und die erwartete Anzahl von 695 Dateien. Bei geänderter Paketstruktur müssen auch die Erwartungen des Profilstarters neu geprüft werden.

| Zweck | Pfad relativ zum Quellordner |
| --- | --- |
| App-Ordner vor der Installer-Erstellung | `dist/SharedSetupInput/MultiTunnelDL/` |
| Einstieg laut Profil, benötigt .NET Framework 4.8 | `dist/SharedSetupInput/MultiTunnelDL/MultiTunnelDL starten.exe` |
| Desktop | `dist/SharedSetupInput/MultiTunnelDL/dist/Windows/MultiTunnelDL.exe` |
| Weitere Programme im selben Windows-Ordner | `multitunneldl-cli.exe` (auch MCP), `multitunneldl-api.exe`, `multitunneldl-recovery.exe` |
| Inventar außerhalb des App-Ordners | `dist/SharedSetupInput/files.json` |
| SharedSetup-Profil | `packaging/multitunneldl.json` |
| Name der separat erzeugten Installer- und Update-EXE für diese Version | `MultiTunnelDL-0.8.42-x64.exe` |

Für den Installer den **gesamten App-Ordner** und das Profil übergeben. Persönliche Einstellungen werden erst am Ziel über die Erhaltungsregeln des Profils berücksichtigt. Das separate Inventar dient nur dem optionalen Profilstarter. Für dessen Neubau die drei Dateien aus `packaging/ProfileStarter` und das frisch erzeugte `files.json` zusammen in ein separates Arbeitsverzeichnis kopieren. Dort mit Go (geprüft mit 1.27.5) für Windows amd64 den Befehl `go build -trimpath -buildvcs=false -ldflags="-s -w -buildid=" -o MultiTunnelDL-Profilstart.exe main.go` verwenden. Das Inventar ist an den konkreten Build gebunden.

## Grenze zum signierten Release

Der App-Ordner braucht keine privaten Abhängigkeiten. **Für das signierte Release fehlen absichtlich der private Ed25519-Schlüssel** (`MTDL_SIGNING_KEY`) **und das Archiv früherer Release-Dateien** (`MTDL_RELEASE_HISTORY`). Der öffentliche Prüfschlüssel und die geprüften historischen Metadaten liegen bei. Vorhandene Installationsverzeichnisse, frühere Installer, deren generierte Signaturen und alte Build-Locks sind keine Eingaben für diesen App-Ordner.

`docs/SharedSetup-v3.md` beschreibt die clientseitige Freigabe für Python-Rollen. Die Installer-Integration in `tools/shared_setup.py` verwendet weiterhin die separat bezogene, per Prüfsumme festgelegte Engine von `oktay-du/SharedSetup` mit Tag `v2`. Die zugehörigen Lizenztexte einschließlich PolyForm Noncommercial 1.0.0 stehen in `packaging/SharedSetup-LICENSES.txt`. Das Engine-Archiv kann über `MTDL_SHAREDSETUP_ZIP` bereitgestellt werden. Eine produktive v3-Engine ist nicht enthalten. Die Release-Pipeline erzeugt eigene geprüfte Pakete und akzeptiert keinen beliebig geänderten App-Ordner als signierten Eingang.

Der vollständige private Release-Befehl unter Linux x64 lautet `bash Build-Desktops.sh "$MTDL_RUNTIME_ZIPS" -warnaserror`. Dafür gelten zusätzlich `packaging/README.md` und `tools/WindowsUpdate/README.md` mit PowerShell, OpenSSL, Wine, Python-Abhängigkeiten und externen Eingaben. Vor einem geänderten signierten Release die Version erhöhen und das Profil abgleichen. Bereits archivierte Versionen unverändert lassen.

## Prüfungen

Vor dem Build unter Linux im entpackten Verzeichnis `sha256sum --quiet -c SHA256SUMS` ausführen. Für lokale Rollen-, Archiv-, Sprach- und CLI-Tests mit vorbereitetem NuGet-Cache, .NET SDK und CPython 3.14.11 steht `bash tests/PythonRoles/run-v3.sh` bereit. Ein Cross-Build für win-x64 ersetzt den Start- und Installationstest unter nativem Windows nicht.
