using MultiTunnelDL.Core;

internal sealed class BandwidthWindow : Form
{
    private sealed record Entry(string Id, string Name)
    {
        public override string ToString() => Name;
    }
    private readonly Engine engine;
    private BandwidthView view;
    private BandwidthTarget[] targets = [];
    private readonly ComboBox direction = Choice(I18n.Get("Direction", "73ea47c950ba"), 120);
    private readonly ComboBox scope = Choice(I18n.Get("Limitation for", "8e250354f5a3"), 155);
    private readonly ComboBox target = Choice(I18n.Get("Service, route, exit or order", "19c74fdbc67f"), 340);
    private readonly NumericUpDown limit = new() { AccessibleName = I18n.Get("Maximum value in KiB per second", "e25a537f3f25"), Maximum = 1000000, Width = 115, ThousandsSeparator = true };
    private readonly NumericUpDown weight = new() { AccessibleName = I18n.Get("Relative weight of service", "a66c4296abd1"), Minimum = 1, Maximum = 100, Width = 75 };
    private readonly Label summary = TextLine("");
    private readonly Label help = TextLine("");
    private readonly Button save = MainWindow.Button(I18n.Get("Rule & Store", "dced3d9c04d5"), true);
    private readonly Button remove = MainWindow.Button(I18n.Get("&remove", "c36fc47b4fc0"));
    private readonly Button smart = MainWindow.Button("");
    private readonly ListView rules = Rows(I18n.Get("Memory of boundaries", "9f6b81d190f5"));
    private readonly ListView active = Rows(I18n.Get("Current allotted instalments", "ecb377cdc2df"));
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 800 };
    private static Label TextLine(string text) => MainWindow.MakeLabel(text, DesktopAppearance.Current.Text);
    private static ListView Rows(string name) => new() { Dock = DockStyle.Fill, AccessibleName = name,
        View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
    private static ComboBox Choice(string name, int width) => new() { AccessibleName = name, Width = width,
        DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = Math.Max(width, 240), IntegralHeight = false, DropDownHeight = 305 };
    private static string Id(ComboBox box) => (box.SelectedItem as Entry)?.Id ?? "";
    private static void SelectKey(ComboBox box, string key) =>
        box.SelectedItem = box.Items.Cast<Entry>().FirstOrDefault(e => e.Id == key);
    private static string Rate(int n) => n == 0 ? "unbegrenzt" : $"{n:N0} KiB/s";
    private static string Way(string id) => id == "down" ? "Download" : "Upload";
    private string LabelFor(string type, string key) => key == "*" ? type switch
    {
        "global" => I18n.Get("All transfers", "9edd71c97f3d"), "service" => I18n.Get("Other services together", "b5965f33fc12"),
        "exit" => I18n.Get("Per output", "e710acd275fc"), "job" => I18n.Get("Per order", "ef389790ba86"), _ => I18n.Get("Per route", "40344a4de14e")
    } : targets.FirstOrDefault(t => t.Scope == type && t.Key == key)?.Label ?? key;

    internal BandwidthWindow(Engine engine)
    {
        this.engine = engine;
        view = engine.Bandwidth();
        ServicesWindow.Style(this, I18n.Get("Allocate bandwidth", "a38223225607"), new(930, 625));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new(735, 520);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new(14), AutoScroll = true };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) layout.RowStyles.Add(i == 4 ? new(SizeType.Percent, 100) : new(SizeType.AutoSize));
        Controls.Add(layout);
        var heading = MainWindow.Toolbar();
        heading.WrapContents = true;
        heading.Controls.AddRange([direction, scope, target]);
        var amounts = MainWindow.Toolbar();
        amounts.WrapContents = true;
        amounts.Controls.AddRange([TextLine("Max. KiB/s"), limit, TextLine(I18n.Get("Weight", "d9cf8b745e5c")), weight, save, remove]);
        direction.Items.AddRange([new Entry("down","Download"),new Entry("up","Upload")]);
        scope.Items.AddRange([new Entry("global",I18n.Get("Total", "a36bce47fdac")),new Entry("service",I18n.Get("Service", "ecc4f77cf213")),new Entry("route","Route"),
            new Entry("exit",I18n.Get("Initial IP", "fc6aee698df2")),new Entry("job",I18n.Get("Contract", "60c8820ffaf3"))]);
        direction.SelectedIndex = scope.SelectedIndex = 0;
        var tabs = new TabControl { Dock = DockStyle.Fill, MinimumSize = new(600,150) };
        tabs.TabPages.Add(I18n.Get("Rules", "582936c918d2"));
        tabs.TabPages.Add(I18n.Get("Allocation", "fa8712646d8f"));
        tabs.TabPages[0].Controls.Add(rules);
        tabs.TabPages[1].Controls.Add(active);
        foreach (var (name, width) in new[] { (I18n.Get("Direction", "73ea47c950ba"),112), (I18n.Get("Area", "14d5fc54b22c"),123), (I18n.Get("Destination", "f487ce396018"),305), ("Maximum",135), (I18n.Get("Weight", "d9cf8b745e5c"),90) })
            rules.Columns.Add(name, width);
        foreach (var (name, width) in new[] { (I18n.Get("Direction", "73ea47c950ba"),99), (I18n.Get("Service", "ecc4f77cf213"),87), ("Route",150), (I18n.Get("Contract", "60c8820ffaf3"),160),
            (I18n.Get("Priority", "787e02f4cc65"),69), (I18n.Get("KiB/s allocated", "c880b43ff195"),119), (I18n.Get("Waiting", "6a61e4e02dfb"),72), (I18n.Get("Output", "8728cf4697c2"),145) }) active.Columns.Add(name,width);
        var bottom = MainWindow.Toolbar();
        bottom.WrapContents = true;
        var reload = MainWindow.Button(I18n.Get("&Update", "1698b52cfe59"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        bottom.Controls.AddRange([smart, reload, close]);
        summary.Padding = new(0,0,0,8);
        help.MaximumSize = new(820,0);
        var notice = TextLine(I18n.Get("The allocation applies to controlled user data, weekly schedule and individual boundaries apply additionally. External programs manage their own speed.", "b30629091e21"));
        notice.MaximumSize = new(830, 0);
        layout.Controls.Add(summary,0,0);
        layout.Controls.Add(heading,0,1);
        layout.Controls.Add(amounts,0,2);
        layout.Controls.Add(help,0,3);
        layout.Controls.Add(tabs,0,4);
        layout.Controls.Add(notice,0,5);
        layout.Controls.Add(bottom,0,6);
        scope.SelectedIndexChanged += (_,_) => Populate();
        direction.SelectedIndexChanged += (_,_) => Edit();
        target.SelectedIndexChanged += (_,_) => Edit();
        rules.SelectedIndexChanged += (_,_) =>
        {
            if (rules.SelectedItems.Count != 1 || rules.SelectedItems[0].Tag is not BandwidthRule rule) return;
            SelectKey(direction,rule.Direction);
            SelectKey(scope,rule.Scope);
            SelectKey(target,rule.Key);
            Edit();
        };
        save.Click += (_,_) => Change(new(view.Revision,Id(direction),Id(scope),Id(target),(int)limit.Value,(int)weight.Value));
        remove.Click += (_,_) => Change(new(view.Revision,Id(direction),Id(scope),Id(target),Remove:true));
        smart.Click += (_,_) => Change(new(view.Revision,"down","smart","*",view.Smart ? 0 : 1));
        reload.Click += (_,_) => Reload();
        timer.Tick += (_,_) => { if (tabs.SelectedIndex == 1) RefreshRates(); };
        tabs.SelectedIndexChanged += (_,_) => { if (tabs.SelectedIndex == 1) RefreshRates(); };
        VisibleChanged+=(_,_)=>{timer.Enabled=Visible;if(Visible)Reload();};
        Reload();
    }

    private void Change(BandwidthChange command)
    {
        try { engine.ChangeBandwidth(command); Reload(); }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
        { help.Text = I18n.Display(error.Message); }
    }

    private void Reload()
    {
        view = engine.Bandwidth();
        targets = engine.BandwidthTargets(labels:true);
        summary.Text = $"{I18n.Get("Effective ↓", "4a51ceb41f85")} {Rate(view.EffectiveDownloadKiB)}    ↑ {Rate(view.EffectiveUploadKiB)}    {I18n.Get("· Prefer rare parts", "af4594d07247")} {(view.Smart ? "an" : "aus")}";
        smart.Text = view.Smart ? I18n.Get("Priority to disconnect rare parts", "e81e64b3e113") : I18n.Get("Preferred Rare Parts", "726a24f6a5ce");
        rules.BeginUpdate();
        try
        {
            rules.Items.Clear();
            BandwidthRule[] all = [new("down","global","*",view.DownloadKiB),new("up","global","*",view.UploadKiB),..view.Rules];
            foreach (var r in all)
            {
                string title = scope.Items.Cast<Entry>().First(e => e.Id == r.Scope).Name;
                var row = new ListViewItem(new[] { Way(r.Direction), title, LabelFor(r.Scope,r.Key), Rate(r.LimitKiB),
                    r.Scope == "service" ? r.Weight.ToString() : "–" }) { Tag = r };
                row.ToolTipText = row.SubItems[2].Text;
                rules.Items.Add(row);
            }
        }
        finally { rules.EndUpdate(); }
        Populate();
    }

    private void Populate()
    {
        string previous = Id(target), type = Id(scope);
        target.BeginUpdate();
        try
        {
            target.Items.Clear();
            IEnumerable<string> keys = type == "service" ? view.Services : targets.Where(t => t.Scope == type).Select(t => t.Key);
            foreach (string key in keys.Prepend("*").Concat(view.Rules.Where(r => r.Scope == type).Select(r => r.Key)).Distinct())
                target.Items.Add(new Entry(key, LabelFor(type,key)));
            SelectKey(target,previous);
            if (target.SelectedIndex < 0) target.SelectedIndex = 0;
        }
        finally { target.EndUpdate(); }
        Edit();
    }

    private void Edit()
    {
        string type = Id(scope), way = Id(direction), key = Id(target);
        var selected = view.Rules.FirstOrDefault(r => r.Scope == type && r.Direction == way && r.Key == key);
        limit.Value = type == "global" ? way == "down" ? view.DownloadKiB : view.UploadKiB : selected?.LimitKiB ?? 0;
        weight.Enabled = type == "service";
        weight.Value = selected?.Weight ?? 1;
        remove.Enabled = selected != null || type == "global" && limit.Value > 0;
        save.Enabled = key.Length > 0;
        help.Text = type switch
        {
            "service" => I18n.Get("Weights distribute free capacity proportionately, about 50 / 30 / 20. A maximum of 0 leaves the portion open upwards.", "1a1bbeca0f9c"),
            "exit" => I18n.Get("Tunnels with the same known output share the limit, unknown outputs form a separate group, and no IP query is made.", "1759ae75e0bb"),
            "job" => I18n.Get("All connections of this order share the maximum. For uploads, the order selection applies to assigned torrents.", "9aff7006fb07"),
            _ => I18n.Get("0 cancels this limit. Free capacity goes to waiting orders as long as no other limit applies.", "6a95061db581")
        };
    }

    private void RefreshRates()
    {
        active.BeginUpdate();
        try
        {
            active.Items.Clear();
            foreach (var row in engine.Bandwidth().Active)
                active.Items.Add(new ListViewItem(new[] { Way(row.Direction), row.Service, LabelFor("route",row.Route),
                    LabelFor("job",row.Job), row.Priority.ToString(), row.AssignedKiB?.ToString("N1") ?? "offen",
                    row.Waiting.ToString(), LabelFor("exit",row.ExitGroup) }));
            if (active.Items.Count == 0) active.Items.Add(I18n.Get("No waiting data requirements", "ba78fb64db8a"));
        }
        finally { active.EndUpdate(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }
}
