# MultiTunnelDL 0.8.37 · AV-UPDATE-1 · mtdl

**Privater Windows-Kandidat av1.7, gestoppter Zustand.** Keine Startfreigabe. Nur für eine vorhandene, lokal geprüfte Installation 0.8.33, 0.8.36 oder 0.8.37 mit externer .NET-Laufzeit. Die Desktop-App, die CLI mit optionalem Hermes, API und Recovery sind für Windows x64 kompiliert. Keine Installation anderer Apps oder Dienste. Kein Modellstart, kein Netz, keine Änderung der Verknüpfungen und kein Start nach dem Austausch.

Der Entwurf av1.7 prüft die Versionskennung aller vier Anwendungen. Er enthält die vier geprüften Installationsskripte als inaktive Dateien. Die Updatephasen führen sie nicht aus. Der Abruf der optionalen Grafikpakete erfolgt erst nach Auswahl in der App. Dieser Entwurf ist keine signierte Veröffentlichung.

## Bisherige Ausgabe · Ein-Datei-Updater 1.0.3

Die private Datei MultiTunnelDL-Updater-1.0.3.pyz enthält das Update mtdl 0.8.33-av1.5. Der Updater ist für eine vorhandene Installation mit separater Laufzeit vorgesehen. Er startet weder Anwendungen noch Dienste, Modelle oder neue Aufgaben. Die Desktop-Verknüpfung bleibt erhalten, Hermes ist optional. Eine eigene Auswahl für Textmodelle bleibt erhalten. Bei Automatik fragt MultiTunnelDL nach der lokalen Freigabe Jarvis.

Aus dem geprüften Quellordner mit der isolierten Testumgebung starten. $VerifiedSha256 steht für die unabhängig bestätigte Prüfsumme. Vor dem ersten Aufruf die gesamte PYZ mit Get-FileHash gegen die getrennt erhaltene SHA-256 prüfen. CPython 3.14.11 x64 mit aktuellem Sicherheitsstand, cryptography ab 42 und psutil ab 6 werden vorausgesetzt. Zusätzlich prüft die Ein-Datei-Ausgabe die drei .NET-10-x64-Laufzeiten einschließlich ASP.NET Core. Sie installiert keine Abhängigkeiten. PowerShell 7.2 ist nur für die separaten AV-UPDATE-1-Skripte erforderlich.

Die folgenden Befehle sind für den später freigegebenen Windows-Termin vorgesehen. Keine Anwendung starten. Im selben Nutzerkonto und im lokalen, geschützten Downloadordner arbeiten.

~~~powershell
Get-FileHash .\MultiTunnelDL-Updater-1.0.3.pyz -Algorithm SHA256
py -3.14 -ISB tools/python314.py --pyz $VerifiedSha256 .\MultiTunnelDL-Updater-1.0.3.pyz --inspect
py -3.14 -ISB tools/python314.py --pyz $VerifiedSha256 .\MultiTunnelDL-Updater-1.0.3.pyz --check
py -3.14 -ISB tools/python314.py --pyz $VerifiedSha256 .\MultiTunnelDL-Updater-1.0.3.pyz
py -3.14 -ISB tools/python314.py --pyz $VerifiedSha256 .\MultiTunnelDL-Updater-1.0.3.pyz --resume
py -3.14 -ISB tools/python314.py --pyz $VerifiedSha256 .\MultiTunnelDL-Updater-1.0.3.pyz --rollback
~~~

Jeder Befehl ist eine Alternative. --inspect prüft das eingebettete Paket. --check erstellt die Vorschau ohne Schreiben. Ohne Schalter wird die Vorschau erneut erstellt. Erst nach UPDATE erfolgt die Sicherung. Bei Unterbrechung während der Übernahme mit --resume und UPDATE fortsetzen oder mit --rollback und ZURUECK rückgängig machen. Für die Rücknahme die gleiche geprüfte PYZ behalten. Bei einem Abbruch vor dem Austausch kann ein unbenutzter Arbeitsordner zurückbleiben. Die betroffenen Programmdateien und die ursprüngliche Konfiguration werden für den letzten Vorgang wiederhergestellt. Spätere Änderungen führen zum Konflikt. Keine Wiederherstellung kompletter Datenträger oder Berechtigungen.

