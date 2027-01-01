# Lokale KI in MultiTunnelDL

Stand 17. Dezember 2026 · Windows 11 x64 Build 26340.10147 · RTX 4060 Laptop GPU · Windows App SDK AI 2.7.2

## Einstieg

1. Starte die aktuelle Ausgabe über `dist\Windows\MultiTunnelDL.exe`. Bereits laufende Prozesse laden beim nächsten Start die neue Bibliothek.
2. Öffne **Einstellungen → Allgemein → KI und Datenschutz → Sprachmodell auswählen oder herunterladen**.
3. Klicke auf **Modelle prüfen**. Wähle **Phi Silica · RTX**, **Aion Instruct · WebGPU** oder **Phi-3 Mini · Ollama** und dann **Verwenden**.
4. Öffne **Text bearbeiten**. Nutze **Modell fragen** für eine Antwort oder **Modell-Kurzfassung** für eine Zusammenfassung. Die Schaltfläche **Windows-KI** fragt weiterhin das von Windows ausgewählte Systemmodell ab.

Die Auswahl bleibt im jeweiligen Benutzerprofil gespeichert. Die bisherige Auswahl wurde beibehalten. Die drei zusätzlichen Wege sind von der automatischen Modellauswahl ausgeschlossen. Ein Modellfehler löst keinen Wechsel auf ein anderes Modell aus.

## Bild und Sprache

Unter **Werkzeuge → KI-Funktionen und Beispiele → Bild und Sprache** eine Datei auswählen und einen neuen Zielnamen angeben. Für die Transkription die gesprochene Sprache wählen. Beim Entfernen benötigt LaMa eine gleich große Maske. Weiß wird ersetzt, Schwarz bleibt erhalten.

| Funktion | Modell | Ergebnis des lokalen Tests |
| --- | --- | --- |
| Transkription | Whisper Tiny über Windows ML | Testsatz vollständig erkannt |
| Freistellen | U²-NetP | Transparenz von 0 bis 255 |
| Vergrößern | SESR | 1546 × 1213 auf 3092 × 2426 Pixel |
| Entfernen | LaMa | 51.675 geänderte Pixel im markierten Bereich, keine Änderungen außerhalb |

Der Desktop und der lokale CLI-Befehl `local-media` nutzen gemeinsam `src/Core/LocalAiMedia.cs`. Die Oberfläche befindet sich in `src/Desktop/LocalMediaWindow.cs`. Die Modellumgebung liegt im lokalen KI-Projekt unter `tools/media` und im über `package-cache/media.path` eingebundenen Cache. Die Integration prüft die auf diesem Gerät getesteten Dateien anhand ihrer SHA-256-Werte. Nach einem Austausch von FFmpeg, Python oder den Helfern kann eine erneute Prüfung und Anpassung erforderlich sein. Der Installer im KI-Projekt installiert die Modelle separat. MultiTunnelDL ist ein eigenes Projekt.

Im Startordner `dist/Windows` funktionieren diese Beispiele mit vorhandenen lokalen Dateien und freien Zielnamen.

```powershell
.\multitunneldl-cli.exe local-media speech D:\Medien\Ton.wav D:\Medien\Text.txt de
.\multitunneldl-cli.exe local-media cutout D:\Medien\Foto.jpg D:\Medien\Motiv.png
.\multitunneldl-cli.exe local-media scale D:\Medien\Foto.jpg D:\Medien\Gross.png
.\multitunneldl-cli.exe local-media erase D:\Medien\Foto.jpg D:\Medien\Ergebnis.png D:\Medien\Maske.png
```

Die lokale KI-Sperre, die Profilsperre und die Videopriorität gelten auch für diese Funktionen. Die ursprünglichen NPU-APIs behalten ihren Windows-Status.

## Phi Silica · RTX

