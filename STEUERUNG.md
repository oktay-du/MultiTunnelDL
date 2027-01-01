# MultiTunnelDL 0.8.37 – privater Entwicklungsstand


## Einstellungen unter Windows

Die linke Navigation führt zu „Einstellungen“. „Alle Einstellungen“ zeigt auch Downloads, Protokolle, VPN, Geräte und Erweiterungen. Die Suche findet zum Beispiel „FFmpeg“, „RTX“ und „Downloadlimit“. Die Pfeile öffnen die Unterseiten. „Zurück“ bricht einen laufenden Unterdialog ab. Zum Übernehmen die jeweilige Schaltfläche „Speichern“ verwenden.

Windows bleibt die Hauptplattform. Das Linux-Paket startet mit Wine denselben Desktop, dieselbe CLI und denselben MCP-Server. Unter Linux zeigen `./MultiTunnelDL --cli schema` und `./MultiTunnelDL --mcp` mit `tools/list` den gesamten Katalog. Windows-Netzwerkfilter, Windows-VPN-Treiber und Windows-Updateinstallation stehen unter Wine nicht zur Verfügung. Die kleinere GTK-Ausgabe ist unter `./MultiTunnelDL --native` separat erreichbar. Für sie stehen die folgenden neun gemeinsamen Aktionen bereit.

| CLI | MCP | Eingabe |
| --- | --- | --- |
| capabilities | capabilities | keine |
| app.update.status | app.update.status | keine, nur lokal |
| app.update.check | app.update.check | keine, stabile Version prüfen |
| app.update.install VERSION PRÜFKENNUNG --confirmed | app.update.install | target, review_id, confirmed |
| model-list | model_list | keine |
| model-answer - | model_answer | Text |
| model-summary - | model_summary | Text |
| playlist-preview - | playlist_preview | M3U/HLS-Text |
| search-text-preview TEXT | search_text_preview | Suchtext |

Die Versionsnummer des Steuerungsformats steht in `result.contractVersion`. Die Tabelle beschreibt den gemeinsamen Teil. Mit `schema` und `tools/list` können Clients die weiteren Aktionen der jeweiligen Plattform ermitteln. Zusätzliche Windows-Aktionen behalten ihre bisherigen Namen. Bei `-` liest die CLI UTF-8 über stdin. Für MCP heißt das Textargument `text`. CLI-Ausgaben enthalten `ok`, `result`, `error` und gegebenenfalls `errorCode`. MCP liefert das Objekt als `structuredContent` und als JSON-Text. KI-Ausgaben bleiben ungeprüfte Daten.

## Update für Windows x64

In Einstellungen → Update zeigt „Nach Updates suchen“ die stabile Version der eigenen GitHub-Releases. Dieser private Build enthält keine voreingestellte Quelle. Solange keine Quelle freigegeben ist, die separate EXE verwenden. Eine Quelle kann später über MULTITUNNELDL_UPDATE_REPOSITORY im Format Eigentümer/Projekt bereitgestellt werden. Keine Zugangsdaten einfügen. Die Linux-Vorschau meldet für Windows-Pakete „incompatible“.

„Update installieren“ bestätigt genau die angezeigte Version. Die Anwendung prüft Angebot, Downloadgröße, SHA-256, Ed25519 und Produkt vor der Übergabe. Nur ein erfolgreicher Start des Updaters schließt die grafische App. CLI und MCP beenden keine fremde Instanz. Vor dem Bestätigen im Updater offene Instanzen selbst schließen. Der Status handoff bedeutet nur Übergabe. Nach dem nächsten Start zeigt app.update.status die tatsächliche Version. MCP benötigt zusätzlich die vom Host für das bestätigte Angebot gesetzte Umgebungsvariable MULTITUNNELDL_MCP_UPDATE_REVIEW mit der konkreten Prüfkennung. Dafür bei Bedarf den MCP-Prozess neu starten.

## Entwicklung

.NET SDK 10 verwenden. Die Shell-Beispiele laufen aus dem Projektordner. Die Windows-Desktop-App benötigt unter Windows die .NET Desktop Runtime 10 x64. Die optionale Aufgaben-API braucht zusätzlich die ASP.NET Core Runtime 10. Die Linux-CLI benötigt die .NET Runtime 10. Die ausführbaren Dateien sind Test-Builds ohne Updategarantie, externe Tunnelpakete oder vollständiges Medienpaket. Vorhandene Installationen und echte Profile getrennt halten.

