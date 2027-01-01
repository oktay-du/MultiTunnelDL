// Standalone Windows Sandbox check. Compile against Core and WindowsDesktop;
// run beside MultiTunnelDL.dll with a fresh, empty MULTITUNNELDL_DATA folder.
// Exercise WinForms mouse dispatch. Calling item.PerformClick() skips WM_MOUSEUP.
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MultiTunnelDL.Core;

internal static class DeliveryMenuOffline
{
    private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    private delegate bool Visit(IntPtr handle, IntPtr state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, Visit visit, IntPtr state);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr handle, uint message, IntPtr buttons, IntPtr point);

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    private static ContextMenuStrip Open(Button button)
    {
        button.PerformClick();
        Application.DoEvents();
        ContextMenuStrip found = null;
        EnumThreadWindows(GetCurrentThreadId(), (handle, _) =>
        {
            if (Control.FromHandle(handle) is ContextMenuStrip menu && menu.Visible && menu.SourceControl == button)
                found = menu;
            return true;
        }, IntPtr.Zero);
        return found ?? throw new InvalidOperationException("Menu not open: " + button.Text);
    }

    private static Exception failure;
    private static void Close(ContextMenuStrip menu, int index)
    {
        if (index < 0) menu.Close(ToolStripDropDownCloseReason.Keyboard);
        else
        {
            var bounds = menu.Items[index].Bounds;
            IntPtr point = (IntPtr)((bounds.Top + bounds.Height / 2) << 16 | (bounds.Left + bounds.Width / 2));
            var handle = menu.Handle;
            SendMessageW(handle, 0x200, 0, point);
            SendMessageW(handle, 0x201, 1, point);
            SendMessageW(handle, 0x202, 0, point);
        }
        Application.DoEvents();
        if (failure != null) throw new Exception("WinForms mouse dispatch failed", failure);
        Check(menu.IsDisposed, "Menu still alive after the next message loop turn");
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            void Guard(string method) => typeof(OfflineTestGuard).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            Guard("Seal");
            var root = Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA");
            Check(root != null && root == Storage.Root && !System.IO.Directory.EnumerateFileSystemEntries(root).Any(), "Fresh fixture required");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => failure ??= e.Exception;
            var engine = (Engine)typeof(Engine).GetConstructor(Instance, null, new[] { typeof(State) }, null).Invoke(new object[] { new State() });
            var type = Assembly.LoadFrom("MultiTunnelDL.dll").GetType("DeliveryWindow", true);
            using var window = (Form)Activator.CreateInstance(type, Instance, null, new object[] { engine }, null);
            T Field<T>(string name) => (T)type.GetField(name, Instance).GetValue(window);
            window.Show();
            Application.DoEvents();
            var chat = Field<Button>("sendTargets");
            var files = Field<Button>("fileTargets");
            var tab = window.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<TabControl>().Single();
            var only = Open(chat);
            Check(only.Items.Count == 1, "Expected only the all-targets entry");
            Close(only, 0);
            Console.WriteLine("PASS empty chat selection");
            foreach (var name in new[] { "One", "Two" })
                engine.SaveDeliveryTarget(new RelayTarget("", name, "IRC", "192.0.2.1:6667", "#fixture" + name, "test", "", "", "", true, false, true));
            type.GetMethod("RefreshViews", Instance).Invoke(window, null);
            for (int round = 0; round < 3; ++round)
            {
                foreach (bool file in new[] { false, true })
                {
                    tab.SelectedIndex = file ? 1 : 0;
                    Application.DoEvents();
                    var button = file ? files : chat;
                    var field = file ? "sessionFiles" : "sessionChat";
                    var first = Open(button);
                    Check(first.Items.Count == 3 && ((ToolStripMenuItem)first.Items[1]).Checked, "Expected two selected targets");
                    Close(first, 1);
                    Check(Field<string[]>(field) is { Length: 1 }, "Single deselection");
                    var next = Open(button);
                    Check(!((ToolStripMenuItem)next.Items[1]).Checked && ((ToolStripMenuItem)next.Items[2]).Checked, "Retained checkmarks");
                    Close(next, -1);
                    Check(Field<string[]>(field) is { Length: 1 }, "Cancel changed selection");
                    if (file) Check(Field<string[]>("sessionChat") is { Length: 1 }, "File selection changed chat");
                }
                Close(Open(files), 0);
                Check(Field<string[]>("sessionFiles") == null && Field<string[]>("sessionChat") != null, "Independent file reset");
                tab.SelectedIndex = 0;
                Close(Open(chat), 0);
                Check(Field<string[]>("sessionChat") == null, "Chat reset");
            }
            window.Close();
            Application.DoEvents();
            Check(failure == null && !engine.DeliveryRunning() && engine.DeliveryMessages().Length == 0, "Unexpected UI or delivery activity");
            Guard("Verify");
            Console.WriteLine("PASS chat and file targets, 3 rounds, 19 menu cycles total, no delivery");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