Unter **Text bearbeiten → Modell-Kurzfassung** wählt Phi bei mehreren Sätzen die Hauptpassage. MultiTunnelDL übernimmt diese im Wortlaut und ergänzt Auszüge mit Ziffern und erkannten Zeitangaben in Dokumentreihenfolge. Auslassungen sind mit „…“ markiert. Die Werte werden weder umgerechnet noch neu geschrieben. Bei vielen Daten kann die Ausgabe fast so lang wie die Vorlage sein. Ausgeschriebene Mengen und der Bezug einer Angabe sind nicht immer eindeutig. Bei einem einzelnen Satz fragt die App nach einem kurzen Titel und übernimmt erkannte Daten aus dem Original. **Modell fragen** bleibt freie Textgenerierung.

Die Entwickler-App liest die Aufträge über eine private Prozessverbindung. Ein Start darf bis zu 120 Sekunden dauern. Für Kurzfassungen mit bis zu 1.000 Zeichen hat Phi nach dem Bereitschaftssignal höchstens 15 Sekunden Zeit. Ab der Anforderung im Helfer gilt einschließlich des Ladens eine Obergrenze von 25 Sekunden. Danach schließt die App den Helfer und zeigt „Originalauszug · Phi-Zeitlimit“ (CLI-Kennung `source-extract`). Dieser lokale Auszug übernimmt den ersten Abschnitt und die erkannten Zahlen- und Zeitstellen. Er enthält keine generierte Antwort. Prüfung der Berechtigungen, Warteschlange, Prozessstart und Beenden des Helfers können die Gesamtdauer verlängern. Der Helfer fordert Windows bei vorzeitig geschlossener Verbindung zum Abbrechen auf. Für freie Fragen und längere Texte bricht MultiTunnelDL erst nach 150 Sekunden ohne Fortschritt ab. Es gibt für Phi keine feste Gesamtgrenze von drei Minuten. Das Warten auf einen freien Modellplatz zählt separat.

### Modellwechsel und Video

- Erst eine Anforderung startet den Helfer. Im geöffneten Text- oder Medienwerkzeug kann ein weiterer Auftrag den gleichen Phi-Helfer oder die gleiche Bildverarbeitung erneut nutzen. Jeder Textauftrag beginnt ohne Gesprächsverlauf.
- Nach 15 Sekunden Leerlauf, beim Verlassen des Werkzeugs, beim Wechsel der Medienaktion und beim Sperren der lokalen KI wird der wartende Helfer beendet. Beim nächsten Auftrag startet er neu. Die CLI hinterlässt keinen wartenden Helfer.
- Desktop und CLI koordinieren die lokalen Aufträge der KI-Brücke pro Windows-Benutzer und Sitzung. Aion läuft einzeln. Für Phi-3 und Qwen fordert die App bei Ollama die Freigabe nach der Anfrage an. Andere Anwendungen verwalten ihre Sitzungen selbst.
- Die Bildverbesserung im Videoplayer und die Videovorschau haben Vorrang, auch bei erlaubter paralleler Textverarbeitung während normaler Wiedergabe. Sie stoppen konkurrierende Aufträge, warten auf die Freigabe und blockieren neue Modellanfragen. Abgebrochene Aufträge nach dem Video erneut starten.
- Die Dateitranskription ist ein eigener Auftrag. Die Windows-Sprachsteuerung und ihre Dienste werden weder beendet noch umkonfiguriert.

### Messung auf der RTX 4060 Laptop GPU

Bei mehreren Passagen akzeptiert die App die erste Modellausgabe direkt, wenn sie aus genau einem gültigen Auswahlbuchstaben besteht. Sie beendet dann die weitere Generierung. Für frei formulierte Antworten und Titel wartet sie auf den vollständigen Text.

