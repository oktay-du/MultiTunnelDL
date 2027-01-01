// Secondary editors occupy the same content slot as their parent. The parent
// stays alive with its draft while the user edits or visits another section.
internal sealed partial class SettingsNavigator
{
    private readonly Dictionary<Form,Action> editors=new();

    internal static Task<DialogResult> Edit(Control owner,Form editor,string? section=null)
    {
        for(Control? c=owner;c!=null;c=c.Parent)
            if(c is SettingsNavigator nav)return nav.ShowEditor(editor);
        if(section!=null && owner.TopLevelControl is MainWindow main)
            return main.EditSection(section,editor);
        // Some of the same forms are used in a standalone startup context.
        return Task.FromResult(editor.ShowDialog(owner));
    }

    internal async Task<DialogResult> ShowEditor(Form editor,string? expected=null)
    {
        if(!LocalSessionGuard.SettingsAvailable || active is not string name ||
           (expected!=null && name!=expected) || !loaded.TryGetValue(name,out var parent) || !parent.Visible)return DialogResult.Cancel;
        string title=heading.Text;
        var done=new TaskCompletionSource<DialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        editor.TopLevel=false;
        editor.FormBorderStyle=FormBorderStyle.None;
        editor.ShowInTaskbar=false;
        editor.Dock=DockStyle.Fill;
        editor.Visible=false;
        editor.KeyPreview=true;
        void Finish(DialogResult result){
            if(result!=DialogResult.None)done.TrySetResult(result);
        }
        void Cancel(){
            if(editor.IsDisposed)Finish(DialogResult.Cancel);
            else editor.Close();
        }
        editor.FormClosed+=(_,_)=>Finish(editor.DialogResult==DialogResult.None?DialogResult.Cancel:editor.DialogResult);
        editor.Disposed+=(_,_)=>Finish(DialogResult.Cancel);
        static bool HasOpenList(Control root)=>root is ComboBox {DroppedDown:true} ||
            root.Controls.Cast<Control>().Any(HasOpenList);
        editor.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Escape && !HasOpenList(editor)){
                e.SuppressKeyPress=true;Cancel();
            }
        };
        // DialogResult on a non-modal WinForms form does not run a modal loop.
        // Read the result only after the ordinary validation handler has finished.
        using var observer=new System.Windows.Forms.Timer{Interval=60};
        observer.Tick+=(_,_)=>Finish(editor.DialogResult);
        try{
            parent.Visible=false;
            if(!viewport.AutoScrollPosition.IsEmpty)viewport.AutoScrollPosition=Point.Empty;
            if(!content.AutoScrollPosition.IsEmpty)content.AutoScrollPosition=Point.Empty;
            loaded[name]=editor;editors.Add(editor,Cancel);
            content.Controls.Add(editor);
            WorkspaceStyle.Apply(editor);
            heading.Text=name+"   /   "+editor.Text.Replace("MultiTunnelDL · ","");
            editor.BringToFront();editor.Visible=true;
            editor.SelectNextControl(null,true,true,true,true);
            Visited?.Invoke();
            observer.Start();
            return await done.Task;
        }
        finally{
            observer.Stop();editors.Remove(editor);
            if(!IsDisposed && !Disposing && !content.IsDisposed){
                if(!editor.IsDisposed){editor.Hide();content.Controls.Remove(editor);}
                loaded[name]=parent;
                if(active==name && !parent.IsDisposed){
                    heading.Text=title;parent.BringToFront();parent.Visible=true;
                    Visited?.Invoke();
                }
            }
        }
    }
}

internal sealed partial class MainWindow
{
    internal Task<DialogResult> EditSection(string section,Form editor)
    {
        SettingsSection(section);
        return settingsWorkspace is SettingsNavigator {Visible:true} nav
            ? nav.ShowEditor(editor,section) : Task.FromResult(DialogResult.Cancel);
    }
}
