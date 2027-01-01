using MultiTunnelDL.Core;

internal sealed class SearchSourceWindow : Form
{
    internal string? RetrySource { get; private set; }

    internal SearchSourceWindow(Func<SearchSourceUpdate[]> read, Func<bool> canRetry, Func<SearchHit, bool> matches)
    {
        ServicesWindow.Style(this, I18n.Get("Status of search sources", "e150196c4773"), new Size(890, 485));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(430,320);
        var list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            ShowItemToolTips = true, BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text,
            AccessibleName = I18n.Get("Duration and status per search source", "f0d459dd7f5a")
        };
        list.Columns.Add(I18n.Get("Source", "0378894a522e"), 244);
        list.Columns.Add("Status", 130);
        list.Columns.Add(I18n.Get("Duration", "956ba2f5f971"), 88);
        list.Columns.Add(I18n.Get("Results", "35e122b84ca2"), 70);
        list.Columns.Add(I18n.Get("Connection", "036781f17340"), 200);
        list.Columns.Add(I18n.Get("Notification", "1b5c331c689d"), 240);
        var details = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text,
            AccessibleName = I18n.Get("Attempts of the selected search source", "7cee69ef33c7")
        };
        list.Name="sourceStates";
        const string tableHelp="Duration and status per search source. F6 reads the information for selection.";
        list.AccessibleDescription=tableHelp;
        var announceTable=DesktopAccess.AfterInput(list,direct:true,onlyWhileFocused:true);
        list.GotFocus+=(_,_)=>announceTable(tableHelp);
        list.LostFocus+=(_,_)=>announceTable("");
        details.Name="sourceAttempts";
        var retry = MainWindow.Button(I18n.Get("Searching again", "b99af6ffce79"));
        DesktopAccess.Identify(retry,"sourceRetry",I18n.Get("Search for selected source again", "3f5c29366074"));
        retry.Enabled = false;
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        list.SelectedIndexChanged += (_, _) => FillSelection();
        close.Name="sourceClose";
        string overview="";
        var count=new SnapshotStatus(()=>tableHelp+Environment.NewLine+overview+Environment.NewLine+
            (list.SelectedItems.Count==1 ? details.AccessibleName : I18n.Get("No search source selected.", "d2f60be030d7")))
            {AutoSize=true,UseMnemonic=false,ForeColor=DesktopAppearance.Current.Muted};
        DesktopAccess.Status(count,"sourceTotals","Suchverlauf");
        var refresh=SelectionAccess.Button("sourceRefresh",I18n.Get("Refresh", "96bf0098166f"),I18n.Get("F5 updates the display from the existing results.", "756f36326a5c"));
        var freeze=new CheckBox{Text=I18n.Get("Stop display", "86751493674a"),AutoSize=true,Name="sourcePause",Checked=DesktopAppearance.Current.ReduceMotion};
        freeze.AccessibleDescription=I18n.Get("Stops the advertisement for reading and continues the ongoing search.", "0922721ed535");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        details.Dock=DockStyle.Top;
        details.Height=118;
        layout.Controls.Add(count,0,0);
        layout.Controls.Add(list, 0, 1);
        layout.Controls.Add(details, 0, 2);
        var actions = MainWindow.Toolbar();
        actions.WrapContents=true;
        actions.Controls.AddRange([freeze,refresh,retry,close]);
        layout.Controls.Add(actions, 0, 3);
        Controls.Add(layout);

        retry.Click += (_, _) =>
        {
            if (Selected() is not { Status.CanRetry: true } update || !canRetry()) return;
            if(!read().Any(x=>x.Status.Id==update.Status.Id && x.Status.CanRetry))
            {
                RefreshSources();
                return;
            }
            RetrySource = update.Status.Id;
            DialogResult = DialogResult.OK;
        };
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        DesktopAccess.Reflow(this,layout,list,6,list,details,actions);
        refresh.Click+=(_,_)=>RefreshSources();
        // Some readers skip live regions while the details field has focus.
        // Announce the user's toggle, never the one-second refresh or source data.
        string ViewState()=>freeze.Checked
            ? I18n.Get("Only the display is stopped, ongoing searches are continued, and F5 updates the display.", "d47a81d19e63")
            : I18n.Get("Automatic display active.", "d9fc81423928");
        var announceView=DesktopAccess.AfterInput(freeze,direct:true);
        freeze.CheckedChanged+=(_,_)=>{
            timer.Enabled=!freeze.Checked && Visible;
            RefreshSources();
            announceView(ViewState());
        };
        KeyDown+=(_,e)=>{
            if(e.Handled)return;
            var action=KeyboardCommands.Resolve("source-status",e.KeyData);
            if(action=="help")KeyboardCommands.Help(this,"source-status");
            else if(action=="refresh")RefreshSources();
            else if(action=="freeze")freeze.Checked=!freeze.Checked;
            else return;
            e.SuppressKeyPress=true;
        };
        timer.Tick += (_, _) => RefreshSources();
        // Populate before initial focus so the reader does not report an empty list.
        Load += (_, _) => RefreshSources();
        Shown += (_, _) =>
        {
            list.Focus();
            announceTable(tableHelp);
            timer.Enabled=!freeze.Checked;
        };
        Disposed += (_, _) => timer.Dispose();
        FormClosed += (_, _) => timer.Stop();

        static string ConnectionText(SearchConnection connection) => connection.Mode switch
        {
            "external-unobserved" => I18n.Get("Local qBittorrent API · External search", "2e2113d5c2bc"),
            "local-api" => $"Local API · {connection.Host}",
            _ when connection.GnutellaOob is { } oob => $"{connection.RouteId} · {oob.Status}",
            _ => $"{connection.RouteId} · {connection.Host}"
        };

        void RefreshSources()
        {
            var updates=read();
            var ids=updates.Select(x=>x.Status.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var current=Selected()?.Status.Id;
            list.BeginUpdate();
            try
            {
                for(int i=list.Items.Count-1;i>=0;i--)
                    if(!ids.Contains(list.Items[i].Name))list.Items.RemoveAt(i);
                var now = DateTimeOffset.UtcNow;
                foreach (var update in updates.OrderBy(item => item.Status.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    var source = update.Status;
                    var duration = source.Duration ?? (source.StartedAt is { } started ? now - started : null);
                    string phase = PhaseText(source.Phase.ToString().ToLowerInvariant());
                    if (source.Attempt > 1) phase += $" {I18n.Get("· Attempt", "e615682f620e")} {source.Attempt}";
                    int count = update.Hits?.Length ?? source.Count;
                    string[] cells = [source.Name, phase, duration is { } elapsed ? $"{Math.Max(0, elapsed.TotalSeconds):0.00} s" : "—",
                        count > 0 || source.Phase == SearchSourcePhase.Completed ? count.ToString() : "—",
                        source.Connection is { } connection ? ConnectionText(connection) : "—", string.Join(" · ", source.Errors ?? [])];
                    var tooltip = string.Join(Environment.NewLine, new[] { cells[^2], cells[^1] }
                        .Append(source.Connection?.PackageSha256).Where(value => !string.IsNullOrWhiteSpace(value)));
                    if (list.Items[source.Id] is not { } row)
                    {
                        list.Items.Add(new ListViewItem(cells) { Name = source.Id, ToolTipText = tooltip, Tag = update });
                        continue;
                    }
                    for (int index = 0; index < cells.Length; index++)
                        if (row.SubItems[index].Text != cells[index]) row.SubItems[index].Text = cells[index];
                    row.ToolTipText = tooltip;
                    row.Tag = update;
                }
            }
            finally { list.EndUpdate(); }
            if(list.Items.Count>0 && list.SelectedItems.Count==0)
            {
                var item=(current==null?null:list.Items[current])??list.Items[0];
                item.Selected=true;
                item.Focused=true;
            }
            int busy=updates.Count(x=>x.Status.Phase is SearchSourcePhase.Running or SearchSourcePhase.Waiting);
            int open=updates.Count(x=>x.Status.CanRetry);
            overview=$"{updates.Length} {(updates.Length==1?I18n.Get("Source", "0378894a522e"):I18n.Get("Sources", "c7860048458f"))} · {busy} {I18n.Get("open ·", "c0c8703e15bd")} {open} {I18n.Get("with repetition capability ·", "700c0f244b88")} {ViewState()}";
            if(count.Text!=overview)count.Text=overview;
            FillSelection();
        }

        SearchSourceUpdate? Selected() => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as SearchSourceUpdate : null;

        void FillSelection()
        {
            var update = Selected();
            retry.Enabled = update?.Status.CanRetry == true && canRetry();
            string text = I18n.Get("Select a source to see their search attempts.", "ce6637fbb99a");
            string name = I18n.Get("Attempts of the selected search source", "7cee69ef33c7");
            if (update is { } selected)
            {
                var source = selected.Status;
                string phase=PhaseText(source.Phase.ToString().ToLowerInvariant());
                int hits=selected.Hits?.Length??source.Count;
                name=$"{I18n.Get("Search source", "61915a82e483")} {source.Name}. {phase}. {hits:N0} {I18n.Get("Trials of the selected search source", "5292dd55d513")}";
                var current = $"Test {source.Attempt} · {phase} · " +
                    $"{source.Count:N0} reported · {selected.Hits?.Length ?? 0:N0} Available" +
                    (selected.Hits is { } received ? $" · {received.Count(hit => hit.Sources().Any(matches)):N0} passend" : "") +
                    (source.Connection?.GnutellaOob is { } oob ? $" · {oob.Status}" +
                        (oob.UsableUdpResults is int udp ? $" · {udp:N0} UDP hits usable" : "") +
                        (oob.AcknowledgementFailures > 0 ? $" · {oob.AcknowledgementFailures:N0} UDP responses failed" : "") +
                        (oob.WrongInterfaceDatagrams > 0 ? $" · {oob.WrongInterfaceDatagrams:N0} Packages discarded on other adapters" : "") : "");
                var earlier = selected.PreviousAttempts.Reverse().Select(attempt =>
                    $"Test {attempt.Attempt} · {PhaseText(attempt.Phase)} · {attempt.Count:N0} gemeldet" +
                    (attempt.DurationMs is { } duration ? $" · {duration / 1000:0.00} s" : "") +
                    (attempt.Connection is { } connection ? $" · {ConnectionText(connection)}" : "") +
                    (attempt.Errors.Length > 0 ? $" · {string.Join(" · ", attempt.Errors)}" : ""));
                text = string.Join(Environment.NewLine, earlier.Prepend(current));
            }
            // Keep a stable name while the elapsed time is updating in the grid.
            // F6 reaches this summary even if the reader speaks only the first column.
            if(details.AccessibleName!=name)details.AccessibleName=name;
            if(details.Text==text)return;
            int start=details.SelectionStart,length=details.SelectionLength;
            details.Text=text;
            if(details.Focused)
            {
                int pos=Math.Min(start,text.Length);
                details.Select(pos,Math.Min(length,text.Length-pos));
                details.ScrollToCaret();
            }
        }

        static string PhaseText(string phase) => phase switch
        {
            "waiting" => "Waiting", "running" => I18n.Get("Addiction", "50f38c570ba4"), "completed" => "Finished", "partial" => I18n.Get("Partial", "296f1fe2c06d"),
            "failed" => I18n.Get("Error", "f6cc01cb7edb"), "cancelled" => "Stopped", _ => I18n.Get("Not available", "5db96a2a9332")
        };
    }
}
