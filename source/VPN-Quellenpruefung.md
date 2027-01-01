# Aktueller VPN- und Proxy-Quellenabgleich

## Nachprüfung der Screenshots und öffentlichen Feeds

Der aktuelle Katalog umfasst **89 Einträge mit 62 direkt importierbaren Listen**. Die vollständigen Anbieter- und Feed-Links stehen im [Quellenkatalog](MultiTunnelDL-VPN-Quellen.md).

| Screenshot oder Anbieter | Nachprüfung und Umsetzung |
| --- | --- |
| [V2Cross](https://v2cross.com/5045.html) | Der Beitrag enthält einzelne Konfigurationslinks und zwei öffentlich verlinkte deutsche Abo-Adressen. Beide lieferten dieselbe Liste. MultiTunnelDL enthält den Hauptfeed, den ShadowSharing-Spiegel und alle 15 veröffentlichten Pawdroid-Sprachlisten. Die 15 Listen lieferten beim Abruf unterschiedliche Endpunktmengen. |
| [FineProxy](https://fineproxy.org/de/free-proxy/) | Der Massenexport ist in der Seite eingebettet. In der Stichprobe enthielt er 1.000 Datensätze. Daraus las die App 1.022 IP-Port-Protokoll-Kombinationen ein, da einzelne Endpunkte mehrere Protokolle angeben. |
| [IPRoyal](https://iproyal.com/free-proxy-list/) | Öffentliche Proxy-Tabelle. Der integrierte Parser las die zehn Endpunkte aus den mit der Seite gelieferten Anfangsdaten. |
| [VPNBook OpenVPN](https://www.vpnbook.com/de/freevpn/openvpn) | Der öffentliche Download-Endpunkt lieferte eine gültige .ovpn-Datei. Die App liest die veröffentlichte Serverliste und den gemeinsamen Login und importiert TCP-443-Profile. Die übrigen Ports bleiben auf der Website auswählbar. |
| [VPNBook WireGuard](https://www.vpnbook.com/de/freevpn/wireguard-vpn) | Die Konfiguration wird pro Gerät erzeugt und nach Bestätigung der Bedingungen heruntergeladen. Der Link steht unter manuellen Downloads. |
| [IPSpeed](https://ipspeed.info/free-openvpn.php) | Der Screenshot zeigt konkrete .ovpn-Dateien und das Limit von einem Dateidownload je zehn Sekunden. Der automatische Abruf lieferte HTTP 403. Alle fünf IPSpeed-Seiten bleiben im Katalog für den Browser. |
| [auto-ovpn](https://github.com/9xN/auto-ovpn/tree/main/configs) | Die GitHub-API meldete 98 Dateien. Der Import ruft bis zu 12 ländergemischte .ovpn-Dateien ab. Eine Stichprobe wurde mit dem App-Parser geprüft. |
| [Abc Configs](https://github.com/freeVpnMan/abc-configs-free-vpn-proxy) | Das README enthält Konfigurationslinks in einer Tabelle. Der Parser importierte in der Stichprobe zehn Profile und meldete sechs Einträge mit Hinweisen. |
| [free_server_v2ray](https://github.com/chaishpish/free_server_v2ray) | Das Repository veröffentlicht einen MTProto-Feed für Telegram. Die App führt es als Referenz. |

Geprüft wurden die veröffentlichten Daten und Stichproben mit dem App-Parser. Verbindungen zu den einzelnen Proxy- und VPN-Servern wurden dabei nicht getestet.

## Vorherige Prüfung von 110 Links

Stand 9. Dezember 2026. Zusammengeführt wurden die Desktop-Datei **# Plane VPN-gestützte Downloader-Ap.md**, die früher genannten Anbieter und die zusätzlich recherchierten Quellen im MultiTunnelDL-Katalog.

**110 eindeutige öffentliche oder technische Links** · **108 Abrufe** · **103 erreichbar** · **5 mit HTTP 403** · **2 Platzhalter ausgespart**. Die neun zuvor als persönlich eingeordneten V2Nodes-Pfade sind öffentliche Anbieter-Abos. Alle neun lieferten beim erneuten Abruf Profildaten.

Bei dieser vorherigen Prüfung waren **41 Feeds direkt in der App importierbar**. Anbieter-Webseiten, öffentliche Web-Proxys und Verzeichnisse stehen separat. Die Prüfung bewertet Quelle und Stichprobe. Die einzelnen VPN-Server wurden dafür nicht angewählt. Ein regionaler Name beschreibt die Zielgruppe der Liste, nicht das Land aller enthaltenen VPN-Ausgänge.

Die Stichprobe war je Quelle auf 384 KiB begrenzt. Ein HTTP-403-Befund beschreibt diesen Abrufweg. Die jeweilige Website kann im Browser einen anderen Zugriff anbieten.

Bereits installierte oder manuell deaktivierte Profile behalten ihre Auswahl. Regionale Listen werden erst gefiltert, wenn du die Region ausdrücklich festlegst.

## Direkt importierbare Feeds (41)

| Link | Zielgruppe | Ergebnis | Inhalt oder Angebot | Herkunft |
| --- | --- | --- | --- | --- |
| [ProxyFreeOnly](<https://proxyfreeonly.com/api/free-proxy-list?limit=500&page=1>) | — | Abrufbar | JSON mit Endpunkten oder Profilen · HTTP · SOCKS | Katalog |
| [Geonode](<https://proxylist.geonode.com/api/proxy-list?page=1&limit=500&sort_by=responseTime&sort_type=asc>) | — | Abrufbar | JSON mit Endpunkten oder Profilen · HTTP · SOCKS | Katalog |
| [Hiddify · Anonymous](<https://raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/main/configs/proxy_configs.txt>) | — | Abrufbar | Linkliste hysteria2, ss, trojan, vless, vmess · Proxy- oder VPN-Abonnement | Anhang, Katalog |
| [MatinGhanbari · V2Ray Configs](<https://raw.githubusercontent.com/MatinGhanbari/v2ray-configs/main/subscriptions/base64/all_sub.txt>) | — | Abrufbar | Linkliste ss, ssr, trojan, vless, vmess · V2Ray | Katalog |
| [IRV2ray · VLESS](<https://raw.githubusercontent.com/Mohammadgb0078/IRV2ray/main/vless.txt>) | Iran | Abrufbar | Linkliste vless · VLESS | Katalog |
| [IRV2ray · VMess](<https://raw.githubusercontent.com/Mohammadgb0078/IRV2ray/main/vmess.txt>) | Iran | Abrufbar | Linkliste vmess · VMess | Katalog |
| [Pawdroid · China](<https://raw.githubusercontent.com/Pawdroid/Free-servers/main/sub>) | China | Abrufbar | Linkliste ss, vless · V2Ray | Katalog |
| [ProxyScrape](<https://raw.githubusercontent.com/ProxyScrape/free-proxy-list/main/proxies/all/data.txt>) | — | Abrufbar | Linkliste http, socks4, socks5 · HTTP · SOCKS | Katalog |
| [Free V2Ray Configs Iran](<https://raw.githubusercontent.com/RaMiNZer0/free-v2ray-configs-iran/main/sub.txt>) | Iran | Abrufbar | Linkliste vless · V2Ray | Katalog |
| [thespeedx-http](<https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/http.txt>) | — | Abrufbar | Kein Profilformat in der Stichprobe erkannt · Proxy- oder VPN-Abonnement | Katalog |
| [thespeedx-socks5](<https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/socks5.txt>) | — | Abrufbar | Kein Profilformat in der Stichprobe erkannt · Proxy- oder VPN-Abonnement | Katalog |
| [Hiddify · Mahsa](<https://raw.githubusercontent.com/hiddify/hiddify-app/main/test.configs/mahsa>) | Iran | Abrufbar | Linkliste https · Proxy- oder VPN-Abonnement | Anhang, Katalog |
| [igareck · Russland](<https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_VLESS_RUS.txt>) | Russland | Abrufbar | Linkliste vless · VLESS | Katalog |
| [MahsaNet · MCI 1](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mci/sub_1.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MCI 2](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mci/sub_2.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MCI 3](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mci/sub_3.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MCI 4](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mci/sub_4.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MTN 1](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mtn/sub_1.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MTN 2](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mtn/sub_2.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MTN 3](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mtn/sub_3.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [MahsaNet · MTN 4](<https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mtn/sub_4.txt>) | Iran | Abrufbar | Linkliste hysteria2, ss, vless, vmess · V2Ray | Anhang, Katalog |
| [Free Xray GCP](<https://raw.githubusercontent.com/noahclanman/free-xray-gcp/main/output/top100.txt>) | — | Abrufbar | Linkliste ss, trojan, vless, vmess · Xray | Katalog |
| [Hiddify · Patterniha](<https://raw.githubusercontent.com/patterniha/Free-Configs/main/configs.txt>) | — | Abrufbar | Linkliste vless · Proxy- oder VPN-Abonnement | Anhang, Katalog |
| [pog7x · GitHub Mirror](<https://raw.githubusercontent.com/pog7x/vpn-configs/master/githubmirror/1.txt>) | — | Abrufbar | Linkliste http, https, hy2, hysteria2, socks5, ss, ssr, trojan, vless, vmess · V2Ray | Katalog |
| [Proxifly](<https://raw.githubusercontent.com/proxifly/free-proxy-list/main/proxies/all/data.txt>) | — | Abrufbar | Linkliste http, https, socks4, socks5 · HTTP · HTTPS · SOCKS | Katalog |
| [stormsia-http](<https://raw.githubusercontent.com/stormsia/proxy-list/main/http.txt>) | — | Abrufbar | Linkliste http · Proxy- oder VPN-Abonnement | Katalog |
| [stormsia-socks5](<https://raw.githubusercontent.com/stormsia/proxy-list/main/socks5.txt>) | — | Abrufbar | Linkliste socks5 · Proxy- oder VPN-Abonnement | Katalog |
| [Fresh Proxy List](<https://raw.githubusercontent.com/vakhov/fresh-proxy-list/master/proxylist.csv>) | — | Abrufbar | CSV mit Proxy-Endpunkten · HTTP · SOCKS | Katalog |
| [gfpcom · Hysteria2](<https://raw.githubusercontent.com/wiki/gfpcom/free-proxy-list/lists/hy2.txt>) | — | Abrufbar | Linkliste hy2 · Hysteria2 | Katalog |
| [gfpcom-socks5](<https://raw.githubusercontent.com/wiki/gfpcom/free-proxy-list/lists/socks5.txt>) | — | Abrufbar | Linkliste socks5 · Proxy- oder VPN-Abonnement | Katalog |
| [gfpcom · TUIC](<https://raw.githubusercontent.com/wiki/gfpcom/free-proxy-list/lists/tuic.txt>) | — | Abrufbar | Linkliste tuic · TUIC | Katalog |
| [VPN Gate](<https://www.vpngate.net/api/iphone/>) | — | Abrufbar | OpenVPN-CSV mit Profilen · OpenVPN · CSV-Feed | Katalog |
| [V2Nodes · Alle Länder](<https://www.v2nodes.com/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · CA](<https://www.v2nodes.com/country/ca/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · US](<https://www.v2nodes.com/country/us/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · DE](<https://www.v2nodes.com/country/de/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · CH](<https://www.v2nodes.com/country/ch/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · AE](<https://www.v2nodes.com/country/ae/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · RU](<https://www.v2nodes.com/country/ru/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · HK](<https://www.v2nodes.com/country/hk/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |
| [V2Nodes · JP](<https://www.v2nodes.com/country/jp/>) | — | HTTP 200 beim Abo-Abruf | Öffentliche Profilliste; Schlüssel über Anbieter-Webseite aufgelöst | Anhang, Katalog |

## Anbieterseiten, manuelle Downloads und Konten (52)

| Link | Zielgruppe | Ergebnis | Inhalt oder Angebot | Herkunft |
| --- | --- | --- | --- | --- |
| [FineProxy](<https://fineproxy.org/de/free-proxy/>) | — | Abrufbar | Webseite · Proxy-Angebot | Katalog |
| [Geonode](<https://geonode.com/de/free-proxy-list>) | — | Abrufbar | Webseite · HTTP · SOCKS | Katalog |
| [Hiddify · Anonymous](<https://github.com/4n0nymou3/multi-proxy-config-fetcher>) | — | Abrufbar | Webseite · Proxy- oder VPN-Abonnement | Anhang, Katalog |
| [auto-ovpn](<https://github.com/9xN/auto-ovpn/tree/main/configs>) | — | Abrufbar | Webseite mit Datei- oder ZIP-Links · OpenVPN · .ovpn | Katalog |
| [MatinGhanbari · V2Ray Configs](<https://github.com/MatinGhanbari/v2ray-configs>) | — | Abrufbar | Webseite · V2Ray | Anhang, Katalog |
| [IRV2ray · VLESS](<https://github.com/Mohammadgb0078/IRV2ray>) | Iran | Abrufbar | Webseite · VLESS; VMess | Anhang, Katalog |
| [Pawdroid · China](<https://github.com/Pawdroid/Free-servers>) | China | Abrufbar | Webseite mit Konfigurationslinks · V2Ray | Anhang, Katalog |
| [ProxyScrape](<https://github.com/ProxyScrape/free-proxy-list>) | — | Abrufbar | Webseite · HTTP · SOCKS | Anhang, Katalog |
| [Free V2Ray Configs Iran](<https://github.com/RaMiNZer0/free-v2ray-configs-iran>) | Iran | Abrufbar | Webseite mit Konfigurationslinks · V2Ray | Anhang, Katalog |
| [thespeedx-http](<https://github.com/TheSpeedX/PROXY-List>) | — | Abrufbar | Webseite · Proxy- oder VPN-Abonnement | Katalog |
| [gfpcom · TUIC](<https://github.com/gfpcom/free-proxy-list/wiki>) | — | Abrufbar | Webseite · Hysteria2; Proxy- oder VPN-Abonnement; TUIC | Katalog |
| [Hiddify · Mahsa](<https://github.com/hiddify/hiddify-app>) | — | Abrufbar | Webseite mit Datei- oder ZIP-Links · Proxy- oder VPN-Abonnement; WARP · Psiphon | Katalog |
| [igareck · Russland](<https://github.com/igareck/vpn-configs-for-russia>) | Russland | Abrufbar | Webseite · VLESS | Anhang, Katalog |
| [MahsaNet · MCI 1](<https://github.com/mahsanet/MahsaFreeConfig>) | Iran | Abrufbar | Webseite · V2Ray | Anhang, Katalog |
| [Free Xray GCP](<https://github.com/noahclanman/free-xray-gcp>) | — | Abrufbar | Webseite · Xray | Anhang, Katalog |
| [Hiddify · Patterniha](<https://github.com/patterniha/Free-Configs>) | — | Abrufbar | Webseite · Proxy- oder VPN-Abonnement | Anhang, Katalog |
| [pog7x · GitHub Mirror](<https://github.com/pog7x/vpn-configs>) | — | Abrufbar | Webseite · V2Ray | Katalog |
| [Proxifly](<https://github.com/proxifly/free-proxy-list>) | — | Abrufbar | Webseite · HTTP · HTTPS · SOCKS | Katalog |
| [stormsia-http](<https://github.com/stormsia/proxy-list>) | — | Abrufbar | Webseite · Proxy- oder VPN-Abonnement | Katalog |
| [Fresh Proxy List](<https://github.com/vakhov/fresh-proxy-list>) | — | Abrufbar | Webseite · HTTP · SOCKS | Anhang, Katalog |
| [Hide.me](<https://hide.me/en/proxy>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [IPRoyal](<https://iproyal.com/free-proxy-list/>) | — | Abrufbar | Webseite · Proxy-Angebot | Katalog |
| [IPSpeed · L2TP/IPsec](<https://ipspeed.info/free-l2tpipsec.php>) | — | HTTP 403 | Inhalt beim Abruf nicht verifiziert · L2TP/IPsec · Windows-VPN | Anhang, Katalog |
| [IPSpeed · OpenVPN](<https://ipspeed.info/free-openvpn.php>) | — | HTTP 403 | Inhalt beim Abruf nicht verifiziert · OpenVPN · .ovpn | Anhang, Katalog |
| [IPSpeed · Proxies](<https://ipspeed.info/free-proxy.php>) | — | HTTP 403 | Inhalt beim Abruf nicht verifiziert · HTTP · SOCKS | Anhang, Katalog |
| [IPSpeed · SSTP](<https://ipspeed.info/free-sstp.php>) | — | HTTP 403 | Inhalt beim Abruf nicht verifiziert · SSTP · Windows-VPN | Anhang, Katalog |
| [IPSpeed · VLESS + Reality](<https://ipspeed.info/free-vless-reality.php>) | — | HTTP 403 | Inhalt beim Abruf nicht verifiziert · VLESS + Reality · Link | Anhang, Katalog |
| [Oxylabs](<https://oxylabs.io/products/free-proxies>) | — | Abrufbar | Webseite · Proxy-Angebot | Katalog |
| [ProxyFreeOnly](<https://proxyfreeonly.com/de/free-proxy-list>) | — | Abrufbar | Webseite · HTTP · SOCKS | Katalog |
| [Proxyium](<https://proxyium.com/>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [gfpcom · WireGuard-Links](<https://raw.githubusercontent.com/wiki/gfpcom/free-proxy-list/lists/wireguard.txt>) | — | Abrufbar | Linkliste wireguard · WireGuard · Share-Link | Katalog |
| [Shifter](<https://shifter.io/de/web-proxy>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [V2Cross](<https://v2cross.com/en/free-v2ray-nodes/>) | — | Abrufbar | Webseite mit Konfigurationslinks · VMess · VLESS · Trojan · Shadowsocks | Anhang, Katalog |
| [Whoer](<https://whoer.net/webproxy>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [4everproxy](<https://www.4everproxy.com/>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [BlockAway](<https://www.blockaway.net/>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [CroxyProxy](<https://www.croxyproxy.net/_de/>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [FilterBypass](<https://www.filterbypass.me/>) | — | Abrufbar · Weiterleitung zu filterbypass.me | Webseite · Web-Proxy | Katalog |
| [ProxFree](<https://www.proxfree.com/>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [ProxySite](<https://www.proxysite.com/>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [V2Nodes · AE](<https://www.v2nodes.com/country/ae/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [V2Nodes · CA](<https://www.v2nodes.com/country/ca/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Anhang, Katalog |
| [V2Nodes · CH](<https://www.v2nodes.com/country/ch/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [V2Nodes · DE](<https://www.v2nodes.com/country/de/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [V2Nodes · HK](<https://www.v2nodes.com/country/hk/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [V2Nodes · JP](<https://www.v2nodes.com/country/jp/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [V2Nodes · RU](<https://www.v2nodes.com/country/ru/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [V2Nodes · US](<https://www.v2nodes.com/country/us/>) | — | Abrufbar | Webseite · V2Ray · Länderabonnement | Katalog |
| [VPNBook · OpenVPN](<https://www.vpnbook.com/de/freevpn/openvpn>) | — | Abrufbar | Webseite · OpenVPN · .ovpn | Anhang, Katalog |
| [VPNBook Web Proxy](<https://www.vpnbook.com/webproxy>) | — | Abrufbar | Webseite · Web-Proxy | Katalog |
| [VPN Gate](<https://www.vpngate.net/en/>) | — | Abrufbar | Webseite · OpenVPN · CSV-Feed | Katalog |
| [Webshare](<https://www.webshare.io/features/free-proxy>) | — | Abrufbar | Webseite · Proxy-Angebot | Katalog |

## Vorlagen, Diagnosen und Projektverzeichnisse (8)

| Link | Zielgruppe | Ergebnis | Inhalt oder Angebot | Herkunft |
| --- | --- | --- | --- | --- |
| [Cloudflare DoH Proxy](<https://github.com/4n0nymou3/cloudflare-doh-proxy>) | — | Abrufbar | Webseite · DNS · Projektseite | Anhang, Katalog |
| [free_server_v2ray](<https://github.com/chaishpish/free_server_v2ray>) | — | Abrufbar | Webseite · Quellenverzeichnis · Telegram | Anhang, Katalog |
| [abc-configs-free-vpn-proxy](<https://github.com/freeVpnMan/abc-configs-free-vpn-proxy>) | — | Abrufbar | Webseite mit Konfigurationslinks · Quellenverzeichnis | Anhang, Katalog |
| [PlainProxies](<https://plainproxies.com/>) | — | Abrufbar | Webseite · Anbieter-Webseite | Katalog |
| [raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/main/configs/hiddify/Anonymous_Serverless.jsonc](<https://raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/main/configs/hiddify/Anonymous_Serverless.jsonc>) | — | Abrufbar | Kein Profilformat in der Stichprobe erkannt · Proxy- oder VPN-Abonnement | Anhang, Katalog |
| [raw.githubusercontent.com/hiddify/hiddify-app/main/test.configs/warp](<https://raw.githubusercontent.com/hiddify/hiddify-app/main/test.configs/warp>) | — | Abrufbar | Kein Profilformat in der Stichprobe erkannt · WARP · Psiphon | Anhang, Katalog |
| [V2ray Config Pool](<https://sourceforge.net/projects/v2ray-config-pool/>) | — | Abrufbar | Webseite · Externe Anwendung | Anhang, Katalog |
| [V2Cross · NetScope](<https://v2cross.com/netscope/zh/>) | — | Abrufbar | Webseite · IP · DNS · VPN-Diagnose | Anhang, Katalog |

## Technische Verweise und Platzhalter (9)

| Link | Zielgruppe | Ergebnis | Inhalt oder Angebot | Herkunft |
| --- | --- | --- | --- | --- |
| browser-test.invalid | — | Übersprungen | Platzhalter aus einer Anleitung | Anhang |
| [github.com/GoogleChromeLabs/chrome-for-testing](<https://github.com/GoogleChromeLabs/chrome-for-testing>) | — | Abrufbar | Webseite | Anhang |
| [github.com/brave/brave-browser/releases](<https://github.com/brave/brave-browser/releases>) | — | Abrufbar | Webseite | Anhang |
| [github.com/ungoogled-software/ungoogled-chromium-windows](<https://github.com/ungoogled-software/ungoogled-chromium-windows>) | — | Abrufbar | Webseite | Anhang |
| [hiddify.com/app/Routing-in-Hiddify-app](<https://hiddify.com/app/Routing-in-Hiddify-app/>) | — | Abrufbar | Webseite | Anhang |
| [learn.microsoft.com/en-us/windows-hardware/drivers/network/using-bind-or-connect-redirection](<https://learn.microsoft.com/en-us/windows-hardware/drivers/network/using-bind-or-connect-redirection>) | — | Abrufbar | Webseite | Anhang |
| raw.githubusercontent.com/$f | — | Übersprungen | Platzhalter aus einer Anleitung | Anhang |
| [support.surfshark.com/hc/en-us/articles/360017349293-How-to-use-Surfshark-Bypasser-on-Windows](<https://support.surfshark.com/hc/en-us/articles/360017349293-How-to-use-Surfshark-Bypasser-on-Windows>) | — | Abrufbar | Webseite | Anhang |
| [vakhov.github.io/fresh-proxy-list](<https://vakhov.github.io/fresh-proxy-list/>) | — | Abrufbar | Webseite | Anhang |

