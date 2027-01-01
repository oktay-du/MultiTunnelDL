# Filesharing-Apps und Designvorlagen

Stand 10. Dezember 2026

| Original | So funktionierte es | Heutige Referenz | Für MultiTunnelDL |
| --- | --- | --- | --- |
| eMule | eD2k-Server, dezentrales Kad, Datei-Hashes, Quellen und Upload-Warteschlange | [eMule Community](https://www.emule-project.com/home/perl/general.cgi?l=2&rm=download), [aMule](https://amule-org.github.io/docs), [eMule Qt](https://emule-qt.org/) | Stichwort- und Quellensuche sind vorhanden. Sammlungen, AICH-Reparatur, eingehende Transfers und vollständiger Quellenaustausch sind weitere Ausbaustufen. |
| LimeWire | Gnutella-Suche mit direktem Dateitransfer, Filtern und Medienbibliothek | [WireShare](https://sourceforge.net/projects/wireshare/) und [gtk-gnutella](https://github.com/gtk-gnutella/gtk-gnutella) als Gnutella-Referenzen, [FrostWire](https://github.com/frostwire/frostwire) als BitTorrent-Nachfolger. [LimeWire heute](https://limewire.com/about) betreibt Webfreigaben und ein KI-Studio. | Dateitypfilter und Einzeldateiauswahl passen zur bestehenden Suche. Gnutella benötigt einen eigenen Netzwerkadapter für Suche, Quellen und Transfer. |
| KaZaA | FastTrack mit Supernodes, Medienkategorien und Direkttransfers | [Historische FastTrack-Dokumentation](https://www.copyright.gov/docs/mgm/sharman-networks.pdf) und [Nicotine+](https://github.com/nicotine-plus/nicotine-plus) als funktionale Alternative | Medienfilter und Browse-Ansicht lassen sich auf die vorhandene Oberfläche übertragen. FastTrack bleibt ein eigenes Protokoll. |
| Napster | Zentraler Suchindex mit Dateitransfers zwischen Nutzern | [Historisches Napster](https://www.govinfo.gov/content/pkg/CHRG-106shrg75313/pdf/CHRG-106shrg75313.pdf), [Napster heute](https://www.napster.com/) mit KI-Angeboten, [slskd](https://github.com/slskd/slskd/) als heutiger Soulseek-Dienst | Ein lokaler slskd-Adapter kann Suche, Treffer und Download-Übergabe abbilden. Die Verbindung zu Soulseek läuft dann über slskd. |
| JDownloader | Linksammler, Hoster-Plugins und Regeln für Dateinamen, Pakete und Zielordner | [Packagizer-Dokumentation](https://support.jdownloader.org/en/knowledgebase/article/what-is-the-packagizer) | Der Linksammler ist vorhanden. Regelvorschau und zielordnerbezogene Regeln sind sinnvolle Erweiterungen. |
| qBittorrent | BitTorrent, Suchplugins, Tracker, Peer-Ansicht, RSS und WebUI | [qBittorrent-Projekt](https://www.qbittorrent.org/), [I2P-Einstellungen in der WebUI](https://github.com/qbittorrent/qBittorrent/blob/master/src/webui/www/private/views/preferences.html) | Die lokale WebUI und Suchplugins sind angebunden. I2P-Torrents brauchen eine dafür eingerichtete Instanz mit SAM und deaktiviertem Mischbetrieb. |

## Themes

| Vorlage | Classic | Modern |
| --- | --- | --- |
| eMule | Helles Blaugrau, dunkelblaue Akzente und kompakte Bedienelemente | Graphit und Petrol mit kühlem Cyan |
| LimeWire | Warmgrauer Rahmen, blaugraue Tabellenköpfe, gelbe Auswahl und gedämpftes Grün | Tiefes Grün, leuchtendes Mint und größere Rundungen |
| KaZaA | Warmes Grau und Bernstein | Dunkles Graphit mit warmem Orange |
| Napster | Perlgrau und Indigo | Schwarzblau und kräftiges Violett |
| JDownloader | Warmes Hellgrau und Orange | Schiefer mit orangefarbenem Akzent |
| qBittorrent | Heller, sachlicher Qt-Stil in Blau | Kühle dunkle Flächen mit blauem Akzent |

Die Themes verwenden die Navigation und Bedienelemente von MultiTunnelDL. Farben, Kontraste und Eckenradien unterscheiden die Stilvarianten.

## I2P und Tor

- **I2P-Webdownloads** verwenden einen lokalen I2P-HTTP-Proxy für `.i2p`-Adressen. I2P-BitTorrent bildet eigene Schwärme. Dafür kommen I2PSnark oder eine kompatible qBittorrent-Instanz infrage. Eine native Integration würde SAM-Streams und eine getrennte Peer- und Tracker-Verwaltung benötigen. [I2P-BitTorrent](https://www.i2p.net/en/docs/applications/bittorrent/) · [SAM-API](https://i2p.net/en/docs/api/samv3/) · [I2P-Überblick](https://de.wikipedia.org/wiki/I2P)
- **Tor-Freigaben** sind als Onion-Dienste möglich. OnionShare stellt dafür einen Webserver bereit und kann eine Freigabe als ZIP abrufen. Eine Linkseite im Onion-Netz und die Peer-Verbindungen eines Torrents sind getrennte Dinge. Seeder und Leecher gehören zum jeweiligen BitTorrent-Schwarm. Das Tor-Projekt rät wegen möglicher IP-Offenlegung von BitTorrent über Tor ab. [OnionShare](https://docs.onionshare.org/2.7.2/en/features.html) · [Hinweis des Tor Project](https://support.torproject.org/about-tor/using-and-sharing/torrent/)

## Lokale Funktions- und Netzwerkreferenzen

- [LimeWire 4.16.7](../../../../2026-12-10/ma/LimeWire-Analyse.md)
- [eMule 0.72a Community](../../../../2026-12-10/ma/eMule-Community-Analyse.md)
- [Napster 2.0 Beta 10.4](../../../../2026-12-10/ma/Napster-Analyse.md)
- [WinMX 3.53 und 3.54 Beta 4 mit Community Patch](../../../../2026-12-10/ma/WinMX-Analyse.md)
- [KaZaA, Kazaa Lite Resurrection und K-Lite](../../../../2026-12-10/ma/KaZaA-Analyse.md)
- [P2P-Adressinventar](../../../../2026-12-10/ma/P2P-Adressinventar.tsv) und [eMule-Kad-Snapshot](../../../../2026-12-10/ma/eMule-Kad-Kontakte.tsv)

Die Inventare dokumentieren gespeicherte und im Programm enthaltene Adressen. Sie werden nicht als aktive Standardquellen geladen.
