using MultiTunnelDL.Core;

internal sealed partial class DownloadIntakeWindow
{
    private readonly Button resetFilter=SelectionAccess.Button("intakeReset",I18n.Get("Reset filters", "5b59510b692f"),I18n.Get("Show all the lines. The selection is preserved.", "645508130c05"));
    private readonly Button clearHidden=SelectionAccess.Button("intakeClearHidden",I18n.Get("The hidden ones are dismissed", "fdc24c02e322"),I18n.Get("Removes only the hooks of hidden lines.", "97f8386a1b3e"));
    private readonly Button undoSelection=SelectionAccess.Button("intakeUndo",I18n.Get("Selection reversed", "75e2a44042ee"),I18n.Get("Recovers the hooks before the last change.", "eb3e3ebc4b34"));
    private bool[]? previous;
    private bool Filtered=>search.TextLength>0 || hostFilter.SelectedIndex>0 || typeFilter.SelectedIndex>0 || statusFilter.SelectedIndex>0;

    private void ConfigureSelection(TableLayoutPanel root,FlowLayoutPanel batchBar,FlowLayoutPanel filters,FlowLayoutPanel actions,
        Button settings,Button passwords,Button category,CheckBox startPaused,Button select,Button clear,Button assess,Button probe,
        Button all,Button prepare,Button stop,Button exits,Button services,Button cancel)
    {
        DesktopAccess.Identify(grid,"intakeRows",I18n.Get("Download proposals", "aae32ddde620"));
        grid.AccessibleDescription=I18n.Get("Arrow keys change the cell. Ctrl+ blank key changes the current line's takeover. Tab leaves the table.", "b7066ef54eab");
        grid.MultiSelect=false;
        grid.AllowUserToResizeRows=false;
        grid.EditMode=DataGridViewEditMode.EditOnKeystrokeOrF2;
        grid.CellClick+=(_,e)=>{
            if(e.ColumnIndex==RouteColumn && e.RowIndex>=0 && grid.CurrentCell is DataGridViewComboBoxCell && grid.BeginEdit(true)
                && grid.EditingControl is ComboBox box)box.DroppedDown=true;
        };
        var look=DesktopAppearance.Current;
        grid.ForeColor=grid.DefaultCellStyle.ForeColor=DesktopContrast.Readable(look.Text,look.Surface);
        grid.DefaultCellStyle.BackColor=look.Surface;
        grid.DefaultCellStyle.SelectionBackColor=look.Contrast?SystemColors.Highlight:look.Selected;
        grid.DefaultCellStyle.SelectionForeColor=DesktopContrast.Readable(look.Contrast?SystemColors.HighlightText:look.Text,
            grid.DefaultCellStyle.SelectionBackColor);
        grid.EnableHeadersVisualStyles=false;
        grid.ColumnHeadersDefaultCellStyle.BackColor=look.Raised;
        grid.ColumnHeadersDefaultCellStyle.ForeColor=DesktopContrast.Readable(look.Text,look.Raised);
        grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.GridColor=DesktopContrast.Readable(look.Border,look.Surface,3);
        DesktopAccess.Identify(search,"intakeFind",I18n.Get("Filtering file name or address", "5361c4aa3bc2"));
        search.AccessibleDescription=I18n.Get("Enter the table. Esc deletes the filters. Hidden hooks are retained.", "1922f2dbcc52");
        hostFilter.Name="intakeHost";
        typeFilter.Name="intakeType";
        statusFilter.Name="intakeState";
        select.Name="intakeSelect";
        clear.Name="intakeClear";
        confirmedRoutes.Name="intakeConfirmed";
        adaptiveRoutes.Name="intakeAdaptive";
        startPaused.Name="intakePaused";
        settings.Name="intakePackage";
        passwords.Name="intakePasswords";
        category.Name="intakeCategory";
        confirm.Name="intakeQueue";
        cancel.Name="intakeCancel";
        assess.Name="intakePreview";
        probe.Name="intakeProbe";
        all.Name="intakeProbeAll";
        prepare.Name="intakePrepare";
        stop.Name="intakeStop";
        exits.Name="intakeExits";
        services.Name="intakeServices";
        DesktopAccess.Status(counts,"intakeCount",I18n.Get("Selection in the left-handed", "a9c302ba69be"),announceSelection:true);
        confirm.AccessibleDescription=I18n.Get("Takes all the ticked lines, even the hidden ones. Open selection preview before.", "e49248229633");
        undoSelection.Enabled=false;
        clearHidden.Click+=(_,_)=>ChangeSelection(row=>row.Visible && IsIncluded(row));
        undoSelection.Click+=(_,_)=>UndoSelection();
        resetFilter.Click+=(_,_)=>{ResetFilters();search.Focus();};
        SelectionAccess.Bind(this,"intake",search,grid,CycleVisible,SelectVisible,ToggleCurrent,ResetFilters,()=>Filtered,UndoSelection);
        DesktopAccess.Reflow(this,root,grid,7,batchBar,filters,grid,actions);
        Load+=(_,_)=>{
            var minimums=new[]{157,90,130,142,198,114,118};
            for(int i=0;i<minimums.Length;i++)grid.Columns[i].MinimumWidth=minimums[i]*look.TextPercent/100;
            int h=Math.Max(look.TouchTargets?44:26,grid.Font.Height+10);
            grid.RowTemplate.Height=h;
            foreach(DataGridViewRow row in grid.Rows)row.Height=h;
            if(grid.CurrentCell!=null)grid.FirstDisplayedScrollingColumnIndex=0;
        };
        Shown+=(_,_)=>search.Focus();
    }

