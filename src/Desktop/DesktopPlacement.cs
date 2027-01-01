// Fit only MultiTunnelDL's resizable workspace and dialogs with a scrollable viewport.
// Leave Windows scaling, snapping, maximized bounds and the user's ordinary moves alone.
internal sealed class DesktopPlacement : NativeWindow
{
    private readonly Form form;
    private bool pending;
    private bool checkOnRestore;
    private Size minimum;
    private int baselineDpi;
    private string? monitor;

    // Always scale from the unmodified baseline. Scaling the last clamped minimum
    // would permanently shrink a dialog on the return from a smaller display.
    internal static Size LimitFor(Size initial,int fromDpi,int toDpi,Size work)
    {
        int Axis(int value,int max)
        {
            if(value<=0 || max<=0)return 0;
            if(fromDpi<=0 || toDpi<=0)return Math.Min(value,max);
            return (int)Math.Clamp(((long)value*toDpi+fromDpi/2)/fromDpi,1L,max);
        }
        return new(Axis(initial.Width,work.Width),Axis(initial.Height,work.Height));
    }

    internal static Rectangle Within(Rectangle proposed, Rectangle work)
    {
        if (work.Width <= 0 || work.Height <= 0 || proposed.Width <= 0 || proposed.Height <= 0)
            return proposed;
        int width = Math.Min(proposed.Width, work.Width);
        int height = Math.Min(proposed.Height, work.Height);
        return new(Math.Clamp(proposed.X, work.Left, work.Right - width),
                   Math.Clamp(proposed.Y, work.Top, work.Bottom - height), width, height);
    }

    internal static void Track(Form target) => _ = new DesktopPlacement(target);

    private DesktopPlacement(Form target)
    {
        form = target;
        form.HandleCreated += (_, _) => { if (Handle == IntPtr.Zero) AssignHandle(form.Handle); };
        form.HandleDestroyed += (_, _) => { if (Handle != IntPtr.Zero) ReleaseHandle(); pending = false; };
        if (form.IsHandleCreated) AssignHandle(form.Handle);
        form.Load += (_, _) =>
        {
            minimum = form.MinimumSize;
            baselineDpi = form.DeviceDpi;
            Fit();
        };
        form.Shown += (_, _) => Schedule();
        form.Resize += (_, _) =>
        {
            if (checkOnRestore && form.WindowState == FormWindowState.Normal) Schedule();
        };
    }

    protected override void WndProc(ref Message m)
    {
        // WM_DISPLAYCHANGE, WM_DPICHANGED and WM_SETTINGCHANGE(SPI_SETWORKAREA).
        bool changed = m.Msg is 0x007e or 0x02e0 || (m.Msg == 0x001a && m.WParam == 0x002f);
        base.WndProc(ref m);
        // WM_EXITSIZEMOVE also occurs when both displays have the same DPI.
        if (changed || (m.Msg==0x0232 && form.Visible && monitor!=Screen.FromRectangle(form.Bounds).DeviceName)) Schedule();
    }

    private void Schedule()
    {
        if (pending || !form.IsHandleCreated || form.Disposing || form.IsDisposed) return;
        pending = true;
        form.BeginInvoke(() =>
        {
            pending = false;
            if (!form.IsHandleCreated || form.IsDisposed || form.Disposing || !form.Visible) return;
            Fit();
            var focus = DesktopAccess.Descendants(form).FirstOrDefault(c => c.Focused);
            if (focus != null) DesktopAccess.Reveal(focus);
        });
    }

    private void Fit()
    {
        if (!form.TopLevel) return;
        checkOnRestore = form.WindowState != FormWindowState.Normal;
        if (checkOnRestore) return;
        var display = Screen.FromRectangle(form.Bounds);
        monitor=display.DeviceName;
        var work = display.WorkingArea;
        if (work.Width <= 0 || work.Height <= 0) return;
        var limit = LimitFor(minimum,baselineDpi,form.DeviceDpi,work.Size);
        if (form.MinimumSize != limit) form.MinimumSize = limit;
        var next = Within(form.Bounds, work);
        if (next != form.Bounds) form.Bounds = next;
    }
}
