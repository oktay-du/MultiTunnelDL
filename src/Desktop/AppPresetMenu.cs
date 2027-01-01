using MultiTunnelDL.Core;

internal static class AppPresetMenu
{
    // Only modify the active draft. The normal "Speichern" action validates and commits the page.
    internal static Button Create(params (string Key, Control Field)[] fields)
    {
        var controls=fields.ToDictionary(x=>x.Key,x=>x.Field,StringComparer.Ordinal);
        var button=MainWindow.Button(I18n.Get("App templates ▾", "c01cd17a5ba8"));
        button.AccessibleDescription=I18n.Get("Only fills in the specified field.", "7adda21c77bd");
        var menu=new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(I18n.Get("Pre-fill a field · Only saving takes over the value", "132060126083")){ Enabled=false });
        foreach(var group in AppSettingPreset.Find().Where(p=>controls.ContainsKey(p.Target)).GroupBy(p=>p.Target))
        {
            menu.Items.Add(new ToolStripSeparator());
            foreach(var choice in group)
            {
                var target=controls[choice.Target];
                var item=new ToolStripMenuItem(choice.Title){ToolTipText=choice.Key+" → "+choice.Target,Tag=choice};
                item.Click+=(_,_)=>{
                    switch(target)
                    {
                        case NumericUpDown n when choice.Value>=n.Minimum && choice.Value<=n.Maximum:
                            n.Value=choice.Value;break;
                        case CheckBox b when choice.Value is 0 or 1:
                            b.Checked=choice.Value==1;break;
                        case ComboBox c when choice.Target=="FileCollision" && choice.Value==0 && c.Items.Count>0:
                            c.SelectedIndex=0;break;
                        default:return;
                    }
                    target.Focus();
                    button.Text=(I18n.Get("Submission ·", "ef867ed3be5b") + " ")+choice.Program+" ▾";
                };
                menu.Items.Add(item);
            }
        }
        button.ContextMenuStrip=menu;
        button.Click+=(_,_)=>menu.Show(button,0,button.Height);
        button.Disposed+=(_,_)=>menu.Dispose();
        return button;
    }
}
