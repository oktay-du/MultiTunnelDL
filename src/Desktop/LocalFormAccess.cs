// These windows can be opened before choosing or unlocking a profile. Never load
// DesktopAppearance, Storage.Root, a profile reader or its controller settings here.
internal static class LocalFormAccess
{
    internal static void Attach(Form form,TableLayoutPanel content,string prefix,Label status,params Control[] areas)
    {
        form.MinimumSize=new Size(405,285);
        DesktopPlacement.Track(form);
        form.MaximizeBox=true;
        form.KeyPreview=true;
        var frame=new Panel{Dock=DockStyle.Fill,Name="readingViewport",AutoScroll=true};
        var zoom=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8,4,4,0)};
        var minus=new Button{Name=prefix+"Smaller",Text="−",AccessibleName=I18n.Get("Reduce the amount of writing", "7bf5c274fa60"),AutoSize=true};
        var reset=new Button{Name=prefix+"Normal",Text="100 %",AccessibleName=I18n.Get("Normal font size", "3c68c1ae2da7"),AutoSize=true};
        var plus=new Button{Name=prefix+"Larger",Text="+",AccessibleName=I18n.Get("Increase the size of the book", "f44666d3f654"),AutoSize=true};
        zoom.Controls.AddRange([minus,reset,plus]);
        zoom.TabIndex=1;
        var wrapper=new Panel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink};
        frame.Controls.Add(wrapper);
        content.Dock=DockStyle.Top;
        content.AutoScroll=false;
        content.AutoSize=true;
        content.AutoSizeMode=AutoSizeMode.GrowAndShrink;
        wrapper.Controls.Add(content);
        form.Controls.AddRange([frame,zoom]);
        status.Name=prefix+"Status";
        if(string.IsNullOrWhiteSpace(status.Text))status.Text=I18n.Get("F6 changes the range. Ctrl and plus or minus change the font size.", "20a4afc6cfa3");
        status.AccessibleRole=AccessibleRole.StatusBar;
        status.LiveSetting=System.Windows.Forms.Automation.AutomationLiveSetting.Polite;
        void Announce()
        {
            status.AccessibleName=string.IsNullOrWhiteSpace(status.Text)?I18n.Get("Profile information", "4d412eaca797"):status.Text;
            if(status.IsHandleCreated && status.Visible && !status.IsDisposed)status.AccessibilityObject.RaiseLiveRegionChanged();
        }
        status.TextChanged+=(_,_)=>Announce();
        Announce();
        int n=0;
        foreach(var element in DesktopAccess.Descendants(content).Concat(zoom.Controls.Cast<Control>()))
        {
            if(element.Name.Length==0)element.Name=prefix+"Control"+(n++);
            if(element is not (TextBoxBase or ButtonBase or ListBox or ComboBox or NumericUpDown))continue;
            element.Enter+=(_,_)=>{
                if(form.IsHandleCreated && !form.IsDisposed)form.BeginInvoke(()=>{
                    if(form.IsDisposed || !element.ContainsFocus)return;
                    frame.AutoScrollMinSize=new Size(0,Math.Max(wrapper.Height,content.Height));
                    frame.PerformLayout();
                    DesktopAccess.Reveal(element);
                });
            };
        }
        var sizes=new[]{100,125,150,200};
        int index=0;
        var original=form.Font;
        Font? scaled=null;
        bool fitting=false;
        void Fit()
        {
            if(fitting || frame.IsDisposed)return;
            fitting=true;
            try
            {
                int width=Math.Max(170,frame.ClientSize.Width-content.Padding.Horizontal-2*SystemInformation.VerticalScrollBarWidth);
                foreach(Control child in DesktopAccess.Descendants(content))
                {
                    if(child is Label or CheckBox or Button)child.MaximumSize=new Size(width-12,0);
                    if(child is FlowLayoutPanel flow)flow.MaximumSize=new Size(width,0);
                    if(child is ListBox list)list.MinimumSize=new Size(0,Math.Max(84,list.ItemHeight*5+8));
                }
            }
            finally{fitting=false;}
        }
        void ResizeText(int next)
        {
            index=Math.Clamp(next,0,sizes.Length-1);
            var previous=scaled;
            scaled=index==0?null:new Font(original.FontFamily,original.SizeInPoints*sizes[index]/100f,original.Style);
            form.Font=scaled??original;
            previous?.Dispose();
            reset.Text=sizes[index]+" %";
            reset.AccessibleName=(I18n.Get("Font size", "bfd07028d68d") + " ")+reset.Text+(" " + I18n.Get("· Reset to 100%", "edc48110cde1"));
            Fit();
            form.PerformLayout();
            if(DesktopAccess.Descendants(form).FirstOrDefault(c=>c.Focused) is {} focus)DesktopAccess.Reveal(focus);
        }
        form.Disposed+=(_,_)=>scaled?.Dispose();
        plus.Click+=(_,_)=>ResizeText(index+1);
        minus.Click+=(_,_)=>ResizeText(index-1);
        reset.Click+=(_,_)=>ResizeText(0);
        // AutoSize can grow the wrapped content after the viewport has calculated
        // its range. Keep the last controls reachable after a font or width change.
        wrapper.SizeChanged+=(_,_)=>{
            if(!frame.IsDisposed && wrapper.Height>0 && frame.AutoScrollMinSize.Height!=wrapper.Height)
                frame.AutoScrollMinSize=new Size(0,wrapper.Height);
        };
        frame.ClientSizeChanged+=(_,_)=>Fit();
        form.Shown+=(_,_)=>Fit();
        form.KeyDown+=(_,e)=>{
            if(e.Handled)return;
            switch(e.KeyData)
            {
                case Keys.Control|Keys.Add:
                case Keys.Control|Keys.Oemplus:
                case Keys.Control|Keys.Shift|Keys.Oemplus:ResizeText(index+1);break;
                case Keys.Control|Keys.Subtract:
                case Keys.Control|Keys.OemMinus:ResizeText(index-1);break;
                case Keys.Control|Keys.D0:
                case Keys.Control|Keys.NumPad0:ResizeText(0);break;
                case Keys.F6:
                case Keys.Shift|Keys.F6:DesktopAccess.Move(e.Shift,[..areas,zoom]);break;
                default:return;
            }
            e.SuppressKeyPress=true;
        };
    }

    internal static void Wipe(params TextBox[] inputs)
    {
        foreach(var input in inputs)
        {
            input.Clear();
            input.ClearUndo();
        }
    }
}
