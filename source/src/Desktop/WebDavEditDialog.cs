using MultiTunnelDL.Core;

internal sealed class WebDavEditDialog:Form
{
    private sealed record Choice(string Operation,string Text){public override string ToString()=>Text;}
    private sealed record LockChoice(WebDavRemoteLock Value)
    {public override string ToString()=>Value.Path+" · "+Value.Until.ToLocalTime().ToString("T");}
    private readonly ComboBox action=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName="WebDAV-Dateioperation"};
    private readonly TextBox path=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("WebDAV source resource or new folder", "2a40c80d4e37")};
    private readonly TextBox destination=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("WebDAV destination path", "3d389fd3ee83")};
    private readonly ComboBox locks=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Active WebDAV lock", "e36b2bc9cc29")};
    private readonly CheckBox deep=new(){Text=I18n.Get("Include subfolders", "056f6e7f0a40"),Checked=true,AutoSize=true};
    private readonly CheckBox overwrite=new(){Text=I18n.Get("Replace existing target", "04680baad348"),AutoSize=true};
    private readonly NumericUpDown timeout=new(){Minimum=30,Maximum=600,Increment=30,Value=120,Width=90,AccessibleName=I18n.Get("WebDAV lock time in seconds", "bbc690f50eea")};
    private readonly TextBox space=new(){Dock=DockStyle.Fill,Text="urn:mtdl:metadata",AccessibleName="WebDAV-Eigenschaftsnamespace"};
    private readonly TextBox property=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("WebDAV property name", "f2015efafb9f")};
    private readonly TextBox value=new(){Dock=DockStyle.Fill,Multiline=true,MaxLength=4096,Height=60,AccessibleName=I18n.Get("WebDAV property value", "07c1768a7187")};
    private readonly Button proceed=MainWindow.Button(I18n.Get("Preview …", "f8a45e75bd3e"),true);
    private readonly WebDavProfileView profile;
    private readonly string folder;
    private readonly WebDavEntry? selected;
    internal WebDavEditRequest? Request{get;private set;}
    internal WebDavEditDialog(WebDavProfileView profile,string folder,WebDavEntry? selected,WebDavRemoteLock[] activeLocks)
    {
        this.profile=profile;this.folder=folder;this.selected=selected;
        ServicesWindow.Style(this,"WebDAV-Dateioperation",new Size(690,430));MinimumSize=new Size(540,390);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=9,Padding=new Padding(12)};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,175));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int row=0;row<9;row++)grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void Row(int row,string label,Control control)
        {grid.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(control,1,row);}
        foreach(var (id,label) in new[]{("create-folder",I18n.Get("Create a folder", "87d38b96ede7")),("move",I18n.Get("Move/Rename", "cd85c464bd0a")),("copy",I18n.Get("Copy", "472050b730a6")),("delete",I18n.Get("Delete", "6c2d352161df")),
            ("lock",I18n.Get("Requesting a block", "df812c3cb4ee")),("refresh-lock",I18n.Get("Extension of the lock", "145c3708f158")),("unlock",I18n.Get("Remove the lock", "dc458b7e98a6")),("set-property",I18n.Get("Setting the property", "7fb9a6efbb44")),("remove-property",I18n.Get("Remove property", "0a0bce2a72e5"))})
            action.Items.Add(new Choice(id,label));
        foreach(var item in activeLocks.Where(item=>item.Profile==profile.Id))locks.Items.Add(new LockChoice(item));
        if(locks.Items.Count>0)locks.SelectedIndex=0;
        var options=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};options.Controls.AddRange([deep,overwrite,timeout,new Label{Text=I18n.Get("Secondary", "137b664ad5fb"),AutoSize=true}]);
        Row(0,"Operation",action);Row(1,I18n.Get("Path", "be2fbefc5c27"),path);Row(2,I18n.Get("Destination", "f487ce396018"),destination);Row(3,I18n.Get("Lock", "de5f4f8eef91"),locks);Row(4,I18n.Get("Options", "f1daae3521fe"),options);
        Row(5,"Eigenschaftsnamespace",space);Row(6,I18n.Get("Property name", "4c86c9a108da"),property);Row(7,I18n.Get("Property value", "b4af8b2201bb"),value);
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;AcceptButton=proceed;
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};buttons.Controls.AddRange([proceed,cancel]);Row(8,"",buttons);
        Controls.Add(grid);action.SelectedIndexChanged+=(_,_)=>RefreshFields(true);locks.SelectedIndexChanged+=(_,_)=>RefreshFields(true);
        path.TextChanged+=(_,_)=>RefreshFields(false);destination.TextChanged+=(_,_)=>RefreshFields(false);property.TextChanged+=(_,_)=>RefreshFields(false);
        proceed.Click+=(_,_)=>Accept();action.SelectedIndex=selected==null?0:1;
    }
    private void RefreshFields(bool reset)
    {
        if(action.SelectedItem is not Choice choice)return;
        string operation=choice.Operation;
        bool target=operation is "move" or "copy",held=operation is "refresh-lock" or "unlock",patch=operation is "set-property" or "remove-property";
        destination.Enabled=overwrite.Enabled=target;locks.Enabled=held;path.ReadOnly=held;
        deep.Enabled=operation is "copy" or "lock";timeout.Enabled=operation is "lock" or "refresh-lock";
        space.Enabled=property.Enabled=patch;value.Enabled=operation=="set-property";
        if(reset)
        {
            path.Text=held?(locks.SelectedItem as LockChoice)?.Value.Path??"":
                operation=="create-folder"?folder.TrimEnd('/')+"/New folder/":selected?.Path??"";
            if(target)destination.Text=folder.TrimEnd('/')+"/";
        }
        proceed.Enabled=path.TextLength>0&&(!target||destination.TextLength>0)&&(!held||locks.SelectedItem!=null)&&(!patch||property.TextLength>0);
    }
    private void Accept()
    {
        if(action.SelectedItem is not Choice choice||!proceed.Enabled)return;
        string operation=choice.Operation;bool target=operation is "move" or "copy",held=operation is "refresh-lock" or "unlock",patch=operation is "set-property" or "remove-property";
        Request=new(profile.Id,operation,path.Text,target?destination.Text:null,target&&overwrite.Checked,deep.Checked,
            held?(locks.SelectedItem as LockChoice)?.Value.Id:null,(int)timeout.Value,patch?space.Text:null,patch?property.Text:null,
            operation=="set-property"?value.Text:null,Confirm:true);
        DialogResult=DialogResult.OK;Close();
    }
}
