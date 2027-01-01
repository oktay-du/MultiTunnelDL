using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed partial class MainWindow : Form
{
    private static Color Background => DesktopAppearance.Current.Canvas;
    private static Color Surface => DesktopAppearance.Current.Surface;
    private static Color Border => DesktopAppearance.Current.Border;
    private static Color TextColor => DesktopAppearance.Current.Text;
    private static Color Muted => DesktopAppearance.Current.Muted;
    private static Color Accent => DesktopAppearance.Current.Accent;
    private static Color Selection => DesktopAppearance.Current.Selected;
    private readonly ToolTip actionTips = new() { ShowAlways = true };

    private readonly Engine engine;
    private Action? updateNavigation;
    private readonly Panel body = new() { Dock = DockStyle.Fill };
    private readonly Panel downloads = new() { Dock = DockStyle.Fill };
    private readonly Panel routes = new() { Dock = DockStyle.Fill };
    private readonly ListView jobs = CreateList((I18n.Get("File", "e9028a569297"), 208), (I18n.Get("Connection ▾", "9120ee6d66ff"), 178), ("Host", 113),
        (I18n.Get("IP active", "7028dc82bd11"), 62), ("IP 24 h", 61), (I18n.Get("Progress", "abfc3f29bb60"), 125), (I18n.Get("LimeWire share", "0792bc865d56"), 100), (I18n.Get("Category", "52f2a87a419c"), 125), ("Status", 180));
    private readonly ListView profiles = CreateList((I18n.Get("Profile", "e267d343821f"), 175), (I18n.Get("Protocol", "9c8cc5cff19d"), 95), ("Status", 116),
        (I18n.Get("Reply", "14f8a52d95b2"), 76), ("Download", 94), (I18n.Get("Source IP ▾", "7b5a089e4be3"), 135), (I18n.Get("Country", "b6baff9358dd"), 53), (I18n.Get("Usage", "1b4364056584"), 85),
        ("Torrent", 105), ("Tor", 89), ("HTTPS / NZB", 120), (I18n.Get("Source", "0378894a522e"), 150));
    private readonly Label summary = MakeLabel("", Muted);
    private readonly Label notice = MakeLabel("", Accent);
    private readonly Label downloadEmpty = MakeLabel(I18n.Get("Add links or drag a .torrent file here.", "24fad599a7c4"), Muted);
    private readonly Label profileEmpty = MakeLabel(I18n.Get("Drag several profile files here or open import.", "e6d12bd21c00"), Muted);
    private static readonly string[] TaskStates = ["All", "Downloading", "Waiting", "Paused", "Error", "Conflict", "Skipped"];
    private static readonly string[] TaskLabels = [I18n.Get("All", "3801a35c5182"), I18n.Get("Downloading", "9dd9e4204ba3"), I18n.Get("Waiting", "cff72948cf4c"), I18n.Get("Paused", "02a733f1648a"), I18n.Get("Error", "f6cc01cb7edb"), I18n.Get("Conflict", "a55bfc47cdfe"), I18n.Get("Skipped", "538eb08f1367")];
    private readonly Button[] taskFilters = TaskLabels.Select(label => Button(label)).ToArray();
    private readonly AccentButton backButton=Button(I18n.Get("Back", "548611ce58f7"));
    private readonly Label pageTitle = MakeLabel(I18n.Get("Downloads", "d5fdc1af021e"), TextColor);
    private int taskFilter;
    private readonly TextBox taskSearch = Editor("");
    private readonly Button downloadNav = Button(I18n.Get("Downloads", "d5fdc1af021e"));
    private readonly Button profileNav = Button(I18n.Get("Tunnels", "cf23f35d540d"));
    private readonly AccentButton queueButton = Button(I18n.Get("Waiting queue pause", "7610b27e9e96"));
    private readonly AccentButton automaticIpButton = Button(I18n.Get("Automatic IP change", "7b08541e4840"));
    private readonly Button probeButton = Button(I18n.Get("Check ▾", "f4ee7816b2a9"));
    private readonly ToolStripMenuItem crawlInbox = new(I18n.Get("Crawl job inbox …", "6fb98a75c9bf"));
    private readonly ToolStripDropDownButton statusImport = new("Import");
    private readonly ToolStripDropDownButton statusApps = new("Apps");
    private readonly ToolStripStatusLabel dhtNodes = new() { IsLink = true, LinkColor = Muted, ActiveLinkColor = Accent };
    private readonly ToolStripButton torrentFlame = new("🔥") { AccessibleName = I18n.Get("Check Torrent Connection Status", "c8cd33d7af1e") };
    private string? dhtRoute;
    private readonly System.Windows.Forms.Timer filterDelay = new() { Interval = 160 };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    private readonly HashSet<string> promptedAdaptiveHosts = new(StringComparer.OrdinalIgnoreCase);
    private bool showingAdaptivePrompt;
    private readonly System.Windows.Forms.Timer clipboardTimer = new() { Interval = 180 };
    private readonly System.Windows.Forms.Timer crawlInboxTimer = new() { Interval = 15000 };
    private bool scanningCrawlInbox;
    private ClipboardPrompt? clipboardPrompt;
    private CapturedLink[] lastClipboardLinks = [];
    private EngineView? current;

    public MainWindow(Engine engine)
    {
        this.engine = engine;
        if(I18n.IsArabic) RightToLeft = RightToLeft.Yes;
        ToolStripManager.Renderer=new AppearanceMenuRenderer();
        Load+=(_,_)=>MatrixChrome.Watch(this);
        Shown+=(_,_)=>BindDesktopMediaCommands();
        Text = LocalUsers.List().Length>1?"MultiTunnelDL · "+LocalUsers.Current().Name:"MultiTunnelDL";
        ClientSize = new(1230, 735);
        MinimumSize = new(920, 540);
        Font = new("Segoe UI", 10);
        ForeColor = TextColor;
        BackColor = Background;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        DesktopPlacement.Track(this);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(16, 9, 16, 6), ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new(SizeType.Absolute, 72));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 42));
        Controls.Add(root);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new(0) };
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        var title = MakeLabel("MultiTunnelDL", Accent);
        title.Font = new("Segoe UI Semibold", 22);
        title.Anchor = AnchorStyles.Left;
        title.Margin = new(0);
        header.Controls.Add(title, 0, 0);
        var utilities = Toolbar(FlowDirection.RightToLeft);
        var settings = IconAction(I18n.Get("Open settings", "b05424fb55b1"), "\uE713");
        automaticIpButton.Click += (_, _) => ToggleAutomaticIp();
        var import = IconAction(I18n.Get("Open import", "9791f340eb3e"), "\uE8B5");
        var importMenu = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        AddImportEntries(importMenu.Items);
        import.Click += (_, _) => importMenu.Show(import, new Point(0, import.Height));
        var navigationMode=IconAction(I18n.Get("Toggle navigation", "9c1de6d634a6"),"\uE700");
        DesktopAccess.Identify(navigationMode,"navigationMode",I18n.Get("Toggle navigation", "9c1de6d634a6"));
        SetupBossButtons();
        utilities.Controls.AddRange([import,settings,navigationMode,bossModeButton,bossKeyButton]);
        header.Controls.Add(new MatrixRain(),1,0);
        header.Controls.Add(utilities, 2, 0);
        root.Controls.Add(header, 0, 0);

        var nav = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, BackColor = Surface, Padding = new(8, 12, 8, 8), Margin = new(0, 4, 10, 4) };
        var search = PageButton(I18n.Get("Search", "a4f2922e2d95"), () => new SearchWorkspace(engine));
        var upload = publishingNav = PageButton(I18n.Get("Library", "70862cdee3da"), BuildPublishingPage);
        Control Embed(Form window)
        {
            window.TopLevel=false;
            window.FormBorderStyle=FormBorderStyle.None;
            window.MinimumSize=Size.Empty;
            window.ShowInTaskbar=false;
            WorkspaceStyle.Apply(window);
            return window;
        }
        var chat = PageButton(I18n.Get("Chat", "460b3a7da007"),()=>Embed(new DeliveryWindow(engine)));
        if(!OfflineTestGuard.IsSealed)engine.InitializeDeliveryRuntime();
        var browserPage = new ProxyBrowserPage(engine) { Dock = DockStyle.Fill, Visible = false };
        body.Controls.Add(browserPage);
        var browser = PageButton(I18n.Get("Proxy browser", "fdbad244584b"), () => browserPage);
        var theater=PageButton(I18n.Get("Home theater", "c167cde5813d"),()=>{
            var host=new Panel();
            var window=new TheaterWindow(engine);
            host.Controls.Add(Embed(window));
            window.Dock=DockStyle.Fill;
            window.FormClosed+=(_,_)=>{
                if(IsDisposed || Disposing || !IsHandleCreated)return;
                BeginInvoke(new Action(async ()=>{
                    if(IsDisposed || Disposing)return;
                    bool current=host.Visible;
                    host.Dispose();
                    if(!current || LocalSessionGuard.Covered)return;
                    try{
                        RefreshView();
                        if(window.RequestedMovie is {} movie){
                            browser.PerformClick();
                            if(browserPage.Visible)await browserPage.OpenMovie(movie.Route,movie.Url);
                        }else downloadNav.PerformClick();
                    }catch(Exception e) when(e is not OutOfMemoryException){ShowError(e);}
                }));
            };
            window.Show();
            return host;
        });
        theater.AccessibleDescription=I18n.Get("Media library, live TV, radio and recordings", "05816a023ef0");
        var proxy = PageButton(I18n.Get("Proxy", "a68ee4167406"), () => new TelegramProxyPage(engine));
        var preferences = PageButton(I18n.Get("Settings", "f5750a5d7231"), BuildSettingsPage,requiresLogin:true);
        settingsNavigation=preferences;
        settings.Click += (_, _) => preferences.PerformClick();
        var extensions = Button(I18n.Get("Extensions", "16dd474303f2"));
        extensions.Click += (_, _) => OpenSettingsPage("Plugins");
        var accounts = Button(I18n.Get("Accounts", "ce35e3a4074c"));
        accounts.Click += (_, _) => OpenSettingsPage("Accounts");
        void OpenSettingsPage(string section)=>SettingsSection(section);
        var unified = PageButton(I18n.Get("Overview", "4d2bb368f919"), () => new UnifiedToolsPanel(engine, OpenAction));
        void OpenAction(string action)=>Safe(() =>
        {
            switch (action)
            {
                case "new": AddLinks(); break;
                case "page": _ = DiscoverPageLinks(); break;
                case "queue": downloadNav.PerformClick(); break;
                case "search": search.PerformClick(); break;
                case "library": upload.PerformClick(); break;
                case "theater": theater.PerformClick(); break;
                case "tunnels": profileNav.PerformClick(); break;
                case "browser": browser.PerformClick(); break;
                case "chat": chat.PerformClick(); break;
                case "archive": OpenArchive(null); break;
                case "import": _ = OpenMetadataPicker(); break;
                case "create": ShowTorrentCreator(); break;
                case "cloud": SettingsSection("LimeWire");break;
                case "bigly": SettingsSection("Vuze and BiglyBT");break;
                case "opennap": SettingsSection("OpenNap");break;
                case "winmx": SettingsSection("WinMX WPN");break;
                case "ares": SettingsSection("Ares Galaxy");break;
                case "fasttrack": SettingsSection("KaZaA / FastTrack");break;
                case "notices": OpenNoticeCenter(); break;
                case "bridge": ShowMediaBridge(); break;
                case "devices": SettingsSection("Devices and shares");break;
                case "bandwidth": SettingsSection("Allocate bandwidth");break;
                case "accessibility": OpenAccessibility();break;
                case "cover": using(var form=new CoverWindow())form.ShowDialog(this);break;
                case "notes": using(var form=new TextLabWindow())form.ShowDialog(this);break;
                case "ai-guide": SettingsSection("Windows-KI");break;
                case "vision": using(var form=new VisionWindow())form.ShowDialog(this);break;
                case "help": KeyboardCommands.Help(this);break;
                case "actions": ChooseAction();break;
                case "previous-page": VisitPage(-1);break;
                case "next-page": VisitPage(1);break;
                case "settings": preferences.PerformClick();break;
                case "accounts": accounts.PerformClick();break;
                case "plugins": extensions.PerformClick();break;
                default: OpenSettingsPage(action); break;
            }
        });
        void ChooseAction()
        {
            using var finder=new ActionSearchWindow(engine);
            if(finder.ShowDialog(this)==DialogResult.OK && finder.Choice is string key)OpenAction(key);
        }
        openCommands=ChooseAction;
        var tools = Button(I18n.Get("Tools ▾", "cc6f928a7283"));
        var toolMenu = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        toolMenu.Items.Add(I18n.Get("Search for actions ... Ctrl+K", "eefade338f7d"),null,(_,_)=>ChooseAction());
        var snip = new ScreenshotShortcut();
        FormClosed += (_, _) => snip.Dispose();
        toolMenu.Items.Add(I18n.Get("Screen section ... Ctrl+Shift+F12", "cf8af440c66b"), null, (_, _) => snip.Open(this));
        toolMenu.Items.Add(I18n.Get("Torrent search providers …", "eaeb0a2c47b7"), null, (_, _) => SettingsSection(I18n.Get("Search providers", "26ac2e8ec10a")));
        toolMenu.Items.Add(I18n.Get("Keyboard shortcuts …    F1", "0e2c4f1f3716"),null,(_,_)=>KeyboardCommands.Help(this));
        toolMenu.Items.Add(I18n.Get("Accessibility …    Ctrl+Shift+K", "797f21c04e88"),null,(_,_)=>OpenAccessibility());
        toolMenu.Items.Add(I18n.Get("Searching and summarizing text …", "4e8e5a413d1b"),null,(_,_)=>OpenAction("notes"));
        toolMenu.Items.Add(I18n.Get("AI functions and examples …", "b3f639a30686"),null,(_,_)=>OpenAction("ai-guide"));
        toolMenu.Items.Add(I18n.Get("Designing the cover …", "254ae0708d31"),null,(_,_)=>OpenAction("cover"));
        toolMenu.Items.Add(I18n.Get("Image and text · Local …", "a1a0fafd0ad2"),null,(_,_)=>OpenAction("vision"));
        toolMenu.Items.Add(I18n.Get("Media and indexers …", "cae1acf5d6c7"),null,(_,_)=>ShowMediaBridge());
        toolMenu.Items.Add(I18n.Get("Events and notifications …", "e15de751edb9"),null,(_,_)=>OpenNoticeCenter());
        toolMenu.Items.Add(I18n.Get("Checking the link", "2a3cbe537be7"), null, async (_, _) => await InspectLink());
        toolMenu.Items.Add(I18n.Get("Link checks in the course …", "3ac82509db6f"), null, (_, _) => ShowLinkInspectionHistory());
        toolMenu.Items.Add(I18n.Get("Search for download links on a website …", "9439cd13bf09"), null, async (_, _) => await DiscoverPageLinks());
        toolMenu.Items.Add(I18n.Get("File status", "fa7957df3d7f"), null, async (_, _) => await CheckFile());
        toolMenu.Items.Add(I18n.Get("Check eD2k file link …", "09ea9c2be45e"), null, (_, _) =>
        {
            using var check = new Ed2kFileWindow();
            check.ShowDialog(this);
        });
        toolMenu.Items.Add(I18n.Get("Import eMule collection …", "5f32a1007342"), null, async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "eMule-Sammlung (*.emulecollection)|*.emulecollection", Multiselect = true };
            if (picker.ShowDialog(this) == DialogResult.OK) await QueueMetadata(picker.FileNames);
        });
        toolMenu.Items.Add(I18n.Get("Loading Public OnionShare Share …", "d34f6ef0b93b"), null, async (_, _) =>
        {
            var address = Prompt(I18n.Get("Loading onionshare sharing", "f5244e53cb4f"), I18n.Get("Insert Tor v3 public sharing link, loaded as a ZIP.", "d978a0c19f03"),
                "", multiline: false);
            if (address is null) return;
            try { await ChooseDownloads([new(Engine.OnionShareDownloadLink(address), Kind: "http")], checkLinks: false); }
            catch (FormatException error) { ShowError(error); }
        });
        toolMenu.Items.Add(I18n.Get("Creating a torrent …", "cc026009469a"), null, (_, _) => ShowTorrentCreator());
        toolMenu.Items.Add(I18n.Get("Unpacking the archive …", "93d3c0df5dfe"), null, (_, _) => OpenArchive(null));
        toolMenu.Items.Add(I18n.Get("Allocate bandwidth", "a38223225607"),null,(_,_)=>SettingsSection(I18n.Get("Allocate bandwidth", "a38223225607")));
        toolMenu.Items.Add(I18n.Get("Network functions and authorisations …", "8bb85e7e4654"), null, (_, _) => SettingsSection(I18n.Get("Permissions", "036b749f6118")));
        toolMenu.Items.Add(I18n.Get("Checking and repairing PAR2 …", "a4aa2349f284"), null, async (_, _) => await RepairPar2());
        toolMenu.Items.Add(I18n.Get("NZB client history …", "811ab1d73d73"), null, (_, _) =>
        {
            using var dialog = new ExternalNzbJobsWindow(engine);
            dialog.ShowDialog(this);
        });
        toolMenu.Items.Add(I18n.Get("Archive settings …", "7bc667c19664"), null, (_, _) => SettingsSection(I18n.Get("Archives", "66f4804ee23d")));
        toolMenu.Items.Add("LimeWire", null, (_, _) => { SettingsSection("LimeWire"); });
        toolMenu.Items.Add("Tor-Dateifreigabe …", null, (_, _) => ShowTorShare());
        toolMenu.Items.Add(I18n.Get("Devices and shares", "2c6bd717d9e9"),null,(_,_)=>SettingsSection(I18n.Get("Devices and shares", "2c6bd717d9e9")));
        toolMenu.Items.Add("Hoster-Limits …", null, (_, _) => SettingsSection(I18n.Get("Host limits", "972bf6069a8f")));
        tools.Click += (_, _) => toolMenu.Show(tools, new Point(tools.Width, 0));
        (Button Button, string Icon)[] navigation =
        [
            (unified, "\uE80F"), (downloadNav, "\uE896"), (profileNav, "\uE72E"), (search, "\uE721"), (upload, "\uE898"), (theater, "\uE714"), (chat, "\uE90A"),
            (browser, "\uE774"), (proxy, "\uE968"), (extensions, "\uE74C"), (accounts, "\uE77B"),
            (tools, "\uE712"), (preferences, "\uE713")
        ];
        const int navigationButtonWidth = 174;
        foreach (var (button, icon) in navigation)
        {
            nav.Controls.Add(button);
            Decorate(button, icon);
            button.AutoSize = false;
            button.AutoEllipsis = true;
            button.Size = new(navigationButtonWidth, 36);
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Margin = new(0, 0, 0, 1);
            button.FlatAppearance.BorderSize = 0;
        }
        downloadNav.Click += (_, _) => ShowPage(false);
        profileNav.Click += (_, _) => ShowPage(true);
        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new(0) };
        main.ColumnStyles.Add(new(SizeType.Absolute, navigationButtonWidth + 28));
        main.ColumnStyles.Add(new(SizeType.Percent, 100));
        main.Controls.Add(nav, 0, 0);
        // The controls and their accessible names stay in place when the rail folds.
        // Remember the explicit choice while the window stays in the same width range.
        bool narrow=false;
        bool? manual=null;
        (bool compact,bool touch,int dpi,int scrollbar)? previousLayout=null;
        updateNavigation=()=>{
            if(IsDisposed || Disposing || WindowState==FormWindowState.Minimized)return;
            int ScalePx(int n)=>LogicalToDeviceUnits(n);
            bool small=ClientSize.Width<ScalePx(1100);
            if(narrow!=small){manual=null;narrow=small;}
            bool compact=manual??small;
            bool touch=DesktopAppearance.Current.TouchTargets;
            int scroll=SystemInformation.VerticalScrollBarWidth;
            var layout=(compact,touch,DeviceDpi,scroll);
            if(previousLayout==layout)return;
            previousLayout=layout;
            int width=ScalePx(compact?48:navigationButtonWidth);
            int height=ScalePx(touch || compact?46:36);
            main.SuspendLayout();nav.SuspendLayout();
            try
            {
                main.ColumnStyles[0].Width=width+nav.Padding.Horizontal+nav.Margin.Horizontal+scroll+ScalePx(2);
                for(int i=0;i<navigation.Length;i++)
                {
                    var b=navigation[i].Button;
                    b.Name="navigationItem"+i;
                    if(b is AccentButton accent)accent.IconOnly=compact;
                    b.Size=new(width,height);
                    b.Invalidate();
                }
                foreach(var b in new[]{import,settings,navigationMode})b.Size=touch?new(ScalePx(46),ScalePx(46)):new(ScalePx(43),ScalePx(40));
                string hint=compact?I18n.Get("View navigation with text", "c1231e4a4b0f"):I18n.Get("Reduce navigation to symbols", "c93c1b0d7d3a");
                navigationMode.AccessibleName=hint;
                actionTips.SetToolTip(navigationMode,hint);
            }
            finally{nav.ResumeLayout(true);main.ResumeLayout(true);}
        };
        navigationMode.Click+=(_,_)=>{manual=!(manual??narrow);updateNavigation();};
        ClientSizeChanged+=(_,_)=>updateNavigation();
        DpiChanged+=(_,_)=>{previousLayout=null;updateNavigation();};
        Shown+=(_,_)=>{previousLayout=null;updateNavigation();};
        foreach(Control c in new Control[]{jobs,profiles,nav,pageTitle,title})
            c.MouseUp+=(_,e)=>{
                if(e.Button==MouseButtons.XButton1)VisitPage(-1);
                if(e.Button==MouseButtons.XButton2)VisitPage(1);
            };
        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new(0, 4, 0, 0) };
        workspace.RowStyles.Add(new(SizeType.Absolute, 46));
        workspace.RowStyles.Add(new(SizeType.Percent, 100));
        pageTitle.Font = new Font("Segoe UI Semibold", 19);
        pageTitle.ForeColor = Accent;
        pageTitle.Margin = new(2, 0, 0, 0);
        var trail=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false,Margin=Padding.Empty};
        backButton.Name="workspaceBack";backButton.Margin=new Padding(0,0,12,0);
        backButton.Click+=(_,_)=>VisitPage(-1);
        trail.Controls.AddRange([backButton,pageTitle]);
        workspace.Controls.Add(trail, 0, 0);
        workspace.Controls.Add(body, 0, 1);
        main.Controls.Add(workspace, 1, 0);
        root.Controls.Add(main, 0, 1);

        body.Controls.Add(downloads);
        body.Controls.Add(routes);
        ConfigureDownloads();
        ConfigureRoutes();
        WorkspaceStyle.Apply(downloads);WorkspaceStyle.Apply(routes);
        ShowPage(false);
        Shown+=(_,_)=>{if(pagePointer==0 && !LocalSessionGuard.Covered){pageHistory.Clear();pagePointer=-1;unified.PerformClick();}};

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new(0) };
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new(SizeType.AutoSize));
        summary.Anchor = AnchorStyles.Left;
        notice.Anchor = AnchorStyles.Right;
        notice.AutoEllipsis = true;
        footer.Controls.Add(summary, 0, 0);
        footer.Controls.Add(notice, 1, 0);
        var statusStrip = new StatusStrip
        {
            Dock = DockStyle.None, Anchor = AnchorStyles.Right, SizingGrip = false, BackColor = Surface,
            Renderer = new AppearanceMenuRenderer(), ForeColor = TextColor, Padding = new(8, 0, 8, 0), ShowItemToolTips = true
        };
        dhtNodes.Click += async (_, _) => await CheckDht();
        torrentFlame.Click += async (_, _) => await CheckDht();
        statusStrip.Items.Add(dhtNodes);
        statusStrip.Items.Add(torrentFlame);
        AddImportEntries(statusImport.DropDownItems);
        statusStrip.Items.Add(statusImport);
        statusApps.DropDownItems.Add(I18n.Get("Assign Windows app …", "e257ada04bbc"), null, (_, _) => AssignWindowsApp());
        statusApps.DropDownItems.Add(I18n.Get("Checking protection status …", "a9dd590be56e"), null, (_, _) => Safe(() =>
        {
            var apps = engine.InspectAppProtection();
            var summary = apps.Length == 0 ? I18n.Get("No desktop apps are assigned.", "f0e687c9c3b3") :
                string.Join(Environment.NewLine + Environment.NewLine, apps.Select(app =>
                    $"{app.Name} · {(app.IsSystemVpn ? "Windows-System-VPN" : I18n.Get("Own proxy route", "445774dae2fd"))}{Environment.NewLine}" +
                    $"Windows filter for IPv4 {(app.WindowsFilterIPv4 ? I18n.Get("Confirmed", "26bfc33c9084") : I18n.Get("Not confirmed", "123c583644f3"))}, " +
                    $"IPv6 {(app.WindowsFilterIPv6 ? I18n.Get("Confirmed", "26bfc33c9084") : I18n.Get("Not confirmed", "123c583644f3"))}{Environment.NewLine}DNS · {app.DnsMode}"));
            MessageBox.Show(this, summary, I18n.Get("Protection status of desktop apps", "7adf710a7cee"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }));
        statusApps.DropDownItems.Add(I18n.Get("Exporting ProxiFyre driver rules …", "cf73a604b7b9"), null, async (_, _) =>
        {
            using var save = new SaveFileDialog
            {
                FileName = "app-config.multitunneldl.json", Filter = "ProxiFyre-Konfiguration (*.json)|*.json",
                Title = I18n.Get("Export EXE rules for an existing ProxiFyre installation", "029fad31139b")
            };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                await engine.ExportWindowsAppRouting(save.FileName, CancellationToken.None);
                Report(I18n.Get("When the filter service stops, apps can go directly to the network.", "9392999533be"));
            }
            catch (Exception error) { ShowError(error); }
        });
        statusApps.DropDownItems.Add(I18n.Get("Launching a Selected App", "c17b0cc67932"), null, (_, _) => AppAction(remove: false));
        statusApps.DropDownItems.Add(I18n.Get("Remove selected assignment", "86af20e3a52f"), null, (_, _) => AppAction(remove: true));
        statusStrip.Items.Add(statusApps);
        footer.Controls.Add(statusStrip, 2, 0);
        root.Controls.Add(footer, 0, 2);

        AllowDrop = true;
        DragEnter += DragIn;
        DragDrop += Dropped;
        profiles.AllowDrop = true;
        profiles.DragEnter += DragIn;
        profiles.DragDrop += Dropped;
        DesktopAccess.Identify(jobs,"downloadJobs",I18n.Get("Download orders", "dd35b3bd2634"));
        DesktopAccess.Identify(profiles,"tunnelProfiles","Verbindungsprofile");
        DesktopAccess.Identify(taskSearch,"taskSearch",I18n.Get("Filtering downloads", "350edbc04ed2"));
        DesktopAccess.Identify(nav,"navigation","Hauptnavigation");
        DesktopAccess.Identify(body,"workspace",I18n.Get("Working area", "6a85b5763fef"));
        DesktopAccess.KeysFor(this,nav,body,utilities);
        KeyPreview = true;
        KeyDown += (_, key) =>
        {
            if(key.Handled || key.KeyCode == Keys.PrintScreen)return;
            if(nav.ContainsFocus && key.KeyData is Keys.Up or Keys.Down or Keys.Home or Keys.End)
            {
                var available=navigation.Select(n=>n.Button).Where(b=>b.CanSelect).ToArray();
                if(available.Length==0)return;
                int currentIndex=Array.FindIndex(available,b=>b.Focused);
                int next=key.KeyData switch{Keys.Home=>0,Keys.End=>available.Length-1,Keys.Up=>currentIndex-1,_=>currentIndex+1};
                available[Math.Clamp(next,0,available.Length-1)].Select();
                key.SuppressKeyPress=true;
                return;
            }
            if(HandleListShortcut(key)){key.SuppressKeyPress=true;return;}
            if(browserPage.Visible && browserPage.ContainsFocus)return;
            if(KeyboardCommands.Resolve("main",key.KeyData,KeyboardCommands.Editing(this)) is string command)
            {
                key.SuppressKeyPress=true;
                OpenAction(command);
            }
        };
        timer.Tick += (_, _) =>
        {
            if(LocalSessionGuard.Covered)return;
            RefreshView(); ReceiveBrowserIntake(); PromptAdaptiveHoster();
        };
        clipboardTimer.Tick += (_, _) => { clipboardTimer.Stop(); SuggestClipboard(); };
        crawlInboxTimer.Tick += async (_, _) => { ShowDueProgrammeReminders(); await RefreshCrawlInboxBadge(); };
        RefreshView();
        controller=new ControllerNavigation(this);
        kdeAppInput=new KdeAppInput(this,engine);
        if(!OfflineTestGuard.IsSealed)
        {
            timer.Start();
            Shown += async (_, _) => { crawlInboxTimer.Start(); ShowDueProgrammeReminders(); await RefreshCrawlInboxBadge(); };
        }
        FormClosed += (_, _) =>
        {
            controller?.Dispose();
            kdeAppInput?.Dispose();
            timer.Dispose(); filterDelay.Dispose(); clipboardTimer.Dispose(); crawlInboxTimer.Dispose();
            clipboardPrompt?.Close(); actionTips.Dispose(); HideDownloadNotices();
        };
        FormClosing += CloseBrowser;
    }

    protected override void OnHandleCreated(EventArgs args)
    {
        base.OnHandleCreated(args);
        DesktopAppearance.ApplyCaption(this);
        if(!OfflineTestGuard.IsSealed)AddClipboardFormatListener(Handle);
    }

    protected override void OnHandleDestroyed(EventArgs args)
    {
        if(!OfflineTestGuard.IsSealed)RemoveClipboardFormatListener(Handle);
        base.OnHandleDestroyed(args);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x031D && clipboardTimer is not null && !LocalSessionGuard.Covered)
        {
            clipboardTimer.Stop();
            clipboardTimer.Start();
        }
        base.WndProc(ref message);
    }

    private void SuggestClipboard()
    {
        if (LocalSessionGuard.Covered || !engine.GetSettings().ClipboardSuggestions || !Enabled) return;
        CapturedLink[] captured;
        try { captured = Clipboard.ContainsText() ? CaptureLinks.Read(Clipboard.GetText()) : []; }
        catch (System.Runtime.InteropServices.ExternalException) { return; }
        if (captured.SequenceEqual(lastClipboardLinks)) return;
        lastClipboardLinks = captured;
        var known = current?.Jobs.Select(job => job.Url).ToHashSet(StringComparer.Ordinal) ?? [];
        var links = captured.Where(link => !known.Contains(link.Url)).ToArray();
        clipboardPrompt?.Close();
        if (links.Length == 0) return;
        clipboardPrompt = new ClipboardPrompt(links, selected => _ = ChooseDownloads(selected.Select(link => new DownloadInput(link))),
            engine.GetYouTubeOptions().Enabled);
        clipboardPrompt.Show();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AddClipboardFormatListener(IntPtr window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RemoveClipboardFormatListener(IntPtr window);

    private void AddImportEntries(ToolStripItemCollection items)
    {
        items.Add("Profildateien …", null, (_, _) => PickFiles());
        items.Add(I18n.Get("Intermediate storage / manually …", "3e749825788a"), null, (_, _) => ImportText());
        items.Add(I18n.Get("GitHub-Raw source …", "766d00d3aac9"), null, (_, _) => ImportSource());
        items.Add(I18n.Get("Open a protected profile …", "77b1149a4376"), null, async (_, _) => await OpenProtectedProfile());
        items.Add(I18n.Get("Add Psiphon …", "378f40953c98"), null, (_, _) => Safe(() =>
        {
            var country = Prompt(I18n.Get("Adding Psiphon", "6447243fe0c2"), I18n.Get("Select the country of origin. Auto or country code such as DE.", "61e037483be0"), "Auto", false);
            if (country is not null) Imported(engine.AddPublicPsiphon(country));
        }));
        items.Add(I18n.Get("Importing Psiphon configuration …", "fce9a934a4f8"), null, async (_, _) =>
        {
            using var picker = new OpenFileDialog { CheckFileExists = true, Filter = "Psiphon configuration|*.config;*.json|All files|*.*" };
            if (picker.ShowDialog(this) == DialogResult.OK) await ImportFiles([picker.FileName]);
        });
        items.Add(I18n.Get("Add Cloudflare WARP …", "975a3232eee9"), null, async (_, _) =>
        {
            if (!engine.HasWarpRegistration() && MessageBox.Show(this,
                "MultiTunnelDL sets up a free WARP device for you, and with “Yes” you accept the Cloudflare WARRP Terms of Use.",
                "Cloudflare WARP", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Imported(await engine.RegisterWarp(CancellationToken.None)); }
            catch (Exception error) { ShowError(error); }
        });
        items.Add(I18n.Get("Add local SOCKS5 proxy …", "f28f62bd9aea"), null, (_, _) => Safe(() =>
        {
            var port = Prompt(I18n.Get("Local SOCKS5 proxy", "19208b525ff3"), I18n.Get("Enter port of an already launched local SOCKS5 service.", "d3ab3df75d12"), "12334", false);
            if (port is null) return;
            if (!int.TryParse(port, out var number) || number is < 1 or > 65535) throw new FormatException("Invalid SOCKS5 port.");
            Imported(engine.Import([($"socks5://127.0.0.1:{number}#Local %20Proxy", I18n.Get("Local proxy", "00f8cfe1e759"))]));
        }));
        var catalog = new ToolStripMenuItem(I18n.Get("Public proxy lists", "0d85edce0df8"));
        foreach (var name in Engine.Sources.Keys)
            catalog.DropDownItems.Add(name, null, async (_, _) => await ImportFromSource(name));
        items.Add(catalog);
    }

    private void ConfigureDownloads()
    {
        jobs.MultiSelect = true;
        jobs.OwnerDraw = true;
        jobs.DrawColumnHeader += WorkspaceStyle.Header;
        jobs.DrawSubItem += DrawDownloadCell;
        var add = Button(I18n.Get("New task", "947c8a65c89b"), primary: true);
        add.MinimumSize = new(174, 40);
        Decorate(add, "\uE710");
        add.Click += (_, _) => AddLinks();
        var ftp = new ToolStripMenuItem(I18n.Get("FTP folder …", "5db4c5c7cf3f"));
        ftp.Click += async (_, _) => await OpenFtpDirectory();
        var torrent = new ToolStripMenuItem(I18n.Get("Import metadata …", "2617a8cf73a2"));
        torrent.Click += async (_, _) => await OpenMetadataPicker();
        crawlInbox.Click += async (_, _) =>
        {
            using var dialog = new CrawlInboxWindow(engine);
            if (dialog.ShowDialog(this) == DialogResult.OK) await QueueMetadata(dialog.SelectedFiles);
            if (!IsDisposed) await RefreshCrawlInboxBadge();
        };
        queueButton.Click += (_, _) =>
        {
            var start = !(current?.Started ?? false);
            engine.Queue(start);
            Report(start ? I18n.Get("The queue started.", "cda03cadfda5") : I18n.Get("New starts paused.", "b23085c95d59"));
        };
        Compact(queueButton, "\uE769");
        Compact(automaticIpButton, "\uE8AB");
        var pause = IconAction(I18n.Get("Pause selected", "29ae1fdcf6f6"), "\uE769");
        pause.Click += (_, _) => JobAction("pause");
        var pauseAll = new ToolStripMenuItem(I18n.Get("All stop", "ddc7f8106641"));
        pauseAll.Click += (_, _) => Safe(() =>
        {
            engine.PauseActiveQueue();
            Report(I18n.Get("Active downloads are stopped, and the queue remains paused.", "a0c4184d7b8e"));
        });
        var retry = IconAction(I18n.Get("Resume selected", "a8812fb1c37b"), "\uE768");
        retry.Click += (_, _) => JobAction("resume");
        var remove = IconAction(I18n.Get("Remove selected", "6cf3c2bfc54c"), "\uE74D");
        remove.Click += (_, _) => JobAction("remove");
        var folder = new ToolStripMenuItem(I18n.Get("Opening the destination folder", "d93e6f58ae4c"));
        var reassign = new ToolStripMenuItem(I18n.Get("Reassign routes", "ff482e83663f"));
        reassign.Click += (_, _) => Safe(() =>
        {
            var changed = engine.Reassign(null).Reassigned;
            Report(changed > 0 ? $"{I18n.Get("Change of route for", "1c3f3f802e17")} {changed} {I18n.Get("Orders requested.", "a0b2cd36e122")}" : I18n.Get("No active order has a suitable alternative route.", "141202555efe"));
        });
        folder.Click += (_, _) => Safe(() =>
        {
            var path = engine.GetSettings().Folder;
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        });
        jobs.DoubleClick += (_, _) => Safe(() =>
        {
            if (Selected(jobs)?.StartsWith("app:", StringComparison.Ordinal) == true) { AppAction(remove: false); return; }
            var item = current?.Jobs.FirstOrDefault(job => job.Id == Selected(jobs));
            if (item?.Kind is "torrent" or "torrent-i2p") ToggleTorrentContents(item.Id);
            else if (item is not null) ShowTaskDetails(item.Id);
        });
        jobs.AllowDrop = true;
        jobs.DragEnter += DragIn;
        jobs.DragDrop += Dropped;
        var jobMenu = new ContextMenuStrip();
        var contents = jobMenu.Items.Add(I18n.Get("Unfolding the torrent folder …", "27e2475d3aa4"), null, (_, _) =>
        {
            if (Selected(jobs) is { } id) ToggleTorrentContents(id);
        });
        jobs.MouseUp += (_, args) =>
        {
            SelectContextRow(jobs, args);
            var hit = jobs.HitTest(args.Location);
            if (args.Button == MouseButtons.Left && ModifierKeys == Keys.None &&
                hit.Item is { SubItems.Count: > 1 } item && hit.SubItem == item.SubItems[1] &&
                !item.Name.StartsWith("app:", StringComparison.Ordinal))
                ShowDownloadRoutes(item.Name, new Point(hit.SubItem.Bounds.Left, hit.SubItem.Bounds.Bottom));
        };
        jobMenu.Items.Add(I18n.Get("Select connection …", "00cce730a262"), null, (_, _) =>
        {
            if (Selected(jobs) is string id && !id.StartsWith("app:", StringComparison.Ordinal) && jobs.Items[id] is { SubItems.Count: > 1 } item)
            {
                var rect = item.SubItems[1].Bounds;
                ShowDownloadRoutes(id, new Point(rect.Left, rect.Bottom));
            }
        });
        jobMenu.Items.Add(I18n.Get("Account and routing explain …", "d93fb86eb1a8"), null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is not string id || id.StartsWith("app:", StringComparison.Ordinal)) return;
            using var window = new DownloadDecisionWindow(engine, id);
            window.ShowDialog(this);
        }));
        jobMenu.Items.Insert(0, new ToolStripMenuItem("Downloaddetails …", null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is string id && !id.StartsWith("app:", StringComparison.Ordinal)) ShowTaskDetails(id);
        })));
        jobMenu.Items.Add(I18n.Get("All networks …", "7389ca815248"), null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is string id && !id.StartsWith("app:", StringComparison.Ordinal)) OpenNetworkSlots(id);
        }));
        jobMenu.Items.Add("Auftragseigenschaften …", null, (_, _) => OpenJobEditor(async ()=>
        {
            if (jobs.SelectedItems.Count != 1 || Selected(jobs) is not string id || id.StartsWith("app:", StringComparison.Ordinal)) return;
            using var dialog = new TaskPropertiesWindow(engine, id);
            await EditSection(I18n.Get("Downloads", "d5fdc1af021e"),dialog);
            RefreshView();
        }));
        var taskTrackers = new ToolStripMenuItem("Torrent-Tracker …", null, (_, _) => OpenJobEditor(async ()=>
        {
            if (Selected(jobs) is not string id) return;
            using var dialog = new TorrentTaskTrackersWindow(engine, id);
            await EditSection("Tracker",dialog);
        }));
        jobMenu.Items.Add(taskTrackers);
        var taskSeeding = new ToolStripMenuItem("Torrent-Seeding …", null, (_, _) => OpenJobEditor(async ()=>
        {
            if (Selected(jobs) is not string id) return;
            using var dialog = new TorrentSeedingWindow(engine, id);
            await EditSection("Torrent",dialog);
        }));
        jobMenu.Items.Add(taskSeeding);
        var diagnostics = jobMenu.Items.Add("Torrent-Diagnose …", null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is string id) ShowTorrentDiagnostics(id);
        }));
        var ed2kDiagnostics = jobMenu.Items.Add(I18n.Get("eD2k sources and parts …", "b955e5ea6db1"), null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is string id) ShowEd2kDiagnostics(id);
        }));
        jobMenu.Opening += (_, _) =>
        {
            var id = Selected(jobs);
            string? protocol = jobs.SelectedItems.Count == 1
                ? engine.ListTasks().FirstOrDefault(task => task.Id == id)?.Protocol : null;
            taskTrackers.Visible = protocol == "torrent";
            taskSeeding.Visible = protocol is "torrent" or "torrent-i2p";
            contents.Visible = diagnostics.Visible = protocol is "torrent" or "torrent-i2p";
            ed2kDiagnostics.Visible = protocol == "ed2k";
        };
        var queueOrder = new ToolStripMenuItem(I18n.Get("Order in the Queue", "fd4986872b15"));
        foreach (var (label, direction) in new[] { (I18n.Get("All the way up", "d266cf416bb2"), "top"), (I18n.Get("A position high", "a81d41061da3"), "up"),
            (I18n.Get("One position down", "cc6ee29b7716"), "down"), (I18n.Get("All the way down", "1a13c4c19983"), "bottom") })
            queueOrder.DropDownItems.Add(label, null, (_, _) => Safe(() =>
            {
                var selected = jobs.SelectedItems.Cast<ListViewItem>().Select(item => item.Name)
                    .Where(id => !id.StartsWith("app:", StringComparison.Ordinal)).ToArray();
                if (selected.Length > 0)
                {
                    engine.MoveTasks(selected, direction);
                    RefreshView();
                }
            }));
        jobMenu.Items.Add(queueOrder);
        var stopMark = jobMenu.Items.Add(I18n.Get("Setting stop mark", "cd58087ca110"), null, (_, _) => Safe(() =>
        {
            if (jobs.SelectedItems.Count != 1 || Selected(jobs) is not string id || id.StartsWith("app:", StringComparison.Ordinal)) return;
            var result = engine.StopAfterTask(current?.QueueStopAfter == id ? null : id);
            Report(result.StopAfter is not null ? I18n.Get("After the start of the marked order, no further downloads begin.", "2bdcf05b1692") :
                result.Started ? I18n.Get("Stop mark removed.", "a68e34145691") : I18n.Get("Waiting pauses. Active downloads continue.", "39fbd0e5b351"));
        }));
        jobMenu.Opening += (_, _) =>
        {
            var id = Selected(jobs);
            bool marked = current?.QueueStopAfter is string existing && existing == id;
            stopMark.Enabled = jobs.SelectedItems.Count == 1 &&
                (marked || current?.Jobs.Any(job => job.Id == id && job.Status is "Waiting" or "Downloading") == true);
            stopMark.Text = marked ? I18n.Get("Remove stopping mark", "03a49b128452") : I18n.Get("Setting stop mark", "cd58087ca110");
        };
        jobMenu.Items.Add(I18n.Get("Remove Listing", "282571929167"), null, (_, _) => JobAction("remove"));
        var extract = jobMenu.Items.Add(I18n.Get("Unpacking the archive …", "93d3c0df5dfe"), null, (_, _) => OpenArchive(SelectedArchive()));
        jobMenu.Opening += (_, _) => extract.Enabled = SelectedArchive() is not null;
        jobMenu.Items.Add(I18n.Get("Set the expected file checksum …", "c3368289e94f"), null, (_, _) => Safe(() =>
        {
            if (jobs.SelectedItems.Count != 1 || Selected(jobs) is not string id || id.StartsWith("app:", StringComparison.Ordinal)) return;
            var value = Prompt(I18n.Get("Setting the checksum", "e2e1c46f5e71"), I18n.Get("CRC32, MD5, SHA-1, SHA-256, ED2K:Hex value or eD2k file link. Leave blank to delete the default.", "bcf7df3bc91d"),
                engine.TaskDetails(id).ExpectedChecksum ?? "", multiline: false);
            if (value is not null) engine.SetTaskChecksum(id, value);
        }));
        jobMenu.Items.Add(I18n.Get("Apply checksums from file …", "d3495f617699"), null, async (_, _) =>
        {
            var selected = jobs.SelectedItems.Cast<ListViewItem>().Select(item => item.Name)
                .Where(id => !id.StartsWith("app:", StringComparison.Ordinal)).ToArray();
            if (selected.Length == 0) return;
            using var file = new OpenFileDialog { CheckFileExists = true,
                Filter = "Checksum lists|*.sfv;*.md5;*.sha1;*.sha256;*.txt" };
            if (file.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var result = await engine.ImportTaskChecksums(selected, file.FileName, CancellationToken.None);
                Report($"{result.Matched} {I18n.Get("Checksums taken over ·", "e199e921665a")} {result.Unmatched.Length} {I18n.Get("Orders without a suitable value or still active", "2c4d53046e3a")}");
            }
            catch (Exception error) { ShowError(error); }
        });
        var showPicture = jobMenu.Items.Add(I18n.Get("View and enlarge the image …", "abd8be44abae"), null, (_, _) => Safe(() =>
        {
            if(jobs.SelectedItems.Count!=1 || current?.Jobs.FirstOrDefault(j=>j.Id==Selected(jobs)) is not {Status:"Finished"} file)return;
            using var dialog=new ArtworkViewer(file.File);
            dialog.ShowDialog(this);
        }));
        jobMenu.Opening+=(_,_)=>showPicture.Visible=jobs.SelectedItems.Count==1 &&
            current?.Jobs.FirstOrDefault(j=>j.Id==Selected(jobs)) is {Status:"Finished"} imageFile && Artwork.Supports(imageFile.File);
        var deleteOutput = jobMenu.Items.Add(I18n.Get("Delete order and files …", "e5e6c30ac4d7"), null, (_, _) => Safe(() =>
        {
            if (jobs.SelectedItems.Count != 1 || current?.Jobs.FirstOrDefault(job => job.Id == Selected(jobs)) is not
                { Status: "Finished", OwnedOutput: true } item) return;
            if (MessageBox.Show(this, $"{I18n.Get("Delete order and output?", "1064f1d248a2")}{Environment.NewLine}{item.File}", "Delete the output",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            engine.DeleteOwnedTaskOutput(item.Id);
            Report(I18n.Get("Order and output deleted.", "d2dc54325fd3"));
        }));
        jobMenu.Opening += (_, _) => deleteOutput.Enabled = jobs.SelectedItems.Count == 1 &&
            current?.Jobs.Any(item => item.Id == Selected(jobs) && item.Status == "Finished" && item.OwnedOutput) == true;
        jobMenu.Items.Add(I18n.Get("IP use and protocol …", "923853a902dc"), null, (_, _) => Safe(() =>
        {
            var job = current?.Jobs.FirstOrDefault(job => job.Id == Selected(jobs));
            var route = job?.LastRouteId ?? job?.RequiredRoute;
            if (route is not null) ShowRouteUsage(route);
        }));
        jobMenu.Items.Add(I18n.Get("Selection on another route", "a74b7726f57b"), null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is string id && !id.StartsWith("app:", StringComparison.Ordinal)) engine.Reassign(id);
        }));
        jobMenu.Items.Add(I18n.Get("Starting the Assigned App", "a81182699309"), null, (_, _) => AppAction(remove: false));
        jobMenu.Items.Add(I18n.Get("Remove app assignment", "81fe2b73889e"), null, (_, _) => AppAction(remove: true));
        jobMenu.Items.Add(I18n.Get("Upload to LimeWire …", "ba5ccbd73af0"), null, async (_, _) => await ShareDownload());
        jobMenu.Items.Add(I18n.Get("Release file via Tor …", "266ba0ffbd63"), null, (_, _) =>
        {
            if (current?.Jobs.FirstOrDefault(item => item.Id == Selected(jobs) && item.Status == "Finished") is { } job)
                ShowTorShare(job.Id, job.File);
            else Report(I18n.Get("Select a completed download.", "20f3360546fc"));
        });
        jobMenu.Items.Add(I18n.Get("Devices & Releases …", "df85d3356254"),null,(_,_)=> OpenJobEditor(async ()=>
        {
            var selectedIds=jobs.SelectedItems.Cast<ListViewItem>().Where(item=>item.Tag is DownloadItem {Status:"Finished"})
                .Select(item=>item.Name).ToArray();
            if(selectedIds.Length==0){Report(I18n.Get("Select completed downloads.", "259ddcc8e125"));return;}
            using var dialog=new DeviceSharingWindow(engine,selectedIds);
            await EditSection(I18n.Get("Devices and shares", "2c6bd717d9e9"),dialog);
        }));
        jobMenu.Items.Add(I18n.Get("Copying the LimeWire link", "5486a5a0692a"), null, (_, _) => Safe(() =>
        {
            if (Selected(jobs) is not string id) return;
            var file = engine.LimeWireStatus().Files.LastOrDefault(item => item.JobId == id);
            if (file?.Link is not string link) return;
            Clipboard.SetText(link);
            Report(I18n.Get("LimeWire-Link copied.", "0d56138f709a"));
        }));
        jobs.ContextMenuStrip = jobMenu;
        for (int index = 0; index < taskFilters.Length; index++)
        {
            var filter = index;
            taskFilters[index].Click += (_, _) =>
            {
                taskFilter = filter;
                RefreshView();
            };
        }
        taskSearch.Dock = DockStyle.None;
        taskSearch.Width = 185;
        taskSearch.Margin = new(5, 5, 5, 3);
        taskSearch.PlaceholderText = I18n.Get("Search for downloads", "0726952ccf80");
        taskSearch.AccessibleName = I18n.Get("Search for downloads", "0726952ccf80");
        filterDelay.Tick += (_, _) =>
        {
            filterDelay.Stop();
            if (!LocalSessionGuard.Covered && !IsDisposed) RefreshView();
        };
        taskSearch.TextChanged += (_, _) =>
        {
            filterDelay.Stop();
            if (taskSearch.TextLength == 0) RefreshView();
            else filterDelay.Start();
        };
        var select = IconAction(I18n.Get("Select Visible Downloads or Select Empty", "620b44fb8360"), "\uE8B3");
        select.Click += (_, _) =>
        {
            var displayed = jobs.Items.Cast<ListViewItem>().Where(item => item.Tag is DownloadItem).ToArray();
            bool selectAll = displayed.Any(item => !item.Selected);
            jobs.BeginUpdate();
            try { foreach (var item in displayed) item.Selected = selectAll; }
            finally { jobs.EndUpdate(); }
        };
        var more = IconAction(I18n.Get("Further download actions", "5ec4c97db555"), "\uE712");
        var moreMenu = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        moreMenu.Items.AddRange([ftp, torrent, crawlInbox, folder, new ToolStripSeparator(), pauseAll, reassign]);
        moreMenu.Items.Add(I18n.Get("Install all packages", "727667a923cc"), null, (_, _) => SetGroupState(jobs, true));
        moreMenu.Items.Add(I18n.Get("Unfold all packages", "484fdbf8c7b1"), null, (_, _) => SetGroupState(jobs, false));
        more.Click += (_, _) => moreMenu.Show(more, new Point(0, more.Height));
        BuildPane(downloads, jobs, downloadEmpty, [add, queueButton, automaticIpButton, pause, retry, remove, select, more],
            [.. taskFilters], taskSearch);
        return;

        void Compact(AccentButton action, string glyph)
        {
            Decorate(action, glyph);
            action.IconOnly = true;
            action.AutoSize = false;
            action.Size = new(43, 40);
            action.TextChanged += (_, _) => Decorate(action, action.Glyph!);
        }
    }

    private void ShowTaskDetails(string id)
    {
        using var details = new DownloadSummaryWindow(engine, id);
        details.ShowDialog(this);
    }

    private string? SelectedArchive()
    {
        if (jobs.SelectedItems.Count != 1 || Selected(jobs) is not string id) return null;
        var job = current?.Jobs.FirstOrDefault(item => item.Id == id);
        return job is { Status: "Finished" } && ArchiveExtraction.IsSupported(job.File) &&
            File.Exists(job.File) ? job.File : null;
    }

    private void OpenArchive(string? source)
    {
        if (source is null)
        {
            using var picker = new OpenFileDialog { CheckFileExists = true,
                Filter = "Supported archives|*.zip;*.zip.*;*.z??;*.tar;*.tar.gz;*.tgz;*.rar;*.7z;*.7z.*|ZIP|*.zip;*.zip.*;*.z??|RAR|*.rar;*.r??|" +
                    "7z|*.7z;*.7z.*|TAR|*.tar;*.tar.gz;*.tgz" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            source = picker.FileName;
        }
        using var form = new ArchiveWindow(engine, source);
        form.ShowDialog(this);
    }

    private void ArrangeDownloadRows(DownloadItem[] visible)
    {
        var byId = visible.ToDictionary(job => job.Id);
        var showPackages = visible.Any(job => job.Package is not null) ||
            jobs.Items.Cast<ListViewItem>().Any(row => row.Name.StartsWith("app:", StringComparison.Ordinal));
        jobs.BeginUpdate();
        try
        {
            jobs.ShowGroups = showPackages;
            var groups = jobs.Groups.Cast<ListViewGroup>().Where(group => group.Name is not null).ToDictionary(group => group.Name!);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (ListViewItem row in jobs.Items)
            {
                var download = byId.GetValueOrDefault(row.Name);
                row.Tag = download;
                if (!showPackages) { row.Group = null; continue; }
                var key = download?.Package is string package ? "package:" + package : download is null ? "apps" : "loose";
                used.Add(key);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = new ListViewGroup(key, download?.Package ?? (download is null ? "Desktop-Apps VPN" : "Downloads"))
                        { CollapsedState = key.StartsWith("package:", StringComparison.Ordinal) ? ListViewGroupCollapsedState.Expanded : ListViewGroupCollapsedState.Default };
                    groups.Add(key, group);
                    if (key == "apps") jobs.Groups.Insert(0, group);
                    else jobs.Groups.Add(group);
                }
                if (row.Group != group) row.Group = group;
            }
            foreach (var (key, group) in groups)
                if (!used.Contains(key)) jobs.Groups.Remove(group);
        }
        finally { jobs.EndUpdate(); }
        jobs.Invalidate();
    }

    private void DrawDownloadCell(object? sender, DrawListViewSubItemEventArgs cell)
    {
        if (cell.Item is not { } row) return;
        var download = row.Tag as DownloadItem;
        var backgroundColor = row.Selected ? Selection : row.Index % 2 == 0 ? Surface : DesktopAppearance.Current.AlternateRow;
        using var background = new SolidBrush(backgroundColor);
        cell.Graphics.FillRectangle(background, cell.Bounds);
        var text = Rectangle.Inflate(cell.Bounds, -7, 0);
        if (cell.ColumnIndex == 5 && download is { Total: > 0 } &&
            download.Status is "Downloading" or "Paused" or "Finished")
        {
            double fraction = Math.Clamp(download.Bytes / (double)download.Total.Value, 0, 1);
            var track = new Rectangle(text.Left, text.Bottom - 5, Math.Max(0, text.Width), 3);
            using var trackBrush = new SolidBrush(Border);
            using var fillBrush = new SolidBrush(Accent);
            cell.Graphics.FillRectangle(trackBrush, track);
            cell.Graphics.FillRectangle(fillBrush, track.X, track.Y, (int)(track.Width * fraction), track.Height);
            text.Height -= 5;
        }
        Color color = cell.ColumnIndex == 7 ? download?.Status switch
        {
            "Finished" => Accent,
            "Error" => DesktopAppearance.Current.Error,
            "Paused" => DesktopAppearance.Current.Warning,
            _ => TextColor
        } : cell.ColumnIndex == 0 ? TextColor : Muted;
        TextRenderer.DrawText(cell.Graphics, cell.SubItem?.Text, jobs.Font, text, color,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private void ShowDownloadRoutes(string id, Point position)
    {
        Safe(() =>
        {
            var item = current?.Jobs.FirstOrDefault(job => job.Id == id);
            if (item is null || item.Status == "Finished") return;
            var menu = new OneShotMenu { MaximumSize = new Size(650, 530) };
            var auto = new ToolStripMenuItem(I18n.Get("Automatically via protected route", "79e1e01cc181")) { Checked = item.RequiredRoute is null };
            auto.Click += async (_, _) => await ChangeRoute(null);
            menu.Items.Add(auto);
            if (item.Kind == "torrent")
            {
                var second = new ToolStripMenuItem(I18n.Get("Second VPN route …", "6bee27359283"));
                second.Click += (_, _) => Safe(() => SelectSecondTorrentRoute(id, item.RequiredRoute ?? item.LastRouteId));
                menu.Items.Add(second);
            }
            ToolStripMenuItem? other = null;
            if (item.Kind is "torrent" or "usenet")
            {
                var diagnostic = new ToolStripMenuItem(I18n.Get("Check routes for this service …", "1431d1558c6b"));
                diagnostic.Click += (_, _) =>
                {
                    SettingsSection(I18n.Get("Service check", "67743abc7629"));
                };
                menu.Items.Add(diagnostic);
                menu.Items.Add(new ToolStripSeparator());
                other = new ToolStripMenuItem(I18n.Get("Other compatible routes", "c50ee99f0f9c"));
            }
            foreach (var route in engine.DownloadRouteOptions(id))
            {
                var destination = other is not null && route.Capability?.Confirmed != true ? other.DropDownItems : menu.Items;
                if (route.Id == Engine.DirectRoute && destination.Count > 0) destination.Add(new ToolStripSeparator());
                var option = new ToolStripMenuItem(RouteControls.Label(route))
                {
                    Checked = (item.RequiredRoute ?? item.LastRouteId) == route.Id,
                    ForeColor = RouteControls.TextColor(route, SystemColors.MenuText),
                    ToolTipText = route.Capability?.Detail ?? ""
                };
                option.Click += async (_, _) =>
                {
                    if (route.Offline) { Report(I18n.Get("This connection is not currently available.", "443666976a1a")); return; }
                    await ChangeRoute(route.Id);
                };
                destination.Add(option);
            }
            if (other?.DropDownItems.Count > 0) menu.Items.Add(other);
            else other?.Dispose();
            menu.Show(jobs, position);

            async Task ChangeRoute(string? selected)
            {
                try
                {
                    await engine.ChangeDownloadRoute(id, selected);
                    RefreshView();
                    Report(I18n.Get("Download connection saved.", "e85115d30376"));
                }
                catch (Exception error) { if (!IsDisposed) ShowError(error); }
            }
        });
    }

    private void ShowTorShare(string? jobId = null, string? path = null)
    {
        using var dialog = new TorShareWindow(engine, jobId, path);
        dialog.ShowDialog(this);
    }

    private async Task ShareDownload()
    {
        var job = current?.Jobs.FirstOrDefault(item => item.Id == Selected(jobs));
        if (job?.Status != "Finished" || !File.Exists(job.File)) return;
        try
        {
            var input = new LimeWireUploadReviewInput(null, job.Id);
            var preview = await engine.PreviewLimeWireUpload(input, CancellationToken.None);
            if (IsDisposed || MessageBox.Show(this, $"{preview.FileName} · {preview.Bytes:N0} Byte\n" +
                $"Route {preview.RouteId}\n\nCreate a LimeWire share?",
                "LimeWire", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            Report(I18n.Get("LimeWire upload is running …", "4d492e0d2368"));
            var file = await engine.UploadReviewedLimeWire(input with { ExpectedRevision = preview.Revision }, CancellationToken.None);
            Report(file.Link is null ? I18n.Get("Stored on LimeWire.", "f0a4f4be77a2") : I18n.Get("LimeWire release is stored.", "1f77f683260c"));
        }
        catch (Exception ex) when (ex is IOException or FormatException or HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or UnauthorizedAccessException)
        { Report(ex is OperationCanceledException ? I18n.Get("LimeWire operation interrupted or time limit reached.", "c86e7660a280") : ex.Message); }
        if (!IsDisposed) RefreshView();
    }

    private void ConfigureRoutes()
    {
        profiles.MultiSelect = true;
        profiles.OwnerDraw = true;
        profiles.DrawColumnHeader += WorkspaceStyle.Header;
        profiles.DrawSubItem += (_, args) =>
        {
            using var background = new SolidBrush(args.Item?.Selected == true ? Selection : profiles.BackColor);
            args.Graphics.FillRectangle(background, args.Bounds);
            var caption = Rectangle.Inflate(args.Bounds, -4, 0);
            TextRenderer.DrawText(args.Graphics, args.SubItem?.Text, profiles.Font, caption, profiles.ForeColor,
                TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        };
        var files = Button(I18n.Get("Importing profiles", "fa35d42d17cd"), primary: true);
        files.MinimumSize = new(167, 40);
        Decorate(files, "\uE710");
        files.Click += (_, _) => PickFiles();
        var clipboard = IconAction(I18n.Get("Import text", "001a851a9358"), "\uE77F");
        clipboard.Click += (_, _) => ImportText();
        var checks = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        checks.Items.Add(I18n.Get("Initial IP of selection", "a047df16c174"), null, async (_, _) => await MeasureTunnelSelection(false, true, false));
        checks.Items.Add(I18n.Get("Complete selection check", "a9e469c261e3"), null, async (_, _) => await MeasureTunnelSelection(true, true, true));
        checks.Items.Add(I18n.Get("Incoming peers are checking …", "08a5b5aa09a3"), null, (_, _) => CheckIncomingPeers());
        checks.Items.Add(I18n.Get("Checking further tunnels for sharing …", "6958cc6b5bcf"), null, (_, _) => CheckRecoveryProfiles());
        probeButton.Click += (_, _) => checks.Show(probeButton, new Point(0, probeButton.Height));
        var ping = Button("Ping");
        var speed = Button("Speedtest");
        ping.AccessibleDescription = speed.AccessibleDescription = I18n.Get("Checks the selected connections. Ctrl or switch for multiple selection.", "d1dfdaa4b520");
        ping.Click += async (_, _) => await MeasureSelection(false);
        speed.Click += async (_, _) => await MeasureSelection(true);
        async Task MeasureSelection(bool measureSpeed)
        {
            ping.Enabled = speed.Enabled = false;
            try { await MeasureTunnelSelection(measureSpeed, false, false); }
            finally { if (!IsDisposed) ping.Enabled = speed.Enabled = true; }
        }
        var deleteOffline = IconAction(I18n.Get("Remove offline profiles", "96a5a147bd48"), "\uE74D");
        deleteOffline.Click += (_, _) => Safe(() =>
        {
            if (MessageBox.Show(this, "Delete checked profiles from the list as unreachable?",
                "Remove offline profiles", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            engine.DeleteOffline();
            Report(I18n.Get("Offline profiles removed.", "84e98b4cef50"));
        });
        var free = Button(I18n.Get("More VPNs …", "987231a9867d"));
        free.Click += (_, _) => ShowPublicSources();
        var tor = IconAction(I18n.Get("Gate settings", "374dcca0a18e"), "\uE72E");
        tor.Click += (_, _) => ShowProtocol("Tor");
        var toggle = Button(I18n.Get("Activation of ▾", "f78b944c40c2"));
        var toggleMenu = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        toggleMenu.Items.Add(I18n.Get("Activate/Deactivate Selection", "31f3bc5550e4"), null, (_, _) => ToggleSelected());
        toggleMenu.Items.Add(I18n.Get("Activate accessible profiles", "a95d0f6f0245"), null, (_, _) => Safe(() =>
        {
            engine.EnableHealthy();
            Report(I18n.Get("Accessible profiles activated.", "0b448168c55e"));
        }));
        toggleMenu.Items.Add(I18n.Get("Links about selected connection …", "20107a26c12e"), null, (_, _) =>
        {
            if (Selected(profiles) is string id) AddLinks(id);
        });
        toggle.Click += (_, _) => toggleMenu.Show(toggle, new Point(0, toggle.Height));
        void ToggleSelected() => Safe(() =>
        {
            if (current?.Profiles.FirstOrDefault(profile => profile.Id == Selected(profiles)) is not ProfileView profile) return;
            var active = profile.Enabled || profile.TorrentOnly;
            engine.ProfileAction(profile.Id, active ? "disable" : "enable");
            Report(active ? I18n.Get("Profile deactivated.", "4821dde58e96") : I18n.Get("Profile activated.", "bba0eb2cd5e5"));
        });
        var remove = IconAction(I18n.Get("Remove selected profile", "f8aa1a1eed16"), "\uE711");
        remove.Click += (_, _) => Safe(() =>
        {
            if (Selected(profiles) is not string id) return;
            engine.ProfileAction(id, "remove");
            Report(I18n.Get("Profile removed.", "3e6c63338894"));
        });
        var export = IconAction(I18n.Get("Export and Profile Options", "7e3d7b9e8961"), "\uE8A7");
        var exportMenu = new ContextMenuStrip { Renderer = new AppearanceMenuRenderer() };
        exportMenu.Items.Add(I18n.Get("Rename profile …", "e50c210d2a04"), null, (_, _) =>
        {
            if (Selected(profiles) is string id) RenameTunnel(id);
        });
        exportMenu.Items.Add(I18n.Get("Country of origin for profile …", "cb0fc4417241"), null, (_, _) => Safe(() =>
        {
            if (current?.Profiles.FirstOrDefault(profile => profile.Id == Selected(profiles)) is not ProfileView chosen) return;
            var country = Prompt(I18n.Get("Country of origin of the profile", "62391241ff58"), I18n.Get("ISO country code such as de or auto for the flag in profile name", "820b12cf894a"), chosen.Country, false);
            if (country is not null) engine.ProfileCountry(chosen.Id, country);
        }));
        exportMenu.Items.Add(I18n.Get("Copy text", "572cb2041d35"), null, (_, _) => ExportProfile(saveToFile: false, native: false));
        exportMenu.Items.Add(I18n.Get("Password protection and QR code …", "651f3d2ea25e"), null, (_, _) => Safe(() =>
        {
            if (Selected(profiles) is not string id) return;
            using var window = new ProfileShareWindow(engine, id);
            window.ShowDialog(this);
        }));
        exportMenu.Items.Add(I18n.Get("Save as a file …", "f59bd33a2c7e"), null, (_, _) => ExportProfile(saveToFile: true, native: false));
        exportMenu.Items.Add(I18n.Get("Native Configuration as Text Copy", "77acca99543a"), null, (_, _) => ExportProfile(saveToFile: false, native: true));
        exportMenu.Items.Add(I18n.Get("Save native configuration …", "b2254db56f83"), null, (_, _) => ExportProfile(saveToFile: true, native: true));
        exportMenu.Items.Add(I18n.Get("IP use and protocol …", "923853a902dc"), null, (_, _) => Safe(() =>
        {
            if (Selected(profiles) is string id) ShowRouteUsage(id);
        }));
        profiles.MouseClick += (_, args) => Safe(() =>
        {
            var hit = profiles.HitTest(args.Location);
            if (args.Button == MouseButtons.Left && ModifierKeys == Keys.None && hit.Item is { SubItems.Count: > 5 } item && hit.SubItem == item.SubItems[5])
                ShowRouteUsage(item.Name);
        });
        var juicityPassword = exportMenu.Items.Add(I18n.Get("Juicity · Local proxy password …", "9077104260a4"), null, (_, _) => Safe(() =>
        {
            if (Selected(profiles) is string id) EditJuicityProxyPassword(id);
        }));
        var juicityUnderlay = exportMenu.Items.Add("Juicity · UDP-Underlay …", null, (_, _) => Safe(() =>
        {
            if (Selected(profiles) is string id) EditJuicityUnderlay(id);
        }));
        exportMenu.Opening += (_, _) => juicityPassword.Visible = juicityUnderlay.Visible =
            current?.Profiles.Any(profile => profile.Id == Selected(profiles) && profile.Type == "upstream/juicity") == true;
        export.Click += (_, _) => exportMenu.Show(export, new Point(0, export.Height));
        profiles.ContextMenuStrip = exportMenu;
        profiles.MouseUp += (_, args) => SelectContextRow(profiles, args);
        profiles.KeyDown += (_, key) =>
        {
            if (key.KeyData!=(Keys.Control|Keys.C))return;
            key.SuppressKeyPress = true;
            ExportProfile(saveToFile: false, native: false);
        };
        profiles.Groups.Add(manualTunnelGroup);
        tunnelFilter.PlaceholderText = I18n.Get("Filter profile, protocol, country, IP or source", "4fa9325c8d2d");
        tunnelFilter.Width = 310;
        tunnelFilter.TextChanged += (_, _) => { if (current is { } view) RefreshTunnelRows(view); };
        var folders = Button(I18n.Get("Groups ▾", "bbe4c8e8925c"));
        var groupsMenu = new ContextMenuStrip();
        groupsMenu.Items.Add(I18n.Get("All folding", "06b090be5a0a"), null, (_, _) => SetGroupState(profiles, true));
        groupsMenu.Items.Add(I18n.Get("All folding", "b2b294988fd9"), null, (_, _) => SetGroupState(profiles, false));
        groupsMenu.Items.Add(I18n.Get("Selection as Free", "00825fdb0f79"), null, (_, _) => ApplyTunnelTier(true));
        groupsMenu.Items.Add(I18n.Get("Selection as Premium", "05e1372d4715"), null, (_, _) => ApplyTunnelTier(false));
        groupsMenu.Items.Add(I18n.Get("Share source or group …", "dc4cc0717c7f"), null, (_, _) => ShareTunnelGroup());
        groupsMenu.Items.Add(I18n.Get("Share accessible exits …", "f12ff5c32bb8"), null, (_, _) => Safe(() =>
        {
            var ids = engine.Snapshot().Profiles.Where(profile => profile.Type != "tor" &&
                profile.Health == "Reachable" && profile.ExitAddress is not null).Select(profile => profile.Id).ToArray();
            if (ids.Length == 0) { Report(I18n.Get("No public outcomes have been checked yet.", "064a35ea28f8")); return; }
            using var shareWindow = new ProfileShareWindow(engine, ids, I18n.Get("Tested tunnel profiles", "9c734accc5d3"));
            shareWindow.ShowDialog(this);
        }));
        folders.Click += (_, _) => groupsMenu.Show(folders, new Point(0, folders.Height));
        var share = IconAction(I18n.Get("Share profiles", "c33769b7e9dc"), "\uE72D");
        share.Click += (_, _) => ShareTunnels();
        var recover = IconAction("Verbindungsfixer", "\uE90F");
        recover.Click += (_, _) => OpenRecovery();
        BuildPane(routes, profiles, profileEmpty, [files, clipboard, free, folders, share, recover, ping, speed, probeButton, tor, toggle, export, deleteOffline, remove],
            [tunnelFilter, tunnelCounts]);
    }

    private void ShowRouteUsage(string id)
    {
        using var window = new RouteUsageWindow(engine, id);
        window.ShowDialog(this);
    }

    private void ExportProfile(bool saveToFile, bool native) => Safe(() =>
    {
        if (Selected(profiles) is not string id) { Report(I18n.Get("Select a profile for export.", "61309d16f787")); return; }
        var export = engine.Export(id, !native);
        if (!saveToFile)
        {
            Clipboard.SetText(export.Text);
            Report(I18n.Get("Profile with access data is copied into the clipboard.", "7a1d9bde0ef3"));
            return;
        }
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(export.Name.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        using var dialog = new SaveFileDialog
        {
            Title = I18n.Get("Export profile with access data", "d4df918fbe6d"), DefaultExt = export.Extension.TrimStart('.'),
            Filter = $"{I18n.Get("Profile (*)", "1f9ced85b95f")}{export.Extension})|*{export.Extension}|All files|*.*",
            FileName = (name.Length > 0 ? name : I18n.Get("Profile", "e267d343821f")) + export.Extension
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dialog.FileName, export.Text);
        Report(I18n.Get("profile file stored.", "95c82da835aa"));
    });

    private async Task OpenProtectedProfile()
    {
        try
        {
            var text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : "";
            using var dialog = new Form();
            ServicesWindow.Style(dialog, I18n.Get("Opening a protected profile", "60ef88685e0d"), new Size(720, 205));
            var grid = ServicesWindow.Grid(dialog, 4);
            var content = Editor(text.StartsWith("MTDL1:", StringComparison.Ordinal) ? text : "");
            content.PlaceholderText = I18n.Get("Insert encrypted text or select file", "77b869dec609");
            var password = Editor("");
            password.UseSystemPasswordChar = true;
            password.MaxLength = 512;
            string? path = null;
            content.TextChanged += (_, _) => path = null;
            ServicesWindow.Row(grid, "Profiltext", content, 0);
            ServicesWindow.Row(grid, I18n.Get("Opening password", "9c7431bd3d0f"), password, 1);
            var choose = Button(I18n.Get("Select the file …", "b1897ca551d8"));
            choose.Click += (_, _) =>
            {
                using var pick = new OpenFileDialog { Filter = "Protected MultiTunnelDL profile|*.mtprofile", CheckFileExists = true };
                if (pick.ShowDialog(dialog) != DialogResult.OK) return;
                content.Text = Path.GetFileName(pick.FileName);
                path = pick.FileName;
            };
            grid.Controls.Add(choose, 1, 2);
            var open = Button(I18n.Get("Import", "b0b045d64b41"), true);
            ServicesWindow.Actions(dialog, grid, open, 3);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            Imported(path is null ? engine.ImportProtected(content.Text, password.Text) :
                await engine.ImportProtectedFile(path, password.Text, CancellationToken.None));
        }
        catch (Exception error) { ShowError(error); }
    }

    private void EditJuicityProxyPassword(string id)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Juicity · Local proxy", "96f536d82a0c"), new Size(640, 160));
        var grid = ServicesWindow.Grid(dialog, 3);
        var input = Editor("");
        input.UseSystemPasswordChar = true;
        input.MaxLength = 64;
        input.PlaceholderText = I18n.Get("Empty for Rust client. Password is used to use the Go client.", "c2a5d972cdec");
        ServicesWindow.Row(grid, I18n.Get("Local password", "1b7815b96f3e"), input, 0);
        ServicesWindow.Row(grid, I18n.Get("Server password", "82f7489a6149"), MakeLabel(I18n.Get("Stay in the imported profile.", "f1dad6cc474a"), Color.Silver), 1);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(dialog, grid, save, 2);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        engine.SetJuicityProxyPassword(id, input.Text);
        Report(input.Text.Length == 0 ? I18n.Get("Juicity uses the Rust client.", "e4f62805f5e2") : I18n.Get("Juicity uses the Go client with a local password.", "d96608136b6a"));
    }

    private void EditJuicityUnderlay(string id)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, "Juicity · UDP-Underlay", new Size(640, 173));
        var grid = ServicesWindow.Grid(dialog, 3);
        var choice = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        choice.Items.AddRange([I18n.Get("Adopt profile (standard)", "625a5fe9332d"), I18n.Get("Switch on", "a64f4d09eac1"), I18n.Get("Off", "f706464b923a")]);
        choice.SelectedIndex = engine.JuicityUnderlay(id).Option switch { "on" => 1, "off" => 2, _ => 0 };
        ServicesWindow.Row(grid, I18n.Get("Storage default", "d3781700fccf"), choice, 0);
        ServicesWindow.Row(grid, "", MakeLabel(I18n.Get("UDP Tracker and DHT use Underlay, which also unlocks SOCKS5 UDP.", "a79b87ba2cfd"), Color.Silver), 1);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(dialog, grid, save, 2);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        engine.SetJuicityUnderlay(id, choice.SelectedIndex switch { 1 => "on", 2 => "off", _ => "profile" });
        Report(I18n.Get("Preset for Juicity UDP Underlay.", "d65c323403b5"));
    }

    private static void BuildPane(Panel pane, ListView list, Label empty, Button[] buttons, Control[]? filters = null,
        TextBox? search = null)
    {
        var tableRow = filters is null ? 1 : 2;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = tableRow + 1, Margin = new(0) };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        if (filters is not null)
        {
            layout.RowStyles.Add(new(SizeType.AutoSize));
            var filterBar = Toolbar();
            filterBar.AutoSize = true;
            filterBar.WrapContents = true;
            filterBar.Controls.AddRange(filters);
            layout.Controls.Add(filterBar, 0, 1);
        }
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        var tools = Toolbar();
        tools.AutoSize = true;
        tools.WrapContents = true;
        tools.Padding = new(0, 6, 0, 9);
        if (search is not null) tools.Controls.Add(search);
        tools.Controls.AddRange(buttons);
        layout.Controls.Add(tools, 0, 0);
        var listFrame = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Margin = new(0) };
        listFrame.Controls.Add(list);
        empty.BackColor = Surface;
        empty.Font = new Font("Segoe UI Semibold", 11);
        listFrame.Controls.Add(empty);
        listFrame.Layout += (_, _) =>
        {
            empty.MaximumSize = new(Math.Max(100, listFrame.ClientSize.Width - 38), 0);
            var size = empty.GetPreferredSize(empty.MaximumSize);
            var center = new Point(Math.Max(12, (listFrame.ClientSize.Width - size.Width) / 2),
                Math.Max(42, (listFrame.ClientSize.Height - size.Height) / 2));
            if (empty.Location != center) empty.Location = center;
        };
        empty.BringToFront();
        layout.Controls.Add(listFrame, 0, tableRow);
        pane.Controls.Add(layout);
    }

    private void ShowPage(bool connections)
    {
        SelectWorkspace(connections ? profileNav : downloadNav, connections ? routes : downloads);
        if (connections && current is { } view) RefreshTunnelRows(view);
    }

    private static string DownloadDisplayStatus(DownloadItem job) => Engine.UsenetTaskPhase(job) switch
    {
        "extract-waiting" or "extracting" => "Downloading",
        "extract-failed" or "extract-password" or "extract-cancelled" => "Error",
        _ => job.Status
    };

    private static string DownloadStatusText(DownloadItem job)
    {
        var phase = Engine.UsenetPhaseLabel(Engine.UsenetTaskPhase(job));
        var error = job.Status == "Finished" ? job.Archive?.Error : job.Error;
        if (string.IsNullOrEmpty(error)) {
            int index=Array.IndexOf(TaskStates,job.Status);
            return phase ?? (index>=0?TaskLabels[index]:job.Status);
        }
        return phase is null ? error : $"{phase} · {error}";
    }

    private void RefreshView()
    {
        RefreshDht();
        var view = engine.Snapshot();
        NotifyCompletedDownloads(current, view);
        current = view;
        var apps = engine.Apps();
        var shares = engine.LimeWireStatus().Files.Where(file => file.JobId is not null).GroupBy(file => file.JobId!)
            .ToDictionary(group => group.Key, group => group.Last());
        var term = taskSearch.Text.Trim();
        var status = taskFilter > 0 ? TaskStates[taskFilter] : null;
        var downloads = view.Jobs.Where(job => DownloadDisplayStatus(job) != "Finished").ToArray();
        var counts = downloads.GroupBy(DownloadDisplayStatus).ToDictionary(group => group.Key, group => group.Count());
        for (int index = 0; index < taskFilters.Length; index++)
        {
            var count = index == 0 ? downloads.Length : counts.GetValueOrDefault(TaskStates[index]);
            taskFilters[index].Text = $"{TaskLabels[index]}  {count}";
            taskFilters[index].BackColor = index == taskFilter ? Selection : Surface;
            taskFilters[index].ForeColor = index == taskFilter ? Accent : Muted;
        }
        bool Matches(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
        var appRows = apps.Select(app => ($"app:{app.Route.Id}", new[]
        {
            app.Route.Name, app.Profile, app.Route.Port > 0 ? $"App · :{app.Route.Port}" : "System-VPN", "—", "—", Rate(app.BytesPerSecond), "", "", app.Status
        }));
        var visible = downloads.Where(job => (status is null || DownloadDisplayStatus(job) == status) &&
            (term.Length == 0 || Matches(Engine.TaskName(job)) || Matches(job.Host) || Matches(job.Id) || Matches(job.Url) ||
                Matches(job.Package ?? "") || Matches(job.Comment ?? "") || Matches(Engine.TaskCategory(job)) ||
                (job.ContentTags?.Any(Matches) ?? false))).ToArray();
        var byId = view.Profiles.ToDictionary(profile => profile.Id);
        UpdateRows(jobs, appRows.Concat(visible.Select(job => (job.Id, new[]
        {
            Engine.TaskName(job),
            RouteColumn(job), job.Host,
            view.JobRouteUsage.GetValueOrDefault(job.Id)?.Active.ToString() ?? "—",
            view.JobRouteUsage.GetValueOrDefault(job.Id)?.Completed24Hours?.ToString() ?? "—",
            job.BytesPerSecond > 0 ? $"{Bytes(job)} · {Rate(job.BytesPerSecond)}" : Bytes(job),
            shares.TryGetValue(job.Id, out var share) ? share.LinkCode ?? share.Link ?? I18n.Get("Uploaded", "9ed323d68644") : "",
            Engine.TaskCategory(job),
            job.Id == view.QueueStopAfter ? $"{DownloadStatusText(job)} · Stoppmarke" :
                job.Status == "Waiting" && job.NotBefore is DateTimeOffset date && date > DateTimeOffset.UtcNow ? $"Absence {date.ToLocalTime():g}" :
                DownloadStatusText(job)
        }))), progressColumn: 5);
        ArrangeDownloadRows(visible);
        if (torrentContents?.Visible == true) RefreshTorrentContents();
        if (routes.Visible) RefreshTunnelRows(view);
        if (publishingRows?.Visible == true) RefreshPublicationRows();
        queueButton.Text = view.Started ? I18n.Get("Waiting queue pause", "7610b27e9e96") : I18n.Get("Start queue", "4f0a352bdb48");
        queueButton.Glyph = view.Started ? "\uE769" : "\uE768";
        automaticIpButton.Text = view.Settings.AutomaticIpSwitches ? I18n.Get("Auto IP switch · On", "de63cbdceff6") : I18n.Get("Auto IP switch · Off", "fda82be3951c");
        downloadEmpty.Text = term.Length == 0 && status is null ? I18n.Get("Add links or drag a .torrent file here.", "24fad599a7c4") : I18n.Get("No suitable orders.", "ce5842d07296");
        downloadEmpty.Visible = jobs.Items.Count == 0;
        var active = counts.GetValueOrDefault(I18n.Get("Downloading", "9dd9e4204ba3"));
        var waiting = counts.GetValueOrDefault("Waiting");
        var done = view.Jobs.Length - downloads.Length;
        var privacy = view.Settings.UnsafeRouting ? I18n.Get("Routing exceptions released", "e2a3006b7696") : I18n.Get("Safe routing", "d24790de656b");
        summary.Text = $"{active} {I18n.Get("active ·", "e0489c1aa6ae")}   {waiting} {I18n.Get("Waiting ·", "4e347f58a5b6")}   {done} {I18n.Get("finished ·", "302a13e1cce7")}   {view.Profiles.Length} Profile   ·   {privacy}";
        if (transientUntil < DateTime.UtcNow) notice.Text = view.WaitingReason;

        string RouteColumn(DownloadItem job)
        {
            var routeId = job.Status == "Waiting" ? job.RequiredRoute : job.RequiredRoute ?? job.LastRouteId;
            string label = routeId == Engine.DirectRoute ? Engine.DirectName :
                routeId is string id && byId.TryGetValue(id, out var profile) ?
                    $"{Engine.RouteDisplayName(profile.Type, profile.Name, profile.SourceName, profile.Country)}" :
                    job.Route.Length > 0 ? job.Route : I18n.Get("Automatic", "4c2a3993c15d");
            if (view.JobRouteUsage.GetValueOrDefault(job.Id)?.Exit is string ip) label += $" · {ip}";
            return (job.AccountName is string account ? $"{account} · " : "") + label + (job.Status == "Finished" ? "" : " ▾");
        }
    }

    private void OpenAdaptiveHoster(string? host = null)
    {
        using var dialog = new AdaptiveHosterWindow(engine, host);
        dialog.ShowDialog(this);
    }

    private void ToggleAutomaticIp() => Safe(() =>
    {
        engine.SetAutomaticIpSwitches(!engine.AutomaticIpSwitches());
        RefreshView();
    });

    private void PromptAdaptiveHoster()
    {
        if (showingAdaptivePrompt || ActiveForm != this || WindowState == FormWindowState.Minimized || !engine.AutomaticIpSwitches()) return;
        var suggestion = engine.AdaptiveHostSuggestions().FirstOrDefault(item => !promptedAdaptiveHosts.Contains(item.Host));
        if (suggestion is null) return;
        promptedAdaptiveHosts.Add(suggestion.Host);
        showingAdaptivePrompt = true;
        try
        {
            if (MessageBox.Show(this, $"{I18n.Get("In case of", "5beeb16852ee")} {suggestion.Host} {I18n.Get("The download continued after the IP change.", "5e5aa0174eac")} " +
                I18n.Get("Do you want to check if a parallel or time limit applies?", "d06fc540eef0"), "Checking the hoster limit", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                OpenAdaptiveHoster(suggestion.Host);
        }
        finally { showingAdaptivePrompt = false; }
    }

    private void RefreshDht()
    {
        if (!torrentFlame.Enabled) return;
        var status = engine.TorrentDhtStatus(dhtRoute);
        dhtNodes.Text = status.Status == "disabled" ? I18n.Get("DHT from", "2b39da3caf08") :
            status.Nodes is int nodes ? $"DHT · {nodes} {I18n.Get("Nodes", "abcd860da1b5")}" : "DHT · —";
        torrentFlame.ForeColor = status.Status switch
        {
            "outbound" => Color.DarkOrange,
            "blocked" or "no-replies" => Color.Salmon,
            _ => Muted
        };
        torrentFlame.Text = status.Status == "outbound" ? "🔥︎" : "◉";
        torrentFlame.ToolTipText = dhtNodes.ToolTipText = status.Route is string name
            ? $"{name} · {status.Detail} {I18n.Get("Replies from the last 10 minutes are counted.", "07717600c2f9")}" : status.Detail;
    }

    private async Task CheckDht()
    {
        if (!torrentFlame.Enabled) return;
        var status = engine.TorrentDhtStatus(dhtRoute);
        if (status.Status is "disabled" or "blocked")
        {
            Report(status.Detail);
            return;
        }
        var routes = engine.TorrentDhtRoutes();
        if (routes.Length == 0)
        {
            Report(I18n.Get("No UDP-enabled app route available for BitTorrent.", "08fd0ad66ee9"));
            return;
        }
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("DHT test", "39e0c4d62196"), new Size(530, 130));
        var grid = ServicesWindow.Grid(dialog, 2);
        var choice = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended,
            DisplayMember = nameof(RouteServiceChoice.Name) };
        choice.Items.AddRange(routes);
        choice.AccessibleName = I18n.Get("Select up to three app routes", "4b58a39bb0d5");
        dialog.ClientSize = new Size(625, 225);
        grid.RowStyles[0] = new RowStyle(SizeType.Percent, 100);
        var preferred = Array.FindIndex(routes, item => item.Id == status.RouteId);
        choice.SelectedIndex = Math.Max(0, preferred);
        ServicesWindow.Row(grid, I18n.Get("App routes · Ctrl", "edd1319cba72"), choice, 0);
        var check = Button(I18n.Get("Check the knots", "1e829a54c6e4"), true);
        check.DialogResult = DialogResult.OK;
        ServicesWindow.Actions(dialog, grid, check, 1);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var selected = choice.SelectedItems.OfType<RouteServiceChoice>().Select(route => route.Id).ToArray();
        if (selected.Length == 0) return;
        torrentFlame.Enabled = dhtNodes.Enabled = false;
        dhtNodes.Text = I18n.Get("DHT is tested …", "f4463a2d1a5e");
        try
        {
            var results = await engine.CheckTorrentDhtRoutes(selected, CancellationToken.None);
            if (!IsDisposed)
            {
                dhtRoute = results.FirstOrDefault()?.RouteId;
                if (results.Length == 1) Report(results[0].Detail);
                else MessageBox.Show(this, string.Join(Environment.NewLine, results.Select(result =>
                    $"{result.Route ?? result.RouteId} · {result.Nodes?.ToString() ?? "—"} · {result.Detail}")),
                    "DHT-Routenvergleich", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception error) when (!IsDisposed) { ShowError(error); }
        finally
        {
            if (!IsDisposed)
            {
                torrentFlame.Enabled = dhtNodes.Enabled = true;
                RefreshDht();
            }
        }
    }

    private void EditRegion()
    {
        SettingsSection(I18n.Get("Region", "d3a008ef1335"));
    }

    private Form BuildRegionSettings()
    {
        var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Region and country of origin", "ca0a471024bd"), new Size(585, 285));
        var settings = engine.GetSettings();
        var rows = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new(14) };
        rows.ColumnStyles.Add(new(SizeType.Absolute, 168));
        rows.ColumnStyles.Add(new(SizeType.Percent, 100));
        rows.RowStyles.Add(new(SizeType.Absolute, 37));
        rows.RowStyles.Add(new(SizeType.Absolute, 37));
        rows.RowStyles.Add(new(SizeType.Absolute, 65));
        rows.RowStyles.Add(new(SizeType.Absolute, 40));
        var regions = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        var regionNames = RouteRegions.LocalRegions;
        regions.Items.Add(I18n.Get("Not yet established", "e246b5cb68c6"));
        regions.Items.AddRange(regionNames.Select(region => region.Code == "other" ? region.Name :
            $"{region.Name} ({region.Code})").Cast<object>().ToArray());
        regions.SelectedIndex = settings.RoutingRegionConfirmed ?
            Array.FindIndex(regionNames, region => region.Code == settings.RoutingRegion) + 1 : 0;
        var country = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        var countries = System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.SpecificCultures)
            .SelectMany(WorkspaceStyle.Regions)
            .Where(info => info.TwoLetterISORegionName.Length == 2 && info.TwoLetterISORegionName.All(char.IsAsciiLetter))
            .DistinctBy(info => info.TwoLetterISORegionName).OrderBy(info => info.DisplayName).ToArray();
        country.Items.Add(I18n.Get("Automatic", "4c2a3993c15d"));
        country.Items.AddRange(countries.Select(info => $"{info.DisplayName} ({info.TwoLetterISORegionName})").Cast<object>().ToArray());
        country.SelectedIndex = Array.FindIndex(countries, info =>
            info.TwoLetterISORegionName.Equals(settings.PreferredCountry, StringComparison.OrdinalIgnoreCase)) + 1;
        ServicesWindow.Row(rows, I18n.Get("Own region", "bd9ad835b872"), regions, 0);
        ServicesWindow.Row(rows, I18n.Get("Preferred output", "18326dd493fb"), country, 1);
        var hint = MakeLabel(I18n.Get("Until a region is defined, regional sources remain available; a regional election pauses lists for other target regions; global lists remain active.", "e551028cd72e"), Muted);
        hint.MaximumSize = new Size(525, 0);
        rows.Controls.Add(hint, 0, 2);
        rows.SetColumnSpan(hint, 2);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        save.Click += (_, _) => Safe(() =>
        {
            var value = engine.GetSettings();
            value.RoutingRegion = regions.SelectedIndex <= 0 ? "other" : regionNames[regions.SelectedIndex - 1].Code;
            value.RoutingRegionConfirmed = regions.SelectedIndex > 0;
            value.PreferredCountry = country.SelectedIndex <= 0 ? "" : countries[country.SelectedIndex - 1].TwoLetterISORegionName;
            engine.Configure(value);
            if (dialog.TopLevel) dialog.DialogResult = DialogResult.OK;
            else hint.Text = I18n.Get("Region and preferred country of origin are stored.", "6b092d68299d");
        });
        rows.Controls.Add(save, 1, 3);
        dialog.Controls.Add(rows);
        return dialog;
    }

    private static string Rate(double bytes) => bytes >= 1048576
        ? $"{bytes / 1048576:0.0} MiB/s" : $"{bytes / 1024:0.0} KiB/s";

    private static string Bytes(DownloadItem job)
    {
        if (job.Total is long length && length > 0) return $"{job.Bytes * 100.0 / length:0}%";
        if (job.Bytes >= 1048576) return $"{job.Bytes / 1048576.0:0.0} MiB";
        return job.Bytes > 0 ? $"{job.Bytes / 1024.0:0.0} KiB" : "—";
    }

    private static void UpdateRows(ListView list, IEnumerable<(string Id, string[] Cells)> rows,
        Func<string, ListViewGroup>? group = null, int progressColumn = -1)
    {
        list.BeginUpdate();
        try
        {
            string? focused = list.FocusedItem?.Name;
            var existing = list.Items.Cast<ListViewItem>().ToDictionary(item => item.Name);
            int position = 0;
            foreach (var (id, cells) in rows)
            {
                if (!existing.Remove(id, out var item))
                {
                    item = new ListViewItem(cells) { Name = id, ToolTipText = cells[^1] };
                    if (group is not null) item.Group = group(id);
                    if (id.StartsWith("app:", StringComparison.Ordinal))
                    {
                        item.BackColor = Color.FromArgb(27, 55, 93);
                        item.ForeColor = Color.FromArgb(221, 238, 255);
                    }
                    list.Items.Insert(position++, item);
                    continue;
                }
                if (item.Index != position)
                {
                    bool selected = item.Selected;
                    item.Remove();
                    list.Items.Insert(position, item);
                    item.Selected = selected;
                }
                position++;
                if (group is not null && item.Group != group(id)) item.Group = group(id);
                for (var index = 0; index < cells.Length; index++)
                {
                    if (item.SubItems[index].Text == cells[index]) continue;
                    // Only defer live progress. Status changes and completed rows are immediate.
                    if (index == progressColumn && item.SubItems[cells.Length - 1].Text == cells[^1] &&
                        (!list.Visible || !list.ClientRectangle.IntersectsWith(item.Bounds))) continue;
                    item.SubItems[index].Text = cells[index];
                }
                if (item.ToolTipText != cells[^1]) item.ToolTipText = cells[^1];
            }
            foreach (var stale in existing.Values) stale.Remove();
            if (focused is not null && list.FocusedItem?.Name != focused && list.Items[focused] is { } focus)
                focus.Focused = true;
        }
        finally { list.EndUpdate(); }
    }

    private static string? Selected(ListView list) => list.FocusedItem is { Selected: true } focus ? focus.Name :
        list.SelectedItems.Count == 0 ? null : list.SelectedItems[0].Name;

    private void JobAction(string action) => Safe(() =>
    {
        var ids = jobs.SelectedItems.Cast<ListViewItem>().Select(item => item.Name)
            .Where(id => !id.StartsWith("app:", StringComparison.Ordinal)).ToArray();
        if (ids.Length == 0)
        {
            if (action == "remove" && jobs.SelectedItems.Count == 1) AppAction(remove: true);
            return;
        }
        var result = engine.TaskBatchAction(ids, action);
        Report(result.Skipped.Length == 1 ? $"{result.Changed} {I18n.Get("adopted ·", "85bbc8e8650f")} {result.Skipped[0].Reason}" :
            $"{result.Changed} {I18n.Get("adopted ·", "85bbc8e8650f")} {result.Skipped.Length} {I18n.Get("Skipped", "9e74d819f75c")}");
    });

    private async void AddLinks(string? route = null)
    {
        try
        {
            var clipboard = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            string pasted = "";
            if (clipboard.Length <= 512 * 1024 && Engine.LooksLikePlaylist(clipboard)) pasted = clipboard;
            else if (clipboard.Length <= 512 * 1024)
            {
                var previews = clipboard.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(line => AresLink.IsLink(line) || FastTrackLink.IsPreviewLink(line));
                var supported = Engine.ParseIntakeText(clipboard, supportedOnly: true).Select(item => item.Value);
                pasted = string.Join(Environment.NewLine, previews.Concat(supported).Distinct(StringComparer.Ordinal).Take(500));
            }
            using var dialog = new NewDownloadWindow(pasted, engine.GetSettings().Folder, engine);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await ChooseDownloads(dialog.Inputs, route, batch: dialog.Options, checkLinks: dialog.CheckLinks,
                saveDefaultFolder: dialog.SaveFolder);
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }

    private bool intakeOpen;
    private async Task OpenFtpDirectory()
    {
        if (intakeOpen) return;
        var address = Prompt(I18n.Get("FTP or FTPS folder", "b62c118ab417"), I18n.Get("Enter the folder address with a final slash.", "a7f8e7414fa2"), "ftpes://", multiline: false);
        if (address is null) return;
        try
        {
            using var dialog = new FtpDirectoryWindow(engine, address.Trim());
            if (dialog.ShowDialog(this) == DialogResult.OK)
                await ChooseDownloads(dialog.SelectedFiles.Select(file => new DownloadInput(file.Url, Kind: "ftp")), dialog.RouteId);
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }

    private async Task RefreshCrawlInboxBadge()
    {
        if (scanningCrawlInbox) return;
        var settings = engine.CrawlInboxSettings();
        var automatic = engine.CrawlInboxAutoQueue();
        const string label = "Crawl job inbox …";
        if ((!settings.Badge && !automatic) || settings.Folder.Length == 0)
        {
            crawlInbox.Text = label;
            return;
        }

        scanningCrawlInbox = true;
        try
        {
            if (automatic) await Task.Run(() => engine.ImportCrawlInbox());
            if (!settings.Badge || IsDisposed) { if (!IsDisposed) crawlInbox.Text = label; return; }
            var entries = await Task.Run(engine.ScanCrawlInbox);
            if (!IsDisposed && engine.CrawlInboxSettings() == settings)
                crawlInbox.Text = entries.Length == 0 ? label : $"{I18n.Get("Crawljob entrance (", "04ff5cbf4e4f")}{(entries.Length == 100 ? "100+" : entries.Length.ToString())}) …";
        }
        catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (!IsDisposed && engine.CrawlInboxSettings() == settings) crawlInbox.Text = label;
        }
        finally { scanningCrawlInbox = false; }
    }

    private void ReceiveBrowserIntake()
    {
        if (!intakeOpen && Enabled && engine.TakeBrowserIntake() is { Length: > 0 } incoming)
            _ = OpenStagedIntake(incoming);

        async Task OpenStagedIntake(DownloadInput[] items)
        {
            try { await OpenIntake(items); }
            finally { engine.CompleteBrowserIntake(items); }
        }
    }

    private async Task ChooseDownloads(IEnumerable<DownloadInput> inputs, string? initialRoute = null, bool allowDlcKeyLookup = false,
        DownloadBatchOptions? batch = null, bool checkLinks = true, bool saveDefaultFolder = false)
    {
        if (intakeOpen) return;
        intakeOpen = true;
        try
        {
            var analysis = await engine.AnalyzeDownloads(inputs, CancellationToken.None, allowDlcKeyLookup);
            if (IsDisposed) return;
            if (analysis.UninspectedPageCount > 0 && MessageBox.Show(this,
                $"{I18n.Get("The crawl job contains", "801d409ed47a")} {analysis.UninspectedPageCount} {I18n.Get("Websites. MultiTunnelDL can search for download links via the allowed route and display the hits here for selection.", "e4a5680293c2")}",
                "Search Crawljob Websites", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                analysis = await engine.InspectCrawlPages(analysis, CancellationToken.None);
            if (IsDisposed) return;
            if (analysis.Downloads.Length == 0)
            {
                MessageBox.Show(this, analysis.UninspectedPageCount > 0 && analysis.Issues.Length == 0
                    ? I18n.Get("The web pages have been skipped. The crawl job does not contain any directly transferable downloads.", "8c0e9f40d08f")
                    : DownloadIntakeWindow.ImportIssues(analysis.Issues), I18n.Get("No new downloads", "3c68283659b7"));
                return;
            }
            using var dialog = new DownloadIntakeWindow(engine, analysis.Downloads, initialRoute, analysis.Issues, batch, checkLinks);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                ShowPage(false);
                RefreshView();
                Report(I18n.Get("Download connections saved. Duplicate entries skipped.", "894661f59fb0"));
                if (saveDefaultFolder && dialog.BatchFolder is { Length: > 0 } folder)
                    engine.Configure(engine.GetSettings() with { Folder = folder });
            }
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
        finally { intakeOpen = false; }
    }

    private void AssignWindowsApp()
    {
        using var dialog = new AppAssignmentWindow(engine);
        if (dialog.ShowDialog(this) == DialogResult.OK) { ShowPage(false); Report(I18n.Get("Stored app allocation.", "d165e61996a5")); }
    }

    private void AppAction(bool remove) => Safe(() =>
    {
        if (Selected(jobs) is not string key || !key.StartsWith("app:", StringComparison.Ordinal)) return;
        if (remove) engine.RemoveApp(key[4..]);
        else engine.LaunchApp(key[4..]);
        Report(remove ? I18n.Get("App proxy removed.", "a132f50a663b") : I18n.Get("App launched with local proxy.", "02371a50ec9a"));
    });

    private async void PickFiles()
    {
        using var dialog = new OpenFileDialog
        {
            Multiselect = true, Title = I18n.Get("Import profile files", "08a81b94d284"),
            Filter = "Profile files|*.conf;*.wg;*.ovpn;*.json;*.txt;*.mtbundle;*.npvt;*.npvs;*.npvo;*.npv4|All files|*.*"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) await ImportFiles(dialog.FileNames);
    }

    private async Task ImportFiles(string[] files)
    {
        using var options = new ProfileImportWindow(files);
        if (options.ShowDialog(this) != DialogResult.OK) return;
        try { Imported(await engine.ImportFiles(files, options.Result, options.NpvPassword)); }
        catch (Exception error) { ShowError(error); }
    }

    private void ImportText() => Safe(() =>
    {
        var value = Prompt(I18n.Get("Import profiles from text", "54184f1678ad"), I18n.Get("Insert proxy addresses or a profile configuration", "064f0bbf1ecd"),
            Clipboard.ContainsText() ? Clipboard.GetText() : "", multiline: true);
        if (value is null) return;
        using var options = new ProfileImportWindow([I18n.Get("Manual import", "fcfadfe1157d")]);
        if (options.ShowDialog(this) == DialogResult.OK)
            Imported(engine.Import([(value, I18n.Get("Manual import", "fcfadfe1157d"))], layout: options.Result));
    });

    private async void ImportSource()
    {
        var value = Prompt(I18n.Get("Import GitHub-Raw source", "8a8a1aa25ab0"), I18n.Get("HTTPS address of a profile list from raw.githubusercontent.com", "98c7cbb52405"), "", false);
        if (value is null) return;
        await ImportFromSource(value);
    }

    private async Task ImportFromSource(string value)
    {
        Report(I18n.Get("Profile list is loaded …", "58f21f854de8"));
        try { Imported(await engine.ImportSource(value)); }
        catch (Exception error) { ShowError(error); }
    }

    private void Imported(ImportResult result)
    {
        ShowPage(true);
        var text = $"{result.Added} Imported · {result.Duplicates} already existing";
        Report(text);
        if (result.Errors.Count > 0)
            MessageBox.Show(this, text + Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, result.Errors.Take(18)), I18n.Get("Import profiles", "89a1ff01562c"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task TestProfiles(string? id, Button button, bool exit = false)
    {
        button.Enabled = false;
        Report(I18n.Get("Check for accessibility …", "04e63eab1100"));
        try
        {
            await engine.Probe(id, exit);
            if (!IsDisposed) Report(I18n.Get("Connection check completed.", "b78b6ea818ab"));
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
        finally { if (!IsDisposed) button.Enabled = true; }
    }

    private void DragIn(object? sender, DragEventArgs args)
    {
        args.Effect = args.Data?.GetDataPresent(DataFormats.FileDrop) == true
            ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void Dropped(object? sender, DragEventArgs args)
    {
        if (args.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
        var metadata = files.Where(Engine.IsShellFile).ToArray();
        var profiles = files.Except(metadata).ToArray();
        if (profiles.Length > 0) await ImportFiles(profiles);
        if (metadata.Length > 0) await QueueMetadata(metadata);
    }

    private Task QueueMetadata(string[] files) => OpenIntake(files.Select(file => new DownloadInput(file, Local: true)).ToArray());

    private async Task OpenMetadataPicker()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "Download and search files|" + string.Join(';', Engine.ShellFileTypes.Select(extension => "*" + extension)),
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) await QueueMetadata(dialog.FileNames);
    }

    private void ShowTorrentCreator()
    {
        using var dialog = new TorrentCreatorWindow();
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Result is { } result)
            Report($"{I18n.Get("Torrent created ·", "a0c9b8d00723")} {result.Files} {I18n.Get("File(s) ·", "94fde54a3901")} {Path.GetFileName(result.Path)}");
    }

    private void SelectSecondTorrentRoute(string id, string? primary)
    {
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("MultiTunnelDL · Second torrent route", "16c85e73ef5c"), new Size(640, 168));
        var grid = ServicesWindow.Grid(dialog, 3);
        var routes = engine.DownloadRouteOptions(id).Where(route => !route.Offline && route.Id != Engine.DirectRoute && route.Id != primary)
            .Select(route => new RouteServiceChoice(route.Id, RouteControls.Label(route)))
            .Prepend(new("", I18n.Get("Off", "f0ce94502ed9"))).ToArray();
        var choice = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(RouteServiceChoice.Name) };
        choice.Items.AddRange(routes);
        choice.SelectedIndex = Math.Max(0, Array.FindIndex(routes, route => route.Id == engine.TorrentSecondRoute(id)));
        ServicesWindow.Row(grid, I18n.Get("Second VPN output", "97d3b78bf1eb"), choice, 0);
        var activity = MakeLabel("", Color.Silver);
        ServicesWindow.Row(grid, I18n.Get("Verified torrent data", "c0ce286fa9cd"), activity, 1);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        save.DialogResult = DialogResult.OK;
        ServicesWindow.Actions(dialog, grid, save, 2);
        var readOnly = engine.ListTasks().Any(job => job.Id == id && job.Status is "running" or "finished");
        choice.Enabled = save.Enabled = !readOnly;
        using var timer = new System.Windows.Forms.Timer { Interval = 650 };
        timer.Tick += (_, _) => RefreshActivity();
        RefreshActivity();
        timer.Start();
        if (dialog.ShowDialog(this) != DialogResult.OK || choice.SelectedItem is not RouteServiceChoice route) return;
        engine.SetTorrentSecondRoute(id, route.Id.Length == 0 ? null : route.Id);
        Report(I18n.Get("Second torrent route is stored.", "416c53108a7d"));

        void RefreshActivity()
        {
            var current = engine.TorrentRouteActivity(id);
            activity.Text = $"{I18n.Get("First route", "302f8cbfb2a1")} {current.PrimaryBytes / 1048576d:0.##} {I18n.Get("MiB · Second Route", "df4c49cef767")} {current.SecondaryBytes / 1048576d:0.##} MiB";
        }
    }

    private async Task OpenIntake(DownloadInput[] inputs)
    {
        foreach (var input in inputs.Where(IsBtSearch))
        {
            intakeOpen = true;
            try
            {
                if (MessageBox.Show(this, $"{I18n.Get("Search template ‘Search template’", "309635935505")}{Path.GetFileName(input.Value)}‘Take over?’", "BTSearch",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) continue;
                var source = await engine.ImportBtSearch(input.Value, CancellationToken.None);
                if (!IsDisposed) Report($"{I18n.Get("Search service ‘Looking service’", "6e62e823d9b2")}{source.Name}{I18n.Get("“ Added.”", "16080331a2cc")}");
            }
            catch (Exception error) when (!IsDisposed) { ShowError(error); }
            finally { intakeOpen = false; }
        }
        var downloads = inputs.Where(input => !IsBtSearch(input)).ToArray();
        if (IsDisposed || downloads.Length == 0) return;
        bool allowDlc = downloads.Any(IsDlc) &&
            MessageBox.Show(this, "DLC files require a key retrieval from the JDownloader service via the app route. Only the encrypted key block is transferred.",
                "Import DLC", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        downloads = downloads.Where(input => allowDlc || !IsDlc(input)).ToArray();
        if (downloads.Length > 0) await ChooseDownloads(downloads, allowDlcKeyLookup: allowDlc);

        static bool IsBtSearch(DownloadInput input) => input.Local &&
            input.Value.EndsWith(".btsearch", StringComparison.OrdinalIgnoreCase);
        static bool IsDlc(DownloadInput input) => input.Local &&
            input.Value.EndsWith(".dlc", StringComparison.OrdinalIgnoreCase);
    }

    private void EditSettings()=>SettingsSection(I18n.Get("Downloads", "d5fdc1af021e"));
    private void ShowProtocol(string first)=>SettingsSection(first=="Transfers"?"Bandwidth":first);

    private void ShowLinkInspectionHistory()
    {
        using var dialog = ServicesWindow.Dialog(I18n.Get("Link checks during the course", "909b5a91c9b5"), new Size(830, 410));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 135));
        layout.RowStyles.Add(new(SizeType.Absolute, 39));
        dialog.Controls.Add(layout);
        var history = CreateList((I18n.Get("Time", "74f24931f4dc"), 145), (I18n.Get("Origin", "da45a7c12edf"), 215), (I18n.Get("Destination", "f487ce396018"), 215), (I18n.Get("Result", "cd8e22cf7439"), 140));
        history.Dock = DockStyle.Fill;
        history.AccessibleName = I18n.Get("Stored link checks", "285ef1e8fd52");
        foreach (var item in engine.LinkInspectionHistory())
            history.Items.Add(new ListViewItem([item.FinishedAt.ToLocalTime().ToString("g"), item.Origin, item.Target ?? "—",
                item.StopCode ?? (item.Status == "download" ? "Download" : I18n.Get("Website", "f8691c7ba32e"))]) { Tag = item });
        var info = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        var actions = Toolbar(FlowDirection.RightToLeft);
        var close = Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        var copy = Button(I18n.Get("Copying document ID", "a1700c161072"));
        copy.Enabled = false;
        actions.Controls.AddRange([close, copy]);
        history.SelectedIndexChanged += (_, _) =>
        {
            var item = SelectedReceipt();
            copy.Enabled = item is not null;
            if (item is null) { info.Clear(); return; }
            var lines = new List<string>
            {
                $"Proof of proof {item.Id}",
                item.OpenedPath.Length > 0 ? string.Join(" → ", item.OpenedPath.Select(hop => hop.Label)) : item.RouteId ?? ""
            };
            if (item.Hops.Length == 0 && item.HttpStatuses.Length > 0) lines.Add($"HTTP {string.Join(" → ", item.HttpStatuses)}");
            foreach (var hop in item.Hops)
            {
                string kind = hop.Mechanism switch { "http-location" => I18n.Get("HTTP forwarding", "457e8e02af31"), "html-meta-refresh" => I18n.Get("HTML forwarding", "e19b3bafc6e0"), _ => "Zielantwort" };
                lines.Add($"HTTP {hop.Status} · {kind} · {hop.Origin}" + (hop.Destination is null ? "" : $" → {hop.Destination}"));
            }
            if (item.StoppedAt is { } stopped) lines.Add($"{I18n.Get("Test ended at", "58e60af8260a")} {stopped}");
            info.Lines = [.. lines];
        };
        copy.Click += (_, _) => { if (SelectedReceipt() is { } item) Safe(() => Clipboard.SetText(item.Id)); };
        layout.Controls.Add(history, 0, 0);
        layout.Controls.Add(info, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        dialog.CancelButton = close;
        dialog.ShowDialog(this);

        LinkInspectionReceipt? SelectedReceipt() => history.SelectedItems.Count == 1 ? history.SelectedItems[0].Tag as LinkInspectionReceipt : null;
    }

    private async Task InspectLink()
    {
        try
        {
            var entry = Prompt(I18n.Get("Check the forwarding link", "9f3b7cc478ec"), I18n.Get("Enter the URL.", "4c0a3353e2e0"),
                Clipboard.ContainsText() ? Clipboard.GetText() : "", false);
            if (string.IsNullOrWhiteSpace(entry)) return;
            var choices = engine.LinkInspectionRoutes(entry);
            if (choices.Length == 0)
            {
                Report(I18n.Get("For this link, no approved test route is currently available.", "8c7e9a709976"));
                return;
            }
            using var routeDialog = ServicesWindow.Dialog(I18n.Get("Route for link checking", "2150aacdc608"), new Size(590, 158));
            var fields = ServicesWindow.Grid(routeDialog, 3);
            var routes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
                DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = I18n.Get("Route for link checking", "534e51fb4345") };
            routes.Items.AddRange(choices);
            routes.SelectedIndex = 0;
            ServicesWindow.Row(fields, I18n.Get("Connection", "036781f17340"), routes, 0);
            var sameOrigin = new CheckBox { Text = I18n.Get("Limit to the same server and port", "dd90c5e03945"), AutoSize = true };
            ServicesWindow.Row(fields, I18n.Get("Transfers", "843c6d4692cb"), sameOrigin, 1);
            var check = Button(I18n.Get("Checking the link", "2a3cbe537be7"), true);
            ServicesWindow.Actions(routeDialog, fields, check, 2);
            check.Click += (_, _) => routeDialog.DialogResult = DialogResult.OK;
            if (routeDialog.ShowDialog(this) != DialogResult.OK || routes.SelectedItem is not RouteServiceChoice chosen) return;
            Report(I18n.Get("The transfer destination shall be checked …", "8a0fa0bb5bec"));
            string? route = chosen.Id == "local" ? null : chosen.Id;
            var preview = await engine.InspectLinkReport(entry, chosen.Id, sameOriginOnly: sameOrigin.Checked);
            if (IsDisposed) return;
            var action = preview.Download ? I18n.Get("Add destination file to the link collector?", "8e7e3bd775a4") : I18n.Get("Copying the destination link?", "89b271086039");
            var trace = preview.Steps.Select(step => step.Mechanism switch
            {
                "http-location" => $"HTTP {step.Status} · {step.Address}",
                "html-meta-refresh" => $"HTML forwarding · {step.Address}",
                _ => $"Target · HTTP {step.Status} · {step.Address}"
            });
            var detail = string.Join(Environment.NewLine, trace.Append($"Route · {chosen.Name}"));
            if (preview.InspectionSaved && preview.InspectionId is { } receipt) detail += Environment.NewLine + $"Proof · {receipt}";
            if (preview.OpenedPath.Length > 0) detail += Environment.NewLine + "Opened · " + string.Join(" → ", preview.OpenedPath.Select(hop => hop.Label));
            if (preview.ContentLength is long length) detail += Environment.NewLine + $"Size · {DownloadIntakeWindow.FormatSize(length)}";
            if (preview.StopDetail is { } reason)
            {
                Report(reason);
                if (preview.StoppedAt is { } stoppedAt) detail += Environment.NewLine + $"Termination of the {stoppedAt}";
                MessageBox.Show(this, detail + Environment.NewLine + Environment.NewLine + reason,
                    I18n.Get("Link verification ends", "ea22d20b747b"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Report(I18n.Get("Forwarding link checked.", "8d1009428d5a"));
            if (MessageBox.Show(this, detail + Environment.NewLine + Environment.NewLine + action,
                $"{I18n.Get("Target by destination", "2d93d463eac4")} {preview.Hops.Length} {I18n.Get("URL steps", "84deb94b4d63")}", MessageBoxButtons.YesNo, MessageBoxIcon.Information,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (preview.RouteRevision is { } revision) engine.RequireLinkPreviewRoute(chosen.Id, revision);
            if (preview.Download)
            {
                var reference = preview.HandoffReference ?? throw new IOException(I18n.Get("The objective tested cannot be adopted.", "81b59cb0c7da"));
                await ChooseDownloads([engine.LinkInspectionInput(new(Reference: reference))], route, checkLinks: false);
            }
            else { Clipboard.SetText(preview.Target); Report(I18n.Get("The destination link is copied.", "faaf66917553")); }
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }

    private async Task DiscoverPageLinks()
    {
        try
        {
            var entry = Prompt(I18n.Get("Search for download links", "6ac6dd576b0c"),
                I18n.Get("Enter HTTPS page. The app reads a single page on its allowed route and shows the found links to choose from.", "00454a8b4ceb"),
                Clipboard.ContainsText() ? Clipboard.GetText() : "", false);
            if (string.IsNullOrWhiteSpace(entry)) return;
            Report(I18n.Get("The page is searched for download links …", "1a107945cb7e"));
            var result = await engine.DiscoverPageLinks(entry);
            if (IsDisposed) return;
            if (result.Links.Length == 0)
            {
                Report(result.Truncated ? I18n.Get("The read page section does not contain any download links.", "7195088df5a0") : I18n.Get("No download links found.", "b097a10e6af5"));
                return;
            }
            Report(result.Truncated ? $"{I18n.Get("First", "b16899d45055")} {result.Links.Length} {I18n.Get("Download links to choose from.", "e0bfd30bddcc")}" : $"{result.Links.Length} {I18n.Get("Download links to choose from.", "e0bfd30bddcc")}");
            await ChooseDownloads(result.Links.Select(link => new DownloadInput(link.Url)));
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }

    private async Task CheckFile()
    {
        try
        {
            var url = Prompt(I18n.Get("Check file status", "291d08b7a75a"), I18n.Get("Enter the file link. The checker does not download a file.", "3aad77235c5b"),
                Clipboard.ContainsText() ? Clipboard.GetText() : "", false);
            if (string.IsNullOrWhiteSpace(url)) return;
            Report(I18n.Get("File status is checked …", "9c112e64f55b"));
            var result = await engine.CheckFileLink(url, null);
            if (IsDisposed) return;
            var status = result.Status switch
            {
                "available" => I18n.Get("Available", "3aa55273aef4"),
                "unavailable" => I18n.Get("Not available", "5db96a2a9332"),
                "not-a-file" => I18n.Get("No single file", "9efdaf1208c4"),
                "authentication" or "login-required" => I18n.Get("Notification required", "6638bb26a46e"),
                "password-required" => I18n.Get("Link Password Required", "a47a7f1c8ce7"),
                "rate-limited" => I18n.Get("Provider limit reached", "daaa2f52d8fb"),
                "waiting" => I18n.Get("Waiting on account or route", "a0848a27a0ec"),
                "access-denied" => I18n.Get("Access refused", "c4f507785665"),
                "temporarily-unavailable" => I18n.Get("Temporarily unavailable", "5a36f9496cb4"),
                "timeout" => I18n.Get("Time limit reached", "407e1a8d1790"),
                _ => "Unknown"
            };
            var profile = current?.Profiles.FirstOrDefault(profile => profile.Id == result.Route);
            List<string> lines = [$"Status · {status}", $"Route · {profile?.Name ?? result.Route ?? "Waiting"}"];
            if (result.Account is not null) lines.Add($"{I18n.Get("Account ·", "6a84c3a98ed2")} {result.Account}");
            if (result.Name is not null) lines.Add($"{I18n.Get("File name ·", "0f71695b434b")} {result.Name}");
            if (result.Length is long bytes) lines.Add($"{I18n.Get("Size ·", "76d400a83c6f")} {bytes:N0} Bytes");
            if (result.MediaType is not null) lines.Add($"{I18n.Get("File type ·", "5562835e8b21")} {result.MediaType}");
            if (result.Reason is not null) lines.Add(result.Reason);
            if (result.Failure?.RetryAt is { } retry) lines.Add($"{I18n.Get("Try again.", "25e1c57faee2")} {retry.ToLocalTime():g}.");
            Report($"{I18n.Get("File status ·", "7b4daac2bebc")} {status}");
            MessageBox.Show(this, string.Join(Environment.NewLine, lines), "File status", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }

    private string? Prompt(string title, string label, string initial, bool multiline)
    {
        using var form = new Form
        {
            Text = title, ClientSize = new(650, multiline ? 280 : 150), StartPosition = FormStartPosition.CenterParent,
            BackColor = Background, ForeColor = TextColor, Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false
        };
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(16), RowCount = 3, ColumnCount = 1 };
        panel.RowStyles.Add(new(SizeType.Absolute, 28));
        panel.RowStyles.Add(new(SizeType.Percent, 100));
        panel.RowStyles.Add(new(SizeType.Absolute, 48));
        form.Controls.Add(panel);
        panel.Controls.Add(MakeLabel(label, TextColor), 0, 0);
        var text = Editor(initial, multiline);
        panel.Controls.Add(text, 0, 1);
        var actions = Toolbar(FlowDirection.RightToLeft);
        var apply = Button(I18n.Get("Apply", "936378b371b9"), primary: true);
        apply.DialogResult = DialogResult.OK;
        var cancel = Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([apply, cancel]);
        panel.Controls.Add(actions, 0, 2);
        form.CancelButton = cancel;
        if (!multiline) form.AcceptButton = apply;
        form.ActiveControl = text;
        return form.ShowDialog(this) == DialogResult.OK ? text.Text.Trim() : null;
    }

    private DateTime transientUntil;

    private void Report(string text)
    {
        transientUntil = DateTime.UtcNow.AddSeconds(6);
        notice.Text = text;
        RefreshView();
    }

    private async void OpenJobEditor(Func<Task> action)
    {
        try { await action(); }
        catch(Exception error) when(error is not OutOfMemoryException){if(!IsDisposed)ShowError(error);}
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) { ShowError(error); }
    }

    private void ShowError(Exception error) =>
        MessageBox.Show(this, I18n.Display(error.Message), "MultiTunnelDL", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static ListView CreateList(params (string Label, int Width)[] columns)
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle, BackColor = Surface, ForeColor = TextColor, ShowItemToolTips = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable
        };
        foreach (var (label, width) in columns) list.Columns.Add(label, width);
        return list;
    }

    // Let actions wrap at the width of the viewport rather than measuring a
    // single unbounded row and pushing the final buttons outside the window.
    internal static void FitActions(Control viewport,params FlowLayoutPanel[] rows)
    {
        foreach(var row in rows){row.WrapContents=true;row.AutoSize=true;}
        void ResizeRows(){
            int available=viewport.ClientSize.Width-viewport.Padding.Horizontal-8;
            if(available<100)return;
            foreach(var row in rows)
                if(!row.IsDisposed && row.MaximumSize.Width!=available)
                    row.MaximumSize=new Size(available,0);
        }
        viewport.ClientSizeChanged+=(_,_)=>ResizeRows();
        ResizeRows();
    }

    internal static FlowLayoutPanel Toolbar(FlowDirection direction = FlowDirection.LeftToRight) =>
        new() { Dock = DockStyle.Fill, FlowDirection = direction, WrapContents = false, AutoSize = true, Margin = new(0) };

    internal static AccentButton Button(string text, bool primary = false)
    {
        var button = new AccentButton
        {
            Text = text, Primary = primary, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            BackColor = Surface, ForeColor = TextColor,
            Padding = new(12, 3, 12, 3), MinimumSize = new(0, 36), Margin = new(0, 2, 5, 2), Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        return button;
    }

    internal static Label MakeLabel(string text, Color color) => new() { Text = text, ForeColor = color, AutoSize = true };
    internal static TextBox Editor(string text, bool multiline = false) =>
        new() { Text = text, Dock = DockStyle.Fill, BackColor = Surface, ForeColor = TextColor,
            Multiline = multiline, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, BorderStyle = BorderStyle.FixedSingle };
}
