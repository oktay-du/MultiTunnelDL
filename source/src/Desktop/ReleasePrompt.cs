using MultiTunnelDL.Core;

internal static class ReleasePrompt
{
    private static string Ask(Form owner,ReleaseReviewNeeded question)
    {
        if(owner.IsDisposed || !owner.Visible)throw new IOException(I18n.Get("No release granted.", "1bf5212e6671"));
        using var dialog=new ReleaseReviewWindow(question.Message);
        if(dialog.ShowDialog(owner)!=DialogResult.Yes)throw new IOException(I18n.Get("No release granted.", "1bf5212e6671"));
        return question.Revision;
    }
    internal static async Task<T> Try<T>(Form owner,Func<string?,Task<T>> action)
    {
        try{return await action(null);}
        catch(ReleaseReviewNeeded question){return await action(Ask(owner,question));}
    }
    internal static T TryNow<T>(Form owner,Func<string?,T> action)
    {
        try{return action(null);}
        catch(ReleaseReviewNeeded question){return action(Ask(owner,question));}
    }
}

internal sealed class ReleaseReviewWindow:Form
{
    internal ReleaseReviewWindow(string reason)
    {
        ServicesWindow.Style(this,I18n.Get("Test incomplete", "b5499ad55cfb"),new Size(660,340));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(420,300);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new(14)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        var status=MainWindow.MakeLabel(I18n.Get("Without confirmation, nothing will be released.", "34cd60845508"),ForeColor);
        DesktopAccess.Status(status,"releaseState",I18n.Get("Pending release", "b7435e5478d3"));
        root.Controls.Add(status,0,0);
        const string rule="The exception applies once for the checked selection, a known find or an incorrect checksum remains blocked.";
        var body=MainWindow.Editor(reason+Environment.NewLine+Environment.NewLine+rule,true);
        body.ReadOnly=true;
        DesktopAccess.Identify(body,"releaseReason",I18n.Get("Reason for consultation and limits of release", "e6a50f082cd5"));
        root.Controls.Add(body,0,1);
        var buttons=MainWindow.Toolbar();
        buttons.WrapContents=true;
        var reject=SelectionAccess.Button("releaseRefuse",I18n.Get("Not released", "5f6244ade923"),I18n.Get("Discontinue the transfer.", "3a52cd2482c6"));
        reject.DialogResult=DialogResult.Cancel;
        var accept=SelectionAccess.Button("releaseOnce",I18n.Get("Release once", "54081cfc4056"),I18n.Get("Only pass this selection on despite incomplete examination.", "2c7d82193fbd"));
        accept.DialogResult=DialogResult.Yes;
        CancelButton=reject;
        buttons.Controls.AddRange([reject,accept]);
        root.Controls.Add(buttons,0,2);
        DesktopAccess.Reflow(this,root,body,6,body,buttons);
        Shown+=(_,_)=>reject.Focus();
    }
}