Die Suche prüft Arbeitsordner, Speicherort der PYZ, typische Installationsordner, Umgebungsvariablen und Uninstall-Registrierung. --search durchsucht zusätzlich die angegebene Ebene mitsamt direkten Unterordnern. Mehrere Treffer verlangen Auswahl. --root bezeichnet den Projektstamm oberhalb von dist, --data den bestehenden Speicherordner. Immer vollständige Pfade verwenden und mit den eigenen Verknüpfungen vergleichen. Das Skript liest keine .lnk-Dateien. Die lokale Zuordnung wird aus den bestätigten Wurzeln und dem festen Startvertrag abgeleitet. Es ändert keine Verknüpfung. Keine fehlende Konfiguration wird angelegt. Unterstützt werden nur bekannte Programmstände aus den zwei geprüften Testpaketen 0.8.33, av1.1, der Zielstand und später nachgewiesene Nachfolger. Fehlende optionale API- und Recovery-Dateien werden separat ausgewiesen. Ältere Einstellungen ohne Versionsfeld oder mit 0 und 1 erhalten nur das fehlende scheduleGpu-Feld. Widersprüche oder neuere Schemata sperren das Update.

Arbeitsordner, vorherige Dateien und Journal liegen im Benutzerbereich unter LOCALAPPDATA/MultiTunnelDL-Updater. Keine gemeinsam beschreibbaren Ordner verwenden. Die Automatik setzt eine intakte private Benutzerumgebung voraus. Der Updater allein ersetzt keine Prüfung aller fünf Apps. Nach dem gemeinsamen Offline-Update folgen gesonderte lokale Zuordnung, Offline-Abnahme und getrennte Startfreigabe.

### Vertrauen und optionaler Kanal

Das unabhängige Vertrauen für die erste private Datei beruht auf der separat bestätigten Prüfsumme der gesamten PYZ. Ein flüchtiger Ed25519-Schlüssel signiert die enthaltene Beschreibung. Der öffentliche Schlüssel darin belegt nur die innere Konsistenz. Das Paket ist nicht mit Authenticode signiert. Ein späterer Herausgeber muss einen eigenen Schlüssel separat verteilen. Es gibt weder einen vordefinierten Kanal noch ein Zugangstoken.

Nur nach gesonderter lokaler Entscheidung registriert --connect OWNER/REPO PUBLIC_KEY_HEX mit VERBINDEN einen öffentlichen Kanal. Der Ed25519-Schlüssel besteht aus 64 Hexzeichen. Registrierung selbst bleibt offline. Bei späterer Vorschau oder Übernahme fragt der Updater dann das neueste stabile GitHub-Release per HTTPS ab. Ohne gültiges Release wird abgebrochen. Keine stillen Ersatzpakete. Kein Zugriff auf private Repos. Der externe Kanal benötigt einen höheren Versionsstand als 0.8.33 oder den exakt gleichen Paketinhalt bei gleicher Version. Die privaten Vorversionen sind einmalig über ihre bekannten Datei-Prüfsummen zugelassen. Die Bindung gilt pro Benutzer, der zuletzt zugelassene Stand pro Wurzelpaar. Weder Vertrauensdateien noch Journal löschen oder zwischen Computern austauschen.

Release-Tag vX.Y.Z, genau ein mtdl-release.json und ein mtdl-windows-x64.zip, maximal 96 MiB komprimiert, 128 MiB entpackt und 96 Dateien. Das JSON hat signed und signature. Die Signatur in Hex bezieht sich auf UTF-8 von signed mit sortierten Schlüsseln, ohne Leerraum zwischen Feldern und abschließendem LF. Muster in channel.metadata. Der genehmigte Adapter ist Bestandteil des Updaters. Ein Release darf keine neue Adapterversion einschleusen. Eine inkompatible Änderung erfordert eine separate Freigabe des Updaters. Keine Ausführung heruntergeladener Skripte.

Die Ausgabe 1.0.3 übernimmt die Korrekturen der 23 C#-Compilerwarnungen. Die genaue private Fassung av1.4 wird als zusätzlicher Ausgangsstand erkannt. Das Update ersetzt MultiTunnelDL.Vision.dll zusammen mit der zugehörigen Core.dll. Der Updater akzeptiert nur bekannte Quellstände und prüft den neuen Bibliothekshash separat. Beide Dateien werden gesichert und bei Rücknahme gemeinsam wiederhergestellt. Bibliotheken aus der Zeit vor av1.4 können eine private Quellangabe enthalten. Lokale Rücknahmesicherungen privat halten. Keine DLL von Hand austauschen. Vor einem Wechsel auf 1.0.3 unterbrochene Vorgänge zuerst mit der ursprünglichen Updater-Version abschließen oder zurücknehmen. Der Vorgänger 1.0.1 beließ die alte DLL vor Ort.

