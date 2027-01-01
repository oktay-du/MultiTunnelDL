using MultiTunnelDL.Core;

internal sealed class DownloadDecisionWindow : Form
{
    public DownloadDecisionWindow(Engine engine, string id)
    {
        ServicesWindow.Style(this, I18n.Get("Download · Account and routing", "984142f0212c"), new Size(790, 460));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(415,310);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=4,ColumnCount=1,Padding=new Padding(14)};
        for(int n=0;n<4;n++)grid.RowStyles.Add(n==2?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        Controls.Add(grid);
        var detail = MainWindow.Editor("", multiline: true);
        detail.ReadOnly = true;
        detail.TabIndex=1;
        DesktopAccess.Identify(detail,"decisionText",I18n.Get("Account, routing and receipts", "f0c2c15187dd"));
        var status=new Label{AutoSize=true,UseMnemonic=false};
        DesktopAccess.Status(status,"decisionStatus","Routing");
        var buttons = MainWindow.Toolbar();
        buttons.TabIndex=2;buttons.WrapContents=true;
        var refresh = MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"), true);
        var find=new DetailSearch(this,detail,"decision",refresh.PerformClick);
        var copy = MainWindow.Button(I18n.Get("Copying the diagnosis", "037461fb3653"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        DesktopAccess.Identify(refresh,"decisionRefresh",I18n.Get("Update stored information", "6f28e3ef9769"));
        DesktopAccess.Identify(copy,"decisionCopy",I18n.Get("Copying the diagnosis", "037461fb3653"));
        copy.AccessibleDescription=I18n.Get("Copies the full diagnosis including account and connection details.", "f7d1f3befdaf");
        DesktopAccess.Identify(close,"decisionClose",I18n.Get("Close", "b808f6e97075"));
        buttons.Controls.AddRange([refresh, copy, close]);
        grid.Controls.Add(status,0,0);
        grid.Controls.Add(find,0,1);
        grid.Controls.Add(detail,0,2);
        grid.Controls.Add(buttons,0,3);
        refresh.Click += (_, _) => ShowDecision();
        copy.Click += (_, _) => {
            try{Clipboard.SetText(detail.Text);status.Text=I18n.Get("Diagnosis copied to the clipboard.", "046e62fc7bf9");}
            catch(System.Runtime.InteropServices.ExternalException){status.Text=I18n.Get("Intermediate storage is not available at the moment.", "792d49f27a41");}
        };
        close.DialogResult=DialogResult.Cancel;
        CancelButton=close;
        DesktopAccess.Dialog(this,grid,new Size(718,410),detail,buttons,find);
        Shown+=(_,_)=>detail.Focus();
        ShowDecision();

        static IEnumerable<string> PathChangeLines(DownloadTransportPathChange[] changes, DownloadTransportHop[] configured,
            DownloadTransportHop[] opened, string indent)
        {
            foreach (var change in changes)
            {
                var planned = change.ConfiguredIndex is int expected ? configured[expected] : null;
                var actual = change.OpenedIndex is int observed ? opened[observed] : null;
                string text = change.Code switch
                {
                    "order-changed" => $"Order changed · {actual?.Label}",
                    "adapter-unobserved" => $"Adaptor unobserved · {planned?.Label}",
                    "adapter-changed" => $"Changed adapter · {planned?.WindowsAdapterId} → {actual?.WindowsAdapterId}",
                    "not-observed" => $"Planned stage unobserved · {planned?.Label}",
                    _ => $"Additional stage · {actual?.Label}"
                };
                yield return indent + text;
            }
        }

        static string PathStatus(string status) => status switch
        {
            "local-only" => I18n.Get("Local processing", "fcc3abd2b9d7"), "unobserved" => I18n.Get("Open path not yet observed", "05dca95bec4f"),
            "missing-plan" => I18n.Get("No chain stored in the receipt", "644db8ceaa94"), "matching" => I18n.Get("Levels are opened as configured", "fbd966e4aa85"),
            "additional-hops" => I18n.Get("Further steps open", "909762a869eb"), "different" => I18n.Get("Open steps deviate", "f2759b766dea"), _ => status
        };

        void ShowDecision()
        {
            try
            {
                var task = engine.TaskDetails(id);
                var info = task.Decision;
                var lines = new List<string>
                {
                    $"{info.Host} · {info.State}",
                    info.Detail,
                    "",
                    $"Account · {info.Account ?? I18n.Get("Without account", "53da42405357")}{(info.Provider is null ? "" : " / " + info.Provider)}{(info.Tariff is null ? "" : " / " + info.Tariff)}",
                    $"Hosterregel · {info.Rule ?? "Standard"}",
                    $"Route · {info.Route ?? "Waiting"}",
                    $"Fixed route definition · {task.RequiredRouteId ?? I18n.Get("Automatic selection", "8a17f90eb2e6")}",
                    $"Recently measured initial IP of the route · {info.ExitAddress ?? "Unknown"}",
                    $"Hoster limit for {info.LimitHost} · {info.RouteLimit} per route or known source IP" +
                        (info.RouteInUse is int occupied ? $" · {occupied} aktiv" : ""),
                    $"queue · {info.QueueInUse}/{info.QueueLimit} aktiv"
                };
                if (info.AccountLimit is int accountLimit) lines.Add($"{I18n.Get("Account ·", "6a84c3a98ed2")} {info.AccountInUse}/{accountLimit} aktiv");
                if (info.RetryAt is DateTimeOffset retry) lines.Add($"{I18n.Get("At the earliest again ·", "f3dcd2f71cf0")} {retry.ToLocalTime():g}");
                if (info.Failure is { } failure && failure.Message != info.Detail) lines.Add($"{I18n.Get("Last mistake ·", "937db063cddf")} {failure.Message}");
                if (task.TransportRuns.Length > 0)
                {
                    lines.Add("");
                    lines.Add(I18n.Get("Transport per test", "6f8985863155"));
                    foreach (var run in task.TransportRuns.Reverse())
                    {
                        string status = run.Status switch
                        {
                            "finished" => "Finished", "local-finished" => I18n.Get("Locally Completed", "ebc7cd72eda0"), "failed" => "Failed",
                            "waiting" => "Waiting", "paused" => "Paused", "skipped" => "Skipped",
                            "local-failed" => I18n.Get("Local audit failed", "0ad0a00fae6e"),
                            "conflict" => I18n.Get("Conflict of objectives", "87ffcb69c9f6"), "running" => "Running", _ => run.Status
                        };
                        lines.Add($"{run.StartedAt.ToLocalTime():g} · {status}" +
                            (run.FailureCode is { } code ? $" · {code}" : ""));
                        var path = run.OpenedPath.Length == 0 ? "—" : string.Join(" → ", run.OpenedPath.Select(hop => hop.Label));
                        lines.Add($"  {I18n.Get("Open Transport ·", "d9d6336a3f1e")} {path} · {PathStatus(run.PathStatus)}");
                        if (run.Id is { } receiptId) lines.Add($"  {I18n.Get("Proof of proof", "52947d0640c2")} {receiptId}");
                        if (run.SelectedRouteLabel is not null || run.OpenedPath.Length == 0 && run.Status != "local-finished")
                            lines.Add($"  {I18n.Get("Selected route ·", "e5ab3eec5697")} {run.SelectedRouteLabel ?? run.SelectedRouteId}");
                        if (run.ConfiguredPath.Length > 0)
                            lines.Add($"  {I18n.Get("Configured chain ·", "10aca24c6928")} {string.Join(" → ", run.ConfiguredPath.Select(hop => hop.Label))}");
                        lines.AddRange(PathChangeLines(run.PathChanges, run.ConfiguredPath, run.OpenedPath, "  "));
                        if (run.Exit is { } observed) lines.Add($"  {I18n.Get("Output", "8728cf4697c2")} {observed.Address} {I18n.Get("· Checked by", "abe828c1cc67")} {observed.CheckedAt.ToLocalTime():HH:mm:ss}" +
                            (observed.Reused ? (" " + I18n.Get("· Taken over from the same transport", "c004c894533b")) : ""));
                        if (run.TransportReadyAt is { } ready) lines.Add($"  {I18n.Get("Transportation ready ·", "f88119fef475")} {ready.ToLocalTime():HH:mm:ss}");
                        if (run.TransferStartedAt is { } transfer) lines.Add($"  {I18n.Get("Protocol started ·", "566ca9d132f5")} {transfer.ToLocalTime():HH:mm:ss}");
                        if (run.Secondary is { } second)
                        {
                            var secondPath = second.OpenedPath.Length == 0 ? second.SelectedRouteLabel ?? second.RouteId : string.Join(" → ", second.OpenedPath.Select(hop => hop.Label));
                            var secondStatus = second.Outcome switch
                            {
                                "usable" => "verwendbar", "shared-exit" => I18n.Get("Same output", "898657f735ec"),
                                "exit-unconfirmed" => I18n.Get("Unconfirmed exit", "ada56448681b"), "route-changed" => I18n.Get("Route changed", "e6d227f45a08"),
                                "requested" => I18n.Get("Requested", "04e9ad7078e6"), "transport-open" => I18n.Get("Open", "ec5e95d38cb0"),
                                "ineligible" or "same-transport" or "peer-tcp-unavailable" => I18n.Get("Not available", "9a98b3d0d737"),
                                "timeout" => I18n.Get("Timeout", "fa5a417d68d3"), "cancelled" => I18n.Get("Cancelled", "81ed06b1e218"), _ => I18n.Get("Failed", "3004002a782a")
                            };
                            lines.Add($"  {I18n.Get("Second torrent transport ·", "18d232a768c4")} {secondStatus} · {secondPath} · {PathStatus(second.PathStatus)}");
                            if (second.ConfiguredPath.Length > 0)
                                lines.Add($"    {I18n.Get("Configured chain ·", "10aca24c6928")} {string.Join(" → ", second.ConfiguredPath.Select(hop => hop.Label))}");
                            lines.AddRange(PathChangeLines(second.PathChanges, second.ConfiguredPath, second.OpenedPath, "    "));
                            if (second.Exit is { } secondExit) lines.Add($"    {I18n.Get("Output", "8728cf4697c2")} {secondExit.Address} {I18n.Get("· Checked by", "abe828c1cc67")} {secondExit.CheckedAt.ToLocalTime():HH:mm:ss}");
                        }
                    }
                }
                if (info.History.Length > 0)
                {
                    lines.Add("");
                    lines.Add(I18n.Get("Final decisions", "1194faf0c9ef"));
                    foreach (var item in info.History.Reverse())
                        lines.Add($"{item.At.ToLocalTime():g} · {item.Detail}" +
                            (item.Route is null ? "" : $" · Route {item.Route}") +
                            (item.Account is null ? "" : $" · Account {item.Account}"));
                }
                detail.Lines = [.. lines];
                if(!find.HasQuery){detail.SelectionStart=0;detail.ScrollToCaret();}
                status.Text=$"{I18n.Get("Recorded information ·", "2361d7e4ffbf")} {task.TransportRuns.Length} Transportversuche · {info.History.Length} {I18n.Get("Decisions", "0ee337842570")}";
                copy.Enabled=detail.TextLength>0;
            }
            catch (FormatException error) { detail.Text = I18n.Display(error.Message); status.Text=I18n.Get("No current evidence available.", "8a6febcaffd3");copy.Enabled=false; }
        }
    }
}
