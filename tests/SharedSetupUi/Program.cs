using System.Reflection;
using MultiTunnelDL.Core;

internal static class CheckSettings
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            static T Required<T>(T? value) where T : class =>
                value ?? throw new InvalidOperationException("Missing UI fixture dependency");
            void Guard(string name) => Required(typeof(OfflineTestGuard).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)).Invoke(null,null);
            Guard("Seal");
            var dir = Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA");
            if (dir == null || dir != Storage.Root || Directory.EnumerateFileSystemEntries(dir).Any())
                throw new Exception("Fresh fixture required");
            const BindingFlags flags = BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            var engine = (Engine)Required(typeof(Engine).GetConstructor(flags,null,[typeof(State)],null)).Invoke([new State()]);
            var type = Required(Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory,"MultiTunnelDL.dll")).GetType("MainWindow",true));
            using var form = (Form)Required(Activator.CreateInstance(type,flags,null,[engine],null));
            using var panel = new FlowLayoutPanel { FlowDirection=FlowDirection.TopDown, Width=710, Height=1300 };
            Required(type.GetMethod("AddAiSettings",flags)).Invoke(form,[panel]);
            panel.Visible = false;
            panel.Visible = true;
            panel.PerformLayout();
            var label = panel.Controls.OfType<Label>().Single(a => a.Name == "sharedSetupV3Status");
            if (!label.Text.StartsWith("SharedSetup v3") || !label.Text.Contains(args[0]) ||
                label.Text.Contains("C:") || label.Width <= 0 || label.Width > 645 || label.Height <= 0)
                throw new Exception("Incorrect or hidden policy label");
            if (UiText.IsArabic && form.RightToLeft != RightToLeft.Yes) throw new Exception("Missing RTL");
            Guard("Verify");
            Console.WriteLine($"PASS WinForms {UiText.Language} {LocalAiBridge.SharedSetupV3Status.Approval} {label.Width}x{label.Height}");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().ToString());
            return 1;
        }
    }
}
