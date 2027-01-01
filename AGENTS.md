# Build- und Startordner

Alle folgenden Pfade und Befehle beziehen sich auf das Verzeichnis `source/`.

- Verwende `dist/Windows` als festen Startordner für MultiTunnelDL, seine Hilfsprogramme und ausführbare Tests. Lege benötigte Test- oder Diagnoseprogramme dort unter eigenen Dateinamen ab.
- Verwende beim Kompilieren die vorgesehenen `bin`- und `obj`-Ordner erneut. Halte den Startpfad über alle Builds hinweg gleich.

## Gemeinsame Desktop-Releases

- Windows x64 bleibt die Hauptplattform. Entwickle Menüs, Logik, Übersetzungen, CLI und MCP für beide Hauptausgaben aus derselben Quelle. Behandle echte Unterschiede bei Treibern und Betriebssystemdiensten ausdrücklich und erhalte die Schutzvorgaben.
- Nutze für das private Release-Paar `Build-Desktops.sh`. Der Linux-Start mit Wine verwendet dieselben Desktopdateien wie das Windows-ZIP. Die kleinere GTK-Ausgabe ist über `--native` erreichbar.
- Vergleiche bei Änderungen an den Schnittstellen die CLI- und MCP-Kataloge beider entpackten Ausgaben mit `tools/control_smoke.py --inventory`. Beschreibe Abweichungen und unterscheide native Windows-Tests von Wine-Tests.
