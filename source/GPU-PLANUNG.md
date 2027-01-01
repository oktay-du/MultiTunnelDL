# MultiTunnelDL und Jarvis · GPU-Aufträge

**MultiTunnelDL 0.8.33 · privater Windows-Teststand.** Der Client ist vorbereitet. Das folgende Protokoll ist ein Vorschlag für die AI Suite und die anderen Apps. Ein funktionierender Jarvis-Server für diese Schnittstelle ist noch nicht nachgewiesen. Die Option „GPU-Aufträge über Jarvis einreihen (AI Suite)“ unter „KI und Datenschutz“ bleibt zunächst aus. Auf unabhängigen PCs bleibt der bisherige Betrieb erhalten. Auf demselben Laptop große Aufträge bis zum gemeinsamen Test nacheinander starten.

## So soll Jarvis entscheiden

1. **Frei.** Jarvis prüft den tatsächlichen Adapter, freie Ressourcen und bereits zugesagte Aufträge gemeinsam. Reicht die Kapazität, darf die App sofort beginnen. Ein offener Routerport sagt nichts über die GPU-Last aus.
2. **Belegt.** Jarvis zeigt den Grund, die Position und eine Schätzung oder „Wartezeit offen“. Während MultiTunnelDL auf eine Live-Verbesserung wartet, läuft das Originalvideo weiter. F8 zieht die Anfrage zurück. Eine Zuteilung gilt für die Dauer des Filters, nicht pro Einzelbild.
3. **Längere Wartezeit.** Vorschlag für Jarvis bei mehr als 30 Sekunden erwarteter Wartezeit oder 30 Sekunden ohne Prognose. „OMP rechnet noch etwa 8 Minuten. Für die Videoverbesserung am nächsten sicheren Punkt pausieren und danach fortsetzen?“ Zur Auswahl stehen „Weiter warten“, „Pause erlauben“ und „Anfrage zurückziehen“. Ist keine sichere Pause möglich, entfällt diese Auswahl. Bei unbekannter Dauer eines Videos die mögliche Dauer der Unterbrechung ausdrücklich nennen.
4. **Nach Zustimmung.** Erst einen bestätigten Zwischenstand sichern, laufende Arbeit bis zum sicheren Haltepunkt abschließen und die Ressourcennutzung messen. Erst dann den wartenden Auftrag starten. Nach bestätigter Freigabe den pausierten Auftrag genau einmal vom Zwischenstand fortsetzen, sofern er noch gewünscht und der Zustand gültig ist. Eine beendete oder im Leerlauf ausgeladene Qwen4-Instanz bleibt aus. Einen fremden Prozess niemals automatisch beenden.

## Was MultiTunnelDL bereits umsetzt

- Hermes lokal prüft vor jeder Übergabe an das Coding-Profil den wirksamen Kontext von mindestens 64.000 Plätzen, Q4_K_M, den KV-Cache q4_0 und genau einen parallelen Slot. Angefordert werden 65.536 Plätze. Das gilt auch für bereits geladene Modelle. Das normale GGUF-Profil behält seinen eigenen Kontext.
- Die Studio-Brücke lässt geliehene Modelle geladen. Vor dem Entladen eigener Modelle prüft sie Bestand, Modell, Anbieter und Lade-ID. Sie erzwingt keinen Abbruch. Nach einer Annahme fragt sie den Bestand erneut ab. Bei HTTP 409 versucht sie es im Prüfzeitraum erneut. Bleibt der Bestand nach rund 20 Sekunden unklar, meldet sie keine erfolgreiche Freigabe. Ein leerer Studio-Bestand allein beweist noch keinen freien Grafikspeicher.
- **Windows-Kompatibilität offen.** Fehlen im Studio-Bestand `cache_type_kv` oder `n_parallel` für Hermes oder die `load_request_id` bei selbst geladenen Modellen, bricht die Brücke vorsichtig ab. In diesem Fall kann das Modell geladen bleiben. Das ist auch bei ausgeschalteter Jarvis-Option zu prüfen. Wenn Studio die Daten nicht liefert, braucht es eine verlässliche Zuordnung im lokalen Dienst oder Adapter.
- Der optionale Client meldet `hermes`, `studio`, `gguf`, `phi-silica-rtx`, `aion-webgpu`, `phi3-ollama`, `image-caption`, `speech`, `cutout`, `scale`, `erase`, `image-enhance`, `benchmark`, `video-preview` und `video-live`. Die Live-Verbesserung erhält `interactive`, die übrigen Aufträge `normal`. Es gibt keinen automatischen Wechsel auf einen anderen Modellanbieter, wenn Jarvis ausfällt. Ein bereits laufender interaktiver Hermes-Chat muss kontrolliert beendet werden.
- Normale Wiedergabe, reine CPU-Pfade und die Windows-ML-CPU-Vorschau brauchen keine Zuteilung. Die Option erfasst keine beliebigen Fremdprogramme, direkten Modellaufrufe außerhalb der App oder sämtliche systemverwalteten Windows-KI-Funktionen. Die Linux-Vorschau behält ihre bisherige CPU-CLI und MCP-Unterstützung.

