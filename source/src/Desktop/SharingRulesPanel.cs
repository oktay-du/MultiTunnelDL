using MultiTunnelDL.Core;

internal sealed class SharingRulesPanel : TableLayoutPanel
{
    private readonly Engine engine;
    private SharingRuleSet snapshot;
    private readonly ComboBox source=Choose(I18n.Get("Origin", "514fce97d257"));
    private readonly ComboBox category=Choose(I18n.Get("Category", "52f2a87a419c"));
    private readonly ComboBox target=Choose("Zielnetz");
    private readonly ComboBox mode=Choose(I18n.Get("Behaviour", "c135c89a4069"));
    private readonly CheckBox rights=new(){Text=I18n.Get("I may pass on all future files of this selection in the target network.", "06cf2c8e8e83"),AutoSize=true};
    private readonly Button save=MainWindow.Button(I18n.Get("Store the rule", "65a1f361c4a6"),true);
    private readonly Label status=MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private readonly ListView rules=new(){Dock=DockStyle.Top,Height=138,View=View.Details,FullRowSelect=true,
        HideSelection=false,MultiSelect=false,AccessibleName=I18n.Get("Stored release rules", "59c260420f5f")};
    private sealed record Option(string Id,string Title)
    {
        public override string ToString()=>Title;
    }
    private static ComboBox Choose(string label)=>new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=164,AccessibleName=label};
    private static string NetworkName(string id)=>Engine.NetworkTitles().FirstOrDefault(n=>n.Id==id).Title??id;
    private static string ModeLabel(string id)=>id switch {"private"=>I18n.Get("Private", "ca2bb5f431f0"),"automatic"=>I18n.Get("Automatic", "4c2a3993c15d"),_=>I18n.Get("Demands", "77684c335bf8")};

    internal SharingRulesPanel(Engine engine)
    {
        this.engine=engine;
        snapshot=engine.SharingRules();
        Dock=DockStyle.Top;AutoSize=true;ColumnCount=1;
        ColumnStyles.Add(new(SizeType.Percent,100));
        var info=MainWindow.MakeLabel(I18n.Get("Without a rule, the app asks before a new release. Automatic is only valid for future transactions. Existing releases are stopped separately.", "afbae1f4060d"),DesktopAppearance.Current.Text);
        info.MaximumSize=status.MaximumSize=new(630,110);
        Controls.Add(info);
        foreach(var (id,label) in Engine.NetworkTitles())
        {
            source.Items.Add(new Option(id,id=="https"?"HTTP / HTTPS":label));
            target.Items.Add(new Option(id,label));
        }
        category.DropDownStyle=ComboBoxStyle.DropDown;
        category.MaxLength=64;
        category.Items.AddRange(ContentCategories.BuiltIn.ToArray());
        foreach(string item in new[]{"ask","private","automatic"})mode.Items.Add(new Option(item,ModeLabel(item)));
        source.SelectedIndex=0;target.SelectedIndex=2;mode.SelectedIndex=0;category.SelectedIndex=0;
        var choices=MainWindow.Toolbar();
        choices.WrapContents=true;
        foreach(var field in new[]{source,category,target,mode})
        {
            var column=new FlowLayoutPanel {AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
            column.Controls.Add(MainWindow.MakeLabel(field.AccessibleName!,DesktopAppearance.Current.Text));
            column.Controls.Add(field);
            choices.Controls.Add(column);
            field.TextChanged+=(_,_)=>ResetApproval();
        }
        Controls.Add(choices);
        rights.ForeColor=DesktopAppearance.Current.Text;
        Controls.Add(rights);
        var bar=MainWindow.Toolbar();
        var reset=MainWindow.Button(I18n.Get("Reset to demand", "818eb957533b"));
        reset.Click+=(_,_)=>{mode.SelectedIndex=0;Commit();};
        save.Click+=(_,_)=>Commit();
        bar.Controls.AddRange([save,reset]);
        Controls.Add(bar);
        Controls.Add(status);
        foreach(var label in new[]{I18n.Get("Origin", "514fce97d257"),I18n.Get("Category", "52f2a87a419c"),"Zielnetz",I18n.Get("Behaviour", "c135c89a4069")})rules.Columns.Add(label,142);
        rules.SelectedIndexChanged+=(_,_)=>{
            if(rules.SelectedItems.Count!=1 || rules.SelectedItems[0].Tag is not SharingRule item)return;
            source.SelectedItem=source.Items.Cast<Option>().First(o=>o.Id==item.Source);
            target.SelectedItem=target.Items.Cast<Option>().First(o=>o.Id==item.Target);
            category.Text=item.Category;
            mode.SelectedItem=mode.Items.Cast<Option>().First(o=>o.Id==item.Mode);
            ResetApproval();
        };
        Controls.Add(rules);
        ResetApproval();Render();
    }

    private void ResetApproval()
    {
        rights.Checked=false;
        rights.Visible=mode.SelectedItem is Option {Id:"automatic"};
        status.Text=rights.Visible?I18n.Get("Automatic destinations are eMule, Gnutella and your own running OpenNap server. devices and services are not started.", "2e43d6e77272"):"";
    }
    private void Render()
    {
        rules.Items.Clear();
        foreach(var item in snapshot.Rules)
            rules.Items.Add(new ListViewItem(new[]{NetworkName(item.Source),item.Category,NetworkName(item.Target),ModeLabel(item.Mode)}){Tag=item});
    }
    private void Commit()
    {
        if(source.SelectedItem is not Option from || target.SelectedItem is not Option to || mode.SelectedItem is not Option selected)return;
        try
        {
            if(selected.Id=="automatic")
            {
                if(!rights.Checked){status.Text=I18n.Get("Please confirm the rights of transfer.", "91749e2975b0");return;}
                if(MessageBox.Show(FindForm(),$"{I18n.Get("Future verified files of", "7e5b30f3f9bf")} {from.Title} {I18n.Get("in the category ‘", "538996bf686a")}{category.Text}{I18n.Get("‘ automatically over", "7691785f02fa")} {to.Title} {I18n.Get("Offering?", "179acb092697")} "+
                    I18n.Get("With an active service, other users can retrieve the files immediately.", "91707298c24b"),"Automatic release",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            }
            snapshot=engine.ChangeSharingRule(new(snapshot.Revision,from.Id,category.Text,to.Id,selected.Id,rights.Checked));
            Render();rights.Checked=false;
            status.Text=selected.Id=="ask"?I18n.Get("Selection again uses requests.", "b9ba6fbb494e"):I18n.Get("Rules for this profile are saved.", "8789d1b336fe");
        }
        catch(Exception error){status.Text=I18n.Display(error.Message);}
    }
}
