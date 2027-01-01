using MultiTunnelDL.Core;

internal sealed class TvGuideComparisonWindow:Form
{
    private readonly TvGuideCompareRequest initial;
    private readonly CancellationTokenSource lifetime;
    private readonly DateTimePicker begins=new(){Format=DateTimePickerFormat.Custom,CustomFormat="dd.MM.yyyy HH:mm",
        Width=172,AccessibleName=I18n.Get("Start of the comparison in UTC", "502adaf5ea88")};
    private readonly NumericUpDown hours=new(){Minimum=1,Maximum=48,Value=24,Width=72,AccessibleName=I18n.Get("Comparison time in hours", "7d39b1ba7498")};
    private readonly NumericUpDown maximumShift=new(){Minimum=0,Maximum=840,Increment=15,Value=180,Width=82,
        AccessibleName=I18n.Get("Maximum time difference to be compared in minutes", "71ca836ab160")};
    private readonly ListView rows=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
        HideSelection=false,AccessibleName=I18n.Get("Comparison of broadcasts in both programme guides", "aeb511ffc2ec")};
    private readonly TextBox detail=new(){Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
        AccessibleName=I18n.Get("Details of the selected program comparison", "9705786c9c6f")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false};
    private readonly Label labels=new(){AutoSize=true,UseMnemonic=false};
    private readonly Button refresh=MainWindow.Button(I18n.Get("Comparisons", "9ced3dc6dc78"),true),adopt=MainWindow.Button(I18n.Get("Apply time correction …", "919c409290c7")),
        cancel=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
    private CancellationTokenSource? operation;
    private TvGuideCompareResult? result;
    private bool closing;
    internal int? SuggestedCorrection{get;private set;}

    internal TvGuideComparisonWindow(TvGuideCompareRequest request,CancellationToken token)
    {
        initial=request;lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        begins.Value=(request.Start??DateTimeOffset.UtcNow).UtcDateTime;
        hours.Value=request.Hours;maximumShift.Value=request.MaximumShiftMinutes;
        ServicesWindow.Style(this,I18n.Get("Compare program leaders", "727b408776f4"),new Size(1160,690));
        FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;MinimumSize=new Size(720,480);
        DesktopPlacement.Track(this);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,65));layout.RowStyles.Add(new RowStyle(SizeType.Percent,35));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        options.Controls.AddRange([new Label{Text=I18n.Get("From (UTC)", "cda0d71bdf66"),AutoSize=true},begins,
            new Label{Text=I18n.Get("Hours", "b26b52378d4f"),AutoSize=true},hours,new Label{Text=I18n.Get("Max. shift (minutes)", "fa2b25b125bc"),AutoSize=true},maximumShift,refresh]);
        layout.Controls.Add(options,0,0);layout.Controls.Add(labels,0,1);
        rows.Columns.Add(I18n.Get("Comparison", "79a63c24b8cc"),150);rows.Columns.Add(I18n.Get("First EPG · Time", "9e49e5a1da7e"),175);rows.Columns.Add(I18n.Get("Program", "3bd0d3a22e4a"),220);
        rows.Columns.Add(I18n.Get("Second EPG · Time", "148a4d48a3bb"),175);rows.Columns.Add(I18n.Get("Program", "3bd0d3a22e4a"),220);rows.Columns.Add(I18n.Get("Derogation", "f172ef3a1ad1"),110);
        layout.Controls.Add(rows,0,2);layout.Controls.Add(detail,0,3);
        var footer=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        footer.Controls.AddRange([adopt,cancel,status]);layout.Controls.Add(footer,0,4);
        Controls.Add(layout);
        DesktopAccess.Status(status,"tvGuideCompareStatus","Programmvergleich");
        DesktopAccess.KeysFor(this,begins,hours,maximumShift,refresh,rows,detail,adopt,cancel);
        rows.SelectedIndexChanged+=(_,_)=>ShowDetail();
        rows.DoubleClick+=(_,_)=>detail.Focus();
        refresh.Click+=async(_,_)=>await Compare();
        begins.ValueChanged+=(_,_)=>InvalidateResult();hours.ValueChanged+=(_,_)=>InvalidateResult();
        maximumShift.ValueChanged+=(_,_)=>InvalidateResult();
        adopt.Click+=(_,_)=>{
            if(result?.SuggestedCorrection is not {} suggestion)return;
            SuggestedCorrection=suggestion.Correction;DialogResult=DialogResult.OK;Close();
        };
        cancel.Click+=(_,_)=>{if(operation!=null)operation.Cancel();else Close();};
        FormClosing+=(_,e)=>{if(operation!=null){closing=true;e.Cancel=true;operation.Cancel();}};
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        Shown+=async(_,_)=>await Compare();
        Buttons();
    }

    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private void Buttons()
    {
        bool idle=operation==null&&Unlocked();
        begins.Enabled=hours.Enabled=maximumShift.Enabled=refresh.Enabled=idle;
        adopt.Enabled=idle&&result?.SuggestedCorrection!=null;
        cancel.Text=operation==null?I18n.Get("Close", "b808f6e97075"):I18n.Get("Cancel", "f7ff1178af20");
    }
    private void InvalidateResult()
    {
        result=null;rows.Items.Clear();detail.Clear();labels.Text="";
        status.Text=I18n.Get("Time window changed. Compare again.", "3c1e03f3804c");Buttons();
    }
    private static string StateName(string state)=>state switch
    {
        "same"=>I18n.Get("Equal", "43f7de7afaf3"),"metadata-different"=>I18n.Get("Metadata different", "720d8c8b1414"),"shifted"=>"Zeitverschoben",
        "duration-different"=>I18n.Get("Duration different", "0701fd998226"),"shifted-and-duration"=>I18n.Get("Time and duration different", "c0fdeba67352"),
        "conflict"=>I18n.Get("Overlap", "96e700b44f46"),"ambiguous"=>I18n.Get("Unclear", "33d3360cc89f"),"left-only"=>I18n.Get("Only the first EPG", "f84d25f207c6"),"right-only"=>I18n.Get("Only the second EPG", "843cfb43de68"),_=>state
    };
    private static string Time(TvProgramme? value)=>value==null?"–":
        value.Start.ToLocalTime().ToString("dd.MM. HH:mm zzz")+" – "+(value.EndEstimated?"≈ ":"")+value.End.ToLocalTime().ToString("HH:mm zzz");
    private static string Delta(long? value)=>value is long seconds?(seconds>=0?"+":"−")+
        TimeSpan.FromSeconds(Math.Abs(seconds)).ToString(Math.Abs(seconds)>=86400?@"d\.hh\:mm\:ss":@"hh\:mm\:ss"):"–";
    private static string Updated(TvGuideCompareInfo info)=>info.CacheIssue??(info.Updated?.ToLocalTime().ToString("g")??I18n.Get("No stored data", "d5ed3342e687"));
    private async Task Compare()
    {
        if(operation!=null||!Unlocked())return;
        var request=initial with{Start=new DateTimeOffset(DateTime.SpecifyKind(begins.Value,DateTimeKind.Utc)),
            Hours=(int)hours.Value,MaximumShiftMinutes=(int)maximumShift.Value};
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);operation=work;
        result=null;rows.Items.Clear();detail.Clear();status.Text=I18n.Get("Compare local program data …", "4842084a7b50");Buttons();
        try
        {
            var comparison=await Task.Run(()=>TvLibrary.CompareGuides(request,work.Token),work.Token);
            if(IsDisposed||!Unlocked())return;
            result=comparison;
            labels.Text=comparison.Left.Name+" · "+Updated(comparison.Left)+"\n"+
                comparison.Right.Name+" · "+Updated(comparison.Right);
            rows.BeginUpdate();
            try
            {
                foreach(var pair in comparison.Rows)
                    rows.Items.Add(new ListViewItem([StateName(pair.State),Time(pair.Left),pair.Left?.Caption??"–",
                        Time(pair.Right),pair.Right?.Caption??"–",Delta(pair.StartDeltaSeconds)]){Tag=pair});
            }
            finally{rows.EndUpdate();}
            status.Text=comparison.Rows.Length+(" " + I18n.Get("Comparison entries", "d853069e4fc0"))+(comparison.Truncated?(" " + I18n.Get("· Issuance limited", "dba45c6e7d2b")):"")+
                (comparison.SuggestedCorrection is {} suggestion?
                    $" · Korrekturvorschlag {suggestion.Correction:+#;-#;0} min ({suggestion.Supporting}/{suggestion.Compared} Assignments":"");
            if(rows.Items.Count>0){rows.Items[0].Selected=true;rows.Items[0].Focused=true;}
        }
        catch(OperationCanceledException){status.Text=I18n.Get("Comparison terminated.", "0cde2493b7f0");}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        finally{operation=null;if(!IsDisposed){Buttons();if(closing)Close();}}
    }
    private void ShowDetail()
    {
        if(rows.SelectedItems.Count!=1||rows.SelectedItems[0].Tag is not TvGuideCompareRow row)
        {detail.Clear();return;}
        var text=new List<string>{StateName(row.State),row.Reason};
        void Add(string heading,TvProgramme? item)
        {
            if(item==null)return;
            text.Add("");text.Add(heading+" · "+item.Caption);
            text.Add(Time(item)+(" " + I18n.Get("· Source time", "bd9edba29a26") + " ")+item.Start.ToString("HH:mm zzz"));
            if(item.Details!="")text.Add(item.Details);
            if(item.Description is {Length:>0})text.Add(item.Description);
        }
        Add(I18n.Get("First programme guide", "9041577cb4cd"),row.Left);Add(I18n.Get("Second Programme Guide", "62a46abb260c"),row.Right);
        if(row.StartDeltaSeconds.HasValue)
            text.Add((I18n.Get("Starting date", "0d95fd6a769f") + " ")+Delta(row.StartDeltaSeconds)+(" " + I18n.Get("· End of", "9b151c238e36") + " ")+Delta(row.EndDeltaSeconds));
        if(row.MetadataDifferences is {Length:>0} differences){text.Add("");text.AddRange(differences);}
        foreach(var alternative in row.Alternatives??[])Add(I18n.Get("Further overlap", "acc286cf513e"),alternative);
        detail.Text=string.Join(Environment.NewLine,text);
    }
}
