using MultiTunnelDL.Core;

internal sealed class ModelAccessDialog:Form
{
    private readonly TextBox readToken=new(){UseSystemPasswordChar=true,MaxLength=240,Width=500,
        AccessibleName=I18n.Get("Hugging-Face-Lesetoken for this download", "8d595d759d17"),PlaceholderText="Lesetoken hf_…"};
    internal ModelAccessDialog(string repository)
    {
        ServicesWindow.Style(this,I18n.Get("Hugging Face · Access to the model", "d709176aed57"),new Size(620,335));
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,WrapContents=false,
            FlowDirection=FlowDirection.TopDown,Padding=new Padding(14)};
        Controls.Add(panel);
        static TextBox Address(string label,string url)=>new(){Text=url,AccessibleName=label,ReadOnly=true,Width=535};
        var submit=MainWindow.Button(I18n.Get("Use once", "bcdef917918c"),true);
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        submit.DialogResult=DialogResult.OK;cancel.DialogResult=DialogResult.Cancel;
        submit.Enabled=false;readToken.TextChanged+=(_,_)=>submit.Enabled=readToken.TextLength>=12;
        var buttons=MainWindow.Toolbar();
        buttons.Controls.AddRange([submit,cancel]);
        panel.Controls.AddRange([
            new Label{AutoSize=true,MaximumSize=new Size(530,0),Text=I18n.Get("Hugging Face has declined the download. Sign in to Hugging Face in your browser and check if the model is shared with you. Both addresses can be copied using Ctrl+A and Ctrl+C.", "d1a717eb296e")},
            Address(I18n.Get("Model and release", "900443892cfa"),"https://huggingface.co/"+repository),
            Address(I18n.Get("Managing Reading Tokens", "188e937cd6d2"),"https://huggingface.co/settings/tokens"),
            new Label{AutoSize=true,MaximumSize=new Size(530,0),Text=I18n.Get("Use a read token with access to this model, it is used only for this download and not saved.", "54bebf3a82b1")},
            readToken,buttons]);
        AcceptButton=submit;CancelButton=cancel;
    }
    internal string TakeToken()
    {
        var token=readToken.Text.Trim();
        readToken.Clear();
        return token;
    }
}
