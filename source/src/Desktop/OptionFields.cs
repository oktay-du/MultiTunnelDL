// Forms built with ServicesWindow.Row keep their actual editors and their tab order when
// shrinking. Stack labels above the field when the second column becomes too narrow.
internal static class OptionFields
{
    internal static void Adapt(Form form,TableLayoutPanel grid,params Control[] groups)
    {
        form.FormBorderStyle=FormBorderStyle.Sizable;
        form.MinimumSize=new Size(445,310);
        var pairs=Enumerable.Range(0,grid.RowCount-1).Select(i=>(
            Title:(Label)grid.GetControlFromPosition(0,i)!,Value:grid.GetControlFromPosition(1,i)!)).ToArray();
        var actions=(FlowLayoutPanel)grid.GetControlFromPosition(0,grid.RowCount-1)!;
        actions.WrapContents=true;
        foreach(var (title,value) in pairs)
        {
            title.UseMnemonic=false;
            if(value is TableLayoutPanel nested)
            {
                nested.AutoSize=true;
                nested.ColumnStyles[1].SizeType=SizeType.AutoSize;
            }
            if(value is CheckBox box)box.UseMnemonic=false;
            if(value is DateTimePicker picker)picker.Dock=DockStyle.Top;
            if(value is ComboBox choices)choices.DropDownWidth=Math.Max(choices.DropDownWidth,320);
        }
        grid.ColumnStyles[0].SizeType=SizeType.Percent;
        grid.ColumnStyles[0].Width=33;
        grid.ColumnStyles[1].Width=67;
        bool? stacked=null;
        DesktopAccess.AdaptiveDialog(form,grid,()=>{
            float scale=DesktopAppearance.Current.TextPercent/100f;
            int width=Math.Max(160,form.ClientSize.Width-grid.Padding.Horizontal-2*SystemInformation.VerticalScrollBarWidth);
            bool stack=width<610*scale;
            if(stack!=stacked)
            {
                stacked=stack;
                grid.SuspendLayout();
                try
                {
                    grid.RowCount=pairs.Length*(stack?2:1)+1;
                    grid.RowStyles.Clear();
                    for(int i=0;i<grid.RowCount;i++)grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    int row=0;
                    foreach(var (title,value) in pairs)
                    {
                        grid.SetCellPosition(title,new(0,row));
                        grid.SetColumnSpan(title,stack?2:1);
                        grid.SetCellPosition(value,new(stack?0:1,stack?row+1:row));
                        grid.SetColumnSpan(value,stack?2:1);
                        row+=stack?2:1;
                    }
                    grid.SetCellPosition(actions,new(0,row));
                }
                finally{grid.ResumeLayout(true);}
            }
            int height=grid.Padding.Vertical+actions.GetPreferredSize(new Size(width,0)).Height+actions.Margin.Vertical+12;
            foreach(var (title,value) in pairs)
            {
                int tw=stack?width:width/3,vw=stack?width:width*2/3;
                title.MaximumSize=new Size(Math.Max(100,tw-title.Margin.Horizontal),0);
                int fieldWidth=Math.Max(110,vw-value.Margin.Horizontal);
                if(value is Label or CheckBox)value.MaximumSize=new Size(fieldWidth,0);
                int first=title.PreferredHeight+title.Margin.Vertical;
                int second=value.GetPreferredSize(new Size(fieldWidth,0)).Height+value.Margin.Vertical;
                height+=stack?first+second:Math.Max(first,second);
            }
            return new Size(0,(int)Math.Ceiling(height/scale));
        },[..groups,actions]);
    }
}
