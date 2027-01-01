using MultiTunnelDL.Core;

internal sealed partial class DownloadIntakeWindow
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string,CancellationToken,Task<DownloadDraft>>? RenewPreview {get;set;}
    private bool renewing;
    private static bool Expired(DownloadDraft draft)=>draft.NzbReviewExpiresAt is {} end && end<=DateTimeOffset.UtcNow;

    private string NzbValidity(IEnumerable<DataGridViewRow> rows)
    {
        if(renewing)return (" " + I18n.Get("· NZB is retrieved and compared.", "dd755c6a2b5b"));
        var next=rows.Where(IsIncluded).Select(r=>drafts[r.Index].NzbReviewExpiresAt).Min();
        if(next==null)return "";
        if(next<=DateTimeOffset.UtcNow)return RenewPreview!=null?
            (" " + I18n.Get("· NZB preview expired. ‘Retrieve NZB’", "3d3a26c96dd8")):
            (" " + I18n.Get("· NZB preview expired. recheck hits in the search or de-select this line.", "41401b62964d"));
        return next<=DateTimeOffset.UtcNow.AddMinutes(1)?(" " + I18n.Get("· NZB preview expires in less than one minute.", "27d0a82f4db2")):
            $" · NCB preview valid until {next.Value.ToLocalTime():T}";
    }

    private void ConfigureNzbRenewal(FlowLayoutPanel actions,Action review)
    {
        if(!drafts.Any(d=>d.NzbReviewExpiresAt!=null))return;
        var clock=new System.Windows.Forms.Timer{Interval=1000};
        clock.Tick+=(_,_)=>{if(!IsDisposed && !populating && grid.Rows.Count==drafts.Length)UpdateConfirm();};
        Disposed+=(_,_)=>clock.Dispose();
        Shown+=(_,_)=>{
            clock.Start();
            UpdateConfirm();
        };
        if(drafts is not [{NzbReviewExpiresAt:not null}] || drafts[0].NzbManifest?.ContentSha256 is not {Length:64} digest)return;
        var again=SelectionAccess.Button("intakeRenew",I18n.Get("Retrieve NZB", "cecf89ce7a9e"),
            I18n.Get("Gets the preview again from the same indexer. Content and route must match. No automatic start.", "d5f727c875d8"));
        actions.Controls.Add(again);
        Load+=(_,_)=>again.Visible=RenewPreview!=null;
        again.Click+=async (_,_)=>{
            if(renewing || checks.Count!=0 || refreshingExits || RenewPreview is not {} load)return;
            grid.EndEdit();
            renewing=true;
            again.Enabled=false;
            UpdateConfirm();
            try
            {
                var fresh=await load(digest,lifetime.Token);
                if(IsDisposed || lifetime.IsCancellationRequested)return;
                drafts[0].RenewIndexerPreview(fresh);
                UpdateClassificationCell(0);
                review();
                summary.Text=(I18n.Get("NZB bytequal selection and route recheck.", "9bfb08453b67") + " ")+summary.Text;
            }
            catch(OperationCanceledException){if(!IsDisposed)summary.Text=I18n.Get("Canceled call.", "ad13322f9561");}
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(!IsDisposed)summary.Text=error is IndexerNzbReviewException specific?specific.Message:
                    I18n.Get("The preview could not be renewed, and the previous examination remains unchanged.", "484a9c480eb1");
            }
            finally
            {
                if(!IsDisposed && !lifetime.IsCancellationRequested)
                {
                    renewing=false;
                    again.Enabled=true;
                    UpdateConfirm();
                    again.Focus();
                }
            }
        };
    }
}