## Voraussetzungen für die spätere lokale Prüfung

- Die lokale Koordination muss die fünf freigegebenen Paketidentitäten und Hashes separat bestätigen. Den Adapter vor Ausführung lesen und unabhängig mit der freigegebenen SHA-256 vergleichen. Ein Manifest darf nie selbst bestimmen, welches Programm gestartet wird. Der Adapter liest das ZIP direkt und startet keine enthaltene Datei.
- CPython 3.14.11 mit Standardbibliothek. Die fünf Phasen verwenden denselben Einstieg update/adapter.py mit dem jeweiligen Phasennamen als erstem Argument. Python mit -I -B verwenden. Bei getrennten Downloadteilen erst die Teile in numerischer Reihenfolge binär zu einer neuen ZIP zusammenfügen. Zuerst Teile, dann Gesamtgröße und SHA-256 prüfen.
- Windows x64 mit .NET Runtime und Desktop Runtime 10. Für die optionale API ASP.NET Core Runtime 10. Abhängigkeiten anhand lokaler Installationsinformationen prüfen, keine Nachinstallation durch den Adapter. Ungeprüft sind selbstenthaltende, abweichende oder unvollständige Installationen. Bei einem Konflikt bleibt die alte Fassung erhalten. Ein fehlender Originalordner lässt sich aus diesem Update allein nicht aufbauen.
- Die tatsächliche Produktionswurzel aus den vorhandenen Zielen der Verknüpfungen ermitteln. MultiTunnelDL.exe liegt unter dist/Windows und hat dort seinen Arbeitsordner, ohne Argumente. multitunneldl-cli.exe liegt ebenfalls unter dist/Windows und verwendet den Projektstamm als Arbeitsordner mit genau einem Argument hermes-local. Falls beide Verknüpfungen vorhanden sind, müssen sie auf dieselbe Installation zeigen. Die letzte private Übergabe enthält nur einen Auszug. Vor dem realen Einsatz Stand und lokale Abweichungen gegen die gesicherte Originalinstallation prüfen.
- Bestehendes MULTITUNNELDL_DATA des ursprünglichen Benutzers oder seinen bisherigen LOCALAPPDATA-Unterordner MultiTunnelDL ermitteln. Im Zweifel stoppen. Keine Erzeugung einer leeren Wurzel. Keine Windows-Benutzer wechseln. Lokale NTFS-Ordner ohne Umleitungen, Links, Freigaben oder gleichzeitige Schreibzugriffe verwenden. Einen geschützten, ausreichend großen Ordner außerhalb der Installation und Daten wählen. Die lokale Sicherung enthält sensible Daten und bleibt auf diesem Rechner. Vorher eine unabhängige Sicherung mit Berechtigungen erstellen.
- Die lokale Koordination prüft laufende Prozesse, Zugriff, Zielplatte, Nutzerzuordnung und Dateirechte. Alle beteiligten Prozesse und Autostarts müssen während des Vorgangs gestoppt bleiben. Der Adapter prüft Sperren vor dem Austausch und beendet keine Prozesse. Die Prüfungen sind kein exklusiver Systemlock. Ein Wettbewerb mit einem gleichzeitig neu gestarteten Programm ist ausgeschlossen zu halten.

## Gemeinsamer Aufruf

PowerShell 7.2 oder neuer mit -NoProfile -NonInteractive und einem separat geprüften Python-Interpreter verwenden. Nach Prüfung des externen ZIP-Hashs und aller Dateien in einem neuen geschützten Verzeichnis nur die fünf fest vereinbarten Einstiegspunkte unter update verwenden. Die PowerShell-Skripte Plan.ps1, Stage.ps1, Migrate.ps1, Verify.ps1 und Rollback.ps1 verwenden -InstallRoot, -StageRoot, -DataRoot, -PythonExe und -FilesSha256. Der letzte Wert ist die unabhängig bestätigte Prüfsumme der Datei files.sha256. Zusätzlich benötigen sie -Archive und -ArchiveSha256 des ursprünglichen vollständigen ZIPs. Ab Migrate außerdem -Receipt aus Stage. -Bindings ist eine optionale lokale JSON-Datei. Für den gemeinsamen Durchlauf wird Python 3.14.11 empfohlen.

