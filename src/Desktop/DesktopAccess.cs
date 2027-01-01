// Areas are explicit. F6 never activates an action, even if a focused button is selected.
internal sealed class SnapshotStatus(Func<string> read) : Label
{
    internal string ReadSnapshot()=>read();
}

internal static class DesktopAccess
{
    internal static IEnumerable<Control> Descendants(Control root)
    {
        foreach(Control child in root.Controls)
        {
            yield return child;
            foreach(var nested in Descendants(child))yield return nested;
        }
    }

    internal static bool Move(bool backwards, params Control[] areas)
    {
        int current=Array.FindIndex(areas,a=>a.ContainsFocus);
        if(current<0)current=backwards?0:-1;
        for(int i=1;i<=areas.Length;i++)
        {
            var next=areas[(current+(backwards?-i:i)+areas.Length)%areas.Length];
            if(!next.Visible || !next.Enabled)continue;
            if(next.CanSelect && next.TabStop)
            {
                next.Select();
                if(next.ContainsFocus || next.Focus())return true;
            }
            if(next.SelectNextControl(null,true,true,true,false))return true;
        }
        return false;
    }

    internal static void KeysFor(Form form, params Control[] areas)
    {
        form.KeyPreview=true;
        form.KeyDown+=(_,e)=>
        {
            if(e.Handled)return;
            if(e.KeyData==(Keys.Control|Keys.Shift|Keys.R) && ReadFocus(form)){e.SuppressKeyPress=true;return;}
            if(e.KeyData==(Keys.Control|Keys.Shift|Keys.I))
            {
                var status=Descendants(form).OfType<Label>().FirstOrDefault(x=>x.Visible && x.LiveSetting!=System.Windows.Forms.Automation.AutomationLiveSetting.Off);
                if(status!=null){e.SuppressKeyPress=true;ReadStatus(form,status);}
                return;
            }
            if(e.KeyData!=Keys.F6 && e.KeyData!=(Keys.Shift|Keys.F6))return;
            if(Move(e.Shift,areas))e.SuppressKeyPress=true;
        };
    }

    internal static void Identify(Control c,string id,string label)
    {
        c.Name=id;
        c.AccessibleName=label;
    }

    // Only supply brief, non-sensitive UI messages. Never send the current text
    // of password controls, arbitrary error details or the contents of a chat.
    internal static bool Notify(Form? window,string message,bool urgent=false)
    {
        if(window is not {Visible:true,IsHandleCreated:true,IsDisposed:false,Disposing:false}
           || Form.ActiveForm!=window || string.IsNullOrWhiteSpace(message))return false;
        return window.AccessibilityObject.RaiseAutomationNotification(
            System.Windows.Forms.Automation.AutomationNotificationKind.Other,
            urgent ? System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent
                   : System.Windows.Forms.Automation.AutomationNotificationProcessing.MostRecent,message);
    }

    // Filter edits can rebuild a list many times during a single key sequence.
    // Read the final selection once, after focus has settled on the new control.
    internal static Action<string> AfterInput(Control origin,bool direct=false,bool onlyWhileFocused=false)
    {
        var timer=new System.Windows.Forms.Timer{Interval=420};
        string? latest=null;
        origin.Disposed+=(_,_)=>{latest=null;timer.Dispose();};
        origin.VisibleChanged+=(_,_)=>{if(!origin.Visible)latest=null;};
        timer.Tick+=(_,_)=>{
            timer.Stop();
            string? pending=latest;
            latest=null;
            if(onlyWhileFocused && !origin.ContainsFocus)return;
            if(pending!=null && !origin.IsDisposed && origin.Visible && !Notify(origin.FindForm(),pending,direct)
                && origin is Label label && label.IsHandleCreated && label.FindForm()==Form.ActiveForm)
                label.AccessibilityObject.RaiseLiveRegionChanged();
        };
        return text=>{
            if(origin.IsDisposed || origin.Disposing)return;
            timer.Stop();
            latest=null;
            if(string.IsNullOrEmpty(text) || !origin.Visible || !origin.IsHandleCreated || origin.FindForm()!=Form.ActiveForm)return;
            latest=text;
            timer.Start();
        };
    }

