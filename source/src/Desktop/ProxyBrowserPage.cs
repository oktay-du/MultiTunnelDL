using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using MultiTunnelDL.Core;

internal sealed class ProxyBrowserPage : UserControl
{
    private readonly Engine engine;
    private readonly TextBox address = MainWindow.Editor("");
    private readonly ComboBox routes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 225,
        DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = "Browser-Tunnel" };
    private readonly Panel canvas = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(22, 27, 37) };
    private readonly Label status = MainWindow.MakeLabel("", Color.Silver);
    private readonly Button go = MainWindow.Button(I18n.Get("Open", "bc385a30b537"), true);
    private readonly ComboBox modeSelector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 172,
        DisplayMember = nameof(BrowserMode.Label), AccessibleName = "Browsermodus" };
    private readonly ComboBox products = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 176,
        AccessibleName = "Browserpaket" };
    private readonly Button download = MainWindow.Button("Download");
    private readonly Button update = MainWindow.Button(I18n.Get("Search for an update", "0c50f20b897d"));
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60000 };
    private readonly CancellationTokenSource lifetime = new();
    private DateTimeOffset nextUpdate;
    private int lastUpdateInterval;
    private readonly Dictionary<string, string> availableVersions = new(StringComparer.Ordinal);
    private sealed record BrowserMode(string Id, string Label, bool Persistent, bool Tor);
    private BrowserMode mode = new("persistent", I18n.Get("Permanent", "361a56ae2c1a"), true, false);
    private BrowserInstallation? installation;
    private string ModePath => Path.Combine(engine.BrowserDataPath, mode.Id);
    private string ProfilePath => Path.Combine(ModePath, Engine.BrowserProfileFolder(installation));
    private bool IsLibreWolf => installation?.Product == Engine.LibreWolfPackage;
    private Process? browser;
    private IAsyncDisposable? relay;
    private int proxyPort;
    private IntPtr hostedWindow;
    private uint oldStyle;
    private string? executable;
    private string? boundRoute;
    private MovieRoute? movieSession;
    private bool busy;

    public ProxyBrowserPage(Engine engine)
    {
        this.engine = engine;
        address.PlaceholderText = I18n.Get("Web address or .onion", "b0a898001d64");
        address.AccessibleName = I18n.Get("Web address", "88eb6aaf599a");
        address.Dock = DockStyle.Fill;
        var location = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new(0) };
        location.ColumnStyles.Add(new(SizeType.Percent, 100));
        location.ColumnStyles.Add(new(SizeType.AutoSize));
        location.Controls.Add(address, 0, 0);
        location.Controls.Add(go, 1, 0);
        var actions = MainWindow.Toolbar();
        actions.AutoSize = true;
        actions.WrapContents = true;
        modeSelector.Items.AddRange([mode, new BrowserMode("temporary", I18n.Get("Temporary", "c07c135ba936"), false, false),
            new BrowserMode("tor", I18n.Get("Tor · permanently", "2c39a65afa20"), true, true), new BrowserMode("tor-temporary", I18n.Get("Tor · Temporary", "e73a907750fb"), false, true)]);
        modeSelector.SelectedIndex = 0;
        products.Items.AddRange([Engine.ChromiumPackage, Engine.BravePackage, Engine.LibreWolfPackage]);
        products.SelectedIndex = 0;
        var clear = MainWindow.Button(I18n.Get("History and Cookies …", "ec033cb5a7d1"));
        var reset = MainWindow.Button(I18n.Get("Resetting the browser …", "49763d563707"));
        var stop = MainWindow.Button(I18n.Get("Closing the browser", "ca28fba63cd6"));
        var shortcuts = MainWindow.Button("Schnelllinks ▾");
        var shortcutMenu = BrowserShortcuts.Create(OpenWebsite);
        shortcuts.Click += (_, _) => shortcutMenu.Show(shortcuts, new Point(0, shortcuts.Height));
        Disposed += (_, _) => shortcutMenu.Dispose();
        actions.Controls.AddRange([modeSelector, products, routes, download, update, clear, reset, stop]);
        location.ColumnCount = 3;
        location.ColumnStyles.Add(new(SizeType.AutoSize));
        location.Controls.Add(shortcuts, 2, 0);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new(0) };
        layout.RowStyles.Add(new(SizeType.Absolute, 42));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 28));
        layout.Controls.Add(location);
        layout.Controls.Add(actions);
        layout.Controls.Add(canvas);
        layout.Controls.Add(status);
        Controls.Add(layout);
        LoadMode();
        routes.DropDown += (_, _) => RefreshRoutes();
        routes.SelectionChangeCommitted += async (_, _) =>
        {
            if (boundRoute is null || (routes.SelectedItem as RouteServiceChoice)?.Id == boundRoute) return;
            await Run(async () =>
            {
                await StopBrowser();
                status.Text = I18n.Get("Opening starts a new browser session.", "d264b0d4bd3a");
            });
        };
        VisibleChanged += (_, _) => { if (Visible) RefreshRoutes(); };
        canvas.SizeChanged += (_, _) => ResizeBrowser();
        go.Click += async (_, _) => await Run(async () =>
        {
            var target = address.Text.Trim();
            if (target.Length == 0) target = "about:blank";
            else
            {
                if (!target.Contains("://", StringComparison.Ordinal)) target = "https://" + target;
                target = Engine.WebUrl(target).AbsoluteUri;
            }
            await Navigate(target);
        });
        address.KeyDown += (_, key) =>
        {
            if (key.KeyCode != Keys.Enter) return;
            key.SuppressKeyPress = true;
            go.PerformClick();
        };
        clear.Click += async (_, _) => await Run(() => Navigate(IsLibreWolf ? "about:preferences#privacy" :
            installation?.Product == Engine.BravePackage ? "brave://settings/clearBrowserData" : "chrome://settings/clearBrowserData"));
        stop.Click += async (_, _) => await Run(StopBrowser);
        update.Click += async (_, _) => await Run(() => Install(selectedUpdate: true));
        download.Click += async (_, _) => await Run(() => Install(selectedUpdate: false));
        modeSelector.SelectionChangeCommitted += async (_, _) => await Run(async () =>
        {
            await StopBrowser();
            mode = (BrowserMode)modeSelector.SelectedItem!;
            LoadMode();
        });
        updateTimer.Tick += async (_, _) =>
        {
            var interval = engine.BrowserUpdateMinutes();
            if (interval != lastUpdateInterval)
            {
                nextUpdate = DateTimeOffset.UtcNow;
                lastUpdateInterval = interval;
            }
            if (interval == 0 || DateTimeOffset.UtcNow < nextUpdate || busy) return;
            nextUpdate = DateTimeOffset.UtcNow.AddMinutes(interval);
            var installedProducts = new[] { "persistent", "tor" }.Select(engine.ReadBrowserInstallation).OfType<BrowserInstallation>()
                .Select(item => item.Product).Distinct().ToArray();
            if (installedProducts.Length == 0) return;
            await Run(async () =>
            {
                foreach (var product in installedProducts)
                {
                    var latest = await engine.LatestBrowserPackage(product, lifetime.Token);
                    availableVersions[product] = latest.Version;
                }
                ShowUpdateState();
            });
        };
        updateTimer.Start();
        Disposed += (_, _) => { updateTimer.Dispose(); lifetime.Cancel(); lifetime.Dispose(); };
        reset.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Delete the browser profile with history, cookies, extensions, passwords and settings?",
                "Resetting the browser", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await Run(async () =>
            {
                await StopBrowser();
                engine.DeleteBrowserModeData(ModePath, recycle: true);
                LoadMode();
                status.Text = I18n.Get("Browser profile has been reset. Select a browser package.", "53e25404f5eb");
            });
        };
    }

    internal Task OpenMovie(MovieRoute movie,string url)
    {
        string routeId=movie.Id;
        if(busy)throw new IOException(I18n.Get("The proxy browser is busy. Please reopen after the action is running.", "cba93e476e05"));
        return Run(async ()=>{
            if(LocalSessionGuard.Covered)return;
            if(mode.Tor)throw new IOException(I18n.Get("In the proxy browser, first select a browser without Tor mode.", "fb2d6e92b3e9"));
            var target=Engine.WebUrl(url);
            if(target.Scheme!="https" || !target.IsDefaultPort || target.UserInfo!="")
                throw new IOException(I18n.Get("Invalid film page.", "b6da3b08f356"));
            if(browser is {HasExited:false} && (boundRoute!=routeId || movieSession?.Country!=movie.Country))
            {
                if(MessageBox.Show(this,"For the selected tunnel, the current browser session must be closed.",
                    "Free Movies",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            }
            RefreshRoutes();
            int index=routes.Items.Cast<RouteServiceChoice>().ToList().FindIndex(x=>x.Id==routeId);
            if(index<0 || !engine.CanOpenMovie(routeId,movie.Country) || routeId=="direct" || LocalSessionGuard.Covered)
                throw new IOException(I18n.Get("The selected tunnel is not available. The movie page has not been opened.", "1f06ab1eebb7"));
            routes.SelectedIndex=index;
            address.Text=target.AbsoluteUri;
            await Navigate(target.AbsoluteUri,movie);
        });
    }

    public Task OpenWebsite(string url)
    {
        address.Text = url;
        address.Focus();
        RefreshRoutes();
        if (busy)
        {
            status.Text = I18n.Get("Address taken. Click Open after the action is running.", "388579952119");
            return Task.CompletedTask;
        }
        return Run(() => Navigate(Engine.WebUrl(url).AbsoluteUri));
    }

    private void RefreshRoutes()
    {
        var selected = (routes.SelectedItem as RouteServiceChoice)?.Id;
        var available = engine.ProxyBrowserRoutes().Where(route =>
            route.Id.StartsWith("tor-managed-", StringComparison.Ordinal) == mode.Tor).ToArray();
        if (routes.Items.Cast<RouteServiceChoice>().SequenceEqual(available)) return;
        routes.Items.Clear();
        routes.Items.AddRange(available);
        routes.SelectedIndex = Array.FindIndex(available, choice => choice.Id == selected);
    }

    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        modeSelector.Enabled = go.Enabled = download.Enabled = update.Enabled = false;
        try { await action(); }
        catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                modeSelector.Enabled = go.Enabled = download.Enabled = true;
                update.Enabled = mode.Persistent && installation is not null;
            }
        }
    }

    private async Task Navigate(string target,MovieRoute? movie=null)
    {
        if (routes.SelectedItem is not RouteServiceChoice route) throw new IOException(I18n.Get("First select an active tunnel in the dropdown.", "9505c38f858e"));
        if (executable is null || !File.Exists(executable)) throw new IOException("First select a browser package and click Download.");
        if(movie!=null && (route.Id!=movie.Id || !engine.CanOpenMovie(movie.Id,movie.Country)))
            throw new IOException(I18n.Get("Modified movie tunnel. Select provider again.", "1677baec7665"));
        if (browser is { HasExited: false } && boundRoute == route.Id && (movie==null || movieSession?.Country==movie.Country))
        {
            using var navigation = Process.Start(Arguments(target));
            return;
        }
        await StopBrowser();
        var session = movie==null?await engine.StartBrowserRelay(route.Id, InstallByeDpiFilter):engine.StartMovieRelay(movie);
        if (IsDisposed || Disposing)
        {
            await session.Relay.DisposeAsync();
            return;
        }
        (relay, proxyPort) = session;
        boundRoute = route.Id;
        movieSession=movie;
        try
        {
            if (IsLibreWolf) ConfigureLibreWolf();
            browser = Process.Start(Arguments(target)) ?? throw new IOException(I18n.Get("Browser could not be started.", "6ee1baf007e9"));
        }
        catch { await StopBrowser(); throw; }
        status.Text = $"Browser-Tunnel · {route.Name}";
        for (int attempt = 0; attempt < 45 && !IsDisposed && !browser.HasExited; attempt++)
        {
            browser.Refresh();
            var window = browser.MainWindowHandle;
            if (window != IntPtr.Zero)
            {
                oldStyle = GetWindowLong(window, -16);
                SetWindowLong(window, -16, (oldStyle & ~0x80CC0000u) | 0x40000000u);
                Marshal.SetLastPInvokeError(0);
                if (SetParent(window, canvas.Handle) != IntPtr.Zero || Marshal.GetLastPInvokeError() == 0)
                {
                    hostedWindow = window;
                    ResizeBrowser();
                    return;
                }
                SetWindowLong(window, -16, oldStyle);
                break;
            }
            await Task.Delay(80);
        }
        if (browser.HasExited)
        {
            await StopBrowser();
            throw new IOException(I18n.Get("Check if the separate browser profile is already open.", "d002bae7602b"));
        }
        status.Text = $"{I18n.Get("Browser runs in its own window ·", "b29b60ad6fe2")} {route.Name}";
    }

    private ProcessStartInfo Arguments(string target)
    {
        var launch = new ProcessStartInfo(executable!) { UseShellExecute = false };
        if (IsLibreWolf)
        {
            launch.ArgumentList.Add("-profile");
            launch.ArgumentList.Add(ProfilePath);
            launch.ArgumentList.Add("-new-tab");
            launch.ArgumentList.Add(target);
            return launch;
        }
        foreach (var flag in new[] { $"--user-data-dir={ProfilePath}", $"--proxy-server=socks5://127.0.0.1:{proxyPort}",
            "--proxy-bypass-list=<-loopback>", "--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1",
            "--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
            "--disable-background-networking", "--disable-background-mode", "--no-first-run", "--no-default-browser-check", target })
            launch.ArgumentList.Add(flag);
        return launch;
    }

    private void ConfigureLibreWolf()
    {
        Directory.CreateDirectory(ProfilePath);
        var file = Path.Combine(ProfilePath, "user.js");
        const string start = "// MultiTunnelDL proxy settings";
        const string end = "// End MultiTunnelDL proxy settings";
        var existing = File.Exists(file) ? File.ReadAllText(file) : "";
        var preferences = Regex.Replace(existing, Regex.Escape(start) + "[\\s\\S]*?" + Regex.Escape(end) + @"\r?\n?",
            "", RegexOptions.CultureInvariant).TrimEnd();
        var managed = $$"""
            {{start}}
            user_pref("network.proxy.type", 1);
            user_pref("network.proxy.socks", "127.0.0.1");
            user_pref("network.proxy.socks_port", {{proxyPort}});
            user_pref("network.proxy.socks_version", 5);
            user_pref("network.proxy.socks_remote_dns", true);
            user_pref("network.proxy.no_proxies_on", "");
            user_pref("network.proxy.allow_hijacking_localhost", true);
            user_pref("network.proxy.failover_direct", false);
            user_pref("network.trr.mode", 5);
            user_pref("network.dns.disablePrefetch", true);
            user_pref("network.http.http3.enable", false);
            user_pref("media.peerconnection.enabled", false);
            {{end}}
            """;
        var pending = file + ".tmp";
        try
        {
            File.WriteAllText(pending, preferences + Environment.NewLine + managed + Environment.NewLine, Encoding.UTF8);
            File.Move(pending, file, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    internal async Task Shutdown()
    {
        updateTimer.Stop();
        lifetime.Cancel();
        while (busy) await Task.Delay(60);
        await StopBrowser();
    }

    private async Task InstallByeDpiFilter(string adapterId)
    {
        status.Text = I18n.Get("Windows Confirmation for ByeDPI protection", "95dc9a583d1b");
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "multitunneldl-cli.exe"))
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        info.ArgumentList.Add("host-vpn");
        info.ArgumentList.Add("protect-byedpi");
        info.ArgumentList.Add(adapterId);
        try
        {
            using var process = Process.Start(info) ?? throw new IOException(I18n.Get("ByeDPI protection could not be set up.", "803f3c031a31"));
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException(I18n.Get("Windows could not add the filter for ByeDPI.", "f5593a3273d3"));
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            throw new IOException(I18n.Get("Windows confirmation has been cancelled. ByeDPI is not available.", "da2fd033797c"), error);
        }
    }

    internal async Task StopBrowser()
    {
        var process = browser;
        browser = null;
        boundRoute = null;
        movieSession=null;
        if (hostedWindow != IntPtr.Zero)
        {
            SetParent(hostedWindow, IntPtr.Zero);
            SetWindowLong(hostedWindow, -16, oldStyle);
            hostedWindow = IntPtr.Zero;
        }
        if (process is not null)
        {
            using (process)
            {
                if (!process.HasExited)
                {
                    process.Refresh();
                    process.CloseMainWindow();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    try { await process.WaitForExitAsync(timeout.Token); }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited) process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync();
                    }
                }
            }
        }
        if (relay is not null) { await relay.DisposeAsync(); relay = null; }
        if (!mode.Persistent) engine.DeleteBrowserModeData(ProfilePath, recycle: false);
    }

    private void ResizeBrowser()
    {
        if (hostedWindow != IntPtr.Zero) MoveWindow(hostedWindow, 0, 0, canvas.ClientSize.Width, canvas.ClientSize.Height, true);
    }

    private void LoadMode()
    {
        installation = engine.ReadBrowserInstallation(mode.Id);
        executable = installation is not null && File.Exists(installation.Executable) ? installation.Executable : null;
        if (installation is not null) products.SelectedItem = installation.Product;
        else products.SelectedIndex = 0;
        products.Enabled = true;
        update.Enabled = mode.Persistent && installation is not null;
        ShowUpdateState();
        status.Text = executable is null ? I18n.Get("Select the browser and click on Download.", "7929f2a12401") :
            $"{installation!.Product} {installation.Version} · {mode.Label}";
        if (mode.Tor) status.Text += (" " + I18n.Get("· Managed gate needed", "689573b6042c"));
        RefreshRoutes();
    }

    private void ShowUpdateState() => update.Text = installation is { } item &&
        availableVersions.TryGetValue(item.Product, out var current) && current != item.Version ? "Update Available" : "Search for an update";

    private async Task Install(bool selectedUpdate)
    {
        var product = selectedUpdate ? installation?.Product : products.SelectedItem as string;
        if (product is null) throw new IOException(I18n.Get("Select a browser package.", "c04858456248"));
        status.Text = $"{product} {I18n.Get("· Current package is sought …", "49d579b024af")}";
        var package = await engine.LatestBrowserPackage(product, lifetime.Token);
        availableVersions[product] = package.Version;
        if (installation is { } current && current.Product == product && current.Version == package.Version &&
            File.Exists(current.Executable))
        {
            status.Text = $"{product} {package.Version} {I18n.Get("is up to date.", "ccb845cbac74")}";
            update.Text = I18n.Get("Search for an update", "0c50f20b897d");
            return;
        }
        status.Text = $"{product} {package.Version} {I18n.Get("· Install from cache or download …", "81ccca33ee2f")}";
        var binary = await engine.InstallBrowserPackage(package, lifetime.Token);
        await StopBrowser();
        engine.SaveBrowserInstallation(mode.Id, package, binary);
        LoadMode();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern uint GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern uint SetWindowLong(IntPtr window, int index, uint value);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
}
