using MultiTunnelDL.Core;

internal sealed class AdaptiveHosterWindow : Form
{
    internal AdaptiveHosterWindow(Engine engine, string? initialHost = null, string? inlineSection = null)
    {
        ServicesWindow.Style(this, I18n.Get("Host limits", "972bf6069a8f"), new Size(795, 540));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        Controls.Add(tabs);
        var rules = new TabPage(I18n.Get("Rules and observations", "d474410237c7"));
        var reserve = new TabPage("VPN-Reserve");
        tabs.TabPages.AddRange([rules, reserve]);
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new(12) };
        rules.Controls.Add(layout);
        var host = new ComboBox { Width = 330, DropDownStyle = ComboBoxStyle.DropDown };
        host.Items.AddRange(engine.AdaptiveHostRules().Select(item => item.Host)
            .Concat(engine.AdaptiveHostSuggestions().Select(item => item.Host)).Distinct().Order().Cast<object>().ToArray());
        layout.Controls.Add(Row("Hoster", host));
        var evidence = new Label { AutoSize = true, MaximumSize = new Size(730, 0) };
        var feedback = MainWindow.MakeLabel("", DesktopAppearance.Current.Accent);
        layout.Controls.Add(evidence);
        var parallel = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 90 };
        var bandwidth = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 90 };
        var maximum = new NumericUpDown { Minimum = 0, Maximum = 10000, Width = 90 };
        var hours = new NumericUpDown { Minimum = 1, Maximum = 24, Value = 1, Width = 90 };
        layout.Controls.Add(Row(I18n.Get("Simultaneous downloads per IP (0 = Standard)", "7464991fad63"), parallel));
        layout.Controls.Add(Row(I18n.Get("Simultaneous downloads in case of throttling (0 = off)", "c46298690ee0"), bandwidth));
        layout.Controls.Add(Row(I18n.Get("Downloads per IP in the time window (0 = off)", "9ec62f6f3f6b"), maximum));
        layout.Controls.Add(Row(I18n.Get("Time windows in hours", "59de03cc212d"), hours));
        var save = MainWindow.Button(I18n.Get("Store the rule", "65a1f361c4a6"), true);
        var dismiss = MainWindow.Button(I18n.Get("Observation rejects", "471e950b277b"));
        var refresh = MainWindow.Button(I18n.Get("Updated use", "8d8d496eada4"));
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([save, dismiss, refresh]);
        layout.Controls.Add(actions);
        layout.Controls.Add(feedback);
        var usage = new ListView { View = View.Details, Width = 730, Height = 190, FullRowSelect = true };
        usage.Columns.Add(I18n.Get("Initial IP", "fc6aee698df2"), 170);
        usage.Columns.Add(I18n.Get("Downloads", "d5fdc1af021e"), 90);
        usage.Columns.Add(I18n.Get("First financial statements", "b35c12608de7"), 145);
        usage.Columns.Add(I18n.Get("Final financial statements", "36b8ac14b2c3"), 145);
        usage.Columns.Add(I18n.Get("Free again", "0b8c7c99488d"), 160);
        layout.Controls.Add(usage);
        host.TextChanged += (_, _) => LoadRule();
        refresh.Click += (_, _) => LoadUsage();
        save.Click += (_, _) => Execute(() =>
        {
            engine.SaveAdaptiveHostRule(host.Text, (int)parallel.Value, (int)maximum.Value, (int)hours.Value, (int)bandwidth.Value);
            LoadRule();
            feedback.Text = I18n.Get("The hoster rule is stored.", "2b4b40b02d6b");
        });
        dismiss.Click += (_, _) => Execute(() => { engine.DismissAdaptiveHostSuggestion(host.Text); LoadRule(); });
        host.Text = initialHost ?? host.Items.Cast<string>().FirstOrDefault() ?? "";
        LoadRule();

        var reserveList = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true };
        var profiles = engine.AdaptiveReserveRoutes();
        foreach (var profile in profiles)
            reserveList.Items.Add(profile.Source is null ? profile.Name : $"{profile.Name} · {profile.Source}", profile.Reserve);
        var reserveTools = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 105, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        reserveTools.Controls.Add(new Label { Text = I18n.Get("Mark free profiles. They are only used for adaptive jobs when the regular outputs have reached their confirmed time limit.", "426c6a7f51d3"), MaximumSize = new Size(730, 0), AutoSize = true });
        var saveReserve = MainWindow.Button(I18n.Get("Save VPN Reserve", "09ec36057c9c"), true);
        var reserveStatus = MainWindow.MakeLabel("", DesktopAppearance.Current.Accent);
        reserveTools.Controls.Add(saveReserve);
        reserveTools.Controls.Add(reserveStatus);
        reserve.Controls.Add(reserveList);
        reserve.Controls.Add(reserveTools);
        saveReserve.Click += (_, _) => Execute(() =>
        {
            engine.SetAdaptiveReserve(reserveList.CheckedIndices.Cast<int>().Select(index => profiles[index].Id).ToArray());
            reserveStatus.Text = I18n.Get("VPN reserves are stored.", "87708cb3dbdc");
        }, reserveStatus);

        if (inlineSection is not null)
        {
            var active = inlineSection == "reserve" ? reserve : rules;
            foreach (Control section in active.Controls.Cast<Control>().ToArray()) Controls.Add(section);
            tabs.Dispose();
            if (inlineSection == "rules")
            {
                layout.AutoScroll = false;
                layout.AutoSize = true;
                layout.Dock = DockStyle.Top;
                layout.SizeChanged += (_, _) => Height = layout.Height;
            }
        }

        void LoadRule()
        {
            string name = host.Text.Trim();
            var rule = engine.AdaptiveHostRules().FirstOrDefault(item => item.Host.Equals(name, StringComparison.OrdinalIgnoreCase));
            var signal = engine.AdaptiveHostSuggestions().FirstOrDefault(item => item.Host.Equals(name, StringComparison.OrdinalIgnoreCase));
            parallel.Value = Math.Clamp(rule?.Parallel ?? 0, parallel.Minimum, parallel.Maximum);
            bandwidth.Value = Math.Clamp(rule?.BandwidthParallel ?? 0, bandwidth.Minimum, bandwidth.Maximum);
            maximum.Value = Math.Clamp(rule?.Maximum ?? 0, maximum.Minimum, maximum.Maximum);
            hours.Value = Math.Clamp(rule?.Hours ?? 1, hours.Minimum, hours.Maximum);
            evidence.Text = signal is null ? rule is { Learned: true }
                ? I18n.Get("Automatically learned rule. Changes are saved as a manual rule.", "d7472a70eebd")
                : I18n.Get("The time window counts successful downloads per public IP.", "341fcd60f212") :
                $"{signal.Signal} auf {signal.Exit}The order was successful on another IP. " +
                $"At the time of failure, {signal.Concurrent} Other transfers. Completed " +
                $"{signal.InOneHour} in 1 hour, {signal.InEightHours} in 8 hours and {signal.InTwentyFourHours} in 24 hours. " +
                I18n.Get("Is there a parallel or time limit?", "018bebeb047b");
            LoadUsage();
        }

        void LoadUsage()
        {
            usage.Items.Clear();
            foreach (var item in engine.AdaptiveHostUsage(host.Text))
                usage.Items.Add(new ListViewItem([item.Exit, item.Completed.ToString(), item.First.ToLocalTime().ToString("g"),
                    item.Last.ToLocalTime().ToString("g"), item.AvailableAt?.ToLocalTime().ToString("g") ?? I18n.Get("Now", "43c73f447cc5")]));
        }

        void Execute(Action action, Label? message = null)
        {
            try { action(); }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                if (inlineSection is not null) (message ?? feedback).Text = I18n.Display(error.Message);
                else MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static Control Row(string title, Control input)
        {
            var row = new FlowLayoutPanel { Width = 735, Height = 34, WrapContents = false };
            row.Controls.Add(new Label { Text = title, Width = 337, Height = 27, TextAlign = ContentAlignment.MiddleLeft });
            row.Controls.Add(input);
            return row;
        }
    }
}
