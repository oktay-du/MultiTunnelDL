using MultiTunnelDL.Core;

internal sealed class TvGuideConflictWindow:Form
{
    private readonly TvGuideConflictRequest initial;
    private readonly CancellationTokenSource lifetime;
    private readonly ListView rows=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,
        MultiSelect=false,HideSelection=false,AccessibleName=I18n.Get("Contradictory stored program variants", "d94d1ebceeff")};
    private readonly TextBox details=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
        AccessibleName=I18n.Get("Details of the selected program variant", "7a23ffabb947")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false};
    private readonly Button select=MainWindow.Button(I18n.Get("Use this variant", "1f7b27bc620d"),true),
        reset=MainWindow.Button(I18n.Get("Reset the choice", "fbb510ccae05")),reload=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f")),cancel=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
    private TvGuideConflictReview? review;
    private CancellationTokenSource? operation;
    private bool closing;

    internal TvGuideConflictWindow(string source,string station,DateTimeOffset start,CancellationToken token)
    {
        initial=new(source,station,start);lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        ServicesWindow.Style(this,"EPG-Programmvarianten",new Size(985,580));
        FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;MinimumSize=new Size(680,440);DesktopPlacement.Track(this);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,56));layout.RowStyles.Add(new RowStyle(SizeType.Percent,44));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rows.Columns.Add(I18n.Get("Selection", "e8b7adc30ad3"),150);rows.Columns.Add(I18n.Get("Program", "3bd0d3a22e4a"),330);rows.Columns.Add(I18n.Get("Starting date", "0d95fd6a769f"),182);rows.Columns.Add(I18n.Get("End", "2ddcd606c872"),182);
        rows.Columns.Add(I18n.Get("Language", "f2a1cc71fa59"),125);layout.Controls.Add(rows,0,0);layout.Controls.Add(details,0,1);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        footer.Controls.AddRange([select,reset,reload,cancel,status]);layout.Controls.Add(footer,0,2);Controls.Add(layout);
        DesktopAccess.KeysFor(this,rows,details,select,reset,reload,cancel);
        DesktopAccess.Status(status,"tvGuideConflictStatus","Programmvarianten");
        rows.SelectedIndexChanged+=(_,_)=>Details();
        rows.DoubleClick+=(_,_)=>details.Focus();
        select.Click+=async(_,_)=>{
            if(rows.SelectedItems.Count==1&&rows.SelectedItems[0].Tag is TvGuideConflictCandidate candidate)
                await Save(candidate.Id);
        };
        reset.Click+=async(_,_)=>await Save(null);
        reload.Click+=async(_,_)=>await LoadChoices();
        cancel.Click+=(_,_)=>{if(operation!=null)operation.Cancel();else Close();};
        FormClosing+=(_,e)=>{if(operation!=null){closing=true;e.Cancel=true;operation.Cancel();}};
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        Shown+=async(_,_)=>await LoadChoices();
        UpdateButtons();
    }
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private void UpdateButtons()
    {
        bool idle=operation==null&&Unlocked();
        select.Enabled=idle&&review!=null&&rows.SelectedItems.Count==1;
        reset.Enabled=idle&&review?.CurrentCandidate!=null;
        reload.Enabled=idle;cancel.Text=operation==null?I18n.Get("Close", "b808f6e97075"):I18n.Get("Cancel", "f7ff1178af20");
    }
    private static string Time(DateTimeOffset value)=>value.ToLocalTime().ToString("dd.MM.yyyy HH:mm zzz");
    private async Task LoadChoices()
    {
        if(operation!=null||!Unlocked())return;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);operation=work;
        review=null;rows.Items.Clear();details.Clear();status.Text=I18n.Get("Loading saved variants …", "0f7f48e95d7b");UpdateButtons();
        try
        {
            var found=await Task.Run(()=>TvLibrary.PreviewGuideConflict(initial),work.Token);
            if(IsDisposed||!Unlocked())return;
            review=found;
            rows.BeginUpdate();
            try
            {
                foreach(var candidate in found.Candidates)
                {
                    var item=candidate.Programme;
                    var row=new ListViewItem([candidate.Selected?I18n.Get("Confirmed", "61794f0a3e3a"):candidate.Default?I18n.Get("Proposed", "a687f295f5cc"):"Alternative",
                        item.Caption,Time(item.Start),(item.EndEstimated?"≈ ":"")+Time(item.End),item.Language??"–"]){Tag=candidate};
                    rows.Items.Add(row);
                    if(candidate.Selected){row.Selected=true;row.Focused=true;}
                }
                if(rows.SelectedItems.Count==0&&rows.Items.Count>0){rows.Items[0].Selected=true;rows.Items[0].Focused=true;}
            }
            finally{rows.EndUpdate();}
            status.Text=found.CurrentCandidate!=null?I18n.Get("A program variant has been confirmed.", "f47cee5044f1"):
                I18n.Get("Select a variant for this appointment. Automatic recordings are waiting for this selection.", "e6ff1ce41727");
            if(found.TotalChoices>found.Candidates.Length)status.Text+=(" " + I18n.Get("Further variants were not stored.", "8d709be9ef51"));
        }
        catch(OperationCanceledException){status.Text=I18n.Get("Preview aborted.", "118617efc696");}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        finally{operation=null;if(!IsDisposed){UpdateButtons();if(closing)Close();}}
    }
    private void Details()
    {
        if(rows.SelectedItems.Count!=1||rows.SelectedItems[0].Tag is not TvGuideConflictCandidate candidate)
        {details.Clear();UpdateButtons();return;}
        var item=candidate.Programme;
        details.Text=string.Join(Environment.NewLine,new[]{item.Caption,Time(item.Start)+" – "+Time(item.End),
            (I18n.Get("Source time ·", "4f7f2a74b623") + " ")+item.Start.ToString("dd.MM.yyyy HH:mm zzz"),item.Details,item.Description??""});
        UpdateButtons();
    }
    private async Task Save(string? candidate)
    {
        if(operation!=null||review is not {} previous||!Unlocked())return;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);operation=work;
        bool saved=false;
        status.Text=I18n.Get("Check the program variant …", "c643b2c2e44f");UpdateButtons();
        try
        {
            var request=initial with{Candidate=candidate};
            var checkedChoice=await Task.Run(()=>TvLibrary.PreviewGuideConflict(request),work.Token);
            if(checkedChoice.ConflictRevision!=previous.ConflictRevision||checkedChoice.CurrentCandidate!=previous.CurrentCandidate||
                checkedChoice.Guide!=previous.Guide||checkedChoice.Channel!=previous.Channel)
                throw new IOException(I18n.Get("The program variants have been changed. Please update.", "de65247c73cb"));
            work.Token.ThrowIfCancellationRequested();
            await Task.Run(()=>TvLibrary.SaveGuideConflict(request with{Revision=checkedChoice.Revision,Confirm=true}),work.Token);
            saved=true;
        }
        catch(OperationCanceledException){status.Text=I18n.Get("Selection canceled.", "7350ddf1b5d8");}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        finally
        {
            operation=null;
            if(!IsDisposed)
            {
                UpdateButtons();
                if(saved){DialogResult=DialogResult.OK;Close();}
                else if(closing)Close();
            }
        }
    }
}