| Test | Gemessene Dauer | Ergebnis |
| --- | --- | --- |
| Satellitenbericht, zwei Durchläufe | 2,94 und 2,67 s | Phi wählte die Passage. Aurora-17, 3,245 und February 14, 2025 blieben erhalten. Die frühere frei generierte Kurzfassung dauerte 26,3 s und ließ Menge und Datum weg. |
| Unmittelbarer deutscher Folgeauftrag | 23,39 und 23,87 s | Gleicher Phi-Prozess je Durchlauf. 09:35 Uhr, 14. Februar 2025, 12:15 Uhr und 3,5 GB blieben erhalten. |
| Kurze Downloadmeldung über die CLI | 3,39 s | Phi wählte die Passage. „10 AM“ und „noon“ blieben erhalten. |
| Wechsel von Phi zu Windows VSR | rund 22 bis 24 s einschließlich Berechnung | Der Phi-Helfer wurde beendet. Acht Testbilder wurden von 240 × 135 auf 480 × 270 Pixel vergrößert. Text- und Bildanfragen blieben während der Bildverbesserung gesperrt. |
| Freie Frage nach der Videovorschau | 5,16 s | Phi beantwortete die Frage nach der Hauptstadt Frankreichs mit „Paris“. |

Bei schnellen Folgeaufträgen kann Windows noch den vorherigen Modellaufruf beenden. Der erste sichtbare Text und die Freigabe der GPU fallen zeitlich auseinander. Die Zeiten umfassen keine Messung am laufenden Videoplayer. Der Test nutzte die Video-Prioritätslogik und die echte Windows-VSR-Vorschau mit synthetischen Frames.

Vor der direkten Buchstabenauswahl überschritt der Downloadtext einmal das Testbudget von 150 Sekunden. Der anschließend getestete Originalauszug übernahm beide Zeiten. Bei allen fünf abschließenden Kurzfassungen bestätigte der Test eine echte Phi-Auswahl. Die Medienprüfungen bestätigten Wiederverwendung, Neustart, Leerlauf, KI-Sperre und Abbruch einer laufenden Objektentfernung für Video. Die vier Medienausgaben (Transkription, Freistellung, Skalierung und Objektentfernung) entsprachen bytegenau den Vergleichsdateien. Die Windows-Sprachsteuerung wurde nicht live getestet. Der NVIDIA-Treiber 621.47 blieb unverändert.

Die Messung umfasst die Textfunktion mit bereits laufendem Windows-Modellhost. Ein Kaltstart kann länger dauern. Der frühere Ausreißer von 638,5 Sekunden ließ sich schon vor dieser Änderung nicht reproduzieren. Windows behielt nach dem Schließen des Phi-Helfers in einem Messlauf rund 7,2 GiB dedizierten Grafikspeicher im eigenen Prozess `WorkloadsSessionHost`. In der abschließenden Leerlaufmessung blieben sogar rund 7,7 GiB belegt. Eine niedrigere Verbrauchsspitze ist nicht nachgewiesen. Der gemeinsam genutzte Speicher fiel von etwa 4,3 auf 2,4 GiB. Beim Wechsel zur Videobildverbesserung kann MultiTunnelDL den beobachteten Windows-Modellhost automatisch beenden, sobald seine Phi-Sitzung geschlossen ist. Das gilt nur, wenn die laufende App den VRAM-Anstieg dieses Hosts während einer erfolgreichen Phi-Anfrage beobachtet hat. Der Helfer prüft Prozessidentität, Microsoft-Signatur, GPU-Aktivität und bekannte Prozesse für Sprachzugriff und Liveuntertitel. Falls eine Prüfung fehlschlägt oder Windows die erforderliche Erhöhung der Rechte nicht zulässt, läuft die Bildverbesserung ohne diesen Zusatzschritt weiter. Die Windows-KI-Dienste behalten ihre Einstellungen.

### Getestete Textfunktionen

| Auswahl | Fragen | Kurzfassung |
| --- | --- | --- |
| Phi Silica · RTX | Kurze Antwort erfolgreich | Auswahl und Übernahme der Originalpassagen erfolgreich. |
| Aion Instruct · WebGPU | Erfolgreich | Erfolgreich. Erste Wahl für Kurzfassungen auf diesem Gerät. |
| Phi-3 Mini · Ollama | Erfolgreich | Ergebnis vorhanden, die Sprache kann von der Eingabe abweichen. |