## Gemeinsamer API-Vorschlag v1

MultiTunnelDL sendet ausschließlich lokale HTTP-POST-Anfragen an `http://127.0.0.1:8091/v1/gpu/jobs`. Jarvis betreibt den Server. MultiTunnelDL öffnet dafür keinen Port. Keine Weiterleitungen, Cookies oder Proxys. Nur Metadaten, keine Pfade, Prompts, Medien oder Anbieterzugänge. Jarvis darf über diese Route weder Befehle ausführen noch Prozesse nach frei übergebenen IDs beenden.

Pro Auftrag erzeugt der Client eine Job-ID aus 32 Hexzeichen und einen zufälligen Bearer-Wert aus 32 Byte als 64 Hexzeichen. Jarvis bindet diesen bei `submit` an die Job-ID und prüft ihn bei jeder Folgeaktion. Authentifizierungsheader weder speichern noch protokollieren, serverseitig nur einen Prüfwert halten. Das schützt Folgeaktionen, beweist aber keine App- oder Serveridentität. Vor produktivem Einsatz lokalen Zugriff auf den Benutzer beschränken, fremde Browser-Ursprünge ablehnen, Auftragszahlen begrenzen und bei mehreren Benutzern einen beidseitig authentisierten Kanal vereinbaren.

**Beispiel für eine laufende Videoverbesserung** 

```json
{"version":1,"jobId":"11111111111111111111111111111111","action":"submit","client":"multitunneldl","work":{"kind":"video-live","context":0,"modelBytes":0,"priority":"interactive","resource":"gpu","canPause":false,"device":"nvidia","requiredVramMiB":null,"estimatedSeconds":null},"waitMs":0,"outcome":null}
```

**Beispiel für eine Antwort mit Wartezeit**

```json
{"version":1,"jobId":"11111111111111111111111111111111","state":"queued","position":2,"reason":"external","etaSeconds":75,"pauseOffered":true}
```

HTTP 200 oder 202 mit JSON, gleicher `version` und `jobId` sowie `state`. Antworten höchstens 8.192 Byte, Zeitlimit je Anfrage sechs Sekunden. Optionale Felder sind `position` ab 1, `etaSeconds` ab 0 oder null, `reason` mit `external`, `memory` oder `cooldown` und `pauseOffered` für den Hinweis auf die Entscheidung in Jarvis. Die Einwilligung selbst erfolgt ausschließlich in der vertrauenswürdigen Jarvis-Oberfläche.

| Aktion | Erwartete Antwort und Verhalten |
| --- | --- |
| `submit` | `granted` erlaubt den Start. `queued` lässt warten. `busy` oder HTTP 409 lehnt ab. Doppelte Job-ID mit gleichem Inhalt und gleicher Berechtigung idempotent behandeln. |
| `poll` | `waitMs` ist 2000, sonst 0. Beim Warten erneut `queued`, `granted` oder `busy`. Nach drei Minuten zieht der Client die Anfrage zurück. |
| `cancel` | Nur vor dem Start. Auch eine zeitgleich erteilte, vom Client noch nicht beobachtete Zusage zurücknehmen. `cancelled` oder `released` zurückgeben. Verspätete Anfragen dürfen den Auftrag nicht wiederbeleben. |
| `heartbeat` | Alle fünf Sekunden `granted` bestätigen. Bei Verlust fordert MultiTunnelDL einen kontrollierten Abbruch an. Ein aktiver Videofilter wird entfernt. |
| `finish` | `outcome` ist `completed`, `failed` oder `cancelled`. Jarvis antwortet mit `checking` oder `released`. Bei `checking` bis zu 25 Sekunden mit `poll` nachfragen. Erst `released` gilt als Bestätigung. |

