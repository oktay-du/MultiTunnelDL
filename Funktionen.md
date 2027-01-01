# MultiTunnelDL · Funktionen und Netzfreigaben

Stand 16. Dezember 2026 · Windows 0.8.33 · Browsererweiterung 0.7.0

## Inaktivität und Anmeldung

Öffne **Einstellungen → Allgemein → Inaktivität und Anmeldung …**. Wähle die Aktion und bei Bedarf eine Zeit von 1 bis 1.440 Minuten. **Speichern** übernimmt die Regel sofort für das aktuelle Profil. Maßgeblich ist die Eingabe in MultiTunnelDL. Ein laufender Download verlängert die Frist nicht.

| Auswahl | Was nach der Frist passiert | Vorwarnung |
| --- | --- | --- |
| **Aus** (Standard) | Die Oberfläche bleibt verfügbar und die App läuft weiter. | Keine |
| **Nur Einstellungen sperren** | Eine offene Einstellungsseite wechselt zu Downloads. Beim nächsten Aufruf der Einstellungen, auch über Konten, Erweiterungen oder Zurück, ist eine Anmeldung nötig. Andere Bereiche bleiben bedienbar. | Keine |
| **Ganze App sperren** | Die App verbirgt ihre Fenster. Downloads laufen im Hintergrund weiter. Die Anmeldung stellt die offenen Fenster wieder her. | Etwa 30 Sekunden |
| **App beenden** | MultiTunnelDL beendet sich. Laufende Übertragungen werden unterbrochen. | Etwa 30 Sekunden |

Die Warnung fragt **Sitzung fortsetzen?** Mit **F6** wechselst du zur Auswahl. **Ja, fortsetzen** startet die volle Zeit neu. Mit **Nein, jetzt sperren** oder **Nein, jetzt beenden** wird die gewählte Aktion sofort ausgeführt. Ohne Antwort gilt der ursprüngliche Termin. Auch die normale Weiterarbeit in der App setzt vor Ablauf die Zeit zurück.

### Boss Key und Boss Mode

Unter **Einstellungen → Allgemein → Inaktivität und Anmeldung …** aktivierst du jede Schaltfläche einzeln. Beide sind standardmäßig aus. Klicke auf **Speichern**, damit sie in der Kopfzeile erscheinen. Der Inaktivitätstimer kann ausgeschaltet bleiben.

**Boss Key** sperrt die Fenster von MultiTunnelDL sofort. Die Anmeldung ist zunächst in der Taskleiste minimiert. Öffne sie dort und bestätige dein Profil, um die Fenster zurückzuholen. Bei einem Profil ohne Passwort erfordert die Sperre Windows Hello. Die Sperre betrifft die Oberfläche der App. Sie sperrt weder Windows noch separate Programme oder externe Schnittstellen.

- **Strg+Umschalt+B** löst den Boss Key innerhalb von MultiTunnelDL aus. Du kannst das Kürzel ausschalten und weiterhin die Schaltfläche verwenden.
- **Anmeldung in die Taskleiste minimieren** lässt sich ausschalten. Dann erscheint die Anmeldung direkt.
- **Mbit/s insgesamt** begrenzt die Nutzdaten aller Downloads, die MultiTunnelDL selbst über die gemeinsame Bandbreitensteuerung abwickelt. **1 Mbit/s** entspricht 125.000 Byte pro Sekunde. Werte von 0 bis 8.000 mit zwei Nachkommastellen sind möglich. **0** hebt nur das Zusatzlimit auf. Strengere globale Regeln, Wochenpläne und Auftragslimits gelten weiter. Nach dem Entsperren gilt die jeweils aktuelle Konfiguration. Uploads, Protokollaufwand und unabhängige externe Clients fallen außerhalb dieses Limits.

**Boss Mode** fragt anfangs vor dem Beenden nach. **Nein** bricht ab. **Ja** beendet die App, unterbricht Downloads und pausiert den automatischen Start. Speichere offene Eingaben vorher. Mit deaktivierter Rückfrage geschieht das sofort.

- Die Pause bleibt über Windows-Anmeldungen und Neustarts hinweg erhalten. MultiTunnelDL beendet seinen Aufruf mit `--startup` vor der Profilauswahl und dem Start der Dienste. Auch automatische Datei- und Linkübergaben öffnen die App währenddessen nicht.
- Öffne die App selbst über die Desktop-Verknüpfung und wähle bei Bedarf das auslösende Profil. Ohne Profilpasswort genügt das Öffnen. Mit Passwort muss die Anmeldung gelingen. Ein anderes Profil, ein abgebrochener Login und ein weiterer Autostartversuch erhalten die Pause.
- Die App merkt sich die Pause im eigenen Datenbereich. Der Windows-Autostarteintrag bleibt unverändert. War der Autostart ausgeschaltet, bleibt er ausgeschaltet. Die Windows-Einstellung gilt für das Standardprofil. Individuelle Startskripte ohne `--startup` sind für die App von einem manuellen Start nicht zu unterscheiden.

### Womit melde ich mich an?

- Bei einem Passwortprofil gelten das Profilpasswort und gegebenenfalls der registrierte FIDO2-Schlüssel. Die Anmeldung ändert das Passwort nicht.
- Bei einem Profil ohne Passwort wird die Windows-Hello-Bestätigung schon beim Speichern einer Sperrregel angefordert. Gibt es keine Bestätigung, bleibt die bisherige Regel erhalten. Eine Windows-PIN gehört ausschließlich in den Windows-Dialog.
- Eine abgebrochene Anmeldung lässt die Einstellungen gesperrt. Wer die gesperrte App schließt, muss das Beenden samt Unterbrechung der Downloads bestätigen.

Die Sperre betrifft die laufende Desktop-Oberfläche. Sie sperrt weder Windows noch andere Prozesse, Dateien oder die Kommandozeile. Beim Sperren bleiben die Daten des aktiven Profils für laufende Aufträge im Arbeitsspeicher. Für Schutz beim nächsten Programmstart ein Passwortprofil verwenden. Offene Einstellungsdialoge können beim Ablauf geschlossen werden. Speichere Änderungen rechtzeitig.

Ein früher ausdrücklich eingestelltes Beenden nach Inaktivität bleibt erhalten. Die getrennte Option **Beim Sperren von Windows beenden** eines Passwortprofils beendet die App auch ohne Inaktivitätslimit unmittelbar bei der Windows-Sperre.

## Meldungen mit einem Bildschirmleser

Im Linksammler und in der Torrent-Dateiauswahl kannst du nach einem Teil des Namens filtern. Nach einer kurzen Eingabepause meldet MultiTunnelDL die sichtbaren und die angehakten Dateien. „2 ausgewählt, 1 ausgeblendet“ bedeutet, dass eine angehakte Datei außerhalb des Filters liegt. Mit **Verdeckte abwählen** entfernst du nur die ausgeblendeten Haken. Wenn die Schaltfläche dabei den Fokus hatte, folgt **Auswahl rückgängig**. Drücke **Eingabe**, um die Auswahl wiederherzustellen.

