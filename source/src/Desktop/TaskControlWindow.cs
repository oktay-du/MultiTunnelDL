using MultiTunnelDL.Core;

internal sealed class TaskControlWindow:Form
{
    internal TaskControlWindow(Engine engine,string id)
    {
        ServicesWindow.Style(this,I18n.Get("Contract and connection", "9c5cb137a835"),new Size(796,527));
        MinimumSize=new Size(435,320);
        FormBorderStyle=FormBorderStyle.Sizable;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(14),ColumnCount=1,RowCount=5};
        for(int i=0;i<5;i++)root.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        var state=MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);
        DesktopAccess.Status(state,"transferState",I18n.Get("Mission and allocation", "f1f4996cd3b3"));
        root.Controls.Add(state,0,0);
        var tools=MainWindow.Toolbar();
        tools.WrapContents=true;
        var find=MainWindow.Editor("");
        find.PlaceholderText=I18n.Get("Filtering routes", "68a582791752");
        find.Dock=DockStyle.None;
        find.Width=200;
        DesktopAccess.Identify(find,"transferFilter",I18n.Get("Filter routes by name", "7b3cbb4edfe0"));
        var ready=new CheckBox{AutoSize=true,Text=I18n.Get("Assigned routes only", "c628647da70c"),Name="transferEligible"};
        var refresh=SelectionAccess.Button("transferReload",I18n.Get("Refresh", "96bf0098166f"),I18n.Get("F 5 reads the stored data again.", "3a2e57a1bfba"));
        tools.Controls.AddRange([find,ready,refresh]);
        root.Controls.Add(tools,0,1);
        var list=new ListView{Dock=DockStyle.Fill,MultiSelect=false,FullRowSelect=true,HideSelection=false,View=View.Details,
            HeaderStyle=ColumnHeaderStyle.Nonclickable,Name="transferRoutes",AccessibleName=I18n.Get("Routes for this task", "c0c98ce0d8cc")};
        list.Columns.Add(I18n.Get("Assignment", "750995d65d65"),113);
        list.Columns.Add("Route",300);
        list.Columns.Add(I18n.Get("Condition", "630d1a734a83"),159);
        list.Columns.Add(I18n.Get("Service", "ecc4f77cf213"),154);
        root.Controls.Add(list,0,2);
        var explanation=MainWindow.Editor("",true);
        explanation.ReadOnly=true;
        explanation.Dock=DockStyle.Top;
        explanation.Height=86;
        DesktopAccess.Identify(explanation,"transferDetail",I18n.Get("Condition and next step", "fc8f625aa44f"));
        root.Controls.Add(explanation,0,3);
        var actions=MainWindow.Toolbar();
        actions.WrapContents=true;
        var pause=SelectionAccess.Button("transferPause",I18n.Get("Stops", "67c37ff20e11"),I18n.Get("Just stop this task.", "0d0bb2facd45"));
        var assign=SelectionAccess.Button("transferAssign",I18n.Get("Assigning route", "f8c456507706"),I18n.Get("The download will then be paused.", "feb832f8be14"));
        var resume=SelectionAccess.Button("transferResume",I18n.Get("Resume", "76f6db6d9811"),I18n.Get("Continue this order with the stored assignment.", "daa522bf8c6c"));
        var close=SelectionAccess.Button("transferClose",I18n.Get("Close", "b808f6e97075"),I18n.Get("Return to the mission.", "515014909f6f"));
        close.DialogResult=DialogResult.Cancel;
        CancelButton=close;
        actions.Controls.AddRange([pause,assign,resume,close]);
        root.Controls.Add(actions,0,4);
        TaskRouteView? view=null;
        string note="";
        bool refreshing=false;
        TaskRouteOption? Selected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as TaskRouteOption:null;
        string Label(TaskRouteOption row)=>row.Local.Id==Engine.DirectRoute?I18n.Get("Direct Windows connection", "8f3243ff6e85"):row.Local.Name;
        static string Evidence(TaskRouteOption row)=>row.Evidence switch{
            "confirmed"=>I18n.Get("Confirmed", "61794f0a3e3a"),"failed"=>I18n.Get("Test failed", "652a3aebe3cf"),_=>I18n.Get("No proof", "dacef3684350")};
        static string Availability(TaskRouteOption row)=>row.Offline?I18n.Get("Not available", "5db96a2a9332"):
            !row.Eligible?I18n.Get("Locked for change", "f8a6135eb63e"):row.Slow?I18n.Get("Slowly", "de834d289ce8"):row.Active?I18n.Get("In use", "886a129194e1"):"Zuweisbar";

        void Explain()
        {
            if(refreshing)return;
            var selected=Selected();
            assign.Enabled=view?.Editable==true && selected is {Eligible:true,Selected:false};
            bool pending=assign.Enabled;
            resume.Enabled=view?.Status=="paused" && !pending &&
                (view.Assignment=="automatic" || view.Options.Any(x=>x.Selected && x.Eligible));
            string next=view?.Status switch{
                "waiting" or "running"=>I18n.Get("Stop the order before changing.", "6e187098b883"),
                "paused" when pending=>I18n.Get("Assign route will continue the order, and then select the stored line to continue.", "8a31b5d6879b"),
                "paused" when !resume.Enabled=>I18n.Get("Select an assignable route. In this dialog, the direct Windows path remains blocked.", "d30685cff1a0"),
                "paused"=>I18n.Get("Continue uses the stored assignment.", "8a4295e67005"),
                _=>I18n.Get("A change of route is only possible for paused orders.", "5fb719878c67")
            };
            explanation.Text=(selected==null?I18n.Get("Not a suitable route.", "e9d8f3e723d0"):Label(selected)+" · "+Availability(selected)+(" " + I18n.Get("· Service", "f99ff990e845") + " ")+Evidence(selected))
                +Environment.NewLine+next;
        }
        void Fill(string? preserve=null)
        {
            refreshing=true;
            try
            {
                preserve??=Selected()?.Local.Id;
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    foreach(var row in view?.Options??[])
                    {
                        if((ready.Checked && !row.Eligible) || !Label(row).Contains(find.Text.Trim(),StringComparison.OrdinalIgnoreCase))continue;
                        list.Items.Add(new ListViewItem([row.Selected?I18n.Get("Saved", "5e2338e21142"):"Alternative",Label(row),Availability(row),Evidence(row)]){Tag=row});
                    }
                }
                finally{list.EndUpdate();}
                var entries=list.Items.Cast<ListViewItem>();
                var chosen=entries.FirstOrDefault(i=>((TaskRouteOption)i.Tag!).Local.Id==preserve)??
                    entries.FirstOrDefault(i=>((TaskRouteOption)i.Tag!).Selected);
                if(chosen!=null){chosen.Selected=chosen.Focused=true;chosen.EnsureVisible();}
                pause.Enabled=view?.Status is "waiting" or "running";
                var jobState=view?.Status switch{
                    "paused"=>"Paused","running"=>I18n.Get("Downloading", "9dd9e4204ba3"),"waiting"=>"Waiting","finished"=>"Finished",
                    "failed"=>I18n.Get("Error", "f6cc01cb7edb"),"conflict"=>I18n.Get("Conflict of objectives", "87ffcb69c9f6"),"skipped"=>"Skipped",_=>"Unknown"};
                var binding=view?.Assignment switch{
                    "unavailable"=>I18n.Get("Assigned route missing or offline", "67170171d3ca"),"windows"=>I18n.Get("Windows connection", "4158efd879b7"),
                    "automatic"=>I18n.Get("Automatic assignment", "51c7ba3d521a"),"pinned"=>I18n.Get("Fixed route", "f66352f1b7fa"),_=>I18n.Get("No allocation", "eb1c23ccfd59")};
                state.Text=$"{jobState} · {binding} · {list.Items.Count} {I18n.Get("Routes visible", "d5ec781fb646")}"+(note.Length>0?" · "+note:"");
            }
            finally{refreshing=false;}
            Explain();
        }
        void Reload(string message="")
        {
            note=message;
            try{view=engine.TaskRoutes(new(id));}
            catch(Exception e) when(e is FormatException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                note=I18n.Get("Order or route data no longer available.", "da489b0151aa");
                view=null;
            }
            Fill();
        }
        void SetState(string action)
        {
            if(action=="resume" && !resume.Enabled || action=="pause" && !pause.Enabled)return;
            try
            {
                if(view==null)return;
                engine.SetReviewedTransferState(id,view.Revision,action);
                Reload(action=="pause"?I18n.Get("Stop requested. F5 updates the display.", "9e8f9da23af4"):I18n.Get("Continuation requested.", "660973865e7d"));
            }
            catch(Exception error) when(error is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException)
            {Reload(I18n.Get("The order could not be changed.", "3b799127cae3"));}
            close.Focus();
        }
        pause.Click+=(_,_)=>SetState("pause");
        resume.Click+=(_,_)=>SetState("resume");
        assign.Click+=(_,_)=>{
            if(view==null || Selected() is not {Eligible:true} route)return;
            try
            {
                view=engine.TaskRoutes(new(id,view.Revision,route.Key));
                note=I18n.Get("The order remains paused.", "a27181f6b266");
                Fill(route.Local.Id);
            }
            catch(Exception e) when(e is FormatException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {Reload(I18n.Get("Route could not be assigned. Please check the current selection.", "daccf5796e6b"));}
            list.Focus();
        };
        refresh.Click+=(_,_)=>Reload();
        list.SelectedIndexChanged+=(_,_)=>Explain();
        find.TextChanged+=(_,_)=>Fill();
        ready.CheckedChanged+=(_,_)=>Fill();
        KeyDown+=(_,e)=>{
            if(e.Handled)return;
            string? action=KeyboardCommands.Resolve("transfer",e.KeyData);
            if(action=="filter"){find.Focus();find.SelectAll();}
            else if(action=="refresh")Reload();
            else if(action=="help")KeyboardCommands.Help(this,"transfer");
            else if(action is "next-match" or "previous-match")KeyboardCommands.Cycle(list,e.Shift);
            else return;
            e.SuppressKeyPress=true;
        };
        DesktopAccess.Reflow(this,root,list,6,tools,list,explanation,actions);
        Shown+=(_,_)=>{Reload();find.Focus();};
    }
}
