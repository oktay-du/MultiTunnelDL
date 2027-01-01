using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using MultiTunnelDL.Core;

internal sealed record DesktopAppearance(string Style = "matrix", string Color = "purple", bool DownloadNotifications = false)
{
    public int DialogScale { get; init; } = 100;
    public int SubtitleScale { get; init; } = 125;
    public bool StrongContrast { get; init; }
    public bool StrongFocus { get; init; }
    public bool MatrixEffect { get; init; } = true;
    public bool ReduceMotion { get; init; }
    public bool Controller { get; init; }
    public VideoTone? VideoColors {get;init;}
    public bool RtxDeband {get;init;}
    public int RtxDenoise {get;init;}=1;
    public int RtxSrModel {get;init;}
    public int RtxNrModel {get;init;}
    public bool RtxFgLite {get;init;}
    public int RtxStride {get;init;}
    public int RtxOutput {get;init;}
    public int RtxProfile {get;init;}
    public bool WandDetectHz {get;init;}=true;
    public int WandMonitorHz {get;init;}=60;
    public bool WandMatchHz {get;init;}=true;
    public bool WandHeadroom {get;init;}=true;
    public bool WandPacing {get;init;}=true;
    public bool WandCutGuard {get;init;}=true;
    public bool WandReduce {get;init;}=true;
    public bool WandBeyondHz {get;init;}
    public int WandTarget {get;init;}
    public bool SkipGpuSetup {get;init;}
    public bool WandSync {get;init;}=true;
    public int RtxBudget {get;init;}=75;
    public int NrQuality {get;init;}
    public bool DlssQuality {get;init;}=true;
    public bool PredictMotion {get;init;}=true;
    public string PlaybackAdapter {get;init;} = "";
    public bool TouchTargets { get; init; }
    internal int TextPercent => DialogScale is 125 or 150 or 200 ? DialogScale : 100;
    internal int CaptionPercent => SubtitleScale is 100 or 125 or 150 or 200 ? SubtitleScale : 125;
    internal bool Contrast => StrongContrast || SystemInformation.HighContrast;
    public bool NotifyFinished { get; init; } = true;
    public bool NotifyFailed { get; init; } = true;
    public bool NotifyConflict { get; init; }
    public bool NotifyFileNames { get; init; }
    private static readonly string FilePath = Path.Combine(Storage.Root, "desktop-appearance.json");
    internal static DesktopAppearance Current { get; private set; } = new();
    internal bool Neon => Style == "neon";
    internal DesktopTheme Theme => DesktopTheme.Resolve(Style);
    internal bool CustomAccent => Style is "neon" or "windows";
    internal Color Canvas => Contrast ? SystemColors.Window : Rgb(Theme.Canvas);
    internal Color Surface => Contrast ? SystemColors.Window : Rgb(Theme.Surface);
    internal Color Raised => Contrast ? SystemColors.Control : Rgb(Theme.Raised);
    internal Color Border => Contrast ? SystemColors.WindowText : Rgb(Theme.Border);
    internal Color Text => Contrast ? SystemColors.WindowText : Rgb(Theme.Text);
    internal Color Muted => Contrast ? Text : DesktopContrast.Readable(Rgb(Theme.Muted),Surface);
    internal Color Accent => Contrast ? DesktopContrast.Readable(SystemColors.HotTrack,Canvas,7) : Rgb(!CustomAccent ? Theme.Accent : Color switch
    {
        "blue" => 0x7ac8ff, "green" => 0x84f2bb, _ => 0xbda6ff
    });
    internal Color Selected => Contrast ? SystemColors.Control : Theme.SelectionFill is int fill ? Rgb(fill) : Blend(Surface, Accent, Neon ? .23f : .16f);
    internal Color AlternateRow => Contrast ? Surface : Theme.AlternateRow is int row ? Rgb(row) : Raised;
    internal Color OnPrimary => Contrast ? SystemColors.HighlightText : Theme.Light ? System.Drawing.Color.White : Canvas;
    internal Color Error => Rgb(Theme.Light ? 0x8e2228 : 0xff9e99);
    internal Color Warning => Rgb(Theme.Light ? 0x794400 : 0xefc38b);
    private static Color Rgb(int rgb) => System.Drawing.Color.FromArgb(unchecked((int)0xff000000) | rgb);

