using MultiTunnelDL.Core;

internal static class NfsLayoutRoutesWindow
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    internal static NfsLayoutRoute[]? Edit(Form owner,Engine engine,NfsLayoutRoute[] existing,bool kerberos,string version)
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,"pNFS-Datenserver",new Size(980,525));
        var routes=existing.ToList();
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Confirmed pNFS data servers", "661957cd0260")};
        list.Columns.Add("Adapter",205);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),160);list.Columns.Add("Port",70);
        list.Columns.Add("TLS SHA-256",300);list.Columns.Add("Kerberos-Server",170);
        var top=new TableLayoutPanel{Dock=DockStyle.Top,ColumnCount=2,RowCount=5,AutoSize=true,Padding=new Padding(8)};
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Row(int row,string name,Control control)
        {top.Controls.Add(new Label{Text=name,AutoSize=true,Anchor=AnchorStyles.Left},0,row);top.Controls.Add(control,1,row);}
        FlowLayoutPanel Bar(params Control[] controls)
        {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
        var adapter=new ComboBox{Width=330,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="pNFS-Datenserveradapter"};
        foreach(var item in Engine.DeviceLinkAdapters())adapter.Items.Add(new AdapterChoice(item));
        if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        var peer=new TextBox{Width=220,AccessibleName="pNFS-Datenserver-IP"};
        var port=new NumericUpDown{Minimum=1,Maximum=65535,Value=2049,Width=80,AccessibleName="pNFS-Datenserverport"};
        var pin=new TextBox{Dock=DockStyle.Fill,MaxLength=95,AccessibleName=I18n.Get("TLS fingerprint data server", "c97f4a67c08a")};
        var principal=new TextBox{Dock=DockStyle.Fill,Enabled=kerberos,PlaceholderText="server.example.local",AccessibleName=I18n.Get("Kerberos data server name", "ff2f789829ba")};
        Button probe=MainWindow.Button(I18n.Get("Showing the certificate …", "f36bbf9bf20c")),add=MainWindow.Button(I18n.Get("Add/Update", "3bb6eff44264"),true),
            remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45")),save=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        Row(0,"Adapter",adapter);Row(1,"Datenserver",Bar(peer,port,probe));Row(2,"SHA-256",pin);
        Row(3,"Kerberos-Servername",principal);Row(4,"",Bar(add,remove));
        var bottom=Bar(new Label{AutoSize=true,Text=I18n.Get("Only the addresses confirmed here are used for parallel file read accesses.", "e7c6a3e7f44a")},save,cancel);
        bottom.Dock=DockStyle.Bottom;dialog.Controls.AddRange([list,top,bottom]);dialog.CancelButton=cancel;cancel.DialogResult=DialogResult.Cancel;
        using var lifetime=new CancellationTokenSource();
        void Refresh()
        {
            list.Items.Clear();
            foreach(var route in routes)list.Items.Add(new ListViewItem([route.Adapter,route.Peer,route.Port.ToString(),route.TlsFingerprint,route.KerberosServer??""]){Tag=route});
            remove.Enabled=list.SelectedItems.Count==1;
        }
        list.SelectedIndexChanged+=(_,_)=> 
        {
            remove.Enabled=list.SelectedItems.Count==1;
            if(list.SelectedItems.Count!=1||list.SelectedItems[0].Tag is not NfsLayoutRoute selected)return;
            for(int i=0;i<adapter.Items.Count;i++)if(adapter.Items[i] is AdapterChoice item&&item.Adapter.Id==selected.AdapterId&&item.Adapter.Address==selected.Adapter)
            {adapter.SelectedIndex=i;break;}
            peer.Text=selected.Peer;port.Value=selected.Port;pin.Text=selected.TlsFingerprint;principal.Text=selected.KerberosServer??"";
        };
        probe.Click+=async(_,_)=> 
        {
            if(LocalUsers.Locked||LocalSessionGuard.Covered||adapter.SelectedItem is not AdapterChoice choice)return;
            string host=peer.Text;int number=(int)port.Value;
            if(MessageBox.Show(dialog,"Show certificate of the selected pNFS data server?","pNFS",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            probe.Enabled=add.Enabled=save.Enabled=false;
            try
            {
                var result=await engine.ProbeNfs(new(choice.Adapter.Address,host,AdapterId:choice.Adapter.Id,Confirm:true,Version:version,
                    NfsPort:number,Tls:true,TransportOnly:true),lifetime.Token);
                if(dialog.IsDisposed||peer.Text!=host||port.Value!=number||adapter.SelectedItem is not AdapterChoice current||
                    current.Adapter.Id!=choice.Adapter.Id||current.Adapter.Address!=choice.Adapter.Address)return;
                if(result.TlsFingerprint!=null&&MessageBox.Show(dialog,"SHA-256\n"+result.TlsFingerprint+("\n" + I18n.Get("Compare and adopt with the data server?", "69ae27a872e3")),
                    "pNFS",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)pin.Text=result.TlsFingerprint;
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is not OutOfMemoryException){if(!dialog.IsDisposed)MessageBox.Show(dialog,error.Message,"pNFS");}
            finally{if(!dialog.IsDisposed)probe.Enabled=add.Enabled=save.Enabled=true;}
        };
        add.Click+=(_,_)=> 
        {
            if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
            try
            {
                if(adapter.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a data server adapter.", "50d7e44ade30"));
                var link=LocalLink.Select(choice.Adapter.Address,choice.Adapter.Id);var remote=link.Peer(peer.Text.Trim());
                string fingerprint=RpcTls.Fingerprint(pin.Text)??throw new FormatException(I18n.Get("Enter the confirmed data server fingerprint.", "d4dd1766ad96"));
                string? server=kerberos?RpcGssOptions.ServerName(principal.Text):null;
                var route=new NfsLayoutRoute(link.View.Address,remote.ToString(),fingerprint,(int)port.Value,link.View.Id,server);
                int index=routes.FindIndex(item=>item.Adapter==route.Adapter&&item.AdapterId==route.AdapterId&&item.Peer==route.Peer&&item.Port==route.Port);
                if(index>=0)routes[index]=route;
                else{if(routes.Count>=8)throw new FormatException(I18n.Get("Select a maximum of eight data server paths.", "ec0c559ff465"));routes.Add(route);}
                Refresh();
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(dialog,error.Message,"pNFS");}
        };
        remove.Click+=(_,_)=>{if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is NfsLayoutRoute selected){routes.Remove(selected);Refresh();}};
        save.Click+=(_,_)=>{if(!LocalUsers.Locked&&!LocalSessionGuard.Covered)dialog.DialogResult=DialogResult.OK;};
        dialog.FormClosed+=(_,_)=>lifetime.Cancel();Refresh();
        return dialog.ShowDialog(owner)==DialogResult.OK?routes.ToArray():null;
    }
}
