using MultiTunnelDL.Core;

internal sealed class RouteServicesWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ListView routes = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false,
        ShowItemToolTips = true, BackColor = Color.FromArgb(24, 34, 46), ForeColor = Color.FromArgb(235, 242, 246)
    };
    private readonly Label status = MainWindow.MakeLabel("", Color.Silver);
    private CancellationTokenSource? scan;

    internal RouteServicesWindow(Engine engine)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Service verification of connections", "eb3a749347f1"), new Size(960, 510));
        MinimumSize = new Size(700, 370);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), RowCount = 3, ColumnCount = 1 };
        grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(grid);
        var buttons = MainWindow.Toolbar();
        var selected = MainWindow.Button(I18n.Get("Checking selection", "f4773ba0a485"));
        var all = MainWindow.Button(I18n.Get("Check all available checks", "637342e6b73c"), true);
        var stop = MainWindow.Button(I18n.Get("Stop", "39ff84785ea9"));
        stop.Enabled=false;
        selected.Click+=async(_,_)=>await Check(routes.SelectedItems.Cast<ListViewItem>().Select(item=>(string)item.Tag!).ToArray());
        all.Click+=async(_,_)=>await Check(null);
        stop.Click+=(_,_)=>scan?.Cancel();
        var minutes=new NumericUpDown{Minimum=0,Maximum=1440,Width=88,Value=engine.IdleServiceProbeMinutes(),AccessibleName=I18n.Get("Test interval in minutes", "73f250c7212c")};
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"));
        save.Click+=(_,_)=>{
            try{
                engine.SetIdleServiceProbeMinutes((int)minutes.Value);
                status.Text=minutes.Value==0?I18n.Get("Automatic check turned off.", "969f3a9a62fd"):$"{I18n.Get("Automatic checking of all", "c972e1608c13")} {minutes.Value} {I18n.Get("minutes in idle.", "d3054f23ccf1")}";
            }catch(Exception error) when(error is IOException or UnauthorizedAccessException or FormatException){status.Text=I18n.Display(error.Message);}
        };
        buttons.WrapContents=true;
        buttons.Controls.AddRange([selected,all,stop,MainWindow.MakeLabel(I18n.Get("In idle · minutes (0 = off)", "77f3fc9d2565"),ForeColor),minutes,save]);
        grid.Controls.Add(buttons, 0, 0);
        routes.Columns.Add("Route", 298);
        routes.Columns.Add("HTTPS", 85);
        routes.Columns.Add("TCP-Tracker", 102);
        routes.Columns.Add("DHT", 80);
        routes.Columns.Add("UDP-Tracker", 102);
        routes.Columns.Add("NNTP/TLS", 100);
        grid.Controls.Add(routes, 0, 1);
        status.AutoSize = true;
        status.Text = I18n.Get("Accessibility and protocol responses are checked.", "fb38b51e2aa9");
        grid.Controls.Add(status, 0, 2);
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
        RefreshRows();

        async Task Check(string[]? ids)
        {
            if (scan is not null || ids is { Length: 0 }) return;
            using var active = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            scan = active;
            selected.Enabled = all.Enabled = false;
            stop.Enabled = true;
            status.Text = I18n.Get("Service examination is ongoing …", "b480ba0053ca");
            try
            {
                var measured = await engine.CheckRouteServices(ids ?? [], active.Token);
                if (!IsDisposed)
                {
                    int torrent = measured.Count(item => item.Dht.Confirmed && item.UdpTracker.Confirmed);
                    int news = measured.Count(item => item.Nntp.Confirmed);
                    status.Text = $"{measured.Length} {I18n.Get("checked ·", "39670900e88b")} {torrent} {I18n.Get("with DHT and UDP tracker ·", "523473211868")} {news} {I18n.Get("with NNTP/TLS", "256edeb3c420")}";
                }
            }
            catch (OperationCanceledException) when (active.IsCancellationRequested)
            { if (!IsDisposed) status.Text = I18n.Get("Test stopped. Completed measurements remain visible.", "5edba5f05b1d"); }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or
                OperationCanceledException or InvalidOperationException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                scan = null;
                if (!IsDisposed)
                {
                    RefreshRows();
                    selected.Enabled = all.Enabled = true;
                    stop.Enabled = false;
                }
            }
        }
    }

    private void RefreshRows()
    {
        var checkedRoutes = engine.RouteServiceResults().ToDictionary(item => item.Id, StringComparer.Ordinal);
        var available = engine.ServiceProbeRoutes();
        routes.BeginUpdate();
        try
        {
            routes.Items.Clear();
            foreach (var route in available)
            {
                var result = checkedRoutes.GetValueOrDefault(route.Id);
                if (result is not { Fresh: true }) { routes.Items.Add(new ListViewItem([route.Name, "—", "—", "—", "—", "—"]) { Tag = route.Id }); continue; }
                RouteServiceProbe[] checks = [result.Https, result.TcpTracker, result.Dht, result.UdpTracker, result.Nntp];
                var row = new ListViewItem([route.Name, .. checks.Select(Label)]) { Tag = route.Id };
                var tested = $"Tested on {result.CheckedAt.ToLocalTime():g} · 30 minutes valid";
                row.ToolTipText = string.Join(Environment.NewLine, checks.Select((check, index) =>
                    $"{routes.Columns[index + 1].Text} · {check.Detail}").Prepend(tested));
                routes.Items.Add(row);
            }
        }
        finally { routes.EndUpdate(); }
    }

    private static string Label(RouteServiceProbe probe) => probe.Status switch
    {
        "ok" => "Reachable",
        "failed" => I18n.Get("Error", "f6cc01cb7edb"),
        "unsupported" => I18n.Get("Unsuitable", "0e51ea8fffd5"),
        _ => I18n.Get("Open", "64509e1af49c")
    };
}
