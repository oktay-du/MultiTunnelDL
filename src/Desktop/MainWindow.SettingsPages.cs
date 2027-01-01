using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void AddAiSettings(FlowLayoutPanel panel)
    {
        AddHeading(panel, I18n.Get("AI and data protection", "a47aa7411716"));
        var privacy=AiPreferences.Load();
        var onlineOff=new CheckBox{AutoSize=true,Name="disableOnlineAi",Checked=privacy.OnlineDisabled,
            Text=I18n.Get("Deactivate online AI functions", "553945d313ff"),AccessibleDescription=I18n.Get("Blocks Click to Do and Connection Diagnosis for AI services. Applies to this profile.", "659f6791eb36")};
        var localOff=new CheckBox{AutoSize=true,Name="disableLocalAi",Checked=privacy.LocalDisabled,
            Text=I18n.Get("Deactivate local AI functions", "52e400521794"),AccessibleDescription=I18n.Get("Blocks local suggestions, image comparison, freezes, zooming and text recognition.", "e6c2a059f4f4")};
        var note=new Label{AutoSize=true,MaximumSize=new Size(645,0),UseMnemonic=false};
        DesktopAccess.Status(note,"aiPrivacyStatus",I18n.Get("AI and data protection", "a47aa7411716"));
        panel.Controls.Add(onlineOff);
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(645,0),Text=I18n.Get("Blocks online AI and handover to Click to Do. Confirmed package downloads and local models remain separate.", "497d58b83f90")});
        panel.Controls.Add(localOff);
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(645,0),Text=I18n.Get("Blocks suggestions and local image analysis including Windows ML and OCR. Normal search and playback remain possible.", "dd5dd4428db8")});
        var parallel=new CheckBox{AutoSize=true,Name="parallelVideoAndText",Checked=privacy.ParallelVideoAndText,
            Text=I18n.Get("Allow text AI in parallel with video without image enhancement", "c0e132959444"),
            AccessibleDescription=I18n.Get("Switched off, the text AI releases the graphics memory for image improvement at video start.", "9d66bfb794c6")};
        panel.Controls.Add(parallel);
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(645,0),Text=
            I18n.Get("By default, a running model request ends at the start of the video, and after stopping, you can restart it. Improvement always takes priority. Windows voice control remains active.", "4d028fc5faea")});
        var detail=Button(I18n.Get("AI functions and prerequisites …", "ed1b56a5d0d0"));
        detail.Click+=(_,_)=>SettingsSection(I18n.Get("Windows AI", "0c6762cc613c"));
        panel.Controls.Add(note);
        var languageModels=Button(I18n.Get("Select or download the language model …", "7b930de1e8ff"));
        languageModels.Enabled=!localOff.Checked && !OfflineTestGuard.IsSealed;
        languageModels.Click+=(_,_)=>SettingsSection(I18n.Get("Language models", "ed9d298a9a5e"));
        panel.VisibleChanged+=(_,_)=>{if(panel.Visible)note.Text=PolicySummary();};
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(645,0),
            Text=I18n.Get("Jarvis automatically takes over the model choice for questions and summaries. Hermes is optional.", "dd1e76167dda")});
        panel.Controls.Add(languageModels);
        var studio=new CheckBox{AutoSize=true,Text=I18n.Get("Running GGUF Text Models with Unsloth Desktop", "7016fdf5f78c"),Checked=privacy.UseUnsloth,
            Enabled=false};
        var probe=Button(I18n.Get("Check Unsloth locally", "d198aed14cd4"));
        probe.Enabled=false;
        var jarvis=new CheckBox{AutoSize=true,Name="scheduleGpu",Checked=privacy.UsesScheduler,
            Text=I18n.Get("Single-row GPU orders via Jarvis (AI Suite)", "8a950f16ba08"),Enabled=!AiPreferences.ManagedGpu && !localOff.Checked};
        panel.Controls.Add(jarvis);
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(645,0),Text=
            I18n.Get("For Hermes, GGUF, local AI helpers, media and DirectX comparisons. Requires GPU planning on port 8091. Without any commitment, the original video remains active.", "d1e2d12c3776")});
        panel.Controls.Add(studio);
        panel.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(645,0),Text=
            I18n.Get("Only this PC · port 8888. If necessary, Unsloth Desktop opens and gets access to the selected model file. Windows AI, search models and multi-part packages use their own runtimes.", "a66ff115fc33")});
        var approval = new Label { AutoSize=true, MaximumSize=new Size(645,0), UseMnemonic=false,
            Name="sharedSetupV3Status" };
        bool checkingStudio = false;
        void RefreshApproval()
        {
            var config = LocalAiBridge.PythonConfiguration();
            approval.Text = config.Status.Approval switch
            {
                "approved" => I18n.Get("SharedSetup v3 · Python approved. Runtime not tested.", "eea446632b3a"),
                "invalid" => I18n.Get("SharedSetup v3 · Invalid approval. Python workers blocked.", "ddd8bef842b5"),
                "missing" => I18n.Get("SharedSetup v3 · No Python approval from v3. Python is optional.", "47403b47bf88"),
                _ => I18n.Get("SharedSetup v3 · Windows only.", "9883a0d177bb"),
            };
            studio.Enabled = !localOff.Checked && (config.Configured || privacy.UseUnsloth);
            probe.Enabled = !checkingStudio && !localOff.Checked && config.Configured && !OfflineTestGuard.IsSealed;
        }
        RefreshApproval();
        panel.VisibleChanged += (_,_) =>
        {
            if (!panel.Visible) return;
            RefreshApproval();
        };
        panel.Controls.Add(approval);
        panel.Controls.Add(probe);
        probe.Click+=async(_,_)=>{
            if(!LocalSessionGuard.SettingsAvailable)return;
            checkingStudio=true;
            probe.Enabled=false;
            try{
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var result=await GgufModels.ProbeStudio(limit.Token);
                if(!note.IsDisposed)note.Text=result;
            }catch(Exception e) when(e is not OutOfMemoryException) {
                if(!note.IsDisposed)note.Text=e is NotSupportedException?e.Message:I18n.Get("Unsloth unavailable. Desktop app and local AI check.", "f5059de366ee");
            }finally{checkingStudio=false; if(!probe.IsDisposed)RefreshApproval();}
        };
        panel.Controls.Add(detail);
        bool saving=false;
        void UpdatePrivacy(object? sender,EventArgs e){
            if(saving)return;
            try{
                saving=true;
                var latest=AiPreferences.Load();
                var choice=ReferenceEquals(sender,jarvis)?latest with{ScheduleGpu=jarvis.Checked}:
                    ReferenceEquals(sender,studio)?latest with{UseUnsloth=studio.Checked}:
                    ReferenceEquals(sender,parallel)?latest with{ParallelVideoAndText=parallel.Checked}:
                    latest with { OnlineDisabled=onlineOff.Checked,LocalDisabled=localOff.Checked };
                choice.Save();
                privacy=choice;
                note.Text=PolicySummary();
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                privacy=AiPreferences.Load();
                jarvis.Checked=privacy.UsesScheduler;
                onlineOff.Checked=privacy.OnlineDisabled;localOff.Checked=privacy.LocalDisabled;parallel.Checked=privacy.ParallelVideoAndText;studio.Checked=privacy.UseUnsloth;
                note.Text=(I18n.Get("Setting could not be saved.", "1d0fbd56bf2b") + " ")+PolicySummary();
            }
            finally{
                saving=false;
                languageModels.Enabled=!localOff.Checked && !OfflineTestGuard.IsSealed;
                jarvis.Enabled=!AiPreferences.ManagedGpu && !localOff.Checked;
                RefreshApproval();
            }
        }
        string PolicySummary()=>$"Online-KI {(privacy.OnlineDisabled?"gesperrt":"erlaubt")} · {TextModels.Label(privacy.TextModel)} {I18n.Get("· Local AI", "160f11e8ebd1")} {(privacy.LocalDisabled?"gesperrt":"erlaubt")}{I18n.Get("Changes apply immediately to new calls to this profile. Windows and other apps remain unchanged.", "9dbe95382b2c")}";
        note.Text=PolicySummary();
        onlineOff.CheckedChanged+=UpdatePrivacy;localOff.CheckedChanged+=UpdatePrivacy;
        jarvis.CheckedChanged+=UpdatePrivacy;
        parallel.CheckedChanged+=UpdatePrivacy;studio.CheckedChanged+=UpdatePrivacy;
        parallel.VisibleChanged+=(_,_)=>{
            if(!parallel.Visible || saving)return;
            saving=true;
            try{parallel.Checked=AiPreferences.Load().ParallelVideoAndText;}
            finally{saving=false;}
        };
    }

    private Control AppearanceSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var current = DesktopAppearance.Current;
        var modes = SettingsChoice(I18n.Get("Topic", "91e1f3ff65df"), DesktopTheme.All, Array.IndexOf(DesktopTheme.All, current.Theme));
        var colors = SettingsChoice("Akzentfarbe", ["Lila", I18n.Get("Blue", "8d55f705cf2b"), I18n.Get("Green", "995223df54c6")], current.Color switch { "blue" => 1, "green" => 2, _ => 0 });
        var palette = new Panel { Width = 200, Height = 74, AccessibleName = I18n.Get("Color Preview of the Selected Theme", "90bdee9ecf57") };
        palette.Paint += (_, args) =>
        {
            var sample = SelectedAppearance();
            args.Graphics.Clear(sample.Canvas);
            using var background = new SolidBrush(sample.Surface);
            using var accent = new SolidBrush(sample.Accent);
            using var outline = new Pen(sample.Border);
            var tile = new Rectangle(8, 8, palette.Width - 17, palette.Height - 17);
            args.Graphics.FillRectangle(background, tile);
            args.Graphics.DrawRectangle(outline, tile);
            args.Graphics.FillRectangle(accent, tile.X, tile.Y, 5, tile.Height);
            TextRenderer.DrawText(args.Graphics, "Downloads", Font, new Rectangle(21, 14, 150, 23), sample.Text);
            TextRenderer.DrawText(args.Graphics, I18n.Get("Tasks and progress", "7963d327d51a"), Font, new Rectangle(21, 35, 169, 22), sample.Muted);
        };
        modes.SelectedIndexChanged += (_, _) => { colors.Enabled = SelectedAppearance().CustomAccent; palette.Invalidate(); };
        colors.SelectedIndexChanged += (_, _) => palette.Invalidate();
        colors.Enabled = current.CustomAccent;
        AddHeading(panel, I18n.Get("Theme and colours", "abebafe9f39d"));
        panel.Controls.Add(SettingsRow(I18n.Get("Topic", "91e1f3ff65df"), modes));
        panel.Controls.Add(SettingsRow("Akzentfarbe", colors));
        panel.Controls.Add(SettingsRow(I18n.Get("Preview", "69337f6de914"), palette));
        var effect=new CheckBox{Text=I18n.Get("Matrix effect", "b06260560c32"),AutoSize=true,Name="matrixEffect",Checked=current.MatrixEffect,
            Enabled=current.Style=="matrix",MinimumSize=new Size(0,40)};
        panel.Controls.Add(effect);
        var hint=MakeLabel(I18n.Get("The drawing rain pauses at high load, minimized window, reduced movement and high contrast.", "c04f2d3e3084"),Muted);
        hint.MaximumSize=new Size(370,0);panel.Controls.Add(hint);
        void Apply(){
            effect.Enabled=SelectedAppearance().Style=="matrix";
            SetAppearance(SelectedAppearance() with{MatrixEffect=effect.Checked});
        }
        effect.CheckedChanged+=(_,_)=>Apply();
        modes.SelectedIndexChanged+=(_,_)=>Apply();
        colors.SelectedIndexChanged+=(_,_)=>Apply();
        return panel;

        DesktopAppearance SelectedAppearance() => DesktopAppearance.Current with
        {
            Style = ((DesktopTheme)modes.SelectedItem!).Id,
            Color = new[] { "purple", "blue", "green" }[colors.SelectedIndex]
        };

    }

    private Control GeneralSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var current = DesktopAppearance.Current;
        var notifications = new CheckBox { Text = I18n.Get("Show desktop notifications for downloads", "85b06feda514"),
            AutoSize = true, Checked = current.DownloadNotifications };
        var finished = new CheckBox { Text = I18n.Get("Download complete", "ca54622f0068"), AutoSize = true, Checked = current.NotifyFinished };
        var failed = new CheckBox { Text = I18n.Get("Download failed", "e29111b10e59"), AutoSize = true, Checked = current.NotifyFailed };
        var conflict = new CheckBox { Text = I18n.Get("Ask about file name conflicts", "d1291e8756a5"), AutoSize = true, Checked = current.NotifyConflict };
        var fileNames = new CheckBox { Text = I18n.Get("Show file names in notifications", "8d74b84e791f"), AutoSize = true, Checked = current.NotifyFileNames };
        CheckBox[] notificationOptions = [finished, failed, conflict, fileNames];
        notifications.CheckedChanged += (_, _) => UpdateNotificationOptions();
        UpdateNotificationOptions();
        var clipboard = new CheckBox { Text = I18n.Get("Suggest links from the clipboard", "cb1475aa2e09"),
            AutoSize = true, Checked = engine.GetSettings().ClipboardSuggestions };
        var startup = new CheckBox { Text = I18n.Get("Start MultiTunnelDL when I sign in to Windows", "2517d2e41792"),
            AutoSize = true, Checked = !OfflineTestGuard.IsSealed && Engine.StartsWithWindows() };
        var associations = Button(I18n.Get("Open default apps in Windows", "1dad99d8ab4b"));
        associations.Click += (_, _) => Safe(WindowsFileAssociations.OpenSettings);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var result = MakeLabel("", Muted);
        startup.Enabled=LocalUsers.Standard && !OfflineTestGuard.IsSealed;
        string[] languageCodes = ["en", "de", "tr", "ar"];
        var language = new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, Width=245,
            Name="uiLanguage", AccessibleName=I18n.Get("App language", "1dc699b05a3e") };
        language.Items.AddRange(["English", "Deutsch", "Türkçe", "العربية"]);
        language.SelectedIndex=Array.IndexOf(languageCodes,I18n.Language);
        panel.Controls.Add(SettingsRow(language.AccessibleName,language));
        panel.Controls.Add(MakeLabel(I18n.Get("Changes take effect after restart.", "1a6893f62e3e"),Muted));
        AddHeading(panel, I18n.Get("Controls and notifications", "d9d84336130a"));
        var assistance=Button(I18n.Get("Accessibility …    Ctrl+Shift+K", "797f21c04e88"));
        assistance.Click+=(_,_)=>SettingsSection(I18n.Get("Accessibility", "4e0b1087084f"));
        panel.Controls.Add(assistance);
        var keyHelp=Button(I18n.Get("Keyboard shortcuts …    F1", "0e2c4f1f3716"));
        keyHelp.Click+=(_,_)=>KeyboardCommands.Help(this);
        panel.Controls.Add(keyHelp);
        panel.Controls.Add(clipboard);
        panel.Controls.Add(SettingsRow(I18n.Get("Clipboard", "99a88a344519"), AppPresetMenu.Create(("ClipboardSuggestions",clipboard))));
        var history=Button(I18n.Get("Events, quiet hours and email …", "1347e2380e49"));
        history.Click+=(_,_)=>SettingsSection(I18n.Get("Notifications", "f7205df4f1e2"));
        panel.Controls.Add(history);
        panel.Controls.Add(notifications);
        foreach (var option in notificationOptions)
        {
            option.Margin = new Padding(24, 3, 3, 3);
            panel.Controls.Add(option);
        }
        AddHeading(panel, I18n.Get("Windows integration", "a2c174304419"));
        panel.Controls.Add(startup);
        panel.Controls.Add(associations);
        panel.Controls.Add(save);
        panel.Controls.Add(result);
        save.Click += (_, _) => Safe(() =>
        {
            engine.Configure(engine.GetSettings() with { ClipboardSuggestions = clipboard.Checked });
            if (!OfflineTestGuard.IsSealed && startup.Checked != Engine.StartsWithWindows())
                Engine.SetWindowsStartup(Application.ExecutablePath, startup.Checked);
            if (!clipboard.Checked) clipboardPrompt?.Close();
            SetAppearance(DesktopAppearance.Current with
            {
                DownloadNotifications = notifications.Checked,
                NotifyFinished = finished.Checked, NotifyFailed = failed.Checked, NotifyConflict = conflict.Checked,
                NotifyFileNames = fileNames.Checked
            });
            if(language.SelectedIndex>=0) I18n.SavePreference(languageCodes[language.SelectedIndex]);
            result.Text = I18n.Get("Saved.", "7f0867944b56");
        });
        return panel;

        void UpdateNotificationOptions()
        {
            foreach (var option in notificationOptions) option.Visible = notifications.Checked;
        }
    }

    private Control DownloadFolderSettings()
    {
        var settings = engine.GetSettings();
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new Padding(14, 4, 14, 14) };
        var folder = Editor(settings.Folder);
        folder.Dock = DockStyle.None;
        folder.Width = 410;
        var browse = Button(I18n.Get("Select the folder …", "72565d7ea192"));
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = folder.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        };
        var location = Toolbar();
        location.Dock = DockStyle.None;
        location.Controls.AddRange([folder, browse]);
        panel.Controls.Add(SettingsRow(I18n.Get("Download folder", "16914e774c42"), location));
        var parallel = new NumericUpDown { Minimum = 1, Maximum = 32, Value = settings.Parallel, Width = 100 };
        var perHost = new NumericUpDown { Minimum = 1, Maximum = 32, Value = settings.PerHost, Width = 100 };
        panel.Controls.Add(SettingsRow(I18n.Get("Simultaneous downloads", "03756befced9"), parallel));
        panel.Controls.Add(SettingsRow(I18n.Get("Parallelism", "a6ac5e126f39"), AppPresetMenu.Create(("Parallel",parallel))));
        panel.Controls.Add(SettingsRow("Limit pro Host", perHost));
        panel.Controls.Add(MakeLabel(I18n.Get("Host rules override the general limit for individual providers. format per line: domain=limit.", "49ddab2740d7"), Muted));
        var domains = Editor(string.Join(Environment.NewLine, settings.HostLimits.Select(rule => $"{rule.Key}={rule.Value}")), true);
        domains.Dock = DockStyle.None;
        domains.Size = new Size(540, 110);
        panel.Controls.Add(domains);
        var save = Button(I18n.Get("Save folder and queue", "ef10a2d0355b"), true);
        var result = MakeLabel("", Muted);
        save.Click += (_, _) => Safe(() =>
        {
            Dictionary<string, int> overrides = new(StringComparer.OrdinalIgnoreCase);
            foreach (var line in domains.Lines.Where(line => !string.IsNullOrWhiteSpace(line)))
            {
                var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length != 2 || !int.TryParse(pair[1], out var number))
                    throw new FormatException(I18n.Get("Enter host rules in the format domain=limit.", "fb0f5080a7e6"));
                var domain = Uri.CheckHostName(pair[0]) == UriHostNameType.Dns
                    ? new System.Globalization.IdnMapping().GetAscii(pair[0]) : pair[0];
                overrides[domain] = number;
            }
            engine.Configure(engine.GetSettings() with
            {
                Folder = folder.Text.Trim(), Parallel = (int)parallel.Value, PerHost = (int)perHost.Value, HostLimits = overrides
            });
            result.Text = I18n.Get("Saved.", "7f0867944b56");
        });
        panel.Controls.Add(save);
        panel.Controls.Add(result);
        return panel;
    }

    private Control VpnToolSettings() => new SettingsWindow(engine.GetSettings(), [],
        edited => engine.Configure(engine.GetSettings() with
        {
            ProbeUrl = edited.ProbeUrl, CorePath = edited.CorePath, XrayPath = edited.XrayPath,
            ProtocolToolsPath = edited.ProtocolToolsPath, TunnelDnsAddress = edited.TunnelDnsAddress,
            TunnelDnsName = edited.TunnelDnsName, RouteLogging = edited.RouteLogging, EndpointAddresses = edited.EndpointAddresses
        }), vpnToolsOnly: true)
    {
        TopLevel = false, FormBorderStyle = FormBorderStyle.None, Visible = true
    };

    private Control ConnectionSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new(18, 10, 18, 12) };
        AddHeading(panel, I18n.Get("Active Windows VPN adapter", "a6abadee499d"));
        var status = MakeLabel("", Muted);
        status.MaximumSize = new Size(685, 0);
        var launcher = MakeLabel("", Muted);
        launcher.MaximumSize = status.MaximumSize;
        var actions = Toolbar();
        actions.Width = 680;
        actions.Dock = DockStyle.None;
        var currentVpn = Button(I18n.Get("Protect current VPN adapters", "503bda258414"), true);
        var refresh = Button(I18n.Get("Update status", "c761bfb1ec27"));
        var feedback = MakeLabel("", Accent);
        feedback.MaximumSize = status.MaximumSize;
        actions.Controls.AddRange([currentVpn, refresh]);
        panel.Controls.Add(status);
        panel.Controls.Add(launcher);
        panel.Controls.Add(actions);
        panel.Controls.Add(feedback);
        refresh.Click += (_, _) => ReadStatus();
        panel.VisibleChanged += (_, _) => { if (panel.Visible) ReadStatus(); };
        currentVpn.Click += async (_, _) =>
        {
            currentVpn.Enabled = refresh.Enabled = false;
            try
            {
                var network = HostVpn.Status();
                var vpn = HostVpn.SelectAdapter(network, "auto", "", network.ExcludedAdapters, false)
                    ?? throw new IOException(I18n.Get("Windows does not currently report an active VPN as an Internet route.", "2e7dd90c73bd"));
                var executable = Path.Combine(AppContext.BaseDirectory, "multitunneldl-cli.exe");
                if (!File.Exists(executable)) throw new IOException("The Windows package lacks multitunneldl-cli.exe.");
                var info = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                info.ArgumentList.Add("host-vpn");
                info.ArgumentList.Add("protect-current");
                info.ArgumentList.Add(vpn.Id);
                feedback.Text = I18n.Get("Confirm Windows administrator query for the MultiTunnelDL program filter.", "f9936a959645");
                using var process = Process.Start(info) ?? throw new IOException(I18n.Get("Windows could not start the program filter.", "120f69a2f8c6"));
                await process.WaitForExitAsync();
                if (IsDisposed) return;
                if (process.ExitCode != 0) throw new IOException(I18n.Get("Windows could not activate the program filter.", "e2b89a679c89"));
                var applied = HostVpn.Status();
                if (!applied.ProtectionInstalled || applied.AdapterId != vpn.Id || !applied.RoutesThroughSelection)
                    throw new IOException(I18n.Get("Windows still reports the current VPN adapter without an active MultiTunnelDL filter.", "8d4167bcc148"));
                feedback.Text = $"{I18n.Get("Program filter for", "6913c3f69851")} {vpn.Name} aktiviert.";
                engine.RefreshHostNetwork();
            }
            catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
            { if (!IsDisposed) feedback.Text = I18n.Get("Windows administrator query canceled.", "7f95d00fe745"); }
            catch (Exception error) when (error is IOException or FormatException or System.ComponentModel.Win32Exception)
            { if (!IsDisposed) feedback.Text = I18n.Display(error.Message); }
            finally
            {
                if (!IsDisposed)
                {
                    refresh.Enabled = true;
                    ReadStatus();
                }
            }
        };
        ReadStatus();
        return panel;

        void ReadStatus()
        {
            if(OfflineTestGuard.IsSealed){
                status.Text=I18n.Get("Offline test · Windows network status not queried.", "f7fc36518a39");
                currentVpn.Enabled=refresh.Enabled=false;
                return;
            }
            engine.RefreshHostNetwork();
            var app = engine.LauncherVpnStatus();
            status.Text = engine.HostVpnSummary();
            launcher.Text = app.ProfileId.Length == 0 ? I18n.Get("App VPN: no separate profile chosen.", "6cc6d2abf570") :
                $"App-VPN: {app.Name ?? app.ProfileId} · {app.Status}";
            try
            {
                var network = HostVpn.Status();
                var vpn = HostVpn.SelectAdapter(network, "auto", "", network.ExcludedAdapters, false);
                currentVpn.Enabled = refresh.Enabled && vpn is not null;
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
            { currentVpn.Enabled = false; feedback.Text = I18n.Display(error.Message); }
        }
    }

    private Control HttpSessionSettingsPage()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var hint = MakeLabel(I18n.Get("For a file host with login, you can save the cookie header of an existing session, which is only valid for HTTPS downloads on the registered host and port via an app route.", "e8caf2a9fdbd"), Muted);
        hint.MaximumSize = new Size(640, 0);
        panel.Controls.Add(hint);
        var origin = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 405, AccessibleName = I18n.Get("HTTPS address of the file host", "44c35cf03c77") };
        var cookie = Editor("");
        cookie.Dock = DockStyle.None;
        cookie.Width = 405;
        cookie.UseSystemPasswordChar = true;
        cookie.PlaceholderText = I18n.Get("name=value; other_cookie=value", "3b6a1bc2e73d");
        panel.Controls.Add(SettingsRow(I18n.Get("HTTPS address", "e9a0a82df908"), origin));
        panel.Controls.Add(SettingsRow(I18n.Get("Session cookie", "c76dfab46944"), cookie));
        var actions = Toolbar();
        actions.Dock = DockStyle.None;
        var save = Button(I18n.Get("Save the session", "16e05a8c9060"), true);
        var remove = Button(I18n.Get("Remove the session", "e7073b73758a"));
        actions.Controls.AddRange([save, remove]);
        panel.Controls.Add(actions);
        var status = MakeLabel("", Muted);
        panel.Controls.Add(status);
        save.Click += (_, _) => SaveSession(removeOnly: false);
        remove.Click += (_, _) => SaveSession(removeOnly: true);
        origin.SelectedIndexChanged += (_, _) => cookie.Clear();
        Fill("");
        return panel;

        void Fill(string address)
        {
            origin.Items.Clear();
            origin.Items.AddRange(engine.HttpDownloadSessionOrigins());
            origin.Text = address;
        }

        void SaveSession(bool removeOnly)
        {
            try
            {
                var address = origin.Text.Trim();
                if (removeOnly)
                    status.Text = engine.RemoveHttpDownloadSession(address) ? I18n.Get("Removed session.", "715bf488af1a") : I18n.Get("No session is stored for this address.", "8a2b0e2f9a1f");
                else
                {
                    engine.SaveHttpDownloadSession(address, cookie.Text);
                    status.Text = I18n.Get("Session stored locally.", "b69bf085287e");
                }
                Fill(removeOnly ? "" : address);
                cookie.Clear();
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { status.Text = I18n.Display(error.Message); }
        }
    }

    private Control FtpTransferSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 12) };
        var enabled = new CheckBox { Checked = engine.GetSettings().FtpResume, AutoSize = true,
            Text = I18n.Get("Continue interrupted FTP and FTPS downloads", "8ac4b2a736a0") };
        var note = MakeLabel(I18n.Get("To continue, the server must report the same file size and change time and accept the byteoffset, otherwise the download will start from zero again.", "c92ab89e717e"), Muted);
        note.MaximumSize = new Size(620, 0);
        var save = Button(I18n.Get("Save FTP settings", "ac05bbb00cdb"), true);
        var status = MakeLabel("", Accent);
        save.Click += (_, _) => Safe(() =>
        {
            engine.Configure(engine.GetSettings() with { FtpResume = enabled.Checked });
            status.Text = I18n.Get("FTP settings are stored.", "8d856772cc13");
        });
        panel.Controls.AddRange([enabled, note, save, status]);
        return panel;
    }

    private Control Ed2kSettingsPage()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var current = engine.GetSettings();
        AddHeading(panel, I18n.Get("eD2k and Kad", "7ebb9d1740bc"));
        var enabled = new CheckBox { Checked = current.Ed2kDownloads, AutoSize = true,
            Text = I18n.Get("Allow eD2k and Kad over protected routes", "b4bd6a4a29ec") };
        var hostVpn = new CheckBox { Checked = current.Ed2kUseHostVpn, AutoSize = true,
            Text = I18n.Get("Standard way for downloads and lists · filtered Windows VPN instead of app VPN", "19fdcec78a56") };
        var hint = MakeLabel(I18n.Get("MultiTunnelDL loads files under 4 GiB and checks the file hash before saving. If the link contains a part hash set, the download can continue on verified parts.", "7ed6af295021"), Muted);
        hint.MaximumSize = new Size(640, 0);
        panel.Controls.AddRange([enabled, hostVpn, hint]);
        var access=current.Ed2kAccess??new Ed2kAccess(false,false,false,false,false,false);
        CheckBox Switch(string text,bool value)
        {
            var control=new CheckBox{AutoSize=true,Text=text,Checked=value};
            panel.Controls.Add(control);
            return control;
        }
        ComboBox PathChoice(string role,bool? host)
        {
            var box=new ComboBox{Width=410,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=(I18n.Get("VPN for", "1e62952418df") + " ")+role};
            box.Items.AddRange([role+(" " + I18n.Get("· Adopt standard route", "41c99431fb8c")),role+(" " + I18n.Get("· App VPN only", "80c512669553")),role+(" " + I18n.Get("· Only filtered Windows VPN", "bb33153c38c2"))]);
            box.SelectedIndex=host==null?0:host.Value?2:1;
            panel.Controls.Add(box);
            return box;
        }
        static bool? HostChoice(ComboBox box)=>box.SelectedIndex switch{1=>false,2=>true,_=>null};
        AddHeading(panel,I18n.Get("Search", "a4f2922e2d95"));
        var searchServers=Switch(I18n.Get("Searching Servers for Files (TCP)", "32731d18d964"),access.SearchServers);
        var searchKad=Switch(I18n.Get("Search Kad for files (protected UDP)", "6290c5ee9ebd"),access.SearchKad);
        var searchPath=PathChoice(I18n.Get("Search", "a4f2922e2d95"),access.SearchHost);
        AddHeading(panel,I18n.Get("Download and reception", "c1828b45d9ba"));
        var transfer=Switch(I18n.Get("Download files via eD2k", "ca2c11f1acfc"),access.Download);
        var resolveServers=Switch(I18n.Get("Finding more download sources via servers", "8100e1d23236"),access.ResolveServers);
        var resolveKad=Switch(I18n.Get("Find more download sources via Kad (protected UDP)", "25e9639a7dc2"),access.ResolveKad);
        var receive=Switch(I18n.Get("Allow manual reception for own releases", "ae40fcdb6f30"),access.Receive);
        var receivePath=PathChoice(I18n.Get("Receiving", "8e6e9ad4d24a"),access.ReceiveHost);

        AddHeading(panel, "Quellensuche");
        var discovery = MakeLabel(I18n.Get("Retrieve servers and Kad starting nodes via the standard route or import them locally. 16 contacts are possible per list. Saving does not start reception and does not open ports.", "c240250f5371"), Muted);
        discovery.MaximumSize = new Size(640, 0);
        panel.Controls.Add(discovery);
        var servers = AddAddresses("eD2k-Server (TCP)", current.Ed2kServers);
        var nodes = AddAddresses("Kad-Startknoten (UDP)", current.Ed2kKadNodes);
        var save = Button(I18n.Get("Save eD2k settings", "e723585fbef9"), true);
        var status = MakeLabel("", Muted);
        var check = Button(I18n.Get("Checking eD2k server (TCP)", "4d2706af9448"));
        var checkKad = Button(I18n.Get("Testing Kad (UDP)", "e09b2e0f895c"));
        check.Click += async (_, _) => await ProbeNetwork(kad: false);
        checkKad.Click += async (_, _) => await ProbeNetwork(kad: true);
        async Task ProbeNetwork(bool kad)
        {
            check.Enabled = checkKad.Enabled = false;
            status.Text = $"{(kad ? "Kad-UDP" : "eD2k-TCP")} {I18n.Get("is checked via the stored VPN route …", "6b549c025177")}";
            try
            {
                var probe = await engine.CheckEd2kNetwork(CancellationToken.None, checkTcp: !kad, checkKad: kad);
                if (!status.IsDisposed)
                    status.Text = kad ? !probe.KadAvailable ? I18n.Get("This VPN route does not have a protected Kad UDP channel.", "260aff443e37")
                        : probe.UdpAttempted == 0 ? I18n.Get("No Kad starting nodes are stored.", "60d648ca99f6")
                        : $"Kad-UDP · {probe.Udp}/{probe.UdpAttempted} Answers"
                        : probe.TcpAttempted == 0 ? I18n.Get("There are no eD2k servers stored.", "7fd12f64479e") : $"eD2k-TCP · {probe.Tcp}/{probe.TcpAttempted} {I18n.Get("Answers", "12dfc0a34c26")}";
            }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or OperationCanceledException)
            {
                if (!status.IsDisposed) status.Text = I18n.Display(error.Message);
            }
            finally { if (!check.IsDisposed) check.Enabled = checkKad.Enabled = true; }
        }
        status.MaximumSize = new Size(640, 0);
        var fetch = Button(I18n.Get("Loading server list via VPN", "ad7d3fdb7840"));
        var fetchKad = Button(I18n.Get("Loading Kad List via VPN", "5d5cc067799f"));
        fetch.Click += async (_, _) => await FetchList(false);
        fetchKad.Click += async (_, _) => await FetchList(true);
        async Task FetchList(bool kad)
        {
            fetch.Enabled = fetchKad.Enabled = false;
            status.Text = (kad ? I18n.Get("Kad list", "465d950a770a") : I18n.Get("Server list", "0fdeb785f384")) + (" " + I18n.Get("is loaded via the selected VPN route …", "3c654301b77c"));
            try
            {
                var lists = await engine.FetchEd2kBootstrapLists(CancellationToken.None, hostVpn.Checked, !kad, kad);
                if (panel.IsDisposed) return;
                MergeContacts(kad, kad ? lists.Nodes : lists.Servers, kad ? lists.KadReview : lists.TcpReview);
            }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or OperationCanceledException)
            {
                if (!status.IsDisposed) status.Text = error.Message + (" " + I18n.Get("Keep the previous selection.", "2675732014c3"));
            }
            finally { if (!fetch.IsDisposed) fetch.Enabled = fetchKad.Enabled = true; }
        }
        void MergeContacts(bool kad, string[] addresses, Ed2kContactMerge? parsed=null)
        {
            var box = kad ? nodes : servers;
            try
            {
                var plan = Ed2kContactMerge.Create(box.Text, addresses, kad);
                if (plan.Added > 0) box.Lines = plan.Addresses;
                status.Text = (kad ? "Kad" : "Server") + $" · {plan.Addresses.Length}/16 · {plan.Added} {I18n.Get("new ·", "cfe95185361b")} " +
                    $"{plan.Duplicates+(parsed?.Duplicates ?? 0)} doubled · {plan.Invalid+(parsed?.Invalid ?? 0)} invalid · " +
                    $"{plan.Excess+(parsed?.Excess ?? 0)} {I18n.Get("above the limit.", "8954013f4719")} " +
                    (plan.Added > 0 ? I18n.Get("Only save takes over the selection.", "aee6f02b7e19") : I18n.Get("Selection unchanged.", "5f7c426a255a"));
            }
            catch (FormatException error) { status.Text = error.Message + (" " + I18n.Get("Entry unchanged.", "d5fe8c69148a")); }
        }
        var importServers = Button(I18n.Get("Take over server from server.met …", "ad4f50258b55"));
        importServers.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "eD2k-Serverliste (*.met)|*.met" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var review = await Engine.ReviewLocalSourceFile(picker.FileName);
                if (panel.IsDisposed || !Path.GetExtension(picker.FileName).Equals(".met", StringComparison.OrdinalIgnoreCase)) return;
                var addresses = LocalSourceReviewWindow.Choose(this, review, false);
                if (addresses is not { Length: > 0 } || panel.IsDisposed) return;
                MergeContacts(false, addresses);
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                if (!status.IsDisposed) status.Text = I18n.Display(error.Message);
            }
        };
        var import = Button(I18n.Get("Kad nodes from DAT or JSON …", "b7d135081101"));
        import.Click += async (_, _) =>
        {
            using var picker = new OpenFileDialog { Filter = "Kad-Kontakte (nodes.dat, kad-contacts.json)|*.dat;*.json", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var review = await Engine.ReviewLocalSourceFile(picker.FileName);
                if (nodes.IsDisposed || Path.GetExtension(picker.FileName).ToLowerInvariant() is not (".dat" or ".json")) return;
                if(!review.Format.StartsWith("Kad · ",StringComparison.Ordinal))
                    throw new FormatException(I18n.Get("For Ares-DHT, open the Ares settings. Kad uses a different format.", "30a4358c3477"));
                var addresses = LocalSourceReviewWindow.Choose(this, review, false);
                if (addresses is not { Length: > 0 } || nodes.IsDisposed) return;
                MergeContacts(true, addresses);
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                if (!status.IsDisposed) status.Text = I18n.Display(error.Message);
            }
        };
        var shares = Button(I18n.Get("eD2k shares …", "7848f481c819"));
        shares.Click += (_, _) => SettingsSection(I18n.Get("eD2k shares", "b6298e453eff"));
        var file = Button(I18n.Get("Check the local file …", "992064c65889"));
        file.Click += (_, _) =>
        {
            using var check = new Ed2kFileWindow();
            check.ShowDialog(this);
        };
        save.Click += (_, _) => Safe(() =>
        {
            var settings = engine.GetSettings();
            settings.Ed2kDownloads = enabled.Checked;
            settings.Ed2kUseHostVpn = hostVpn.Checked;
            settings.Ed2kAccess=new(searchServers.Checked,searchKad.Checked,transfer.Checked,
                resolveServers.Checked,resolveKad.Checked,receive.Checked,HostChoice(searchPath),HostChoice(receivePath));
            settings.Ed2kServers = servers.Text;
            settings.Ed2kKadNodes = nodes.Text;
            engine.Configure(settings);
            status.Text = I18n.Get("eD2k settings are stored.", "1fe985fedce0");
        });
        var fromServers = Button(I18n.Get("Stored server lists …", "827505d1aca4"));
        var fromKad = Button(I18n.Get("Saved Kad lists …", "b18ce3814d8d"));
        fromServers.Click += async (_,_) =>
        {
            var picked = await LocalSourceLibraryWindow.ShowSources(this,engine,"eD2k-Server");
            if (!panel.IsDisposed && picked != null) MergeContacts(false, picked);
        };
        fromKad.Click += async (_,_) =>
        {
            var picked = await LocalSourceLibraryWindow.ShowSources(this,engine,I18n.Get("Kad · Contact", "4f960ff3383e"));
            if (!panel.IsDisposed && picked != null) MergeContacts(true, picked);
        };
        panel.Controls.AddRange([fromServers, fromKad, fetch, fetchKad, importServers, import, save, check, checkKad, status, file, shares]);
        return panel;

        TextBox AddAddresses(string title, string saved)
        {
            panel.Controls.Add(MakeLabel(title, DesktopAppearance.Current.Text));
            var input = Editor(saved ?? "", multiline: true);
            input.Dock = DockStyle.None;
            input.Size = new Size(460, 88);
            input.AccessibleName = title;
            input.PlaceholderText = I18n.Get("One public IPv4 address per line with port", "5fe071d04003");
            panel.Controls.Add(input);
            return input;
        }
    }

    private Control GnutellaSettingsPage()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var settings = engine.GetGnutellaSettings();
        AddHeading(panel, "Gnutella Classic");
        var enabled = new CheckBox { Checked = settings.Enabled, AutoSize = true, Text = I18n.Get("Activate Gnutella 0.6", "0cec3c0072ca") };
        var route = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 425, AccessibleName = I18n.Get("VPN route for Gnutella and Mojito", "d2af9e00315e") };
        route.Items.AddRange([I18n.Get("Protected Launcher VPN", "efa783ac4640"), I18n.Get("Active Windows VPN with MultiTunnelDL program filter", "4bc940d6db64")]);
        route.SelectedIndex = settings.UseHostVpn ? 1 : 0;
        var hint = MakeLabel(I18n.Get("Enter Gnutella ultragraphers with public IPv4 address and port. One address is possible per line.", "52c09b6879e8"), Muted);
        hint.MaximumSize = new Size(600, 0);
        var peers = Editor(string.Join(Environment.NewLine, settings.Peers));
        peers.Multiline = true;
        peers.Width = 440;
        peers.Height = 100;
        peers.AccessibleName = "Gnutella-Ultrapeers";
        var pushEnabled = new CheckBox { Checked = settings.Push?.Enabled == true, AutoSize = true,
            Text = I18n.Get("Using Push Back Connections and Push Proxy", "0b376c430bd8") };
        var pushHint = MakeLabel((I18n.Get("Windows VPN uses an existing TCP port forwarding with cross-check over a second route.", "d1589dfe4d42") + " ") +
            I18n.Get("App VPN requires a SOCKS5 service that can reserve a return channel on the public VPN IP.", "58ec9d91eb1d"), Muted);
        pushHint.MaximumSize = new Size(600, 0);
        var pushMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 425,
            AccessibleName = I18n.Get("Reception for Gnutella Push", "3447cb1e1869") };
        pushMode.Items.AddRange([I18n.Get("Windows VPN with port forwarding", "e6f5da3872eb"), I18n.Get("App VPN with SOCKS5-BIND", "1c57fd4e1058")]);
        pushMode.SelectedIndex = settings.Push?.UseSocksBind == true ? 1 : 0;
        var pushPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = 105,
            Value = settings.Push is { Port: > 0 and <= 65535 } saved ? saved.Port : 6346,
            AccessibleName = "Weitergeleiteter Gnutella-TCP-Port" };
        var pushObserver = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 425,
            DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = I18n.Get("VPN route for the cross-check", "3d2c990a429a") };
        RouteServiceChoice[] observers = [new("", I18n.Get("Selecting the VPN route", "131fb4f50fc8")), .. engine.GnutellaPushObserverRoutes()];
        pushObserver.DataSource = observers;
        pushObserver.SelectedItem = observers.FirstOrDefault(item => item.Id == settings.Push?.ObserverRoute) ?? observers[0];
        pushEnabled.CheckedChanged += (_, _) => UpdatePushControls();
        pushMode.SelectedIndexChanged += (_, _) => UpdatePushControls();
        route.SelectedIndexChanged += (_, _) => pushMode.SelectedIndex = route.SelectedIndex == 1 ? 0 : 1;
        UpdatePushControls();
        var oobEnabled = new CheckBox { Checked = settings.Oob?.Enabled == true, AutoSize = true,
            Text = I18n.Get("Allow out-of-band hits via UDP", "dee929a0582a") };
        var oobHint = MakeLabel((I18n.Get("Uses an existing Windows VPN UDP port forwarding when searching.", "11e3e8405028") + " ") +
            I18n.Get("The cross-check requires a second managed VPN route with UDP.", "26f8372f3868"), Muted);
        oobHint.MaximumSize = new Size(600, 0);
        var oobPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = 105,
            Value = settings.Oob is { Port: > 0 and <= 65535 } savedOob ? savedOob.Port : 6346,
            AccessibleName = "Weitergeleiteter Gnutella-UDP-Port" };
        var oobObserver = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 425,
            DisplayMember = nameof(RouteServiceChoice.Name), AccessibleName = I18n.Get("VPN route for the UDP counter-test", "81d05e47e6de"),
            DataSource = observers.ToArray() };
        oobObserver.SelectedItem = observers.FirstOrDefault(item => item.Id == settings.Oob?.ObserverRoute) ?? observers[0];
        oobEnabled.CheckedChanged += (_, _) => UpdateOobControls();
        UpdateOobControls();
        var mojitoEnabled = new CheckBox { Checked = settings.Mojito?.Enabled == true, AutoSize = true,
            Text = I18n.Get("Mojito DHT Activation", "e97b7903bac1") };
        var mojitoDownloads = new CheckBox { Checked = settings.Mojito?.LookupForDownloads == true, AutoSize = true,
            Text = I18n.Get("If Gnutella sources are missing, use Mojito", "88d79b8c1d2d") };
        var mojitoHint = MakeLabel((I18n.Get("Enter up to four known Mojito startup nodes with IPv4 address and UDP port.", "1f188253dd2d") + " ") +
            I18n.Get("The node search starts on request via the selected VPN route.", "26caa413f3e7"), Muted);
        mojitoHint.MaximumSize = new Size(600, 0);
        var mojitoNodes = Editor(string.Join(Environment.NewLine, settings.Mojito?.Nodes ?? []));
        mojitoNodes.Multiline = true;
        mojitoNodes.Width = 440;
        mojitoNodes.Height = 85;
        mojitoNodes.AccessibleName = "Mojito-Startknoten";
        mojitoDownloads.Enabled = mojitoEnabled.Checked;
        mojitoEnabled.CheckedChanged += (_, _) => mojitoDownloads.Enabled = mojitoEnabled.Checked;
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var status = MakeLabel("", Muted);
        save.Click += (_, _) => Safe(() =>
        {
            var selected = (pushObserver.SelectedItem as RouteServiceChoice)?.Id;
            var selectedOob = (oobObserver.SelectedItem as RouteServiceChoice)?.Id;
            var updated = engine.SetGnutellaSettings(enabled.Checked, peers.Lines
                .Select(line => line.Trim()).Where(line => line.Length > 0).ToArray(),
                new(pushEnabled.Checked, (int)pushPort.Value, string.IsNullOrEmpty(selected) ? null : selected,
                    UseSocksBind: pushMode.SelectedIndex == 1),
                new(mojitoEnabled.Checked, mojitoNodes.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToArray(),
                    mojitoDownloads.Checked), useHostVpn: route.SelectedIndex == 1,
                oob: new(oobEnabled.Checked, (int)oobPort.Value, string.IsNullOrEmpty(selectedOob) ? null : selectedOob));
            peers.Lines = updated.Peers;
            mojitoNodes.Lines = updated.Mojito?.Nodes ?? [];
            status.Text = updated.Enabled ? $"{updated.Peers.Length} {I18n.Get("Ultrapeers are stored.", "ec86150262db")}" : I18n.Get("Gnutella is deactivated.", "41069007d6f3");
        });
        var check = Button(I18n.Get("Checking saved ultrapeers", "62ac6f0afd19"));
        check.Click += async (_, _) =>
        {
            check.Enabled = false;
            status.Text = I18n.Get("Checks the stored counterparts …", "49f16128020d");
            try
            {
                var result = await engine.CheckGnutella(CancellationToken.None);
                if (!status.IsDisposed)
                    status.Text = string.Join(Environment.NewLine, result.Select(item => $"{item.Endpoint} · {item.Route} · {item.Status}"));
            }
            catch (Exception error) when (error is IOException or FormatException or OperationCanceledException or System.Net.Sockets.SocketException)
            { if (!status.IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!check.IsDisposed) check.Enabled = true; }
        };
        var actions = Toolbar();
        var localStatus = MakeLabel("", Muted);
        localStatus.MaximumSize = new Size(620, 0);
        var viewStatus = Button(I18n.Get("Showing the route status", "ef308425a4ab"));
        viewStatus.Click += (_, _) => RenderStatus();
        var gnutellaShares = Button(I18n.Get("Gnutella shares …", "fa7abbad9d60"));
        gnutellaShares.Click += (_, _) => SettingsSection(I18n.Get("Gnutella shares", "390838a5e69a"));
        save.Click += (_, _) => RenderStatus();
        RenderStatus();
        actions.Controls.AddRange([save, check, viewStatus, gnutellaShares]);
        panel.Controls.AddRange([enabled, SettingsRow("VPN-Route", route), hint, peers, pushEnabled, pushHint, SettingsRow("Empfangsweg", pushMode), SettingsRow("VPN-TCP-Port", pushPort),
            SettingsRow(I18n.Get("Counter-sample on", "b0679d828c38"), pushObserver)]);
        panel.Controls.AddRange([oobEnabled, oobHint, SettingsRow("VPN-UDP-Port", oobPort),
            SettingsRow(I18n.Get("UDP cross-sample over", "e0b002434287"), oobObserver)]);
        AddHeading(panel, "Mojito DHT");
        panel.Controls.AddRange([mojitoEnabled, mojitoHint, mojitoNodes, mojitoDownloads, actions, status, localStatus]);

        var mojitoCheck = Button(I18n.Get("Check Mojito nodes", "8f560989e6f3"));
        var mojitoFind = Button(I18n.Get("Starting Mojito Search", "3c073302fa6e"));
        var mojitoCancel = Button(I18n.Get("Cancel", "f7ff1178af20"));
        mojitoCancel.Enabled = false;
        var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180, AccessibleName = "Mojito-Suchtyp" };
        kind.Items.AddRange(["Dateiquellen per SHA-1", "Push-Proxys per Client-ID", I18n.Get("Node near a DHT-ID", "0f9445160f64")]);
        kind.SelectedIndex = 0;
        var key = Editor("");
        key.Width = 250;
        key.MaxLength = 64;
        key.PlaceholderText = I18n.Get("SHA-1, Client ID or DHT ID", "32474faa04cb");
        key.AccessibleName = I18n.Get("Mojito search keys", "a74bb139a520");
        var namedFile = Editor("");
        namedFile.Width = 230;
        namedFile.MaxLength = 260;
        namedFile.PlaceholderText = I18n.Get("File name for link collectors (optional)", "e88e9e386464");
        namedFile.AccessibleName = I18n.Get("The left-handedness file name", "27fe3482841d");
        var mojitoActions = Toolbar();
        mojitoActions.Controls.AddRange([mojitoCheck, kind, key, mojitoFind, mojitoCancel]);
        var mojitoStatus = MakeLabel("", Muted);
        mojitoStatus.MaximumSize = new Size(650, 0);
        var sourceChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420, Enabled = false,
            DisplayMember = "Key", AccessibleName = I18n.Get("Mojito file source", "e706031e1669") };
        var openMojitoSource = Button(I18n.Get("Then they will be left behind.", "e47a68f7833a"));
        openMojitoSource.Enabled = false;
        var sourceActions = Toolbar();
        sourceActions.Controls.AddRange([sourceChoice, openMojitoSource]);
        panel.Controls.AddRange([mojitoActions, SettingsRow(I18n.Get("File name", "9b5378efc9fc"), namedFile), mojitoStatus, sourceActions]);
        CancellationTokenSource? activeMojito = null;
        panel.Disposed += (_, _) => activeMojito?.Cancel();
        mojitoCancel.Click += (_, _) => activeMojito?.Cancel();
        save.Click += (_, _) => ClearMojitoSources();
        kind.SelectedIndexChanged += (_, _) => { namedFile.Enabled = kind.SelectedIndex == 0; ClearMojitoSources(); };
        key.TextChanged += (_, _) => ClearMojitoSources();
        namedFile.TextChanged += (_, _) => ClearMojitoSources();
        sourceChoice.SelectedIndexChanged += (_, _) => openMojitoSource.Enabled = sourceChoice.SelectedIndex >= 0;
        openMojitoSource.Click += async (_, _) =>
        {
            if (sourceChoice.SelectedItem is not KeyValuePair<string, string> selected) return;
            try { await OpenIntake([new(selected.Value)]); }
            catch (Exception error) when (!IsDisposed) { ShowError(error); }
        };
        mojitoCheck.Click += async (_, _) => await RunMojito(async token =>
        {
            var results = await engine.CheckGnutellaMojito(token);
            return string.Join(Environment.NewLine, results.Select(item =>
                $"{item.Endpoint} · {item.Route} · {item.Status}" +
                (item.ObservedUdpEndpoint is null ? "" : $" · observed UDP output {item.ObservedUdpEndpoint}")));
        });
        mojitoFind.Click += async (_, _) => await RunMojito(async token =>
        {
            ClearMojitoSources();
            string search = kind.SelectedIndex switch { 0 => "file", 1 => "push", _ => "node" };
            string? fileName = search == "file" ? namedFile.Text : null;
            var results = await engine.LookupGnutellaMojito(search, key.Text, token, fileName);
            if (panel.IsDisposed) return "";
            var links = results.Sources.Where(source => source.DownloadLink is not null).Select(source =>
                new KeyValuePair<string, string>($"{source.Endpoint ?? "Push · " + source.ClientId} · {source.Bytes:N0} Bytes",
                    source.DownloadLink!)).ToArray();
            sourceChoice.DataSource = links;
            sourceChoice.Enabled = links.Length > 0;
            openMojitoSource.Enabled = sourceChoice.Enabled && sourceChoice.SelectedIndex >= 0;
            int responses = results.Requests.Count(request => request.Response is not null);
            return string.Join(Environment.NewLine,
                new[] { $"{results.Route} · {responses}/{results.Requests.Length} Answers · {results.Sources.Length} Sources" }
                .Concat(results.Sources.Select(source => source.Endpoint is string endpoint ? $"{source.Kind} · {endpoint}" +
                    (source.NodeConfirmed is bool confirmed ? confirmed ? (" " + I18n.Get("· Received response", "be91f75cc1bb")) : (" " + I18n.Get("· Reference", "76ec372d5dac")) :
                        source.AvailableBytes is long available ? $" · {available:N0} Bytes offered" : "") :
                    $"{source.Kind} · {source.ClientId} · Push required"))
                .Concat(responses == 0 ? results.Requests.Select(result => $"{result.Endpoint} · {result.Status}") : []));
        });
        return panel;

        void RenderStatus()
        {
            var state = engine.GetGnutellaStatus();
            localStatus.Text = string.Join(Environment.NewLine, state.Route is null ? state.RouteStatus :
                state.Route + " · " + state.RouteStatus, state.PushStatus, state.MojitoStatus, state.Oob?.Status);
        }

        void ClearMojitoSources()
        {
            sourceChoice.DataSource = null;
            sourceChoice.Enabled = openMojitoSource.Enabled = false;
        }

        void UpdatePushControls()
        {
            pushMode.Enabled = pushEnabled.Checked;
            pushPort.Enabled = pushObserver.Enabled = pushEnabled.Checked && pushMode.SelectedIndex == 0;
        }

        void UpdateOobControls() => oobPort.Enabled = oobObserver.Enabled = oobEnabled.Checked;

        async Task RunMojito(Func<CancellationToken, Task<string>> action)
        {
            if (activeMojito is not null) return;
            using var cancellation = new CancellationTokenSource();
            activeMojito = cancellation;
            mojitoCheck.Enabled = mojitoFind.Enabled = save.Enabled = false;
            mojitoCancel.Enabled = true;
            kind.Enabled = key.Enabled = namedFile.Enabled = false;
            mojitoStatus.Text = I18n.Get("Mojito is waiting for a UDP response …", "ab5874ff76a8");
            try
            {
                string result = await action(cancellation.Token);
                if (!mojitoStatus.IsDisposed) mojitoStatus.Text = result;
            }
            catch (Exception error) when (error is IOException or FormatException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                if (!mojitoStatus.IsDisposed)
                    mojitoStatus.Text = cancellation.IsCancellationRequested ? I18n.Get("Mojito query canceled.", "3fc6d2ee5b6b") : error.Message;
            }
            finally
            {
                activeMojito = null;
                if (!panel.IsDisposed)
                {
                    mojitoCheck.Enabled = mojitoFind.Enabled = save.Enabled = kind.Enabled = key.Enabled = true;
                    mojitoCancel.Enabled = false;
                    namedFile.Enabled = kind.SelectedIndex == 0;
                }
            }
        }
    }

    private Control I2pSettingsPage()
    {
        var settings = engine.GetI2pSettings();
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        AddHeading(panel, "I2P-Webdownloads");
        var enabled = new CheckBox { Checked = settings.Enabled, AutoSize = true, Text = I18n.Get("Use local HTTP proxy for .i2p links", "adf581a67193") };
        var port = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = Math.Clamp(settings.Port, 1024, 65535),
            AccessibleName = I18n.Get("Local I2P proxy port", "9921d775762d"), Width = 108 };
        var hint = MakeLabel(I18n.Get("Start your I2P router or i2pd separately, then add an HTTP or HTTPS file link with .i2p to the link collector. MultiTunnelDL passes the call to 127.0.0.1 on the entered port.", "8062bbbeca76"), Muted);
        hint.MaximumSize = new Size(640, 0);
        var save = Button(I18n.Get("Save I2P settings", "6c4d464a2ab4"), true);
        var status = MakeLabel(engine.GetI2pTorrentStatus().Detail, Muted);
        panel.Controls.AddRange([enabled, SettingsRow("Proxy-Port", port), hint]);
        AddHeading(panel, "I2P-Torrents");
        var torrent = new CheckBox { Checked = settings.TorrentEnabled, AutoSize = true, Text = I18n.Get("Load I2P torrents via the local SAM router", "856b37b38319") };
        var sam = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = Math.Clamp(settings.SamPort, 1024, 65535),
            AccessibleName = I18n.Get("Local I2P SAM port", "85eacc37f9eb"), Width = 108 };
        var dht = new CheckBox { Checked = settings.DhtEnabled, AutoSize = true, Text = I18n.Get("Finding Missing I2P Peers Over DHT", "0bc60b895c77") };
        var udp = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = Math.Clamp(settings.SamUdpPort, 1024, 65535),
            AccessibleName = I18n.Get("Local SAM-UDP port", "62a3953ffb9f"), Width = 108 };
        var bootstrap = Editor(settings.DhtBootstrap);
        bootstrap.Dock = DockStyle.None;
        bootstrap.Width = 390;
        bootstrap.MaxLength = 1024;
        bootstrap.AccessibleName = "I2P-DHT-Startknoten";
        var exchange = new CheckBox { Checked = settings.PeerExchange, AutoSize = true, Text = I18n.Get("Exchange Peers in the Same I2P Swarm (PEX)", "2cad16e1ed2e") };
        var publish = new CheckBox { Checked = settings.PublishDht, AutoSize = true, Text = I18n.Get("Announce Launched I2P Seeds via DHT", "9290814fc076") };
        var routerHint = MakeLabel(I18n.Get("Trackerless magnetic links need net=I2P and a DHT start node. DHT requires SAM 3.3. Start nodes are entered as .b32.i2p address with query port. Private torrents use their I2P tracker.", "a532146c7114"), Muted);
        status.MaximumSize = new Size(640, 0);
        routerHint.MaximumSize = new Size(640, 0);
        var verify = Button(I18n.Get("Test SAM connection", "0b5da95804ec"));
        var open = Button(I18n.Get("I2P Torrent open …", "a64bf2899a18"));
        var actions = Toolbar();
        actions.Dock = DockStyle.None;
        actions.Controls.AddRange([save, verify, open]);
        panel.Controls.AddRange([torrent, SettingsRow("SAM-Port", sam), dht, SettingsRow("SAM-UDP-Port", udp),
            SettingsRow("DHT-Startknoten", bootstrap), publish, exchange, routerHint, actions, status]);
        dht.CheckedChanged += (_, _) => udp.Enabled = bootstrap.Enabled = publish.Enabled = dht.Checked;
        udp.Enabled = bootstrap.Enabled = publish.Enabled = dht.Checked;
        var cancellation = new CancellationTokenSource();
        panel.Disposed += (_, _) => { cancellation.Cancel(); cancellation.Dispose(); };
        save.Click += (_, _) => Safe(() =>
        {
            engine.SaveI2pSettings(new(enabled.Checked, (int)port.Value, torrent.Checked, (int)sam.Value,
                dht.Checked, (int)udp.Value, bootstrap.Text, exchange.Checked, publish.Checked));
            bootstrap.Text = engine.GetI2pSettings().DhtBootstrap;
            status.Text = engine.GetI2pTorrentStatus().Detail;
        });
        verify.Click += async (_, _) =>
        {
            verify.Enabled = false;
            try
            {
                var result = await engine.CheckI2pTorrentRouter(cancellation.Token);
                if (!panel.IsDisposed) status.Text = $"SAM {result.Version} · {result.Detail}";
            }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
            { if (!panel.IsDisposed) status.Text = error is OperationCanceledException ? I18n.Get("The I2P session reached the time limit.", "7b95011f424f") : error.Message; }
            finally { if (!panel.IsDisposed) verify.Enabled = true; }
        };
        open.Click += async (_, _) =>
        {
            using var file = new OpenFileDialog { Filter = "BitTorrent-Metadaten (*.torrent)|*.torrent", CheckFileExists = true, RestoreDirectory = true };
            if (file.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var draft = await engine.PrepareI2pTorrent(file.FileName, cancellation.Token);
                if (panel.IsDisposed) return;
                using var intake = new DownloadIntakeWindow(engine, [draft], checkLinks: false);
                intake.ShowDialog(this);
                if (!panel.IsDisposed) RefreshView();
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
            { if (!panel.IsDisposed) status.Text = I18n.Display(error.Message); }
        };
        return panel;
    }

    private Control CrawlInboxSettingsPage()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var settings = engine.CrawlInboxSettings();
        var path = Editor(settings.Folder);
        path.Dock = DockStyle.None;
        path.Width = 405;
        var choose = Button(I18n.Get("Select the folder …", "8def5f363442"));
        var folder = Toolbar();
        folder.Dock = DockStyle.None;
        folder.Controls.AddRange([path, choose]);
        panel.Controls.Add(SettingsRow(I18n.Get("Local entrance", "1cc85d16ae01"), folder));
        var autoQueue = new CheckBox { Checked = engine.CrawlInboxAutoQueue(), AutoSize = true,
            Text = I18n.Get("New and changed crawl jobs automatically paused", "8b7a9c247b73") };
        var badge = new CheckBox { Checked = settings.Badge, AutoSize = true, Text = I18n.Get("Show the number of files in the main window", "686ef564c973") };
        panel.Controls.Add(autoQueue);
        panel.Controls.Add(badge);
        var hint = MakeLabel(I18n.Get("The download manager reads .crawljob files in the selected folder, and you decide when to start the rowed orders, and the original files remain in the input.", "6d0fdcd714ce"), Muted);
        hint.MaximumSize = new Size(640, 0);
        panel.Controls.Add(hint);
        var save = Button(I18n.Get("Save Crawljob Settings", "d01e57126d7c"), true);
        var status = MakeLabel("", Muted);
        panel.Controls.Add(save);
        panel.Controls.Add(status);
        choose.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { InitialDirectory = path.Text, Description = I18n.Get("Local Crawljob Entrance", "0958b8763d2c") };
            if (picker.ShowDialog(this) == DialogResult.OK) path.Text = picker.SelectedPath;
        };
        save.Click += (_, _) => Safe(() =>
        {
            engine.SaveCrawlInboxOptions(path.Text, badge.Checked, autoQueue.Checked);
            status.Text = autoQueue.Checked ? I18n.Get("Automatic import activated.", "d0ccb97b112f") : I18n.Get("Crawljob settings are stored.", "ca73aef866d5");
        });
        return panel;
    }

    private Control AutomationSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        AddHeading(panel, I18n.Get("Weekly plan", "44bb25c38915"));
        var scheduleHint = MakeLabel(I18n.Get("Automatic downloads start in the set time windows, an earlier end time is valid on the following day, and the lowest active limit applies to overlaps in each direction.", "25cdaa44f17a"), Muted);
        scheduleHint.MaximumSize = new Size(620, 0);
        panel.Controls.Add(scheduleHint);
        DayOfWeek[] days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
            DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];
        string[] names = [I18n.Get("Monday", "b703fc6aeb9c"), I18n.Get("Tuesday", "c2e102ca1f11"), I18n.Get("Wednesday", "76c93ad154a5"), I18n.Get("Thursday", "b15c4daa80ba"), I18n.Get("Friday", "5815ddf1ffb1"), I18n.Get("Saturday", "7c22aad82322"), I18n.Get("Sunday", "a5984592501e")];
        var schedule = engine.WeeklyQueueWindows().ToList();
        var list = new ListBox { Width = 590, Height = 120, SelectionMode = SelectionMode.MultiExtended,
            AccessibleName = I18n.Get("Saved time windows", "daef3455d115"), BackColor = Surface, ForeColor = TextColor };
        var weekday = SettingsChoice(I18n.Get("Weekday", "e5f35f54c54b"), names, 0);
        weekday.Width = 115;
        var from = PickTime(I18n.Get("Start time", "08885de044d8"), 8);
        var until = PickTime(I18n.Get("End time", "734e2543db83"), 18);
        var editSchedule = Toolbar();
        editSchedule.Dock = DockStyle.None;
        var addWindow = Button(I18n.Get("Taking over time windows", "6210b66771bf"));
        editSchedule.Controls.AddRange([weekday, from, until, addWindow]);
        panel.Controls.Add(editSchedule);
        var windowLimit = new NumericUpDown { Value = 0, Minimum = 0, Maximum = 1000000, Width = 105,
            AccessibleName = I18n.Get("Download Limit in the Time Window", "88b1c331316c") };
        var windowUpload = new NumericUpDown { Minimum = 0, Maximum = 1000000, Width = 105,
            AccessibleName = I18n.Get("Torrent upload limit in the time window", "3e5f6fcd5cfe") };
        panel.Controls.Add(SettingsRow(I18n.Get("Download limit (KiB/s, 0 = without additional limit)", "e7e8f9303155"), windowLimit));
        panel.Controls.Add(SettingsRow(I18n.Get("Torrent upload limit (KiB/s, 0 = without additional limit)", "86cc8d6f07c0"), windowUpload));
        var pauseTransfers = new CheckBox { AutoSize = true, Checked = engine.GetSettings().WeeklyPauseTransfers,
            Text = I18n.Get("Continuous automatic downloads until the next time window", "cc74b2c4daa8") };
        panel.Controls.Add(pauseTransfers);
        panel.Controls.Add(list);
        var scheduleActions = Toolbar();
        scheduleActions.Dock = DockStyle.None;
        var removeWindows = Button(I18n.Get("Remove selected", "6cf3c2bfc54c"));
        var save = Button(I18n.Get("Save weekly plan", "1e16a4a9bde7"), true);
        var result = MakeLabel("", Muted);
        addWindow.Click += (_, _) => Safe(() =>
        {
            var window = new WeeklyQueueWindow(days[weekday.SelectedIndex], TimeOnly.FromDateTime(from.Value),
                TimeOnly.FromDateTime(until.Value), (int)windowLimit.Value, (int)windowUpload.Value);
            if (window.Start == window.End) throw new FormatException(I18n.Get("The start and end times must be different.", "e1653977f37d"));
            int index = schedule.FindIndex(previous => previous.Day == window.Day && previous.Start == window.Start && previous.End == window.End);
            if (index >= 0) schedule[index] = window;
            else
            {
                if (schedule.Count >= 42) throw new FormatException(I18n.Get("The weekly plan supports up to 42 time windows.", "4f9278f2ea89"));
                schedule.Add(window);
            }
            RefreshSchedule();
            list.SelectedIndex = schedule.IndexOf(window);
            result.Text = I18n.Get("Changes are not yet saved.", "5067c24add57");
        });
        removeWindows.Click += (_, _) =>
        {
            foreach (var index in list.SelectedIndices.Cast<int>().OrderDescending().ToArray()) schedule.RemoveAt(index);
            RefreshSchedule();
            result.Text = I18n.Get("Changes are not yet saved.", "5067c24add57");
        };
        list.SelectedIndexChanged += (_, _) =>
        {
            removeWindows.Enabled = list.SelectedIndices.Count > 0;
            if (list.SelectedIndices.Count != 1 || list.SelectedIndex >= schedule.Count) return;
            var window = schedule[list.SelectedIndex];
            weekday.SelectedIndex = Array.IndexOf(days, window.Day);
            from.Value = DateTime.Today.Add(window.Start.ToTimeSpan());
            until.Value = DateTime.Today.Add(window.End.ToTimeSpan());
            windowLimit.Value = Math.Clamp(window.LimitKiB, windowLimit.Minimum, windowLimit.Maximum);
            windowUpload.Value = Math.Clamp(window.UploadLimitKiB, windowUpload.Minimum, windowUpload.Maximum);
        };
        save.Click += (_, _) => Safe(() =>
        {
            schedule = engine.SaveWeeklyQueueWindows(schedule.Select(window => window.ToString()), pauseTransfers.Checked).ToList();
            RefreshSchedule();
            result.Text = I18n.Get("Weekly plan stored.", "8d187f58f90b");
        });
        scheduleActions.Controls.AddRange([save, removeWindows]);
        var night=Button(I18n.Get("NCBGet · daily 20 – 08", "5f72cfb068b2"));
        night.Click+=(_,_)=>{
            if(schedule.Count!=0 && MessageBox.Show(this,"Replace the previous time windows in the form with seven night windows? Save first changes the current plan.",
                "Weekly plan",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            schedule=NzbFeedRules.NightWindows().ToList();
            pauseTransfers.Checked=true;
            RefreshSchedule();
            result.Text=I18n.Get("All automatic downloads · daily 8-8 p.m. Not yet saved.", "909a961bb124");
        };
        scheduleActions.WrapContents=true;
        scheduleActions.Controls.Add(night);
        RefreshSchedule();
        panel.Controls.Add(scheduleActions);
        panel.Controls.Add(result);
        AddHeading(panel, "Linkfilter");
        var explain = MakeLabel(I18n.Get("One filter per line. host, url, name and ext exclude matching links. url-regex and name-regex use regular expressions.", "911d7aa69cc8"), Muted);
        explain.MaximumSize = new Size(620, 0);
        panel.Controls.Add(explain);
        var filters = Editor(string.Join(Environment.NewLine, engine.DownloadLinkFilters()), true);
        filters.Dock = DockStyle.None;
        filters.Size = new Size(590, 122);
        filters.PlaceholderText = "host: example.org";
        panel.Controls.Add(filters);
        var testUrl = Editor("");
        testUrl.Dock = DockStyle.None;
        testUrl.Width = 500;
        testUrl.PlaceholderText = I18n.Get("Link for offline preview", "0272dda392a5");
        var testName = Editor("");
        testName.Dock = DockStyle.None;
        testName.Width = 500;
        testName.PlaceholderText = I18n.Get("Optional filename for offline preview", "9c08d61ef025");
        panel.Controls.Add(testUrl);
        panel.Controls.Add(testName);
        var filterActions = Toolbar();
        filterActions.Dock = DockStyle.None;
        var previewFilters = Button(I18n.Get("Check link filter offline", "053d3b3ce052"));
        var applyFilters = Button(I18n.Get("Save link filters", "77a29b75edd8"), true);
        var filterResult = MakeLabel("", Muted);
        filterResult.MaximumSize = explain.MaximumSize;
        previewFilters.Click += (_, _) =>
        {
            try
            {
                var result = Engine.PreviewDownloadLinkFilters(filters.Lines, testUrl.Text, testName.Text);
                filterResult.Text = result.Blocked ? $"{I18n.Get("Excluded by", "721753fcec63")} {result.Rule}." :
                    result.Rule is null ? I18n.Get("No rule applies. The link remains in the list.", "2c12253ae51f") : $"{I18n.Get("Released by", "35d2d0b9ba93")} {result.Rule}.";
            }
            catch (FormatException error) { filterResult.Text = I18n.Display(error.Message); }
        };
        applyFilters.Click += (_, _) => Safe(() =>
        {
            engine.SaveDownloadLinkFilters(filters.Lines);
            filterResult.Text = I18n.Get("Link filters are stored. They apply to new orders.", "5a89c6e32378");
        });
        filterActions.Controls.AddRange([applyFilters, previewFilters]);
        panel.Controls.Add(filterActions);
        panel.Controls.Add(filterResult);
        return panel;

        static DateTimePicker PickTime(string title, int hour) => new()
        {
            Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true,
            AccessibleName = title, Value = DateTime.Today.AddHours(hour), Width = 75
        };

        void RefreshSchedule()
        {
            list.Items.Clear();
            list.Items.AddRange(schedule.Select(window => (object)
                $"{names[Array.IndexOf(days, window.Day)]} · {window.Start:HH\\:mm} – {window.End:HH\\:mm}" +
                (window.End < window.Start ? (" " + I18n.Get("(follow-up)", "8d51d6790677")) : "") +
                (window.LimitKiB > 0 ? $" · ↓ {window.LimitKiB:N0} KiB/s" : "") +
                (window.UploadLimitKiB > 0 ? $" · ↑ {window.UploadLimitKiB:N0} KiB/s" : "")).ToArray());
            removeWindows.Enabled = false;
        }
    }

    private Control BrowserSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 8) };
        AddHeading(panel, I18n.Get("Proxy browser", "fdbad244584b"));
        var rules = engine.BrowserRules();
        var regional = new CheckBox { Text = I18n.Get("Open country domains via the protected Windows VPN", "8f9496e4e8b4"), AutoSize = true, Checked = rules.RegionalOnHostVpn };
        var microsoft = new CheckBox { Text = I18n.Get("Open Microsoft services through the protected Windows VPN", "3cb281dabb5a"), AutoSize = true, Checked = rules.MicrosoftOnHostVpn };
        var minutes = new NumericUpDown { Minimum = 0, Maximum = 10080, Width = 100,
            Value = Math.Clamp(engine.BrowserUpdateMinutes(), 0, 10080), AccessibleName = I18n.Get("Browser update interval in minutes", "42ff0fdb4c71") };
        panel.Controls.Add(MakeLabel(I18n.Get("The exceptions apply to active Windows program filters, and Tor mode retains its own connection.", "0030780cf918"), Muted));
        panel.Controls.Add(regional);
        panel.Controls.Add(microsoft);
        panel.Controls.Add(SettingsRow(I18n.Get("Update interval (minutes)", "3e65c0108d6b"), minutes));
        panel.Controls.Add(MakeLabel(I18n.Get("0 Disables update checks. The smallest active interval is 15 minutes.", "ffa7b30db058"), Muted));
        var save = Button(I18n.Get("Save browser settings", "f8c971150e05"), true);
        var result = MakeLabel("", Muted);
        save.Click += (_, _) => Safe(() =>
        {
            if (minutes.Value is > 0 and < 15) throw new FormatException(I18n.Get("Enter 0 or at least 15 minutes.", "736c7d9c528a"));
            var latest = engine.BrowserRules();
            engine.SaveBrowserRules(new(latest.BlockAds, regional.Checked, microsoft.Checked));
            engine.SetBrowserUpdateMinutes((int)minutes.Value);
            result.Text = I18n.Get("Browser settings are stored.", "f50847fe3086");
        });
        panel.Controls.Add(save);
        panel.Controls.Add(result);
        return panel;
    }

    private Control BrowserCaptureSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        var current = engine.StoredBrowserDownloadCapture();
        var enabled = new CheckBox { Checked = current.Enabled, AutoSize = true,
            Text = I18n.Get("Applying suitable downloads from the browser extension to the links collector", "d3f4818d2f5d") };
        var hint = MakeLabel(I18n.Get("Enter one domain per line. Subdomains are valid with. Without file extensions, all HTTPS downloads of these domains are allowed. Enable recognition also in the browser extension.", "603409f86b7d"), Muted);
        hint.MaximumSize = new Size(640, 0);
        var hosts = Editor(string.Join(Environment.NewLine, current.Hosts), true);
        hosts.Dock = DockStyle.None;
        hosts.Size = new Size(420, 100);
        hosts.PlaceholderText = "downloads.example.com";
        var extensions = Editor(string.Join(", ", current.Extensions));
        extensions.Width = 420;
        extensions.Dock = DockStyle.None;
        panel.Controls.Add(enabled);
        panel.Controls.Add(hint);
        panel.Controls.Add(SettingsRow(I18n.Get("Authorised domains", "4202e9bab492"), hosts));
        panel.Controls.Add(SettingsRow("Dateiendungen", extensions));
        var previewLink = Editor("");
        previewLink.Dock = DockStyle.None;
        previewLink.Width = 420;
        previewLink.PlaceholderText = "https://downloads.example.com/datei.nzb";
        previewLink.AccessibleName = I18n.Get("Example link for browser handover rules", "8fe5a2467d50");
        panel.Controls.Add(SettingsRow("Beispiellink", previewLink));
        var save = Button(I18n.Get("Save transfer rules", "4a4d726f215b"), true);
        var preview = Button(I18n.Get("Checking rules on the link", "974200e9ac90"));
        var history = Button(I18n.Get("Handoff history", "fc4e31fba0ba"));
        var info = MakeLabel("", Muted);
        string[] Endings() => extensions.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        save.Click += (_, _) => Safe(() =>
        {
            var saved = engine.SaveBrowserDownloadCapture(enabled.Checked, hosts.Lines, Endings());
            hosts.Lines = saved.Hosts;
            extensions.Text = string.Join(", ", saved.Extensions);
            info.Text = I18n.Get("Transfer rules are stored.", "a719f5812ac9");
        });
        preview.Click += (_, _) => Safe(() =>
        {
            var result = engine.PreviewBrowserCapture(previewLink.Text.Trim(), enabled.Checked, hosts.Lines, Endings());
            info.Text = result.Detail + (result.MatchedDomain is string domain ? $"\nAppropriate domain: {domain}" : "");
        });
        var actions = Toolbar();
        actions.Dock = DockStyle.None;
        history.Click += (_, _) => SettingsSection(I18n.Get("Handoff history", "fc4e31fba0ba"));
        actions.Controls.AddRange([save, preview, history]);
        panel.Controls.Add(actions);
        panel.Controls.Add(info);
        return panel;
    }

    private Form BrowserCaptureHistory()
    {
        var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Browser transfers", "4108c4675daf"), new Size(790, 435));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new(SizeType.Absolute, 27));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 40));
        dialog.Controls.Add(layout);
        var summary = MakeLabel("", dialog.ForeColor);
        layout.Controls.Add(summary, 0, 0);
        var list = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
        list.Columns.Add(I18n.Get("Latest amendment", "7e0e806b90a9"), 139);
        list.Columns.Add("Domain", 204);
        list.Columns.Add(I18n.Get("Appropriate rule", "dcc78d5695ab"), 189);
        list.Columns.Add("Status", 196);
        list.ShowItemToolTips = true;
        layout.Controls.Add(list, 0, 1);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var refresh = Button(I18n.Get("Refresh", "96bf0098166f"));
        var dismiss = Button(I18n.Get("Delivery rejection", "1c143f4850c2"));
        dismiss.Enabled = false;
        var close = Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = close;
        buttons.Controls.AddRange([refresh, dismiss, close]);
        layout.Controls.Add(buttons, 0, 2);
        refresh.Click += (_, _) => Render();
        list.SelectedIndexChanged += (_, _) => dismiss.Enabled = list.SelectedItems.Count == 1 &&
            list.SelectedItems[0].Tag is BrowserCaptureReceipt { Status: "route-selection" };
        dismiss.Click += (_, _) =>
        {
            if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not BrowserCaptureReceipt receipt) return;
            engine.DismissBrowserCapture(receipt.CaptureId);
            Render();
        };
        Render();
        dialog.VisibleChanged+=(_,_)=>{if(dialog.Visible)Render();};
        return dialog;

        void Render()
        {
            var history = engine.BrowserCaptureReceipts();
            var receipts = history.Receipts;
            summary.Text = receipts.Length == 0 ? I18n.Get("No automatic transfer yet.", "821f8b924b44") :
                $"{receipts.Length:N0} {I18n.Get("Transfers ·", "69f5887872be")} {receipts.Count(item => item.Status == "route-selection"):N0} {I18n.Get("Waiting for route selection", "fb91f9986350")}";
            if (history.HistoryWriteFailed) summary.Text += (" " + I18n.Get("· Some evidence only in this session", "d0ce72c85b2d"));
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var receipt in receipts)
                {
                    var status = receipt.Status switch
                    {
                        "route-selection" => I18n.Get("Route selection pending", "87b644c048b8"), "queued" => I18n.Get("Farmed", "22fcbb96811f"),
                        "cancelled" => I18n.Get("Disputes over the truce", "810daf4de453"),
                        "dismissed" => I18n.Get("Left-handed collector closed", "b4caca924b64"), "already-staged" => I18n.Get("Already in the left-handed", "cc5b11b08d5f"),
                        "already-queued" => I18n.Get("Order already in place", "24b54657ea92"), _ => receipt.Status
                    };
                    list.Items.Add(new ListViewItem([receipt.UpdatedAt.ToLocalTime().ToString("g"), receipt.Host ?? "",
                        string.Join(" · ", new[] { receipt.MatchedDomain, receipt.MatchedExtension }.OfType<string>()), status])
                    {
                        Tag = receipt,
                        ToolTipText = receipt.TaskId is { } id ? $"{I18n.Get("Contract", "60c8820ffaf3")} {id}" : receipt.OriginalCaptureId is { } original
                            ? $"{receipt.CaptureId} {I18n.Get("· original transfer", "a9b947f39d6a")} {original}" : receipt.CaptureId
                    });
                }
            }
            finally { list.EndUpdate(); }
        }
    }

    private Control SearchSettings()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new(18, 10, 18, 10) };
        AddHeading(panel, "BiglyBT-Suchtemplates");
        var explanation = MakeLabel(I18n.Get("For an imported HTTPS search template, an existing session cookie can be stored here and is sent only to the indexer of the selected template.", "c5e5f55c165b"), Muted);
        explanation.MaximumSize = new Size(640, 0);
        panel.Controls.Add(explanation);
        var source = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 325, DisplayMember = nameof(ServiceView.Name),
            AccessibleName = I18n.Get("Imported BiglyBT search template", "3d15ed838ad8") };
        var cookie = Editor("");
        cookie.Dock = DockStyle.None;
        cookie.Width = 325;
        cookie.UseSystemPasswordChar = true;
        cookie.PlaceholderText = I18n.Get("name=value; second_name=value", "ed27c3fa462e");
        panel.Controls.Add(SettingsRow("Suchtemplate", source));
        panel.Controls.Add(SettingsRow("Such-Cookie", cookie));
        var save = Button(I18n.Get("Store cookies", "d555eadf16e6"), true);
        var remove = Button(I18n.Get("Remove the cookie", "fdd0d0e0a8e6"));
        var refresh = Button(I18n.Get("Update search templates", "5e3d637a952d"));
        var status = MakeLabel("", Muted);
        var buttons = Toolbar();
        buttons.Dock = DockStyle.None;
        buttons.Controls.AddRange([save, remove, refresh]);
        panel.Controls.Add(buttons);
        panel.Controls.Add(status);
        AddHeading(panel, "Java-RegEx");
        var javaText = Editor(engine.GetSettings().BiglyBtJavaPath ?? "");
        javaText.Width = 325;
        javaText.Dock = DockStyle.None;
        javaText.PlaceholderText = I18n.Get("Empty for the integrated RegEx engine", "2bc79cfdb63d");
        var browseJava = Button(I18n.Get("Search …", "738a8ca5ba3a"));
        var javaRow = Toolbar();
        javaRow.Dock = DockStyle.None;
        javaRow.Controls.AddRange([javaText, browseJava]);
        panel.Controls.Add(SettingsRow(I18n.Get("Path to Java.exe", "96227bb32ee7"), javaRow));
        var javaNote = MakeLabel(I18n.Get("With a local JDK starting from Java 11, BiglyBT RegEx patterns are evaluated with Java. MultiTunnelDL still retrieves the indexer via the selected app route.", "12bbef149abc"), Muted);
        javaNote.MaximumSize = new Size(640, 0);
        panel.Controls.Add(javaNote);
        var saveJava = Button(I18n.Get("Save Java-RegEx", "12bf67397624"), true);
        var javaStatus = MakeLabel("", Muted);
        panel.Controls.Add(saveJava);
        panel.Controls.Add(javaStatus);
        browseJava.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "Java runtime|java.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) javaText.Text = dialog.FileName;
        };
        saveJava.Click += async (_, _) =>
        {
            saveJava.Enabled = javaText.Enabled = browseJava.Enabled = false;
            try
            {
                var path = await engine.SaveBiglyBtJavaPath(javaText.Text);
                if (panel.IsDisposed) return;
                javaText.Text = path;
                javaStatus.Text = path.Length == 0 ? I18n.Get("Integrated RegEx engine selected.", "00a0f465c340") : "Java-RegEx is checked and stored locally.";
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { if (!panel.IsDisposed) javaStatus.Text = I18n.Display(error.Message); }
            finally { if (!panel.IsDisposed) saveJava.Enabled = javaText.Enabled = browseJava.Enabled = true; }
        };
        save.Click += (_, _) => Safe(() => WriteCookie(cookie.Text, false));
        remove.Click += (_, _) => Safe(() => WriteCookie("", true));
        refresh.Click += (_, _) => Fill();
        source.SelectedIndexChanged += (_, _) => { cookie.Clear(); save.Enabled = remove.Enabled = source.SelectedItem is ServiceView; };
        panel.VisibleChanged += (_, _) => { if (panel.Visible) Fill(); };
        Fill();
        return panel;

        void Fill()
        {
            string? selected = (source.SelectedItem as ServiceView)?.Name;
            source.DataSource = engine.ListServices().Where(item => item.Kind == "biglybt-json").ToArray();
            if (selected is not null)
                source.SelectedItem = source.Items.Cast<ServiceView>().FirstOrDefault(item => item.Name == selected);
            save.Enabled = remove.Enabled = source.SelectedItem is ServiceView;
            if (source.Items.Count == 0) status.Text = I18n.Get("First, import a search template in the Search section.", "25746f23af64");
        }

        void WriteCookie(string value, bool clear)
        {
            if (source.SelectedItem is not ServiceView feed) return;
            if (!clear && string.IsNullOrWhiteSpace(value)) throw new FormatException(I18n.Get("Please enter a session cookie.", "06b6cdd657c9"));
            engine.SaveBiglyBtSearchCookie(feed.Name, value);
            cookie.Clear();
            status.Text = clear ? I18n.Get("Search cookie removed.", "8d2db405ff62") : I18n.Get("Search cookie stored.", "ebb0937abf96");
        }
    }

    private Control YouTubeSettings()
    {
        var options = engine.GetYouTubeOptions();
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new Padding(14) };
        var enabled = new CheckBox { AutoSize = true, Checked = options.Enabled, Text = I18n.Get("Take YouTube video links as downloads", "2206b780c709") };
        var executable = Editor(options.Executable);
        executable.Width = 405;
        executable.Dock = DockStyle.None;
        executable.PlaceholderText = I18n.Get("Path to the installed yt-dlp.exe", "7642ae01b9f7");
        var deno = Editor(options.DenoExecutable);
        deno.Width = 405;
        deno.Dock = DockStyle.None;
        deno.PlaceholderText = I18n.Get("Select Deno for YouTube JavaScript Exams", "de0adffe01b5");
        var ffmpeg = Editor(options.FfmpegExecutable ?? "");
        ffmpeg.Width = 405;
        ffmpeg.Dock = DockStyle.None;
        ffmpeg.PlaceholderText = I18n.Get("Optional for separate video and sound tracks", "24c1ca6258a3");
        int[] heights = [360, 480, 720, 1080];
        var height = SettingsChoice(I18n.Get("Maximum YouTube resolution", "f3d655330a50"), heights.Select(value => (object)$"{value}p").ToArray(),
            Math.Max(0, Array.IndexOf(heights, options.MaximumHeight)));
        var help = MakeLabel(I18n.Get("yt-dlp determines the media files of a public single video. MultiTunnelDL loads them via the selected VPN route. FFmpeg allows separate image and sound tracks to be stored as MKV.", "20a6c3646146"), Muted);
        help.MaximumSize = new Size(645, 0);
        var result = MakeLabel("", Muted);
        result.MaximumSize = help.MaximumSize;
        var actions = Toolbar();
        actions.Dock = DockStyle.None;
        var save = Button(I18n.Get("Save YouTube settings", "65104da5c94a"), true);
        var protect = Button(I18n.Get("Setting up Windows protection for yt-dlp", "b74f66d62e71"));
        actions.Controls.AddRange([save, protect]);
        panel.Controls.Add(help);
        panel.Controls.Add(enabled);
        panel.Controls.Add(SettingsRow("yt-dlp.exe", PathRow(executable, "yt-dlp.exe")));
        panel.Controls.Add(SettingsRow("deno.exe", PathRow(deno, "deno.exe")));
        panel.Controls.Add(SettingsRow("ffmpeg.exe", PathRow(ffmpeg, "ffmpeg.exe")));
        panel.Controls.Add(SettingsRow("Player", PlayerGpuSetup.Entry()));
        panel.Controls.Add(SettingsRow(I18n.Get("Maximum resolution", "ecdb7723718d"), height));
        panel.Controls.Add(actions);
        panel.Controls.Add(result);
        save.Click += (_, _) => Safe(() => { Save(); ReadStatus(); });
        protect.Click += async (_, _) =>
        {
            protect.Enabled = save.Enabled = false;
            try
            {
                Save();
                var info = engine.YouTubeProtection();
                if (info.AdapterId is null || info.Options.Executable.Length == 0)
                    throw new IOException(I18n.Get("First, select yt-dlp and protect the active Windows VPN adapter under VPN.", "1f6246e3f714"));
                var cli = Path.Combine(AppContext.BaseDirectory, "multitunneldl-cli.exe");
                if (!File.Exists(cli)) throw new IOException("The Windows package lacks multitunneldl-cli.exe.");
                var launcher = new ProcessStartInfo(cli) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                foreach (var arg in new[] { "host-vpn", "protect-youtube", info.AdapterId, info.Options.Executable })
                    launcher.ArgumentList.Add(arg);
                using var process = Process.Start(launcher) ?? throw new IOException(I18n.Get("Windows could not set up the protection.", "aa60ff8d81ae"));
                await process.WaitForExitAsync();
                if (IsDisposed) return;
                if (process.ExitCode != 0) throw new IOException(I18n.Get("Windows could not set up protection for yt-dlp.", "eafa497ad032"));
                ReadStatus();
            }
            catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223)
            { if (!IsDisposed) result.Text = I18n.Get("Windows administrator query canceled.", "7f95d00fe745"); }
            catch (Exception error) when (error is IOException or FormatException or System.ComponentModel.Win32Exception)
            { if (!IsDisposed) result.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) protect.Enabled = save.Enabled = true; }
        };
        ReadStatus();
        return panel;

        Control PathRow(TextBox text, string name)
        {
            var location = Toolbar();
            location.Dock = DockStyle.None;
            var browse = Button(I18n.Get("Choose …", "ac5a663a2010"));
            browse.Click += (_, _) =>
            {
                using var dialog = new OpenFileDialog { Filter = name + "|" + name, CheckFileExists = true };
                if (dialog.ShowDialog(this) == DialogResult.OK) text.Text = dialog.FileName;
            };
            location.Controls.AddRange([text, browse]);
            return location;
        }

        void Save()
        {
            engine.SaveYouTubeOptions(new(enabled.Checked, executable.Text, heights[height.SelectedIndex], deno.Text, ffmpeg.Text));
            var saved = engine.GetYouTubeOptions();
            executable.Text = saved.Executable;
            deno.Text = saved.DenoExecutable;
            ffmpeg.Text = saved.FfmpegExecutable;
        }

        void ReadStatus()
        {
            var status = engine.YouTubeProtection();
            result.Text = status.Protected ? I18n.Get("Windows VPN protection for yt-dlp active.", "16fe77450a85") :
                I18n.Get("For retrieval, yt-dlp must be protected via the active Windows VPN adapter.", "492ddd13197a");
        }
    }

    private Control PluginCatalogSettings(Action sourcesChanged)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, Padding = new(14), ColumnCount = 2, AutoSize = true };
        grid.ColumnStyles.Add(new(SizeType.Absolute, 215));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        var defaults = PluginCatalogOptions.Defaults;
        var options = engine.GetPluginCatalogOptions();
        var gopeed = Editor(options.GopeedUrl);
        var qbit = Editor(options.QbitUrl);
        var includePreviews = new CheckBox { Text = I18n.Get("Consider pre-releases for plugin updates", "3cf65bdf77c4"),
            Checked = options.IncludePreviews, AutoSize = true };
        var note = MakeLabel(I18n.Get("Catalogs are only retrieved when updating. Plugin updates are checked and can then be confirmed.", "1d5dc9a3f236"), Muted);
        note.MaximumSize = new Size(660, 0);
        grid.Controls.Add(note, 0, 0);
        grid.SetColumnSpan(note, 2);
        ServicesWindow.Row(grid, I18n.Get("Community catalogue (JSON)", "1d21981b0804"), gopeed, 1);
        ServicesWindow.Row(grid, I18n.Get("qBittorrent catalogue (MediaWiki)", "9386daa4f144"), qbit, 2);
        ServicesWindow.Row(grid, I18n.Get("Update channel for plugins", "4c54e95c4583"), includePreviews, 3);
        var actions = Toolbar();
        var save = Button(I18n.Get("Save catalogue and update channel", "f5d8af5b37dd"), true);
        var reset = Button(I18n.Get("Reset catalog addresses", "b1936f4d5ba6"));
        var result = MakeLabel("", Muted);
        actions.Controls.AddRange([save, reset]);
        grid.Controls.Add(actions, 0, 4);
        grid.SetColumnSpan(actions, 2);
        grid.Controls.Add(result, 0, 5);
        grid.SetColumnSpan(result, 2);
        save.Click += (_, _) => Safe(() => SaveOptions(new(gopeed.Text, qbit.Text, includePreviews.Checked), I18n.Get("Saved.", "7f0867944b56")));
        reset.Click += (_, _) => Safe(() =>
            SaveOptions(defaults with { IncludePreviews = engine.GetPluginCatalogOptions().IncludePreviews },
                I18n.Get("The catalogue addresses provided are active again.", "636f51f71cb4")));

        var heading = MakeLabel(I18n.Get("Sources of supplied extensions", "68738a1ba937"), Accent);
        heading.Font = new("Segoe UI Semibold", 13);
        heading.Margin = new(3, 16, 0, 8);
        grid.Controls.Add(heading, 0, 6);
        grid.SetColumnSpan(heading, 2);
        var sourceHint = MakeLabel(I18n.Get("Select a catalog entry, its source must match the identifier and version of the manifest, and packages already installed will remain unchanged until a confirmed update.", "2c196f742eb0"), Muted);
        sourceHint.MaximumSize = note.MaximumSize;
        grid.Controls.Add(sourceHint, 0, 7);
        grid.SetColumnSpan(sourceHint, 2);
        var entries = new ComboBox { DisplayMember = nameof(GopeedStoreEntry.Title), Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = I18n.Get("Included extension", "6dc9c1e26d79") };
        entries.Items.AddRange(Engine.BundledCommunityStore().OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase).ToArray());
        var repository = Editor("");
        repository.PlaceholderText = "https://github.com/Organisation/Repository";
        var directory = Editor("");
        directory.PlaceholderText = I18n.Get("Blank for the main directory", "4f15534496c7");
        var commit = Editor("");
        var version = Editor("");
        ServicesWindow.Row(grid, I18n.Get("Enlargement", "818678a7b599"), entries, 8);
        ServicesWindow.Row(grid, "GitHub-Repository", repository, 9);
        ServicesWindow.Row(grid, "Unterverzeichnis", directory, 10);
        ServicesWindow.Row(grid, I18n.Get("Git-Commit (40 characters)", "7b356513c9fb"), commit, 11);
        ServicesWindow.Row(grid, I18n.Get("Version of the manifesto", "e445bb3302a9"), version, 12);
        var sourceActions = Toolbar();
        var saveSource = Button(I18n.Get("Save plugin source", "f5c4ae50b0d1"), true);
        var resetSource = Button(I18n.Get("Reset selected source", "19b8c0f63afb"));
        var sourceStatus = MakeLabel("", Muted);
        sourceActions.Controls.AddRange([saveSource, resetSource]);
        grid.Controls.Add(sourceActions, 0, 13);
        grid.SetColumnSpan(sourceActions, 2);
        grid.Controls.Add(sourceStatus, 0, 14);
        grid.SetColumnSpan(sourceStatus, 2);
        entries.SelectedIndexChanged += (_, _) => { sourceStatus.Text = ""; LoadSource(); };
        if (entries.Items.Count > 0) entries.SelectedIndex = 0;
        saveSource.Click += (_, _) => Safe(() =>
            SaveSource(new(repository.Text.Trim(), directory.Text.Trim(), commit.Text.Trim(), version.Text.Trim()),
                I18n.Get("plugin source stored.", "da5ff139a591")));
        resetSource.Click += (_, _) => Safe(() => SaveSource(null, I18n.Get("The included plugin source is active again.", "3b56ea4384e1")));
        var pythonHeading = MakeLabel(I18n.Get("Sources of supplied qBittorrent search plugins", "840d33ab32a3"), Accent);
        pythonHeading.Font = heading.Font;
        pythonHeading.Margin = heading.Margin;
        grid.Controls.Add(pythonHeading, 0, 15);
        grid.SetColumnSpan(pythonHeading, 2);
        var python = new ComboBox { DisplayMember = nameof(QbitWikiPlugin.Name), Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Mitgeliefertes qBittorrent-Suchplugin" };
        python.Items.AddRange(Engine.DefaultQbitPluginCatalog().OrderBy(plugin => plugin.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
        var script = Editor("");
        script.PlaceholderText = I18n.Get("HTTPS link to a Python file on GitHub or Gist", "a5041d5947d4");
        ServicesWindow.Row(grid, "qBittorrent-Suchplugin", python, 16);
        ServicesWindow.Row(grid, I18n.Get("Python script address", "1774e4a433fe"), script, 17);
        var pythonActions = Toolbar();
        var saveScript = Button(I18n.Get("Save script source", "35cbbb78e7cf"), true);
        var resetScript = Button(I18n.Get("Reset selected script source", "56d198690d39"));
        var pythonStatus = MakeLabel("", Muted);
        pythonActions.Controls.AddRange([saveScript, resetScript]);
        grid.Controls.Add(pythonActions, 0, 18);
        grid.SetColumnSpan(pythonActions, 2);
        grid.Controls.Add(pythonStatus, 0, 19);
        grid.SetColumnSpan(pythonStatus, 2);
        python.SelectedIndexChanged += (_, _) => { pythonStatus.Text = ""; LoadScript(); };
        if (python.Items.Count > 0) python.SelectedIndex = 0;
        saveScript.Click += (_, _) => Safe(() => SaveScript(script.Text, I18n.Get("Script source stored.", "a540784713e1")));
        resetScript.Click += (_, _) => Safe(() => SaveScript(null, I18n.Get("The supplied script source is active again.", "c943282c24e9")));
        return grid;

        void LoadScript()
        {
            if (python.SelectedItem is QbitWikiPlugin choice)
                script.Text = engine.LocalQbitPluginCatalog().Single(plugin => plugin.Id == choice.Id).Script ?? "";
        }

        void SaveScript(string? address, string message)
        {
            if (python.SelectedItem is not QbitWikiPlugin choice) return;
            engine.SetBundledQbitPluginSource(choice.Id, address);
            LoadScript();
            pythonStatus.Text = message;
        }

        void SaveOptions(PluginCatalogOptions next, string message)
        {
            var before = engine.GetPluginCatalogOptions();
            engine.SetPluginCatalogOptions(next);
            var saved = engine.GetPluginCatalogOptions();
            gopeed.Text = saved.GopeedUrl;
            qbit.Text = saved.QbitUrl;
            includePreviews.Checked = saved.IncludePreviews;
            result.Text = message;
            if (before.GopeedUrl != saved.GopeedUrl) sourcesChanged();
        }

        void LoadSource()
        {
            if (entries.SelectedItem is not GopeedStoreEntry choice) return;
            var entry = engine.LocalPluginCatalog().Single(item => item.Id == choice.Id);
            repository.Text = "https://github.com/" + entry.Repository;
            directory.Text = entry.Directory;
            commit.Text = entry.Commit;
            version.Text = entry.Version;
        }

        void SaveSource(BundledPluginSource? source, string message)
        {
            if (entries.SelectedItem is not GopeedStoreEntry current) return;
            engine.SetBundledPluginSource(current.Id, source);
            LoadSource();
            sourcesChanged();
            sourceStatus.Text = message;
        }
    }

    private static void AddHeading(FlowLayoutPanel panel, string title)
    {
        var heading = MakeLabel(title, Accent);
        heading.Font = new("Segoe UI Semibold", 13);
        heading.Margin = new(0, 12, 0, 7);
        panel.Controls.Add(heading);
    }

    private static ComboBox SettingsChoice(string name, object[] items, int index)
    {
        var choice = new ComboBox { AccessibleName = name, Width = 200, DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Surface, ForeColor = TextColor };
        choice.Items.AddRange(items);
        choice.SelectedIndex = index;
        return choice;
    }

    private static Control SettingsRow(string name, Control control)
    {
        var row = Toolbar();
        row.Dock = DockStyle.None;
        row.Controls.Add(new Label { Text = name, ForeColor = TextColor, Width = 176, Height = 30,
            TextAlign = ContentAlignment.MiddleLeft });
        row.Controls.Add(control);
        return row;
    }
}
