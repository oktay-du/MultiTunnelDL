using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using MultiTunnelDL.Core;

internal static class WindowsFileAssociations
{
    private const string Name = "MultiTunnelDL";
    private const string Capabilities = @"Software\MultiTunnelDL\Capabilities";

    internal static void OpenSettings()
    {
        Register(Registry.CurrentUser, Application.ExecutablePath);
        NotifyShell(0x08000000, 0, 0, 0);
        using var process = Process.Start(new ProcessStartInfo(
            $"ms-settings:defaultapps?registeredAppUser={Name}") { UseShellExecute = true });
    }

    internal static void Register(RegistryKey root, string executable)
    {
        using var capabilities = root.CreateSubKey(Capabilities);
        capabilities.SetValue("ApplicationName", Name);
        capabilities.SetValue("ApplicationDescription", I18n.Get("Opens download metadata and magnetic links in MultiTunnelDL.", "366c8bbb0397"));
        capabilities.SetValue("ApplicationIcon", $"\"{executable}\",0");
        using var files = capabilities.CreateSubKey("FileAssociations");
        using var protocols = capabilities.CreateSubKey("URLAssociations");
        using var classes = root.CreateSubKey(@"Software\Classes");
        foreach (var extension in Engine.ShellFileTypes.Where(extension => extension.LastIndexOf('.') == 0))
        {
            var progId = $"MultiTunnelDL{extension}.1";
            RegisterHandler(progId, $"{extension} · MultiTunnelDL", false);
            files.SetValue(extension, progId);
            using var openWith = classes.CreateSubKey($@"{extension}\OpenWithProgids");
            openWith.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
        }
        RegisterHandler("MultiTunnelDL.Magnet.1", "Magnet-Link · MultiTunnelDL", true);
        protocols.SetValue("magnet", "MultiTunnelDL.Magnet.1");
        using var applications = root.CreateSubKey(@"Software\RegisteredApplications");
        applications.SetValue(Name, Capabilities);

        void RegisterHandler(string progId, string description, bool protocol)
        {
            using var handler = classes.CreateSubKey(progId);
            handler.SetValue("", description);
            if (protocol) handler.SetValue("URL Protocol", "");
            using var command = handler.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{executable}\" --open \"%1\"");
        }
    }

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    private static extern void NotifyShell(int eventId, uint flags, nint first, nint second);
}
