using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void EditDomainFilters() => SettingsSection(I18n.Get("DNS and ads", "fe8057d2cdcb"));

    private Form BuildDomainFilterDialog()
    {
        var options = engine.ReadDomainFilters();
        var settings = engine.Snapshot().Settings;
        var region = DomainFilterCatalog.FilterRegion(settings.RoutingRegion, settings.RoutingRegionConfirmed);
        var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("DNS filters and advertisements", "5fd1b8e70517"), new Size(1000, 640));
        var enabled = new CheckBox { Text = I18n.Get("Activate advertisement and DNS filters", "03cae6d6c104"), AutoSize = true, Checked = options.Enabled };
        var regional = new CheckBox
        {
            Text = $"{I18n.Get("Automatically activate country lists (", "0069e27bf2d7")}{region.ToUpperInvariant()})",
            AutoSize = true, Checked = options.IncludeRegionalLists
        };
        var modeBar = Toolbar();
        modeBar.Controls.AddRange([enabled, regional]);
        (DomainFilterUse Use, string Label)[] uses =
        [
            (DomainFilterUse.Web, I18n.Get("HTTP, HLS and FTP", "a7bf97de8bf8")), (DomainFilterUse.Torrent, "Torrent"),
            (DomainFilterUse.News, I18n.Get("NZB and Usenet", "df2667b9d884")), (DomainFilterUse.Browser, "Proxy-Browser"),
            (DomainFilterUse.Tor, I18n.Get("Also through the gate", "2d8168a67eac")), (DomainFilterUse.DesktopApps, I18n.Get("Desktop Apps via Proxy", "9f4ffb2695ef"))
        ];
        var scopes = uses.Select(item => new CheckBox
        {
            Text = item.Label, AutoSize = true, Checked = options.Uses.HasFlag(item.Use)
        }).ToArray();
        var scopeBar = Toolbar();
        scopeBar.Controls.AddRange(scopes);
        var lists = new DataGridView
        {
            Dock = DockStyle.Fill, AutoGenerateColumns = false, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, BackgroundColor = dialog.BackColor
        };
        var palette=DesktopAppearance.Current;
        lists.EnableHeadersVisualStyles=false;
        lists.GridColor=palette.Border;
        lists.BackgroundColor=palette.Surface;
        lists.ColumnHeadersDefaultCellStyle.BackColor=palette.Raised;
        lists.ColumnHeadersDefaultCellStyle.ForeColor=palette.Text;
        lists.DefaultCellStyle.BackColor=palette.Surface;
        lists.DefaultCellStyle.ForeColor=palette.Text;
        lists.DefaultCellStyle.SelectionBackColor=palette.Selected;
        lists.DefaultCellStyle.SelectionForeColor=palette.Accent;
        lists.Columns.Add(new DataGridViewTextBoxColumn
            { HeaderText = "Filterliste", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        lists.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = I18n.Get("Region", "d3a008ef1335"), ReadOnly = true, Width = 90 });
        lists.Columns.Add(new DataGridViewComboBoxColumn { HeaderText = I18n.Get("Recruitment", "777b451a3adb"), Width = 128, Items = { I18n.Get("Automatic", "4c2a3993c15d"), "An", I18n.Get("Off", "f0ce94502ed9") } });
        lists.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", ReadOnly = true, Width = 95 });
        foreach (var list in DomainFilterCatalog.Lists)
        {
            var mode = options.Overrides?.TryGetValue(list.Id, out bool active) == true ? active ? "An" : I18n.Get("Off", "f0ce94502ed9") : I18n.Get("Automatic", "4c2a3993c15d");
            lists.Rows[lists.Rows.Add(list.Name, list.Region.Length == 0 ? "International" : list.Region.ToUpperInvariant(), mode)].Tag = list;
        }
        var checkResult = MakeLabel("", Muted);
        checkResult.AutoSize = false;
        checkResult.AutoEllipsis = true;
        checkResult.Dock = DockStyle.Fill;
        int checkRevision = 0;
        var defaults = Button(I18n.Get("Restore standard lists", "d875fd634ab7"));
        defaults.Click += (_, _) =>
        {
            lists.EndEdit();
            foreach (DataGridViewRow row in lists.Rows) row.Cells[2].Value = I18n.Get("Automatic", "4c2a3993c15d");
            regional.Checked = true;
            RefreshListStatus();
        };
        var exportAll = Button(I18n.Get("Export all lists …", "089089f81aa1"));
        var exportOne = Button(I18n.Get("Export Selected List …", "4defeccc0dc6"));
        var exportGitHub = Button(I18n.Get("Export GitHub links as TXT …", "01d066324d94"));
        exportAll.Enabled = exportOne.Enabled = exportGitHub.Enabled = lists.RowCount > 0;
        exportAll.Click += (_, _) => Export(null);
        exportOne.Click += (_, _) => { if (lists.CurrentRow?.Tag is DomainFilterList list) Export(list.Id); };
        exportGitHub.Click += (_, _) => Safe(() =>
        {
            using var file = new SaveFileDialog { Filter = "Text file|*.txt", FileName = "filterlisten-github.txt" };
            if (file.ShowDialog(dialog) != DialogResult.OK) return;
            var count = DomainFilterCatalog.ExportGitHubSources(file.FileName);
            MessageBox.Show(dialog, $"{count} {I18n.Get("GitHub links exported.", "400abfd787bf")}", "Filterquellen");
        });
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var cancel = Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        var actions = Toolbar();
        actions.Controls.AddRange([exportAll, exportOne, exportGitHub]);
        var saveBar = Toolbar();
        saveBar.Controls.AddRange([defaults, save, cancel]);
        (DomainFilterUse Use, string Label)[] checkUses =
        [
            (DomainFilterUse.Browser, "Proxy-Browser"),
            (DomainFilterUse.Browser | DomainFilterUse.Tor, I18n.Get("Proxy browsers via Tor", "9c6332fe9337")),
            uses[0], uses[1], uses[2], uses[5]
        ];
        var checkAddress = Editor("");
        checkAddress.Dock = DockStyle.None;
        checkAddress.Width = 390;
        checkAddress.PlaceholderText = I18n.Get("Domain or URL", "2cd1752840c4");
        checkAddress.AccessibleName = I18n.Get("Domain or URL", "2cd1752840c4");
        checkAddress.Margin = new(0, 9, 8, 0);
        var checkScope = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, Width = 185,
            AccessibleName = I18n.Get("Filter area", "2943ce6de1e5"), Margin = new(0, 9, 8, 0)
        };
        checkScope.Items.AddRange(checkUses.Select(item => item.Label).ToArray());
        checkScope.SelectedIndex = 0;
        var check = Button(I18n.Get("Checking the domain", "66326bbb402b"));
        var checkBar = Toolbar();
        checkBar.Controls.AddRange([checkAddress, checkScope, check]);
        checkAddress.TextChanged += (_, _) => ClearCheck();
        checkScope.SelectedIndexChanged += (_, _) => ClearCheck();
        check.Click += async (_, _) =>
        {
            lists.EndEdit();
            var preview = CurrentOptions();
            var address = checkAddress.Text;
            var use = checkUses[checkScope.SelectedIndex].Use;
            int revision = checkRevision;
            check.Enabled = false;
            checkResult.Text = I18n.Get("Check local filters …", "c84ef2f85102");
            try
            {
                var result = await Task.Run(() => engine.CheckDomainFilter(address, use, preview));
                if (dialog.IsDisposed || revision != checkRevision) return;
                var status = result.Decision switch
                {
                    DomainFilterDecision.Blocked => I18n.Get("Locked", "45f96e916050"),
                    DomainFilterDecision.Allowed => I18n.Get("Released by an exception rule", "67b8f3ecf071"),
                    DomainFilterDecision.Inactive => I18n.Get("Filter for this area", "bda2116a1bda"),
                    _ => I18n.Get("No suitable rule", "0e8247463147")
                };
                checkResult.Text = $"{result.Host} · {status}";
            }
            catch (Exception error)
            {
                if (!dialog.IsDisposed && revision == checkRevision) checkResult.Text = I18n.Display(error.Message);
            }
            finally
            {
                if (!dialog.IsDisposed) check.Enabled = true;
            }
        };
        checkAddress.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            check.PerformClick();
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new(12) };
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        FitActions(layout,modeBar,scopeBar,checkBar,actions,saveBar);
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 28));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(modeBar, 0, 0);
        layout.Controls.Add(scopeBar, 0, 1);
        layout.Controls.Add(lists, 0, 2);
        var instruction=MakeLabel(I18n.Get("“Automatic” uses standard and regional lists. “On” or “Off” applies to the selected list.", "f36e4956d7fa"), Muted);
        instruction.Margin=new Padding(3,8,3,8);
        layout.ClientSizeChanged+=(_,_)=>instruction.MaximumSize=new Size(Math.Max(220,layout.ClientSize.Width-40),0);
        layout.Controls.Add(instruction,0,3);
        layout.Controls.Add(checkBar, 0, 4);
        layout.Controls.Add(checkResult, 0, 5);
        layout.Controls.Add(actions, 0, 6);
        layout.Controls.Add(saveBar, 0, 7);
        dialog.Controls.Add(layout);
        dialog.CancelButton = cancel;
        enabled.CheckedChanged += (_, _) => RefreshListStatus();
        regional.CheckedChanged += (_, _) => RefreshListStatus();
        foreach (var scope in scopes) scope.CheckedChanged += (_, _) => RefreshListStatus();
        lists.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (lists.IsCurrentCellDirty && lists.CurrentCell is DataGridViewComboBoxCell)
                lists.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        lists.CellValueChanged += (_, e) => { if (e.ColumnIndex == 2 && e.RowIndex >= 0) RefreshListStatus(); };
        RefreshListStatus();
        save.Click += (_, _) => Safe(() =>
        {
            lists.EndEdit();
            engine.SaveDomainFilters(CurrentOptions());
            if (dialog.TopLevel) dialog.DialogResult = DialogResult.OK;
            else checkResult.Text = I18n.Get("Filter settings are stored.", "6b89b5ba8354");
        });
        return dialog;

        DomainFilterOptions CurrentOptions()
        {
            DomainFilterUse use = DomainFilterUse.None;
            for (int i = 0; i < scopes.Length; i++)
                if (scopes[i].Checked) use |= uses[i].Use;
            return options with
            {
                Enabled = enabled.Checked,
                Uses = use,
                IncludeRegionalLists = regional.Checked,
                Overrides = lists.Rows.Cast<DataGridViewRow>()
                    .Where(row => row.Cells[2].Value is "An" or "Off")
                    .ToDictionary(row => ((DomainFilterList)row.Tag!).Id, row => row.Cells[2].Value is "An")
            };
        }

        void RefreshListStatus()
        {
            ClearCheck();
            var current = CurrentOptions();
            scopeBar.Enabled = current.Enabled;
            foreach (DataGridViewRow row in lists.Rows)
                if (row.Tag is DomainFilterList list)
                    row.Cells[3].Value = current.Enabled && current.Uses != DomainFilterUse.None &&
                        DomainFilterCatalog.Enabled(list, current, region) ? "Active" : I18n.Get("Off", "f0ce94502ed9");
        }

        void ClearCheck()
        {
            checkRevision++;
            checkResult.Text = "";
        }

        void Export(string? id) => Safe(() =>
        {
            using var file = new SaveFileDialog
            {
                Filter = id is null ? "DNS-Filterpaket|*.zip" : "DNS-Filterliste|*.txt",
                FileName = id is null ? "dns-filters.zip" : id + ".txt"
            };
            if (file.ShowDialog(dialog) == DialogResult.OK) DomainFilterCatalog.Export(file.FileName, id);
        });
    }
}