**Keiner der fünf Einstiege ändert die Installation.** Rollback.ps1 rekonstruiert im Stagingbereich unter restored die gesicherten Dateien und schließt die vorbereitete Transaktion. Verify gibt installation_ready=false zurück. Der ausdrücklich getrennte Austausch und das Zurücksetzen einer bereits veränderten Installation sind dem lokalen Koordinator vorbehalten. Die folgenden Parameter mit doppeltem Bindestrich beziehen sich auf den Python-Kern.

## Eingaben

Die folgenden Namen sind Argumente. Der Adapter akzeptiert für Dateien und Verzeichnisse absolute lokale Pfade. Keine Werte aus der lokalen Zuordnungsdatei an Pages weitergeben.

- --archive für das Gesamt-ZIP und --sha256 für seinen geprüften SHA-256 in Kleinbuchstaben
- --root für den bestehenden Projektstamm, --data für die bestehende Speicherwurzel und --stage für einen anfangs nicht existierenden Arbeitsordner mit geschütztem Elternordner
- --bindings für eine durch die lokale Koordination erzeugte JSON-Kopie der geprüften Zuordnungen. Kein automatisches Suchen oder Umschreiben von Verknüpfungen. Abweichende Startziele und die falsche Datenwurzel blockieren. Fehlende optionale Programme und abweichende OmniRoute-Pfade ergeben Hinweise. Vor einer späteren Nutzung lokal auflösen.
- --receipt für die außerhalb des Arbeitsordners festgehaltene SHA-256 des bei stage erzeugten snapshot.json. Bei jeder Folgephase mitgeben.

Beispielstruktur mit Platzhaltern. Die lokale Koordination löst diese Platzhalter vor der Übergabe auf. Sie liefert die tatsächlich festgestellten Werte und prüft die Identität des vorherigen Standes.

~~~json
{
  "data_root": "<DATA_ROOT>",
  "production": {"target": "<APP_ROOT>/dist/Windows/MultiTunnelDL.exe", "cwd": "<APP_ROOT>/dist/Windows", "args": []},
  "hermes": {"target": "<APP_ROOT>/dist/Windows/multitunneldl-cli.exe", "cwd": "<APP_ROOT>", "args": ["hermes-local"]},
  "hermes_profile": "<EXTERNAL_PROFILE_FILE>",
  "studio": "<EXTERNAL_STUDIO_FILE>",
  "omniroute": "<ACTUAL_CMD>",
  "omniroute_expected": "<EXPECTED_CMD>"
}
~~~

## Phasen und Rückkehr

1. **plan** liest und prüft Pfade, Paket, Bestandskennung, Datenformate und freien Platz. Es gibt nur eine JSON-Antwort. Exitcode 0 bedeutet Erfolg der Phase, 1 einen Konflikt. Keine Pfade oder Einstellungen in diese Antwort aufnehmen.
2. **stage** erstellt backup, candidate und snapshot.json ausschließlich im neuen Arbeitsordner. Vergleiche die ausgegebene receipt mit plan. Bei Abweichung neu planen. Ein unterbrochener Aufbau ohne vollständige Quittung bleibt isoliert. Dann einen neuen Stagingordner wählen.
3. **migrate** ergänzt ausschließlich in der Kopie einer vorhandenen ai-privacy.json das fehlende Feld scheduleGpu mit dem bisherigen Standard false. Bestehende Entscheidungen, unbekannte Schlüssel und unveränderte Textteile bleiben erhalten. Doppelte Schlüssel, unklare Pflichtfelder oder Überschreitung des App-Limits von 1.024 Byte blockieren. Erneuter Lauf ergibt dieselben Bytes. Ohne bestehende Datei erfolgt keine Ersteinrichtung.
4. **verify** prüft lesend die gesicherte und die vorbereitete Fassung, Dateien und Hashes sowie die Zuordnungen. Der Status verified_staging bezeichnet das Prüfergebnis vor der Installation. Alle Ergebnisse einzeln an den Koordinator geben. Vor Abschluss der gemeinsamen Freigabe hier anhalten.
5. **apply** ist eine getrennte lokale Austauschphase. Sie erfordert --bindings, --confirm-stopped und --confirm-prerequisites sowie die geprüfte receipt. Diese Schalter darf nur der autorisierte Koordinator nach Prüfung setzen. Ersetzt werden die explizit aufgelisteten Programmdateien sowie ausschließlich die kompatibel ergänzte Einstellungskopie. Der Austausch erfolgt dateiweise. Bei Fehler wird die alte Fassung zurückgeschrieben, soweit die Dateien eindeutig sind. Bei Ausfall den Snapshot behalten und rollback verwenden. Keine systemweite atomare Transaktion. Anschließend verify, lokale Zuordnung aller fünf Apps und gemeinsame Offline-Abnahme. Sämtliche Programme bleiben aus.
6. **rollback** benötigt --root, --data, --stage, --sha256, --receipt und --confirm-stopped. Es funktioniert auch ohne ZIP mit dem separat geprüften gleichen Adapter. Es setzt nur noch eindeutig zuordenbare Änderungen auf den alten Byteinhalt zurück und entfernt durch das Update hinzugekommene Dateien nur bei passender Prüfsumme. Bei inzwischen veränderten Daten, defekter Sicherung oder Sperre erfolgt ein Konflikt. Keine erzwungene Rücksetzung. Nach einem späteren ersten Start mit geänderten Nutzerdaten ist eine individuelle Prüfung nötig.

