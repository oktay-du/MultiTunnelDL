using MultiTunnelDL.Core;

internal sealed class RecoveryOptionsPanel : TableLayoutPanel
{
    private readonly CheckBox inherit=new(){Text=I18n.Get("Adopt profile specifications", "04bd77bd42da"),AutoSize=true};
    private readonly CheckBox prepare=new(){Text=I18n.Get("Repair files before release and prepare for the whole export", "b83f83121c61"),AutoSize=true};
    private readonly NumericUpDown percent=new(){Minimum=1,Maximum=25,Width=82,AccessibleName=I18n.Get("Redundancy in percentage", "635688a6edb0")};
    private readonly NumericUpDown limit=new(){Minimum=1,Maximum=96,Width=82,AccessibleName=I18n.Get("upper limit in MiB", "6f1671dcc51a")};
    private readonly Button save=MainWindow.Button(I18n.Get("Storage of specifications", "f699ce854a3e"),true);
    private readonly Label status=MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private RecoverySettings snapshot;
    internal RecoveryOptionsPanel(Engine engine,string? jobId)
    {
        snapshot=engine.RecoveryOptions(jobId);
        Dock=DockStyle.Top;AutoSize=true;ColumnCount=1;Padding=new(6);
        ColumnStyles.Add(new(SizeType.Percent,100));
        prepare.ForeColor=inherit.ForeColor=DesktopAppearance.Current.Text;
        if(jobId!=null)Controls.Add(inherit);
        Controls.Add(prepare);
        var row=MainWindow.Toolbar();
        row.WrapContents=true;
        row.Controls.AddRange([MainWindow.MakeLabel(I18n.Get("Redundancy (%)", "eae9f51fc89b"),DesktopAppearance.Current.Text),percent,
            MainWindow.MakeLabel(I18n.Get("Maximum (MiB)", "46fb5336f0b0"),DesktopAppearance.Current.Text),limit]);
        Controls.Add(row);
        var info=MainWindow.MakeLabel(I18n.Get("The upper limit applies to the recovery blocks. Index and packet headers require additional space. Originals and torrents remain unchanged.", "47f5f97b9571"),DesktopAppearance.Current.Text);
        info.MaximumSize=status.MaximumSize=new(540,96);
        Controls.Add(info);
        Controls.Add(save);
        Controls.Add(status);
        inherit.CheckedChanged+=(_,_)=>Render();
        prepare.CheckedChanged+=(_,_)=>Editable();
        save.Click+=(_,_)=>{
            try
            {
                var local=jobId!=null && inherit.Checked ? null:new RecoveryPolicy(prepare.Checked,(int)percent.Value,(int)limit.Value);
                snapshot=engine.ChangeRecoveryOptions(new(snapshot.Revision,local,jobId));
                Render();
                status.Text=jobId==null?I18n.Get("Saved for the current profile.", "eb280dc6620e"):I18n.Get("Order options stored.", "57d05fd0d93b");
            }
            catch(Exception error){status.Text=I18n.Display(error.Message);}
        };
        inherit.Checked=jobId!=null && snapshot.Override==null;
        Render();
        void Editable()
        {
            prepare.Enabled=!inherit.Checked;
            percent.Enabled=limit.Enabled=prepare.Checked && !inherit.Checked;
        }
        void Render()
        {
            var value=inherit.Checked?snapshot.Profile:snapshot.Effective;
            prepare.Checked=value.Enabled;
            percent.Value=Math.Clamp(value.Percent,1,25);
            limit.Value=Math.Clamp(value.LimitMiB,1,96);
            Editable();
        }
    }

    internal static void ShowOptions(Form owner,Engine engine,string jobId)
    {
        try
        {
            using var dialog=new Form();
            ServicesWindow.Style(dialog,I18n.Get("PAR2 · Specifications for this task", "6e958c13538c"),new Size(625,335));
            dialog.AutoScroll=true;
            dialog.Controls.Add(new RecoveryOptionsPanel(engine,jobId));
            dialog.ShowDialog(owner);
        }
        catch(Exception error){MessageBox.Show(owner,error.Message,"PAR2");}
    }

    internal static async Task<bool?> Confirm(Form owner,Engine engine,ContentExportRequest request,Label status,CancellationToken token)
    {
        if(!engine.RecoveryOptions(request.Id).Effective.Enabled)return false;
        status.Text=I18n.Get("Check space requirements and existing repair data …", "ed1424c9f758");
        var preview=await engine.ExportContent(request with {Target="manifest",Preview=true,Recovery=true},token);
        if(owner.IsDisposed || token.IsCancellationRequested)return null;
        if(preview.Recovery is {Reused:true})return true;
        using var dialog=new ExportReviewWindow(preview,"share",false);
        return dialog.ShowDialog(owner) switch {DialogResult.OK=>true,DialogResult.Retry=>false,_=>null};
    }
}
