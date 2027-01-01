using MultiTunnelDL.Core;
using System.Diagnostics;
using System.Security.Principal;

internal static class Program
{
    internal static void RestartElevated(bool startup = false, string? downloadUri = null, string? shellInput = null)
    {
        if (IsAdministrator())
            throw new InvalidOperationException(I18n.Get("MultiTunnelDL already runs as an administrator.", "6e6d5cc14826"));
        var info = new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" };
        if(LocalUsers.SelectedId is {} selected)
        {
            info.ArgumentList.Add("--local-user");
            info.ArgumentList.Add(selected);
        }
        info.ArgumentList.Add("--wait-for-instance");
        if (startup) info.ArgumentList.Add("--startup");
        if (downloadUri is not null)
        {
            info.ArgumentList.Add("--uri");
            info.ArgumentList.Add(downloadUri);
        }
        if (shellInput is not null)
        {
            info.ArgumentList.Add("--open");
            info.ArgumentList.Add(shellInput);
        }
        using var process = Process.Start(info) ?? throw new IOException(I18n.Get("Administrator startup could not be opened.", "f4ddc2bb6a08"));
        Application.Exit();
    }

    [STAThread]
    private static void Main(string[] args)
    {
        // Do not open a picker, prompt for elevation, read credentials, or start
        // services from an automatic activation while Boss Mode is pending.
        if(DesktopStartupPause.Suppress(args))return;
        ApplicationConfiguration.Initialize();
        try
        {
            bool explicitUser=args.FirstOrDefault()=="--local-user";
            args=LocalUsers.SelectFromArguments(args,interactive:true);
            if(!explicitUser && !args.Contains("--startup") && !args.Contains("--wait-for-instance") && LocalUsers.List().Length>1)
            {
                using var picker=new LocalUsersWindow(true);
                if(picker.ShowDialog()!=DialogResult.OK || picker.Choice is not {} chosen)return;
                LocalUsers.Select(chosen.Id);
            }
            if(LocalUsers.Locked)
            {
                if(args.Contains("--startup") || args.Contains("--open") || args.Contains("--uri"))
                    throw new UnauthorizedAccessException(I18n.Get("Open password profiles only directly in the desktop. Add file or link afterwards in the app.", "009afc2f33b8"));
                using var prompt=new LocalPasswordWindow(null);
                if(prompt.ShowDialog()!=DialogResult.OK || LocalUsers.Locked)return;
            }
            var downloadUri = args switch { ["--uri", var raw] => raw, ["--wait-for-instance", "--uri", var restarted] => restarted, _ => null };
            var shellInput = args switch { ["--open", var raw] => raw, ["--wait-for-instance", "--open", var restarted] => restarted, _ => null };
            if (args.Contains("--uri") && downloadUri is null) throw new FormatException("Invalid multitunnelDL protocol call.");
            if (args.Contains("--open") && shellInput is null) throw new FormatException("Invalid file transfer.");
            if (downloadUri is not null || shellInput is not null)
            {
                if (downloadUri is not null) _ = Engine.ParseDownloadUri(downloadUri);
                else _ = Engine.ParseShellInput(shellInput!);
                using var existing = Storage.TryOwn();
                if (existing is null)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    var reply = Commands.Send(downloadUri is not null ? ["stage-download-uri", downloadUri] : ["stage-shell-input", shellInput!],
                        timeout.Token).GetAwaiter().GetResult();
                    if (!reply.Ok) throw new IOException(reply.Error ?? I18n.Get("The open downloader could not take over the link.", "af526473bf03"));
                    return;
                }
            }
            if (DesktopPlatform.NativeWindows && !IsAdministrator() && (args.Contains("--admin") || Storage.Read().Settings.StartAsAdministrator))
            {
                RestartElevated(args.Contains("--startup"), downloadUri, shellInput);
                return;
            }
            using var ownership = TakeOwnership(args.Contains("--wait-for-instance"));
            if(DesktopStartupPause.Suppress(args))return;
            if (ownership is null)
            {
                MessageBox.Show(I18n.Get("MultiTunnelDL or a CLI run is already active.", "dfe28c636f07"), "MultiTunnelDL",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            LocalUsers.InitializeStandard();
            var sessionPolicy=LocalSessionPolicy.Read();
            DesktopAppearance.Load();
            var engine = new Engine(downloadUri is null && shellInput is null)
                { AcceptBrowserIntake = LocalUsers.Standard, MonitorAutomaticHostVpn = DesktopPlatform.NativeWindows && IsAdministrator() };
            try { if(LocalUsers.Standard)engine.ImportBundledTunnels(Path.Combine(AppContext.BaseDirectory, "tunnel-bootstrap.json")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { Debug.WriteLine(error.Message); }
            if (downloadUri is not null) engine.StageDownloadUri(downloadUri);
            if (shellInput is not null) engine.StageShellInput(shellInput);
            engine.InitializeTorRuntime();
            engine.StartAppGateways(args.Contains("--startup"));
            using var stop = new CancellationTokenSource();
            var server = LocalUsers.PasswordProfile?Task.CompletedTask:Task.Run(() => Commands.Listen(engine, stop.Token));
            try
            {
                using var main=new MainWindow(engine);
                using var guard=new LocalSessionGuard(main,sessionPolicy);
                main.Shown+=(_,_)=>{
                    if(!main.Visible || LocalSessionGuard.Covered)return;
                    try{
                        if(DesktopStartupPause.ResumeAfterOpen(args))main.AutostartResumed();
                    }
                    catch(Exception error) when(error is not OutOfMemoryException){
                        MessageBox.Show(main,I18n.Get("The autostart pause could not be canceled. It remains stored.", "157f563d4ae4"),
                            "Boss Mode",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                    }
                };
                Application.Run(main);
            }
            finally
            {
                stop.Cancel();
                Task.WhenAll(server, engine.DisposeAsync().AsTask()).GetAwaiter().GetResult();
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "MultiTunnelDL", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally { LocalUsers.EndSession(); }
    }

    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static FileStream? TakeOwnership(bool wait)
    {
        var deadline = Stopwatch.StartNew();
        do
        {
            var handle = Storage.TryOwn();
            if (handle is not null || !wait) return handle;
            Thread.Sleep(100);
        } while (deadline.Elapsed < TimeSpan.FromSeconds(10));
        return null;
    }
}