- **Status nachlesen** – Falls die Sprachausgabe eine Meldung übergeht, öffnet **Strg+Umschalt+I** in den unterstützten Dialogen eine feste Textansicht der aktuellen Meldung. Mit **Esc** kehrst du zurück.
- **Gleiche Dateinamen unterscheiden** – Wähle in der Torrent-Liste eine Zeile und wechsle mit **F6** zum Pfadfeld. Der Bildschirmleser kann dort die vollständige Pfadangabe und die Dateigröße in Byte lesen. Das Feld ist schreibgeschützt.
- **Zielkonflikt prüfen** – **Später** lässt die Entscheidung offen. Nach **Überschreiben** oder **Überspringen** erhält **Zurück** den Fokus. Erst die ausdrücklich beschriftete Bestätigung setzt die Aktion um. Mit **Zurück** wechselst du zur vorigen Schaltfläche. Die Statusansicht erklärt weiterhin alle Optionen.
- **Suchquelle prüfen** – Von der Quellentabelle aus führt **F6** zur ausgewählten Quelle mit Status und Trefferzahl. **Strg+Umschalt+I** hält den Überblick und die Auswahl zum Nachlesen fest.
- **In Ruhe lesen** – **Strg+Umschalt+H** hält in Chat und Quellenstatus die automatische Anzeige an. Zustellung und Suchvorgänge behalten ihren bisherigen Zustand. **F5** liest den aktuellen Stand einmal ein.
- **Zeitwarnung** – Vor dem Sperren der App oder dem Beenden führt **F6** zur Auswahl zwischen **Ja** und **Nein**. [Die vier Regeln im Überblick](#inaktivität-und-anmeldung)

Für die Ansagen verwendet MultiTunnelDL die Windows-Bedienhilfen. Ein aktiver Bildschirmleser kann sie auch bei ausgeschalteter lokaler und Online-KI wiedergeben. Die Anwendung startet den Bildschirmleser nicht von selbst.

Das Hauptfenster und Dialoge mit einem verschiebbaren Inhaltsbereich berücksichtigen beim Öffnen und bei Änderungen der Bildschirme die verfügbare Arbeitsfläche. Windows behält die Kontrolle über maximierte und minimierte Fenster.

## Windows-OCR und Textauswahl

**Ein Etikett lesen**  
Öffne **Werkzeuge → KI-Funktionen und Beispiele → Text Recognition → Beispiel öffnen**. Das Beispiel erzeugt ein Etikett mit einer Sendungsnummer im Speicher. Über **OCR-Sprachen laden** kannst du die vorhandenen Sprachen abfragen und bei Bedarf Deutsch auswählen. **Text erkennen** liest das ganze Original.

**Nur eine Zeile erfassen**  
Öffne **Textbereich …** und ziehe einen Rahmen um die Zeile. Per Tastatur kannst du die Werte **Links**, **Oben**, **Breite** und **Höhe** in Pixeln ändern. Links und oben beginnen bei 0. **Ganzes Bild** setzt den Rahmen zurück. Beim Abbrechen der Bereichsauswahl bleibt der zuletzt gelesene Text erhalten. Erst **Text im Bereich erkennen** startet die Analyse. Der Rahmen verändert das Original nicht.

**Ergebnis kontrollieren**  
Während der Erkennung ist **Abbrechen** erreichbar. Bleibt der Fokus dort, wechselt er nach erfolgreicher Erkennung an den Textanfang. Bei einem bewussten Fokuswechsel bleibt die gewählte Stelle aktiv. Mit **F6** kannst du zum Text wechseln. **Strg+Umschalt+R** öffnet die Leseansicht für den markierten Teil oder den gesamten Text. Vergleiche Nummern vor der Verwendung mit dem Original. Fehlt ein Sprachpaket, kannst du für einzelne große Druckzeichen **Kennung …** versuchen.

Die App verwendet die auf dem Gerät verfügbare Windows-Texterkennung. Das Laden der Sprachen installiert nichts. Unter **Einstellungen** kannst du die Online-KI und die lokale KI getrennt deaktivieren. Die Online-Sperre lässt die lokale OCR zu. **Lokale KI-Funktionen deaktivieren** sperrt auch die OCR-Suche und die Sprachliste. Die Tastaturführung und die Windows-Sprachausgabe stehen weiter zur Verfügung.

### OCR über die Schnittstellen

Die CLI nimmt mit `ocr-find -` genau ein UTF-8-JSON-Objekt von der Standardeingabe entgegen. Die HTTP-Schnittstelle verwendet denselben Inhalt. Das Limit liegt bei 65.536 Bytes pro CLI- oder HTTP-Anfrage. Bei MCP stehen die Felder unter `arguments`. Die Werkzeuge erwarten Bilddaten vom Aufrufer. Ein Dateipfad, eine Webadresse oder eine Bildschirmaufnahme sind dafür nicht erforderlich.

| Feld | Bedeutung |
| --- | --- |
| `width`, `height` | 1 bis 4.096 Pixel je Seite, zusammen höchstens 45.000 Pixel |
| `gray8` | Rohdaten als Base64, zeilenweise ein Byte pro Pixel. 0 entspricht Schwarz, 255 Weiß. |
| `query` | Gesuchter Text mit bis zu 256 Zeichen in einer Zeile. Die Großschreibung spielt keine Rolle. |
| `language` | Optional ein installiertes Sprachkürzel aus `ocr-languages`, beispielsweise `de-DE` |

Ein Ausschnitt von 540 × 76 Pixeln benötigt 41.040 Graustufenwerte. Bei einer Suche nach „Nummer“ nennt `matchingLines` die passenden Zeilen ab 1. Eine leere Liste bedeutet keinen Treffer. Die Ausgabe enthält zusätzlich Spracheinstellung, Zeilen- und Zeichenzahl. Die Bilddaten und der erkannte Wortlaut bleiben außerhalb der Antwort. Bei einer externen KI als Aufrufer gelten deren eigene Datenschutzregeln.

### Bildvergrößerung vergleichen

Der lokale Vergleich berechnet aus einem Farbmuster von 144 × 96 Pixeln ein Bild mit 288 × 192 Pixeln. Der Wert `status` zeigt, ob die Vergleichsrechnung möglich war. Bei `measured` gibt `adapter` die ermittelte Geräteklasse an. Mögliche Werte sind `cpu`, `hardware`, `software`, `remote` und `unknown`. Der Vergleich gibt keine Gerätekennung aus. Die Geräteklasse bezieht sich auf die konkrete Windows-ML-Sitzung. Wie viel Arbeit einzelne Recheneinheiten tatsächlich erledigt haben, lässt sich daraus nicht ablesen. Ein fehlender Rechenweg bleibt als `unavailable` erkennbar.

## Vom Linksammler bis zur fertigen Datei

**Beispiel mit zwei gleichnamigen Dateien**  
Füge die Links ein, drücke **Strg+F** und suche nach einem Teil des Dateinamens. Wechsle mit **Eingabe** in die Liste. Bei einem Torrent hilft der vollständige Pfad, etwa `Teil A/Bericht.pdf` und `Teil B/Bericht.pdf`. Wähle die gewünschte Zeile mit **Strg+Leertaste**. Ein Filter lässt die Haken der verdeckten Dateien bestehen. Lies die Anzahl unter „ausgeblendet“. Mit **Verdeckte abwählen** entfernst du diese Haken. **Strg+Z** in der Tabelle stellt die vorherige Auswahl wieder her. Kontrolliere die Auswahlvorschau vor der Übernahme.

**Quellen und Vorschau**  
Die Haken in der Quellenauswahl gelten für den aktuellen Suchreiter. **Öffentliche Quelle dauerhaft zulassen** legt für öffentliche NZB-Indexer im gesamten Profil fest, ob sie verfügbar sind. Diese Änderung wird erst mit **Übernehmen** gespeichert. „Alle“ schaltet gesperrte Anbieter nicht frei.

Bei **NZB-Inhalt prüfen und übernehmen** aus der Suche zeigt der Linksammler die Gültigkeit an. Nach Ablauf bleibt die Übernahme gesperrt. **NZB erneut abrufen** stellt auf ausdrücklichen Klick eine neue Anfrage beim Indexer. Es wird kein Auftrag gestartet. Nur bei passender Quelle, unveränderter Route und bytegleicher NZB gilt die neue Vorschau für dieselbe Auswahl. Eine geänderte NZB muss wieder in der Suche geprüft werden.

**Wenn die Zieldatei schon existiert**  
Der Dialog beginnt bei **Später**. **Beide behalten** vergibt einen freien Namen. Bei **Überschreiben** ersetzt erst die zweite Bestätigung die vorhandene Datei. Bei **Überspringen** verwirft die zweite Bestätigung den neuen Download. **Zurück** kehrt zur vorherigen Wahl zurück. Mit **Strg+L** markierst du den vollständigen Zielpfad.

**Einzelnen Download anhalten und Route wählen**  
Öffne die Downloaddetails und **Auftrag und Verbindung**. Wähle **Anhalten**, filtere die gespeicherten Optionen und wähle **Route zuweisen**. Der Auftrag bleibt angehalten. Erst **Fortsetzen** verwendet die gespeicherte Zuordnung. Eine angezeigte Route ist kein Nachweis für eine aktuell funktionierende Verbindung. F5 liest den gespeicherten Stand. Der direkte Windows-Weg ist in der Routenauswahl gesperrt.

**Prüfen, freigeben oder exportieren**  
Unter **Datei prüfen** kannst du einen unabhängig erhaltenen SHA-256-Wert einfügen und **Nur Prüfsumme** wählen. Die Berechnung liest die lokale Datei. Der eingegebene Vergleichswert wird nicht als neue Vorgabe am Auftrag gespeichert. Eine passende Prüfsumme allein belegt keine Schadsoftwarefreiheit. Bei einer unvollständigen Freigabeprüfung ist **Nicht freigeben** vorausgewählt.

Die lokale Exportvorschau zeigt Ziel, Dateiliste, geplanten Umfang und gegebenenfalls den Platzbedarf für PAR2. Beim Gesamtexport kannst du ohne PAR2 neu prüfen. Schalte **Zielordner danach öffnen** aus, falls du im Programm bleiben möchtest. Änderungen an Inhalt oder Berechtigung können eine neue Vorschau erfordern.

## Chat und lokale Profile

- Für eine Notiz **Nur lokal · Ersatzraum** wählen. Eingabe im Textfeld speichert die Notiz im Profil. Im öffentlichen Bereich sendet die Eingabetaste an die ausgewählten Ziele. Entwürfe der beiden Bereiche bleiben während der Sitzung getrennt. Prüfe vor dem öffentlichen Senden die Ziele.
- Bei angehaltener Anzeige liest **F5** den lokalen Verlauf neu. **Strg+Umschalt+L** wählt den aktuellen Eintrag oder die letzte Zeile. Eingabe in der Liste öffnet die markierte Zeile zum Lesen.
- Ein anderes Profil wird beim nächsten normalen Start gewählt. Speichere offene Eingaben und schließe MultiTunnelDL vollständig. Vor der Anmeldung sind Schriftgröße und Fokuswechsel ohne Zugriff auf die Profileinstellungen verfügbar.
- Die [Inaktivitätsregel](#inaktivität-und-anmeldung) kann nur die Einstellungen oder die ganze App sperren, die App beenden oder ausgeschaltet bleiben.
- Im geöffneten Passwortprofil einen **Wiederherstellungscode** anlegen und getrennt aufbewahren. **Neuen Code anzeigen** macht den zunächst verdeckten Wert lesbar. Nach dem Schließen lässt er sich nicht erneut anzeigen. Nach einer Wiederherstellung gilt nur der neu ausgegebene Code. Ein erforderlicher FIDO2-Schlüssel bleibt erforderlich.

## Tastatur im Arbeitsablauf

| Bereich | Tastatur | Wirkung |
|---|---|---|
| Linksammler, Torrent-Dateiauswahl, Suchquellen | Strg+F, Eingabe | Filter fokussieren und von dort zur Liste wechseln. Esc im aktiven Suchfeld setzt Filter zurück. |
| Dieselben Listen | F3, Umschalt+F3 | Nächsten oder vorherigen sichtbaren Eintrag fokussieren. |
| In der Liste | Strg+Leertaste | Haken der aktuellen Zeile umschalten. |
| In der Liste | Strg+A, Strg+Umschalt+A | Sichtbare Zeilen anhaken oder deren Haken entfernen. Verdeckte Haken bleiben erhalten. |
| In der Liste | Strg+Z | Letzte Auswahländerung zurücknehmen. Im Textfeld bleibt die Textbearbeitung aktiv. |
| Zielkonflikt | Strg+L | Zielpfad markieren. |
| Auftrag und Verbindung | Strg+F, F3, Umschalt+F3, F5 | Route filtern, Treffer durchgehen und gespeicherten Stand neu lesen. |
| Quellenstatus und Chat | Strg+Umschalt+H, F5 | Automatische Anzeige anhalten oder fortsetzen und eine Momentaufnahme lesen. Laufende Vorgänge bleiben davon unberührt. |
| Chat | Strg+L, Strg+Umschalt+L | Zur Eingabe oder zur markierten Nachricht wechseln. Ohne Auswahl wird die letzte Zeile markiert. |
| Chatverlauf | Eingabe | Gewählte Zeile einschließlich Zustellung im Lesefenster öffnen. |
| Profildialoge | Strg+Plus, Strg+Minus, Strg+0 | Schrift im aktuellen Fenster zwischen 100, 125, 150 und 200 % verändern oder auf 100 % setzen. |
| Unterstützte Dialoge | F6, Umschalt+F6 | Zur nächsten oder vorherigen Bediengruppe wechseln. |
| Aktionssuche | Strg+K im Hauptfenster, dann Alt+S | Anleitung zur ausgewählten Aktion lesen. Eingabe öffnet die Aktion selbst. |

**Schritte lesen** in der Aktionssuche bietet 26 kurze Anleitungen. Sie bleiben mit beiden KI-Schaltern auf „deaktiviert“ verfügbar. Probiere **Verdeckte Haken**, **Zielkonflikt**, **Notiz** oder **Wiederherstellungscode** als Suchtext. Die optionale lokale Vorschlagsfunktion berücksichtigt zusätzlich ähnliche Formulierungen. Die Anleitungen führen keine Aktion aus.

### CLI, API und MCP

- `actions "Verdeckte Haken"` liefert im Feld `steps` die Anleitung. Über MCP steht `action_search` bereit. `ui-map` und `desktop_map` beschreiben Steuerelemente. Verfügbarkeit und aktueller Zustand müssen am aktiven Fenster geprüft werden.
- `shortcuts intake`, `shortcuts files`, `shortcuts conflict`, `shortcuts sources`, `shortcuts source-status`, `shortcuts transfer`, `shortcuts chat` und `shortcuts profile` liefern die Tasten je Bereich. MCP verwendet `keyboard_shortcuts`.
- Für eine Routenansicht `task-routes` mit JSON `{"id":"AUFTRAGS-ID"}`, `POST /api/v1/task-routes` oder MCP `task_routes` verwenden. Zum Ändern den Auftrag vorher anhalten und neu abfragen. Erst nach Auswahl im aktuellen Stand `id`, `revision` und den zugehörigen Schlüssel als `choice` zusammen übergeben. Alte Stände werden abgelehnt. Die Antwort enthält keine Profilnamen oder Zugangsdaten. Eine Zuweisung startet den Auftrag nicht.
- Die lokale Exportvorschau enthält `previewRevision`. Gib sie beim Schreiben als `expectedPreview` mit identischer Auswahl zurück, damit der Export bei einem veränderten Stand abbricht.

## Beispiele zum Ausprobieren

Öffne **Werkzeuge → KI-Funktionen und Beispiele**. Die 16 Einträge nennen den tatsächlichen Funktionsumfang. Mit **Beispiel öffnen** verwendest du vorbereitete Texte oder Bilder. Bei gesperrter lokaler KI bleiben die Erklärungen lesbar. Kein Beispiel meldet dich bei einem Dienst an.

| Ziel | So geht es |
|---|---|
| Die Prüfsumme finden | Wähle **App Content Search → Beispiel öffnen**. Der Fund für „Prüfsumme“ führt zu SHA-256 in der zweiten Datei. **Zur Fundstelle** markiert die Originalzeile. |
| Eine Installationsanleitung verstehen | Öffne **Werkzeuge → Text durchsuchen und zusammenfassen** oder **Bibliothek → Text durchsuchen**. Frage „Wie viel Speicherplatz brauche ich?“ und wähle **Antwort im Text**. Bis zu drei mögliche Fundstellen bleiben am Original überprüfbar. **Kurzfassung** wählt bis zu fünf Originalzeilen. |
| Mehrere Begleitdateien lesen | In **Textdateien öffnen** lassen sich bis zu zwölf lokale TXT-, MD-, NFO-, SRT-, VTT- oder LRC-Dateien auswählen. Jede darf bis 512 KiB umfassen. Zusammen passen 131.072 UTF-16-Einheiten und 8.192 Zeilen einschließlich Trennzeilen in die Ansicht. Sie bleibt bei mehreren Dokumenten schreibgeschützt. **Leeren** entfernt die Ansicht aus dem Fenster. |
| Untertitel oder Liedzeilen finden | Öffne den Player und drücke **Strg+F**. Suche über beide Spuren, markiere eine Zeile und öffne sie mit Eingabe. **Zur Zeitmarke** berücksichtigt den Versatz und lässt die Wiedergabe pausiert. Eine normale Wortsuche bleibt auch bei gesperrter KI verfügbar. |
| Farben wahrnehmen und Angaben abdecken | Wähle unter **Bild und Text · Lokal** ein Bild und **Farben lesen**. Die neun Bereiche beschreiben Helligkeit, Farbe und Deckkraft. Wähle unter **Ausschnitt** mit Zeiger oder Zahlenfeldern eine Fläche aus. Vor Weitergabe die exportierte PNG-Kopie prüfen. Jede Bearbeitung beginnt beim Original. |
| Ein Titelbild gestalten | Wähle **Image Generation** und öffne das Beispiel. Gib Titel und Untertitel ein, wähle eines von drei Motiven und ein Format. Die App zeichnet die Vorlage lokal. |
| Ein Video beurteilen | Halte das Video an und wähle **Einzelbild → Videovorschau → Berechnen**. Vergleiche bis zu acht Bildpaare im Abstand von 250 ms. Der Zeitregler zeigt einzelne Bilder. Die stumme Vorschau startet erst auf Wunsch. |
| Bildverarbeitung vergleichen | Wähle **Rechenwege vergleichen**. Die App misst das Vergrößern eines erzeugten Farbmusters auf der internen CPU und mit Windows ML. Die Messzeit enthält die Initialisierung. Ein DirectX-Ergebnis belegt keine bestimmte Hardware. |

Die Kurzfassung aus Originalzeilen bleibt ohne Zusatzpaket verfügbar. Die Videovorschau verarbeitet einzelne Standbilder.

### Windows-KI und lokale Berechtigungen

**Modelle prüfen** fragt den Status von Windows ab, ohne das Windows-Modell einzurichten. Für eine Zusammenfassung unter **Windows-KI → Beispiel öffnen** einen Text von bis zu 6.000 Zeichen auswählen und die Schaltfläche **Windows-KI** wählen. Ein erforderlicher Windows-Berechtigungsdialog wird vor der Übertragung des Textes angekündigt. Die App prüft vor der Übergabe den fest vorgesehenen Helfer, sein Manifest, den gestarteten Prozess und die Windows-Bereitschaft. Das Ergebnis wird als ungeprüfter Text angezeigt.

| Anzeige | Bedeutung und Vorgehen |
| --- | --- |
| Windows-Modell bereit | Eine lokale Zusammenfassung kann angefordert werden. Das aktive Modell bestimmt Windows. |
| Windows-Modell noch nicht eingerichtet | Nur die Schaltfläche **Windows-KI** kann die Einrichtung nach Rückfrage anstoßen. Windows Update kann mehrere GB laden. Bei deaktivierter Online-KI ist dieser Schritt gesperrt. |
| Windows wartet auf die Freigabe | Im Textfenster die Windows-Anfrage bewusst öffnen und dort entscheiden. |
| systemAIModels nicht erkannt | Windows hat die Paketberechtigung noch nicht anerkannt. Die registrierte Version und das Ergebnis des Windows-Paketlesers prüfen. Ab Helfer 0.8.33.3 ist die Zielversion 10.0.26226.0. |
| Modell oder Hardware nicht unterstützt | Bei vorhandenem Phi-3 kannst du die lokale Zusammenfassung auf der CPU für diesen Text bestätigen. Bei verweigerter Freigabe gibt es keinen automatischen Modellwechsel. |
| Helfer fehlt oder ist verändert | Bei einem abweichenden Hash wird der Helfer nicht gestartet. Bei einem fehlenden App-Ausführungsalias die Registrierung für den aktuellen Benutzer prüfen. |

**Schnittstellen.** `silica-status` und `silica_status` liefern Zustand und Erklärung. `silica-summary -` liest UTF-8 von der Standardeingabe. `silica_summary` nimmt im Feld `text` nur den gewählten Text entgegen. Diese Befehle fordern weder eine Berechtigung noch einen Modell-Download an. Bei gesperrter lokaler KI bleiben auch diese Schnittstellen gesperrt. Die Windows-KI lässt sich unabhängig von Recall nutzen.

### Signierte lokale Modelle

1. **Einstellungen → Allgemein → KI und Datenschutz** trennt lokale und Online-KI. Für die folgenden Schritte genügt die lokale Freigabe. Wenn du sie während einer Kurzfassung abschaltest, verwirft MultiTunnelDL das Ergebnis und beendet die Berechnung.
2. **Werkzeuge → KI-Funktionen und Beispiele → Modelle prüfen** kontrolliert das eingebaute Bildmodell und das optionale Sprachpaket. Die Prüfung startet keinen Textgenerator. Der Eintrag „Paket vorhanden“ allein bestätigt nur, dass die Programmdatei gefunden wurde.
3. Für eigene Texte **ONNX Runtime GenAI → Beispiel öffnen → Phi-3 · lokal** wählen. Maximal 6.000 Zeichen eingeben. Bei zu vielen Modell-Tokens, abgelaufener Zeit oder unvollständiger Ausgabe die Auswahl kürzen. Prüfe Aussagen und Zahlen im Original. Die Kurzfassung löst keine Aktion aus.
4. Bei der zweifachen Bildvergrößerung oder der Videovorschau **Windows ML · DirectX** wählen. Bis zu acht gleich große Vorschaubilder nutzen gemeinsam eine Sitzung. Ob das schneller ist, hängt unter anderem von der Bildgröße und dem Gerät ab. **Rechenwege vergleichen** zeigt die Verfügbarkeit und Messwerte.

MultiTunnelDL prüft mit dem eingebauten öffentlichen ECDSA-P-256-Schlüssel eine Referenz des Bildmodells und ein Manifest für Phi-3 Mini 4K Instruct INT4. Vor jedem Start prüft die App alle 23 Dateien unter `Models\Phi3` neben der EXE auf Name, Größe und SHA-256. Sie hält die Dateien während der Verwendung zum Lesen offen. Zusätzliche oder geänderte Dateien sperren den Start. Wenn das Paket fehlt oder nicht passt, bleibt die normale Zeilenauswahl verfügbar. Ein Update muss zum eingebauten Schlüssel und Manifest passen.

Diese Signaturen stammen vom MultiTunnelDL-Build. Sie gelten für die Modellinhalte. Sie bestätigen weder Aussagen der KI noch die Herkunft der gesamten App. Das CPU-Sprachmodell läuft mit ONNX Runtime GenAI. Die Windows-Funktion Phi Silica ist davon getrennt. Das Sprachpaket enthält eigene Lizenzdateien und ist separat vom Basisarchiv aufzubewahren.

**PowerShell im Programmordner**

```powershell
.\multitunneldl-cli.exe ai-models
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
'Die Installation benötigt 12 GB. Alle Dateien bleiben lokal.' | .\multitunneldl-cli.exe ai-summary -
```

Für MCP stehen `ai_models` und `ai_summary` mit dem Feld `text` zur Verfügung. Es gibt keinen Parameter für Modellpfade oder externe Befehle. Die CLI liest den Text über die Standardeingabe. Beim Einsatz eines externen MCP-Clients dessen eigene Datenschutzregeln beachten.

## Eine Meldung vorlesen lassen

1. In den **Downloaddetails** öffnet **Status lesen …** eine feste Kopie mit Status, übertragener Größe, Tempo, Restzeit und Angaben zur Geschwindigkeitskurve. Der Download läuft weiter. **Strg+Umschalt+I** öffnet dieselbe Kopie.
2. Markiere bei Bedarf den gewünschten Teil. Wähle **Vorlesen …**. Im neuen Fenster siehst du vorab den genauen Text. Ohne Markierung gilt die ganze Meldung. Für lange Dokumente bitte einen Abschnitt bis 32.000 Zeichen wählen.
3. Wähle eine auf dem Gerät verfügbare Stimme und 75, 100, 125 oder 150 Prozent Sprechtempo. Erst **Vorlesen** startet den Ton. **Pause** und **Weiter** unterbrechen und setzen die Ausgabe fort. **Stopp** oder Schließen beendet sie. Die Sprachdaten bleiben im Arbeitsspeicher.
4. Im Lesefenster stehen Vergrößern und Markieren auch ohne lokale Stimme zur Verfügung. Bei gesperrter lokaler KI ist die Vorlesefunktion der App ebenfalls gesperrt. Externe Bildschirmleser sind davon unabhängig.

Der Statusauszug enthält keine Kontoangaben, Dateipfade oder Quelladressen. Die vollständige Diagnose unter **Routing erklären** kann diese Angaben enthalten. Prüfe sie vor dem Kopieren. Der Fensterschutz für Bildschirmaufnahmen schützt nicht vor Mithören.

## Eine Kennung aus einem Bild lesen

Wähle **Werkzeuge → KI-Funktionen und Beispiele → Text Recognition → Beispiel öffnen → Kennung … → Kennung lesen**. Vergleiche das Ergebnis mit der Karte. Im Beispiel ergibt sich **MT-2048**. Mit **Strg+Umschalt+R** kannst du den Treffer vergrößern und vorlesen lassen.

Bei eigenen Bildern eine einzelne, waagerechte Zeile mit etwas Rand per Zeiger oder über die vier Pixelwerte einrahmen. Die Vorschau verwendet das Originalbild. Der Zeichenvergleich sucht 3 bis 64 getrennte Druckzeichen aus A bis Z, Ziffern und Bindestrichen, darunter mindestens eine Ziffer. Er funktioniert ohne installierte OCR-Sprache. Fragezeichen markieren unsichere Stellen. Auch ohne Fragezeichen können Fehler auftreten, etwa bei 0 und O. Überprüfe das Ergebnis am Original. Die App startet damit keinen Auftrag. Für Fließtext nutze **OCR-Sprachen laden** und **Text erkennen** mit einer vorhandenen Windows-Sprache.

## KI und Datenschutz

Unter **Einstellungen → Allgemein → KI und Datenschutz** gibt es zwei unabhängige Schalter. Ein Häkchen sperrt die jeweilige Gruppe. Änderungen werden direkt im aktuellen MultiTunnelDL-Profil gespeichert und gelten für den nächsten Aufruf. Weder Windows noch andere Programme müssen neu gestartet werden.

| Schalter | Voreinstellung | Was die Sperre bewirkt |
|---|---|---|
| Online-KI-Funktionen deaktivieren | Angekreuzt | Blockiert den Aufruf von Click to Do. Die optionale Verbindungsdiagnose lässt ChatGPT, Claude, Gemini, Grok, Copilot und Antigravity aus. |
| Lokale KI-Funktionen deaktivieren | Leer | Sperrt lokale Vorschläge, Textauswertung, Fragen, Titelbildvorlagen, Rechenvergleich, Bildmerkmale, Ähnlichkeitsvergleich, Freistellen, Vergrößerung auf CPU und Windows ML, Texterkennung, Kennungsvergleich sowie die lokale Sprachausgabe der App. Normale Befehls- und Dateisuche, Wiedergabe, Einzelbildanzeige und Tastaturhilfe bleiben erhalten. |

**Nur lokal arbeiten** lässt sich mit dem ersten Häkchen und einem leeren zweiten Feld. Mit beiden Häkchen sind beide Gruppen gesperrt. Die Einstellungen gelten für neue Aktionen innerhalb der App. Bereits laufende Aufgaben, manuell geöffnete Websites, heruntergeladene Programme, externe MCP-Clients, Windows-Diagnosedaten, Recall und die systemweite Copilot-Taste haben eigene Einstellungen. Die Sperre ist keine Firewall. Auch bei erteilter Erlaubnis startet die App keine Modellinstallation. Die Freigabe für Online-KI erfolgt ausschließlich in der Oberfläche. Beschädigte Richtliniendaten sperren beide Gruppen, bis sie neu gespeichert sind.

**Werkzeuge → Bild und Text · Lokal → KI-Funktionen** zeigt den Stand je Dienst. Die Vorschläge in der Aktionssuche vergleichen Wörter und Wortteile lokal mit Beispielen. Sie öffnen selbst keine Funktion. Für die Windows-Bildschirmanalyse ist zusätzlich eine Bestätigung erforderlich. Im Bildfenster kann „Fenster bei Aufnahme verbergen“ unterstützte Aufnahmen einschließlich Recall einschränken. Das kann auch bei Fernhilfe und visuellen Bedienhilfen stören. Die Einstellung gilt für das aktuelle Bildfenster und weitergereichte Bild- und Textansichten. Windows-Dateidialoge und andere Programme bleiben sichtbar. [Windows-Hinweise zum Aufnahmeschutz](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity)

### Bilder und Video

1. Wähle ein lokales Bild bis 2.073.600 Pixel und höchstens 4096 Pixel pro Seite oder ein Video und die gewünschte Zeitmarke. Bei Videos liest die App ein einzelnes Bild. Welche Formate funktionieren, hängt von den installierten Decodern ab.
2. **CPU · intern** ist der Standard für die zweifache Vergrößerung. Windows ML kann für das eingebaute ONNX-Modell wahlweise CPU oder DirectX nutzen. Nur „DirectX mit CPU-Ersatz“ wechselt bei fehlendem Gerät auf die interne Rechnung. Errechnete Details können falsch sein.
3. **Freistellen** funktioniert bei Bildern mit einem weitgehend gleichfarbigen Hintergrund. **Ähnliche Bilder** vergleicht die Farbverteilung mit bis zu 32 selbst gewählten Dateien. Ähnlichkeit beweist keine Dateigleichheit. **Text erkennen** benötigt eine verfügbare Windows-Texterkennung und eine passende Sprache.
4. Prüfe die Vorschau und speichere sie unter einem neuen PNG-Namen. Das Original wird nicht überschrieben. Live-Videoverbesserung, semantische Bildbeschreibung, Bildgenerierung und lokale Sprachmodelle sind noch offen.

## Eingaben prüfen

1. Öffne **Bedienhilfen** mit **Strg+Umschalt+K**. Für den Controller aktiviere zuerst **Controller für die Bedienung verwenden (XInput)**, wähle **Anwenden** und öffne die Bedienhilfen erneut.
2. Wähle **Eingaben prüfen …**. Die Testfläche erhält den Fokus. Klicke, tippe mit dem Finger oder Stift oder drücke die Leertaste, die Eingabetaste oder **A** am Controller. Die Meldung nennt die letzte Eingabeart und wie oft du sie im aktuellen Durchgang ausgelöst hast.
3. Ziehe das Fenster auf einen anderen Bildschirm. Die Anzeige nennt die vom Fenster gemeldeten DPI, den Prozentwert sowie die Wechsel von Monitor und Skalierung. Ein Monitorwechsel bei gleicher Skalierung erhöht nur den Monitorzähler. Die Textgröße in den Bedienhilfen bleibt davon unabhängig.
4. **Ergebnis lesen …** und **Strg+Umschalt+I** öffnen eine Momentaufnahme. Mit **F6** wechselst du zwischen Testfläche und Schaltflächen. **Zurücksetzen** beginnt einen neuen Durchgang. **Esc** oder **Schließen** beendet ihn.

MultiTunnelDL richtet die Skalierung beim Wechsel zwischen Bildschirmen nach dem jeweiligen Monitor aus. Das Hauptfenster, die Eingabeprüfung und die Anmeldefenster passen ihre Mindestgröße bei Bedarf an den verfügbaren Arbeitsbereich an. Nach dem Zurückwechseln gilt wieder die ursprüngliche Mindestgröße, sofern auf dem Bildschirm genügend Platz ist.

Die Testfläche zählt nur ihre eigenen Betätigungen. Die Zähler bleiben im Arbeitsspeicher dieses Fensters. Automatisierte Aufrufe können als **Aktivierung ohne Geräteangabe** erscheinen. Wenn Windows ein Touchpad als Maus meldet, erscheint es als Maus. Die Anzeige beschreibt die empfangene Eingabeart. Auch virtuelle Geräte können solche Ereignisse auslösen.

## Tastatur und Bedienhilfen

| Aufgabe | Eingabe |
|---|---|
| Belegungen durchsuchen | F1 |
| Aufgabe finden | Strg+K oder Strg+Umschalt+P |
| Bedienhilfen öffnen | Strg+Umschalt+K |
| Aktuelle Statusmeldung in Ruhe lesen | Strg+Umschalt+I oder Doppelklick auf die Meldung in unterstützten Dialogen |
| Textauswahl vergrößern | Strg+Umschalt+R in Dokument, Bildausgabe, Beispieltext, Treffer oder Textspur. Im Lesefenster ändern Strg+Plus, Strg+Minus und Strg+0 die Textgröße. Esc schließt den Dialog. |
| Im Download oder in **Routing erklären** suchen | **Strg+F** für das Suchfeld. **F3** oder **Strg+G** springt vor, mit **Umschalt** zurück. Im Suchfeld löscht **Esc** eine aktive Suche. **F5** aktualisiert die gespeicherten Angaben. Bei reduzierter Bewegung aktualisiert sich die Geschwindigkeitskurve nur auf Anforderung. **F1** öffnet die zugehörige Hilfe. |
| Status und Tempo vorlesen | **Strg+Umschalt+I** in den Downloaddetails, dann **Vorlesen …**, Stimme wählen und **Vorlesen** |
| Beide Textspuren durchsuchen | Strg+F im Player |
| Neuen Download vorbereiten, Datei öffnen, Torrent erstellen | Strg+N, Strg+O, Strg+Umschalt+N |
| Arbeitsbereich wechseln | F6 oder Umschalt+F6 |
| Treffer durchgehen | Strg+F, dann F3 oder Umschalt+F3. Strg+G und Strg+Umschalt+G sind weitere Möglichkeiten. |
| Einstellungen öffnen | Strg+Komma im Hauptfenster |
| Player | Leertaste, Pfeil links und rechts, Strg+M für den Miniplayer, Strg+R zum Lesen der aktuellen Textspuren. Im Player wechselt Strg+N den Titel. |

Bei schmalen Fenstern zeigt die Navigation Symbole. Über die Menütaste in der Kopfzeile blendest du die Beschriftungen wieder ein. Maus-Seitentasten navigieren in der Hauptliste und im Navigationsbereich. In den angepassten Dialogen gibt es bis 200 Prozent Textgröße, getrennte Größe für Textspuren, kräftigere Fokusmarken, kontrastreiche Systemfarben, große Touch-Ziele und reduzierte Bewegung. Der optionale XInput-Controller wirkt im aktiven App-Fenster. Links und rechts wechseln den Fokus, oben und unten bewegen die Auswahl, A betätigt, B geht zurück, X markiert, Y öffnet die Aktionssuche im Hauptfenster.

**Fehler 326 bei WAV-Dateien** kann bei fehlendem Audioausgang auftreten. Die ausdrücklich stumme Vorschau zeigt bei unterstütztem PCM- und Float-WAV den Zeitverlauf und die Textspuren. „Ton erneut versuchen“ öffnet den Audioausgang erneut. Eine bewegte Zeitmarke garantiert keine hörbare Ausgabe.

Bei den neuen Textansichten öffnet Y auf dem Controller den Lesemodus für geeignete Texte. Auf und ab bewegen den Cursor in schreibgeschützten mehrzeiligen Texten oder wechseln das Bild am Regler der Vorschau. A auf einer Zeitmarke fokussiert den vollständigen Abschnitt. Der Sprung zum Zeitpunkt erfordert eine eigene Auswahl.

### Automatisierung

| CLI | API unter `/api/v1` | MCP |
|---|---|---|
| `shortcuts [Bereich]` | `GET /shortcuts` oder `GET /shortcuts/main` | `keyboard_shortcuts` |
| `ui-map` | `GET /ui-map` | `desktop_map` |
| `ai-privacy` | `GET /ai-privacy` | `ai_privacy` |
| `ai-features` | `GET /ai-features` | `ai_features` |
| `assist "Tempo drosseln"` | `POST /assist` mit `{"query":"Tempo drosseln"}` | `action_suggest` |
| `text-analysis find QUERY TEXT` | `POST /text-analysis` mit `operation=find`, `query`, `text` | `text_find` |
| `text-analysis ask QUERY TEXT` | `POST /text-analysis` mit `operation=ask`, `query`, `text` | `text_ask` |
| `text-analysis summary TEXT` | `POST /text-analysis` mit `operation=summary`, `text` | `text_summary` |
| `text-collection JSON` | `POST /text-collection` mit `texts`, `query` und optional `question` | `text_collection` |
| `transcript-find JSON` | `POST /transcript-find` mit `format`, `text`, `query`, optional `delayMs` und `question` | `transcript_find` |
| `ocr-languages` | `GET /ocr-languages` | `ocr_languages` |
| `ocr-find -` | `POST /ocr-find` mit [Graustufen und Suchbegriff](#ocr-über-die-schnittstellen) | `ocr_find` |
| `ai-compare winml` oder `ai-compare directx` | `POST /ai-compare` mit `device` | `ai_compare` |

Diese Textabfragen erwarten den Inhalt direkt. Sie öffnen keine Dateien. Dokument- und Zeilennummern beginnen bei 1, Zeichenpositionen in UTF-16 je Text bei 0. Über die API werden die Felder als JSON-Objekt gesendet. Die Antworten enthalten Verweise auf das Original. Verwende für vertrauliche Inhalte die lokale Oberfläche. Kommandozeilen und Eingaben in fremden Assistenten können dort gespeichert werden.

Die neuen Abfragen lesen den Zustand oder geben Vorschläge zurück. Die UI-Liste enthält feste Steuerelementkennungen, erwartete Rollen und Hinweise zur Bestätigung. Vor einer Aktion immer das tatsächlich aktive Fenster, die aktuelle Auswahl, die Freigaben und den Zustand prüfen. Der Katalog enthält keine Screenshots oder aktuellen Dateiinhalte.

### Standards und Nachweisgrenzen

Diese Ausgabe orientiert sich an [WCAG 2.1](https://www.w3.org/TR/WCAG21/), [WCAG 2.2 AA](https://www.w3.org/TR/WCAG22/), [WCAG2ICT](https://www.w3.org/TR/wcag2ict-22/) für Desktopsoftware, [EN 301 549 V3.2.1, Kapitel 11](https://www.etsi.org/deliver/etsi_en/301500_301599/301549/03.02.01_60/en_301549v030201p.pdf), [Microsoft Accessibility](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-testing) und ausgewählten Praktiken des [NIST SSDF 1.1](https://csrc.nist.gov/pubs/sp/800/218/final). Schwerpunkt sind Tastatur, Kontrast, vergrößerbarer Text, alternative Eingabe, Statusmeldungen, Datenminimierung, kontrollierte Ausführung, Hashvergleich und Negativtests. Die Angaben sind Entwicklungsziele mit Teilprüfungen. Eine Konformitätserklärung, Zertifizierung oder vollständige Prüfung mit Hilfstechnologien steht aus.

## Quellen, Medien und Ereignisse · P18 bis P24

Mit **Strg+K** öffnest du die Aktionssuche. Mehrere Wörter grenzen die Liste ein. Die Pfeiltasten wechseln die Auswahl, Eingabe öffnet die markierte Funktion und Esc schließt das Fenster. Bei einer Änderung der Suche bleibt eine weiterhin passende Auswahl erhalten. Das Fenster zeigt Auftragszahlen und bei Bedarf einen lokalen Hinweis zu Konflikten oder Fehlern. Hierfür wird kein Modell installiert.

### Wenn zwei Quellen dasselbe Stück liefern

Ein öffentlicher Torrent kann eine ausdrücklich zugeordnete HTTPS-Quelle verwenden. Die Quellen bekommen zunächst verschiedene fehlende Stücke. Wenn der Datenfluss eines reservierten Stücks stockt, darf eine zweite Gegenstelle dasselbe Stück anfordern. Die Grenze liegt bei 3,5 Sekunden und sinkt auf 1,5 Sekunden, sobald kein freies Stück mehr übrig ist. Ein weiterer Datenblock setzt die Frist zurück.

Die erste vollständig geprüfte Antwort erhält das Schreibrecht. Erst wenn die Speicherung gelingt, erhöht sich der Fortschritt. Die andere Übertragung wird abgebrochen. Die Torrent-Diagnose trennt zusätzlich angeforderte Bytes, überholte Übertragungen, abgebrochene Antworten und wegen eines fehlerhaften Hashs verworfene Daten. Eine zweite Anfrage kann also Daten verbrauchen, ohne die Größe des fertigen Downloads zu erhöhen. Bei einer anderen Version oder einem falschen HTTP-Bereich wird das Stück verworfen.

**Werkzeuge → Bandbreite verteilen** verwaltet Download und Upload getrennt. Wähle den Geltungsbereich, dann das Ziel und das Limit in KiB/s. Eine Null hebt das jeweilige Limit auf. Gewichte bestimmen die Aufteilung unter aktiven Diensten. Wochenplan, Gesamtgrenze, Dienst, Route, bekannter gemeinsamer Ausgang und Einzelauftrag können die Rate weiter begrenzen. Die optionale Gewichtung seltener Torrent-Stücke ist anfangs aus. Die Grenzen erfassen die eingebundenen nativen Datenströme. Externe Programme regeln ihre eigenen Übertragungen.

### Chat und Freigaben

- **Community** bietet den öffentlichen Verbund und einen lokalen Raum. Wähle den gewünschten öffentlichen Startraum. Die Auswahl bleibt nach dem Neustart bestehen. Die Zustellung muss separat eingeschaltet werden.
- **Netzräume** behalten beim Wechsel jeweils ihren eigenen Entwurf. Prüfe die Auswahl unter **Sendeziele**, bevor du eine Nachricht an mehrere Räume schickst.
- Private Matrix-Räume werden nur nach Bestätigung an einen installierten Client übergeben. Die öffentliche Brücke lehnt verschlüsselte Räume und unklare Freigaben bei der Startprüfung ab. Die Übergabe an eine App liefert keinen Nachweis über Zustellung oder Ende-zu-Ende-Verschlüsselung.

### Texte, Wiedergabe und Übergabe

Wähle in der Bibliothek eine fertige Datei und öffne das Medienfenster. **Passende Textspuren suchen** vergleicht bis zu 256 abgeschlossene Textaufträge des passenden Typs. Für Serien helfen Jahr, Staffel, Folge, Sprache und SDH. Bei Musik lassen sich Interpret, Titel, Album, Version und Dauer abgleichen. Die Dauer darf zwei Sekunden abweichen. LRC-Kopfdaten und eigene Tags wie `providerhash=…`, `seconds=180` und `version=live` ergänzen die Dateinamen. Überprüfe die Vorschau, bevor du eine Spur verknüpfst. Die Zuordnung löst keine Veröffentlichung aus.

**Player und Textspuren** öffnet die lokale Liste mit Albumfilter und veränderbarer Reihenfolge. Leertaste startet oder pausiert, links und rechts springen fünf Sekunden, Strg+N wechselt zum nächsten Eintrag und Strg+M schaltet den Miniplayer um. Ein markierter Eintrag startet keine Wiedergabe. Die Position wird beim Wechsel oder Schließen nach tatsächlicher Wiedergabe gespeichert. Unterstützte Formate sind vom Windows-Medientreiber abhängig. Bei einem Fehler kannst du den Standardplayer oder für Untertitel VLC öffnen.

**Textprobe** spielt nur die Zeitmarken ab. Die Vorschau unterstützt SRT, WebVTT und LRC bis 2 MiB, UTF-8, UTF-16 oder Latin1, eine zusätzliche lokale Spur und bis zu zehn Minuten Zeitkorrektur in beide Richtungen. Ein positiver Wert verzögert die Anzeige. Die zweite Sprache gilt für die aktuelle Ansicht.

Eigene HTTPS-Vorlagen unterstützen die Platzhalter {title}, {artist}, {album}, {version}, {seconds}, {year}, {season}, {episode}, {language}, {sdh} und {hash} im Pfad oder in der Abfrage. Beim Öffnen im Standardbrowser werden die eingesetzten Werte an die gewählte Seite übergeben. Die Browserroute liegt außerhalb der App.

**Für Apple exportieren** kopiert eine ausgewählte Musik-, Hörbuch-, Film-, Serien-, EPUB- oder PDF-Datei in einen vorhandenen Ordner. Das Programm prüft die Kopie per SHA-256 und lässt vorhandene Zielnamen unangetastet. Import und Synchronisierung folgen in der jeweiligen Apple-App.

### Ereignisse und Medienverwaltung

Unter **Werkzeuge → Ereignisse und Benachrichtigungen** wählst du Ereignisarten und trägst bei Bedarf eine tägliche Ruhezeit in Ortszeit ein. Beide Felder leer schalten sie aus. Das Profil speichert bis zu 1.024 Auftragsereignisse. Während der Ruhezeit bleiben die Einträge im Verlauf. Die Tray-Hinweise aktivierst du separat unter **Einstellungen → Allgemein**. Der Verlauf öffnet den gewählten Auftrag oder dessen lokalen Zielordner und bietet bei Fehlern nach Bestätigung eine Wiederholung an.

Das optionale Mailkonto verwendet einen fest gewählten geschützten TCP-Weg, implizites TLS auf Port 465 und AUTH PLAIN innerhalb dieser TLS-Verbindung. Der Einzelversand an das eigene Postfach erfordert eine Bestätigung pro Ereignis. Der Text enthält Ereignisart, Zeitpunkt und Nummer. Eine positive SMTP-Antwort bestätigt die Annahme durch den Server. Bei unklarem Ausgang bleibt ein doppelter Versand gesperrt. Es werden keine automatischen Nachrichten verschickt.

Unter **Werkzeuge → Medienverwaltung und Indexer** erscheinen native Aufträge für Serien, Filme und Musik. Mit beiden Stammordnern zusammen lässt sich die Pfadzuordnung für diese Ansicht prüfen. **Importdatei prüfen** vergleicht die ausgewählte bereits vorhandene Zielkopie mit der Quelle. Der Beleg speichert den Vergleich, beim erneuten Anzeigen werden Dateigröße und Änderungszeit kontrolliert. Für eine neue Inhaltsprüfung die Datei noch einmal auswählen. Die App löscht keine Quelldatei. Ein separater Abruf prüft nach Bestätigung die Produktversion von Sonarr oder Radarr oder die angebotenen Sucharten und Kategorien von Newznab und Torznab.

### Automatisierung und lokale Schnittstellen

Die Lesewege lassen sich auch über CLI, lokale API und MCP verwenden. Für die API gelten die vorhandenen Zugriffsrechte. Ein Anzeigen der Aktionsliste führt keine der angebotenen Aktionen aus.

| Bereich | CLI | Lokale API unter `/api/v1/` | MCP-Beispiel |
| --- | --- | --- | --- |
| Quellen und Stücke | `torrent-diagnostics ID` | siehe Torrent-Diagnose | `torrent_https` für die Zuordnung |
| Bandbreite | `bandwidth`, `bandwidth targets` | `GET bandwidth`, `GET bandwidth/targets` | `bandwidth_set` mit aktueller Revision |
| Räume | `community`, `community home ID` | `GET community`, `POST community/home` | `community_home` |
| Textsuche | `media-match ID [JSON]` | `POST media/match/ID` | `media_match` |
| Zeit und Wiedergabe | `media-queue`, `media-frame JSON`, `media-resume ID [MS]` | `GET media/queue`, `POST media/frame`, `GET` oder `PUT media/resume/ID` | `media_frame`, `media_resume` |
| Geprüfte Kopie | `media-export ID ZIELORDNER confirm` | `POST media/export/ID` | `media_export` |
| Ereignisse | `notices`, `notices subscribed`, `notices set JSON` | `GET` oder `PUT notices` | `notices`, `notice_preferences` |
| Mailstatus | `notices mail` | `GET notices/mail` | `notice_mail` |
| Medienabgleich | `media-bridge sonarr`, `media-bridge radarr`, `media-bridge lidarr` | `POST media/bridge` | `media_bridge` |
| Aktion suchen | `actions Raeume` | `GET actions/Raeume` | `action_search` |

Die Textsuche akzeptiert beispielsweise `{"language":"de","season":2,"episode":4,"hearingImpaired":true}`. Die Zeitvorschau verwendet etwa `{"id":"AUFTRAG","kind":"lyrics","positionMs":12000,"delayMs":100,"charset":"utf-8"}`. Für den Mailversand gelangen keine SMTP-Zugangsdaten in die Kommandozeile. Das Konto wird im Desktop eingerichtet.

## Einstieg

**Funktionen** zeigt Aufgaben und die passenden Schaltflächen. Über das Suchfeld findest du zum Beispiel „Video“, „WinMX“, „Metalink“ oder „M3U“. Mit der Eingabetaste gelangst du zur Liste. Ein Doppelklick öffnet die erste Aktion.

**Videohelfer einrichten**. Öffne unter **Funktionen** einen der drei Helfer. Wähle **Alle gefundenen auswählen**, prüfe die Pfade und klicke auf **Auswahl speichern**. Du kannst auch eine einzelne Datei mit **Wählen …** angeben. Die App erkennt lokale WinGet-Installationen und startet beim Suchen keine Datei. Übernimm nur Programme, deren Herkunft du vertraust. Die Suche prüft keine digitale Signatur.

- yt-dlp ermittelt Videoquellen. Deno unterstützt dabei die Verarbeitung von JavaScript. Die Übernahme von YouTube-Links bleibt unter **Einstellungen → Plugins** separat schaltbar.
- FFmpeg fügt getrennte Bild- und Tonspuren zusammen. Setze bei Bedarf das Häkchen für HLS und DASH. Ohne Häkchen bleibt deren bisheriger Pfad erhalten.
- **Browser einrichten** öffnet die Einstellungen für die Browserübergabe.

**Senderlisten ansehen**. Verwende **Funktionen → Streaming und Ton → Senderliste öffnen …** oder **Neue Aufgabe → Senderliste …**. Öffne eine lokale M3U- oder M3U8-Datei oder füge den Text direkt ein. Eine Internetadresse allein lädt keine Liste. Für relative Verweise kannst du die ursprüngliche Listenadresse ergänzen. Für deine eigene Tuner-Liste wähle **Eigene Heimnetzliste**. Eine eingetragene öffentliche Listenadresse schließt Heimnetz-Ziele aus.

Die Vorschau lädt weder Sender noch Logos oder Programmdaten. HLS zeigt ein Programm mit der Zahl der Varianten oder Segmente. Die Liste lässt sich nach Name, Gruppe, Land, Sprache und Quelle durchsuchen. Jede Eingabe darf bis zu 512 KiB UTF-8 umfassen. Die Ansicht startet keine Aufnahme.

Die eigene Chromium-Erweiterung liegt im Ordner `browser` neben der Anleitung. Im Popup zeigt **Diese Seite** Links und optional bis zu 35 bereits geladene HTTPS-Bilder ab 240 × 180 Pixeln. **Downloads** zeigt bis zu 150 zuletzt aus dem Browser übergebene Aufträge mit Suche, Fortschritt und Statusfiltern. „Fertige ausblenden“ gilt für die aktuelle Popup-Ansicht. Die automatische Übergabe kann für den aktuellen Host bis zum Sitzungsende pausieren. Die Erweiterung berücksichtigt bekannte Ursprungs-, Verweis- und Zielhosts. Manuelles Übergeben bleibt möglich. Die vorhandene Browserdatei bleibt beim Browser.

Für die Übergabe muss der eigene Native-Messaging-Host für den Browser registriert und die MultiTunnelDL-Erweiterung geladen sein. Die fremde Erweiterung aus dem Screenshot bleibt eigenständig. Der Zeitstempel in „Funktionen“ zeigt den letzten Kontakt mit dem Erweiterungsfenster in der laufenden Instanz. Für diesen Build wurden keine Browser registriert und keine Systemeinstellungen geändert.

## Quellen und Einstellungen übernehmen

**Funktionen → Quellenlisten** liest beim Öffnen die Datei `Quellen-v1.json` im lokalen Datenordner von MultiTunnelDL. Du musst keinen HTML-Bericht laden. Die Daten bleiben bei diesem Benutzer. Wenn du das Windows-ZIP auf einen anderen Rechner kopierst, sind diese lokalen Adressen dort nicht enthalten.

1. Wähle eine Quellenart und kreuze oben einen oder mehrere Stände an. In der letzten Spalte und im Hinweistext stehen die Herkunft und die vorhandenen Prüfsummen. „Erststand“ bezeichnet die erste erfasste Fassung. Eine Sicherung kann dieselben Ziele enthalten.
2. Prüfe unten **Gemeinsam** oder **Nur in einer Liste**. Die erste Ansicht zeigt die Schnittmenge aller markierten Listen. Die zweite zeigt Adressen, die nur in einem der markierten Stände vorkommen. Bei einem Filterwechsel bleiben Häkchen für ausgeblendete Einträge erhalten. Ein Wechsel der Listen oder der Quellenart leert die Auswahl.
3. Wähle die gewünschten Einträge. **Sichtbare markieren** beachtet bei verwendbaren Listen die jeweilige Obergrenze. Prüfe die Anzahl vor dem Bestätigen. Das Bestätigen speichert die Auswahl im jeweiligen Modul. Bei einer Auswahl aus einem Einstellungsdialog füllt es zunächst nur das Formular aus.

| Quellenart | Wirkung nach Bestätigung | Grenze |
| --- | --- | --- |
| eD2k-Server, Kad-Kontakte | Ersetzt die jeweilige Vorgabe. Unter Einstellungen → eD2k auch direkt ins Formular einsetzbar. | Je 16 |
| Tracker | Merkt gültige Tracker in der manuellen Bibliothek als ungeprüft vor. | 3.000 pro Auswahl, 4.096 Bibliothekseinträge insgesamt |
| Trackerlisten | Fügt HTTPS-Textlisten ohne automatischen Abruf hinzu. Vorhandene Vorgaben bleiben erhalten. | Insgesamt 16 Listen |
| Mainline DHT | Ergänzt die Startkontakte für DHT-fähige öffentliche Torrents auf geeigneten App-Routen. Das gilt auch für die zweite Route und Seeding. | 32 |
| Azureus DHT | Füllt das Knotenfeld im eigenen Azureus-Dialog vor. | 1 |
| WinMX · Peer Cache | Hinterlegt Namen für den manuellen Abruf eines einzelnen Caches. | 64 |
| Ares DHT | Speichert ausgewählte UDP-Kontakte für Knotensuche und Datei-Abfragen. | 200 |
| Ares-Supernode | Speichert den gewählten Knoten und behält den aktuellen Aktivierungszustand bei. | 1 |
| Plugin-URLs, Quelle, eingestellter Host | Aus geeigneten HTTPS-Adressen entstehen Regeln für parallele Aufträge je Domain samt Unterdomains. Eigene Regeln bleiben bestehen. Änderungen unter Einstellungen → Downloads. | 128 Adressen pro Auswahl, Limit von 1 bis 32 |

Beim Laden und Vergleichen erfolgt kein Verbindungsaufbau. Ein gespeichertes Ziel kann bei der nächsten Nutzung des jeweiligen Protokolls kontaktiert werden. Erreichbarkeit, Betreiber und Vertrauenswürdigkeit wurden nicht online geprüft. Bei den DHT-Arten entfernt **DHT-Vorgabe entfernen** die zusätzliche Vorgabe. Reine Dateiports ohne bestätigte Protokollrolle lassen sich nur vergleichen und kopieren. Ares-DHT und WinMX-Peer-Caches haben eigene Auswahlfenster. Dasselbe gilt für unvollständige Verweise. Eine Zeichenfolge aus einem Modul verrät noch nicht, welche Funktion sie verwendet.

**App-Vorlagen** findest du in den Einstellungen bei Allgemein, Downloads (einschließlich Bandbreite und Dateikonflikte), HTTP, Torrent und NZB sowie beim Bearbeiten eines Usenet-Servers. Wähle pro Feld eine Vorlage, prüfe den Wert und drücke erst danach **Speichern**. Ein Beispiel ist die Vorgabe mit vier Verbindungen aus dem auskommentierten NZBGet-Beispiel für Server 2. Diese Vorlage ersetzt weder Anmeldedaten noch Server, Port oder Route. Das Seeding-Verhältnis legt ein Ziel fest. Zum Seeden braucht es weiterhin eine eigene Freigabe.

**Einstellungen → HTTP** enthält eine gesonderte, standardmäßig ausgeschaltete Zertifikatsausnahme. Trage nur gezielt eine genaue HTTPS-Adresse mit optionalem Port ein. Die Ausnahme erlaubt bei einfachen Dateiabrufen auch eine nicht vertrauenswürdige Zertifikatskette oder einen abweichenden Hostnamen. Dadurch kann ein Dritter eine andere Datei unterschieben. Verwende sie nur, wenn du die Datei unabhängig prüfen kannst. Konten, Header mit Sitzungsdaten, Weiterleitungen, Plugins, Medien, Usenet und VPN-Verbindungen fallen nicht unter diese Freigabe. Die Ausnahme verändert keine Windows-Zertifikate.

**CLI und KI.** `app-presets NZBGet` zeigt wählbare Werte. `source-lists` listet Stände und Kennungen. `source-lists ID1 ID2` liefert die Vergleichszahlen ohne Adressen. Die MCP-Werkzeuge heißen `app_presets` und `source_lists`. Die lokale API bietet `GET /api/v1/app-presets?q=NZBGet`. Für einzelne Quelldateien liefert `local-source-preview DATEI` die Prüfsumme und Importzahlen. Nur die ausdrückliche CLI-Option `--addresses` dieses Befehls zeigt auch Adressen an.

## Lokale Benutzer und Passwort

**Einstellungen → Allgemein → Lokale Benutzer …** öffnet die Benutzerverwaltung. Das Standardprofil behält seinen bisherigen Speicherort. Beim ersten normalen Start wird dafür eine Kennung im Windows-geschützten Katalog `benutzer-v1.bin` angelegt. Für weitere Benutzer erscheint beim nächsten normalen Start eine Auswahl. Beende die App vor dem Wechsel vollständig. Alle Benutzer im selben MultiTunnelDL-Datenordner teilen eine Instanzsperre.

| Bedienung | Ergebnis |
| --- | --- |
| Anzeigenamen eingeben und **Benutzer hinzufügen** wählen | Ein neuer leerer Arbeitsbereich mit eigenen Aufträgen, Konten, Einstellungen, Quellen und Downloadziel. Die Daten bleiben an dieses Windows-Konto gebunden. |
| **Mit Passwort hinzufügen …** | Neuer Arbeitsbereich mit Passwort von 12 bis 256 Zeichen. Nur über den Desktop zugänglich. Für das vorhandene Standardprofil gibt es keine nachträgliche Umstellung. |
| **Aktiven umbenennen** | Die Benutzerkennung und der Datenordner bleiben bestehen. |
| **Passwort ändern …** | Im geöffneten Passwortprofil das alte Passwort und zweimal das neue eingeben. Der Datenschlüssel bleibt erhalten. Ein bisheriger Wiederherstellungscode verfällt. |
| **Wiederherstellungscode …** | Im geöffneten Passwortprofil nach Eingabe des Passworts einen einmal angezeigten Code ausstellen. Getrennt aufbewahren. Jeder neue Code ersetzt seinen Vorgänger. |
| **Mit Code zurücksetzen …** | Beim Anmelden im selben Windows-Konto den letzten Code und zweimal das neue Passwort eingeben. Den neuen Code sofort sichern. Anschließend mit dem neuen Passwort anmelden. |
| **Inaktivität und Anmeldung …** | [Aktion und Frist](#inaktivität-und-anmeldung) pro Profil einstellen. Änderungen gelten nach dem Speichern. Die Voreinstellung ist **Aus**. |

Bei automatischem Beenden stoppen auch Übertragungen. Ungespeicherte Eingaben können verloren gehen. Die App versucht, geöffnete Dialoge und den integrierten Browser zu schließen. Ein blockierter Dialog kann das Ende verzögern. Wer die Sitzung manuell beenden möchte, schließt MultiTunnelDL vollständig.

**Wichtig für den Datenzugriff**  
Ohne Passwort und gültigen Code ist der Zugang zu einem Passwortprofil verloren. Die Wiederherstellung benötigt den lokalen Benutzerkatalog und die Windows-Benutzerumgebung. Der Code ersetzt keine Datensicherung. Er gilt einmal für den aktuellen Katalog. Ältere Sicherungskopien unterliegen dem Stand zum Sicherungszeitpunkt.

Neue Passwortprofile verwenden **Argon2id 1.3** mit 64 MiB Arbeitsspeicher, drei Durchläufen, einem parallelen Pfad und 16 zufälligen Salzbytes. Die Windows-x64-Ausgabe enthält [libsodium 1.0.22](https://www.nuget.org/packages/libsodium/1.0.22). Beim ersten Zugriff prüft die App die mitgelieferten nativen Dateien. Fehlt eine davon oder weicht die Prüfsumme ab, bricht sie den Vorgang ab.

Ältere Profile mit PBKDF2-HMAC-SHA256 und einer Million Durchläufen lassen sich weiterhin öffnen. **Dieses Profil nach Anmeldung auf Argon2id umstellen** ist freiwillig. Beim reinen Umstieg bleiben das Passwort, ein bestehender Wiederherstellungscode und der zufällige 256-Bit-Datenschlüssel erhalten. Auch ein Passwortwechsel oder das Zurücksetzen verwendet Argon2id, dabei verfällt der bisherige Code. Vor einem Versionswechsel den Benutzerkatalog und die zugehörigen Daten zusammen sichern. Ältere Ausgaben können den aktualisierten Katalog ablehnen.

AES-GCM bindet geschützte App-Daten an Profil und Verwendungszweck. Der Schutz umfasst unter anderem App-Zustand, Zustelljournal und geschützte Zwischendaten. **Downloads, separat gespeicherte Quelldateien, Plugin-Verzeichnisse und Exporte** bleiben außerhalb dieses Schutzes.

### Externe FIDO2-Schlüssel

1. Im aktiven Passwortprofil **Einstellungen → Allgemein → Lokale Benutzer … → FIDO2-Schlüssel …** öffnen. Das Standardprofil bleibt unverändert.
2. Einen externen Schlüssel mit ES256, Benutzerprüfung und [WebAuthn-PRF](https://www.w3.org/TR/webauthn-3/#prf-extension) verwenden. Die App setzt die Windows-WebAuthn-Schnittstelle ab Version 6 voraus. PIN oder Biometrie nur im Systemdialog bestätigen. Mehrere Bestätigungen während der Einrichtung sind vorgesehen. Erst nach zwei signierten Antworten mit passendem Schlüsselmaterial wird die neue Bindung gespeichert.
3. Möglichst einen zweiten unabhängigen Ersatzschlüssel registrieren. Pro Profil sind bis zu vier Schlüssel möglich. Nach Änderungen an der Schlüsselliste **einen neuen Wiederherstellungscode ausstellen** und getrennt verwahren.

**Bei Verlust aller registrierten Schlüssel bleibt das Profil gesperrt, auch mit Wiederherstellungscode.** Der Code ersetzt bei eingeschaltetem FIDO2 nur das Passwort. Zum Entfernen der Bindung ist ebenfalls ein noch verwendbarer registrierter Schlüssel erforderlich. Die automatische Anmeldung per Windows Hello ist kein Bestandteil dieser Funktion. Die Offline-Abnahme verwendete simulierte Schlüssel. Die Kombination mit einem echten Gerät ist noch ungeprüft.

### Dateien vor der Freigabe prüfen

Eine abgeschlossene lokale Einzeldatei auswählen und **Datei prüfen …** öffnen. **Prüfsumme und Signatur** berechnet SHA-256, vergleicht eine vorhandene Vorgabe und zeigt den Windows-Signaturstatus separat. Die Signaturprüfung benutzt [WinTrust mit lokalem Cache](https://learn.microsoft.com/en-us/windows/win32/api/wintrust/ns-wintrust-wintrust_data). Eine fehlende Vergleichsvorgabe bedeutet, dass der Abgleich offen ist.

- **Defender anfordern …** verlangt eine eigene Bestätigung. Welche Daten der Scanner übermittelt, hängt von seinen Einstellungen ab. Abbrechen beendet das Warten in der App.
- **API-Zugang …** verwaltet einen persönlichen VirusTotal-Schlüssel. **VirusTotal-Bericht …** zeigt vor einer Abfrage den Hash und den App-VPN-Weg an. Nur nach Zustimmung erhält der [Berichtsdienst](https://docs.virustotal.com/reference/file-info) den SHA-256 und den API-Schlüssel. Ein Hash kann die Datei identifizieren. Die App lädt keine Datei hoch. Sie speichert Berichte sechs Stunden und unbekannte Hashes 30 Minuten. Nach Überlastung wartet sie zusätzlich gemäß Retry-After.
- **Im ganzen Profil vor Weitergabe bei fehlendem oder veraltetem Befund nachfragen** ist optional. Bekannte Sperrbefunde verhindern neue Freigaben auf den angeschlossenen Pfaden. Dazu zählen die Netzplätze, die Listen für eD2k und Gnutella, OpenNap und der Start des Seedings für BitTorrent und I2P. Für Archive zählen die zugeordneten Quelldateien und die entpackten Ergebnisse. Bereits laufende Freigaben und Kopien auf fremden Rechnern werden dadurch nicht zurückgerufen.

### eD2k, Kad und Netzfunktionen

**Einstellungen → eD2k** trennt Serversuche, Kad-Suche, Dateiabruf, Quellensuche für einen Download und die Erlaubnis zum Empfang. Der Hauptschalter bleibt übergeordnet. Suche und Empfang können den Downloadweg übernehmen oder separat App-VPN beziehungsweise gefiltertes Windows-VPN verlangen. Eine fehlende geschützte Route bleibt ein Hindernis. Das Speichern startet keinen Empfang.

**Serverliste über VPN laden** und **Kad-Liste über VPN laden** lassen sich einzeln benutzen. Eine reine Serverliste benötigt kein Kad-UDP. Ergänzungen bevorzugen die vorhandene Auswahl und zeigen doppelte, ungültige und überzählige Einträge. Pro Liste sind 16 öffentliche IPv4-Kontakte mit Port möglich. Erst Speichern übernimmt die Änderung. Zum Ersetzen zuerst die betreffenden Zeilen im Editor entfernen.

In **Alle Netze … → Netzfunktionen …** erscheinen die Fähigkeiten des ausgewählten Netzes. Ein lokaler Hash, eine Antwort bei der Suche, eine versandte Quellenmeldung und eine Bestätigung durch eine Gegenstelle haben jeweils eigene Bedeutungen. Eine Berechtigung startet keine Freigabe. Der angezeigte Peer-Eingang gilt für den laufenden Dienst. Ein LowID-Rückruf belegt keinen direkt erreichbaren Port.

| CLI | MCP | Zweck |
| --- | --- | --- |
| `local-security` | `local_security` | Schutzverfahren ohne Benutzerdaten oder Geräteabfrage |
| `file-reviews` | `file_reviews` | Summen der Dateiprüfungen |
| `ed2k-roles` | `ed2k_roles` | Getrennte Berechtigungen und VPN-Wege |
| `peer-ingress` | `peer_ingress` | Aktuelle Eingangsbelege ohne neue Verbindungsprobe |
| `network-actions` | `network_actions` | Unterstützte Funktionen und gespeicherte Voraussetzungen je Netz |

Nur die folgenden Schritte fordern externe Listen an. `ed2k-bootstrap tcp` und `ed2k-bootstrap kad` zeigen eine Vorschau. Der optionale Zusatz `apply` ergänzt die jeweilige Liste. `--host-vpn` gilt dabei für den Abruf. Die Aktivierung des Dienstes und seine gespeicherten Routen bleiben unverändert. MCP bietet die Vorschau als `ed2k_bootstrap_preview` an.

**Steuerung**  
`local-users`, `GET /api/v1/local-users` und `local_users` zeigen Kennungen und den aktiven Bereich. Bei Benutzerprofilen ohne Passwort steht `--local-user <id>` als erstes Argument vor dem Befehl oder vor `mcp`. Jede lokale API für einen zusätzlichen Benutzer erwartet die Tokendatei direkt im eigenen Benutzerordner. Bei Passwortprofilen sind CLI, API und MCP gesperrt. Browserübergabe und Autostart sind dem Standardprofil vorbehalten.

## NZB-Feeds und Zeitfenster

1. Öffne **Einstellungen → NZB → NZB-Feeds → NZB-Feed hinzufügen**. Wähle einen gespeicherten Newznab-Indexer oder gib eine öffentliche HTTPS-Feedadresse ein. Der Feed akzeptiert NZB-Links vom selben Host und Port. Eine Vorschau kann den Anbieter kontaktieren.
2. Gib Suchbegriffe und bei Bedarf Ausschlüsse ein. Alle Suchwörter müssen im Titel enthalten sein. Ein einziges ausgeschlossenes Wort genügt zum Überspringen. Die Suche ignoriert Groß- und Kleinschreibung. Ein eigener Kategoriename hat Vorrang. Alternativ ist die Kategorie aus dem Feed wählbar.
3. Zum Ausprobieren **Neue Aufträge pausiert einreihen** wählen. Jede Regel startet deaktiviert. Zum automatischen Abruf die Regel ausdrücklich aktivieren und speichern. Standardmäßig bildet der erste Abruf nur die Vergleichsliste. Bei einer neuen Quelle oder geänderten Suchfiltern beginnt dieser Vergleich erneut.
4. Prüfe im Feedstatus den letzten Abruf, die Treffer und die eingereihten Aufträge. Bei einem geänderten Haupttunnel die Verbindung prüfen und die Regel neu speichern. Stoppen einer Regel lässt bereits eingereihte Aufträge bestehen.

Bis zu 32 Regeln sind möglich. Jede Regel prüft alle 5 bis 1.440 Minuten bis zu 500 Ergebnisse, standardmäßig alle 15 Minuten. Ein Durchlauf übernimmt höchstens 24 neue Treffer. Pro Regel bleiben bis zu 2.048 Linkprüfsummen für die Erkennung bekannter Einträge gespeichert. Eine vom Anbieter mitgeteilte Wartezeit wird berücksichtigt. Der Abruf ist an die geschützte Verbindung des Usenet-Hauptservers gebunden.

**Einstellungen → Automatisierung → Wochenplan** enthält die Vorlage **NZBGet · täglich 20–08 Uhr**. Sie setzt sieben Nachtfenster und markiert das Pausieren aktiver Transfers. Erst **Wochenplan speichern** ersetzt den bisherigen Plan. Die Zeitfenster betreffen alle automatischen Downloads. [NZBGet-Konfigurationsbeispiele](https://github.com/nzbgetcom/nzbget/blob/develop/nzbget.conf#L627-L680)

Über die CLI stehen `nzb-feeds`, `nzb-feeds templates` und `nzb-feeds stop <id>` bereit. Im MCP heißen sie `nzb_feed_status`, `nzb_feed_templates` und `nzb_feed_stop`. Regeländerungen, Suchwörter und Adressen bleiben im Desktop.

## Dateien einmal zur Freigabe zulassen

Öffne an einem vollständig geprüften Auftrag **Alle Netze → Einmalfreigaben …**. Wähle ein Ziel und bestätige mit **Einmal erlauben …**. Die Erlaubnis gilt für genau diesen Auftrag und ein Netz. Führe sie innerhalb von 15 Minuten aus. Dabei werden die Dateien erneut geprüft. Teile nur Inhalte, die du weitergeben darfst.

* eD2k und Gnutella tragen die Dateien bei der Ausführung in ihre Freigabeliste ein. Eine optionale Übergabe über den Neustart hinaus speichert die Zustimmung bis zu ihrem Ablauf. Ein Hintergrunddienst wird dadurch nicht automatisch gestartet.
* OpenNap benötigt den eigenen laufenden Server. Die Freigabe ist an diese Sitzung gebunden und kann beim Ausführen sofort sichtbar werden.
* **Upload → Freigaben verwalten …** zeigt offene Zustimmungen und ausgeführte Freigaben. Nach Ausführung bleibt die Freigabe bis zum Widerruf bestehen. Der Widerruf lässt frühere unabhängige Einträge und lokale Dateien bestehen. Bereits übertragene Daten lassen sich nicht zurückholen.

`content-grants` listet die Einträge. `content-grants run <id>` kann Dateien anbieten, `content-grants revoke <id>` widerruft die betreffende Freigabe. MCP bietet `content_grants`, `content_grant_run` und `content_grant_revoke`. CLI und MCP brauchen für die Freigabe einen geöffneten Desktop mit zuvor bestätigter Erlaubnis. Ein separater API-Prozess benötigt die ausdrücklich gespeicherte Übergabe. Die lokale API nutzt `GET /api/v1/content-grants` sowie `POST /api/v1/content-grants/run` oder `/revoke` mit der Kennung im Feld `id`.

## WinMX und Ares direkt verwenden

* **WinMX → Peer-Caches …** öffnet die gespeicherten Vorgaben. Wähle einen Cache und einen TCP-Port von 7950 bis 7952. Erst **Einzeln abrufen** kontaktiert den Cache. Wähle anschließend den gewünschten Primärknoten aus und übernimm ihn ins WPN-Formular. [Beschreibung des Peer-Cache-Protokolls](https://github.com/M0Rf30/wpnp/blob/2f616857939943d2b3b736c90198ba62943ab3d3/docs/spec/02-peer-cache.md#L66-L107)
* **Ares → DHT-Kontakte …** erlaubt eine einzelne Abfrage eines UDP-Kontakts. Verwende die lokalen Quellenlisten oder eine passende `DHTnodes.dat`. Mainline- und Kad-Kontakte haben eigene Formate. Über **DHT-Quellen …** im Ares-Dateilinkfenster sendet die Abfrage den SHA-1 der Datei an den ausgewählten Kontakt. Übernimm anschließend gezielt eine TCP-Quelle in den Link. Die Quellenangabe allein bestätigt den Dateiinhalt nicht. [Ares-DHT-Implementierung](https://github.com/CWBudde/AresGalaxy/blob/b6136fd50c80f73be3115b315bb15bbbf9d1b528/DHT/thread_dht.pas#L2440-L2569)

| Dienst | Gespeicherte Kennungen | Einzelabruf über eine geeignete geschützte Route |
| --- | --- | --- |
| WinMX | `winmx wpn caches` | `winmx wpn cache <id> <port>` |
| Ares | `ares dht list` | `ares dht bootstrap <id>` oder `ares dht sources <id> <sha1>` |

In der CLI gibt `--addresses` beim Einzelabruf die Zieladressen aus. Die MCP-Werkzeuge `winmx_cache_list`, `winmx_cache_read`, `ares_dht_list`, `ares_dht_bootstrap` und `ares_dht_sources` beschränken sich auf Kennungen oder Zähler. Die Einzelabrufe sind echte Netzwerkaktionen, auch bei eingeschränkter Ausgabe.


Die technischen Referenzinformationen sind im Anhang dokumentiert.

## Netzfunktionen, Export und Freigabe

Unter **Werkzeuge → Netzfunktionen und Berechtigungen** stellst du für jedes der elf Netze ein, welche unterstützten Aktionen MultiTunnelDL ausführen darf. Das gilt auch für neue Anforderungen aus der CLI, der lokalen API und MCP. Die aktuelle Erreichbarkeit bleibt unbekannt, wenn kein aktueller Beleg vorliegt. Ein Häkchen startet keinen Dienst. Eine laufende Freigabe beendest du im betreffenden Auftrag.

Öffne im Kontextmenü eines Downloads **Alle Netze**. In der Bibliothek findest du dieselbe Ansicht für fertige Dateien.

- **HTTPS-Quelle** erscheint bei einem noch offenen Torrent. Pausiere ihn und wähle einen passenden HTTPS-Auftrag mit bekanntem Namen und gleicher Länge. Die Datei muss ohne Anmeldung, URL-Parameter und Umleitungen erreichbar sein. Beim nächsten Start lädt MultiTunnelDL über die Hauptroute getrennte Stücke von den Peers und der Direktquelle. Der HTTPS-Server muss den angeforderten Bereich mit HTTP 206 und einer stabilen, starken ETag-Kennung liefern. Jedes Stück wird gegen die Torrent-Metadaten geprüft. Stücke über mehrere Dateien bleiben beim Schwarm.
- **Lokale Teile** nutzt nach deiner Auswahl bereits vorhandene Bytes eines anderen Downloads. Pausiere das Ziel und wähle die Quelle aus. Eine unfertige Quelle muss ebenfalls pausiert sein. Der öffentliche Einzeldatei-Torrent prüft Stücke einzeln. eD2k prüft einen fortlaufenden Anfang anhand eines gültigen Teilhashsatzes. Gnutella benötigt einen THEX-Baum mit einer bereits bekannten Wurzel. Die zusätzliche Datei bleibt unverändert. Fehlen Belege oder ändert sich die Zuordnung, verwendet der Auftrag seine regulären Quellen.
- Eine einzelne dekodierte yEnc-Datei kann auch mit einem überprüften Zwischenstand dienen. Spätere Segmente hinter einer Lücke bleiben unberücksichtigt. Archive und verschlüsselte Pakete eignen sich dafür nicht. Bei OpenNap und WinMX muss ein passender Verlaufsbeleg vorliegen. Vor der Verwendung wird die Datei erneut mit SHA-256 geprüft.
- **Export ▾** erstellt für fertige Dateien und gespeicherte Pakete lokale Hilfsdateien unter `Freigaben/<ID>`. Du kannst alle verfügbaren Formate oder ein einzelnes Format wählen. Ein Manifest und Prüfsummen beschreiben die Auswahl. Bestehende öffentliche Torrent-Metadaten oder vollständige native NZB-Belege lassen sich je nach Auftrag bereinigt exportieren. Bei fehlenden Belegen zeigt die App den Grund. Eine exportierte Datei ist noch keine Veröffentlichung.
- **Reparaturdateien (PAR2)** lassen sich pro Profil und für einzelne Aufträge einstellen. Die Vorgabe beträgt fünf Prozent. Die Vorschau schätzt Platzbedarf und Zeit. Die Erstellung unterstützt Einzeldateien und flache Pakete mit bis zu 1.024 nicht leeren Dateien. Sie ist auf 64 Wiederherstellungsblöcke und 96 MiB begrenzt. Der Probelauf vergleicht das Ergebnis per SHA-256.
- **Usenet-Posting offline simulieren** prüft einen Entwurf mit fiktivem Konto für `alt.test`. Die Grenze beträgt 32 Dateien, 32 MiB und 2.048 Segmente. Der Testindex entsteht im Arbeitsspeicher. Ein eigener Lesevorgang prüft die dekodierten Bytes. Es werden keine echten Artikel gesendet.

### Wer darf Dateien weitergeben?

**Einstellungen → Freigaben** speichert Regeln pro Profil für eine konkrete Herkunft, Kategorie und ein Ziel. **Nachfragen** ist die Vorgabe. **Privat** blockiert neue Freigaben an dieses Ziel. **Automatisch** setzt die Bestätigung der Weitergaberechte voraus und gilt für künftig fertiggestellte, geeignete Dateien. Für eD2k und Gnutella wird die lokale Freigabeliste ergänzt. OpenNap benötigt einen bereits laufenden eigenen Server. Die Regel startet keine Server. Private Tracker, vertrauliche Dateien und erkannte signierte Links bleiben geschützt.

Mit **Alle stoppen** widerrufst du die zugeordneten Erlaubnisse, Freigabeeinträge, Seeding-Aufträge und Dateizustellungen. Die Sperre bleibt nach dem Neustart bestehen. **Sperre lösen** erlaubt neue Entscheidungen. Alte Erlaubnisse werden dabei nicht wiederhergestellt. Gemeinsam genutzte Dienste können pausieren. Fremde Kopien und bereits verbreitete Meldungen lassen sich auf diesem Weg nicht zurückholen.

### Steuerung der neuen Funktionen

| CLI | MCP | Lokale API unter `/api/v1/` |
| --- | --- | --- |
| `network-permissions` und `network-permissions set` | `network_permissions`, `network_permission_set` | GET und POST `network-permissions` |
| `content-export <json>` | `content_export` | POST `content-export` |
| `recovery-options` und `recovery-options set` | `recovery_options`, `recovery_options_set` | GET und POST `recovery-options`, POST `recovery-options/review` |
| `sharing-rules` und `sharing-rules set` | `sharing_rules`, `sharing_rule_set` | GET und POST `sharing-rules` |
| `sharing-status <ID>` | `sharing_status` | POST `sharing-status` |
| `posting-simulation <json>` | `posting_simulation` | POST `posting-simulation` |
| `sharing-stop <json>` | `sharing_stop` | POST `sharing-stop` |
| `torrent-https <json>` | `torrent_https` | POST `torrent-https` |
| `local-ranges <json>` | `local_ranges` | POST `local-ranges` |

Bei den beiden Quellenbefehlen zeigt `{"id":"AUFTRAG"}` zunächst die Auswahl. Zum Speichern dieselbe ID mit der zurückgegebenen `revision` und dem Schlüssel der gewünschten Option als `choice` übergeben. `"choice":"off"` entfernt die Zuordnung. Bei `sharing-stop` führt die ID allein sofort den Widerruf aus. Das Lösen benötigt `"unlock":true` und die zurückgegebene Sperrrevision.

## Eine Datei in mehreren Netzen

1. Im Kontextmenü eines laufenden Downloads zeigt **Alle Netze** die Herkunft zuerst. Bei geeigneten Quellen lässt sich schon der vorgeschlagene Name suchen. Unfertige Dateien erhalten dabei keine bestätigte Inhaltskennung. Erst nach der vollständigen Prüfung stehen Freigaben zur Verfügung. Nach Abschluss steht derselbe Befehl in der **Bibliothek**. Über **Dateikennungen nachtragen** werden fehlende lokale Prüfsummen ergänzt. Abbrechen lässt bereits gespeicherte Einträge bestehen.
2. Beim Öffnen vergleicht die App die lokalen Bytes mit passenden Bibliotheksaufträgen. Einzeldateien haben eine SHA-256-Kennung und eine Länge. Bei einem Paket werden relative Pfade, Längen und Einzelprüfsummen sortiert zusammengefasst. Der Name des obersten Ordners spielt keine Rolle. Ein gemeinsames Paketetikett auf losen Downloads ist kein freigegebener Ordner.
3. **In allen Netzen suchen** sendet nach Bestätigung den angezeigten Namen an geeignete aktivierte Textsuchquellen. Das kann Rückschlüsse auf den Inhalt zulassen. Ein Namensfund oder eine passende Protokollkennung bleibt ein Hinweis. Ein fehlender Anbieter, ein abgebrochener Lauf und eine erfolgreiche Suche ohne Treffer bleiben unterscheidbar. Ein Ergebnis altert nach zehn Minuten. Anbieter können unvollständige Listen liefern. Es gibt keinen Beweis, dass weltweit kein Treffer existiert.
4. In der unteren Liste stehen Fundstellen und lokale Prüfsummen. **Verweis kopieren** kopiert je nach Zeile einen Netzverweis, eine geschützte Suchreferenz, die lokale Auftrags-ID oder eine Prüfsumme. Die Belegzahl ist keine Zählung aktiver Peers. Die App zeigt keine erfundenen Quellzahlen.
5. Für einen bestehenden öffentlichen Torrent die **.torrent prüfen** und die lokalen Stücke abgleichen lassen. Ein bytegleicher fertiger Torrent in der Bibliothek hat Vorrang. Verknüpfte öffentliche Metadaten können nach erneuter Prüfung auch bei einer umbenannten Kopie verwendet werden. Wenn die aktivierten Torrent-Suchanbieter erfolgreich geantwortet haben und kein ungeklärter Kandidat übrig ist, lässt sich ein neuer Torrent erstellen. Zielpfad, Route, Dauer und Limit werden ausdrücklich ausgewählt.
6. **Mehrere Freigaben** führt zu einer Dateiliste mit einzeln wählbaren Zielen. eD2k und Gnutella erhalten Freigabelisteneinträge für die jeweilige Datei. Bereits eingetragene Kennungen werden ausgelassen. Eine Listenänderung kann einen laufenden Dienst anhalten. OpenNap kann eine Datei am eigenen laufenden Server sofort freigeben. Jeder Dienst meldet sein Ergebnis separat. Nur eigene oder zur Weitergabe freigegebene Inhalte wählen.

| Netz | Was der Platz in der Liste bedeutet |
| --- | --- |
| HTTPS, FTP und FTPS | Ursprungs- und Bibliotheksbelege. Es ist kein eigener Web- oder FTP-Server eingerichtet. |
| BitTorrent | Öffentliche Metadaten prüfen, vorhandenen Schwarm bedienen oder nach abgeschlossener Suche einen neuen anlegen. Ein Magnet allein enthält keine vollständige Stückliste. |
| eMule / Kad | Freigabeliste, Servermeldung und bestätigte Kad-Quelle werden unterschieden. |
| Gnutella | Freigabeliste und vom laufenden Dienst angebotene Dateien werden unterschieden. |
| OpenNap | Freigabe am eigenen gestarteten Server. |
| WinMX, Ares und FastTrack | Suche bei eingerichteter Gegenstelle. Der gemeinsame Dialog hat noch keinen nativen Upload für diese Netze. |
| Usenet | Suche und Download. Neuveröffentlichungen erfordern ein separates Posting mit bestätigten Artikeln. |
| BitTorrent / I2P | Getrennte Behandlung. Ein bestehender I2P-Torrent kann über die separate Torrent-Seeding-Funktion verwaltet werden. |

**Grenzen.** Die Liste enthält elf Standardnetze. Weitere Ursprünge wie HLS werden vorangestellt. Die Freigabe bleibt bei erkannter privater oder ungeklärter Torrent-Herkunft, I2P, ausgewählten Teilmengen, geschützten Konten und geänderten Dateien gesperrt. Die Schutzprüfung kann keine Nutzungsrechte ermitteln. Bei einer Änderung wird im Dialog eine erneute Veröffentlichung verhindert. Die allgemeine Überwachung und der sofortige Widerruf bereits laufender Dienste bleiben eigene Aufgaben. Es werden keine benachbarten Downloadverzeichnisse pauschal freigegeben. Unterstützt sind einzelne Enddateien und zu einem Auftrag gehörende Torrent- und Usenet-Ausgabeordner mit bis zu 2.000 Dateien. Der Mehrfachdialog nimmt höchstens 200 Dateien pro Vorgang an. Ein ungeprüfter entpackter Zusatzordner wird nicht übernommen.

## Dateien zu einem Paket zusammenstellen

In der Bibliothek einen fertigen Download wählen und **Paket auswählen** öffnen. Die Liste zeigt geeignete eigene Downloads, zuerst den Ausgangsauftrag und Einträge mit derselben Paketbezeichnung. Ein identischer Paketname setzt keine Häkchen. Die Auswahl darf 1 bis 200 Dateien enthalten. Mindestens eine gehört zum Ausgangsauftrag.

Mit **Entpackte Dateien dieses Auftrags auflisten** kommen die Dateien aus den abgeschlossenen Ausgabeordnern dieses Auftrags hinzu. Dafür wird die gespeicherte Dateianzahl benötigt. Ein fremder Pfad ist keine mögliche Eingabe. Bei einem Ordner sind relative Pfade maßgeblich. Bei mehreren Ordnern steht der Ordnername davor. Gleiche Ziele und ein Dateiname, der zugleich Verzeichnis wäre, sind gesperrt.

**Auswahl prüfen** liest die Dateien und berechnet die Paketkennung. **Auswahl speichern** wiederholt die Prüfung. Eine veraltete Auswahl, ein doppelter Pfad oder geänderte Dateibytes verhindern die Übernahme. **Zuordnung lösen** entfernt nur den gespeicherten Verweis. Eine gespeicherte Auswahl ist eine Momentaufnahme. Vor einer späteren Freigabe muss sie neu geprüft werden. Eigenständiges Paket-Seeding, Umzüge und automatische Veröffentlichungen sind hier nicht aktiv.

### Optionalen Uploadordner prüfen

Nach dem Speichern die Häkchen unverändert lassen. Den Pfad eines vorhandenen lokalen Ordners eingeben oder über **Ordner wählen …** auswählen. **Umzug prüfen** liest die gespeicherten Dateien erneut und vergleicht die Paketkennung. Für entpackte Bestandteile muss die Auflistung aktiviert sein.

Die Vorschau zeigt die Summe der Dateigrößen, den freien Speicher und pro Datei einen möglichen Laufwerkswechsel. Sie meldet bereits belegte Namen, Überschneidungen mit bekannten Ausgabeordnern und erkannte Abhängigkeiten von laufenden Seeds oder Freigaben. Netzpfade, Laufwerkswurzeln und Umleitungspunkte sind gesperrt. Bei freiem Ziel erscheint die geplante Reihenfolge für eine Rückabwicklung. **Zurück zur Auswahl** erhält die Häkchen.

Die Vorschau legt keine Ordner oder Kopien an. Sie reserviert keinen Speicher, überprüft keine Schreibrechte und kennt keine Pfade externer Medienbibliotheken. Das Ergebnis ist eine Momentaufnahme. Ein tatsächlicher Umzug und seine Rückabwicklung sind noch offen.

## Lokale Netzbelege eines Pakets

Unter **Paket auswählen → Paketnetze prüfen** prüft die App die gespeicherte Auswahl erneut. Sie stellt die Herkunft des Ausgangsauftrags voran und gleicht die Mitglieder mit zuvor indizierten eigenen Downloads ab. Ein Treffer mit gleichem SHA-256 kann eine Einzeldatei belegen. Für einen Paketbeleg müssen zusätzlich alle relativen Pfade und Größen übereinstimmen. Bei öffentlichen Torrents prüft die App die Stücke erneut. Entpackte Mitglieder zeigen die Herkunft des Archivs. Sie liefern keinen Beweis für ein vollständiges Paket in diesem Netz.

Für CLI, lokale API und MCP dieselben Paketdaten wie bei der Umzugsvorschau mit `"action":"slots"` und ohne `destination` verwenden. Jeder Eintrag in `slots` nennt die Herkunft, den Prüfstand und lokale Belege. Veraltete Belege verlieren ihre Verweise. Fehlende Einträge lassen keine Aussage über die Verfügbarkeit im Netz zu. Der Abgleich startet keine Suche und erteilt keine Freigabe.

Die Umzugsvorschau enthält jetzt unter `relocation.simulations` fünf Rückabwicklungen im Speicher. Sie zeigen, welche Kopien bei Abbruch oder Fehlern der Verweisumstellung zurückgenommen würden und welche bei einer Änderung erhalten bleiben müssen. Dabei wird eine fremde, bytegleiche Ersetzung als fremd behandelt. Bei einem belegten Ziel wird kein Ablauf simuliert.

## Automatisierung

Die CLI arbeitet mit der laufenden App oder dem lokalen CLI-Dienst. Der erste Abruf eines fertigen Auftrags liefert die Kennung in `identity.key`. Bei laufenden Aufträgen gibt es für zulässige Suchanfragen die getrennte Kennung `searchRevision`. Sie bestätigt den Vorschlag für die Namenssuche. Eine neue Quelle oder geänderte Länge erfordert eine neue Vorschau. Bei fertigen Aufträgen wird `identity.key` verwendet.

| CLI | Lokale API | MCP |
| --- | --- | --- |
| `integrations` | `GET /api/v1/integrations` | `integrations` |
| `content-package <JSON>` | `POST /api/v1/content-package` | `content_package` |
| `content-index` | `POST /api/v1/content-index` | `content_index` |
| `content-slots <ID>` | `POST /api/v1/content-slots` mit `{"id":"…"}` | `content_slots` |
| `content-slots <ID> search <Kennung>` | Gleicher Pfad mit `{"id":"…","search":true,"expectedKey":"…"}` | `content_search` |
| `content-metadata <ID> <Kennung> <Route> <Treffer-ID> …` | `POST /api/v1/content-metadata` | `content_metadata` |
| `app-references [Suchtext]` | `GET /api/v1/app-references?q=...` | `app_references` |

**Paketauswahl.** Mit `{"id":"…","action":"options"}` abrufen. Optional `"extracted":true` für die entpackten Ausgaben setzen. Für `preview` die zurückgegebenen `choice`-Kennungen als Liste `choices` angeben. Bei `save` dieselbe Wahl mit `expectedRevision` aus der Vorschau verwenden. Zum Lösen mit `forget` nur die ID und `savedRevision` als `expectedRevision` angeben. Alle Schritte arbeiten lokal.

Für die Umzugsvorschau die gespeicherte Fassung aus `savedRevision` verwenden und keine neue `choices`-Liste übermitteln. CLI, lokale API und MCP geben unter `relocation` die Platzprüfung, die einzelnen Ergebnisse in `members` und den Rückweg in `rollbackOrder` aus. `canStage` dient nur als Hinweis für die weitere Planung.

```json
{
  "id": "Auftragskennung",
  "action": "relocation-preview",
  "expectedRevision": "gespeicherte Fassung mit 64 Zeichen",
  "destination": "D:\\Upload",
  "extracted": false
}
```

**Treffer prüfen.** Über „Alle Netze“ lassen sich nach einer bestätigten Suche die Metadaten eines öffentlichen Torrents oder die Artikelgruppen von bis zu acht NZB-Treffern über eine geschützte Route vergleichen. Die Verweise sind zehn Minuten gültig. Gleiche NZB-Artikel sind ein Hinweis. Erst die lokale Inhaltsprüfung bestätigt gleiche Dateibytes. Dieser Vergleich startet kein Seeding und veröffentlicht keine Dateien.

## 52 Vorbilder im Detail
Die Nummern 1 bis 24 folgen der gelieferten Projektliste. Ab 25 folgen die bestehenden Desktop-Clients, ihre Dienste und Werkzeuge. Die Links zeigen die geprüften Quellstellen. Ein anderer Quellzweig oder eine Gegenstelle ist jeweils als solche bezeichnet. Versionen der verlinkten Module können von installierten Ausgaben abweichen. Der Prüffall beschreibt das Ziel für den Ausbau. Er ist kein Nachweis eines Live-Tests.
| Nr. | Projekt | Bereich | Schwerpunkt |
| --- | --- | --- | --- |
| 1 | [Motrix](#app-1) | Mehrere Quellen und Metalink | Sitzung und Magnetkonflikte |
| 2 | [curl](#app-2) | Warteschlangen und Verbindungen | Verbindungen und Zeitgrenzen |
| 3 | [aria2](#app-3) | Mehrere Quellen und Metalink | Spiegel, Gruppen und Fernsteuerung |
| 4 | [Gopeed](#app-4) | Pakete, Archive und Hoster | Eigene Anbieter und Wiederaufnahme |
| 5 | [qBittorrent Enhanced Edition](#app-5) | Torrent, Magnet und Seeding | Erklärbare Peer-Regeln |
| 6 | [Ghost Downloader 3](#app-6) | Streaming und Ton | Aufgabenansichten und Anbieterkonten |
| 7 | [Mister Download Manager](#app-7) | Video und Browser | Browser, Videohelfer und Linksammler |
| 8 | [AB Download Manager](#app-8) | Warteschlangen und Verbindungen | Fortsetzen und Zeitpläne je Profil |
| 9 | [rayburst](#app-9) | Streaming und Ton | Ereignisse und Browserdiagnose |
| 10 | [FluxDown](#app-10) | Warteschlangen und Verbindungen | Übergabe, FTPS und HLS-Fortsetzung |
| 11 | [imFile Desktop](#app-11) | Mehrere Quellen und Metalink | Auswahl über mehrere Engines |
| 12 | [GeZi-downloader](#app-12) | Cloud-Freigaben | Cloud-Links mit Ablaufdatum |
| 13 | [Varia](#app-13) | Streaming und Ton | Originalton und geplante Medienjobs |
| 14 | [hydra](#app-14) | Mehrere Quellen und Metalink | Langsame Abschnitte und Spiegel |
| 15 | [PikaTorrent](#app-15) | Torrent, Magnet und Seeding | Wiedergabe geprüfter Stücke |
| 16 | [aria2-next](#app-16) | Mehrere Quellen und Metalink | Einheitliches Aufgabenmodell für Web und Kad |
| 17 | [YunGet](#app-17) | Cloud-Freigaben | Mehrere Cloud-Konten und Quoten |
| 18 | [Ketch](#app-18) | Mehrere Quellen und Metalink | Stückpriorität und parallele Endphase |
| 19 | [GDownload](#app-19) | eMule und Gnutella | Browser-Auftragsmodell und Cloud-Auswahl |
| 20 | [rayburst-connect](#app-20) | Video und Browser | Browserübergabe mit Bestätigung |
| 21 | [BATorrent](#app-21) | Torrent, Magnet und Seeding | Medienzuordnung und sichtbarer VPN-Status |
| 22 | [gezi-quark-downloader-main](#app-22) | Cloud-Freigaben | Integrität und Verlauf von Cloud-Dateien |
| 23 | [FlameGet](#app-23) | Streaming und Ton | Torrent-Auswahl und Medienprofile |
| 24 | [Apocalipse Download Manager](#app-24) | Video und Browser | Wiederanlauf und bestätigte Freigaben |
| 25 | [Napster Music Community](#app-25) | Räume und klassische Dateinetze | Treffer, Räume und Dateitypen |
| 26 | [OpenNap](#app-26) | Räume und klassische Dateinetze | Quellensuche und Wiederaufnahme |
| 27 | [WinMX](#app-27) | Räume und klassische Dateinetze | WPN-Suchreiter und reservierte Plätze |
| 28 | [Ares Galaxy](#app-28) | Räume und klassische Dateinetze | Datei-, Raumlinks und virtuelle Ordner |
| 29 | [KaZaA P2P](#app-29) | Räume und klassische Dateinetze | Neuer KaZaA-Client mit eigenem Netz |
| 30 | [Kazaa Media Desktop](#app-30) | Räume und klassische Dateinetze | FastTrack als eigenes Protokoll |
| 31 | [K-Lite](#app-31) | Räume und klassische Dateinetze | K-Sig-, DAT- und Listenimport |
| 32 | [eMule](#app-32) | eMule und Gnutella | Upload-Warteschlange und vollständige Quellen |
| 33 | [eDonkey](#app-33) | eMule und Gnutella | Server und eD2k-Sammlungen |
| 34 | [LimeWire 4.16.7](#app-34) | eMule und Gnutella | Klassische Suche und Push-Rückverbindungen |
| 35 | [LimeWire Cloud](#app-35) | Cloud-Freigaben | Cloud-Link und Ablaufdatum |
| 36 | [Vuze](#app-36) | BiglyBT, Vuze und I2P | Profilimport und Stückdiagnose |
| 37 | [BiglyBT](#app-37) | BiglyBT, Vuze und I2P | Schwarmvorschläge, Räume und Netzgrenzen |
| 38 | [qBittorrent](#app-38) | Torrent, Magnet und Seeding | Trackerstatus und Warteschlangenposition |
| 39 | [Deluge](#app-39) | Torrent, Magnet und Seeding | Metadaten vorladen und Seeding begrenzen |
| 40 | [µTorrent](#app-40) | Torrent, Magnet und Seeding | Kompaktansicht und Tempoverlauf |
| 41 | [NZBGet](#app-41) | Usenet und Reparatur | Artikelweise Ersatzserver und Nachbearbeitung |
| 42 | [SABnzbd](#app-42) | Usenet und Reparatur | Drosselung und getrennte Nachbearbeitung |
| 43 | [Hiddify](#app-43) | Tunnel und geschützter Browser | Profilzustand und aktive Verbindung |
| 44 | [Tor Browser](#app-44) | Tunnel und geschützter Browser | Browsertrennung und Verbindungsanzeige |
| 45 | [JumpJumpVPN](#app-45) | Tunnel und geschützter Browser | Anbieterstatus und erreichbare Route |
| 46 | [Psiphon 3](#app-46) | Tunnel und geschützter Browser | Verbindungsphasen und lokaler Proxy |
| 47 | [JDownloader 2](#app-47) | Pakete, Archive und Hoster | Pakete, Konten und Archive |
| 48 | [OmniGet](#app-48) | Pakete, Archive und Hoster | Dauerhafter Verlauf und segmentierte Medien |
| 49 | [yt-dlp](#app-49) | Video und Browser | Formatvorschau und Wiedergabelisten |
| 50 | [FFmpeg](#app-50) | Streaming und Ton | Zusammenführen und Synchronität |
| 51 | [Deno](#app-51) | Video und Browser | Skriptlaufzeit mit begrenzten Rechten |
| 52 | [My Shared Folder](#app-52) | eMule und Gnutella | Bewusst gewählte Freigabeordner |

<a id="app-1"></a>
### 1 · Motrix · Sitzung und Magnetkonflikte

**Projektcode · ausgewählte Module**  
Motrix trennt die Aufnahme neuer Quellen von der Sitzungswiederherstellung. Ein Magnet kann bereits bekannt sein, während die Metadaten noch fehlen.

**Verbindungen**

Die Oberfläche ordnet Downloadaufträge einer lokalen Engine zu. Browserbrücke, Steuerport und Verbindung zum eigentlichen Dateiserver haben getrennte Aufgaben.

**Funktionen der Referenz**

- Magnetkonflikte nach Infohash prüfen
- Sitzungen und offene Metadaten wiederherstellen
- Dateinamen, Zielkategorien, Medienzusammenführung und Benachrichtigungen als getrennte Erweiterungsschritte anbieten.

**Direkt wählbare Vorlagen**

- `engine.maxConcurrentDownloads` → 10 gleichzeitige Downloads · `Parallel`
- `app.autofillClipboardLinks` → Links vorschlagen · `ClipboardSuggestions`
- `speedLimit.alt.download` → Alternatives Limit 512 KiB/s · `DownloadLimitKiB`
- `speedLimit.base.download` → Kein gemeinsames Limit · `DownloadLimitKiB`
- `remote-time` → Serverzeit aus · `HttpUseServerFileTime`
- `engine.seedRatio` → Seeding-Ziel 100 % · `TorrentAutoSeedRatioPercent`
- `enable-peer-exchange` → PEX an · `TorrentPeerExchange`

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| ashkan4472.folder-categories | Teilweise | Engine.PackageRules.cs | Ordner und Kategorien nach Trefferregeln zuweisen. Bestehende Motrix-Zuordnungen lassen sich noch nicht übernehmen. |
| community.alldebrid-resolver | Kernfunktion | Accounts.cs | Anbieterzugang prüfen, unterstützte Hosts nachschlagen und freigegebenen Direktlink für den Download anfordern. |
| gricials112.smart-link | Teilweise | Engine.Links.cs | Links im Sammler erkennen und in Aufträge umwandeln. Sonderregeln des Plugins sind noch nicht verglichen. |
| leonx86.feishu-notifier | Offen | Engine.Delivery.cs | Feishu als Benachrichtigungsziel fehlt. Kein Versand an importierte Webhooks. |
| motrix.filename-template | Teilweise | Engine.Destination.cs | Zielnamen und Konflikte beim Speichern bearbeiten. Variablen aus fremden Namensvorlagen fehlen. |
| motrix.media-merge | Kernfunktion | MediaMuxer.cs | Getrennte Audio- und Videospuren beim Abschluss eines Medienauftrags zusammenführen. |
| motrix.scraper-hook | Teilweise | Engine.PageLinks.cs | Verweise aus Seiten sammeln. Beliebige Seitenskripte und fremde Hooks werden nicht ausgeführt. |
| motrix.url-resolver | Teilweise | Engine.BuiltinResolvers.cs | Eigene Regeln für öffentliche Links mit Dateivorschau. Keine automatische Übernahme unbekannter Resolver. |

**Schon vorhanden.** Linksammler, Magnet-Import, Wiederaufnahme und Bibliothek sind vorhanden.

**Nächste Schritte.** Beim Einfügen zuerst den Infohash prüfen und den vorhandenen Auftrag mit Ziel und Bearbeitungsstand zeigen. Zusätzliche Tracker separat vorschlagen. Nach Neustart offene Metadatenaufträge fortführen und Konflikte mit dem gespeicherten Ziel erklären.

**Prüffall.** Derselbe Magnet mit anderer Tracker-Reihenfolge erzeugt nach einem Neustart nur einen Auftrag. Ein abweichendes Ziel erfordert eine bewusste Auswahl.

**Eigene Module** · `src/Core/Engine.Tasks.cs` · `src/Core/Engine.ContentIdentity.cs`

**Quellen** · [session-manager.ts · observeAdmissionResults](https://github.com/agalwood/Motrix/blob/e3af54136a61c5ca9e7b88a615f7619e96c70c35/src/core/session/session-manager.ts#L587) · [magnet-tracker.ts · TorrentDuplicateConflictError](https://github.com/agalwood/Motrix/blob/e3af54136a61c5ca9e7b88a615f7619e96c70c35/src/core/torrent/magnet-tracker.ts#L36) · [create-task-handler.ts · DirectResourceValidator](https://github.com/agalwood/Motrix/blob/e3af54136a61c5ca9e7b88a615f7619e96c70c35/src/core/task/create-task-handler.ts#L108)

<a id="app-2"></a>
### 2 · curl · Verbindungen und Zeitgrenzen

**Projektcode · ausgewählte Module**  
curl verwaltet gleichzeitig laufende Transfers, Timer und Protokollzustände getrennt. Im SSH-Zweig werden SFTP-Fehler auf einheitliche Fehlerklassen abgebildet.

**Verbindungen**

Die URL bestimmt das Protokoll. Auflösung, Proxy, TLS-Verhandlung, erster Datenblock und Übertragung sind eigene Phasen.

**Funktionen der Referenz**

- Umleitungen begrenzen
- Zeit bis zum ersten Byte und Gesamtdauer getrennt messen
- Bereichsabruf und ETag zusammen auswerten
- FTP-Kontrollkanal und Datenkanal getrennt melden.

**Schon vorhanden.** HTTP, FTP und FTPS, Abbruch und Routenwahl gehören zur eigenen Engine.

**Nächste Schritte.** Im Auftragsdetail Wartezeiten für Einreihung, Verbindung, TLS, erstes Byte und Stillstand ausweisen. Je Phase eine verständliche Wiederholungsregel anbieten. SFTP erst mit bestätigtem Hostschlüssel und separatem Adapter ergänzen.

**Prüffall.** Eine simulierte verzögerte Antwort endet in der passenden Phase. Ein zweiter Auftrag derselben Route bleibt bedienbar. Geänderte SSH-Schlüssel blockieren die Wiederaufnahme.

**Eigene Module** · `src/Core/HttpRanges.cs` · `src/Core/Engine.Ftp.cs`

**Quellen** · [multi.c · multi_timeout](https://github.com/curl/curl/blob/c1dc7046fe18383b6de835516b3542ee9b37e668/lib/multi.c#L65) · [http.c · follow_parse_url](https://github.com/curl/curl/blob/c1dc7046fe18383b6de835516b3542ee9b37e668/lib/http.c#L1118) · [libssh2.c · sftp_libssh2_error_to_CURLE](https://github.com/curl/curl/blob/c1dc7046fe18383b6de835516b3542ee9b37e668/lib/vssh/libssh2.c#L159)

<a id="app-3"></a>
### 3 · aria2 · Spiegel, Gruppen und Fernsteuerung

**Projektcode · ausgewählte Module**  
aria2 verwaltet reservierte Gruppen getrennt von laufenden Aufgaben. Der RPC-Code stellt Auftrag, Fortschritt und Reihenfolge getrennt bereit.

**Verbindungen**

aria2 kann HTTP, FTP, SFTP, Metalink und Torrent verarbeiten. JSON-RPC ist eine gesonderte Steuerverbindung. Die einzelnen Spiegel liefern Datenstücke.

**Funktionen der Referenz**

- Spiegelpriorität, Stückgröße, Prüfsumme und Dateiauswahl anzeigen
- Begrenzung je Host und Aufgabe unterscheiden
- Folgevorgänge über eine gemeinsame Paketkennung zuordnen.

**Schon vorhanden.** Metalink-Import, Stückprüfung, Teilbereiche, Warteschlange und eigene lokale API sind vorhanden.

**Nächste Schritte.** Pro Datei mehrere Spiegel mit Priorität, Restzeit und Prüfergebnis führen. Fehlgeschlagene Abschnitte einzeln neu verteilen. Erst danach eine explizite Übersetzung für tellStatus und changePosition mit stabilen IDs ergänzen.

**Prüffall.** Zwei simulierte Spiegel liefern dieselbe Länge. Ein Spiegel verfälscht ein Stück. Nur dieses Stück wird von der korrekten Quelle wiederholt und der Gesamt-Hash stimmt.

**Eigene Module** · `src/Core/Engine.Metalink.cs` · `src/Core/Engine.TaskEvents.cs`

**Quellen** · [RpcMethodImpl.cc · TellStatusRpcMethod::process](https://github.com/aria2/aria2/blob/9e7273583f83e881e3ec067b523ba88724088d2f/src/RpcMethodImpl.cc#L998) · [RequestGroupMan.cc · fillRequestGroupFromReserver](https://github.com/aria2/aria2/blob/9e7273583f83e881e3ec067b523ba88724088d2f/src/RequestGroupMan.cc#L515) · [Metalink2RequestGroup.cc · FindBitTorrentUri](https://github.com/aria2/aria2/blob/9e7273583f83e881e3ec067b523ba88724088d2f/src/Metalink2RequestGroup.cc#L98)

<a id="app-4"></a>
### 4 · Gopeed · Eigene Anbieter und Wiederaufnahme

**Projektcode · ausgewählte Module**  
Die zentrale Verwaltung trennt gespeicherte Aufträge von den Protokollmodulen. Der HTTP-Abruf wertet die Unterstützung für Bytebereiche aus.

**Verbindungen**

Die Browser- oder Desktop-Oberfläche steuert den Downloadkern. Erweiterungen können einen Seitenlink in einzelne Ressourcen übersetzen. Die eigentliche Übertragung folgt separat.

**Funktionen der Referenz**

- Eigene Auflöser mit Vorschau, Eingabefeldern und zulässigen Zielhosts
- Versionsstand und Änderungen je Modul
- Verarbeitungsereignisse ohne Weitergabe von Anmeldedaten.

**Schon vorhanden.** Eigene Dateierweiterungen, Vorschau, Linkfilter und Downloadaufträge sind vorhanden. Frühere Store-Kompatibilität bleibt eine getrennte Angabe.

**Nächste Schritte.** Pro Anbieter URL-Muster, erlaubte Hosts, Auswahlfelder, Version und letzten bestandenen Test zeigen. Auflösung als Vorschau ausführen und nur ausgewählte Ergebnisse in die eigene Queue übernehmen. Für jedes Protokoll eine eigene Wiederaufnahmeregel hinterlegen.

**Prüffall.** Ein simuliertes Plugin liefert zwei Dateien und einen fremden Zielhost. Nur die ausgewählte zulässige Datei wird eingereiht. Ein Server ohne Range beginnt sauber neu.

**Eigene Module** · `src/Core/Engine.PluginFileReviews.cs` · `src/Core/Engine.Plugins.cs`

**Quellen** · [downloader.go · uploadCheckpointInterval](https://github.com/GopeedLab/gopeed/blob/65b1215b5e234aa105ba5c5abc96bb08d7edd572/pkg/download/downloader.go#L37) · [fetcher.go · acceptRanges](https://github.com/GopeedLab/gopeed/blob/65b1215b5e234aa105ba5c5abc96bb08d7edd572/internal/protocol/http/fetcher.go#L521) · [extension_host.go · newInstanceHost](https://github.com/GopeedLab/gopeed/blob/65b1215b5e234aa105ba5c5abc96bb08d7edd572/pkg/download/extension_host.go#L19)

<a id="app-5"></a>
### 5 · qBittorrent Enhanced Edition · Erklärbare Peer-Regeln

**Projektcode · ausgewählte Module**  
Die Enhanced-Ausgabe zerlegt Peer-Merkmale in Regeln und bindet deren Auswertung in Verbindungsereignisse ein.

**Verbindungen**

Torrent-Peers, Tracker, DHT, lokale Suche und Weboberfläche sind getrennte Wege. Regeln im erweiterten Client können einzelne Peerverbindungen beeinflussen.

**Funktionen der Referenz**

- Regelgrund und Herkunft je verworfener Quelle
- Protokoll und übertragene geprüfte Bytes
- Ausnahmen pro Aufgabe
- Private Torrents ohne öffentliche Zusatzquellen.

**Schon vorhanden.** Peers, Tracker, Stückprüfung und Seeding existieren. Die vollständige Enhanced-Regellogik ist offen.

**Nächste Schritte.** Im Peer-Detail Regelname, Feld, Treffergrund und Quelle der Liste anzeigen. Änderungen zuerst anhand bereits bekannter Peers simulieren. Ausnahmen je Torrent befristen und Filterstatistik von fehlerhaften Daten trennen.

**Prüffall.** Eine Ausnahme für Torrent A beeinflusst Torrent B nicht. Eine unlesbare Regel wird mit Zeilennummer abgelehnt und die alte Regelmenge bleibt aktiv.

**Eigene Module** · `src/Core/Engine.TorrentDiagnostics.cs` · `src/Core/Torrent.PeerExchange.cs`

**Quellen** · [peer_filter.hpp · match_peer](https://github.com/c0re100/qBittorrent-Enhanced-Edition/blob/4521235ed075c51618bbf17b40812625b665e2c0/src/base/bittorrent/peer_filter.hpp#L53) · [peer_filter_plugin.hpp · on_extension_handshake](https://github.com/c0re100/qBittorrent-Enhanced-Edition/blob/4521235ed075c51618bbf17b40812625b665e2c0/src/base/bittorrent/peer_filter_plugin.hpp#L30) · [torrentimpl.cpp · updateTrackerEntryStatus](https://github.com/c0re100/qBittorrent-Enhanced-Edition/blob/4521235ed075c51618bbf17b40812625b665e2c0/src/base/bittorrent/torrentimpl.cpp#L112) · [qBittorrent · getrenntes Profil](https://github.com/qbittorrent/qBittorrent/wiki/How-to-use-portable-mode)

<a id="app-6"></a>
### 6 · Ghost Downloader 3 · Aufgabenansichten und Anbieterkonten

**Projektcode · ausgewählte Module**  
Ghost trennt Status- und Kategoriefilter, die Darstellung von Limits und die Anmeldung für einzelne Anbieter.

**Verbindungen**

Die Pakete umfassen unter anderem Web, FTP, HLS, BitTorrent und eD2k. Die mitgelieferten Tracker-, Server- und Kad-Listen lassen sich unabhängig von der Oberfläche untersuchen.

**Funktionen der Referenz**

- Tracker-TXT, server.met und nodes.dat mit Vorschau
- ZIP-Auswahl, GitHub-Releases, Hugging Face und arXiv als getrennte Anbieter
- Medienprofile und Fehler je Verarbeitungsschritt.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| arxiv_pack | Kernfunktion | Engine.BuiltinResolvers.cs | Abstract-, HTML- und PDF-Links in einen PDF-Auftrag umwandeln. Archivkennung und Versionsnummer bleiben erhalten. |
| bili_pack | Offen | Engine.YouTube.cs | Ein eigener Bilibili-Parser für Staffeln und getrennte Segmente fehlt. |
| bittorrent_pack | Kernfunktion | Torrent.cs | Magnet und Torrent verarbeiten, Dateien auswählen und heruntergeladene Stücke prüfen. |
| ed2k_pack | Kernfunktion | Engine.Ed2k.cs | eD2k-Dateilinks in Aufträge überführen, Quellen zuordnen und Teilstücke prüfen. |
| ffmpeg_pack | Teilweise | MediaMuxer.cs | Audio und Video verbinden. Eigenständige Installation oder Aktualisierung der fremden FFmpeg-Ausgabe fehlt. |
| ftp_pack | Kernfunktion | Ftp.cs | Über FTP und passives FTPS übertragen und unterbrochene Übertragungen wiederaufnehmen. |
| github_pack | Teilweise | Engine.BuiltinResolvers.cs | Releases, Verzeichnisse und einzelne Dateien mit festem Commit auswählen. Bewegliche Branch-Links zu Einzeldateien bleiben offen. |
| http_pack | Kernfunktion | HttpRanges.cs | HTTP-Dateien in Bereichen anfordern und die Antworten vor dem Zusammenfügen prüfen. |
| huggingface_pack | Teilweise | Engine.BuiltinResolvers.cs | Öffentliche Modelle, Datensätze und einzelne Dateien auswählen. Private Repositories sind ausgenommen. |
| m3u8_pack | Kernfunktion | Hls.cs | HLS-Wiedergabelisten lesen, Segmente laden und getrennte Tonspuren zuordnen. |
| wrapped_link_pack | Teilweise | Engine.BuiltinResolvers.cs | Thunder-, FlashGet- und QQDL-Links in UTF-8 lokal lesen. Nur öffentliche HTTPS-Einzeldateien ohne Parameter. Dateiname und Zielhost müssen vor der Übernahme geprüft werden. |
| yt_dlp_pack | Teilweise | Engine.YouTube.cs | Optionale Medienauflösung für YouTube. Die gesamte Liste unterstützter Websites ist noch nicht abgedeckt. |
| zip_pack | Kernfunktion | ArchiveExtraction.cs | ZIP-Archive im Entpackablauf behandeln und Zielpfade prüfen. |

**Schon vorhanden.** Es gibt globale Limits, Kategorien, Pakete, Hoster-Konten und Suchfilter.

**Nächste Schritte.** In der Downloadliste gespeicherte Ansichten für laufende, gedrosselte, fehlerhafte und fertige Aufgaben anbieten. Je Auftrag wirksames Limit und dessen Herkunft zeigen. Beim Anbieterwechsel die passende Anmeldung im Kontendialog anbieten.

**Prüffall.** Ein Wechsel von „Aktiv“ auf „Fertig“ verändert keine Warteschlange. Ein abgelaufenes Konto stoppt nur die betroffenen Aufträge und erscheint ohne Zugangsdaten im Bericht.

**Eigene Module** · `src/Core/Engine.Tasks.cs` · `src/Core/ContentCategories.cs`

**Quellen** · [task_page.py · FilterMode](https://github.com/XiaoYouChR/Ghost-Downloader-3/blob/a04038f0fec974dedb45f062d2b90e1c3dce1f2e/app/view/pages/task_page.py#L33) · [setting_cards.py · ScanLoginDialog](https://github.com/XiaoYouChR/Ghost-Downloader-3/blob/a04038f0fec974dedb45f062d2b90e1c3dce1f2e/features/bili_pack/setting_cards.py#L42) · [task.py · TaskOptions](https://github.com/XiaoYouChR/Ghost-Downloader-3/blob/a04038f0fec974dedb45f062d2b90e1c3dce1f2e/app/models/task.py#L95)

<a id="app-7"></a>
### 7 · Mister Download Manager · Browser, Videohelfer und Linksammler

**Projektcode · ausgewählte Module**  
Mister Download Manager bündelt Seitenfunde in auswählbaren Paketen. Torrentdetails und mobile Bedienung liegen in getrennten Modulen. Der lokale Build enthält CLI, MCP und Browserhost.

**Verbindungen**

Eine Browsererweiterung sendet Aufträge über einen lokalen Host. Webabruf, Formatbestimmung mit yt-dlp und Zusammenführung per FFmpeg sind getrennte Schritte.

**Funktionen der Referenz**

- Browserstatus je Profil und Übergabebestätigung
- Pause pro Website
- Liste der Medien dieser Seite
- Helferversion, Herkunft, Fortschritt, Untertitel und Tonspurwahl.

**Schon vorhanden.** Eigene Chromium-Erweiterung, Seitenpause, Auftragsliste, Bildauswahl, YouTube-Einzelvideo sowie HLS und DASH sind vorhanden.

**Nächste Schritte.** Einen Einrichtungsdialog für Helferpfad, Version, Herkunft und Integritätsnachweis bauen. Browserstatus je Browser aus dem tatsächlichen Kontakt ableiten. Playlists und mehrseitige Galerien mit Duplikatvorschau und getrennter Tonwahl als Pakete zeigen. Fernsteuerung nur nach ausdrücklicher Kopplung.

**Prüffall.** Eine simulierte Seite liefert ein Video, zwei Tonspuren und ein doppeltes Bild. Die Vorschau enthält ein Bild und die gewählte Sprache. Eine abgelehnte Übergabe lässt den Browserdownload bestehen.

**Eigene Module** · `src/Core/Engine.BrowserPackages.cs` · `src/Core/Engine.PageLinks.cs`

**Quellen** · [grabber.rs · package_box](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/grabber.rs#L1256) · [torrents.rs · TorrentSpec](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/torrents.rs#L21) · [phonekit.rs · TOUCH](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/phonekit.rs#L31) · [helpers.rs · probe](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/helpers.rs#L31) · [helperstatus.rs · ytdlp_ready](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/helperstatus.rs#L41) · [extension.rs · browsers](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/extension.rs#L2) · [gallerydlg.rs · GalleryAdd](https://github.com/anefzaoui/misterdownloadmanager/blob/7f90172dc72c0505199ebff8137f4b4a53a9b187/crates/app/src/gallerydlg.rs#L18)

<a id="app-8"></a>
### 8 · AB Download Manager · Fortsetzen und Zeitpläne je Profil

**Projektcode · ausgewählte Module**  
Der HTTP-Auftrag hält den Fortschritt vor einem erneuten Versuch fest. Die Auswertung von Content-Range ist separat testbar.

**Verbindungen**

Browserintegration, CLI und Oberfläche nehmen Aufgaben entgegen. Beim Fortsetzen entscheiden die Serverantwort und die Identität der Ressource über die Verwendbarkeit vorhandener Teile.

**Funktionen der Referenz**

- Zeitfenster und Tempolimits pro Warteschlange
- Ungültige Teilbereiche erkennen
- Dateikonflikt vor Start anzeigen
- Unterbrochene Downloads gruppiert fortführen.
- Versionsabgleich 1.12.0 · ignoreSSLCertificates betrifft die Prüfung der Zertifikatskette und des Zielnamens. Diese Ausnahme nicht übertragen.

**Direkt wählbare Vorlagen**

- `maxConcurrentDownloads` → 3 gleichzeitige Downloads · `Parallel`

**Schon vorhanden.** Teilbereiche, Prioritäten, Wochenplan und Wiederaufnahme existieren.

**Nächste Schritte.** Pro Warteschlange Tagesfenster, Zeitzone und Geschwindigkeitsprofil einstellen. Im Detail zwischen manuell pausiert, wartet auf Zeitfenster und Wiederholung unterscheiden. Einen ungültigen Startoffset vor dem Anhängen erkennen.

**Prüffall.** Eine 206-Antwort beginnt ein Byte zu früh. Es wird nichts angehängt. Ein manueller Stopp bleibt auch nach Beginn des nächsten Zeitfensters erhalten.

**Eigene Module** · `src/Core/HttpRanges.cs` · `src/Core/Engine.Tasks.cs`

**Quellen** · [HttpDownloadJob.kt · downloadedSizeBeforeRetry](https://github.com/amir1376/ab-download-manager/blob/7d7c936248930637f304193ccf2af14e39d4ee31/downloader/core/src/commonMain/kotlin/ir/amirab/downloader/downloaditem/http/HttpDownloadJob.kt#L65) · [RangeHeaderExtractor.kt · getContentRange](https://github.com/amir1376/ab-download-manager/blob/7d7c936248930637f304193ccf2af14e39d4ee31/downloader/core/src/commonMain/kotlin/ir/amirab/downloader/connection/response/headers/RangeHeaderExtractor.kt#L10)

<a id="app-9"></a>
### 9 · rayburst · Ereignisse und Browserdiagnose

**Projektcode · ausgewählte Module**  
Rayburst trennt die Beobachtung von Aufträgen, Browser-Host-Installation und eD2k-Startdaten. Ein gestartetes Programm belegt noch keinen Browserkontakt.

**Verbindungen**

Für Steuerung, Torrent, eD2k-Server und Kad bestehen eigene Einstellungen. Mitgelieferte Startlisten und später gespeicherte Listen können voneinander abweichen.

**Funktionen der Referenz**

- Quellenversionen gegenüberstellen
- Browserereignisse mit Empfangsbeleg
- Kanalstatus für TCP und UDP anzeigen
- Sperrlisten als eigene Vorschau behandeln.

**Direkt wählbare Vorlagen**

- `max-concurrent-downloads` → 6 gleichzeitige Downloads · `Parallel`
- `max-overall-download-limit` → Kein gemeinsames Limit · `DownloadLimitKiB`
- `remote-time` → Serverzeit aus · `HttpUseServerFileTime`
- `seed-ratio` → Seeding-Ziel 200 % · `TorrentAutoSeedRatioPercent`
- `enable-peer-exchange` → PEX an · `TorrentPeerExchange`
- `enable-dht` → DHT an · `TorrentDht`

**Schon vorhanden.** Eigene Ereignisse, Native Messaging, letzter Kontakt und eD2k-Import sind vorhanden.

**Nächste Schritte.** Für jeden Browser Installationspfad, erwarteten Hostnamen, Protokollversion und letzten Handshake anzeigen. Metadatenphase und Nutzdatenphase gemeinsam melden. Bei eD2k Herkunft und Alter der Startlisten vor dem Import offenlegen.

**Prüffall.** Zwei identische Abschlussereignisse ergeben eine Benachrichtigung. Ein veraltetes Manifest wird als eigener Fehler dargestellt, ohne den Browser zu starten.

**Eigene Module** · `src/Core/Engine.BrowserCapture.cs` · `src/Core/Engine.Ed2k.cs`

**Quellen** · [monitor.rs · is_metadata_task](https://github.com/AnInsomniacy/rayburst/blob/82445ac00de4429b898a2146c73eea152aea2bb0/src-tauri/src/services/monitor.rs#L220) · [native_messaging.rs · inspect_executable](https://github.com/AnInsomniacy/rayburst/blob/82445ac00de4429b898a2146c73eea152aea2bb0/src-tauri/src/native_messaging.rs#L402) · [ed2k.rs · SERVER_MET_FILE](https://github.com/AnInsomniacy/rayburst/blob/82445ac00de4429b898a2146c73eea152aea2bb0/src-tauri/src/commands/ed2k.rs#L7)

<a id="app-10"></a>
### 10 · FluxDown · Übergabe, FTPS und HLS-Fortsetzung

**Projektcode · ausgewählte Module**  
Bei FluxDown 0.6.14 kapselt CaptureTransaction die Übernahme. CAPTURE_WORK_BUDGET steht im verglichenen Entwicklungszweig. Der FTP-Pfad trennt passive Datenkanäle. HLS speichert einen Nachweis für die Fortsetzung.

**Verbindungen**

Der Hintergrunddienst nimmt Aufträge aus Browser und Oberfläche an. Plugin-Manifeste deklarieren Auflöser, Einstellungen und Rechte. Eine Deklaration belegt keine Ausführung.

**Funktionen der Referenz**

- GitHub- und Modell-Downloads, HLS-Varianten, Dateinamenbereinigung und Cloud-Shares einzeln abbilden
- Rechteänderungen beim Update anzeigen
- Wiederanlauf nach Manifestwechsel.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| accountdl@accountdl | Teilweise | Engine.Accounts.cs | Konten einem unterstützten Anbieter zuweisen. Anbieter aus dem fremden Modul sind einzeln abzugleichen. |
| ancho5515@smart-range | Teilweise | HttpRanges.cs | Bereichsantworten prüfen und Daten abschnittsweise laden. Die gleiche Strategie zur Abschnittsgröße ist unbelegt. |
| community@m3u8-pro | Teilweise | Hls.cs | Varianten, Audiogruppen und laufende HLS-Listen auswerten. Zusätzliche Optionen des Pro-Pakets sind offen. |
| fluxdown@github-accel | Teilweise | Engine.BuiltinResolvers.cs | GitHub-Direktziele für ausgewählte Dateien ermitteln. Fremde Beschleunigungsserver werden nicht zugeschaltet. |
| fluxdown@youtube-down | Teilweise | Engine.YouTube.cs | YouTube-Quellen auflösen und Medienauswahl vorbereiten. Listen und Konten brauchen eigene Prüfungen. |
| g9wp@filename-sanitizer | Kernfunktion | Engine.cs | Ungültige Zeichen im Zieldateinamen vor dem Speichern bereinigen. |
| gulanthys@anime-archive | Teilweise | SearchMedia.cs | Anime, Staffel und Folge filtern. Das Archiv des Anbieters ist nicht angebunden. |
| gulanthys@bilibili-bangumi | Offen | Hls.cs | Bangumi-Serien in Folgen und verfügbare Spuren aufschlüsseln bleibt offen. |
| gulanthys@fluxdown-douyin | Offen | Engine.PageLinks.cs | Ein eigener Resolver für Douyin-Freigaben und Kurzlinks fehlt. |
| hoohcool@hf-accel | Teilweise | Engine.BuiltinResolvers.cs | Dateiliste und Auftragsauswahl für Hugging Face sind vorhanden. Spezielle Spiegel fehlen. |
| m3u8-resolver@cocolight | Kernfunktion | Hls.cs | M3U8-Listen in Varianten und verfügbare Segmente auflösen. |
| musicdl@musicdl | Offen | SearchMedia.cs | Musikfilter sind vorhanden. Der Zugriff auf die anbieterspezifischen Titel des Plugins fehlt. |
| myderr@quark-share | Offen | Engine.Accounts.cs | Für Quark fehlen die Dateiliste einer Freigabe und die geprüfte Auflösung der Downloadziele. |

**Schon vorhanden.** Browserübergabe, passives FTPS und getrennte Spuren bei HLS-Aufnahmen sind vorhanden.

**Nächste Schritte.** Die Auftragskennung vom Browser bis zum Fertigstatus sichtbar machen. Steuer- und Datenkanal getrennt mit Routennachweis versehen. Einen HLS-Prüfpunkt an Playlist, Initialisierungssegment und Spur binden und bei Änderungen verwerfen.

**Prüffall.** Eine simulierte neue Initialisierungsdatei mit gleich bleibender Segmentnummer wird erkannt. Bei fehlender geschützter Datenroute wird kein direkter FTPS-Versuch gestartet.

**Eigene Module** · `src/Core/Ftp.cs` · `src/Core/Hls.cs`

**Quellen** · [capture.rs · CAPTURE_WORK_BUDGET](https://github.com/zerx-lab/FluxDown/blob/649ef0f33978bf0b94acb5e793039e91be08eede/native/agent/src/capture.rs#L33) · [ftp_downloader.rs · passive_stream_builder](https://github.com/zerx-lab/FluxDown/blob/649ef0f33978bf0b94acb5e793039e91be08eede/native/engine/src/ftp_downloader.rs#L228) · [resume.rs · parse_resume_checkpoint](https://github.com/zerx-lab/FluxDown/blob/649ef0f33978bf0b94acb5e793039e91be08eede/native/engine/src/hls_downloader/resume.rs#L11) · [v0.6.14 · CaptureTransaction](https://github.com/zerx-lab/FluxDown/blob/66fb030eeb7bc819a00c0f6ac1a049365d6f1e86/native/agent/src/capture.rs#L118)

<a id="app-11"></a>
### 11 · imFile Desktop · Auswahl über mehrere Engines

**Projektcode · ausgewählte Module**  
imFile hält ausgewählte Aufträge und die gerade betrachtete Engine-ID getrennt. Die Oberfläche ordnet eD2k-Einträge und andere Transfers gemeinsamen Reitern zu.

**Verbindungen**

Die Oberfläche trennt Engine-Steuerung und Transferzustand. Tracker, Kad-Erstkontakte und eD2k-Serverlisten haben eigene Felder. RPC ist keine Datei- oder Peerquelle.

**Funktionen der Referenz**

- Backend pro Auftrag zeigen
- Torrent/Bereichsabruf gezielt wählen
- Auflösungen und Tracker-Änderungen zuerst vergleichen
- Vorgaben und laufenden Zustand getrennt halten.

**Direkt wählbare Vorlagen**

- `max-concurrent-downloads` → 5 gleichzeitige Downloads · `Parallel`
- `max-overall-download-limit` → Kein gemeinsames Limit · `DownloadLimitKiB`
- `auto-file-renaming` → Gleiche Dateinamen umbenennen · `FileCollision`
- `remote-time` → Serverzeit an · `HttpUseServerFileTime`
- `continue` → Geprüfte Wiederaufnahme an · `HttpResume`
- `seed-ratio` → Seeding-Ziel 200 % · `TorrentAutoSeedRatioPercent`
- `enable-peer-exchange` → PEX an · `TorrentPeerExchange`
- `enable-dht` → DHT an · `TorrentDht`

**Schon vorhanden.** MultiTunnelDL führt verschiedene Protokolle in einer Liste mit eigenen IDs und zentralen Aktionen.

**Nächste Schritte.** Mehrfachaktionen nach Fähigkeiten aufteilen. Vorab zeigen, wer pausieren, fortsetzen oder nur entfernt werden kann. Externe IDs zusammen mit dem Client speichern und nach dessen Neustart erneut zuordnen. Fremde Datenbanken nur lesend importieren.

**Prüffall.** Zwei externe Clients melden dieselbe numerische ID. Nur der gewählte Auftrag wird pausiert. Ein nicht unterstützter Vorgang erhält einen eigenen Rückgabestatus.

**Eigene Module** · `src/Core/Engine.Tasks.cs` · `src/Core/Services.TorrentClients.cs`

**Quellen** · [EngineClient.js · changeGlobalOption](https://github.com/imfile-io/imfile-desktop/blob/205c744cd04e1c0257ff94bd01b1175f6b319a77/src/main/core/EngineClient.js#L55) · [task.js · UPDATE_SELECTED_TASK_KEY_LIST](https://github.com/imfile-io/imfile-desktop/blob/205c744cd04e1c0257ff94bd01b1175f6b319a77/src/renderer/store/modules/task.js#L97) · [ConfigManager.js · setSystemConfig](https://github.com/imfile-io/imfile-desktop/blob/205c744cd04e1c0257ff94bd01b1175f6b319a77/src/main/core/ConfigManager.js#L179)

<a id="app-12"></a>
### 12 · GeZi-downloader · Cloud-Links mit Ablaufdatum

**Projektcode · ausgewählte Module**  
GeZi trennt die Auflösung einer Quark-Freigabe von der segmentierten Übertragung. Der Downloader prüft bei einem erneuerten Link Länge und Bereichsvalidator.

**Verbindungen**

Ein Freigabelink kann vor dem Dateitransfer eine zeitlich begrenzte Sitzung erfordern. Die lokale .NET-Konfiguration regelt außerdem Laufzeit und Assembly-Bindungen.

**Funktionen der Referenz**

- Freigabe auflösen
- Nur ausgewählte Unterordner übernehmen
- Ablauf beobachten
- Erneuten Abruf nur bei übereinstimmender Datei fortsetzen.
- Die .NET-Methoden weisen unter anderem auf Segmentplanung, Pufferung, Wiederaufnahme, QR-Anmeldung sowie getrennte Anbieteradapter für Quark, UC, Aliyun und Xunlei hin.

**Schon vorhanden.** Öffentliche Direktlinks, Konten und Dateiauswahl für eigene Erweiterungen existieren. Quark ist ein vorgesehener Adapter.

**Nächste Schritte.** Freigaben als Ordnerbaum mit stabiler Datei-ID, Pfad, Größe und Gültigkeitsdauer darstellen. Ein abgelaufenes Ziel genau einmal über dieselbe Konto- und Datei-ID erneuern. Änderungen an Länge oder Validator verhindern das Anhängen.

**Prüffall.** Eine simulierte erneuerte URL mit anderer Größe stoppt am letzten sicheren Prüfpunkt. Identische Inhalte werden ohne zweite Bibliotheksdatei fortgesetzt.

**Eigene Module** · `src/Core/Accounts.FileProviders.cs` · `src/Core/HttpRanges.cs`

**Quellen** · [FusionDownloader.cs · LinkLengthMismatchException](https://github.com/huaotem-bot/GeZi-downloader/blob/3fbdc862637c6de8da2e3d5fd22b66d237721ec8/src/GeZi.DownloadEngine/Fusion/FusionDownloader.cs#L927) · [QuarkClient.ShareLinks.cs · TryReResolveShareTokenAsync](https://github.com/huaotem-bot/GeZi-downloader/blob/3fbdc862637c6de8da2e3d5fd22b66d237721ec8/src/GeZi.Providers/Quark/QuarkClient.ShareLinks.cs#L93)

<a id="app-13"></a>
### 13 · Varia · Originalton und geplante Medienjobs

**Projektcode · ausgewählte Module**  
Varia v2026.11.16 ordnet Ton- und Videovarianten einander zu und unterscheidet Ursachen für Pausen. Die eigene Funktion is_original_audio_track ist im verglichenen Entwicklungszweig vorhanden. In der geprüften Release-Datei fehlt sie.

**Verbindungen**

Medienauflösung und Download sind getrennt steuerbar. Konfigurationen unterscheiden lokale Verarbeitung, Remote-Zugang, Segmentzahl und verfügbare Torrent-Funktionen.

**Funktionen der Referenz**

- Originalton und weitere Audiospuren wählen
- Zeitplan und minimale Bandbreite kombinieren
- Archivvorschau und bewusste Entscheidung über verbleibende Dateien.

**Direkt wählbare Vorlagen**

- `download_segments` → 5 HTTP-Verbindungen je Datei · `HttpConnections`

**Schon vorhanden.** HLS, DASH, Tonwahl, FFmpeg und Zeitplanung sind integriert.

**Nächste Schritte.** Im Medienprofil Originalton, bevorzugte Sprache, reines Audio, Format und Zielqualität speichern. Den Grund jeder Pause anzeigen. Bei fehlender Wunschsprache vor der Aufnahme eine Alternative anbieten und die Auswahl protokollieren.

**Prüffall.** Eine künstliche Playlist enthält Synchronfassung und Originalton. Das Profil wählt die Originalspur, eine manuell pausierte Aufgabe bleibt beim Freiwerden eines Platzes gestoppt.

**Eigene Module** · `src/Core/Hls.cs` · `src/Core/Engine.YouTube.cs`

**Quellen** · [thread.py · paused_because_exceeds_limit](https://github.com/giantpinkrobots/varia/blob/ab1f0808e8379526dc7cb48cfc21a2c0ab607249/src/download/thread.py#L56) · [scheduler.py · schedule_downloads](https://github.com/giantpinkrobots/varia/blob/ab1f0808e8379526dc7cb48cfc21a2c0ab607249/src/download/scheduler.py#L5) · [videos.py · is_original_audio_track](https://github.com/giantpinkrobots/varia/blob/ab1f0808e8379526dc7cb48cfc21a2c0ab607249/src/download/videos.py#L36) · [v2026.11.16 · audio_formats](https://github.com/giantpinkrobots/varia/blob/85cf3cb13d28dc0edc5ef203201d57273c68f7a8/src/download/videos.py#L198)

<a id="app-14"></a>
### 14 · hydra · Langsame Abschnitte und Spiegel

**Projektcode · ausgewählte Module**  
Hydra teilt offene Bereiche dynamisch auf und begrenzt Reparaturen je Durchlauf. Der HLS-Zweig unterscheidet eingebetteten und separaten Ton.

**Verbindungen**

Downloadkern, Browser-Host und WebAssembly-Module haben verschiedene Aufgaben. Die geprüften Modularten betreffen Torrent und Video. Rechte und Speichergrenzen stehen im Manifest.

**Funktionen der Referenz**

- Segmenttempo beobachten
- Langsame Abschnitte auf gleichwertige Spiegel umplanen
- Modulansprüche und Version darstellen
- Keine ungeprüfte Erweiterung ausführen.

**Direkt wählbare Vorlagen**

- `settings.monitor_clipboard` → Linkvorschläge aus · `ClipboardSuggestions`

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| hydra.torrent | Kernfunktion | Torrent.cs | Torrent-Metadaten, Dateiauswahl und Stückprüfung im eigenen Client. |
| hydra.youtube | Teilweise | Engine.YouTube.cs | YouTube-Link und Formatwahl sind angebunden. Die Optionsgleichheit ist ungeprüft. |

**Schon vorhanden.** Teilbereiche, adaptive Parallelgrenzen, HLS und Quellenwechsel sind vorhanden.

**Nächste Schritte.** Zeit und Restmenge pro Abschnitt anzeigen. Einen langsamen Bereich erst nach mehreren Messungen neu verteilen, den bereits geschriebenen Anteil behalten und verspätete Antworten verwerfen. Für HLS die Herkunft der Audiospur kennzeichnen.

**Prüffall.** Ein langsamer Spiegel liefert nach der Neuverteilung verspätet Daten. Jeder Bereich wird genau einmal bestätigt. Eingebetteter Ton erzeugt keine zweite Tonspur.

**Eigene Module** · `src/Core/HttpRanges.cs` · `src/Core/Engine.Metalink.cs`

**Quellen** · [sched.rs · STEAL_QUANTUM](https://github.com/ja7ad/hydra/blob/63cbf21d95723b6e9c2bf4d6b6da1fbfc904749c/crates/hydra-core/src/sched.rs#L14) · [http.rs · content_range_total_is_the_size_fallback](https://github.com/ja7ad/hydra/blob/63cbf21d95723b6e9c2bf4d6b6da1fbfc904749c/crates/hydra-net/src/http.rs#L3422) · [hls.rs · in_band_audio_is_not_fetched_as_a_second_track](https://github.com/ja7ad/hydra/blob/63cbf21d95723b6e9c2bf4d6b6da1fbfc904749c/crates/hydra-stream/src/hls.rs#L2449)

<a id="app-15"></a>
### 15 · PikaTorrent · Wiedergabe geprüfter Stücke

**Projektcode · ausgewählte Module**  
PikaTorrent wartet vor der Ausgabe eines Dateibereichs auf passende Torrentstücke. Der Player verwaltet Puffer und Untertitel separat.

**Verbindungen**

Die Torrent-Sitzung erhält Metadaten und verifiziert Stücke. Erst zusammenhängende geprüfte Abschnitte sind eine geeignete Grundlage für eine Wiedergabe.

**Funktionen der Referenz**

- Dateien priorisieren
- Abspielbaren Bereich und Puffer markieren
- Sprungziele an Stückgrenzen planen
- Status von lokaler Datei und Schwarm trennen.

**Schon vorhanden.** Dateiauswahl, Stückprüfung und lokaler Player existieren. Wiedergabe aus unvollständigen Torrents ist noch offen.

**Nächste Schritte.** Einen Lesebereich um die Abspielposition priorisieren. Nach einem Sprung die frühere Priorität zurücksetzen. Nur geprüfte Bytes ausliefern und die Wiedergabe bei einer Lücke mit Zeitangabe pausieren. Keine öffentliche Streaming-Schnittstelle öffnen.

**Prüffall.** Ein Sprung trifft ein beschädigtes Stück. Der Player wartet auf dessen erneute Prüfung. Abbrechen stellt die ursprüngliche Stückpriorität wieder her.

**Eigene Module** · `src/Core/Engine.TorrentFileStatus.cs` · `src/Core/Torrent.Parallel.cs`

**Quellen** · [streaming_server.dart · _waitForPieces](https://github.com/G-Ray/pikatorrent/blob/7fa3cced9e0dd15778c8d55474f0a3165c8c6cca/app/lib/utils/streaming_server.dart#L94) · [torrent_player.dart · setSubtitleTrack](https://github.com/G-Ray/pikatorrent/blob/7fa3cced9e0dd15778c8d55474f0a3165c8c6cca/app/lib/widgets/torrent_player/torrent_player.dart#L164)

<a id="app-16"></a>
### 16 · aria2-next · Einheitliches Aufgabenmodell für Web und Kad

**Projektcode · ausgewählte Module**  
aria2-next führt HTTP-Aufgaben und eD2k-Übertragungen getrennt und pflegt eigene Kad-Kontakte. Die ausführbare Datei ist ein eigener Programmzweig.

**Verbindungen**

Webspiegel und Kad-Kontakte benötigen unterschiedliche Identitäts- und Prüfverfahren. Die Projektquellen enthalten eine eigene Kad-Komponente.

**Funktionen der Referenz**

- Gemeinsamer Auftragszustand mit getrennter Hashart
- Warteschlange und Wiederaufnahme
- Fehler bei Server, Peer und lokaler Datei unterscheidbar machen.

**Schon vorhanden.** HTTP, eD2k, Kad und Quellenansicht existieren in der eigenen Engine.

**Nächste Schritte.** Herkunft, Datum und Bestätigungsgrad von Kad-Kontakten anzeigen. Bei gleichnamigen HTTP- und eD2k-Funden zunächst Hinweise gruppieren. Erst bei nachgewiesener Dateigleichheit denselben Bibliothekseintrag zuordnen. Ein RPC-Adapter bekommt einen eigenen Namensraum.

**Prüffall.** Gleicher Name und gleiche Länge bei anderen Bytes bleiben getrennt. Ein identischer Inhalt erhält zwei bestätigte Quellen und behält seine Ursprungskennung.

**Eigene Module** · `src/Core/Engine.Ed2k.cs` · `src/Core/Engine.ContentSlots.cs`

**Quellen** · [Ed2kTask.cc · modificationTime](https://github.com/AnInsomniacy/aria2-next/blob/86d0a1b18eb0637bf299ac45b37952b34ddff038/src/ed2k/Ed2kTask.cc#L38) · [KadRouting.cc · sameEndpoint](https://github.com/AnInsomniacy/aria2-next/blob/86d0a1b18eb0637bf299ac45b37952b34ddff038/src/ed2k/KadRouting.cc#L26) · [HttpTask.cc · extensionFor](https://github.com/AnInsomniacy/aria2-next/blob/86d0a1b18eb0637bf299ac45b37952b34ddff038/src/http/HttpTask.cc#L38)

<a id="app-17"></a>
### 17 · YunGet · Mehrere Cloud-Konten und Quoten

**Projektcode · ausgewählte Module**  
YunGet kapselt externe Laufwerke mit Listen- und Kontoinformationen. Die Transferverwaltung verarbeitet Ereignisse und eigene Verbindungsstatistiken.

**Verbindungen**

Die Quellenliste verweist auf einen Erweiterungsindex. Ein Katalogeintrag belegt weder eine installierte Erweiterung noch einen angemeldeten Anbieter.

**Funktionen der Referenz**

- Mehrere Anbieterprofile und getrennte Quoten
- Unterordner als Paket wählen
- Wiederaufnahme je Datei
- Ablauf von Freigaben und Ratenbegrenzung getrennt melden.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| Plugin-Index | Einordnung | Engine.PluginPackages.cs | Verzeichnis verfügbarer Plugins. Es belegt keine lokale Installation oder Aktivierung eines einzelnen Moduls. |

**Schon vorhanden.** Konten, Pakete und Quellenauswahl sind vorhanden. Die betreffenden Cloud-Anbieter müssen einzeln eingerichtet werden.

**Nächste Schritte.** Bei jedem Konto belegten und verfügbaren Speicher mit Zeitstempel zeigen. Ordner seitenweise nachladen, die Auswahl über Seiten hinweg behalten und gleichnamige Dateien anhand der Konto- und Objektkennung trennen. Drosselung je Anbieter ausweisen.

**Prüffall.** Eine Seite mit wiederholtem Fortsetzungsschlüssel beendet das Blättern. Ein erschöpftes Konto blockiert keine Datei aus einem zweiten Konto.

**Eigene Module** · `src/Core/Engine.Accounts.cs` · `src/Core/Engine.PluginFileReviews.cs`

**Quellen** · [TurboDownloadManager.kt · connectionSummary](https://github.com/jiayuxuan123/YunGet/blob/a1748d452efb218092c9207f15f372a606cb0407/app/src/main/kotlin/com/yunget/app/data/download/TurboDownloadManager.kt#L76) · [NativeExternalDriveApis.kt · fetchUserAndQuota](https://github.com/jiayuxuan123/YunGet/blob/a1748d452efb218092c9207f15f372a606cb0407/core/src/main/kotlin/com/yunget/app/data/network/NativeExternalDriveApis.kt#L326)

<a id="app-18"></a>
### 18 · Ketch · Stückpriorität und parallele Endphase

**Projektcode · ausgewählte Module**  
Ketch enthält getrennte Steuerungen für Torrent v1 und v2. Der Stückplaner behandelt die letzten ausstehenden Blöcke als eigene Phase.

**Verbindungen**

Lokaler Browser-Host, Proxy, Transport und Trackerlisten sind getrennte Ebenen. Zwei Dateien mit gleichen Trackern können zu einer Liste zusammengeführt werden.

**Funktionen der Referenz**

- Lokale Trackerliste prüfen
- Bandbreite je Host und Auftrag
- Verzögerung für Wiederholungen
- Letzte fehlende Teile priorisieren und redundante Übertragung stoppen.

**Direkt wählbare Vorlagen**

- `download.maxConcurrentDownloads` → 4 gleichzeitige Downloads · `Parallel`
- `download.maxConnectionsPerDownload` → 4 HTTP-Verbindungen je Datei · `HttpConnections`
- `torrent.seedRatioPercent` → Kein Verhältnisziel · `TorrentAutoSeedRatioPercent`

**Schon vorhanden.** V1, V2, Hybrid, Stückprüfung und mehrere Routen werden unterstützt.

**Nächste Schritte.** Die letzten offenen Blöcke, ihre Anfragen und Fristen pro Peer darstellen. Doppelte Anfragen in der Endphase begrenzen und nach dem ersten gültigen Treffer zurücknehmen. Eine Fernansicht soll über stabile Auftragsschlüssel arbeiten.

**Prüffall.** Zwei simulierte Peers liefern denselben letzten Block. Genau eine gültige Antwort zählt. Der Auftrag endet einmal und eine verspätete Antwort verändert die Statistik nicht.

**Eigene Module** · `src/Core/Torrent.Parallel.cs` · `src/Core/Engine.TorrentRoutes.cs`

**Quellen** · [TorrentPieceScheduler.kt · endgame](https://github.com/linroid/Ketch/blob/ca3b6601a137dc35b4e1b2a8c52354042273dc75/library/torrent/src/commonMain/kotlin/com/linroid/ketch/torrent/v1/TorrentPieceScheduler.kt#L30) · [TorrentV2SessionLoop.kt · TorrentV2Swarm](https://github.com/linroid/Ketch/blob/ca3b6601a137dc35b4e1b2a8c52354042273dc75/library/torrent/src/commonMain/kotlin/com/linroid/ketch/torrent/v2/TorrentV2SessionLoop.kt#L64)

<a id="app-19"></a>
### 19 · GDownload · Browser-Auftragsmodell und Cloud-Auswahl

**Projektcode · ausgewählte Module**  
GDownload aktualisiert Fortschritt und Fehler als separate Felder im Aufgabenmodell. Der Baidu-Adapter trennt Linkerkennung und Verzeichnisauflistung.

**Verbindungen**

Konfiguration und Backend unterscheiden Websegmente, Torrent-Peers und eD2k. Die Netzlaufwerk-Erweiterungen enthalten eigene URL-Muster, Rechte und Einstellungen.

**Funktionen der Referenz**

- Mehrere Cloud-Auflöser getrennt behandeln
- Browserübergaben als Pakete
- Tracker-, Server- und Kad-Vorschau
- Abgelaufene Sitzungen pro Anbieter melden.

**Direkt wählbare Vorlagen**

- `remote-time` → Serverzeit an · `HttpUseServerFileTime`
- `enable-peer-exchange` → PEX an · `TorrentPeerExchange`
- `enable-dht` → DHT an · `TorrentDht`

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| aliyundrive-netdisk | Offen | Engine.Accounts.cs | Aliyun-Drive-Freigaben auflisten und freigegebene Einzeldateien auswählen fehlt. |
| baidu-netdisk | Offen | Engine.Accounts.cs | Baidu-Netdisk-Freigaben samt Zugangsprüfung und Ordnernavigation fehlen. |
| lanzou-netdisk | Offen | Engine.BuiltinResolvers.cs | Lanzou-Kurzlinks und Freigabeseiten brauchen eine eigene Dateivorschau. |
| pan123-netdisk | Offen | Engine.Accounts.cs | 123Pan-Dateibäume und temporäre Downloadlinks sind noch offen. |
| quark-netdisk | Offen | Engine.Accounts.cs | Quark-Ordner und Dateien benötigen denselben Anbieteradapter wie das FluxDown-Modul. |

**Schon vorhanden.** Browseraufträge, Linksammler sowie eD2k- und Gnutella-Suche sind verfügbar.

**Nächste Schritte.** Die gemeinsame Trefferliste um Anbieter, Pfad, verfügbare Aktion und Fehlergrund ergänzen. Für Baidu eine Vorschau mit manueller Anmeldung und seitenweiser Auswahl bauen. Echte Cloud-Dateien erst nach erfolgreicher Prüfung ins Paket aufnehmen.

**Prüffall.** Eine simulierte Freigabe enthält zwei Unterordner mit identischen Namen. Der gewählte Pfad bleibt erhalten. Bei abgelaufener Anmeldung zeigt nur dieser Anbieter eine Rückfrage.

**Eigene Module** · `src/Core/Engine.BrowserCapture.cs` · `src/Core/Engine.LinkFilters.cs`

**Quellen** · [download_task_model.cxx · kTaskErrorCode](https://github.com/cool2528/GDownload/blob/90602f96d6f213b3c7806c3373dc7ec2682661bd/src/App/ui/Browser/download_task_model.cxx#L60) · [baidu_api.js · listShareAll](https://github.com/cool2528/GDownload/blob/90602f96d6f213b3c7806c3373dc7ec2682661bd/plugins/baidu-netdisk/lib/baidu_api.js#L283)

<a id="app-20"></a>
### 20 · rayburst-connect · Browserübergabe mit Bestätigung

**Projektcode · ausgewählte Module**  
Rayburst Connect unterscheidet Medienerkennung, Übergabe und das Beenden des Browserauftrags. Der eigene Client braucht dafür ein eindeutig bestätigtes Ergebnis.

**Verbindungen**

Eine Browsererweiterung kann Aufträge erfassen und an den lokalen Host übergeben. Installation, Erreichbarkeit und bestätigte Übernahme sind verschiedene Zustände.

**Funktionen der Referenz**

- Website-Ausnahme, einmalige Pause und Übergabebeleg
- Bei abgelehnter Übergabe bleibt die Browseraktion erhalten
- Versionskonflikte anzeigen.

**Schon vorhanden.** Die eigene Erweiterung hat Seitenpause, manuelle Auswahl, Browseraufträge und Statusfilter.

**Nächste Schritte.** Für erkannte Medien Bild, Sprache, Ton und Untertitel vor der Übergabe zusammenstellen. Eine einmalige Übergabe-ID und eine bestätigte Desktop-ID anzeigen. Nur nach einer eindeutigen Annahme und bei gewählter Automatik den Browserauftrag ablösen. Berechtigungen je Funktion minimieren.

**Prüffall.** Doppelte Zustellung erzeugt einen Auftrag. Bei Zeitüberschreitung bleibt der Browser zuständig. Eine pausierte Domain übergibt keine Medien automatisch.

**Eigene Module** · `src/Core/Engine.BrowserCapture.cs` · `src/Core/Engine.PageLinks.cs`

**Quellen** · [sniffer.ts · nativeFetch](https://github.com/AnInsomniacy/rayburst-connect/blob/0455ac3de71b8443d10f84d18a8fc578125ccf26/entrypoints/sniffer.ts#L6) · [orchestrator.ts · cancelBrowserDownload](https://github.com/AnInsomniacy/rayburst-connect/blob/0455ac3de71b8443d10f84d18a8fc578125ccf26/lib/download/orchestrator.ts#L278) · [capture.ts · CaptureChunkSchema](https://github.com/AnInsomniacy/rayburst-connect/blob/0455ac3de71b8443d10f84d18a8fc578125ccf26/lib/media/capture.ts#L3)

<a id="app-21"></a>
### 21 · BATorrent · Medienzuordnung und sichtbarer VPN-Status

**Projektcode · ausgewählte Module**  
Bei BATorrent 4.9.0 zeigt activeProfileLabel das ausgewählte VPN-Profil an. Im Entwicklungszweig gibt es zusätzlich die Fundstelle profileLabel. Der Code für Filmdaten und Poster ist separat.

**Verbindungen**

Eine Websteuerung und die eigentlichen Torrent-Verbindungen sind getrennt. Ein lokaler Entdeckungskatalog enthält Medieninformationen und belegt keine funktionierende Schwarmverbindung.

**Funktionen der Referenz**

- Medien und Downloads verbinden
- Quelle und Metadatenherkunft anzeigen
- Tatsächliche Route und Schutzstatus pro Auftrag
- Auswahl vor dem Seeding.

**Schon vorhanden.** Torrentdateien, Medienfilter, Bibliothek, Routen und Statusanzeigen sind vorhanden.

**Nächste Schritte.** Lokale Kartenansicht mit Titel, Jahr, Staffel und Folge anbieten. Poster und fremde Metadaten nur auf Wunsch nachladen. Je Auftrag die gewählte und die bestätigte Route getrennt darstellen. Auf einen fehlenden Nachweis mit einem Wartezustand reagieren.

**Prüffall.** Ohne Zustimmung entstehen keine externen Metadatenanfragen. Bei gleichem Titel und unterschiedlichem Jahr erfolgt keine automatische Zusammenlegung. Ein gespeichertes Profil beweist keine Verbindung.

**Eigene Module** · `src/Core/Engine.MediaLookup.cs` · `src/Core/Engine.RouteUsage.cs`

**Quellen** · [metadataresolver.cpp · queryTmdbMovie](https://github.com/BATorrent-app/BATorrent/blob/4ae7943a288cdb16836461394767caeb6d1d4769/src/services/metadata/metadataresolver.cpp#L336) · [SettingsVpnCard.qml · profileLabel](https://github.com/BATorrent-app/BATorrent/blob/4ae7943a288cdb16836461394767caeb6d1d4769/src/qml/views/SettingsVpnCard.qml#L66) · [v4.9.0 · activeProfileLabel](https://github.com/BATorrent-app/BATorrent/blob/001844f4fd432fefdd11a2bf52e59c86031a1c49/src/qml/views/SettingsVpnCard.qml#L28)

<a id="app-22"></a>
### 22 · gezi-quark-downloader-main · Integrität und Verlauf von Cloud-Dateien

**Projektcode · ausgewählte Module**  
Dieser GeZi-Zweig besitzt einen eigenen Verlauf und eine Integritätsprüfung für verdächtige Teile, Dateisignaturen und ZIP-Prüfsummen.

**Verbindungen**

Freigabe, Dateiauflösung und lokale Streaming-Schnittstelle sind eigene Schritte. Eine lokale Vorschau darf keinen unbestätigten Serverstart erzwingen.

**Funktionen der Referenz**

- Kurzlebige Direktlinks erneuern
- Vorschau nur auf Anforderung
- Größe und Hash bei Fortsetzung prüfen
- Fortschritt pro Datei und pro Paket erhalten.
- Das eigene GeZi.Core-Modul dieser Ausgabe enthält Einträge für Quark, UC, GitHub, segmentierte Übertragung und Upload. Bibliotheken mit gleichem Dateinamen anhand ihres Hashs trennen.

**Schon vorhanden.** Bibliothek, Archivbehandlung, SHA-256-Prüfung und Verlauf existieren.

**Nächste Schritte.** Provider-Verlauf und lokale Downloadhistorie über eine stabile Datei-ID verbinden. Bei auffälligen Nullbereichen zunächst nachprüfen. ZIP-Verzeichnis und CRC gesondert melden. Ausschließlich tatsächlich falsche Stücke erneut beziehen.

**Prüffall.** Eine gültige Datei mit großen Nullbereichen bleibt erhalten. Eine verfälschte ZIP-Datei wird markiert. Eine doppelt importierte Freigabe erzeugt keinen zweiten Verlaufsdatensatz.

**Eigene Module** · `src/Core/ArchiveExtraction.cs` · `src/Core/Engine.Library.cs`

**Quellen** · [QuarkClient.cs · RequestCoreAsync](https://github.com/zeroyong/gezi-quark-downloader-main/blob/da4b01edc6a81e622d5374886974dd0815f3803a/src/GeZi.Core/Api/QuarkClient.cs#L96) · [HistoryStore.cs · PersistDedupedShares](https://github.com/zeroyong/gezi-quark-downloader-main/blob/da4b01edc6a81e622d5374886974dd0815f3803a/src/GeZi/HistoryStore.cs#L367) · [IntegrityChecker.cs · VerifyZipCrc](https://github.com/zeroyong/gezi-quark-downloader-main/blob/da4b01edc6a81e622d5374886974dd0815f3803a/src/GeZi.Core/Download/IntegrityChecker.cs#L266)

<a id="app-23"></a>
### 23 · FlameGet · Torrent-Auswahl und Medienprofile

**Projektcode · ausgewählte Module**  
FlameGet kombiniert Torrent-Metadaten, externe Medienwerkzeuge und eine getrennte Ablage der Darstellungseinstellungen.

**Verbindungen**

Videohelfer und Downloadkern werden getrennt konfiguriert. Gespeicherte Einstellungen und Paketvorgaben sind getrennt zu bewerten.

**Funktionen der Referenz**

- Medienprofil je Aufgabe
- Torrent-Inhaltsauswahl
- Untertitel und Audioqualität
- Geschwindigkeit, Fehler und verbleibende Teile protokollieren.

**Direkt wählbare Vorlagen**

- `max_concurrent_downloads` → 1 Download zur Zeit · `Parallel`
- `default_segments` → 8 HTTP-Verbindungen je Datei · `HttpConnections`

**Schon vorhanden.** Metadatenvorschau, Torrent-Dateiauswahl, HLS und DASH sowie das optionale Videomodul sind vorhanden.

**Nächste Schritte.** Im selben Dialog zwischen Dateiauswahl, Video mit Ton und Audioexport wechseln. Eine fehlende lokale Abhängigkeit mit ihrem Einsatz anzeigen. Zielordner und Format als Profil speichern. Anmeldedaten separat halten.

**Prüffall.** Ohne FFmpeg bleibt ein direkter Dateidownload möglich. Ein Audioexport wartet mit konkreter Meldung. Abbrechen der Metadatenvorschau erzeugt keine Freigabe.

**Eigene Module** · `src/Core/Engine.YouTube.cs` · `src/Core/Engine.TaskStatistics.cs`

**Quellen** · [downloader.py · manage_torrent_metadata](https://github.com/C-Yassin/FlameGet/blob/40673fbd627d08b40aafe4a92a35c78e0ae5491c/downloader.py#L644) · [SaveManager.py · load_css](https://github.com/C-Yassin/FlameGet/blob/40673fbd627d08b40aafe4a92a35c78e0ae5491c/SaveManager.py#L31)

<a id="app-24"></a>
### 24 · Apocalipse Download Manager · Wiederanlauf und bestätigte Freigaben

**Projektcode · ausgewählte Module**  
Apocalipse führt einen Nachweis für die Fortsetzung einer Datei und trennt geeignete eD2k-Freigaben vom Zustand der Veröffentlichung.

**Verbindungen**

Kad speichert JSON-Kontakte mit getrennten TCP- und UDP-Feldern. Die zusätzliche DHT-Textdatei gehört zu einem anderen Kontaktformat. Metalink nennt Spiegel und Prüfdaten.

**Funktionen der Referenz**

- Kad-JSON über den expliziten Import auswählen
- Protokolle getrennt halten
- Spiegelwechsel mit Prüfsumme
- Freigabe erst nach vollständiger lokaler Prüfung.

**Direkt wählbare Vorlagen**

- `max_active_downloads` → 3 gleichzeitige Downloads · `Parallel`
- `capture_clipboard` → Linkvorschläge aus · `ClipboardSuggestions`

**Schon vorhanden.** Auftragswiederaufnahme, eD2k-Liste und Netzplätze je Datei sind vorhanden.

**Nächste Schritte.** Pro Netz die Zustände ausgewählt, lokal vorbereitet, angekündigt und durch Gegenstelle belegt anzeigen. Unterbrochene Aufträge anhand des Journals prüfen. Bei Widerruf nur den entsprechenden Netzplatz lösen. Die Browserübergabe soll dieselbe Inhaltskennung wiederfinden.

**Prüffall.** Nach einem simulierten Absturz bleibt eine vorbereitete Datei unveröffentlicht. Ein zweiter Aufruf erzeugt keine Doppelmeldung. Widerruf lässt die Originaldatei bestehen.

**Eigene Module** · `src/Core/Engine.Ed2kPublications.cs` · `src/Core/Engine.ContentSlots.cs`

**Quellen** · [shares.rs · set_published](https://github.com/linuxhell/apocalipse-download-manager/blob/270e3391c46ed49fd301bcbcaba0ecbb775c882f/apps/desktop/src-tauri/src/ed2k_ui/shares.rs#L345) · [download.rs · persist_single_resume_journal](https://github.com/linuxhell/apocalipse-download-manager/blob/270e3391c46ed49fd301bcbcaba0ecbb775c882f/crates/apocalipse-core/src/download.rs#L867) · [ed2k.js · renderResults](https://github.com/linuxhell/apocalipse-download-manager/blob/270e3391c46ed49fd301bcbcaba0ecbb775c882f/apps/desktop/ui/ed2k.js#L148)

<a id="app-25"></a>
### 25 · Napster Music Community · Treffer, Räume und Dateitypen

**Serververgleich · OpenNap**  
Die historische OpenNap-Gegenstelle verwaltet Kanalmitglieder und Downloadanfragen separat. Die Musikfelder des Napster-Clients sind nur eine mögliche Ansicht.

**Verbindungen**

Der zentrale Server vermittelt Suche und Teilnehmer. Der Dateikanal entsteht gesondert zwischen Clients. Der Quellvergleich bezieht sich auf OpenNap.

**Funktionen der Referenz**

- Titel, Interpret, Bitrate und weitere Dateitypen
- Kanäle und private Nachrichten
- Quellenstatus und Warteschlange
- Bytevergleich mit unabhängigem Client.

**Schon vorhanden.** Die eigene OpenNap-Suche, der Server, Freigaben und Chat sind vorhanden.

**Nächste Schritte.** Neben Interpret, Album und Bitrate auch Sprache, Folge, Auflösung, Dateityp und Größe anbieten. Pro Treffer Quelle und Warteposition einblenden. Räume mit Thema, Mitgliedern und privatem Antwortziel vom Dateitransfer trennen.

**Prüffall.** Eine Datei ohne Musikfelder bleibt unter „Alle Dateien“ auffindbar. Ein Wechsel des Raums ändert das Dateiziel nicht. Eine ausstehende Zusage gilt als wartend.

**Eigene Module** · `src/Core/OpenNapRoomPresence.cs` · `src/Core/Engine.OpenNap.cs`

**Quellen** · [channel.c · find_chanuser](https://github.com/sbcas/opennap/blob/eb3e2866adc55a1e8876a92e5055d5fa35a013d4/channel.c#L369) · [download.c · transfer_count_wrapper](https://github.com/sbcas/opennap/blob/eb3e2866adc55a1e8876a92e5055d5fa35a013d4/download.c#L125)

<a id="app-26"></a>
### 26 · OpenNap · Quellensuche und Wiederaufnahme

**Historische OpenNap-Implementierung**  
OpenNap vermittelt Suchanfragen und verwendet Dateiinformationen für einen gesonderten Wiederaufnahmeweg. Die eigentlichen Datei-Bytes stammen von der Gegenstelle.

**Verbindungen**

Der Server verwaltet Anmeldungen, Freigabeindex, Suche und Räume. Ein gelisteter Treffer beweist keinen erfolgreichen Transfer.

**Funktionen der Referenz**

- Registrierung und Wiederanmeldung
- Mehrere Räume
- Suchfilter für alle Medien
- Fehler und Wartezeiten je Gegenstelle.

**Schon vorhanden.** Der eigene Server und lokale Dateiübertragungen sind vorhanden. Eine unabhängige Gegenstelle bleibt ein separater Nachweis.

**Nächste Schritte.** Bei einer Unterbrechung den letzten bestätigten Bereich speichern. Eine Ersatzquelle nur nach Identitätsprüfung übernehmen. Den Raumstatus und die Warteposition bei erneutem Verbindungsaufbau getrennt laden.

**Prüffall.** Eine simulierte Gegenstelle bietet unter demselben Namen eine andere Länge an. Fortsetzen bleibt blockiert. Bei korrekter Quelle stimmt anschließend die gesamte Datei bytegenau.

**Eigene Module** · `src/Core/OpenNapServer.cs` · `src/Core/OpenNapFileVerification.cs`

**Quellen** · [search.c · search_callback](https://github.com/sbcas/opennap/blob/eb3e2866adc55a1e8876a92e5055d5fa35a013d4/search.c#L53) · [resume.c · fsize](https://github.com/sbcas/opennap/blob/eb3e2866adc55a1e8876a92e5055d5fa35a013d4/resume.c#L19)

<a id="app-27"></a>
### 27 · WinMX · WPN-Suchreiter und reservierte Plätze

**Unabhängiger WPN-Client**  
Die freie WPN-Implementierung kennt Suchgrenzen, Wartezeiten und reservierte Uploadplätze. OpenNap und WPN verwenden getrennte Abläufe.

**Verbindungen**

Das historische WPN unterscheidet Primär- und Sekundärknoten. Die oledlg-Vorgaben enthalten Cache-Hosts. OpenNap-Servergruppen werden getrennt gepflegt.

**Funktionen der Referenz**

- WSX-Vorschau, Servergruppen und filterbare Kanäle
- Suchreiter und Hashgruppen
- Transfer, Veröffentlichung und Chat einzeln prüfen.

**Schon vorhanden.** WPN-Suche, .wsx-Import, Chat und die allgemeine Warteschlange sind vorhanden. Ein ausgewählter Peer-Cache liefert nach manuellem Abruf mögliche Primärknoten. Erst die Auswahl übernimmt einen Knoten. Die gemeinsame Veröffentlichung über WPN bleibt offen.

**Nächste Schritte.** Suchreiter mit Netz, Servergruppe und Restwartezeit versehen. Hashgruppen mit Quellen pro Variante aufklappen. Reservierung, laufende Übertragung und Ablauf getrennt in der Uploadliste darstellen. Keinen Treffer aus WPN als OpenNap-Quelle ausgeben.

**Prüffall.** Eine begrenzte Suche wartet bis zum angegebenen Zeitpunkt. Eine nicht angenommene Reservierung wird freigegeben. Zwei angeblich identische Treffer mit unterschiedlichen Bytes bleiben Hinweise.

**Eigene Module** · `src/Core/Engine.WinMxWpn.cs` · `src/Core/Engine.WinMxWsx.cs`

**Quellen** · [search.rs · SearchLimiter](https://github.com/M0Rf30/wpnp/blob/2f616857939943d2b3b736c90198ba62943ab3d3/crates/wpnp-net/src/secondary/search.rs#L87) · [manager.rs · resume_download](https://github.com/M0Rf30/wpnp/blob/2f616857939943d2b3b736c90198ba62943ab3d3/crates/wpnp-transfer/src/manager.rs#L524) · [sched.rs · RESTART_GRACE](https://github.com/M0Rf30/wpnp/blob/2f616857939943d2b3b736c90198ba62943ab3d3/crates/wpnp-transfer/src/upload/sched.rs#L26)

<a id="app-28"></a>
### 28 · Ares Galaxy · Datei-, Raumlinks und virtuelle Ordner

**Pascal-Quellspiegel**  
Die Pascal-Quellen behandeln Hashlinks, manuelle Ordnerauswahl und den Zustand angefangener Downloads getrennt.

**Verbindungen**

Ares trennt Supernodes, eigene DHT-Kontakte und Mainline-Kontakte. Datei- und Chatlinks benötigen jeweils eine andere Verarbeitung.

**Funktionen der Referenz**

- Virtuelle Ordner, Vorschau, Quellenzahl
- arlnk-Typ prüfen
- Unabhängige Mehrquellenübertragung
- Freigabezustand je Datei.

**Schon vorhanden.** Datei- und Raumlinks, Supernode, Download und Chat haben eigene Module. Ausgewählte Ares-DHT-Kontakte lassen sich einzeln nach weiteren Knoten oder Quellen zum SHA-1 eines Dateilinks fragen. Die netzübergreifende Freigabe an Ares ist offen.

**Nächste Schritte.** Vor dem Öffnen den Linktyp und das vorgesehene Ziel anzeigen. Die Bibliothek nach Typ, Serie, Autor oder Interpret gruppieren, ohne die Dateien zu verschieben. Upload nur für bewusst gewählte Einzeldateien mit bestätigter Inhaltskennung freigeben.

**Prüffall.** Ein Raumlink öffnet keine Datei. Eine Kategoriewahl verändert keinen Pfad. Das Entfernen aus der Freigabe lässt die lokale Datei bestehen.

**Eigene Module** · `src/Core/AresLink.cs` · `src/Core/Engine.Ares.cs`

**Quellen** · [helper_hashlinks.pas · export_hashlink](https://github.com/CWBudde/AresGalaxy/blob/b6136fd50c80f73be3115b315bb15bbbf9d1b528/helper_hashlinks.pas#L33) · [helper_manual_share.pas · cambiato_manual_folder_share](https://github.com/CWBudde/AresGalaxy/blob/b6136fd50c80f73be3115b315bb15bbbf9d1b528/helper_manual_share.pas#L293) · [helper_download_disk.pas · resuming](https://github.com/CWBudde/AresGalaxy/blob/b6136fd50c80f73be3115b315bb15bbbf9d1b528/helper_download_disk.pas#L22)

<a id="app-29"></a>
### 29 · KaZaA P2P · Neuer KaZaA-Client mit eigenem Netz

**Lokaler Paketcode · kein bestätigtes Originalrepository**  
Das untersuchte Paket p2p-file-network 0.5.0 enthält SharedFoldersService, JournalPersistService und TorrentExportService. Es nutzt HyperDHT, Hyperswarm und Protomux. Ein FastTrack-Adapter deckt dieses Netz nicht ab.

**Verbindungen**

Das lokale Electron-Paket enthält Bibliotheken für Hyperswarm und HyperDHT. Daraus lässt sich kein Zugang zum historischen FastTrack ableiten.

**Funktionen der Referenz**

- Moderne Freigaben über eine separate Identität behandeln
- Beitritt und lokale Verfügbarkeit unterscheiden
- Gleichheit ganzer Ordner prüfen
- Keine Übernahme fremder Schlüssel.

**Schon vorhanden.** Torrent-Erzeugung, Bibliothek und Inhaltskennungen sind nutzbar. Eine kompatible Verbindung zum konkreten modernen KaZaA-Client ist nicht belegt.

**Nächste Schritte.** Den modernen Client als eigenständigen Eintrag führen. Zuerst lokale Exportformate und Torrent-Metadaten prüfen. Einen eigenen Netzadapter nur mit dokumentierter Gegenstelle entwickeln. Signatur, Dateihash und Freigabezustand getrennt ausweisen.

**Prüffall.** Ein exportierter Torrent passt nur nach Stückprüfung zur vorhandenen Datei. Ein HyperDHT-Hinweis erzeugt weder einen bestätigten FastTrack-Platz noch eine Veröffentlichung.

**Eigene Module** · `src/Core/Engine.CreateTorrent.cs` · `src/Core/Engine.ContentIdentity.cs`

<a id="app-30"></a>
### 30 · Kazaa Media Desktop · FastTrack als eigenes Protokoll

**Protokollvergleich · giFT-FastTrack**  
Die freie giFT-Implementierung trennt Suche, quellenspezifischen Download und Anmeldung der Freigaben. Sie ist ein Vergleich zum historischen Client.

**Verbindungen**

Das historische KaZaA nutzt FastTrack-Supernodes zur Vermittlung. Die Projektverweise zeigen einen unabhängigen Protokollvergleich. Der Promotionsverweis ist kein Client.

**Funktionen der Referenz**

- Suche nach Sprache, Format und Qualität
- Knotenherkunft, Verbindungszustand und Transferfortschritt
- Freigabe und Upload als eigenständige Abnahme.

**Schon vorhanden.** FastTrack hat einen eigenen Adapter und Dialog. Im gemeinsamen Netzdialog fehlt der native Upload.

**Nächste Schritte.** Supernode, Suchkennung, Wartestatus und ausgehandelte Quelle im Detail anzeigen. Die historische Dateikennung nur als Suchhinweis verwenden. Registrierung und Widerruf erst nach eigener Byteprüfung und expliziter Auswahl zulassen.

**Prüffall.** Ein gleichlautender Fund mit anderer Prüfsumme bleibt getrennt. Eine verlorene Gegenstelle steht auf „Wartet“. Erst eine bestätigte Meldung ändert den Veröffentlichungsstatus.

**Eigene Module** · `src/Core/FastTrackSupernode.cs` · `src/Core/FastTrackDownload.cs`

**Quellen** · [fst_search.c · fst_giftcb_search](https://github.com/BackupTheBerlios/gift-fasttrack/blob/a647525f2221e009dbf4018c157af4582e01eda9/giFT-FastTrack/src/fst_search.c#L32) · [fst_download.c · download_client_callback](https://github.com/BackupTheBerlios/gift-fasttrack/blob/a647525f2221e009dbf4018c157af4582e01eda9/giFT-FastTrack/src/fst_download.c#L23) · [fst_share.c · share_register_file](https://github.com/BackupTheBerlios/gift-fasttrack/blob/a647525f2221e009dbf4018c157af4582e01eda9/giFT-FastTrack/src/fst_share.c#L34)

<a id="app-31"></a>
### 31 · K-Lite · K-Sig-, DAT- und Listenimport

**Lokale Werkzeuge · kein bestätigter Originalquellcode**  
K-Sig, KDat, AVIPreview und die Listenpflege sind im untersuchten Paket getrennte Werkzeuge. Für deren Originalquellcode fehlt ein belastbarer Nachweis.

**Verbindungen**

K-Lite enthält neben Client und Hilfsprogrammen Registry-Vorlagen und Aktualisierungsadressen. Eine ausgelieferte REG-Datei beweist keine aktive Registry-Einstellung.

**Funktionen der Referenz**

- K-Sig und DAT vorprüfen
- Knotenlisten vergleichen
- Quellengruppen, Auftragssteuerung und Importvorschau
- Ungeklärte Binärfelder nicht automatisch verwenden.

**Schon vorhanden.** Für K-Sig-Exporte und DAT existiert bereits eine Vorschau mit Prüfsummen. Beim DAT-Import werden Metadaten und Dateiende geprüft.

**Nächste Schritte.** Den Prüfumfang und die noch ungeprüften Datenabschnitte direkt neben dem Importknopf erklären. Bei Listen Herkunft, Änderungen und ungültige Zeilen vor der Übernahme anzeigen. Keine alten Hilfsprogramme starten.

**Prüffall.** Eine verkürzte DAT-Datei erscheint als unvollständig. Der Import verändert das Original nicht. Eine doppelte Signatur erzeugt keinen zweiten aktiven Transfer.

**Eigene Module** · `src/Core/Engine.FastTrackImport.cs` · `src/Core/FastTrackDat.cs`

<a id="app-32"></a>
### 32 · eMule · Upload-Warteschlange und vollständige Quellen

**Community-Quellstand**  
eMule entscheidet in einer eigenen Upload-Warteschlange über neue Plätze. Die Downloadseite verwaltet die Suche nach zusätzlichen Quellen getrennt.

**Verbindungen**

server.met enthält Server. nodes.dat liefert Kad-Kontakte. Die Kad-Suche über UDP und der eigentliche Dateiabruf über TCP haben unterschiedliche Zustände.

**Funktionen der Referenz**

- Beide Listen getrennt prüfen
- Vollständige Quellen und bestätigte Teile
- Dateihash und Teilehashes
- Freigabe, Warteschlange und erreichbarer Upload.

**Schon vorhanden.** eD2k- und Kad-Suche, Teileprüfung, Freigabeliste, Upload-Warteschlange und Kad-Publikation sind im Quellcode vorhanden.

**Nächste Schritte.** Vollständige Quellen, Verfügbarkeit je Teil und aktive Gegenstellen in einer Ansicht zusammenführen. Uploadrang, Wartezeit und gesendete geprüfte Bytes je Datei zeigen. Bei Dateiänderung die Freigabe widerrufen und vor Wiederaufnahme neu prüfen.

**Prüffall.** Eine Datei mit einer fehlenden Teilprüfung erscheint nie als vollständige Quelle. Ein simulierter zweiter Client bekommt nur geprüfte Teile. Änderungen stoppen die Freigabe.

**Eigene Module** · `src/Core/Ed2kUploadQueue.cs` · `src/Core/Engine.Ed2kKadSharing.cs`

**Quellen** · [UploadQueue.cpp · AcceptNewClient](https://github.com/irwir/eMule/blob/88a8c8f2d782849642880ea616cdca60b01bd8c7/UploadQueue.cpp#L424) · [DownloadQueue.cpp · dataGlobGetSources](https://github.com/irwir/eMule/blob/88a8c8f2d782849642880ea616cdca60b01bd8c7/DownloadQueue.cpp#L848) · [SharedFileList.cpp · SetNextPublishTime](https://github.com/irwir/eMule/blob/88a8c8f2d782849642880ea616cdca60b01bd8c7/SharedFileList.cpp#L72)

<a id="app-33"></a>
### 33 · eDonkey · Server und eD2k-Sammlungen

**Protokollvergleich · aMule**  
Der offene Vergleichsclient aMule verwendet eigene Serverobjekte und trennt eD2k-Links von den daraus entstehenden Downloadaufträgen.

**Verbindungen**

eD2k-Links beschreiben Dateinamen, Größe und Hash. Server vermitteln Quellen und die Peers liefern die angeforderten Teile.

**Funktionen der Referenz**

- Sammlungen je Eintrag aufschlüsseln
- Alternative Quellen und Metadaten vergleichen
- Dubletten nach Inhalt
- Kad als getrennten Suchpfad anzeigen.

**Schon vorhanden.** Links, Sammlungen, Server- und Kad-Suche sind verfügbar.

**Nächste Schritte.** Vor dem Import den Typ jedes Eintrags kennzeichnen. Dateieinträge nach Hash und Größe gruppieren. Serverdaten nur separat und nach Bestätigung übernehmen. Eine neue Adresse ersetzt keinen verifizierten Datenbeleg.

**Prüffall.** Eine Sammlung enthält zwei Dateilinks und einen Servereintrag. Ein doppelter Dateihash erscheint einmal mit zwei Hinweisen. Der Server wird durch den Dateiimport nicht aktiviert.

**Eigene Module** · `src/Core/Ed2kCollection.cs` · `src/Core/Ed2kDiscovery.Search.cs`

**Quellen** · [DownloadQueue.cpp · CED2KFileLink](https://github.com/amule-project/amule/blob/6a1105634d81242a581a0f36a7e00379b12a83f3/src/DownloadQueue.cpp#L43) · [Server.cpp · CServer](https://github.com/amule-project/amule/blob/6a1105634d81242a581a0f36a7e00379b12a83f3/src/Server.cpp#L34)

<a id="app-34"></a>
### 34 · LimeWire 4.16.7 · Klassische Suche und Push-Rückverbindungen

**Verwandte Java-Ausgabe · anderer Versionszweig**  
LimeWire trennt die Verarbeitung von Suchanfragen und Rückverbindungen. Die lokal vorhandenen Java-Klassen zeigen dazu eigenständige Download- und Uploadrollen.

**Verbindungen**

Gnutella-Leafs sprechen mit Ultrapeers. Treffer können Rückverbindungen erfordern. Mojito, THEX-Daten und OOB-Antworten sind getrennte Protokollfunktionen.

**Funktionen der Referenz**

- Kategorie links, Treffer und Transfers zusammen
- Push-Status zeigen
- Hashbaum der Datei prüfen
- Bibliotheksfreigaben kontrollieren.

**Schon vorhanden.** Push, Push-Proxy, THEX, Out-of-Band-Treffer, Mojito und Freigaben haben eigene Module. Unabhängige Gegenstellen bleiben gesondert zu prüfen.

**Nächste Schritte.** Links Kategorien und Filter, mittig Treffer und darunter aktive Transfers anordnen. Direkten Pfad, Push, Push-Proxy und Wartezeit getrennt am Treffer zeigen. Suchantworten über Nebenkanäle der ursprünglichen Anfrage zuordnen und doppelte Antworten aussortieren.

**Prüffall.** Ein synthetischer Treffer erreicht die Suche auf zwei Wegen. Eine einzige Datei mit zwei Zustellwegen erscheint. Eine fremde Anfrage-ID verändert die aktive Suche nicht.

**Eigene Module** · `src/Core/Engine.GnutellaPush.cs` · `src/Core/Engine.GnutellaOob.cs`

**Quellen** · [PushManager.java · acceptPushUpload](https://github.com/metapirate/LimeWire-Pirate-Edition/blob/a12327753c0a72b815b5e828dd1be9f39b2b7fc9/components/gnutella-core/src/main/java/com/limegroup/gnutella/PushManager.java#L86) · [StandardMessageRouter.java · respondToQueryRequest](https://github.com/metapirate/LimeWire-Pirate-Edition/blob/a12327753c0a72b815b5e828dd1be9f39b2b7fc9/components/gnutella-core/src/main/java/com/limegroup/gnutella/StandardMessageRouter.java#L318)

<a id="app-35"></a>
### 35 · LimeWire Cloud · Cloud-Link und Ablaufdatum

**Öffentliches Dienstmanifest**  
Das öffentliche LimeWire-Manifest beschreibt einen gehosteten Dienst mit Aktionen für Dateien und Freigabelinks. Die Implementierung des Speichers ist daraus nicht ersichtlich.

**Verbindungen**

Ein moderner Cloud-Link führt über den Hostingdienst. Der Nachweis eines Dateilinks sagt nichts über den Zustand des klassischen Gnutella-Netzes aus.

**Funktionen der Referenz**

- Uploadbeleg, Ablaufdatum, erneute Auflösung und Freigabeverlauf
- Abgelaufene Links gesondert anzeigen
- Lokale Identität erhalten.

**Schon vorhanden.** Für die moderne Cloud-Freigabe gibt es einen eigenen Dialog. Gnutella bleibt ein getrenntes Netz.

**Nächste Schritte.** Gültigkeit, Sichtbarkeit, Besitzer und Widerruf je Freigabelink anzeigen. Lokale Inhaltskennung und entfernte Objekt-ID getrennt führen. Abgelaufene Links markieren und das erneute Hochladen vorab bestätigen lassen.

**Prüffall.** Ein abgelaufener Link entfernt keinen lokalen Eintrag. Ein Cloud-Widerruf verändert keine Gnutella-Freigabe. In CLI und Verlauf bleiben private Linkparameter verborgen.

**Eigene Module** · `src/Core/Engine.LimeWire.cs` · `src/Core/Engine.LimeWireUploadHistory.cs`

**Quellen** · [README.md · expire](https://github.com/LimeWireOfficial/limewire-mcp/blob/aaefbf228c9c6ab5f46b362398e2e82d02a39922/README.md#L7) · [mcp.json · streamable-http](https://github.com/LimeWireOfficial/limewire-mcp/blob/aaefbf228c9c6ab5f46b362398e2e82d02a39922/mcp.json#L5)

<a id="app-36"></a>
### 36 · Vuze · Profilimport und Stückdiagnose

**Historischer Azureus-Spiegel · 4.5.0.4 und 4.5.0.6**  
Im Azureus-Code sind der DHT-Router und die Prüfung angeforderter Stücke getrennt. Der untersuchte Spiegel enthält historische Stände, die installierte JAR enthält diese Klassen ebenfalls.

**Verbindungen**

Azureus-DHT, Mainline-DHT, Tracker und Webseeds können unabhängig voneinander Kontakte liefern. Ein installiertes Plugin muss separat aktiviert sein.

**Funktionen der Referenz**

- Profil und Erweiterungen vergleichen
- Stückkarte, Trackerstatus und eingehende Peers
- Quellenbeitrag pro geprüftem Block
- getrennter Zustand je Netz.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| aefeatman_v | Einordnung | – | Funktions- und Lizenzverwaltung der Vuze-Ausgabe. Keine fremden Lizenzen oder Freischaltungen übernehmen. |
| azitunes | Offen | Engine.FileDelivery.cs | Die Weitergabe ausgewählter Dateien an eine iTunes-Mediathek fehlt. |
| azlocprov | Teilweise | RouteRegions.cs | Regionsangaben für Routen sind vorhanden. Die lokale Herkunftsbestimmung einzelner Peers bleibt separat. |
| azneti2phelper | Teilweise | Engine.I2p.cs | I2P über SAM sowie eigene Torrent-Funktionen. Kein Start der fremden Router-Installation. |
| aznettor | Teilweise | Engine.Tor.cs | Ein eigener Tor-Datenweg ist vorhanden. Die Netzregeln einzelner Torrent-Plugins bleiben getrennt. |
| azpromo | Einordnung | – | Werbemodul der Vuze-Ausgabe. Es steuert keinen Download und wird nicht eingebunden. |
| azupdater | Einordnung | Engine.PluginPackages.cs | Fremder Aktualisierungsdienst. Nur eigene Erweiterungspakete über die integrierte Paketprüfung verwalten. |
| azupnpav | Offen | Engine.FileDelivery.cs | Medien über einen UPnP-AV-Server an Geräte verteilen fehlt. Geräte im Heimnetz werden nicht gesucht. |
| azutp | Teilweise | Torrent.Utp.cs | Ausgehendes µTP ist experimentell. Vollständige eingehende Interoperabilität ist offen. |
| xmwebui | Teilweise | Commands.cs | Lokale Aufgabensteuerung per API und CLI. Das Webprotokoll des Plugins ist nicht vollständig nachgebildet. |

**Schon vorhanden.** Profilimport, Tracker-, Peer- und Torrentdiagnose sowie separater I2P-Bereich existieren.

**Nächste Schritte.** Vor Übernahme eines Profils Quelle und Ziel, fehlende Plugins und nicht übertragbare Einstellungen anzeigen. In der Stückkarte angefordert, eingetroffen, geprüft und verworfen trennen. Kontakte je DHT-Typ ausweisen.

**Prüffall.** Zwei identische Stücknummern verschiedener Torrents bleiben getrennt. Ein DHT-Kontakt zählt nicht als Lieferant. Ein Profilimport startet keinen fremden Dienst.

**Eigene Module** · `src/Core/Engine.BiglyBtProfile.cs` · `src/Core/Engine.TorrentDiagnostics.cs`

**Quellen** · [DHTRouterImpl.java · contactAlive](https://github.com/svn2github/vuze/blob/54aa4a3f85a0e08fc84911634ff70b2f658857cf/tags/RELEASE_4506/azureus2/src/com/aelitis/azureus/core/dht/router/impl/DHTRouterImpl.java#L319) · [PEPeerControlImpl.java · enqueueCheckRequest](https://github.com/svn2github/vuze/blob/54aa4a3f85a0e08fc84911634ff70b2f658857cf/tags/RELEASE_4504/azureus2/src/org/gudy/azureus2/core3/peer/impl/control/PEPeerControlImpl.java#L1048)

<a id="app-37"></a>
### 37 · BiglyBT · Schwarmvorschläge, Räume und Netzgrenzen

**Projektcode · ausgewählte Module**  
BiglyBT führt Empfehlungen und Chatinstanzen in eigenen Modulen. In der lokalen JAR finden sich beide Klassen neben der Torrent-Steuerung.

**Verbindungen**

BiglyBT nutzt eigene DHT-Zustände und kann weitere Netze über Plugins einbinden. I2P, Tor, Websteuerung, Bewertungen und Nachrichtensynchronisation bleiben getrennt.

**Funktionen der Referenz**

- Profilimport ohne Überschreiben
- Chat und Schwarmvorschläge getrennt zuordnen
- I2P-Metadaten, Veröffentlichung und Seeding
- Private Schwärme isolieren.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| aercm | Teilweise | BiglyBtSwarm.cs | Schwarmvorschläge mit Ursprung prüfen und einzeln auswählen. Der Abgleich aller Empfehlungsregeln bleibt offen. |
| azitunes | Offen | Engine.FileDelivery.cs | Die Weitergabe ausgewählter Dateien an eine iTunes-Mediathek fehlt. |
| azlocprov | Teilweise | RouteRegions.cs | Regionsangaben für Routen sind vorhanden. Die lokale Herkunftsbestimmung einzelner Peers bleibt separat. |
| azmsgsync | Teilweise | BiglyBtChat.cs | Chatnachrichten und Netzzuordnung abbilden. Zustellung mit einem unabhängigen Client bleibt offen. |
| azneti2phelper | Teilweise | Engine.I2p.cs | I2P über SAM sowie eigene Torrent-Funktionen. Kein Start der fremden Router-Installation. |
| aznettor | Teilweise | Engine.Tor.cs | Ein eigener Tor-Datenweg ist vorhanden. Die Netzregeln einzelner Torrent-Plugins bleiben getrennt. |
| azrating | Offen | BiglyBtSwarm.cs | Dezentrale Torrent-Bewertungen lesen und abgeben fehlt. |
| azupdater | Einordnung | Engine.PluginPackages.cs | Fremder Aktualisierungsdienst. Nur eigene Erweiterungspakete über die integrierte Paketprüfung verwalten. |
| azupnpav | Offen | Engine.FileDelivery.cs | Medien über einen UPnP-AV-Server an Geräte verteilen fehlt. Geräte im Heimnetz werden nicht gesucht. |
| azutp | Teilweise | Torrent.Utp.cs | Ausgehendes µTP ist experimentell. Vollständige eingehende Interoperabilität ist offen. |
| migratetorrentapp | Teilweise | Engine.BiglyBtProfile.cs | Ein Active-Profil vorab anzeigen und ausgewählte Torrents übernehmen. Beliebige Fremdprofile bleiben offen. |
| mlab | Offen | Engine.TaskStatistics.cs | Es gibt lokale Messwerte. Ein M-Lab-Leitungstest ist ein gesonderter externer Dienst. |
| mlDHT | Kernfunktion | Torrent.Dht.cs | Mainline-DHT für Peer-Suche und Bekanntgabe von Torrent-Kontakten. Private Torrents gesondert behandeln. |
| xmwebui | Teilweise | Commands.cs | Lokale Aufgabensteuerung per API und CLI. Das Webprotokoll des Plugins ist nicht vollständig nachgebildet. |

**Schon vorhanden.** Profilimport, I2P-Torrents, SAM, Peer-Austausch, Seeding sowie Module für Schwarmvorschläge und Chat sind vorhanden.

**Nächste Schritte.** Empfehlungen samt Herkunft als unverbindliche Vorschläge markieren. Chat nach Raum und Netz trennen. Vor einer Veröffentlichung Netzwerktyp und öffentliche Sichtbarkeit bestätigen. Eine I2P-Herkunft nie automatisch in die öffentliche Suche übernehmen.

**Prüffall.** Ein I2P-Treffer mit demselben Namen wie ein öffentlicher Torrent bleibt isoliert. Eine Empfehlung startet keinen Download. Der Widerruf eines Raums stoppt nur dessen Zustellung.

**Eigene Module** · `src/Core/BiglyBtSwarm.cs` · `src/Core/BiglyBtChat.cs`

**Quellen** · [RelatedContentManager.java · DISABLE_PUBLISHING](https://github.com/BiglySoftware/BiglyBT/blob/61578480150bb565a13d0d5befd78930e1eb26aa/core/src/com/biglybt/core/content/RelatedContentManager.java#L88) · [BuddyPluginBeta.java · chat_instances_map](https://github.com/BiglySoftware/BiglyBT/blob/61578480150bb565a13d0d5befd78930e1eb26aa/core/src/com/biglybt/plugin/net/buddy/BuddyPluginBeta.java#L130)

<a id="app-38"></a>
### 38 · qBittorrent · Trackerstatus und Warteschlangenposition

**Projektcode · ausgewählte Module**  
qBittorrent trennt globale Sitzungssteuerung von den Statusmeldungen je Torrent. Die Position in der Warteschlange kann unabhängig vom Trackerstatus geändert werden.

**Verbindungen**

Web-API, Suchplugins, RSS, Tracker und Peerprotokoll haben unterschiedliche Berechtigungen. Eine Suchquelle überträgt noch keine Torrent-Daten.

**Funktionen der Referenz**

- Kategorien, Tags und Reihenfolge
- Suchmodul vor Installation prüfen
- Stückkarte, Trackermeldungen und Seedinggrenzen
- Keine automatische Ausführung von Python-Plugins.

**Schon vorhanden.** Die eigene Engine unterstützt Magnet, v1, v2, Hybrid, Seeding und Webseeds. Der externe Client ist optional.

**Nächste Schritte.** Im Detail die letzte Trackerantwort, nächste Anfrage, Peer- und Webseed-Anteile sowie geprüfte Bytes anzeigen. Mehrere ausgewählte Torrents als Gruppe verschieben. Externe und interne Warteschlangen klar bezeichnen.

**Prüffall.** Ein Webseed liefert fehlerhafte Daten. Die übertragene Menge steigt, die geprüfte Menge nicht. Ein Verschieben der Gruppe erhält die interne Reihenfolge.

**Eigene Module** · `src/Core/Engine.TorrentTrackers.cs` · `src/Core/Engine.TorrentSeeding.cs`

**Quellen** · [sessionimpl.cpp · torrentQueuePositionUp](https://github.com/qbittorrent/qBittorrent/blob/0d3d2406d2cedda664ecee763cabba4b768ac8ca/src/base/bittorrent/sessionimpl.cpp#L153) · [torrentimpl.cpp · updateTrackerEntryStatus](https://github.com/qbittorrent/qBittorrent/blob/0d3d2406d2cedda664ecee763cabba4b768ac8ca/src/base/bittorrent/torrentimpl.cpp#L112)

<a id="app-39"></a>
### 39 · Deluge · Metadaten vorladen und Seeding begrenzen

**Projektcode · ausgewählte Module**  
Deluge hat ein eigenes Modell für vorgeladene Metadaten und behandelt das Stoppen bei einem Zielverhältnis am Torrent selbst.

**Verbindungen**

Der Daemon hat eine eigene RPC-Schnittstelle. Weboberfläche und lokale Oberfläche können denselben Daemon bedienen. Egg-Pakete deklarieren weitere Funktionen.

**Funktionen der Referenz**

- AutoAdd, Labels, Zeitplan, Blockliste, Entpacken und Websteuerung unabhängig abbilden
- Status und Rechte vor einer Aktion prüfen
- Entfernen mit Vorschau.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| AutoAdd | Teilweise | Engine.Links.cs | Dateien und Links manuell einlesen. Ein Regelabgleich für überwachte Deluge-Verzeichnisse fehlt. |
| AutoRemovePlus | Teilweise | Engine.QueueControl.cs | Aufträge gezielt aus der Warteschlange nehmen. Automatische Löschregeln nach Verhältnis und Alter bleiben offen. |
| Blocklist | Offen | Engine.TorrentRoutes.cs | Eine Deluge-kompatible Peer-Sperrliste mit Vorschau und Aktualisierung fehlt. |
| browsebutton | Teilweise | Engine.Destination.cs | Lokale Downloadziele auswählen. Die Dateisystemansicht des entfernten Daemons bleibt offen. |
| DefaultTrackers | Teilweise | Engine.TorrentTrackers.cs | Eigene Trackerlisten auswählen und prüfen. Fremde Tracker werden nicht stillschweigend übernommen. |
| Execute | Einordnung | Commands.cs | Auftragssteuerung per CLI. Beliebige Befehle aus fremden Ereignisregeln werden nicht ausgeführt. |
| Extractor | Kernfunktion | ArchiveExtraction.cs | Unterstützte Archive nach dem Download entpacken und die Zielpfade prüfen. |
| FileBotTool | Teilweise | SearchMedia.cs | Titel, Staffel und Folge auswerten. FileBot-Aufrufe und deren Umbenennungsregeln fehlen. |
| IfaceWatch | Teilweise | Engine.RoutingSafety.cs | Zulässige Route und Bindung prüfen. Die Umschaltregeln des Plugins sind gesondert zu prüfen. |
| Label | Kernfunktion | ContentCategories.cs | Dateien kategorisieren und Aufträge nach Kennzeichnungen filtern. |
| LabelPlus | Teilweise | Engine.PackageRules.cs | Regeln nach Tags, Größe, Kategorie und Quelle kombinieren. Die Hierarchie aus LabelPlus bleibt offen. |
| ltConfig | Offen | Services.TorrentClients.cs | Spezifische Einstellungen der fremden libtorrent-Instanz werden nicht geschrieben. |
| Notifications | Teilweise | Engine.Delivery.cs | Zustellstatus für eigene Ziele. Eine Zuordnung aller Deluge-Ereignisse zu Benachrichtigungen fehlt. |
| Scheduler | Kernfunktion | Engine.WeeklyQueue.cs | Wochenfenster mit Start und Ende sowie getrennten Up- und Downloadlimits setzen. |
| Stats | Kernfunktion | Engine.TaskStatistics.cs | Je Auftrag aktuelle Rate, Mittelwert, Spitze und zeitlichen Verlauf auswerten. |
| Telegramer | Offen | Engine.Delivery.cs | Telegram-Bot-Nachrichten beim Abschluss fehlen. Das Lesen öffentlicher Kanäle ist eine andere Funktion. |
| Toggle | Einordnung | – | Der Paketname allein belegt den umgeschalteten Zustand nicht. Zuerst Einstiegspunkt und Ziel der Aktion prüfen. |
| WebUi | Teilweise | Services.TorrentClients.cs | Externen Deluge-Client ansprechen und eigene Aufgaben per API steuern. Eine komplette Weboberfläche fehlt. |

**Schon vorhanden.** Externer Deluge-Anschluss, Torrent-Vorschau und bewusste Seeding-Auswahl sind vorhanden.

**Nächste Schritte.** Das Vorladen mit Zeitgrenze und Abbruch vom eigentlichen Hinzufügen trennen. Verhältnis-, Zeit- und Datenlimit pro Freigabe anbieten. Die vom Daemon gemeldete und die lokal gewünschte Einstellung nebeneinander anzeigen.

**Prüffall.** Abgebrochene Metadaten werden nicht eingereiht. Beim Erreichen des Limits endet nur das betreffende Seeding. Die lokale Datei bleibt in der Bibliothek.

**Eigene Module** · `src/Core/Services.TorrentClients.cs` · `src/Core/Engine.TorrentSeeding.cs`

**Quellen** · [torrentmanager.py · PrefetchQueueItem](https://github.com/deluge-torrent/deluge/blob/42c972c35f0e46a6d1bb30932a9656e6f9e8c6ed/deluge/core/torrentmanager.py#L62) · [torrent.py · set_stop_ratio](https://github.com/deluge-torrent/deluge/blob/42c972c35f0e46a6d1bb30932a9656e6f9e8c6ed/deluge/core/torrent.py#L471)

<a id="app-40"></a>
### 40 · µTorrent · Kompaktansicht und Tempoverlauf

**Weboberfläche · kein Windows-Kern**  
Das öffentliche BitTorrent-Webinterface behandelt Wiederholungsabstände und Geschwindigkeitsdiagramme getrennt. Es ist kein Nachweis für den Quellcode des Windows-Kerns.

**Verbindungen**

Die bencodierten Einstellungen und die kompakte DHT-Datei haben verschiedene Aufgaben. URL-Felder für die Oberfläche sind keine Schwarmkontakte.

**Funktionen der Referenz**

- Kompaktansicht und Geschwindigkeitsverlauf
- Auftragspriorität und Labels
- Metadatenstatus
- Getrennte Herkunft für Tracker, DHT und Peer-Austausch.

**Schon vorhanden.** Magnet- und Dateiauswahl, Tempo, Warteschlange und Status sind vorhanden.

**Nächste Schritte.** Eine kompakte Zeile mit aktueller Rate, gleitendem Mittel, Restzeit und Verhältnis ergänzen. Verlaufspunkte pro Auftrag begrenzen. Bei unterbrochener externer Statusabfrage den letzten gültigen Stand mit Zeitstempel erhalten.

**Prüffall.** Ein pausierter Auftrag verfälscht die Restzeit nicht. Eine vorübergehende Lücke wird als unbekannt angezeigt. Die Anzeige erfindet keinen abgeschlossenen Download.

**Eigene Module** · `src/Core/Engine.TaskStatistics.cs` · `src/Core/Engine.TorrentDiagnostics.cs`

**Quellen** · [webui.js · reqRetryDelayBase](https://github.com/bittorrent/webui/blob/4abe2081bd586ecaadf2d2997104d31846a8a8d5/webui.js#L64) · [speedgraph.js · plot](https://github.com/bittorrent/webui/blob/4abe2081bd586ecaadf2d2997104d31846a8a8d5/speedgraph.js#L11)

<a id="app-41"></a>
### 41 · NZBGet · Artikelweise Ersatzserver und Nachbearbeitung

**Projektcode · ausgewählte Module**  
NZBGet führt fehlgeschlagene Server pro Artikel und verwaltet vorübergehend gesperrte Anbieter im Pool. Das lokale Webinterface trennt Status und Verlauf.

**Verbindungen**

NNTP überträgt die Artikel. Die Steuer-API meldet Warteschlange und Verlauf. Serverlevel, optionale Konten und Ersatzserver bestimmen, wo ein fehlendes Segment erneut angefragt wird.

**Funktionen der Referenz**

- Artikelprüfung und Nachladen
- PAR2, Entpacken und Kategorien
- 17 Skriptarten einzeln bewerten
- Vorschau vor Lösch-, Sortier- und Benachrichtigungsaktionen.

**Direkt wählbare Vorlagen**

- `ParRepair` → PAR2-Reparatur an · `UsenetPar2Repair`
- `Server2.Connections` → Server 2 · 4 Verbindungen · `UsenetConnections` · auskommentiertes Beispiel
- `Server3.Connections` → Server 3 · 1 Verbindung · `UsenetConnections` · auskommentiertes Beispiel

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| Completion | Teilweise | Usenet.ArticleCheck.cs | Vollständigkeit einzelner Artikel vor dem Download prüfen. Automatische Warte- und Freigaberegeln fehlen. |
| EasySort | Teilweise | Engine.PackageRules.cs | Dateien anhand von Kategorien und Dateiregeln einem Ziel zuweisen. Fremde Templates bleiben offen. |
| EMail | Offen | Engine.Delivery.cs | Eigene SMTP-Zustellung nach einem Auftrag fehlt. |
| ExtendedUnpacker | Teilweise | ArchiveExtraction.cs | Unterstützte Archivformate verarbeiten. Regeln für verschachtelte Archive und weitere Werkzeuge separat prüfen. |
| FailureLink | Offen | Engine.ExternalNzbJobs.cs | Fehlerzustände externer Aufträge auswerten. Die externe Fehlerrückmeldung an einen Indexer fehlt. |
| FakeDetector | Teilweise | PackageChecks.cs | Ausführbare Beigaben kenntlich machen. Ein vollständiger Täuschungsnachweis während des Downloads fehlt. |
| Logger | Teilweise | Engine.Tasks.cs | Auftrags- und Fehlerzustände ausgeben. Separates Protokollformat und Rotation des Plugins fehlen. |
| Notify | Teilweise | Engine.Delivery.cs | Eigene Zustellwege und Wiederholungen. Die Empfänger und Ereignisse des Fremdmoduls sind nicht vollständig zugeordnet. |
| NotifyEmbyJellyfin | Offen | Engine.Delivery.cs | Gezielte Aktualisierung der Emby- oder Jellyfin-Bibliothek nach dem Import fehlt. |
| NotifyPlex | Offen | Engine.Delivery.cs | Die Auswahl einer Plex-Bibliothek nach Kategorie und deren Aktualisierung fehlen. |
| NotifySickChill | Offen | Engine.Delivery.cs | Übergabe mit Kopier-, Verschiebe- und Verknüpfungsart an SickChill fehlt. |
| PasswordDetector | Teilweise | ArchiveExtraction.RarIntegrity.cs | Verschlüsselte Archive beim Verarbeiten erkennen. Frühes Pausieren während des NNTP-Abrufs bleibt offen. |
| RemoveSamples | Teilweise | PackageChecks.cs | Dateinamen, Größen, Untertitel und geschützte Pfade in der Vorschau vergleichen. Keine Löschung oder Quarantäne. |
| ResetDateTime | Offen | Engine.ContentPackage.cs | Änderungszeiten vor dem Medienimport neu setzen fehlt. Derzeit bleiben Originalzeiten erhalten. |
| SpeedControl | Teilweise | Engine.WeeklyQueue.cs | Zeitabhängige Geschwindigkeitslimits sind vorhanden. Kategorienabhängige Raten sind separat zu ergänzen. |
| TidyIt | Teilweise | PackageChecks.cs | Geschützte Verzeichnisse und Untertitel ohne eindeutiges Video im Paket anzeigen. Kein automatisches Aufräumen der ganzen Bibliothek. |
| VideoSort | Teilweise | SearchMedia.cs | Film- und Episodenangaben erkennen. Sortiervorlagen mit Platzhaltern und Zielvorschau bleiben offen. |

**Schon vorhanden.** Native NZB-Engine, mehrere Anbieter und Indexer, yEnc, PAR2 sowie die optionale Übergabe an NZBGet sind vorhanden.

**Nächste Schritte.** Je Datei den Lieferanten und die geprüften Bytes pro Segment ausweisen. Fehlender Artikel, Zeitlimit, Anmeldung und Zertifikatsfehler getrennt behandeln. Reparatur, Entpacken, Sortiervorschau und Bibliotheksmeldung mit eigenem Ergebnis führen. Löschregeln bleiben abwählbar.

**Prüffall.** In der Simulation liefert der Hauptanbieter zwei von drei Artikeln. Nur der fehlende Artikel wird beim Ersatzanbieter geholt. Die Enddatei muss bytegleich sein. Ein Anmeldefehler erscheint separat.

**Eigene Module** · `src/Core/Engine.UsenetFill.cs` · `src/Core/Engine.NzbGet.cs`

**Quellen** · [ArticleDownloader.cpp · failed servers](https://github.com/nzbgetcom/nzbget/blob/211e5052928380f368461787fd64cee0bbe7c741/daemon/nntp/ArticleDownloader.cpp#L59) · [ServerPool.cpp · BlockServer](https://github.com/nzbgetcom/nzbget/blob/211e5052928380f368461787fd64cee0bbe7c741/daemon/nntp/ServerPool.cpp#L301)

<a id="app-42"></a>
### 42 · SABnzbd · Drosselung und getrennte Nachbearbeitung

**Projektcode · ausgewählte Module**  
SABnzbd verwaltet unterschiedliche Fehlerwartezeiten, den Artikelstrom und einen eigenen Arbeitsbereich für die Nachbearbeitung.

**Verbindungen**

Die API nimmt NZB-Aufträge an. Der Client verwendet seine eigenen Newsserver. Der lokale Brückenstatus muss Anmeldung, Tunnel und Übertragung getrennt melden.

**Funktionen der Referenz**

- Warteschlange und Verlauf abgleichen
- Ratenbegrenzung und Retry-After
- PAR2, Direktentpacken und Nachbearbeitung getrennt anzeigen
- Bei Schutzverlust stoppen.

**Schon vorhanden.** Interner Download als Standard und optionale externe Übergabe mit Statusabgleich sind vorhanden. Es wurde keine weitere Clientkopie in MultiTunnelDL gelegt.

**Nächste Schritte.** Den Auftrag erst nach bestätigter externer ID als übergeben markieren. Bei einem Verbindungsverlust diese ID im Verlauf suchen. Zeit für Warteschlange, Transfer, Prüfung, Reparatur und Entpacken separat anzeigen. Einen Routenverlust als eigene Pause behandeln.

**Prüffall.** Nach einer verlorenen Antwort findet die Simulation den externen Auftrag wieder und sendet ihn nicht doppelt. Eine fehlgeschlagene Entpackung erscheint als Fehler trotz vollständiger Artikel.

**Eigene Module** · `src/Core/Engine.SabNzbd.cs` · `src/Core/Engine.NzbBridge.cs`

**Quellen** · [downloader.py · _PENALTY_TIMEOUT](https://github.com/sabnzbd/sabnzbd/blob/ca4aa5a9a78eae32f48d31a7a0fa72306c40e1bb/sabnzbd/downloader.py#L48) · [postproc.py · MAX_FAST_JOB_COUNT](https://github.com/sabnzbd/sabnzbd/blob/ca4aa5a9a78eae32f48d31a7a0fa72306c40e1bb/sabnzbd/postproc.py#L107) · [newswrapper.py · article_sink](https://github.com/sabnzbd/sabnzbd/blob/ca4aa5a9a78eae32f48d31a7a0fa72306c40e1bb/sabnzbd/newswrapper.py#L175)

<a id="app-43"></a>
### 43 · Hiddify · Profilzustand und aktive Verbindung

**Projektcode · ausgewählte Module**  
Hiddify trennt das aktive Profil, seine Aktualisierung und die laufenden Verbindungsereignisse. Der lokale Programmordner enthält getrennte GUI-, CLI- und Kernkomponenten.

**Verbindungen**

Profil, ausgewählter Ausgang und tatsächlich geschützter Verkehr sind getrennt zu prüfen. Das mitgelieferte Schema beschreibt mögliche Optionen. Private Profile bleiben außen vor.

**Funktionen der Referenz**

- Routenstatus, Schutzanforderungen, Fehlerphase und Abbruchgrund
- Prüfung je Auftrag und Hilfsprozess
- Keine systemweite DNS- oder Adapteränderung.

**Schon vorhanden.** Profilimport, Tunnelketten, geschützte Routen und Diagnose existieren. Eine gespeicherte Wahl ist noch kein bestätigter Datenfluss.

**Nächste Schritte.** In der App Profil, ausgewählten Pfad, tatsächlich bestätigten Adapter und Zeitpunkt des letzten Nachweises anzeigen. Änderungen eines importierten Profils zuerst als Differenz zeigen. Bei Verlust des Nachweises neue Aufträge anhalten, ohne Windows umzuschalten.

**Prüffall.** Ein simuliertes Profil bleibt ausgewählt, der Adapter verschwindet. Die Anzeige wechselt auf „Wartet auf Schutz“. Kein Auftrag wechselt unbemerkt auf Direktzugriff.

**Eigene Module** · `src/Core/Engine.TunnelChecks.cs` · `src/Core/Engine.RouteServices.cs`

**Quellen** · [connection_repository.dart · watchConnectionStatus](https://github.com/hiddify/hiddify-app/blob/f7337ae905ba3d7f1de8b03a4f51341841e14f9f/lib/features/connection/data/connection_repository.dart#L34) · [profile_repository.dart · offlineUpdate](https://github.com/hiddify/hiddify-app/blob/f7337ae905ba3d7f1de8b03a4f51341841e14f9f/lib/features/profile/data/profile_repository.dart#L71) · [profile_parser.dart · ProfileParser](https://github.com/hiddify/hiddify-app/blob/f7337ae905ba3d7f1de8b03a4f51341841e14f9f/lib/features/profile/data/profile_parser.dart#L55)

<a id="app-44"></a>
### 44 · Tor Browser · Browsertrennung und Verbindungsanzeige

**Lokale Browserquellen · Tor-Projekt auf GitLab**  
Tor Browser trennt im ausgelieferten Browsercode Einstellungen, Verbindungsaufbau und die Anzeige des verwendeten Pfads. Die lokale JavaScript-Quelle ist unmittelbar im Programmpaket lesbar.

**Verbindungen**

Eine getrennte Browserinstanz und ihr Proxy arbeiten unabhängig von der Downloadengine. Der Speicherort eines Browsers belegt keine aktive Tor-Verbindung.

**Funktionen der Referenz**

- Browserübergabe und Proxyzustand getrennt anzeigen
- Keine Cookie- oder Profilübernahme
- Freigabe je Übergabe
- Kein automatischer Start.

**Schon vorhanden.** Eigener Proxy-Browser und Routenwahl sind vorhanden. Schutz vor Fingerprinting und die Netzisolation von Tor Browser werden damit nicht zugesichert.

**Nächste Schritte.** Sitzungen voneinander trennen, bestehende und neue Sitzung klar kennzeichnen und den bestätigten Weg für Browser und Download getrennt zeigen. Bei manueller Übergabe nur den gewählten Link übernehmen. Keine Browserprofile oder Cookies kopieren.

**Prüffall.** Zwei isolierte Testkontexte erhalten verschiedene Speicherbereiche. Eine fehlende Routenzusage sperrt die Übergabe. Das Beenden einer Sitzung berührt die andere nicht.

**Eigene Module** · `src/Core/Engine.ProxyBrowser.cs` · `src/Core/Engine.RouteUsage.cs`

**Quellen** · [Tor Project · Browser-Repository](https://gitlab.torproject.org/tpo/applications/tor-browser)

<a id="app-45"></a>
### 45 · JumpJumpVPN · Anbieterstatus und erreichbare Route

**Lokale Programmdateien · kein bestätigter Originalquellcode**  
Für die konkrete Windows-Ausgabe konnte kein verlässlicher öffentlicher Originalquellcode zugeordnet werden. Gleichnamige Linklisten liefern dafür keinen Nachweis.

**Verbindungen**

Die lokale Installation enthält eigene Programmbibliotheken. Ohne bestätigten Schnittstellenvertrag lässt sich daraus kein verlässlicher nativer Anbieteranschluss ableiten.

**Funktionen der Referenz**

- Anbieter, Laufzustand, gewähltes Profil und bestätigte Route getrennt anzeigen
- Unterstützte lokale Schnittstelle explizit konfigurieren
- Kein Rückfall auf Direktverkehr.

**Schon vorhanden.** Vorhandene Tunnel lassen sich als Profile verwalten. Es gibt keinen bestätigten nativen JumpJumpVPN-Anschluss.

**Nächste Schritte.** Einen ausdrücklich bereitgestellten lokalen Proxy oder eine geprüfte Systemroute als mögliche Verbindung anzeigen. Profilname, Anbieter, Verbindung und Hinausweg separat beschriften. Eine unbekannte Fremd-App niemals anhand ihres Prozessnamens als Schutz akzeptieren.

**Prüffall.** Ein simulierter Prozess mit passendem Namen und ohne nachgewiesene Route bleibt unbestätigt. Beim Verschwinden eines bestätigten Pfads wartet der Auftrag.

**Eigene Module** · `src/Core/Engine.RouteUsage.cs` · `src/Core/Engine.TunnelChecks.cs`

<a id="app-46"></a>
### 46 · Psiphon 3 · Verbindungsphasen und lokaler Proxy

**Projektcode · ausgewählte Module**  
Psiphon trennt den Verbindungsmanager vom Transport und dessen lokaler Proxy-Schnittstelle. Die ausführbare Datei auf dem Desktop bleibt eigenständig.

**Verbindungen**

Ein lokaler Proxydienst kann erst nach erfolgreichem Tunnelaufbau verwendbar sein. Die Existenz der EXE belegt keinen aktiven Endpunkt.

**Funktionen der Referenz**

- Start, Bereitschaft und Schutzverlust getrennt behandeln
- Lokalen Proxy bewusst wählen
- Bei Unterbrechung warten und erst nach bestätigter Route fortsetzen.

**Schon vorhanden.** App-Gateway, Proxy-Auswahl, Wartestatus und Abbruch bei Schutzverlust sind Grundlagen.

**Nächste Schritte.** Den Zustand „Client gestartet“ vom bestätigten lokalen Endpunkt und vom einsatzbereiten Transport trennen. Nur einen bewusst eingerichteten Endpunkt benutzen. Beim Widerruf alle davon abhängigen Aufträge benennen und anhalten.

**Prüffall.** Ein simulierter Transport akzeptiert den Start, meldet aber keinen Endpunkt. Der Auftrag bleibt gesperrt. Ein Widerruf schließt die zugeordnete Sitzung ohne Änderung der Windows-Proxywerte.

**Eigene Module** · `src/Core/AppGateway.cs` · `src/Core/Engine.RouteServices.cs`

**Quellen** · [connectionmanager.cpp · CONNECTION_MANAGER_STATE_STOPPED](https://github.com/Psiphon-Inc/psiphon-windows/blob/d3319c4172bb3a172c02fda75951d8612f4a7977/src/connectionmanager.cpp#L52) · [transport_connection.cpp · m_localProxy](https://github.com/Psiphon-Inc/psiphon-windows/blob/d3319c4172bb3a172c02fda75951d8612f4a7977/src/transport_connection.cpp#L30)

<a id="app-47"></a>
### 47 · JDownloader 2 · Pakete, Konten und Archive

**JDownloader-Quellspiegel**  
JDownloader trennt Linkerfassung, Anbieterlogik und Entpacken. Die lokale Erweiterung enthält ein eigenes Modell für Entpackaufträge.

**Verbindungen**

Crawler, Hoster, Kontenauswahl, Paketregeln und Archivverarbeitung sind eigene Stufen. JAR-Einträge zeigen enthaltene Klassen. Ein bestimmter Hoster kann trotzdem ausfallen.

**Funktionen der Referenz**

- Linksammler, Paketregeln und Duplikatbehandlung
- Dateiauswahl und Quoten
- Hoster-Auflösung je Anbieter
- Passwortdialog, Prüfen, Reparieren und Entpacken.

**Erweiterungen im Vergleich**

| Funktion oder Plugin | Stand | Eigenes Modul | Übernahme und Grenzen |
| --- | --- | --- | --- |
| Extraction | Kernfunktion | ArchiveExtraction.cs | Unterstützte ZIP-, TAR-, RAR- und 7z-Fälle verarbeiten und Fehler je Auftrag melden. |

**Schon vorhanden.** Linksammler, Crawljobs, Pakete, Linkfilter, Konten und Archivverarbeitung sind vorhanden.

**Nächste Schritte.** Bei Paketregeln erst Ziel, Umbenennungen, Duplikate und Unterordner als Vorschau zeigen. Anbieterfehler dem betroffenen Link zuordnen. Mehrteilige Archive vorab auf Vollständigkeit prüfen und erst nach erfolgreicher Prüfung in die Bibliothek übernehmen. Quellarchive standardmäßig erhalten.

**Prüffall.** Ein Paket enthält einen doppelten Link und ein Archiv ohne zweiten Teil. Die Vorschau markiert beides. Nach Ergänzen des Teils wird genau einmal entpackt. Ein falsches Passwort verändert keine Quelldatei.

**Eigene Module** · `src/Core/Engine.Links.cs` · `src/Core/Engine.Archive.cs`

**Quellen** · [LinkCollector.java · newJobLinkCrawler](https://github.com/mirror/jdownloader/blob/f274b29897aad2e0ff0d4fd148e42aadf8b622fa/src/jd/controlling/linkcollector/LinkCollector.java#L1295) · [PluginForHost.java · getAccountTrafficView](https://github.com/mirror/jdownloader/blob/f274b29897aad2e0ff0d4fd148e42aadf8b622fa/src/jd/plugins/PluginForHost.java#L1127) · [ExtractionController.java · getProcessedBytes](https://github.com/mirror/jdownloader/blob/f274b29897aad2e0ff0d4fd148e42aadf8b622fa/src/org/jdownloader/extensions/extraction/ExtractionController.java#L137)

<a id="app-48"></a>
### 48 · OmniGet · Dauerhafter Verlauf und segmentierte Medien

**Projektcode · ausgewählte Module**  
OmniGet besitzt einen begrenzten Auftragsverlauf und eine HLS-Planung mit eigenen Wiederholungen je Segment. Lokale und neuere Projektversion unterscheiden sich.

**Verbindungen**

Browsererweiterung, Auftragssteuerung und Medienhelfer erfüllen getrennte Aufgaben. Ein sichtbarer Fortschritt muss nach einem Neustart zum gespeicherten Auftrag passen.

**Funktionen der Referenz**

- Bestätigte Browserübernahme
- Medienspurwahl und segmentierte Übertragung
- Verlauf mit realem Zielpfad
- Ausstehende Verarbeitung fortsetzen.

**Direkt wählbare Vorlagen**

- `app_settings.advanced.max_concurrent_downloads` → 2 gleichzeitige Downloads · `Parallel`

**Schon vorhanden.** CLI, Verlauf, HLS, DASH und Bibliothek sind vorhanden.

**Nächste Schritte.** Pro Paket eine Zusammenfassung und die letzten Zustandswechsel speichern. Bei einer erneuten Aufnahme anhand von Sequenz, Spur und Medienkennung ansetzen. Export für CLI und KI auf Status, Zeiten und Größen beschränken. Private URL-Parameter auslassen.

**Prüffall.** Ein fehlendes Segment wird einzeln wiederholt. Nach einem Neustart bleibt eine Verlaufszeile pro Auftrag. Ein signierter Beispiel-Link erscheint mit keinem geheimen Parameter im Export.

**Eigene Module** · `src/Core/Engine.Library.cs` · `src/Core/Hls.cs`

**Quellen** · [queue_history.rs · MAX_HISTORY_ENTRIES](https://github.com/tonhowtf/omniget/blob/7ad5fabfc3638f92fa145eceb0c149ea7cfbb8f7/src-tauri/src/core/queue_history.rs#L12) · [hls_downloader.rs · download_segment_with_retry](https://github.com/tonhowtf/omniget/blob/7ad5fabfc3638f92fa145eceb0c149ea7cfbb8f7/src-tauri/omniget-core/src/core/hls_downloader.rs#L393)

<a id="app-49"></a>
### 49 · yt-dlp · Formatvorschau und Wiedergabelisten

**Projektcode · ausgewählte Module**  
yt-dlp trennt die Auswahl eines Formats von den anschließenden Verarbeitungsschritten. Eine reine Videospur kann eine zweite Audiospur benötigen.

**Verbindungen**

Ein Extraktor bestimmt Formate und Wiedergabelisten vor dem eigentlichen Abruf. Externe Hilfsprogramme können eigene Verbindungen benötigen.

**Funktionen der Referenz**

- Formatauswahl, Untertitel und Sprachen
- Playlist-Vorschau
- Helferversion und Route anzeigen
- Externe Erweiterungen nicht automatisch ausführen.

**Schon vorhanden.** Optionaler YouTube-Eingang, Helferpfade, eigener Linksammler und Medienauswahl existieren.

**Nächste Schritte.** Erst verfügbare Varianten mit Auflösung, Bildrate, Sprache, Codec, erwarteter Größe und benötigtem Helfer zeigen. Serien von URLs und Playlists mit Auswahl und Duplikatvorschau anbieten. Unterstützte Seiten einzeln prüfen. Geschützte oder nicht verfügbare Varianten sichtbar auslassen.

**Prüffall.** Ein synthetischer Katalog enthält ein Einzelvideo und eine getrennte 4K-Spur. Ohne passenden Helfer bleibt nur die ausführbare Variante wählbar. Eine wiederholte Playlist-ID wird genau einmal übernommen.

**Eigene Module** · `src/Core/Engine.YouTube.cs` · `src/Core/Engine.PageLinks.cs`

**Quellen** · [YoutubeDL.py · build_format_selector](https://github.com/yt-dlp/yt-dlp/blob/484e9d210aa1133f5dd59c27276526089cdf71c2/yt_dlp/YoutubeDL.py#L259) · [ffmpeg.py · FFmpegMergerPP](https://github.com/yt-dlp/yt-dlp/blob/484e9d210aa1133f5dd59c27276526089cdf71c2/yt_dlp/postprocessor/ffmpeg.py#L820)

<a id="app-50"></a>
### 50 · FFmpeg · Zusammenführen und Synchronität

**Projektcode · ausgewählte Module**  
FFmpeg liest Eingangsströme, behandelt Zeitstempel und schließt den Ausgabecontainer getrennt ab. Das Ende des Downloads belegt noch keinen fertigen Container.

**Verbindungen**

Demuxer, Decoder, Filter und Muxer erfüllen unterschiedliche Aufgaben. Auch ein Medienwerkzeug kann URLs selbst öffnen. Lokale Zusammenführung sollte ausschließlich geprüfte lokale Eingaben verwenden.

**Funktionen der Referenz**

- Bild und Ton wählen
- Zeitstempel und Laufzeit vergleichen
- Kopieren und Umkodieren unterscheiden
- Ausgabedatei vor Abschluss prüfen.

**Schon vorhanden.** HLS, DASH, FFmpeg und eine getrennte Auswahl für Bild und Ton sind vorhanden.

**Nächste Schritte.** Je Spur Startzeit, Dauer und Versatz anzeigen. Erst nach erfolgreichem Abschluss des Containers und lokaler Prüfung das endgültige Ziel setzen. Bei Abbruch die Eingabespuren und einen verständlichen Wiederholungsgrund erhalten.

**Prüffall.** Eine synthetische Audiospur startet 250 ms versetzt. Die Prüfung misst den erwarteten Versatz vor und nach dem Zusammenführen. Bei fehlendem Dateischluss bleibt „Fertig“ gesperrt.

**Eigene Module** · `src/Core/MediaMuxer.cs` · `src/Core/Dash.cs`

**Quellen** · [ffmpeg_demux.c · av_read_frame](https://github.com/FFmpeg/FFmpeg/blob/28c10b376faf66b214fffc8c3d0ca6745db58580/fftools/ffmpeg_demux.c#L867) · [ffmpeg_mux.c · of_write_trailer](https://github.com/FFmpeg/FFmpeg/blob/28c10b376faf66b214fffc8c3d0ca6745db58580/fftools/ffmpeg_mux.c#L791)

<a id="app-51"></a>
### 51 · Deno · Skriptlaufzeit mit begrenzten Rechten

**Projektcode · ausgewählte Module**  
Deno bildet Anforderungen an Berechtigungen getrennt von der tatsächlichen Prüfung ab. Die Anwesenheit der EXE belegt keine GitHub-Version und keinen erfolgreichen Skriptlauf.

**Verbindungen**

Die JavaScript-Laufzeit arbeitet mit getrennten Rechten für Dateien, Netzwerk, Umgebung und Prozesse. Die Installation allein erteilt einem Skript keine gewünschte Anwendungsfreigabe.

**Funktionen der Referenz**

- Hilfsprozess und Auftrag verbinden
- Minimale Rechte
- Zeitlimit, Abbruch und Rückgabestatus
- Keine fremden Skripte aus dem Plugin-Inventar starten.

**Schon vorhanden.** Die Oberfläche prüft den hinterlegten Helferpfad. Die integrierten Erweiterungen besitzen getrennte Kontrollmechanismen.

**Nächste Schritte.** Vor dem Einsatz Zweck, Version und angeforderte Rechte zeigen. Nur benötigte Dateien und Ziele erlauben. Ausführungszeit und Ausgabe begrenzen. Bei fehlender Berechtigung eine gezielte Erklärung geben und auf eine pauschale Freigabe verzichten.

**Prüffall.** Ein simulierter Helfer verlangt einen fremden Pfad oder ein zusätzliches Ziel. Der Auftrag bleibt blockiert und nennt die fehlende Berechtigung. Der übrige Downloadbetrieb läuft weiter.

**Eigene Module** · `src/Core/Engine.YouTube.cs` · `src/Core/Engine.Unified.cs`

**Quellen** · [lib.rs · check_net_url](https://github.com/denoland/deno/blob/e619bfc68843e4f0b4333622a979e2e9d47ae4b8/runtime/permissions/lib.rs#L4869) · [permissions.rs · PermissionArgs](https://github.com/denoland/deno/blob/e619bfc68843e4f0b4333622a979e2e9d47ae4b8/runtime/ops/permissions.rs#L20)

<a id="app-52"></a>
### 52 · My Shared Folder · Bewusst gewählte Freigabeordner

**Ordnerkonzept**  
„My Shared Folder“ ist ein Ordnerkonzept. Seine Auswahl soll erst eine Vorschau öffnen.

**Verbindungen**

Ein Ordnerverweis kann einen Speicherort bezeichnen. Eine Freigabe erfordert zusätzliche Regeln je Netz, Datenidentität und ausdrückliche Bestätigung.

**Funktionen der Referenz**

- Dateien und Paketgrenzen auswählen
- Einschluss und Ausschluss prüfen
- Vorhandene Schwärme wiederverwenden
- Leere Netzplätze sichtbar lassen, bis eine Übernahme bestätigt ist.

**Schon vorhanden.** Einzeldateien und passende geprüfte Auftragsordner können in der Bibliothek ausgewählt werden.

**Nächste Schritte.** Vor einer Ordnerfreigabe enthaltene Dateien, Ausschlüsse und erlaubte Zielnetze zeigen. Unterordner nur nach Auswahl einbeziehen. Neue Dateien zunächst zurückhalten. Widerruf je Dienst dokumentieren, ohne die Datei zu löschen.

**Prüffall.** Eine neue Datei unterhalb des Ordners wird nicht automatisch veröffentlicht. Eine Verknüpfung nach außerhalb des gewählten Ordners wird abgewiesen. Ein Widerruf lässt die Originale unverändert.

**Eigene Module** · `src/Core/Engine.ContentIdentity.cs` · `src/Core/Engine.ContentSlots.cs`


## Lizenz zur WinMX-Protokolltabelle

Grundlage der Schlüsseltabelle für die Peer-Cache-Antwort ist [wpnp von Gianluca Boiano](https://github.com/M0Rf30/wpnp/tree/2f616857939943d2b3b736c90198ba62943ab3d3).

```text
MIT License

Copyright (c) 2026 Gianluca Boiano

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
