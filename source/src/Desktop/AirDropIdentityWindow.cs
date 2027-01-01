using MultiTunnelDL.Core;

internal sealed class AirDropIdentityWindow:Form
{
    private readonly Engine engine;
    private readonly TextBox certificate=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Apple identity file PFX", "de30ae71f101")};
    private readonly TextBox record=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="Apple-Validierungsdatensatz CMS"};
    private readonly TextBox trust=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,Height=54,ScrollBars=ScrollBars.Vertical,
        AccessibleName=I18n.Get("Apple Root and Intermediate Certificates", "fa4015b8af58")};
    private readonly TextBox password=new(){Dock=DockStyle.Fill,UseSystemPasswordChar=true,AccessibleName=I18n.Get("PFX password", "107d1a653d43")};
    private readonly Label identity=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Apple AirDrop Identity Status", "1c44c4c70269")};
    private readonly ListView contacts=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("AirDrop contacts", "1e3b8ae8a68d")};
    private string[] authorities=[];
    internal AirDropIdentityWindow(Engine engine)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("AirDrop · Identity and contacts", "a9f1fdbb8d6a"),new Size(830,590));
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10),ColumnCount=1,RowCount=4};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(root);
        var fields=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=5};
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        ServicesWindow.Row(fields,I18n.Get("Equipment certificate", "b3578e34dec8"),Picker(certificate,()=>Pick(certificate,"PKCS#12 (*.pfx;*.p12)|*.pfx;*.p12")),0);
        ServicesWindow.Row(fields,"Validierungsdatensatz",Picker(record,()=>Pick(record,"CMS (*.cms;*.p7m)|*.cms;*.p7m|All files|*.*")),1);
        ServicesWindow.Row(fields,"Apple PKI",Picker(trust,()=>
        {
            using var files=new OpenFileDialog{Multiselect=true,Filter="Zertifikate (*.cer;*.crt;*.pem)|*.cer;*.crt;*.pem"};
            if(files.ShowDialog(this)==DialogResult.OK){authorities=files.FileNames;trust.Text=string.Join(Environment.NewLine,authorities);}
        }),2);
        ServicesWindow.Row(fields,I18n.Get("PFX password", "107d1a653d43"),password,3);
        identity.Height=48;ServicesWindow.Row(fields,I18n.Get("Identity", "09841f4a4ee7"),identity,4);root.Controls.Add(fields,0,0);
        var identityActions=Bar(Button(I18n.Get("Importing your own identity …", "a2dafa0e6614"),Import),Button(I18n.Get("Remove identity …", "dbdfaad2564f"),Forget));
        root.Controls.Add(identityActions,0,1);
        contacts.Columns.Add("Name",400);contacts.Columns.Add(I18n.Get("Identification code", "374589a153fe"),100);
        root.Controls.Add(contacts,0,2);
        root.Controls.Add(Bar(Button(I18n.Get("Adding contact …", "59ef1fef5a09"),()=>EditContact(false)),Button(I18n.Get("Replace identifiers …", "48dffad286e3"),()=>EditContact(true)),
            Button(I18n.Get("Remove contact …", "55ab4a79196e"),RemoveContact)),0,3);
        Reload();
    }
    private static FlowLayoutPanel Bar(params Control[] items)
    {var panel=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};panel.Controls.AddRange(items);return panel;}
    private Button Button(string caption,Action command)
    {
        var button=MainWindow.Button(caption);
        button.Click+=(_,_)=>Safe(command);return button;
    }
    private Control Picker(Control field,Action action)
    {
        var row=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(field,0,0);row.Controls.Add(Button(I18n.Get("Select …", "bdf6776cc67c"),action),1,0);return row;
    }
    private void Pick(TextBox field,string filter)
    {
        using var file=new OpenFileDialog{Filter=filter,CheckFileExists=true};
        if(file.ShowDialog(this)==DialogResult.OK)field.Text=file.FileName;
    }
    private void Safe(Action command)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{command();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"AirDrop");}
    }
    private bool Confirm(string question)=>MessageBox.Show(this,question,"AirDrop",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
        MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private void Reload()
    {
        var status=engine.AirDropIdentityStatus();
        identity.Text=status==null?I18n.Get("No Apple identity is imported.", "35f5fa3b8d45"):$"{(status.State=="ready"?I18n.Get("Valid", "6887e6ed891d"):I18n.Get("Expired", "8e93f2e8507d"))} bis {status.Expires.ToLocalTime():g}\r\nSHA-256 {status.Fingerprint}";
        contacts.Items.Clear();
        foreach(var item in engine.AirDropContacts())contacts.Items.Add(new ListViewItem([item.Name,item.Identifiers.ToString()]){Tag=item});
    }
    private void Import()
    {
        if(!Confirm(I18n.Get("Check your selected Apple identity files and store them encrypted in this MultiTunnelDL profile?", "912f269a0680")))return;
        try
        {
            _=engine.ImportAirDropIdentity(new(certificate.Text,record.Text,authorities,password.Text,true));
            Reload();
        }
        finally{password.Clear();}
    }
    private void Forget()
    {
        if(Confirm(I18n.Get("Remove the saved Apple identity from this MultiTunnelDL profile?", "3b255548f887"))){engine.ForgetAirDropIdentity(new(true));Reload();}
    }
    private AirDropContactView? Selected()=>contacts.SelectedItems.Count==1?contacts.SelectedItems[0].Tag as AirDropContactView:null;
    private void EditContact(bool edit)
    {
        var previous=edit?Selected()??throw new FormatException(I18n.Get("Select a contact.", "15b5463b6ec8")):null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("AirDrop contact", "7c26f9b21549"),new Size(620,300));
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10),ColumnCount=2,RowCount=3};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,125));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var name=new TextBox{Text=previous?.Name??"",Dock=DockStyle.Fill,AccessibleName=I18n.Get("Contact name", "9c2b51f5d8e5")};
        var identifiers=new TextBox{Multiline=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,
            PlaceholderText=edit?I18n.Get("Re-enter all desired emails and telephone numbers", "b122ae53b5bf"):I18n.Get("One email or international phone number per line", "cc89d57e1540"),
            AccessibleName=I18n.Get("Email addresses and international telephone numbers", "a29281aea2ec")};
        ServicesWindow.Row(grid,"Name",name,0);ServicesWindow.Row(grid,I18n.Get("Identification code", "374589a153fe"),identifiers,1);
        var save=MainWindow.Button(I18n.Get("Save …", "59cc60f17ac7"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Row(grid,"",save,2);dialog.Controls.Add(grid);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string[] values=identifiers.Lines.Where(value=>!string.IsNullOrWhiteSpace(value)).ToArray();
        if(!Confirm(I18n.Get("Save the contact identifiers for AirDrop?", "5df0133327e9")))return;
        _=engine.SaveAirDropContact(new(name.Text,values,previous?.Id,true));identifiers.Clear();Reload();
    }
    private void RemoveContact()
    {
        var item=Selected()??throw new FormatException(I18n.Get("Select a contact.", "15b5463b6ec8"));
        if(Confirm(item.Name+(" " + I18n.Get("Remove from AirDrop contacts?", "52a770817e04")))){engine.ForgetAirDropContact(new(item.Id,true));Reload();}
    }
}