    internal static void Status(Label label,string id,string title,bool announceSelection=false)
    {
        Identify(label,id,title);
        label.AccessibleRole=AccessibleRole.StatusBar;
        label.LiveSetting=System.Windows.Forms.Automation.AutomationLiveSetting.Polite;
        // UIA clients need the value in Name. WinForms does not consistently project
        // AccessibleDescription into HelpText for a StatusBar (including the first value).
        var queued=announceSelection?AfterInput(label,direct:true):null;
        void Announce()
        {
            label.AccessibleName=string.IsNullOrWhiteSpace(label.Text)?title:title+" · "+label.Text;
            if(queued!=null)queued(label.AccessibleName);
            else if(label.IsHandleCreated && label.Visible && !label.IsDisposed)
                label.AccessibilityObject.RaiseLiveRegionChanged();
        }
        label.AccessibleDescription=I18n.Get("Read message with Ctrl+Shift+I or by double click.", "58d115e6f176");
        label.DoubleClick+=(_,_)=>{if(label.FindForm() is {} owner)ReadStatus(owner,label);};
        Announce();
        label.TextChanged+=(_,_)=>Announce();
    }

    // Explicitly limited to display text and the document pane. Never lift credential
    // fields, paths, connection forms or other arbitrary control contents into a reader.
    internal static bool ReadFocus(Form owner)
    {
        if(owner is ReadingWindow)return false;
        Control? active=Descendants(owner).FirstOrDefault(x=>x.Focused);
        string? value=active switch{
            TextBox {Multiline:true,PasswordChar:'\0',UseSystemPasswordChar:false} box
                when box.Name is "visionOutput" or "transcriptText" or "notesSource" or "aiExample" or "computeResult"
                =>box.SelectionLength>0?box.SelectedText:box.Text,
            ListBox list when list.Name is "transcriptHits" or "notesResults"=>list.SelectedItem?.ToString(),
            _=>null
        };
        if(string.IsNullOrWhiteSpace(value))return false;
        using var reader=new ReadingWindow(value){Text=I18n.Get("Reading the selection", "c191902b72e5")};
        WindowsImageOptions.ShowChild(owner,reader);
        return true;
    }

    private static void ReadStatus(Form owner,Label label)
    {
        // A snapshot remains stable while a transfer or player is changing the live text.
        string text=label is SnapshotStatus rich?rich.ReadSnapshot():label.AccessibleName??label.Text;
        using var reader=new ReadingWindow(text);
        WindowsImageOptions.ShowChild(owner,reader);
    }

    // Never use the current contents of a textbox, a task name or a path as the automation ID.
    private static void Prepare(Control root,string parent,DesktopAppearance appearance)
    {
        int index=0;
        foreach(Control c in root.Controls)
        {
            string slot=parent+"."+index++;
            if(string.IsNullOrEmpty(c.Name)) c.Name=slot;
            if(c is ButtonBase button)
            {
                if(appearance.TouchTargets)button.MinimumSize=new Size(Math.Max(button.MinimumSize.Width,44),
                    Math.Max(button.MinimumSize.Height,44));
                if(button is Button b && b is not AccentButton)
                {
                    b.UseVisualStyleBackColor=false;
                    b.BackColor=appearance.Surface;
                    b.ForeColor=DesktopContrast.Readable(appearance.Text,b.BackColor);
                    b.FlatStyle=FlatStyle.Flat;
                    b.FlatAppearance.BorderColor=DesktopContrast.Readable(appearance.Border,appearance.Surface,3);
                    b.FlatAppearance.MouseOverBackColor=appearance.Raised;
                    b.FlatAppearance.MouseDownBackColor=appearance.Selected;
                }
            }
            if(c is TextBoxBase or ComboBox or ListBox or ListView or NumericUpDown)
            {
                c.BackColor=appearance.Surface;
                c.ForeColor=DesktopContrast.Readable(appearance.Text,c.BackColor);
            }
            if(c is Label && c.BackColor!=Color.Transparent)c.ForeColor=DesktopContrast.Readable(c.ForeColor,c.BackColor);
            if(c is ButtonBase or TextBoxBase or ComboBox or ListBox or ListView or DataGridView or DateTimePicker or TrackBar or NumericUpDown)
            {
                c.Enter+=(_,_)=>{
                    if(!c.IsHandleCreated || c.IsDisposed)return;
                    c.BeginInvoke(()=>{
                        if(!c.IsDisposed && c.ContainsFocus)Reveal(c);
                    });
                };
                if(appearance.StrongFocus && c.Parent!=null)
                {
                    var parentPanel=c.Parent;
                    c.GotFocus+=(_,_)=>parentPanel.Invalidate();
                    c.LostFocus+=(_,_)=>parentPanel.Invalidate();
                    parentPanel.Paint+=(_,e)=>{
                        if(!c.ContainsFocus || !c.Visible || c.IsDisposed)return;
                        using var pen=new Pen(DesktopContrast.Readable(appearance.Accent,parentPanel.BackColor,3),2);
                        e.Graphics.DrawRectangle(pen,Rectangle.Inflate(c.Bounds,2,2));
                    };
                }
            }
            if(c is Panel or GroupBox or TabControl)Prepare(c,c.Name,appearance);
        }
    }