```sh
dotnet build src/Cli -c Release -p:MTDLPortable=true
cli=src/Cli/bin/Release/net10.0/multitunneldl-cli.dll
dotnet "$cli" capabilities
printf '#EXTM3U\n#EXTINF:-1,Beispiel\nhttps://example.org/a.m3u8\n' | dotnet "$cli" playlist-preview -
python3 tools/control_smoke.py "$cli"
```

Für einen Windows-Cross-Build unter Linux kann `dotnet publish src/Desktop -r win-x64 --self-contained false -p:EnableWindowsTargeting=true -c Release` verwendet werden. Das bestehende Build.ps1 bleibt der Einstieg unter Windows. VideoScale braucht für den vollständigen Paketbau MakePri.exe auf Windows. Die Offline-Tests unter Linux verwenden einen flüchtigen, prozessgebundenen Schlüssel ausschließlich bei versiegeltem Offline-Testlauf. Sie prüfen damit keine Windows-DPAPI. Echte geschützte Linux-Profile bleiben gesperrt.

## Lokales Modell unter Linux x64

Optional für die beiden Textbefehle. Das Skript lädt die im Katalog festgelegte Microsoft-Ausgabe von Phi-3 Mini 4K Instruct Q4 und llama.cpp b13171 für CPU. Es prüft die SHA-256-Werte vor der Installation. Rund 2,5 GB freien Platz einplanen. Das Modell ist nicht im Projektarchiv enthalten. Die Windows-Installation und die Windows-Modellpfade bleiben getrennt. Ein Client darf die Modellinstallation nicht selbst auslösen.

```sh
export MULTITUNNELDL_DATA="$HOME/.local/share/MultiTunnelDL"
bash tools/install-phi3-linux.sh
dotnet "$cli" model-list
printf 'Was ist die Hauptstadt von Frankreich? Antworte mit einem Wort.' | dotnet "$cli" model-answer -
python3 tools/control_smoke.py "$cli" --model
```

Der optionale Test gibt synthetische Daten an das lokale Modell. Er prüft die Kommunikation und bei der Wissensfrage die erwartete Stadt. Für die Zusammenfassung prüft er nur, dass eine Antwort vorliegt. Modellantworten können falsche Details enthalten.

## Modellwahl seit av1.2

Die Auswahl auto routet Fragen und Zusammenfassungen aus Desktop, CLI und MCP über Jarvis. Vor einer freigegebenen lokalen Zuordnung bleibt die Anfrage mit jarvis_untrusted gesperrt. Nach bestätigter Bindung an eine ausschließlich lokale AI Suite setzt der lokale Starter MTDL_JARVIS_LOCAL=1 nur für den Prozess. Die Einstellung ist keine Serverauthentisierung. Ein fest gewähltes Modell bleibt fest gewählt. Unter Linux setzt der direkte optionale Phi-3-Test oben eine eigene Auswahl phi3-gguf voraus. Bei Automatik sendet auch --model seine Testtexte an Jarvis.

POST http://127.0.0.1:8091/v1/chat/completions mit model auto, stream false, je einer System- und Nutzernachricht sowie X-App-Id=mtdl, X-App-Task=answer oder summary und X-App-Local-Only=1. Kein Proxy, keine Weiterleitung, keine Werkzeuge. Bei Fehler oder fehlender Freigabe endet die Anfrage. Die Suite verwaltet die GPU für ihre eigenen Chat-Aufträge. Direkt ausgewählte Modelle, Video und andere GPU-Arbeiten nutzen den getrennten GPU-Vertrag laut GPU-PLANUNG.md. Der Windows-Befehl hermes-local bleibt ein optionaler Coding-Einstieg. Die gesonderten Befehle für Silica, Phi, lokale OCR und semantische Suche behalten ihre ursprüngliche Bedeutung.

## Verbindungen

`dotnet "$cli" mcp` spricht JSON-RPC über stdin und stdout. MCP, CLI und der gestartete Linux-Modellprozess benötigen keinen offenen TCP-Port. Die separate Windows-API bindet an 127.0.0.1 mit einem expliziten Port von 1024 bis 65535 und einer separaten Bearer-Tokendatei. Der optionale Ollama-Client nutzt 127.0.0.1 auf Port 11434. Der Test startet keinen Ollama-Server.