Bei Folgeaktionen ist `work` null, `outcome` ist außer bei `finish` null. `canPause:false` bedeutet, dass MultiTunnelDL für seinen eigenen Auftrag keine verlustfreie Unterbrechung verspricht. Es darf trotzdem um eine Nutzerentscheidung zu einem anderen, pausierbaren Auftrag gebeten werden. `device` ist ein Hinweis (`auto`, `intel`, `nvidia`, `amd`). `modelBytes` ist die Dateigröße, keine VRAM-Messung. Unbekannte Werte bei Dauer oder Speicherbedarf bleiben null. Kontext und Dateigröße sind bei fehlender Angabe 0.

## Auftrag an den AI-Suite-Chat

- **Eine Warteschlange für alle.** Den Endpunkt auf 8091 in den bestehenden Jarvis-Orchestrator einbauen. OMP, LU, Studio, kleine Modellaufrufe, Video, Benchmarks und weitere Rechenaufträge gemeinsam verwalten. Zusage und Kapazitätsbuchung müssen atomar erfolgen. Das gilt auch bei parallelen Anfragen, Neustart und automatischem Vorladen. Alternde Prioritäten sollen verhindern, dass große Aufträge unbegrenzt warten.
- **Echte Kapazität.** Freien VRAM und RAM mit Reserve, laufende Slots, externe Worker und laufende Zusagen prüfen. Bei unbekanntem Bedarf nur mit belastbarem Profil oder nach Messung starten. Bei 48 MiB freiem VRAM keinen großen Modellstart versuchen. Belegte und unbekannte Geräte sperren. Einen untätigen Router von einem tatsächlich geladenen Worker unterscheiden. Intel nur verwenden, wenn Backend und Messung den Adapter bestätigen. MultiTunnelDL v1 kann keine freie Gerätewahl durch Jarvis erzwingen. Wenn der tatsächliche Adapter unklar ist, alle möglichen Geräte exklusiv berücksichtigen oder warten.
- **Sicheres Ende.** Vorgeschlagene Frist für ausbleibende Lebenszeichen sind 30 Sekunden. Auch nach einem Absturz, einer abgelaufenen Frist, einem verlorenen `finish` oder einem Neustart erst Worker, Modellbestand und tatsächlichen Speicherverbrauch abgleichen. Bis zur Klärung keine kollidierende Zusage. Freigabe eines Auftrags kann bei geliehenen Modellen eine verbleibende Grundlast hinterlassen. Diese muss weiter in die Rechnung eingehen.
- **Ports und Modelle.** Über 8091 auswählbare Profil-IDs und deren Fähigkeiten anbieten, auch wenn `/v1/models` bisher nur `auto` meldet. Die Auswahl muss durch dieselbe Warteschlange laufen. Direkte App-Aufrufe auf 8080 umgehen diese Planung. 8080 als internes Backend behandeln. Hermes nutzt nach Zusage Studio auf 8888. Ollama läuft optional auf 11434. Den lokalen Codex-Anbieter mit `POST /v1/responses` separat nachweisen und den gemeldeten Konflikt auf 7861 vor dem Start klären. Keine Portbelegung anhand bloßer Erreichbarkeit annehmen.
- **Rückmeldung.** Im eigenen Pages-Bereich unterstützte Zustände, Fristen, Gerätezuordnung, Beispielantworten, Abweichungen und Testergebnisse ergänzen. Die gemeldeten 103 Aktionen der AI Suite gegen App Control v1 prüfen. Die vier zusätzlichen Navigationsbefehle der drei Repos sind im gemeinsamen MultiTunnelDL-Katalog noch nicht bestätigt. Bitte pro Funktion Parameter, Ergebnis und Fehlercodes vergleichen.

## CLI, MCP und Datenschutz

