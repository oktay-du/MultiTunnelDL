using MultiTunnelDL.Core;

internal static class KeyboardCommands
{
    private static readonly Dictionary<(string,Keys),string> Map=KeyboardGuide.List()
        .Where(x=>!x.Native).ToDictionary(x=>(x.Area,Parse(x.Code)),x=>x.Id);

    internal static Keys Parse(string code)
    {
        Keys key=Keys.None;
        foreach(var part in code.Split('+'))
            key|=part switch{"Ctrl"=>Keys.Control,"Alt"=>Keys.Alt,"Shift"=>Keys.Shift,_=>Enum.Parse<Keys>(part)};
        return key;
    }

    internal static string? Resolve(string area,Keys key,bool editing=false)
    {
        // Exact modifier matching keeps AltGr combinations and default text editing in the control.
        string? action=Map.GetValueOrDefault((area,key));
        if(editing && action is not ("filter" or "help" or "actions" or "accessibility" or "previous-match" or "next-match"))
            return null;
        return action;
    }

    internal static bool Editing(Control root)
    {
        for(Control? active=root;active!=null;active=active.Controls.Cast<Control>().FirstOrDefault(c=>c.ContainsFocus))
        {
            if(active is TextBoxBase or UpDownBase or ComboBox or DateTimePicker or DataGridView {IsCurrentCellInEditMode:true})return true;
        }
        return false;
    }

    internal static bool Cycle(ListView list,bool previous)
    {
        if(list.Items.Count==0)return false;
        int index=list.FocusedItem?.Index ?? (previous?0:-1);
        int next=(index+(previous?-1:1)+list.Items.Count)%list.Items.Count;
        list.BeginUpdate();
        try
        {
            list.SelectedIndices.Clear();
            var row=list.Items[next];
            row.Focused=true;
            row.Selected=true;
            row.EnsureVisible();
        }
        finally{list.EndUpdate();}
        list.Select();
        return true;
    }

    internal static void Help(Form owner,string area="all")
    {
        using var guide=new KeyboardWindow(area);
        guide.ShowDialog(owner);
    }
}

internal sealed class KeyboardWindow : Form
{
    private readonly ComboBox context=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=156,AccessibleName=I18n.Get("Area", "14d5fc54b22c")};
    private readonly TextBox filter=new(){Dock=DockStyle.Fill,PlaceholderText=I18n.Get("Search for command, buttons or origin", "bc8f27eb2d5f"),AccessibleName=I18n.Get("Filter keyboard commands", "9cb4512eb9b0")};
    private readonly ListView commands=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        MultiSelect=false,AccessibleName="Tastaturbefehle"};
    private readonly Label details=new(){AutoSize=true,MaximumSize=new Size(802,0),UseMnemonic=false};
    private static readonly string[] keys=["all","main","lists","search","home-media","player","theater","reader","editor","details","intake","files","conflict","sources","source-status","transfer","chat","profile"];
    private static readonly string[] names=[I18n.Get("All areas", "bc0b501bb318"),I18n.Get("Main windows", "9462034098d1"),I18n.Get("Order and profile lists", "49c50353d7c0"),I18n.Get("Search", "a4f2922e2d95"),I18n.Get("Home network media search", "4b130fcbbcb2"),"Player",I18n.Get("Home theater", "c167cde5813d"),"Dokumentleser","Textfelder",I18n.Get("Download and routing", "d4c11ba9e2a6"),"Linksammler",I18n.Get("File selection", "0b9ead965cd5"),I18n.Get("Conflicts of objectives", "bd5fe403464f"),"Suchquellen",I18n.Get("Source status", "16cbc56831c8"),I18n.Get("Contract and connection", "9c5cb137a835"),I18n.Get("Chat and sharing", "998ccab2915c"),I18n.Get("Local profiles", "1f976d551aca")];

    internal KeyboardWindow(string area="all")
    {
        ServicesWindow.Style(this,"Tastaturbefehle · F1",new Size(895,565));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(475,360);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(14)};
        for(int i=0;i<5;i++)root.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        var top=new TableLayoutPanel{AutoSize=true,ColumnCount=2,RowCount=1,Dock=DockStyle.Fill,TabIndex=0};
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(filter,0,0);
        context.Items.AddRange(names);
        context.SelectedIndex=Math.Max(0,Array.IndexOf(keys,area));
        top.Controls.Add(context,1,0);
        root.Controls.Add(top,0,0);
        root.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(825,0),Text=I18n.Get("Windows takes priority. Other systems' familiar commands use Ctrl here. In text fields, input takes priority. The list is for lookup.", "e02940e891ef")},0,1);
        commands.Columns.Add(I18n.Get("Keys", "701f4c47524a"),194);
        commands.Columns.Add(I18n.Get("Function", "c2b8f4dd3100"),310);
        commands.Columns.Add(I18n.Get("Area", "14d5fc54b22c"),180);
        commands.Columns.Add(I18n.Get("Model", "0b8f2e6ecf5e"),235);
        commands.TabIndex=1;
        root.Controls.Add(commands,0,2);
        root.Controls.Add(details,0,3);
        var close=new Button{Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel,AutoSize=true,TabIndex=2};
        root.Controls.Add(close,0,4);
        CancelButton=close;
        context.Name="commandArea";
        commands.Name="commandList";filter.Name="commandFilter";
        DesktopAccess.Status(details,"keyDescription",I18n.Get("Key combination and action", "6351c6a24abd"));
        DesktopAccess.Dialog(this,root,new Size(850,470),top,commands,close);
        commands.SelectedIndexChanged+=(_,_)=>Describe();
        filter.TextChanged+=(_,_)=>Populate();
        context.SelectedIndexChanged+=(_,_)=>Populate();
        filter.KeyDown+=(_,e)=>{
            if(e.KeyData is not (Keys.Down or Keys.Up))return;
            e.SuppressKeyPress=true;
            if(commands.Items.Count!=0)commands.Select();
        };
        Shown+=(_,_)=>{filter.Select();Describe();};
        Populate();
    }

    private void Describe()
    {
        if(commands.SelectedItems.Count!=1)return;
        details.Text=string.Join(" · ",commands.SelectedItems[0].SubItems.Cast<ListViewItem.ListViewSubItem>().Select(x=>x.Text));
    }

    private void Populate()
    {
        string? selected=commands.SelectedItems.Count==1?commands.SelectedItems[0].Name:null;
        commands.BeginUpdate();
        try
        {
            commands.Items.Clear();
            string[] terms=filter.Text.Split(' ',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            foreach(var entry in KeyboardGuide.List(keys[context.SelectedIndex]))
            {
                string section=names[Array.IndexOf(keys,entry.Area)];
                string value=entry.Shortcut+" "+entry.Label+" "+section+" "+entry.Origin+" "+entry.Code;
                if(!terms.All(word=>value.Contains(word,StringComparison.OrdinalIgnoreCase)))continue;
                commands.Items.Add(new ListViewItem([entry.Shortcut,entry.Label,section,entry.Origin]){Name=entry.Area+"."+entry.Code});
            }
            details.Text=commands.Items.Count==0?I18n.Get("No matching commands. Try other search terms.", "821c72e28228"):commands.Items.Count+" Tastaturbefehle";
            if(commands.Items.Count>0)
            {
                var active=selected==null?commands.Items[0]:commands.Items[selected]??commands.Items[0];
                active.Selected=active.Focused=true;
                active.EnsureVisible();
            }
        }
        finally{commands.EndUpdate();}
        Describe();
    }
}
