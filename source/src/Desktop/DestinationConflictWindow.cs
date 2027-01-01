using MultiTunnelDL.Core;

internal sealed class DestinationConflictWindow : Form
{
    public DestinationConflictWindow(Engine engine,string id)
    {
        var task=engine.TaskDetails(id);
        string name=task.PendingOutputName??throw new FormatException(I18n.Get("This download has no unresolved file conflict.", "1cc159ba09ed"));
        ServicesWindow.Style(this,I18n.Get("File already exists", "3feb2e75e2f3"),new Size(760,388));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(430,315);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new(14)};
        for(int i=0;i<4;i++)root.RowStyles.Add(new RowStyle(i==1?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        root.Controls.Add(MainWindow.MakeLabel(I18n.Get("The goal of the finished download", "b3688d9b8b71"),ForeColor),0,0);
        var destination=MainWindow.Editor(Path.Combine(task.Destination??"",name),true);
        destination.ReadOnly=true;
        DesktopAccess.Identify(destination,"conflictPath",I18n.Get("Destination path of the existing file", "6191ef74c6b3"));
        root.Controls.Add(destination,0,1);
        string guidance="Both keep saves the download under a free name. "+
            (I18n.Get("Overwrite replaces the existing file. Skip discards the finished download.", "5cee0526a45c") + " ")+
            I18n.Get("Later, the decision remains open.", "27c7af5e8a89");
        string message=guidance;
        bool returning=false;
        var status=new SnapshotStatus(()=>returning ? message+Environment.NewLine+guidance : message){Text=guidance,AutoSize=true,UseMnemonic=false};
        DesktopAccess.Status(status,"conflictStatus",I18n.Get("Conflict of objectives", "87ffcb69c9f6"));
        root.Controls.Add(status,0,2);
        var actions=MainWindow.Toolbar();
        actions.WrapContents=true;
        root.Controls.Add(actions,0,3);
        var lifetime=new CancellationTokenSource();
        FormClosed+=(_,_)=>lifetime.Cancel();
        Disposed+=(_,_)=>lifetime.Dispose();
        var close=SelectionAccess.Button("conflictLater",I18n.Get("Later", "c47401bce409"),I18n.Get("Close and leave both files unchanged.", "eeec135d047e"));
        close.DialogResult=DialogResult.Cancel;
        CancelButton=close;
        var keep=SelectionAccess.Button("conflictKeep",I18n.Get("Both keep", "7be8b526c4dd"),I18n.Get("Save under a free name in the destination folder.", "30ecd7d20006"));
        var replace=SelectionAccess.Button("conflictReplace",I18n.Get("Override …", "e0eeb3391029"),I18n.Get("Replace existing file only after confirmation.", "80e329e5cb9d"));
        var skip=SelectionAccess.Button("conflictSkip",I18n.Get("Skip over …", "be4ba6d3e4ad"),I18n.Get("Reject download only after confirmation.", "0b3d8a6d4047"));
        var back=SelectionAccess.Button("conflictBack",I18n.Get("Back", "548611ce58f7"),I18n.Get("Return to the decision.", "600b8fd6346f"));
        var commit=SelectionAccess.Button("conflictConfirm",I18n.Get("Confirmation", "15b63b4de303"),I18n.Get("Take a selected action.", "11809d3b732e"));
        back.Visible=commit.Visible=false;
        actions.Controls.AddRange([close,keep,replace,skip,back,commit]);
        string? pending=null;
        bool working=false;
        keep.Click+=async (_,_)=>await Resolve("rename");
        replace.Click+=(_,_)=>Review("replace");
        skip.Click+=(_,_)=>Review("skip");
        commit.Click+=async (_,_)=>{if(pending is {} action)await Resolve(action);};
        back.Click+=(_,_)=>Review(null);
        KeyDown+=(_,e)=>{
            if(e.Handled)return;
            var action=KeyboardCommands.Resolve("conflict",e.KeyData);
            if(action=="help")KeyboardCommands.Help(this,"conflict");
            else if(action=="destination"){destination.Focus();destination.SelectAll();}
            else return;
            e.SuppressKeyPress=true;
        };
        DesktopAccess.Reflow(this,root,destination,4,destination,actions);
        Shown+=(_,_)=>close.Focus();

        void Review(string? action,bool failed=false)
        {
            if(working)return;
            var restore=pending=="skip"?skip:replace;
            pending=action;
            bool reviewing=action!=null;
            returning=!reviewing && !failed;
            if(reviewing)
            {
                commit.Text=action=="replace"?I18n.Get("Now overwrite", "7d513f846a84"):I18n.Get("Now reject it.", "1afb0d83842f");
                commit.AccessibleName=commit.Text;
                back.AccessibleName=action=="replace"?I18n.Get("Back. Overwrite not confirmed yet.", "63ea31c6cfb6"):
                    I18n.Get("Back. Don't discard yet confirmed.", "c1c69ca0cfab");
                back.Visible=commit.Visible=true;
                back.Focus();
                keep.Visible=replace.Visible=skip.Visible=false;
                message=action=="replace"?I18n.Get("Confirm overwrite. Replace the existing file at the destination.", "04543eec61ab"):
                    I18n.Get("The new download is discarded. The existing file remains.", "edeba3757919");
            }
            else
            {
                keep.Visible=replace.Visible=skip.Visible=true;
                restore.Focus();
                back.Visible=commit.Visible=false;
                if(failed)return;
                message=(restore==skip?I18n.Get("Skip the line", "8e463fdd540e"):I18n.Get("Overriding", "2ce55d9df162"))+(" " + I18n.Get("Both files remain unchanged.", "55a823543ede"));
            }
            status.Text=message;
        }
        async Task Resolve(string key)
        {
            if(working || (key!="rename" && pending!=key))return;
            returning=false;
            working=true;
            actions.Enabled=false;
            status.Text=message=I18n.Get("The goal and file integrity are checked …", "bba709935e12");
            try
            {
                await engine.ResolveDestinationConflict(id,key,lifetime.Token);
                if(!IsDisposed)DialogResult=DialogResult.OK;
            }
            catch(Exception error)
            {
                if(IsDisposed)return;
                working=false;
                actions.Enabled=true;
                Review(null,failed:true);
                message=I18n.Get("Do not save possible. Check the error message at the destination and decide again.", "32fcc4493150");
                status.Text=message+" "+error.Message;
                close.Focus();
            }
        }
    }
}