    internal static void Reveal(Control child)
    {
        for(Control? p=child.Parent;p!=null;p=p.Parent)
        {
            if(p is not ScrollableControl { AutoScroll:true } sc)continue;
            if(sc.Name!="readingViewport"){sc.ScrollControlIntoView(child);continue;}
            var box=sc.RectangleToClient(child.RectangleToScreen(child.ClientRectangle));
            static int Delta(int first,int last,int viewport)=>first<4?first-4:Math.Max(0,last+4-viewport);
            int dx=Delta(box.Left,box.Right,sc.ClientSize.Width);
            int dy=Delta(box.Top,box.Bottom,sc.ClientSize.Height);
            if(dx!=0 || dy!=0)
                sc.AutoScrollPosition=new Point(dx-sc.AutoScrollPosition.X,dy-sc.AutoScrollPosition.Y);
        }
    }

    // Reserve room for the working area after measuring every wrapping bar at the actual
    // width. The scrollable parent handles vertical overflow, the grid scrolls its own cells.
    internal static void Reflow(Form form, TableLayoutPanel root, Control work, int lines, params Control[] areas)
    {
        AdaptiveDialog(form,root,()=>{
            int width=Math.Max(160,form.ClientSize.Width-root.Padding.Horizontal-2*SystemInformation.VerticalScrollBarWidth);
            int widest=0;
            int height=root.Padding.Vertical+work.Margin.Vertical+Math.Max(26,form.Font.Height+8)*lines
                +SystemInformation.HorizontalScrollBarHeight;
            foreach(Control c in root.Controls)
            {
                if(c==work || (form.Visible && !c.Visible))continue;
                var space=Math.Max(120,width-c.Margin.Horizontal);
                if(c is FlowLayoutPanel bar)
                {
                    foreach(var field in bar.Controls.OfType<CheckBox>())
                        field.MaximumSize=new Size(Math.Max(100,space-field.Margin.Horizontal),0);
                    // A single wide action cannot wrap onto a shorter line. Include
                    // both margins in the scroll range so Reveal can expose its edge.
                    foreach(var button in bar.Controls.OfType<Button>())
                        if(!form.Visible || button.Visible)
                            widest=Math.Max(widest,root.Padding.Horizontal+bar.Margin.Horizontal+
                                bar.Padding.Horizontal+button.Margin.Horizontal+button.Width+8);
                }
                if(c is Label label)label.MaximumSize=new Size(space,0);
                height+=c.GetPreferredSize(new Size(space,0)).Height+c.Margin.Vertical;
            }
            float scale=DesktopAppearance.Current.TextPercent/100f;
            return new Size((int)Math.Ceiling(widest/scale),(int)Math.Ceiling(height/scale));
        },areas,wrap:true);
    }

    internal static void Dialog(Form form, Control content, Size logicalMinimum, params Control[] areas)=>
        AdaptiveDialog(form,content,()=>logicalMinimum,areas);

    internal static void AdaptiveDialog(Form form, Control content, Func<Size> logicalMinimum, params Control[] areas)=>
        AdaptiveDialog(form,content,logicalMinimum,areas,wrap:false);

