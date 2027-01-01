using MultiTunnelDL.Core;

internal sealed partial class DeliveryWindow
{
    private readonly CheckBox pauseView=new(){Text=I18n.Get("Stop display", "86751493674a"),AutoSize=true};
    private readonly string[] communityDrafts=["",""];
    private int draftIndex;

    // Two distinct in-memory buffers. The undo buffer must not bridge private and public text.
    private void SwapCommunityDraft()
    {
        int next=communityMode.SelectedIndex;
        if(next is not (0 or 1) || next==draftIndex)return;
        communityDrafts[draftIndex]=input.Text;
        draftIndex=next;
        input.Text=communityDrafts[next];
        input.ClearUndo();
        status.Text=next==1?I18n.Get("Local note. The input remains in the profile.", "03fd353e8f0e"):I18n.Get("Public network. Check transmission targets before transmission.", "64f6e968cb4a");
    }

    private void ConfigureChatAccess(TableLayoutPanel root,FlowLayoutPanel top)
    {
        draftIndex=communityMode.SelectedIndex;
        top.WrapContents=true;
        pauseView.Checked=DesktopAppearance.Current.ReduceMotion;
        DesktopAccess.Identify(pauseView,"chatFreeze",I18n.Get("Stop display", "86751493674a"));
        pauseView.AccessibleDescription=I18n.Get("Only stop automatic updates. Delivery remains unchanged.", "7470bcf80ca9");
        var update=SelectionAccess.Button("chatRefresh",I18n.Get("Refresh", "96bf0098166f"),I18n.Get("Read from the local history. F5.", "e304c42fb0d3"));
        top.Controls.AddRange([pauseView,update]);
        void RefreshOnce()
        {
            RefreshViews();
            status.Text=pauseView.Checked?I18n.Get("The display remains paused.", "7047db1bb886"):I18n.Get("The history is updated.", "8bc659dd640f");
        }
        var announceView=DesktopAccess.AfterInput(pauseView,direct:true);
        pauseView.CheckedChanged+=(_,_)=>{
            if(!pauseView.Checked)RefreshViews();
            status.Text=pauseView.Checked?I18n.Get("The advertisement is stopped. F5 reads the current history.", "b6d0fd9dc4f0"):
                I18n.Get("Automatic display active.", "d9fc81423928");
            announceView(status.Text);
        };
        update.Click+=(_,_)=>RefreshOnce();
        DesktopAccess.Status(status,"chatStatus",I18n.Get("Chat and sharing", "998ccab2915c"));
        status.Text=pauseView.Checked?I18n.Get("Display paused. F5 updates the history.", "f18286e9913c"):I18n.Get("F6 changes the area. Ctrl+Tab changes the page.", "83b1cc79f2fe");
        DesktopAccess.Identify(run,"chatDelivery",I18n.Get("Notification", "6a7a31479443"));
        DesktopAccess.Identify(communityMode,"chatMode",I18n.Get("Public message or local note", "27f917cf179f"));
        DesktopAccess.Identify(inputFilter,"chatOrigin",I18n.Get("Origin of messages", "ee9df1407b62"));
        DesktopAccess.Identify(sendTargets,"chatDestinations",I18n.Get("Broadcasting targets for this session", "4cba9a4b76f4"));
        DesktopAccess.Identify(input,"chatInput",I18n.Get("Message", "53367bc65275"));
        DesktopAccess.Identify(communitySend,"chatSend",I18n.Get("Send", "079bef4e232f"));
        DesktopAccess.Identify(room,"chatRoom",I18n.Get("Target space", "d70238f87618"));
        DesktopAccess.Identify(singleInput,"chatSingleInput",I18n.Get("Message only to this room", "033fe3b77add"));
        DesktopAccess.Identify(roomSend,"chatSingleSend",I18n.Get("Send only here", "d0af6444f0dc"));
        DesktopAccess.Identify(home,"chatHome",I18n.Get("Setting or releasing the starting space", "cc1abafb4403"));
        DesktopAccess.Identify(fileTargets,"chatFileDestinations",I18n.Get("File goals for this session", "57fb278a8cff"));
        void History(ListView view,string id,string title)
        {
            DesktopAccess.Identify(view,id,title);
            view.AccessibleDescription=I18n.Get("Enter opens the selected line for reading.", "63e90f1d1013");
            void Read()
            {
                if(view.SelectedItems.Count!=1)return;
                var row=view.SelectedItems[0];
                var lines=view.Columns.Cast<ColumnHeader>().Select((col,i)=>col.Text+Environment.NewLine+
                    (i<row.SubItems.Count?row.SubItems[i].Text:""));
                using var reader=new ReadingWindow(string.Join(Environment.NewLine+Environment.NewLine,lines)){Text=title};
                WindowsImageOptions.ShowChild(this,reader);
            }
            view.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter){e.SuppressKeyPress=true;Read();}};
            view.DoubleClick+=(_,_)=>Read();
        }
        History(chat,"chatHistory",I18n.Get("The course of the community", "1a678f2f3e67"));
        History(singleChat,"chatRoomHistory",I18n.Get("Course of the selected space", "505f3aa8e452"));
        History(files,"chatFiles",I18n.Get("Files and delivery", "ad8d48ef817f"));
        History(targets,"chatTargets",I18n.Get("Saved destinations and routes", "c459f96108ba"));
        var sectionList=new List<Control>{top,tabs};
        foreach(TabPage page in tabs.TabPages)
        {
            page.BackColor=DesktopAppearance.Current.Surface;
            page.ForeColor=DesktopAppearance.Current.Text;
            if(page.Controls[0] is TableLayoutPanel grid)
            {
                foreach(Control c in grid.Controls)
                {
                    if(c is FlowLayoutPanel bar)bar.WrapContents=true;
                    sectionList.Add(c);
                }
            }
            else sectionList.Add(page.Controls[0]);
        }
        DesktopAccess.AdaptiveDialog(this,root,()=>{
            int width=Math.Max(180,ClientSize.Width-root.Padding.Horizontal-2*SystemInformation.VerticalScrollBarWidth);
            int inner=Math.Max(142,width-48);
            foreach(var bar in sectionList.OfType<FlowLayoutPanel>())
                if(bar.Parent is TableLayoutPanel)bar.MaximumSize=new Size(bar==top?width:inner,0);
            status.MaximumSize=new Size(width-8,0);
            roomDetail.MaximumSize=new Size(inner-8,0);
            int scale=DesktopAppearance.Current.TextPercent;
            input.Width=singleInput.Width=Math.Min(inner-10,490*scale/100);
            foreach(var combo in new[]{room,communityMode,inputFilter})
            {
                int cap=combo==inputFilter?152:245;
                combo.Width=Math.Min(inner-10,cap*scale/100);
                combo.DropDownWidth=Math.Max(combo.Width,Math.Min(530*scale/100,Screen.FromControl(this).WorkingArea.Width-48));
            }
            foreach(Control field in tabs.TabPages[2].Controls[0].Controls)
            {
                if(field is Label label)label.MaximumSize=new Size(Math.Max(100,inner-44),0);
                if(field is TextBox box)box.Width=Math.Max(100,inner-44);
            }
            int height=root.Padding.Vertical+top.GetPreferredSize(new Size(width,0)).Height+
                status.GetPreferredSize(new Size(width,0)).Height+tabs.ItemSize.Height+7*Font.Height+88;
            if(tabs.SelectedTab?.Controls[0] is TableLayoutPanel selected)
                foreach(var bar in selected.Controls.OfType<FlowLayoutPanel>())
                    height+=bar.GetPreferredSize(new Size(inner,0)).Height+bar.Margin.Vertical;
            return new Size(0,(int)Math.Ceiling(height*100d/scale));
        },sectionList.ToArray());
        KeyDown+=(_,e)=>{
            if(e.Handled || DesktopAccess.Descendants(this).OfType<ComboBox>().Any(b=>b.DroppedDown))return;
            switch(KeyboardCommands.Resolve("chat",e.KeyData))
            {
                case "help":KeyboardCommands.Help(this,"chat");break;
                case "refresh":RefreshOnce();break;
                case "freeze":pauseView.Checked=!pauseView.Checked;break;
                case "compose":
                    Control? field=tabs.SelectedIndex switch {
                        0=>input,1=>singleInput,2=>Controls.Find("chatPrivateRoom",true).FirstOrDefault(),_=>null};
                    if(field?.CanFocus==true)field.Focus();
                    else status.Text=I18n.Get("No input is available on this page.", "e326e4e716c7");
                    break;
                case "history":
                    var list=tabs.SelectedIndex switch {0=>chat,1=>singleChat,3=>files,4=>targets,_=>null};
                    if(list==null)status.Text=I18n.Get("The private handover has no course.", "177d9149154a");
                    else {list.Focus();if(list.SelectedItems.Count==0 && list.Items.Count>0)
                        {var last=list.Items[list.Items.Count-1];last.Selected=last.Focused=true;last.EnsureVisible();}}
                    break;
                default:return;
            }
            e.SuppressKeyPress=true;
        };
    }
}
