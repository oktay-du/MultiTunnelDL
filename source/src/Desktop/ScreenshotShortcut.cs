using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Never register a global hotkey. Windows and third-party capture tools get
// first refusal, including on keyboards which send only VK_SNAPSHOT key-up.
internal sealed class ScreenshotShortcut : IMessageFilter, IDisposable
{
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    private readonly System.Windows.Forms.Timer fallback = new() { Interval = 550 };
    private uint sequence;
    private IntPtr target;
    private long last;
    private bool down;

    internal ScreenshotShortcut()
    {
        fallback.Tick += (_, _) =>
        {
            fallback.Stop();
            down = false;
            if (sequence == 0 || sequence != GetClipboardSequenceNumber() || target != GetForegroundWindow()) return;
            if (Form.ActiveForm is { IsDisposed: false, Visible: true } window && window.Handle == target)
                Open(window);
        };
        Application.AddMessageFilter(this);
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (message.Msg is not (0x100 or 0x101) || LocalSessionGuard.Covered ||
            Form.ActiveForm is not { Visible: true, IsDisposed: false } window ||
            GetForegroundWindow() != window.Handle) return false;

        if (message.WParam == (int)Keys.F12 && message.Msg == 0x100 &&
            Control.ModifierKeys == (Keys.Control | Keys.Shift))
        {
            if ((message.LParam.ToInt64() & (1L << 30)) == 0) Open(window);
            return true;
        }
        if (message.WParam != (int)Keys.PrintScreen || Control.ModifierKeys != Keys.None) return false;
        if (message.Msg == 0x101 && down) { down = false; return false; }
        if (message.Msg == 0x100 && (message.LParam.ToInt64() & (1L << 30)) != 0) return false;
        if (fallback.Enabled || Environment.TickCount64 - last < 1200) return false;
        target = window.Handle;
        sequence = GetClipboardSequenceNumber();
        down = message.Msg == 0x100;
        fallback.Start();
        return false;
    }

    internal void Open(Form owner)
    {
        fallback.Stop();
        if (LocalSessionGuard.Covered || owner.IsDisposed) return;
        last = Environment.TickCount64;
        try
        {
            using var snip = Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            MessageBox.Show(owner, I18n.Get("The cut-out tool cannot be opened. Try Windows + Switch + S.", "c96efe546c80"),
                "Bildschirmausschnitt", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public void Dispose()
    {
        Application.RemoveMessageFilter(this);
        fallback.Dispose();
    }
}