Die gemeinsamen Paare sind `capabilities` / `capabilities`, `model-list` / `model_list`, `model-answer -` / `model_answer` und `model-summary -` / `model_summary`. Die CLI liest Text über stdin. Beispiel für ein MCP-Argument ist `{"text":"Fasse den Beispielsatz zusammen."}`. Statusmeldungen gehen an die Oberfläche oder stderr. Das Ergebnis bleibt JSON, bei MCP auch in `structuredContent`. Die GPU-Planung erfolgt intern. Sie ist kein frei aufrufbares MCP-Werkzeug.

Beispiel einer CLI-Fehlermeldung bei einem Modellauftrag ist `{"ok":false,"result":null,"error":"Jarvis meldet eine belegte GPU.","errorCode":"gpu_busy"}`. Weitere Codes sind `gpu_unavailable`, `gpu_protocol`, `gpu_timeout`, `gpu_lost` und `gpu_release_pending`. Bei unbestätigter Freigabe kann die Arbeit bereits erfolgt sein. Vor Wiederholung das Ergebnis prüfen. Bestehende Fehler wie `unsupported_platform` und `model_unavailable` beibehalten. Für Varianten wie `MODEL_UNAVAILABLE` eine explizite Zuordnung zwischen den Apps festlegen.

`multitunneldl-cli.exe hermes-local` ist der lokale Windows-Einstieg. Die separate Hermes-MCP-Brücke verwendet laut Übergabe standardmäßig ein Cloudprofil und ist nicht Teil dieser Änderung. Für private Aufgaben den lokalen CLI-Weg bevorzugen. Bei der separaten Brücke ausdrücklich `mtdl-code` ohne Cloud-Ausweichroute wählen und die Zielanzeige prüfen. Dieser Umweg belegt keine Jarvis-Zuteilung.

## Gemeinsamer Windows-Test

1. Ohne Suite den eigenständigen Start prüfen. Dann mit aktivierter Planung und unerreichbarem Port testen. Kein geplanter GPU-Auftrag darf ohne Zusage starten. Das Originalvideo muss verfügbar bleiben.
2. Mit Studio die effektiven Profilfelder, eine abweichende Cache-Konfiguration, einen fremden gleichnamigen Worker und das verzögerte Entladen prüfen. Vor und nach dem Test Adapter, VRAM und aktive Worker erfassen.
3. Während Qwen4 rechnet, gleichzeitig Hermes, einen kleinen Jarvis-Auftrag, eine kurze Fremdaufgabe, Live-Video und einen Benchmark anmelden. Freigabe, Wartezeit, F8, Ablehnung und bestätigte Pause einzeln prüfen. Erst nach sicherem Zwischenstand wechseln. Anschließend genau einmal fortsetzen.
4. Verbindungsverlust, Client-Absturz, Neustart und unbekannte Speicherdaten testen. Tatsächlich verwendeten Intel- oder NVIDIA-Adapter nachweisen. Keine Doppelvergabe. Qwen4 nach Leerlauf beobachten. Die elf früher gemeldeten Jarvis-Aufträge sind kein Nachweis für diesen gemeinsamen Test.

## Abgleich mit AV-GED-1 · Revision 1

