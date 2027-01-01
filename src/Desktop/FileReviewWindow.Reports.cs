using MultiTunnelDL.Core;

internal sealed partial class FileReviewWindow
{
    private string? reportNotice;

    private async Task<FileReview> RequestReport(CancellationToken token)
    {
        var review=await engine.InspectFile(job.Id,false,token);
        token.ThrowIfCancellationRequested();
        Display(review);
        if(review.Integrity.Matches==false)throw new IOException(I18n.Get("Checksum different. The hash is not sent.", "2b9533b1c78b"));
        var preview=engine.PreviewReport(job.Id,review.Sha256);
        bool allowed=false;
        if(preview.CachedUntil==null)
        {
            var text="Vorhandenen Bericht bei VirusTotal abfragen?\n\nRoute · "+preview.Route+
                "\nSHA-256 · "+preview.Sha256+"\n\nAlso, a hash can identify the file. VirusTotal gets the hash and your API key. File content, name and path remain local. No upload is done.";
            allowed=MessageBox.Show(this,text,"One-time hash query",MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
            if(!allowed){reportNotice=I18n.Get("It was cancelled. Nothing was sent.", "d53c4b537166");return review;}
        }
        token.ThrowIfCancellationRequested();
        Status.Text=allowed?I18n.Get("Report is retrieved …", "60401f676e3e"):I18n.Get("Saved report …", "315eb587e64a");
        var lookup=await engine.LookupReport(preview,allowed,token);
        reportNotice=lookup.Cached?$"{I18n.Get("Local report · valid until", "5c7f453e29a3")} {preview.CachedUntil?.LocalDateTime:g}{I18n.Get("No transmission.", "a054cd5d3942")}":
            lookup.RetryAt is {} retry?$"{I18n.Get("Deferred until the interrogation", "d9c3487659ec")} {retry.LocalDateTime:G}.":
            lookup.Outcome=="denied"?I18n.Get("Reject API access. Check the saved key.", "e60d60561b19"):
            lookup.Outcome=="error"?I18n.Get("Failed search. An earlier warning is retained.", "783da557bf69"):
            (I18n.Get("One-off consultation on:", "cd5a066803e7") + " ")+preview.Route+(" " + I18n.Get("Finished. No file was uploaded.", "d84cd8082975"));
        return lookup.File;
    }

    private void ManageKey()
    {
        try
        {
            using var dialog=new Form();
            ServicesWindow.Style(dialog,I18n.Get("VirusTotal · API access for this profile", "80e05bd62167"),new Size(610,262));
            var table=ServicesWindow.Grid(dialog,4);
            table.RowStyles[2]=new RowStyle(SizeType.Absolute,102);
            var has=engine.ReportKeySaved;
            var state=Result();state.Text=has?I18n.Get("Keys stored", "f91a7bb06597"):I18n.Get("No key is available", "7ad620408373");
            ServicesWindow.Row(table,"Status",state,0);
            var field=new TextBox{Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=128,AccessibleName=I18n.Get("New VirusTotal Key", "c212ddb6bcbb")};
            ServicesWindow.Row(table,I18n.Get("New key", "db5aa6c7d464"),field,1);
            var help=Result();
            help.Text=I18n.Get("The key is stored encrypted for this profile, and every online query requires your consent, and the app uses only the active app VPN.", "e386aab3ded9");
            ServicesWindow.Row(table,I18n.Get("Usage", "947c0a678ed5"),help,2);
            var save=MainWindow.Button(has?I18n.Get("Replacement", "494905e681cc"):I18n.Get("Save", "f6b2ff39f540"));
            var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));remove.Enabled=has;
            var done=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));done.DialogResult=DialogResult.Cancel;
            dialog.CancelButton=done;
            var buttons=MainWindow.Toolbar(FlowDirection.RightToLeft);
            buttons.Controls.AddRange([done,save,remove]);
            table.Controls.Add(buttons,0,3);table.SetColumnSpan(buttons,2);
            void Update(bool clear)
            {
                try
                {
                    if(clear && MessageBox.Show(dialog,"Remove saved keys for this profile?",
                        "Remove access",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    if(!clear && string.IsNullOrWhiteSpace(field.Text))throw new FormatException(I18n.Get("First enter the API key.", "9a7b9ca65fd2"));
                    engine.UpdateReportKey(clear?"":field.Text);
                    Status.Text=clear?I18n.Get("Access remotely.", "3853d5907b33"):I18n.Get("Access saved. No query has been sent yet.", "49c232d80815");
                    dialog.DialogResult=DialogResult.OK;
                }
                catch(Exception e){help.Text=I18n.Display(e.Message);}
                finally{field.Clear();}
            }
            save.Click+=(_,_)=>Update(false);
            remove.Click+=(_,_)=>Update(true);
            dialog.FormClosed+=(_,_)=>field.Clear();
            dialog.ShowDialog(this);
        }
        catch(Exception e){Status.Text=I18n.Display(e.Message);}
    }
}
