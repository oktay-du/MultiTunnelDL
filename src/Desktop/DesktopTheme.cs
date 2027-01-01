using System.Drawing;

internal sealed record DesktopTheme(string Id, string Name, bool Light, int Canvas, int Surface, int Raised, int Border,
    int Text, int Muted, int Accent, int ButtonDiameter, bool Classic = false, int? SelectionFill = null, int? AlternateRow = null)
{
    public override string ToString() => Name;

    internal static readonly DesktopTheme[] All =
    [
        new("matrix", "Matrix", false, 0x000000, 0x091411, 0x11251e, 0x4b806a, 0xeffff7, 0xb0cbbf, 0x72ffba, 8, SelectionFill: 0x113e2d),
        new("neon", "Neon", false, 0x10141d, 0x191f2d, 0x222b3c, 0x364357, 0xf3f6fc, 0xafbdd1, 0xbda6ff, 9),
        new("windows", I18n.Get("Windows 11 · dark", "05174496ccdf"), false, 0x202020, 0x2b2b2b, 0x333333, 0x505050, 0xf5f5f5, 0xc3c3c3, 0xd7a5ff, 6),
        new("emule-classic", "eMule · Classic", true, 0xeeeadd, 0xfffef9, 0xdce7f5, 0x93a7c6, 0x192b46, 0x455b75, 0x244f9e, 2, true),
        new("emule-modern", "eMule · Modern", false, 0x0c1a21, 0x142731, 0x1b3541, 0x325261, 0xeaf8ff, 0xa8c3ce, 0x73dcf4, 10),
        new("limewire-classic", "LimeWire · Classic", true, 0xddd8ce, 0xfffefd, 0xd4dfea, 0x838b8d, 0x1c2526, 0x4d5960,
            0x3d6729, 2, true, SelectionFill: 0xffdf77, AlternateRow: 0xf0f5fa),
        new("limewire-modern", "LimeWire · Modern", false, 0x091510, 0x111f18, 0x1b3527, 0x315940, 0xf2fff6, 0xb0ceba, 0xb2f277, 20),
        new("kazaa-classic", "KaZaA · Classic", true, 0xe4e2d9, 0xfdfcf7, 0xe7f0b9, 0xa7a68b, 0x282e1e, 0x51563c, 0x4e6916, 2, true),
        new("kazaa-modern", "KaZaA · Modern", false, 0x191a13, 0x24291a, 0x353d26, 0x695474, 0xf8fce9, 0xc2cdab, 0xc8f467, 12),
        new("napster-classic", "Napster · Classic", true, 0xd8d9db, 0xf6f7fa, 0xf4efbf, 0x979aa5, 0x20243a, 0x474e62, 0x282c7a, 2, true),
        new("napster-modern", "Napster · Modern", false, 0x100e17, 0x1b1723, 0x2c2035, 0x543c5e, 0xfdf4fa, 0xcdbece, 0xff91dc, 16),
        new("ares-classic", "Ares Galaxy · Classic", true, 0xece9dc, 0xfffdf6, 0xd4e1fc, 0x8fa7d6, 0x192a4c, 0x415574, 0x214eac, 2, true),
        new("ares-modern", "Ares Galaxy · Modern", false, 0x10192e, 0x1a2846, 0x253858, 0x445777, 0xfcf8e9, 0xb7c4df, 0xffd562, 13),
        new("winmx-classic", "WinMX · Classic", true, 0xe0e1e1, 0xf5f6f6, 0xd5ddd6, 0x929e96, 0x222a24, 0x48564b, 0x265f34, 2, true),
        new("winmx-modern", "WinMX · Modern", false, 0x151b18, 0x222b26, 0x313e35, 0x4b6454, 0xf0f8ee, 0xb8cbb9, 0x7be792, 8),
        new("jdownloader-classic", I18n.Get("JDownloader · Classic", "cdf12a81b9b3"), true, 0xe9e7e3, 0xfbfaf7, 0xddd9d0, 0xa69f90, 0x322c24, 0x615748, 0x994713, 2, true),
        new("jdownloader-modern", I18n.Get("JDownloader · Modern", "dd8037e75866"), false, 0x1a1d23, 0x242a33, 0x313c49, 0x4d5c6e, 0xf8f7f5, 0xc2c9d4, 0xffa361, 9),
        new("qbittorrent-classic", "qBittorrent · Classic", true, 0xe8eef4, 0xfafcfe, 0xd8e6f2, 0x9dafc3, 0x213244, 0x4b6178, 0x17598c, 2, true),
        new("qbittorrent-modern", "qBittorrent · Modern", false, 0x151d2b, 0x202c3f, 0x2d3e58, 0x435c7d, 0xf3f7fe, 0xb6c8df, 0x86bdff, 10)
    ];

    internal static DesktopTheme Resolve(string id) => All.FirstOrDefault(theme => theme.Id == id) ?? All[0];
}