| Teil | Stand | Zuständigkeit und Prüfung |
| --- | --- | --- |
| Download und Warteschlange | Unterstützt im Windows-Code | MultiTunnelDL prüft Quelle, Route, Ziel und Auftrag. `tasks waiting` entspricht `list_tasks` mit `{"status":"waiting"}`. Ein Datei-Download braucht Netzfreigabe und bleibt getrennt von der Rechenwarteschlange. Jarvis erhält keine Liste und keine privaten Adressen. Keine erneute Ausführung nach verlorenem Ergebnis ohne Statusabgleich. |
| Vorschau und Offline-Betrieb | Unterstützt | `playlist-preview -` bzw. `playlist_preview` verarbeitet übergebenen Text. Lokale Dateien, Vorschauen und Prüfungen brauchen keine Cloud-KI. Ohne Netz gibt es keinen Abruf externer Inhalte. Offline mit installierten Modellen ist lokale Verarbeitung möglich. Bei aktivierter Planung bleibt die lokale Jarvis-Zusage für erfasste Aufträge erforderlich. |
| Medien und lokale Modelle | Unterstützt auf Clientseite | Rolle und Prüfkriterium an der App festlegen. Ein Bild oder Video bleibt lokal. MultiTunnelDL prüft Ergebnisformat, ausgewählten Rechenweg und Fehler. Aufträge für Studio und Medien erst nach Zuteilung beginnen. |
| Hermes, Studio und OmniRoute | Abweichend | Direktes Coding nutzt das lokale Profil über Studio. Der separate MCP-Einstieg `an_hermes_uebergeben` kann OmniRoute auf 20128 und externe Anbieter verwenden. Ein lokaler Vermittler garantiert keine lokale Verarbeitung. Online-KI braucht eine ausdrückliche Freigabe für den jeweiligen Auftrag, Empfänger und Inhalt. Die externe Brücke hält den neuen Vertrag noch nicht ein. |
| Auftrag und Ressourcen | Offen | Jarvis/Astra prüft Ziel, Rolle, erlaubte Quellen, Werkzeuge und Erfolgskriterium. Die App behält die fachliche Entscheidung. Der Orchestrator verwaltet Einplanung, Abbruch und Speicher. Die vorgeschlagenen übergeordneten Auftragsfelder sind noch nicht Teil des schlanken GPU-Aufrufs. |
| Gemeinsame Steuerung | Abweichend | `ui-routes`, `ui-current`, `ui-navigate` und `ui-back` sind keine zugesicherten MultiTunnelDL-Aktionen. Vor dem Aufruf `capabilities`, `schema` und `tools/list` prüfen. |
| Gedächtnis | Offen | Obsidian bleibt lokales Projektarchiv. Jarvis/mnemopi verwaltet ausdrücklich freigegebene Präferenzen getrennt. Pages enthält nur die private technische Rückmeldung. Keine garantierte Live-Synchronisation der drei Chats. |
| Windows-Nachweis | Blockiert | Diese Linux-Umgebung hat keinen Zugriff auf den Laptop und seine Geräte. Windows-Build, Simulation und früherer Messwert sind getrennt zu bewerten. |

**Zuordnung der vorgeschlagenen Namen.** `resources.status` entspricht einer Beobachtung wie `GET /resources`. Eine Beobachtung darf keinen Start auslösen. `resources.request` entspricht `submit`, `resources.renew` dem `heartbeat`, `resources.release` dem `finish`, `jobs.status` dem `poll` und `jobs.cancel` vor dem Start dem `cancel`. Die vom Host vergebene fachliche `job_id` und `parent_job_id` bleiben getrennt von der clientseitigen `jobId` für die einzelne GPU-Anforderung. Die AI Suite muss diese Zuordnung bestätigen oder einen Adapter vorschlagen.

**NVIDIA und Parallelbetrieb.** Physische Geräte zur Laufzeit identifizieren. Bei geeignetem Profil NVIDIA bevorzugen. Kleine Aufträge nur bei nachgewiesen ausreichendem RAM, VRAM und freien Slots bündeln. Bei laufender großer Inferenz darf ein geeigneter Helfer auf Intel ausweichen, sofern erlaubt und nachgewiesen. Ein großer Benchmark braucht ein exklusives Fenster. Die historische Spitze von fünf gleichzeitig rechnenden Modellen ist kein Grenzwert. Im Laptop-Test nach der dokumentierten Leerlauffrist von 60 Sekunden den Qwen4-Bestand erneut prüfen.

### Prüffall für die anderen Chats

Künstlicher fachlicher Auftrag, noch kein aufrufbarer Endpunkt.

```json
{"job_id":"demo-rtx-01","parent_job_id":null,"app":"multitunneldl","app_version":"0.8.33","project":"multitunneldl","goal":"Lokale Codeprobe","role":"coding","permission":"local-only","sources":["synthetic"],"tools":["hermes-local"],"accept":["profile-match","worker-gone","memory-checked"]}
```

**Erfolg.** RTX rechnet bereits. `submit → queued → poll → granted`. Keine Modellladung vor der Zusage. Nach der Probe bestätigt Studio den leeren Bestand. `finish → checking → poll → released` erst nach Abgleich mit den tatsächlichen Workern und dem Speicher. Erwartete fachliche Antwort ist `{"ok":true,"result":{"job_id":"demo-rtx-01","released":true},"error":null}`.