    internal static void Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<DesktopAppearance>(File.ReadAllText(FilePath), Storage.Json) is { } saved &&
                DesktopTheme.All.Any(theme => theme.Id == saved.Style) && saved.Color is "purple" or "blue" or "green") Current = saved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Debug.WriteLine(error.Message);
        }
    }

    internal static void Save(DesktopAppearance appearance)
    {
        var staging = FilePath + ".tmp";
        File.WriteAllText(staging, JsonSerializer.Serialize(appearance, Storage.Json));
        File.Move(staging, FilePath, overwrite: true);
        Current = appearance;
    }

    internal static Color Blend(Color from, Color to, float weight) => System.Drawing.Color.FromArgb(
        (int)(from.R + (to.R - from.R) * weight),
        (int)(from.G + (to.G - from.G) * weight),
        (int)(from.B + (to.B - from.B) * weight));

    internal static void ApplyCaption(Form form)
    {
        if (!form.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        int enabled = Current.Contrast || Current.Theme.Light ? 0 : 1;
        DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

internal sealed class AccentButton : Button
{
    private static readonly Font IconFont = new("Segoe MDL2 Assets", 13);
    private bool hovered;
    private bool pressed;
    private string? glyph;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IconOnly { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Primary { get; init; }
    private bool selectedPage;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool SelectedPage
    {
        get=>selectedPage;
        set{if(selectedPage==value)return;selectedPage=value;Invalidate();}
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string? Glyph
    {
        get => glyph;
        set { if (glyph != value) { glyph = value; Invalidate(); } }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var theme = DesktopAppearance.Current;
        var active = Enabled && (hovered || Focused);
        var fill = Primary && Enabled ? DesktopAppearance.Blend(theme.Surface, theme.Accent,
            theme.Theme.Light ? active ? .96f : .88f : active ? .88f : .72f) : BackColor;
        if (active && !Primary) fill = DesktopAppearance.Blend(fill, theme.Accent, pressed ? .27f : .14f);
        var border = active ? theme.Accent : Primary && Enabled ? fill : theme.Border;
        var text = !Enabled ? DesktopAppearance.Blend(theme.Muted, fill, .35f)
            : Primary ? theme.OnPrimary : active && theme.Neon ? theme.Accent : ForeColor;
        if (theme.Contrast)
        {
            fill = Enabled && (Primary || active) ? SystemColors.Highlight : SystemColors.Window;
            text = !Enabled ? SystemColors.GrayText : Primary || active ? SystemColors.HighlightText : SystemColors.WindowText;
            border = SystemColors.WindowText;
        }
        if (Enabled) text = DesktopContrast.Readable(text,fill);
        border = DesktopContrast.Readable(border,Parent?.BackColor ?? theme.Canvas,3);
        var bounds = Rectangle.Inflate(ClientRectangle, -4, -4);
        if (bounds.Width < 8 || bounds.Height < 8) return;
        e.Graphics.Clear(Parent?.BackColor ?? theme.Canvas);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = Round(bounds, Math.Min(theme.Theme.ButtonDiameter, Math.Min(bounds.Width, bounds.Height)));
        bool nav=Name.StartsWith("navigationItem",StringComparison.Ordinal);
        if (!nav && active && theme.Neon && !theme.Contrast && !theme.ReduceMotion)
        {
            for (int width = 6; width >= 2; width -= 2)
            {
                using var glow = new Pen(System.Drawing.Color.FromArgb(13 + (6 - width) * 7, theme.Accent), width);
                e.Graphics.DrawPath(glow, shape);
            }
        }
        using Brush brush = theme.Theme.Classic && !theme.Contrast &&
            DesktopContrast.Ratio(text,DesktopAppearance.Blend(fill,theme.Surface,.15f))>=4.5
            ? new LinearGradientBrush(bounds, DesktopAppearance.Blend(fill, theme.Surface, .15f), fill, 90f)
            : new SolidBrush(fill);
        using var outline = new Pen(border);
        e.Graphics.FillPath(brush, shape);
        if(!nav || theme.Contrast || Focused)e.Graphics.DrawPath(outline, shape);
        if(selectedPage)
        {
            using var stripe=new SolidBrush(DesktopContrast.Readable(theme.Accent,fill,3));
            e.Graphics.FillRectangle(stripe,bounds.Left+2,bounds.Top+4,3,Math.Max(2,bounds.Height-8));
        }
        var content = Rectangle.Inflate(bounds, -9, 0);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        if (glyph is not null)
        {
            var icon = IconOnly ? bounds : new Rectangle(content.X, bounds.Y, 23, bounds.Height);
            if(!DesktopIcons.Draw(e.Graphics,glyph,icon,text))TextRenderer.DrawText(e.Graphics, glyph, IconFont, icon, text, flags | TextFormatFlags.HorizontalCenter);
            content.X += 29;
            content.Width = Math.Max(0, content.Width - 29);
        }
        string label=Text.Length>1 && Text[0]=='&' && char.IsLetter(Text[1])?Text[1..]:Text;
        if(!IconOnly && label.EndsWith('▾')){
            label=label.TrimEnd('▾',' ');
            DesktopIcons.Draw(e.Graphics,"down",new Rectangle(content.Right-13,content.Top,14,content.Height),text);
            content.Width-=16;
        }
        if (!IconOnly && content.Width > 0)
            TextRenderer.DrawText(e.Graphics, label, Font, content, text, flags |
                (TextAlign == ContentAlignment.MiddleLeft || glyph is not null ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter));
        if (Focused && (theme.StrongFocus || theme.Contrast))
        {
            using var ring = new Pen(DesktopContrast.Readable(text,fill,3),2);
            e.Graphics.DrawRectangle(ring,Rectangle.Inflate(bounds,-3,-3));
        }
        else if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -3, -3), text, fill);
    }

    private static GraphicsPath Round(Rectangle bounds, int diameter)
    {
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
