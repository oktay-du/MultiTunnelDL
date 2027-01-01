using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class WindowsShareWindow:Form
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Open(nint owner,nint paths,int chars,string message,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Status(nint handle,out int status);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseShare(nint handle);

    private readonly Engine engine;
    private readonly WindowsShareLaunch launch;
    private readonly Button share=MainWindow.Button(I18n.Get("Open Windows Sharing", "c93d0c05d03b"),true);
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("Release status", "b87d569987a5")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private FileStream[] files=[];
    private nint native;
    private long deadline;

    internal WindowsShareWindow(Engine engine,WindowsShareLaunch launch)
    {
        this.engine=engine;this.launch=launch;
        var review=engine.PreviewWindowsShare(launch.Request);
        if(review.Revision!=launch.Request.Revision)throw new FormatException(I18n.Get("The release dates have been changed.", "07872fc2cfae"));
        ServicesWindow.Style(this,I18n.Get("Sharing with Windows", "6ba73ad8f9da"),new Size(700,470));
        MinimumSize=new Size(560,360);FormBorderStyle=FormBorderStyle.Sizable;
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,60));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,40));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("Check files and text. Windows handles the transfer via the sharing destination you have chosen.", "9faef7211482"),UseMnemonic=false},0,0);
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Files for sharing", "4575cc078991")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),430);list.Columns.Add("Bytes",130);
        foreach(var file in review.Files)list.Items.Add(new ListViewItem([file.Name,file.Bytes.ToString("N0")]));
        grid.Controls.Add(list,0,1);
        var message=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
            Text=launch.Request.Text??"",AccessibleName=I18n.Get("Text for release", "2a2d3974868e"),PlaceholderText=I18n.Get("No text selected", "b6af6861819d")};
        grid.Controls.Add(message,0,2);
        status.Text=I18n.Get("Check Sharing and Select Target in Windows.", "e5608c85a76b");
        grid.Controls.Add(status,0,3);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Click+=(_,_)=>Close();
        share.Click+=(_,_)=>BeginShare();actions.Controls.AddRange([close,share]);
        grid.Controls.Add(actions,0,4);Controls.Add(grid);CancelButton=close;
        timer.Tick+=(_,_)=>Poll();
        FormClosed+=(_,_)=>{EndShare();timer.Dispose();};
    }
    private void BeginShare()
    {
        if(native!=0 || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        nint buffer=0;
        share.Enabled=false;
        try
        {
            files=engine.OpenWindowsShare(launch);
            string names=string.Concat(files.Select(file=>file.Name+"\0"));
            buffer=Marshal.StringToHGlobalUni(names);
            Check(LocalVision.Function<Open>("WindowsShareOpen")(Handle,buffer,names.Length,launch.Request.Text??"",out native));
            if(native==0)throw new IOException(I18n.Get("Windows could not open the release.", "85d976cf2fe0"));
            deadline=Environment.TickCount64+120000;
            status.Text=I18n.Get("Windows Sharing open.", "297887f35c06");
            timer.Start();
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            EndShare();
            status.Text=error is FormatException or IOException?error.Message:I18n.Get("Windows sharing is currently not available.", "6448eef9e687");
        }
        finally {if(buffer!=0)Marshal.FreeHGlobal(buffer);}
    }
    private void Poll()
    {
        if(native==0)return;
        if(LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)
        {EndShare();Close();return;}
        if(Environment.TickCount64>=deadline)
        {EndShare();status.Text=I18n.Get("The release selection has expired.", "08a185d2c419");return;}
        try
        {
            Check(LocalVision.Function<Status>("WindowsShareStatus")(native,out int current));
            if(current==1)status.Text=I18n.Get("Passed files to Windows. Please select Release Target.", "bf21088f655d");
            if(current==2)
            {EndShare();status.Text=I18n.Get("Sharing destination selected in Windows. The shipping status shows the sharing destination.", "d3c260390fcc");}
            if(current==3)
            {EndShare();status.Text=I18n.Get("Windows could not pass the selected data.", "b4f5419f884e");}
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {EndShare();status.Text=I18n.Get("Windows release has ended.", "5911f026ff8d");}
    }
    private static void Check(int result){if(result<0)Marshal.ThrowExceptionForHR(result);}
    private void EndShare()
    {
        timer.Stop();
        var handle=native;native=0;
        if(handle!=0)
        {
            try{_=LocalVision.Function<CloseShare>("WindowsShareClose")(handle);}
            catch(Exception error) when(error is not OutOfMemoryException){}
        }
        foreach(var file in files)file.Dispose();
        files=[];share.Enabled=true;
    }
    internal static void Select(Form owner,Engine engine,string[]? ids=null)
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked)return;
        string[]? paths=null;
        if(ids==null || ids.Length==0)
        {
            using var picker=new OpenFileDialog{Multiselect=true,CheckFileExists=true,Title=I18n.Get("Select files to share", "631f3fd601c1")};
            if(picker.ShowDialog(owner)!=DialogResult.OK)return;
            paths=picker.FileNames;
        }
        var request=new WindowsShareRequest(ids,paths);
        var review=engine.PreviewWindowsShare(request);
        using var dialog=new WindowsShareWindow(engine,new(Storage.Root,request with{Revision=review.Revision,Confirm=true}));
        dialog.ShowDialog(owner);
    }
    internal static void SelectText(Form owner,Engine engine)
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked)return;
        using var editor=new Form();
        ServicesWindow.Style(editor,I18n.Get("Share text or link", "ec0ba702f17c"),new Size(625,330));
        var message=new TextBox{Dock=DockStyle.Fill,Multiline=true,ScrollBars=ScrollBars.Vertical,MaxLength=8192,
            AccessibleName=I18n.Get("Text or link to be shared", "aae613aad6ed")};
        var next=MainWindow.Button(I18n.Get("Checking for release", "aff74d957194"),true);next.Dock=DockStyle.Bottom;next.DialogResult=DialogResult.OK;
        editor.Controls.AddRange([message,next]);editor.AcceptButton=next;
        if(editor.ShowDialog(owner)!=DialogResult.OK || string.IsNullOrWhiteSpace(message.Text))return;
        var request=new WindowsShareRequest(Text:message.Text);
        var review=engine.PreviewWindowsShare(request);
        using var dialog=new WindowsShareWindow(engine,new(Storage.Root,request with{Revision=review.Revision,Confirm=true}));
        dialog.ShowDialog(owner);
    }
}
