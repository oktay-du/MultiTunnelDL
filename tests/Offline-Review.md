# MultiTunnelDL · Offline-Tests und Netzwerkprüfung

## Signierte Modelle und DirectX

Diese drei Zusatzprüfungen verwenden einen eigenen Gast mit aktivierter vGPU, 10.240 MB Speicher und abgeschaltetem Netzwerk. Alle Eingaben, SDK, Quellbuild und `C:\Production` sind schreibgeschützt eingebunden. Nur `C:\LabOut` dient zum Speichern der Ergebnisse. Vor dem Start freien Platz für die Gastkopie des Zusatzpakets prüfen. Die Verzeichnisse `C:\mt` und `C:\mt\UiData` dürfen ausschließlich im Gast existieren. Die Tests verwenden eine synthetische Eingabe. Sie setzen voraus, dass die 23 Paketdateien bereits in `C:\Production\Models\Phi3` vorliegen.

- `C:\Tests\DesktopSandbox.fixture.ps1 -Production -Case models` prüft Bildsignatur, Sprachmanifest, fehlende und zusätzliche Bestandteile, Manipulation, Kürzung, Lesezugriff und Abbruch. Prüfungen mit Änderungen betreffen nur eine lokale Kopie im Gast. Dieser Fall erwartet den DirectX-Hardwareadapter. Er misst acht Einzelstarts und die gemeinsame Sitzung mit denselben acht Bildern. Für drei Bildgrößen werden die ersten und die drei folgenden Berechnungen getrennt gemessen.
- `C:\Tests\DesktopSandbox.fixture.ps1 -Production -Case modeltext` startet ausdrücklich den lokalen Decoder über die CLI und MCP, prüft 12 GB im Ergebnis und schaltet die lokale Freigabe des **Gastprofils** bei laufender Berechnung aus. Online-KI bleibt abgeschaltet. Das Gastprofil ist anschließend für lokale KI gesperrt.
- `C:\Tests\DesktopSandbox.fixture.ps1 -Production -Case modelui` verwendet die Windows-Nachrichtenschleife im Testprozess. Der Test öffnet das KI-Fenster, prüft beide Signaturen und erzeugt aus einem festen Beispiel eine Kurzfassung im schreibgeschützten Lesefenster. Er bestätigt den Warnhinweis und prüft, ob der ursprüngliche Text unverändert und wieder bearbeitbar ist. Das Hauptfenster und die Download-Engine werden dabei nicht gestartet.
- `-Case narrow` prüft auch einen Auswahlwechsel während der Prüfung. Der Beschreibungstext zur neuen Auswahl muss erhalten bleiben. Mit `-Case tree` wird das UIA-Bedienziel `aiVerifyModels` erfasst.
- Ohne Paket ist eine fehlende Modellanzeige der erwartete Zustand. Die normale Offline-Suite erfordert weder das Sprachpaket noch eine vGPU.

## Boss Key und Boss Mode

Die folgenden Fälle laufen nacheinander in der netzlosen Windows Sandbox mit dem künstlichen Profil im Gast. Der Schalter `-Production` prüft vor dem Lauf, ob die eingebundenen Produktionsdateien zum Quellbuild passen.

- `DesktopSandbox.fixture.ps1 -Case startup` startet sieben kurze Prozesse. Zwei simulierte Aufrufe mit `--startup` und eine Dateiübergabe erreichen den echten Desktop-Einstieg nur bei bereits gesetzter Pause. Ein anderes Profil darf sie nicht aufheben. Das passwortlose Standardprofil löst sie beim manuellen Öffnen. Der letzte Prozess prüft nur die Freigabeentscheidung. Die Windows-Registrierung bleibt unangetastet.
- `-Case profile` prüft die Einstellungen, die app-interne Tastenkombination, das Ablehnen der Rückfrage, das Beenden, die Fensterwiederherstellung, einen abgelehnten und einen erfolgreichen Login sowie geänderte Bandbreitenregeln. Die künstlichen Tasten gelten nur im UI-Thread der Gastprüfung.
- `-Case access` prüft die Regeln im Standardprofil ohne verfügbare Windows-Hello-Bestätigung. Die Fälle `tree`, `nvda` und `sapi` prüfen Bedienhilfen. Der Test der Nutzdatenmenge in `BudgetWindow` arbeitet mit einer simulierten Uhr.

