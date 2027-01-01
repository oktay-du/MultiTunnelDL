// Shared keyboard contract for a filtered list. Filtering must never silently change the selection.
internal static class SelectionAccess
{
    internal static void Bind(Form form, string area, TextBox query, Control rows,
        Action<bool> cycle, Action<bool> selectVisible, Action toggle, Action reset, Func<bool> filtered, Action undo)
    {
        form.KeyPreview=true;
        query.PreviewKeyDown+=(_,e)=>{
            if(e.KeyData==Keys.Enter || (e.KeyData==Keys.Escape && filtered()))e.IsInputKey=true;
        };
        form.KeyDown+=(_,e)=>{
            if(e.Handled || rows is DataGridView { EditingControl:ComboBox {DroppedDown:true} })return;
            var action=KeyboardCommands.Resolve(area,e.KeyData);
            if(action=="help")KeyboardCommands.Help(form,area);
            else if(action=="filter"){query.Focus();query.SelectAll();}
            else if(action=="next-match" || action=="previous-match")cycle(e.Shift);
            else if(query.Focused && e.KeyData==Keys.Enter)rows.Focus();
            else if(query.Focused && e.KeyData==Keys.Escape && filtered()){reset();rows.Focus();}
            else if(rows.Focused)
            {
                if(action=="include")toggle();
                else if(action=="select-visible")selectVisible(true);
                else if(action=="clear-visible")selectVisible(false);
                else if(action=="undo-selection")undo();
                else return;
            }
            else return;
            e.SuppressKeyPress=true;
        };
    }

    internal static Button Button(string id,string caption,string description)
    {
        var button=MainWindow.Button(caption);
        DesktopAccess.Identify(button,id,caption);
        button.AccessibleDescription=description;
        return button;
    }
}
