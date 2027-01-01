using MultiTunnelDL.Core;

internal static class BrowserShortcuts
{
    internal static ContextMenuStrip Create(Func<string, Task> open)
    {
        var menu = new ContextMenuStrip();
        Add(I18n.Get("Official App Downloads", "1b6ad32a15cb"),
            ("Telegram · Android APK", "https://telegram.org/dl/android/apk"),
            ("Telegram · Windows x64 Installer", "https://telegram.org/dl/desktop/win64"),
            (I18n.Get("Telegram · Windows x64 portable", "0e7fe3f46920"), "https://telegram.org/dl/desktop/win64_portable"),
            (I18n.Get("Telegram · iPhone and iPad", "8377f3771782"), "https://telegram.org/dl/ios"),
            ("Hiddify · Android APK (Universal)", "https://github.com/hiddify/hiddify-app/releases/latest/download/Hiddify-Android-universal.apk"),
            ("Hiddify · Windows x64 Installer", "https://github.com/hiddify/hiddify-app/releases/latest/download/Hiddify-Windows-Setup-x64.exe"),
            (I18n.Get("Hiddify · iPhone and iPad", "85e46383882c"), "https://apps.apple.com/us/app/hiddify-proxy-vpn/id6596777532"),
            ("Npv Tunnel · Android", "https://play.google.com/store/apps/details?id=com.napsternetlabs.napsternetv"),
            (I18n.Get("Npv Tunnel · iPhone and iPad", "db41ee236152"), "https://apps.apple.com/us/app/npv-tunnel/id1629465476"),
            (I18n.Get("Hiddify · Other platforms", "1be3e2361bb6"), "https://github.com/hiddify/hiddify-app/releases/latest"));
        Add(I18n.Get("Telegram · Free proxy sources", "cbf2ccf830b7"), Engine.TelegramProxySources
            .Select(source => (source.Name, source.Website))
            .Concat([("MTPro.XYZ · MTProto", "https://mtpro.xyz/mtproto"), ("MTPro.XYZ · SOCKS5", "https://mtpro.xyz/socks5"),
                (I18n.Get("ECHO Proxy · MTProto and SOCKS5", "5791fdca9997"), "https://telegramvpn.org/")]).ToArray());
        Add(I18n.Get("Telegram · 10 known proxy channels", "4c5de96e8f21"),
            ("Proxy MTProto · International", "https://t.me/s/ProxyMTProto"),
            ("iRo Proxy · Iran", "https://t.me/s/iRoProxy"),
            ("iMTProto · Iran / International", "https://t.me/iMTProto"),
            ("My Proxy · Iran", "https://t.me/s/Myporoxy"),
            ("ProxyMTProtoIR · Iran", "https://t.me/s/proxymtprotoir"),
            ("TelMTProto · Iran / International", "https://t.me/s/TelMTProto"),
            ("PinkProxy · Iran", "https://t.me/s/PinkProxy"),
            ("Proxy Stars · Iran", "https://t.me/s/MTProxyStar"),
            (I18n.Get("TProxyRU · Russian / International", "f06e0c1f67de"), "https://t.me/s/TProxyRU"),
            ("MTPro.XYZ · International", "https://t.me/s/mtpro_xyz"));
        Add(I18n.Get("Telegram · More proxy channels", "f7304e9be734"),
            ("Nova Proxy · Iran", "https://t.me/s/NPROXY"),
            (I18n.Get("ProxyFree RU · Russian", "4caad327615d"), "https://t.me/s/ProxyFree_Ru"),
            ("Mt proxy · Iran", "https://t.me/s/mt_proxi"),
            ("Proxyy · Iran", "https://t.me/s/proxyy"),
            ("ProxySnipe · Iran", "https://t.me/s/ProxySnipe"),
            ("Iran Proxy · Iran", "https://t.me/s/iran_proxi"),
            ("MTPProxyIrani · Iran", "https://t.me/s/mtpproxyirani"),
            (I18n.Get("Proxy 4 · Multilingual", "a302d0b46b63"), "https://t.me/s/proxy4"));
        Add(I18n.Get("Telegram · NPVT and VPN", "d290d6366b5e"),
            (I18n.Get("AzadNet · VPN, Apps and Guides", "ff178389f01d"), "https://t.me/s/AzadNet"),
            (I18n.Get("V2rayBaaz · V2Ray and NPVT", "78d4e99d5bad"), "https://t.me/s/V2rayBaaz"),
            (I18n.Get("VpnPlusProxy · MTProto and NPVT", "46208558e954"), "https://t.me/s/VpnPlusProxy"),
            (I18n.Get("Proxxiy · NPVT and NPVS", "21cb16f294ef"), "https://t.me/s/Proxxiy"),
            (I18n.Get("FlexEtesalGroup · NPVT Group", "e8736f2a8972"), "https://t.me/FlexEtesalGroup"),
            (I18n.Get("NapsternetV · Community group", "6e552365b3c9"), "https://t.me/napsternetv"));
        Add(I18n.Get("Telegram · Guidance", "7216fb63cfe8"), (I18n.Get("Setting up a proxy", "d50399e9a3f0"), "https://core.telegram.org/proxy"));
        Add(I18n.Get("VPN and Proxy Configurations", "0e23fa0ab7e7"),
            ("IPSpeed · OpenVPN", "https://ipspeed.info/free-openvpn.php"),
            ("IPSpeed · VLESS + Reality", "https://ipspeed.info/free-vless-reality.php"),
            (I18n.Get("IPSpeed · Proxys", "009c8095ce0a"), "https://ipspeed.info/free-proxy.php"),
            ("IPSpeed · L2TP/IPsec", "https://ipspeed.info/free-l2tpipsec.php"),
            ("IPSpeed · SSTP", "https://ipspeed.info/free-sstp.php"),
            ("VPNBook · WireGuard", "https://www.vpnbook.com/de/freevpn/wireguard-vpn"),
            ("gfpcom · WireGuard", "https://raw.githubusercontent.com/wiki/gfpcom/free-proxy-list/lists/wireguard.txt"),
            (I18n.Get("V2Cross · Free configurations", "ffbe98dc4533"), "https://v2cross.com/5045.html"));
        return menu;

        void Add(string category, params (string Label, string Url)[] links)
        {
            var group = new ToolStripMenuItem(category);
            menu.Items.Add(group);
            foreach (var (label, url) in links)
                group.DropDownItems.Add(label, null, async (_, _) => await open(url));
        }
    }
}
