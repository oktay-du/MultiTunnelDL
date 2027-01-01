internal static class DesktopContrast
{
    private static double Linear(byte component)
    {
        double v = component / 255d;
        return v <= .04045 ? v / 12.92 : Math.Pow((v+.055)/1.055,2.4);
    }

    private static double Luma(Color c) => .2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);

    internal static double Ratio(Color left, Color right)
    {
        double a=Luma(left), b=Luma(right);
        return (Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
    }

    internal static Color Readable(Color ink, Color background, double minimum=4.5)
    {
        if (Ratio(ink,background)>=minimum) return ink;
        var strongest=Luma(background)>.179 ? Color.Black : Color.White;
        // Keep the original hue as close as possible while meeting the selected contrast.
        for(int i=1;i<16;i++)
        {
            Color candidate=DesktopAppearance.Blend(ink,strongest,i/16f);
            if (Ratio(candidate,background)>=minimum)return candidate;
        }
        return strongest;
    }
}