Die Auswahl der Hauptpassage über Phi verwendet eine kurze Modellantwort. Für die native Windows-Funktion `TextSummarizer`, strukturierte Ausgabe, Umformulierung, Tabellen, Einbettungen und den mehrstufigen Kontext liegt auf diesem System kein erfolgreicher Test vor. Die Antwort eines Modells ist kein Nachweis für alle optionalen SDK-Funktionen.

## Bild und Video

Unter **Bild und OCR** ein lokales Bild oder Video öffnen. Bei Videos zuerst die gewünschte Position auswählen und **Einzelbild lesen** drücken.

| Schaltfläche | Ausführung und Prüfergebnis |
| --- | --- |
| Text erkennen | Windows.Media.Ocr mit de-DE hat den Text der Testkarte vollständig erkannt. |
| Bild beschreiben | Qwen3-VL 2B über lokales Ollama hat Beschriftung, Textfarbe und Hintergrund erkannt. Das Ergebnis lässt sich über **Text auswerten** weiterverwenden. KI-Angaben am Original prüfen. |
| 2× vergrößern | Windows ML mit DirectX hat einen Hardwareadapter gemeldet. Auch der CPU-Weg funktionierte. |
| Videovorschau → Windows VSR · 2× → Berechnen | Microsoft VideoScaler hat alle acht unterschiedlichen Testbilder mit korrekter Position des bewegten Motivs verarbeitet. Die Vorschau verwendet eine Sitzung und vergrößert Vergleichsbilder bis 480 × 270 auf maximal 960 × 540 Pixel. |

Windows VSR ist auf die Vorschau beschränkt. Die Bildfilter im Player laufen getrennt. Die Quelldatei bleibt unverändert. Der separate SDK-Test vergrößerte acht synthetische Videobilder von 640 × 360 auf 1280 × 720. VSR wählt das Gerät automatisch. Die Ausgabe verrät nicht, ob die RTX, die integrierte Grafik oder die CPU gewählt wurde.

## Fehler und Korrekturen

| Beobachtung | Korrektur oder Grenze |
| --- | --- |
| MultiTunnelDL meldete Status 44 | Die ausführbare Datei des Silica-Helfers im Startordner wich von der erwarteten SHA-256-Prüfsumme ab. Der geprüfte Build aus `src/Core/obj/Release/net10.0-windows` wurde übernommen. Die Integritätsprüfung ist weiterhin aktiv. |
| Windows gewährt Zugriff, meldet aber Status 11 bzw. `NotSupportedOnCurrentSystem` | Der Systemweg bleibt sichtbar. Die zusätzliche Wahl **Phi Silica · RTX** nutzt die separat registrierte Entwickler-App mit der lokalen GPU-Zuordnung und der angepassten Textlaufzeit. Ein direkter Test hat Text erzeugt. Diese Zuordnung gilt für die Entwickler-App. |
| Aion über die native Windows-Laufzeit scheiterte an der Geräteinitialisierung | Die zusätzliche Auswahl verwendet das lokale ONNX-Modell und den WebGPU-Provider. |
| VideoScaler meldete Ready und die Einrichtung Success, CreateAsync scheiterte mit `0x8000FFFF` | Der neue x64-Helfer verwendet die installierte Windows App Runtime 2.7.2 und eine eigene Paketidentität mit `systemAIModels`. Ohne die Deklaration trat im Helfer `0x80004005` auf. BGR8 beseitigte `InvalidInputFormat` bei der Übergabe von BGRA8. |
| ImageDescriptionGenerator und experimenteller ImageGenerator | Der direkte Start lieferte `0x80070490`. Bildbeschreibung ist über Qwen verfügbar. Die Windows-Bilderzeugung bleibt auf diesem System nicht verfügbar. |
| TextRecognizer, ImageScaler, ImageObjectExtractor und ImageObjectRemover | Windows Update lieferte `0x80073D3B`, der direkte Start `0x80670016`. Die NPU-Modelle fehlen. Klassische Windows-OCR, Windows ML, die lokale Randfreistellung und die Bereichsabdeckung sind getrennte Verfahren. |
| Experimentelle Spracherkennung | SDK 2.7.1-experimental meldete NotReady, Einrichtung `0x8000FFFF` und Start `0x8A1F0228`. Die optionale CPU-Spracherkennung war nicht einsatzbereit. |