**Datengrenze.** Die Dateien state.bin und benutzer-v1.bin in Speicherwurzel und erkannten Benutzerbereichen werden als geschützte Bytes gesichert und verglichen. Sie werden weder neu verschlüsselt noch ersetzt. Quellen, Downloadlisten, Ziele, Teilstücke, Bibliotheken, Modelle, zusätzliche Protokollhelfer und lokale Überschreibungen bleiben am alten Ort. Das Update sichert die betroffenen Dateien und zentralen Zustandsdateien. Es ist kein Komplettabbild des Datenträgers. Das Rücknahmeverfahren prüft Dateiinhalte. ACLs, alternative Datenströme und Dateizeiten sind nicht Gegenstand dieses Verfahrens.

## Standardmodell und optionale Zusatzwege

Keine Änderung an Profilen, Nutzerauswahl, Studio, OmniRoute oder Diensten. Die separate externe MCP-Brücke besitzt einen eigenen Anbieterstandard. Automatik für Fragen und Zusammenfassungen verwendet ausschließlich Jarvis auf 127.0.0.1 Port 8091 mit model auto. Vor dem späteren Einsatz lokal bestätigen, dass nur geprüfte lokale Modelle verwendet werden. Erst nach separater Startfreigabe darf ein vertrauenswürdiger Starter MTDL_JARVIS_LOCAL=1 an den Prozess übergeben. Ohne Freigabe wird vor der Übermittlung gestoppt. Die Variable ist kein Identitätsnachweis. Der optionale Coding-Einstieg hermes-local bleibt getrennt. Ein externer Weg bedarf der ausdrücklichen Freigabe. Der Adapter öffnet keine dieser Verbindungen. Die Zuordnung des CMD-Starters direkt am Desktop oder im Unterordner AI Modes bleibt eine lokale Entscheidung.

Nur nach gesonderter Freigabe kann die lokale Koordination APP_CONTROL_GPU_POLICY=managed an die Prozesse weitergeben. Das erzwingt für angebundene GPU-Aufträge die Planung über 8091, ohne die gespeicherte Benutzerpräferenz umzuschreiben. Die AI Suite muss das vereinbarte lokale Protokoll und die sichere Gerätezuordnung tatsächlich bereitstellen. Fehlende Bestätigung blockiert den Auftrag. Kein fremder Windows-KI-Host wird beendet. Die externe Studio-Installation muss auf 8888 Profilfelder und bei eigener Ladung eine überprüfbare Lade-ID liefern. Bei unklarer Freigabe keine weitere Last zulassen. Der echte Nachweis von Speicher und Gerät folgt erst nach separater Startfreigabe.

## Prüfumfang und Herkunft

Siehe TESTS.md. files.sha256 enthält alle ZIP-Dateien außer dieser Prüfliste selbst. Der separate Hash des Archivs deckt die Liste ab. revision ist die SHA-256 der kanonischen source-map.json aus dem Quellstand. Im Projekt reproduzierbar mit update/package.py, dessen Eingaben ein neuer externer Ausgabeordner und ein Prüfbericht sind. Zuerst mit .NET SDK 10.0.405 die vier Projekte Desktop, Cli, Api und Recovery für win-x64 als framework-dependent Release bauen und die gemeinsamen identischen Dateien in dist/Windows bereitstellen. Das Paket verwendet ausschließlich die festgelegte Dateiliste, keine vorhandene Nutzerkonfiguration. Prüfen mit python -B update/test_update.py und dem vollständigen ZIP-Pfad. Die Tests arbeiten in separaten temporären Ordnern.
