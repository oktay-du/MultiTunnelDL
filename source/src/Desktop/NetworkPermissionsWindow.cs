using MultiTunnelDL.Core;

internal sealed class NetworkPermissionsWindow : Form
{
    private readonly ComboBox networks=new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=246,AccessibleName=I18n.Get("Network", "e44dfb1f2b54") };
    private readonly ListView actions=new() { Dock=DockStyle.Fill,FullRowSelect=true,CheckBoxes=true,View=View.Details,
        HideSelection=false,MultiSelect=false,AccessibleName=I18n.Get("Permissions for new actions", "11616c9ac0ef"),ShowItemToolTips=true };
    private readonly Button save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);
    private readonly Label description=MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private readonly Dictionary<(string Network,string Action),bool> changes=[];
    private readonly NetworkPermissions snapshot;
    private readonly Engine engine;
    private bool binding;
    private sealed record Entry(string Id,string Title)
    {
        public override string ToString()=>Title;
    }

    internal NetworkPermissionsWindow(Engine engine,string? network=null)
    {
        this.engine=engine;
        snapshot=engine.NetworkActionSettings();
        ServicesWindow.Style(this,I18n.Get("Network functions and authorisations", "f7c59e37a52b"),new Size(825,556));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new(580,430);
        var grid=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new(14)};
        grid.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int weight in new[]{0,0,100,0,0})grid.RowStyles.Add(new(weight==0?SizeType.AutoSize:SizeType.Percent,weight));
        var heading=MainWindow.MakeLabel(I18n.Get("Check marks allow new actions, they don't start services, and approvals still need your consent.", "576b1c0799da"),DesktopAppearance.Current.Text);
        var bar=MainWindow.Toolbar();
        bar.Controls.Add(networks);
        bar.Controls.Add(MainWindow.MakeLabel(I18n.Get("Stand when opening · no network query", "684a54832ded"),DesktopAppearance.Current.Text));
        actions.Columns.Add(I18n.Get("Allow for action", "3f6b29c3facb"),220);
        actions.Columns.Add(I18n.Get("Current status", "6ad691638eb6"),210);
        actions.Columns.Add(I18n.Get("Last document", "eaf4a2ca4db3"),155);
        actions.Columns.Add(I18n.Get("Adaptable", "d3e49890f65a"),100);
        var bottom=MainWindow.Toolbar();
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult=DialogResult.Cancel;
        CancelButton=cancel;
        bottom.Controls.AddRange([save,cancel]);
        grid.Controls.Add(heading,0,0);
        grid.Controls.Add(bar,0,1);
        grid.Controls.Add(actions,0,2);
        grid.Controls.Add(description,0,3);
        grid.Controls.Add(bottom,0,4);
        Controls.Add(grid);
        grid.SizeChanged+=(_,_)=>description.MaximumSize=heading.MaximumSize=new(Math.Max(340,grid.ClientSize.Width-44),95);
        actions.ItemCheck+=OnCheck;
        actions.SelectedIndexChanged+=(_,_)=>{
            if(actions.SelectedItems.Count==1 && actions.SelectedItems[0].Tag is SlotCapability role)
                description.Text=Hint(role);
        };
        networks.SelectedIndexChanged+=(_,_)=>Bind();
        save.Click+=(_,_)=>Commit();
        save.Enabled=false;
        foreach(var (id,title) in Engine.NetworkTitles())networks.Items.Add(new Entry(id,title));
        networks.SelectedItem=networks.Items.Cast<Entry>().FirstOrDefault(e=>e.Id==(network=="http"?"https":network))??networks.Items[0];
    }

    private static string Hint(SlotCapability role)=>!role.Supported ? (I18n.Get("This adapter does not yet support this action.", "9102d524e2ef") + " ")+role.Detail :
        !role.Editable?I18n.Get("A revocation remains possible at any time.", "dc9d916ed4a5") :
        role.Id switch {
            "identity"=>I18n.Get("Without file identifier, export and offer remain blocked. integrity check during download remains active.", "60a2d6553d26"),
            "sources"=>I18n.Get("For torrents, the source search is also required for retrieval and seeding.", "3c0a8e9ee80d"),
            "offer"=>I18n.Get("Blocks discard open one-time shares, and copies already published and stored lists remain.", "568045510e03"),
            "receive"=>I18n.Get("Terminate existing services first. I2P seeding needs the peer input.", "89e03c5ae71e"),
            _=>role.Detail };
    private void Bind()
    {
        if(networks.SelectedItem is not Entry net)return;
        binding=true;
        actions.BeginUpdate();
        try
        {
            actions.Items.Clear();
            foreach(var role in snapshot.Networks[net.Id])
            {
                var row=new ListViewItem(new[]{role.Title,role.State,role.ObservedAt?.LocalDateTime.ToString("g")??"—",role.Editable?I18n.Get("Yes", "cde9e58a9a4e"):I18n.Get("No", "90ebc1bde6f3")})
                    { Tag=role,ToolTipText=Hint(role),Checked=changes.GetValueOrDefault((net.Id,role.Id),role.Allowed) };
                if(!role.Editable)row.ForeColor=SystemColors.GrayText;
                actions.Items.Add(row);
            }
            description.Text=I18n.Get("Select one line to see dependencies. Changes to multiple networks are stored together.", "512514b21c54");
        }
        finally{actions.EndUpdate();binding=false;}
    }
    private void OnCheck(object? sender,ItemCheckEventArgs e)
    {
        if(binding || networks.SelectedItem is not Entry net || actions.Items[e.Index].Tag is not SlotCapability role)return;
        description.Text=Hint(role);
        if(!role.Editable){e.NewValue=e.CurrentValue;return;}
        var key=(net.Id,role.Id);
        bool value=e.NewValue==CheckState.Checked;
        if(value==role.Allowed)changes.Remove(key);
        else changes[key]=value;
        save.Enabled=changes.Count>0;
        save.Text=changes.Count==0?I18n.Get("Save", "f6b2ff39f540"):$"{I18n.Get("Storage (", "b0301cd8cda1")}{changes.Count})";
    }
    private void Commit()
    {
        if(changes.Count==0)return;
        try
        {
            engine.ChangeNetworkActions(new(snapshot.Revision,changes.Select(c=>
                new NetworkPermissionChange(c.Key.Network,c.Key.Action,c.Value)).ToArray()));
            DialogResult=DialogResult.OK;
        }
        catch(Exception ex){MessageBox.Show(this,I18n.Display(ex.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
}
