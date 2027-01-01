using MultiTunnelDL.Core;

internal sealed class ServicesWindow : Form
{
    private sealed record BindingChoice(string Label,LocalTheaterBinding? Binding)
    {public override string ToString()=>Label;}
    public ServicesWindow(Engine engine, bool inline = false,DiscoveredTheaterEndpoint? discovered=null)
    {
        Style(this, I18n.Get("MultiTunnelDL · Services", "8abe22892e51"), new Size(820, 575));
        var grid = Grid(this, 10);
        grid.RowStyles[0] = new RowStyle(SizeType.Absolute, 140);
        var services = new ListBox { Dock = DockStyle.Fill, DisplayMember = nameof(ServiceView.Name) };
        void RefreshList() => services.DataSource = engine.ListServices();
        RefreshList();
        Row(grid, I18n.Get("Stored services", "10bd9d849f62"), services, 0);
        var presets=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,
            DisplayMember=nameof(ServicePreset.Name),DataSource=Engine.ServicePresets(),AccessibleName=I18n.Get("Service template", "7177c8316d92")};
        presets.SelectedIndex=-1;
        var name = MainWindow.Editor("");
        var kind = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            BindingContext = new(), DataSource = Engine.ServiceKinds.ToArray() };
        var endpoint = MainWindow.Editor("");
        endpoint.PlaceholderText = "https://indexer.example/api or http://127.0.0.1:PORT";
        var user = MainWindow.Editor("");
        var secret = MainWindow.Editor("");
        secret.UseSystemPasswordChar = true;
        var dlnaInfoKind=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,
            AccessibleName="DLNA-Formatabfrage"};
        dlnaInfoKind.Items.AddRange([I18n.Get("Instrument description", "709a714baeaf"),"ConnectionManager"]);
        dlnaInfoKind.SelectedIndex=0;
        var dlnaInfoUrl=MainWindow.Editor("");
        dlnaInfoUrl.PlaceholderText="http://private-ip:port/description.xml";
        dlnaInfoUrl.AccessibleName=I18n.Get("Optional address of the DLNA format query", "b185e141382b");
        var dlnaOptions=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new Padding(0)};
        dlnaOptions.ColumnStyles.Add(new(SizeType.Absolute,180));dlnaOptions.ColumnStyles.Add(new(SizeType.Percent,100));
        dlnaOptions.Controls.Add(dlnaInfoKind,0,0);dlnaOptions.Controls.Add(dlnaInfoUrl,1,0);
        dlnaInfoKind.SelectedIndexChanged+=(_,_)=>dlnaInfoUrl.PlaceholderText=dlnaInfoKind.SelectedIndex==0?
            "http://private-ip:port/description.xml":"http://private-ip:port/ConnectionManager/control";
        Row(grid,I18n.Get("Template for new service", "3d83f2bebb8b"),presets,1);
        Row(grid, "Name", name, 2);
        Row(grid, I18n.Get("Type", "1b024183cb33"), kind, 3);
        Row(grid, I18n.Get("Endpoint address", "4be4c9520939"), endpoint, 4);
        Row(grid, I18n.Get("User (optional)", "6e947522efe6"), user, 5);
        Row(grid, I18n.Get("API keys / password", "043ac38bb2ce"), secret, 6);
        Row(grid,I18n.Get("DLNA formats (optional)", "4165ee791923"),dlnaOptions,7);
        var bindings=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Home network adapter of the service", "664102c43ff9")};
        bindings.Items.Add(new BindingChoice(I18n.Get("Windows connection", "4158efd879b7"),null));
        bindings.SelectedIndex=0;
        LocalTheaterBinding? SelectedBinding()=>(bindings.SelectedItem as BindingChoice)?.Binding;
        void SelectBinding(LocalTheaterBinding? binding)
        {
            for(int i=0;i<bindings.Items.Count;i++)
                if(bindings.Items[i] is BindingChoice choice&&choice.Binding==binding){bindings.SelectedIndex=i;return;}
            if(binding!=null)
            {
                bindings.Items.Add(new BindingChoice(binding.Adapter+(" " + I18n.Get("· Not currently available", "c3492def8e50")),binding));
                bindings.SelectedIndex=bindings.Items.Count-1;
            }
        }
        void RefreshBindings(bool airplay)
        {
            if(OfflineTestGuard.IsSealed)return;
            var selected=SelectedBinding();
            bindings.BeginUpdate();
            bindings.Items.Clear();bindings.Items.Add(new BindingChoice(I18n.Get("Windows connection", "4158efd879b7"),null));
            try
            {
                foreach(var adapter in Engine.DeviceLinkAdapters().Where(item=>airplay||
                    System.Net.IPAddress.Parse(item.Address).AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork))
                    bindings.Items.Add(new BindingChoice(adapter.Name+" · "+adapter.Address,new(adapter.Address,adapter.Id)));
            }
            catch(System.Net.NetworkInformation.NetworkInformationException){}
            bindings.SelectedIndex=0;
            if(selected!=null&&(airplay||System.Net.IPAddress.TryParse(selected.Adapter,out var ip)&&!ip.IsIPv6LinkLocal))SelectBinding(selected);
            bindings.EndUpdate();
        }
        Row(grid,"Heimnetzadapter",bindings,8);
        bool managed=false;
        void ApplyKind()
        {
            bool automatic = kind.SelectedItem is "real-debrid" or "alldebrid";
            bool dlna=kind.SelectedItem is "dlna",cast=kind.SelectedItem is "cast",airplay=kind.SelectedItem is "airplay";
            RefreshBindings(airplay);
            endpoint.Enabled = !automatic && !managed;
            dlnaOptions.Enabled=dlna && !managed;
            bindings.Enabled=!OfflineTestGuard.IsSealed && !managed&&kind.SelectedItem is string selected&&LocalTheaterTransport.CanBind(selected);
            user.Enabled=!managed && !dlna && !cast && !airplay;secret.Enabled=!managed && !dlna && !airplay;
            if(dlna || airplay){user.Clear();secret.Clear();}
            string suggested=Engine.ServicePresets().FirstOrDefault(p=>p.Kind==(kind.SelectedItem as string))?.Endpoint??"";
            endpoint.PlaceholderText = managed?I18n.Get("Address from parent Prowlarr service", "7caa81272bb2"):dlna?"http://192.168.x.x:PORT/AVTransport/control":cast?"https://192.168.x.x:8009/":airplay?"http://192.168.x.x:7000/ or http://[fe80::…]:7000/":
                kind.SelectedItem is "raop"?"http://192.168.x.x:5000/":
                suggested!=""?suggested:kind.SelectedItem is string theater && LocalTheaterTransport.SupportedKind(theater)?"http://192.168.x.x:PORT or https://…":
                "https://indexer.example/api or http://127.0.0.1:PORT";
            if (automatic) endpoint.Text = "";
        }
        kind.SelectedValueChanged += (_, _) => ApplyKind();
        var actions = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var add=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        var remove = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var gopeed = MainWindow.Button(I18n.Get("Extensions …", "f8c897612be0"));
        var certificate=MainWindow.Button(I18n.Get("Checking the Cast Certificate …", "ebab11b198d8"));
        certificate.Visible=kind.SelectedItem is "cast";
        kind.SelectedValueChanged+=(_,_)=>certificate.Visible=kind.SelectedItem is "cast";
        certificate.Click+=async (_,_)=>{
            certificate.Enabled=false;
            string target=endpoint.Text.Trim();
            try
            {
                var binding=SelectedBinding();
                var review=await engine.ReviewCastCertificate(target,CancellationToken.None,binding);
                if(IsDisposed || kind.SelectedItem is not "cast" || endpoint.Text.Trim()!=target||SelectedBinding()!=binding)return;
                if(MessageBox.Show(this,(I18n.Get("Device", "b32db78620d9") + " ")+review.Address+"\n"+review.Subject+"\n\nSHA-256\n"+review.Fingerprint+
                    ("\n\n" + I18n.Get("Do you take this fingerprint for the selected cast device?", "6c136e9e88da")),
                    "Cast certificate",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                    secret.Text=review.Fingerprint;
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {if(!IsDisposed)MessageBox.Show(this,I18n.Get("The manually selected cast device could not be checked.", "8a28ef379587"),I18n.Get("Cast certificate", "193317adf900"));}
            finally{if(!IsDisposed)certificate.Enabled=true;}
        };
        actions.Controls.AddRange([save,add,close,remove,gopeed,certificate]);
        close.Visible = gopeed.Visible = !inline;
        grid.Controls.Add(actions, 0, 9);
        grid.SetColumnSpan(actions, 2);
        close.Click += (_, _) => Close();
        void NewService(bool keepPreset=false)
        {
            managed=false;services.SelectedIndex=-1;
            if(!keepPreset)presets.SelectedIndex=-1;
            name.Enabled=kind.Enabled=save.Enabled=true;remove.Enabled=false;
            name.Clear();endpoint.Clear();secret.Clear();user.Clear();
            dlnaInfoKind.SelectedIndex=0;dlnaInfoUrl.Clear();
            bindings.SelectedIndex=0;
            secret.PlaceholderText="";endpoint.AccessibleDescription=I18n.Get("Customizable service address", "bb0861f14872");kind.SelectedIndex=0;ApplyKind();name.Focus();
        }
        void LoadSelection()
        {
            if(services.SelectedItem is not ServiceView value)return;
            presets.SelectedIndex=-1;
            managed=value.ParentService!=null;
            name.Enabled=kind.Enabled=save.Enabled=!managed;
            remove.Enabled=true;
            name.Text=value.Name;kind.SelectedItem=value.Kind;
            endpoint.Text=value.Kind=="stremio"?"":value.Url;
            dlnaInfoKind.SelectedIndex=value.DlnaInfo?.Kind=="connection-manager"?1:0;
            dlnaInfoUrl.Text=value.DlnaInfo?.Url??"";
            SelectBinding(value.TheaterBinding);
            secret.Clear();user.Clear();
            secret.PlaceholderText=managed?(I18n.Get("Access from", "7b9f617f7faa") + " ")+value.ParentService:"";
            ApplyKind();
        }
        services.SelectedIndexChanged+=(_,_)=>LoadSelection();
        add.Click+=(_,_)=>NewService();
        presets.SelectedIndexChanged+=(_,_)=>{
            if(presets.SelectedItem is not ServicePreset preset)return;
            NewService(keepPreset:true);
            kind.SelectedItem=preset.Kind;
            var existing=engine.ListServices().Select(item=>item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string unique=preset.Name;int suffix=2;
            while(existing.Contains(unique))
            {
                unique=preset.Name+" ("+suffix+")";
                suffix++;
            }
            name.Text=unique;endpoint.Text=preset.Endpoint;secret.PlaceholderText=preset.Credential;
            endpoint.AccessibleDescription=preset.Hint??I18n.Get("Customizable service address", "bb0861f14872");
            if(secret.Enabled)secret.Focus();else endpoint.Focus();
        };
        gopeed.Click += (_, _) =>
        {
            if(MainWindow.OpenSection(this,I18n.Get("External extensions", "0c37ad78e17c")))return;
            using var dialog = new GopeedManifestsWindow(engine);
            dialog.ShowDialog(this);
        };
        save.Click += (_, _) =>
        {
            try
            {
                string type=kind.SelectedItem?.ToString()??"";
                DlnaCapabilitySource? dlnaInfo=type=="dlna" && !string.IsNullOrWhiteSpace(dlnaInfoUrl.Text)?
                    new(dlnaInfoKind.SelectedIndex==1?"connection-manager":"description",dlnaInfoUrl.Text.Trim()):null;
                var saved=engine.SaveService(name.Text,type,endpoint.Text,secret.Text.Trim(),user.Text.Trim(),dlnaInfo,
                    clearDlnaInfo:type=="dlna" && dlnaInfo==null,theaterBinding:bindings.Enabled?SelectedBinding():null,
                    clearTheaterBinding:!bindings.Enabled||SelectedBinding()==null);
                secret.Clear();
                RefreshList();
                for(int index=0;index<services.Items.Count;index++)
                    if(services.Items[index] is ServiceView item && item.Name==saved.Name){services.SelectedIndex=index;break;}
            }
            catch (Exception error) { MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        remove.Click += (_, _) =>
        {
            if (services.SelectedItem is not ServiceView value) return;
            try
            {
                var review=engine.PreviewServiceRemoval(value.Name);
                string related=review.DependentIndexers.Length==0?"":("\n\n" + I18n.Get("Associated indexers are also removed:", "50a0701e4351") + "\n")+
                    string.Join("\n",review.DependentIndexers);
                if(MessageBox.Show(this,I18n.Get("Service ‘Service’", "77e1ffa8094c")+review.Name+I18n.Get("‘Remove?’", "33d13a5c66d8")+related,"Remove service",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                engine.ApplyServiceRemoval(new(review.Name,review.Revision,true));
                RefreshList();
                if(services.Items.Count==0)NewService();
            }
            catch(Exception error){MessageBox.Show(this,I18n.Display(error.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        };
        if(discovered!=null)
        {
            NewService();kind.SelectedItem=discovered.Kind;
            var existing=engine.ListServices().Select(item=>item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string unique=discovered.Name;int suffix=2;
            while(existing.Contains(unique))unique=TvLibrary.Title(discovered.Name,70)+" ("+(suffix++)+")";
            name.Text=unique;endpoint.Text=discovered.Url;
            dlnaInfoKind.SelectedIndex=discovered.DlnaInfo?.Kind=="connection-manager"?1:0;
            dlnaInfoUrl.Text=discovered.DlnaInfo?.Url??"";SelectBinding(discovered.Binding);ApplyKind();
        }
        else if(services.Items.Count>0)LoadSelection();else NewService();
    }

    internal static Form Dialog(string title, Size size)
    {
        var form = new Form();
        Style(form, title, size);
        return form;
    }

    internal static void Style(Form form, string title, Size size)
    {
        form.Text = title;
        form.ClientSize = size;
        form.BackColor = DesktopAppearance.Current.Canvas;
        form.ForeColor = DesktopAppearance.Current.Text;
        form.Load+=(_,_)=>{if(form.TopLevel)WorkspaceStyle.Apply(form);};
        form.HandleCreated += (_, _) => DesktopAppearance.ApplyCaption(form);
        form.Font = new("Segoe UI", 10);
        form.StartPosition = FormStartPosition.CenterParent;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MinimizeBox = form.MaximizeBox = false;
        form.ShowInTaskbar = false;
    }

    internal static TableLayoutPanel Grid(Form form, int rows)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(14), ColumnCount = 2, RowCount = rows };
        grid.ColumnStyles.Add(new(SizeType.Absolute, 186));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < rows; i++) grid.RowStyles.Add(new(SizeType.Absolute, i == rows - 1 ? 45 : 36));
        form.Controls.Add(grid);
        return grid;
    }

    internal static DateTimePicker StartTime(DateTimeOffset? value)
    {
        var picker = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy HH:mm:ss",
            ShowCheckBox = true, Width = 218, AccessibleName = I18n.Get("Early start in local time", "adc3f03be620") };
        var localTime = value?.LocalDateTime;
        if (localTime is DateTime time && time >= picker.MinDate && time <= picker.MaxDate) picker.Value = time;
        picker.Checked = localTime is not null;
        return picker;
    }

    internal static DateTimeOffset? ReadStartTime(DateTimePicker picker)
    {
        if (!picker.Checked) return null;
        var wallTime = DateTime.SpecifyKind(picker.Value, DateTimeKind.Unspecified);
        if (TimeZoneInfo.Local.IsInvalidTime(wallTime)) throw new FormatException(I18n.Get("This time does not exist because of the time change.", "2d37a407ff80"));
        if (TimeZoneInfo.Local.IsAmbiguousTime(wallTime)) throw new FormatException(I18n.Get("Select a unique time outside of the time change.", "cc125ab48248"));
        return new DateTimeOffset(wallTime, TimeZoneInfo.Local.GetUtcOffset(wallTime));
    }

    internal static void Row(TableLayoutPanel grid, string title, Control value, int row)
    {
        if(string.IsNullOrWhiteSpace(value.AccessibleName))value.AccessibleName=title;
        var label = MainWindow.MakeLabel(title, DesktopAppearance.Current.Text);
        label.Anchor = AnchorStyles.Left;
        grid.Controls.Add(label, 0, row);
        grid.Controls.Add(value, 1, row);
    }

    internal static void Actions(Form form, TableLayoutPanel grid, Button accept, int row)
    {
        var actions = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([accept, cancel]);
        grid.Controls.Add(actions, 0, row);
        grid.SetColumnSpan(actions, 2);
        form.CancelButton = cancel;
        form.AcceptButton = accept;
    }
}