## JAWS im getrennten Gast

Nur bei im Sandbox-Profil ausgeschalteter Netzwerk- und Zwischenablageumleitung arbeiten. Ausschließlich synthetische Daten im Gast verwenden. Die lokale Gast-Zwischenablage wird während der Prüfung geleert.

1. JAWS 2027 im Gast starten. Andere Bildschirmleser dort schließen. Den virtuellen Desktop in einer interaktiven Benutzersitzung belassen.
2. In dieser Gastsitzung `MTDL_GUEST_JAWS=local-clipboard` setzen und `DesktopSandbox.fixture.ps1 -Case jaws -Production` ausführen. Der Start prüft unter anderem Sitzungs-ID, Programmpfad und den laufenden Bildschirmleser.
3. Die Prüfung verwendet den integrierten [JAWS-Sprachverlauf](https://www.freedomscientific.com/sharkvembershortcuts2023/) über den Befehl `CopySpeechHistoryToClipboard` der lokalen JAWS-Schnittstelle. So landet kein simuliertes Strg+H in einem Eingabefeld. Sie prüft nur den Zuwachs seit der letzten Abfrage und schreibt weder den gesprochenen Wortlaut noch den Verlauf in das Prüfprotokoll. Fehlt der Verlauf oder kann der bisherige Abschnitt nicht zugeordnet werden, gilt die Prüfung als unvollständig.
4. Bei der Suchanzeige das Anhalten und die Rückkehr zur automatischen Anzeige getrennt prüfen. Die beiden zusätzlichen Prüfpunkte der Eingabeprüfung sind der Name der Testfläche und die Meldung nach einer Betätigung ohne Geräteinformation. Die Zahl der Anweisungen an eine Sprachsynthese ist keine Beurteilung der Verständlichkeit.

## Reale Sprachausgabe im isolierten Gast

Der Fall `reader` ist interaktiv und gehört nicht zum automatischen Gesamtlauf. Die Windows Sandbox muss Netzwerk und Zwischenablageumleitung abgeschaltet haben. Die Zwischenablage im Gast wird für diese Prüfung geleert. Keine persönlichen Dateien, Konten oder Eingaben im Gast verwenden. Keine zweite Fensterprüfung gleichzeitig ausführen.

1. Im Gast Windows-Sprachausgabe starten. Die Tests verwenden die deutsche Ausgabe und die Standardbelegung mit Einfügen als Sprachausgabetaste.
2. Nur bei getrennter Zwischenablage im Gast `MTDL_GUEST_NARRATOR=local-clipboard` setzen. `DesktopSandbox.fixture.ps1 -Case reader` in der interaktiven Gastsitzung ausführen. Die Testanwendung kontrolliert Arbeitsordner, Testprofil, aktives Fenster und die Testfelder. Testdaten entstehen im Gast.
3. Der Test ruft die letzte Ansage mit Einfügen+Strg+X ab. Bei einer verspäteten Meldung wartet er auf den zum Schritt passenden Text. Falls nötig kann Einfügen+Tab das fokussierte Element wiederholen. Eine Reaktivierung ist nur über ein geprüftes Testfeld oder die freie Titelleiste des erwarteten Testfensters möglich.
4. Fokus, Rücknahme und unveränderte Testdateien werden separat geprüft. Der Textvergleich bestätigt den Wortlaut der erfassten Ansagen. Artikulation, angenehmes Tempo und tatsächliche Bedienbarkeit durch Menschen erfordern eine eigene Abnahme. Ein gelesener Dateiname aus Testdaten ist kein Anlass, private Dateien in den Gast zu übertragen.

Die technische Grundlage der Abfrage steht in [Microsofts Anleitung zur Sprachausgabe](https://support.microsoft.com/en-us/accessibility/windows/narrator/complete-guide-to-narrator).

Mit der Gastvariable `MTDL_READER_SCOPE=source` lässt sich der Quellenstatus allein nachprüfen. Kontrolliere die Ansagen für die Tabelle, F6 zur Auswahl, das Anhalten der Anzeige und die Rückkehr mit Umschalt+F6. Das Protokoll vermerkt Wiederholungen, einen zweiten Fokusbesuch und ein eventuelles Wiederherstellen des Vordergrundes. Diese Ergebnisse getrennt vom ersten Fokus auswerten.

## Wechsel der Fensterskalierung

In der interaktiven Offline-Sandbox führt `DesktopSandbox.fixture.ps1 -Case monitors -Production` die generierte Windows-Forms-Initialisierung aus. Der Modus muss [PerMonitorV2](https://learn.microsoft.com/en-us/dotnet/core/project-sdk/msbuild-props-desktop#applicationhighdpimode) sein. Der Test stellt [WM_DPICHANGED](https://learn.microsoft.com/en-us/windows/win32/hidpi/wm-dpichanged) ausschließlich an die drei eigenen Prüffenster zu. Der vorgeschlagene Bereich ragt über den unteren rechten Rand hinaus. Die Kontrollpunkte sind der empfangene DPI-Wert, der Fokus, die Sichtbarkeit des fokussierten Elements und die Ausgangsgröße nach der Rückkehr. Eine tatsächliche Bewegung zwischen physischen Bildschirmen ist separat zu prüfen.

## Windows-OCR, Eingabegeräte und Bildvergleich

- Im selben getrennten Gast zuerst `-Case ocr` und danach `-Case cli` verwenden. Für die deutsche Positivprüfung braucht der Gast lokale OCR-Daten für de-DE. Die OCR-Prüfung erzeugt ausschließlich im Gast eine Datei `ocr-sample.json` mit einer künstlichen Zeile. Der CLI-Test liest sie von der Standardeingabe, vergleicht CLI und MCP und sperrt beide MCP-Werkzeuge bei ausgeschalteter lokaler KI. Wenn die Musterdatei fehlt, erfolgt dieser Teil der CLI-Prüfung nicht. Für eine separate Prüfung eines Gastes ohne OCR zuvor `MTDL_NO_OCR_EXPECTED=1` nur für den betreffenden Aufruf setzen.
- Für `-Case devices` die Gast-Sprachausgabe beenden. Der ausführende Prozess liest die System-DPI und verwendet diese auch für die Kontakte. Die Variable `MTDL_NATIVE_TEST_DPI=1` erlaubt dieselbe Skalierung bei `access` und `narrow`. Ohne diese Testvariable bleibt der bisherige Vergleich mit virtualisierten Koordinaten erhalten. Die Prüfung benötigt Windows Sandbox x64 mit interaktivem Testkonto, ausgeschalteter Eingabeumleitung für physische Geräte und deaktiviertem Netzwerk. Nur Testfenster offen lassen. Sie prüft die Arbeitsfläche des Gastes sowie reine Rechteckberechnungen. Über die Windows-Funktionen für synthetische Kontakte tippen Touch und Stift je eine geprüfte Schaltfläche für die Dateiauswahl an. Der Controllertest reicht synthetische Tastenwerte an die App weiter. Er öffnet kein physisches Gerät.
- Die CPU- und DirectX-Prüfungen verwenden das mitgelieferte Modell und künstliche Bilder. `adapter` bezeichnet die Klasse der ausgewerteten Sitzung. Bei fehlender DirectX-Unterstützung sind weder ein Vergleichswert noch eine Hardwarebestätigung zu erwarten. Der Test darf keine Grafikdurchreichung aktivieren.
- `-Case tree` benötigt die getrennte UIA-Anwendung des SDK. Diesen Test vor dem ersten Aufruf mit `-Production` ausführen. Letzterer gleicht die Anwendungsdateien mit dem Build ab und verwendet die ausgelieferte Laufzeit im Gast.

## Bedienung und Wiederherstellung im netzlosen Gast

Der interaktive Fall `profile` verwendet `LocalProfile.fixture.cs`. Nur unter WDAGUtilityAccount mit deaktiviertem Netzwerk und dem isolierten Testpfad ausführen. Der Test erzeugt ausschließlich im Gast ein zufälliges Passwortprofil und wechselt vor dem ersten Zugriff auf den Anwendungsordner dorthin. Er prüft die maskierte Eingabe, die Schrifteinstellungen, den Fokus und die Ausgabemaske, die Inaktivitätswarnung mit simulierter Zeit, die Rotation des Einmalcodes und den erneuten Login. Keine Geräteanmeldung auslösen. Der Katalog bleibt bis zum Verwerfen des Gasts bestehen.

`access` und `narrow` prüfen auch Linksammler, die manuelle Erneuerung einer künstlichen NZB-Vorschau, Dateiauswahl, Zielentscheidungen an synthetischen Dateien, getrennte Quellenauswahl, Pause und gespeicherte Routenzuweisung, SHA-256, Ablehnen einer Freigabe, Export, Chatseiten und Anleitungen bei gesperrter KI. `tree` validiert die sichtbaren Bedienelemente per externem UIA-Client. Der Fall prüft keine Verständlichkeit mit realer Hilfstechnik.

Die interaktiven Fälle nacheinander ausführen. `-Production` setzt einen schreibgeschützten Abgleich mit dem vorhandenen Windows-Paket voraus. Der separat kompilierte UIA-Client bleibt in der SDK-Variante. Für den Offline-Gesamtlauf gilt weiterhin die feste Fallauswahl. Die Prüfungen dürfen keine Livezugänge, echten Profile oder Listener nutzen.

Der Fall `cli` prüft anschließend mit beiden KI-Sperren die 26 unterschiedlichen Kennungen der Anleitungen. „Verdeckte Haken“, „Zielkonflikt“, „Notiz“ und „Wiederherstellungscode“ müssen je einen eindeutigen Treffer liefern. Verglichen werden Kennung und Schritte von CLI und MCP über die Standardein- und -ausgabe. Der [Prüfbericht mit Checkliste für Bildschirmleser](../../../../../2026-12-10/ma/outputs/MultiTunnelDL-P24-Auswahl-bis-Wiederherstellung.md) trennt Dialogprüfungen und noch offene manuelle Nachweise.

## Desktopprüfung am 16. Dezember 2026

Die Laufzeitprüfung erfolgt ausschließlich im getrennten Gast mit dem Profil aus WindowsSandbox-Offline.wsb.example. Alle Umleitungen einschließlich Netzwerk und Zwischenablage bleiben deaktiviert. Die vorhandenen Release-Ausgaben von Desktop, DownloadIntake und Cli sowie das SDK-Verzeichnis sind als C:\Build, C:\Tests, C:\Cli und C:\Runtime nur lesbar zugeordnet. C:\LabOut ist nur für Prüfprotokolle beschreibbar. DesktopAccess.fixture.cs, WindowsTree.fixture.cs und DesktopSandbox.fixture.ps1 liegen bei der Testausgabe. Die verwendeten Pfade sind auf SDK 10.0.405 und Runtime 10.0.16 ausgelegt.

Im Gast werden die Fälle access, narrow, tree und cli mit DesktopSandbox.fixture.ps1 und dem Parameter -Case einzeln nacheinander ausgeführt. Die ersten drei benötigen die interaktive Gastsitzung. Das Skript prüft die Umgebung und verwendet nur ein künstliches Profil. Die C#-Tests setzen vor dem Profilzugriff die Offline-Sperre. Der UIA-Verbraucher prüft Prozess und Fensterhandle. Die CLI erhält ausschließlich die angegebenen lokalen Befehle. Die API wird mit einem Speicherkontext ohne Listener geprüft. Alle ausführbaren Gasttests arbeiten aus C:\mt\dist\Windows.

Für die zusätzliche Prüfung der Vorlesefunktion dient der Fall speech mit ReadAloud.fixture.cs. Das Testprojekt kopiert die Skripte und C#-Vorlagen in die Ausgabe. Der Prüfclient lässt verfügbare Stimmen einen künstlichen Satz in den Arbeitsspeicher sprechen, prüft PCM-Inhalt und Freigabe und sendet nur Nullen zum virtuellen Audioausgang. Vorhandene Stimmen oder Sprachpakete können von der Prüfmaschine abweichen. Für die aktive Prüfung der Fenster folgen narrow, access und tree. Das Skript schreibt die Nachweise mit dem Präfix p26. Nur die Tests im abgeschotteten Gast verwenden das Testprofil. Für einen Paketvergleich kann dist/Windows als C:\Production schreibgeschützt eingebunden werden. Der Schalter -Production unterstützt die Dialog-, Eingabe-, Sprach-, OCR- und CLI-Prüfungen. Die UIA-Prüfung tree verwendet weiterhin die unabhängigen Clientbibliotheken der SDK-Umgebung. Die Desktopbibliothek wird im Prüfprozess geladen. Die produktive grafische Instanz mit ihren Hintergrunddiensten wird nicht gestartet.

### Anmeldevarianten und Hilfstechnik im getrennten Gast

- **profile** legt ein zufälliges Passwortprofil im Testverzeichnis an. Der Test manipuliert nur den Zeitstempel des Testobjekts. Setze im Gast bei Bedarf zusätzlich die Prozessvariable `MTDL_OBSERVE_IDLE=1`. Dann wartet der Fall einmal mit realer Zeit auf Warnung und Fristende. Während dieser Minute das Testfenster nicht bedienen. Die Beschriftung „Sandbox-Test“ kennzeichnet die künstliche Sitzung. Die Auswahl im echten Profil bleibt unberührt.
- **access** und **narrow** prüfen mit einer unbestätigten Windows-Anmeldung, ob die beiden Sperrregeln bei fehlender Bestätigung unverändert bleiben. Die Sperre im Testprozess verhindert den Aufruf von Windows Hello. Die synthetischen Modelldateien dienen zur Strukturprüfung. Sie dürfen keinem Modelltreiber übergeben werden.
- **devices** erzeugt Touch- und Stifteingaben in der interaktiven Gastsitzung und prüft Controllereingaben als Zustandsfolgen. **tree** ermittelt die sichtbaren Namen und Rollen per Windows UI Automation. Die Ergebnisse trennen echte Gastfenster von simulierten Zielgrößen.
- **nvda** setzt eine ausschließlich im Gast bereitgestellte portable Version unter `C:\mt\dist\Windows\NVDA` voraus. Starte sie im Testkonto mit leerem Gastprofil, ausgeschalteten Add-ons und Updates, stummem Testsynthetisierer und lokalem Debugprotokoll `C:\mt\nvda.log`. Die Prüfung beginnt am Dateiende. Der Test sucht nach erwarteten Ansagen und verbietet die Wiedergabe des künstlichen Passworts. Nur Kennungen und Zähler verlassen den Gast. Beende NVDA nach dem Durchgang. Das Sprachprotokoll gehört ausschließlich in den Gast.
- **sapi** verwendet den separaten UIA-Client aus `Build-GuestReader.ps1`. Erzeugte Audiodaten werden ausschließlich im Gast ausgewertet. Ein positives Ergebnis ersetzt keine NVDA-, JAWS- oder Verständlichkeitsprüfung.
- **reader** ist für die Windows-Sprachausgabe mit der lokalen Zwischenablage im isolierten Gast vorgesehen. Dieser Ablauf darf nicht auf einen anderen Bildschirmleser umgeleitet werden. Für JAWS separat den Sprachverlauf in der isolierten Sitzung prüfen.

Der Schalter `-Production` vergleicht Desktop, Kern, CLI und die native Bildbibliothek mit der bereitgestellten Ausgabe. Die Lesetests verwenden die Bibliothek im Gastprozess. Die Prüfung startet keine produktive Instanz mit Hintergrunddiensten. Das SDK-basierte `tree` ist ein eigener Durchgang. Installer und Testhilfen bleiben außerhalb des Auslieferungspakets.

Die ältere Netzwerkabnahme unten gehört zu einem anderen Prüfauftrag. Für diesen Durchlauf wurden keine Netzwerktests freigegeben.

Stand 15. Dezember 2026. Gilt für den bearbeiteten Quellcode und den neuen Testbuild. Zum Zeitpunkt dieser Prüfung war die Desktop-Installation in `dist/Windows` noch unverändert. Später am selben Tag wurden Produktion und ZIP aktualisiert. In einer Windows Sandbox ohne externe Netzwerkkarte bestanden mit den ausgelieferten Programmbibliotheken erneut alle 59 Offline-Gruppen.

**Ergebnis** · 59 von 59 Offline-Prüfgruppen bestanden. Der Release-Build des Testprojekts einschließlich Core und API meldete keine Fehler und keine Warnungen. Die statische Prüfung und die Kontrolle des Startordners nach dem Lauf waren erfolgreich.

**Nachtrag vom 15. Dezember** · Für eine separat freigegebene Abnahme liefen später zwei Windows-Sandboxes. Der erste Gast führte zwölf Loopback-Prüfgruppen aus. Der zweite bestätigte den Usenet-Mischfall mit den gespeicherten Zugangsdaten. Die Offline-Regeln auf dem Laptop blieben in Kraft.

## Was den alten Teststart riskant machte

Im früheren Testprogramm konnten fehlende oder unbekannte Argumente den großen Durchlauf starten. Unter den Fällen befanden sich echte Listener und Hilfsprogramme. Der alte Schalter `--ftps-offline-only` verwendete lokale Verbindungen und TLS. Außerdem lässt der normale Konstruktor `new Engine(false)` die Hintergrundarbeit zu. Das Argument steuert den Downloadstart. Der Scheduler kann dabei Adapter prüfen, Tunnel vorbereiten, Dienste abfragen oder P2P-Aufgaben starten. Der Code belegt mehrere mögliche Auslöser für zusätzliche Aktivität. Er reicht nicht aus, um eine konkrete Ursache der früheren Verbindungsabbrüche oder einen Zusammenhang mit AVG nachzuweisen.

## Neuer Testweg

1. `tests/DownloadIntake/DownloadIntake.csproj` führt die 66 freigegebenen C#-Dateien einzeln auf. Die frühere Teststeuerung und echte Listener fehlen in diesem Build. Die alten Python-, PowerShell-, Go- und FixtureCli-Einstiege können keine Netztests mehr starten. Ältere lokale Testbinaries aus Debug, Release/win-x64 und FixtureCli wurden mit der Endung `.disabled` stillgelegt.
2. [Program.cs](DownloadIntake/Program.cs) aktiviert die prozessweite Sperre vor der Auswertung der Parameter. Kein Argument und `--offline` wählen die feste Liste. Unbekannte Argumente und frei eingegebene Pfade werden abgelehnt. Die Prüfung der alten Schalter wertet ausschließlich Zeichenketten aus.
3. [OfflineTestGuard.cs](../src/Core/OfflineTestGuard.cs) stoppt erfasste Systemzugriffe vor ihrer Ausführung. Dazu zählen Sockets einschließlich Loopback, DNS, benannte Pipes zur App, Hilfsprozesse, Adapterabfragen und WFP. Das erste Verbot bleibt auch nach einem abgefangenen Fehler erhalten. Am Ende des Laufs prüft ein eigener Hintergrundtask diese Eigenschaft durch einen direkten Aufruf der Sperre ohne Systemoperation.
4. Simulierte HTTP-Antworten, Speicherstreams, synthetische Tracker und erfundene Zugangsdaten ersetzen Verbindungen. Numerische Adressen in den Beispieldaten testen die Validierung. Es gibt keine Anmeldung bei Usenet, keinen Dienststart, keine echten Schlüssel oder VPN-Profile. Jeder Lauf verwendet einen eigenen lokalen temporären Ordner für Datei- und Archivtests und entfernt ihn wieder.
5. [Run-Offline.ps1](Run-Offline.ps1) prüft vor dem Start Quellen und Build, verwendet den vorhandenen Hilfsordner `dist/Windows/Protocols` und überschreibt keine vorhandenen Dateien. Nur die eigenen, unveränderten Testdateien werden anschließend entfernt. Der Testlauf startet ausschließlich die Test-DLL. Die Sperre ist eine Absicherung im Programm und keine Isolation durch das Betriebssystem.

### Wiederholbare lokale Prüfung

Aus dem Projektordner mit vorhandenen Build-Abhängigkeiten. Der erste Befehl liest ausschließlich Quellcode und die Beispielkonfiguration. Der Kompilierbefehl verwendet die vorhandenen Paketdaten. Die eigentliche Testauswahl steht in der letzten Zeile.

```powershell
python -I -B tests/check_offline.py
if ($LASTEXITCODE) { throw "Quellprüfung fehlgeschlagen" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
dotnet build tests/DownloadIntake/DownloadIntake.csproj -c Release --no-restore --disable-build-servers -p:NuGetAudit=false -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE) { throw "Build fehlgeschlagen" }
./tests/Run-Offline.ps1
```

`-List` zeigt die Namen. `-Case adapter-policy` führt eine einzelne Gruppe aus. `python -I -B tests/check_offline.py --inventory` gibt die geprüften Projektdateien mit Zeilennummern als TSV aus. Der Build auf einem frisch eingerichteten CI-Rechner beinhaltet separat die Bereitstellung der Werkzeuge und Abhängigkeiten.

## Befunde nach Bereich

| Bereich | Feststellung und Konsequenz | Quellcode |
| --- | --- | --- |
| Windows-Programmfilter | Der erhöhte Desktop kann bei automatischer Bindung einen Adapterwechsel erkennen und seine persistenten WFP-Filter neu schreiben. Die Prüfung ist an die Desktop-Option und den vorhandenen automatischen Schutz gebunden. Auch die Zuweisung einzelner Anwendungen kann Regeln ergänzen. Das betrifft die gespeicherten Programmpfade. Welche Regeln auf dem Laptop gerade wirken, wurde nicht abgefragt. | [Desktop-Start](../src/Desktop/Program.cs), [Überwachung](../src/Core/Engine.DirectIntake.cs), [HostVpn](../src/Core/HostVpn.cs) |
| WFP und Ausfälle | Die automatische Neubindung liest Adapter und Regeldaten innerhalb einer WFP-Transaktion. Bei langsamen oder blockierten Systemaufrufen ist das ein möglicher Engpass. Die Ursache der Ausfälle ist offen. Den echten Filterwechsel und die Wechselwirkung mit fremden Filtern nur in einer getrennten Umgebung untersuchen. | [RefreshAutomaticBinding und WritePolicy](../src/Core/HostVpn.cs), [native Aufrufe](../src/Core/HostVpn.Native.cs) |
| VPN und Routen | Ein gespeichertes positives Routensignal reicht jetzt allein nicht aus. Der Adapter muss aktiv sein, eine VPN-Kennung haben, als zulässige Standardroute auftauchen und darf nicht ausgeschlossen sein. Das gilt auch für die Torrent-Profilprüfung und die Windows-Dienstdiagnose. Die Diagnose liest die Auswahl vor dem Öffnen neu. IPv4 und IPv6 werden getrennt berücksichtigt. Eine passende Familie beweist keine vollständige Abdeckung der anderen. | [Routenfreigabe](../src/Core/Engine.RoutingSafety.cs), [Dienste](../src/Core/Engine.RouteServices.cs), [Windows-Transport](../src/Core/Transport.WindowsVpn.cs) |
| App-VPN und Hilfsprogramme | Der normale Tunnelstart prüft die Freigabe erneut vor dem Prozessstart. Ein konfigurierter App-VPN-Ersatz hat einen eigenen Pfad. Wenn kein geeigneter VPN-Adapter verfügbar ist, kann dafür eine zulässige physische Verbindung den verschlüsselten Tunnel aufbauen. Das ist ein eigener Prüfpunkt für die spätere Isolation. Die Tests starten weder sing-box noch den Recovery-Helfer, Juicity oder andere Tunnelprogramme. | [Start](../src/Core/Transport.cs), [Ersatzroute](../src/Core/Engine.Recovery.cs), [Recovery](../src/Core/Transport.Recovery.cs), [Hilfsprozesse](../src/Core/ManagedHelperProcess.cs), [Juicity](../src/JuicityUnderlay/main.go) |
| DNS | Der gebundene Windows-Transport verwirft lokale Namen und Namen unter `.onion` und `.i2p` vor der Auflösung. Je nach Pfad verwendet er Adapter-DNS oder an den Adapter gebundenes Cloudflare-DoH. Der direkte UDP-Pfad ohne Adapter kann den Systemresolver verwenden. Der Tunnel hat zusätzlich eine eigene DNS-Konfiguration. Ein lokaler AdGuard ist damit nicht für alle Pfade garantiert. | [DNS des Adapters](../src/Core/Transport.WindowsVpnDns.cs), [DoH](../src/Core/Transport.WindowsVpn.cs), [UDP](../src/Core/Transport.Underlay.cs) |
| App-TUN und Treiber | Die App-TUN-Vorschau erzeugt `auto_route=false` und `dns_mode=disabled`. Die Tests prüfen DNS-Zuordnung, UDP-Freigabe und Ablehnungsregeln als JSON. Der native Windows-Treiber und die zugehörigen Werkzeuge können echte Filter installieren und Daten umleiten. Sie sind von diesem Testweg getrennt. | [Vorschau](../src/Core/Engine.AppTun.cs), [WFP-Relay](../src/Core/WfpAppRelay.cs), [Guard](../src/WindowsSplitDriver/Guard.c), [Treiber](../src/WindowsSplitDriver/Driver.c), [Geltungsbereich](../src/WindowsSplitDriver/Scope.c) |
| CLI, API und Aufgaben | Wenn keine Instanz zuständig ist, kann `usenet-status` wie andere Statusbefehle aus dem gespeicherten Zustand antworten. Im Test werden die gespeicherten Antworten direkt geprüft. Es werden weder produktive CLI und Desktop noch ein API-Server oder Webhooks gestartet. | [CLI](../src/Cli/LocalEngine.cs), [Status](../src/Core/Commands.cs), [API](../src/Api/LocalTaskApi.cs), [Webhooks](../src/Api/TaskWebhooks.cs) |

## Prüftiefe und offene Abnahmen

Die statische Prüfung erfasste 432 Quell- und Skriptdateien aus dem Projektstamm, `src` und `browser`. In 212 Dateien gab es Treffer in mindestens einer der Gruppen VPN, DNS, WFP, Routing, Transport und Systemzugriff. Schwerpunkt der manuellen Prüfung waren die oben genannten Pfade. Der automatisierte Test sucht zusätzlich in 303 Core- und API-Dateien nach ungesicherten direkten Zugriffen. Die Zuordnung nach Quelltextmustern kann Kommentare einschließen oder indirekte Aufrufe übersehen. Die Prüfung deckt keine fremden Binärdateien, geladenen Treiber oder den aktuellen Windows-Zustand ab.

Die Offline-Simulation deckt unter anderem FTP-Wiederaufnahme, passive Ports und Zertifikatsvergleich, API-Autorisierung, NNTP-Ersatzsegmente, mehrere Routen, PEX, Webseeds, I2P und HLS ab. Echte TLS-Aushandlung, Servererreichbarkeit, native Portbindung, VPN-Wechsel, Verhalten bei einem Treiberfehler und die Wirkung auf andere Windows-Programme bleiben unbestätigt. Ausgeschlossene Integrationsfälle zählen nicht als bestanden.

## Windows Sandbox

Die [inaktive Vorlage](WindowsSandbox-Offline.wsb.example) enthält weder einen Startbefehl noch eine Ordnerfreigabe. Netzwerk, Zwischenablage, Drucker, Mikrofon, Kamera und virtuelle GPU sind abgeschaltet. Microsoft dokumentiert die [Konfiguration der Windows Sandbox](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-configure-using-wsb-file). Der normale Sandbox-Start hat Netzwerkzugriff. Die Vorlage wurde nur als XML geprüft. Die Vorlage wurde in diesem Offline-Durchlauf nicht gestartet. Für die anschließende Sandbox-Abnahme wurden getrennte Gastkonfigurationen verwendet.

Eine solche Sandbox kommt später für isolierte Anwendungsprüfungen infrage. Das Abschalten des externen Netzwerks verhindert allein keine lokalen Socket-Aufrufe innerhalb des Gasts. Für Treiber, Neustarts, WFP und VPN-Verbindungswechsel ist eine separate Test-VM mit Rücksetzpunkt sinnvoll. Echte Online-Tests benötigen eine eigene Freigabe und eine dafür isolierte Umgebung.