**Fehler.** Studio nimmt das Entladen an, aber der Worker bleibt geladen. Die Brücke meldet einen Fehler. Nach `finish` mit `failed` bleibt die Zuteilung in Prüfung. Ohne bestätigte Freigabe lautet der Clientfehler `gpu_release_pending`. Den nächsten großen Auftrag zurückhalten. Separat bei falschem Cache oder mehreren Slots vor Hermes abbrechen. Bei Abbruch vor Zuteilung auch eine zeitgleiche Zusage über `cancel` zurückziehen.

**Technischer Rückkanal als Vorschlag.** `memory.search` sucht nur im eigenen Projekt und in ausdrücklich freigegebenen technischen Einträgen. `memory.propose` übergibt eine bereinigte, deduplizierte Beobachtung. `memory.review` bestätigt, berichtigt oder verwirft sie nach Rechteprüfung. Nur geprüfte Fakten übernehmen. Ein Konflikt erfordert eine neue Revision mit `supersedes`. Bei Ablauf oder Widerruf Index und Cache aktualisieren. Bei fehlender Verbindung lokal vormerken und vor erneutem Senden auf die gleiche Ereignis-ID prüfen. Keine Rohchats, Links zu privaten Medien, Downloadlisten, Schlüssel oder Vault-Exporte übertragen.

```json
{"schema":"AV-GED-1","event_id":"mtdl-gpu-demo-01","revision":1,"supersedes":null,"job_id":"demo-rtx-01","app":"multitunneldl","source":"0.8.33/tools/gpu-tests","utc":"2026-12-28T02:52:39Z","platform":"linux-x64","device":"simulated","scope":"shared-technical","kind":"gpu.release","summary":"Freigabe bleibt ohne Entladenachweis offen.","evidence":"AV-GED-1 Hermes + test_still_resident","status":"simulated","review":"pending","ttl_days":30}
```

**Benötigte Antworten.** Die AI Suite soll die Zuordnung von Ressourcen- und Job-IDs, die API-Route, Pause mit Zwischenstand, Wiederaufnahme, Identitätsprüfung und das technische Freigabeverfahren bestätigen. Der Chat der drei Repos soll für den Benchmark den Exklusivbedarf, für Phi den Adapternachweis und für die dritte App den Umgang mit unbekanntem Speicher anhand künstlicher Testdaten rückmelden. Bei einem zweiten Abruf muss dieselbe freigegebene Ereignis-ID mit Revision und Quelle erscheinen. Ein privater Projekteintrag muss unsichtbar bleiben.

## Teststand vom 28. Dezember 2026

Windows x64 für Desktop, CLI, API und Recovery unter Linux mit .NET SDK 10.0.405 kompiliert. Alle vier Ausgaben enthalten denselben Core. Linux-CLI kompiliert und sechs CLI/MCP-Aufrufe bestanden. 10 Python-Tests der Brücke und 15 .NET-Tests des Clients bestanden mit simulierten Diensten, einschließlich beider Hermes-Verläufe. Keine echte Inferenz oder GPU-Messung in diesem Test. Die statische Offline-Prüfung meldet noch 45 Fundstellen gegenüber 49 im Ausgangsstand. Der vollständige Offline-Audit bleibt offen.

```sh
python3 -IB tools/test_studio_bridge.py
dotnet run --project tools/gpu-tests -c Release -p:MTDLPortable=true
```

Die beiden Tests verwenden keine echten Modelle, Zugänge oder laufenden Dienste. Für einen vollständigen Windows-Betrieb gelten die Voraussetzungen aus STEUERUNG.md. Der Testbuild enthält keinen Installer und keine Modellgewichte.


## Ergänzung av1.2 · Jarvis als Standard

Für die automatische Textauswahl gilt STEUERUNG.md. Für einen Auftrag der Suite wird keine zweite lokale GPU-Reservierung erstellt. Die Suite muss ihren eigenen Worker einplanen, überwachen, bei Verbindungsverlust die Freigabe kontrollieren und eine Verarbeitung über externe Anbieter ausschließen. Die Rückgabe eines Modellnamens ist kein Gerätebeleg. Diese Integration über Port 8091 wurde simuliert. Hermes ist optional. Die vorherigen Hinweise zum direkten Hermes-Weg gelten nur bei ausdrücklicher Auswahl. Die früher dokumentierten 45 offenen Auditstellen wurden inzwischen abgearbeitet.
