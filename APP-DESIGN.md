# Gemeinsame Desktop-Gestaltung · App-Verbund 2.1

Referenz für Windows und Linux. MultiTunnelDL ist der erste Prüfling. Jede App setzt die Regeln im eigenen Projekt um. Fehlende Funktionen erhalten keine leeren Menüs.

## Fenster und Navigation

- Eine linke Hauptnavigation bleibt sichtbar. Die aktive Seite trägt eine farbige Markierung und einen für Hilfstechnologien lesbaren Namen. Kompakte Navigation behält Tooltips und Tastaturzugriff.
- Rechts stehen Seitentitel, Suchfeld und Aktionen über der Arbeitsfläche. Bei wenig Platz brechen Aktionsleisten um. Die Tabelle oder Vorschau erhält die freie Höhe. Verschiebungen dürfen Speichern und Abbrechen nicht unerreichbar machen.
- Einstellungen öffnen im Hauptfenster. Links stehen Suche und Gruppen mit Pfeilen, rechts Gruppenname, Seitentitel und Inhalt. Tab wechselt den Fokus, Pfeiltasten bewegen den Baum, Eingabe öffnet, Escape im Suchfeld löscht den Filter. Wechsel zwischen Seiten bewahrt ungespeicherte Eingaben innerhalb der Sitzung. Sicherheitsregeln bleiben wirksam.
- Zu jeder Einstellung führt genau eine Seite. Verknüpfungen führen dorthin. Geräteauswahl, Datei- und Ordnerauswahl, Sicherheitsabfragen und Bestätigungen dürfen einen Dialog öffnen. Vollbild, Bild im Bild und Miniplayer werden ausdrücklich gewählt. Beim Zurückkehren bleibt der Bereich erhalten.
- Primäre Aktionen erhalten eine Akzentfläche. Seltene Befehle stehen in beschrifteten Menüs. Keine allein durch Farbe dargestellten Zustände. Fokus sichtbar halten, Kontrast und systemweite Schriftgrößen berücksichtigen. Hilfstexte erklären lokale Folgen und fehlende Voraussetzungen.

## Begriffe für alle Apps

| Funktion | Beschriftung |
| --- | --- |
| Konfiguration | Einstellungen |
| Allgemeine Gruppe und Startseite | Grundlagen → Allgemein |
| Versionsseite | Einstellungen → Update |
| Prüfen | Nach Updates suchen |
| Aktualisierung mit Zustimmung | Update installieren |
| Vorherige Version | Update rückgängig machen |
| Änderungen | Speichern oder Anwenden bei direkter Vorschau |
| Navigation | Zurück, Abbrechen, Schließen |
| Hintergrundaufgabe | Wartet, Läuft, Pausiert, Abgeschlossen, Fehlgeschlagen |
| GPU | GPU anfragen, In der Warteschlange, Freigegeben, Freigabe abgelehnt |
| KI | Modellwahl, Automatisch über Jarvis, Lokales Modell |

Ab 0.8.34 gilt der Bedienstandard 2.1. Die Übersicht startet im selben Hauptfenster. Unter Einstellungen stehen Allgemein, Darstellung, Barrierefreiheit, KI & Modelle, Schnittstellen, Datenschutz, Update und Info in dieser Reihenfolge. Spezialbereiche bleiben ausklappbar. „Zurück“ wechselt zuerst durch die besuchten Einstellungsseiten. „Nach Updates suchen“ und „Update installieren“ verwenden den gemeinsamen Ablauf in STEUERUNG.md.

Neue Profile verwenden Matrix. Bestehende Themen bleiben erhalten. Das Schriftband im Kopfbereich bleibt von den Bedienelementen getrennt. Matrix-Effekt, Bewegung reduzieren und Hoher Kontrast werden pro Profil gespeichert. Das Schriftband berücksichtigt die Windows-Einstellung für Animationen im Clientbereich.

## Referenz für das dunkle Thema

Flächen von außen nach innen `#000000`, `#091411`, `#11251E`. Kanten `#4B806A`, Haupttext `#EFFFF7`, Hilfstext `#B0CBBF`, Akzent `#72FFBA`. Die Auswahl kombiniert Streifen und Fläche. Windows nutzt Segoe UI, Linux bevorzugt die Systemschrift. Linienicons statt Abhängigkeit von Symbolschriften. Raster 4 px, normale Innenabstände 8–16 px bei 100 %, Navigation 34–40 px. Nutzerwahl, hohe Kontraste und Plattformskalierung haben Vorrang.

## Prüfung je Projekt

Screenshots vom Hauptbereich, Einstellungen mit offenem Baum, Updates, Dropdowns, leeren und gefüllten Zuständen. Tastatur, hohe Kontraste, 100/125/150 % und kleinere Fenster auf dem jeweiligen Zielsystem prüfen. In Pages eigene Ergebnisse mit Version, System, offenen Punkten und Eigenheiten ergänzen. Keine Zugangsdaten in Beispielen. Bestehende Beiträge der anderen Projekte bleiben unverändert.

## 0.8.35 · Eingebettete Einstellungen

„Alle Einstellungen“ zeigt die Bereiche und ihre Unterseiten aus demselben Verzeichnis wie der aufklappbare Baum. Der Zähler richtet sich nach den im Profil verfügbaren Seiten. Häufige Ziele stehen oben. „Zurück“ beendet zuerst das eingebettete Unterformular. Ein Wechsel der Kategorie belässt dessen Entwurf bis zur Rückkehr im Speicher. Die Suche versteht auch Werkzeugnamen wie FFmpeg und RTX.

Dauerhafte Konfiguration öffnet über SettingsSection die zugehörige Seite. Unterformulare in einer Einstellungsseite nutzen SettingsNavigator.Edit und prüfen das Ergebnis vor dem Speichern. Datei- und Ordnerauswahl, Freigabe- und Sicherheitsbestätigungen sowie bewusst gewählte Wiedergabefenster folgen ihrem jeweiligen Ablauf.

## 0.8.36 · Matrix und schmale Fenster

In der Matrix-Ansicht verwendet die Desktop-App dunkle Spuren, grüne Griffe und Pfeile für die Bildlaufleisten. Aufklappbare Auswahllisten messen den Platzbedarf ihrer Einträge beim Öffnen. Die Windows-Steuerelemente verarbeiten weiterhin Eingaben und Fokus. Die zusätzlichen Zeichenroutinen bleiben bei aktivem Kontrastmodus der App ausgeschaltet.

Aktionszeilen dürfen umbrechen. „Weitere Kategorien“ in der Mediathek zeigt die verbleibenden Ziele. In kleinen Fenstern bleiben umfangreiche Einstellungsseiten über die Bildlaufleisten erreichbar. Bei Änderungen die Suche, die Mediathek, geöffnete Dropdowns, Tabellenköpfe mit freiem Platz und beide Scrollrichtungen erneut prüfen.