    private static void AdaptiveDialog(Form form, Control content, Func<Size> logicalMinimum, Control[] areas,bool wrap)
    {
        // Most dialogs have a safe lower bound. If a window is narrower than that,
        // the viewport handles overflow and still exposes the complete focused control.
        form.MinimumSize=new Size(Math.Min(form.MinimumSize.Width,450),Math.Min(form.MinimumSize.Height,340));
        if(content is TableLayoutPanel { ColumnCount:1 } table && table.ColumnStyles.Count==0)
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        DesktopPlacement.Track(form);
        KeysFor(form,areas);
        form.KeyDown+=(_,e)=>{
            if(e.KeyData!=Keys.Escape || !form.TopLevel || form.CancelButton!=null || e.Handled ||
               Descendants(form).OfType<ComboBox>().Any(c=>c.DroppedDown))return;
            e.SuppressKeyPress=true;
            form.Close();
        };
        form.Load+=(_,_)=>{
            var appearance=DesktopAppearance.Current;
            Prepare(content,form.GetType().Name,appearance);
            float scale=appearance.TextPercent/100f;
            // Scroll the complete content rather than cropping the last row on a small desktop.
            var host=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Name="readingViewport"};
            form.SuspendLayout();
            try
            {
                content.Dock=DockStyle.None;
                content.Anchor=AnchorStyles.Top|AnchorStyles.Left;
                content.Location=Point.Empty;
                form.Controls.Add(host);
                host.Controls.Add(content);
                if(scale!=1)
                {
                    var larger=new Font(form.Font.FontFamily,form.Font.SizeInPoints*scale,form.Font.Style);
                    form.Disposed+=(_,_)=>larger.Dispose();
                    form.Font=larger;
                    content.Scale(new SizeF(scale,scale));
                }
                bool sizing=false;
                void Fit()
                {
                    if(sizing || host.IsDisposed || content.IsDisposed)return;
                    sizing=true;
                    try
                    {
                        Size needed=logicalMinimum();
                        var min=new Size((int)Math.Ceiling(needed.Width*scale),
                            (int)Math.Ceiling((needed.Height+(appearance.TouchTargets?90:0))*scale));
                        // Wrapping dialogs can grow vertically while shrinking horizontally.
                        // Commit the new range before querying the client size with its scrollbars.
                        if((wrap || needed.Width==0) && host.AutoScrollMinSize!=min)host.AutoScrollMinSize=min;
                        Size available=host.ClientSize;
                        content.Size=new Size(Math.Max(available.Width,min.Width),Math.Max(available.Height,min.Height));
                    }
                    finally{sizing=false;}
                }
                // WinForms computes scroll ranges during layout using the child's preceding
                // dimensions. Reconcile once after that pass when wrapping changed the height.
                bool pending=false;
                void Settle()
                {
                    if(pending || !host.IsHandleCreated || host.IsDisposed)return;
                    pending=true;
                    host.BeginInvoke(()=>{
                        try
                        {
                            if(host.IsDisposed || content.IsDisposed)return;
                            Fit();
                            host.PerformLayout();
                            var current=Descendants(content).FirstOrDefault(x=>x.Focused);
                            if(current!=null)Reveal(current);
                        }
                        finally{pending=false;}
                    });
                }
                foreach(var label in Descendants(content).OfType<Label>().Where(c=>c.AutoSize))
                    label.TextChanged+=(_,_)=>Settle();
                foreach(var tabs in Descendants(content).OfType<TabControl>())
                {
                    tabs.SelectedIndexChanged+=(_,_)=>Settle();
                    tabs.Enter+=(_,_)=>Settle();
                }
                host.ClientSizeChanged+=(_,_)=>{Fit();Settle();};
                host.SizeChanged+=(_,_)=>{
                    if(!host.IsHandleCreated || host.IsDisposed || !host.ContainsFocus)return;
                    host.BeginInvoke(()=>{
                        if(host.IsDisposed || !host.ContainsFocus)return;
                        var current=Descendants(content).FirstOrDefault(x=>x.Focused);
                        if(current!=null)Reveal(current);
                    });
                };
                Fit();
                Settle();
            }
            finally {form.ResumeLayout(true);}
        };
    }
}