„Lokal unterstützt“ bezeichnet einen verfügbaren Anwendungsweg. Die Modellprüfung prüft Voraussetzungen, die tatsächliche Inferenz erfolgt erst beim Aufruf. Windows-Status, Berechtigungen und Treiber bleiben getrennt davon. Es gibt keine globale Freischaltung für andere Anwendungen.

## Dateien und Betrieb

- `src/Core/TextModels.cs` und `LocalAiBridge.cs` verbinden die drei auswählbaren Anbieter. Die gemeinsame Auswahl gilt für Desktop, CLI und die modellbezogenen Aktionen. Die Videopriorität und die Sperren für lokale KI, gesperrte Profile und Offline-Tests bleiben aktiv.
- `dist/Windows/Models/LocalAI.path` enthält den lokalen Pfad zum vorhandenen Phi-RTX-Projekt. Der Entwickler-Alias und das WebGPU-Modell verwenden dessen Dateien. Das Projekt und seine Modellablage müssen am Ort bleiben. Die Pfaddatei gehört nur auf diesen PC.
- Phi Silica nutzt Standardeingabe und Standardausgabe. Für Aion verwendet die App kurzlebige Ein- und Ausgabedateien im Benutzer-Temp-Ordner. Sie werden im normalen Ablauf nach dem Aufruf entfernt. Wichtige Programmdateien werden vor dem Start per SHA-256 geprüft. Ein aktualisierter Build kann eine erneute Prüfung der hinterlegten Werte erfordern.
- Phi-3 und Qwen benötigen den laufenden lokalen Ollama-Dienst. Die Anwendung verwendet `127.0.0.1:11434` ohne Proxy oder Weiterleitungen und prüft die Modellkennungen samt Digest. Die Bildanalyse erhält nur das ausgewählte Bild bzw. Einzelbild als PNG. Die neue Installation von `qwen3-vl:2b` benötigt etwa 1,9 GB.
- `src/VideoScale` und `Build-VideoScale.ps1` bauen und registrieren `MultiTunnelDL.VideoScale`. Die Ein- und Ausgabe erfolgt über lokale Pipes. `MotionPreview.cs`, `MotionWindow.cs`, `VisionWindow.cs`, `TextModelsWindow.cs` und `LocalAssistance.cs` enthalten Vorschau, Auswahl und Bedienhinweise.
- Der aktive Startordner wurde aktualisiert. Der Build des Desktops lief ohne Warnungen und Fehler. Ein bereits laufender CLI-Prozess behält seine geladene Version bis zum Neustart.

## Funktionstest

In PowerShell 7 im Projektordner `./Test-LocalAI.ps1` starten. Der Test führt die drei Textanfragen über die CLI aus und prüft OCR, CPU, DirectX, VSR, Bildbeschreibung und die Sperre bei deaktivierter lokaler KI über die gebaute Core-Bibliothek. Er verwendet ein leeres temporäres Profil und die mitgelieferte Testkarte. Mit `-SkipText` oder `-SkipVision` lässt sich ein Teil überspringen. Die Erstinitialisierung kann einige Zeit dauern.

## Quellen

[Microsofts Hardwareübersicht](https://learn.microsoft.com/en-us/windows/ai/apis/) beschreibt die Geräteanforderungen. Die [VSR-Dokumentation](https://learn.microsoft.com/en-us/windows/ai/apis/video-super-resolution) erläutert Frameformate und Gerätewahl. Microsoft beschreibt die [experimentelle Spracherkennung](https://learn.microsoft.com/en-us/windows/ai/apis/speech-recognition) separat. Das Bildmodell stammt aus dem [Ollama-Katalog](https://ollama.com/library/qwen3-vl:2b).