    private void ResetFilters()
    {
        updatingFilters=true;
        try
        {
            search.Clear();
            foreach(var filter in new[]{hostFilter,typeFilter,statusFilter})
                if(filter.Items.Count>0)filter.SelectedIndex=0;
        }
        finally{updatingFilters=false;}
        ApplyFilters();
    }

    private void ToggleCurrent()
    {
        if(grid.CurrentCell is not { RowIndex:>=0 } cell)return;
        ChangeSelection(row=>row.Index==cell.RowIndex?!IsIncluded(row):IsIncluded(row));
    }

    private void CycleVisible(bool backwards)
    {
        var visible=grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Visible).ToArray();
        if(visible.Length==0)return;
        int index=grid.ContainsFocus?Array.FindIndex(visible,r=>r.Index==grid.CurrentCell?.RowIndex):-1;
        int next=index<0?(backwards?visible.Length-1:0):(index+(backwards?-1:1)+visible.Length)%visible.Length;
        grid.CurrentCell=visible[next].Cells[NameColumn];
        grid.Focus();
    }

    internal bool NavigateSelection(ushort button)
    {
        if(!grid.Focused)return false;
        if(button is 1 or 2){CycleVisible(button==1);return true;}
        if(button is 4096 or 16384){ToggleCurrent();return true;}
        return false;
    }

    private bool[] Inclusion()=>grid.Rows.Cast<DataGridViewRow>().Select(IsIncluded).ToArray();
    private void SetUndo(bool[]? value)
    {
        previous=value;
        undoSelection.Enabled=value!=null;
    }
    private void UndoSelection()
    {
        if(previous is not { } before || before.Length!=grid.RowCount)return;
        ChangeSelection(row=>before[row.Index],true);
        if(!grid.ContainsFocus)grid.Focus();
    }
    private void ChangeSelection(Func<DataGridViewRow,bool> choose,bool undo=false)
    {
        grid.EndEdit();
        var before=Inclusion();
        populating=true;
        try
        {
            foreach(DataGridViewRow row in grid.Rows)
            {
                bool include=choose(row);
                if(IsIncluded(row)!=include)row.Cells[IncludeColumn].Value=include;
            }
            if(!before.SequenceEqual(Inclusion()))SetUndo(undo?null:before);
            UpdateAllNames();
        }
        finally{populating=false;}
        ApplyFilters();
        UpdateConfirm();
    }
}
