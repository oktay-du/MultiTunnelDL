using MultiTunnelDL.Core;

internal sealed class KdeCommandWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Commands of the coupled counterpart", "7f340f5376e4")};
    private readonly TextBox command=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,AccessibleName=I18n.Get("Precise device command", "d660f3b4ba57")};
    private readonly TextBox output=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,AccessibleName=I18n.Get("Output of the device commands", "e7f6f1f00a04")};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=28,UseMnemonic=false,AccessibleName=I18n.Get("Command status", "2e44cd8a6e4a")};
    private readonly Button refresh=MainWindow.Button(I18n.Get("Request list", "e1bacc05a7f7")),run=MainWindow.Button(I18n.Get("Exporters …", "0fbfd8d4bc44"),true);
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=900};
    private KdeCommand[] previous=[];
    private bool busy;
    internal KdeCommandWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;
        ServicesWindow.Style(this,I18n.Get("KDE Connect · Device commands", "95aab5970548"),new Size(880,570));
        MinimumSize=new Size(660,420);FormBorderStyle=FormBorderStyle.Sizable;
        list.Columns.Add("Name",260);list.Columns.Add(I18n.Get("Commander", "c8505b89f048"),550);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(8)};
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,40));layout.RowStyles.Add(new RowStyle(SizeType.Percent,20));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,40));
        layout.Controls.Add(list,0,0);layout.Controls.Add(command,0,1);layout.Controls.Add(output,0,2);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([refresh,run,close]);Controls.AddRange([layout,status,actions]);CancelButton=close;
        list.SelectedIndexChanged+=(_,_)=>{command.Text=Selected()?.Command??"";run.Enabled=!busy&&Selected()!=null;};
        refresh.Click+=async(_,_)=>await Execute(async()=>{await engine.RefreshKdeCommands(new(session,true),lifetime.Token);status.Text=I18n.Get("Requested command list.", "741139ad1cbc");});
        run.Click+=async(_,_)=>await Execute(RunCommand);
        timer.Tick+=(_,_)=>Render();Render();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private KdeCommand? Selected()=>list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as KdeCommand;
    private void Render()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var view=engine.KdeCommands(new(session,true));
            if(!previous.SequenceEqual(view.Commands))
            {
                string? key=Selected()?.Key;
                list.BeginUpdate();list.Items.Clear();
                foreach(var item in view.Commands)
                {
                    var row=new ListViewItem([item.Name,item.Command]){Tag=item};list.Items.Add(row);
                    if(item.Key==key)row.Selected=true;
                }
                list.EndUpdate();previous=view.Commands;
            }
            string text=string.Join("\r\n\r\n",view.Output.Select(item=>
                $"{item.Command} · {item.State}"+(item.ExitCode.HasValue?$" · Exit {item.ExitCode.Value}":"")+
                "\r\n"+string.Join("\r\n",item.Standard)+"\r\n"+string.Join("\r\n",item.Error.Select(line=>(I18n.Get("Error:", "402c937603f0") + " ")+line))));
            if(output.Text!=text)output.Text=text;
            refresh.Enabled=!busy;run.Enabled=!busy&&Selected()!=null;
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {list.Items.Clear();previous=[];command.Clear();output.Clear();refresh.Enabled=run.Enabled=false;status.Text=I18n.Display(error.Message);}
    }
    private async Task Execute(Func<Task> operation)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;refresh.Enabled=run.Enabled=false;
        try{await operation();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Render();}
    }
    private async Task RunCommand()
    {
        if(Selected() is not {} chosen)return;
        var request=new KdeCommandRequest(session,chosen.Key);
        var review=engine.PreviewKdeCommand(request);
        if(review.Command!=chosen)throw new IOException(I18n.Get("The device command has been changed. Select again.", "c8d7ed6c231f"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Confirming device command", "037c4f0885ac"),new Size(680,360));
        var label=new Label{Dock=DockStyle.Top,Height=52,Text=review.Peer+"\r\n"+review.Command.Name,AccessibleName=I18n.Get("Target and command name", "510ba6c25f3d")};
        var exact=new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Both,WordWrap=false,Text=review.Command.Command,
            AccessibleName=I18n.Get("Executable order of the counterpart", "4cd38b3895f7")};
        var confirm=MainWindow.Button(I18n.Get("Execution at opposite location", "716182bbe368"),true);confirm.DialogResult=DialogResult.Yes;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};bar.Controls.AddRange([cancel,confirm]);
        dialog.Controls.AddRange([exact,label,bar]);dialog.CancelButton=cancel;dialog.AcceptButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.Yes||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        await engine.RunKdeCommand(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        if(!IsDisposed)status.Text=I18n.Get("The other party executes it.", "d3d0c1b1c828");
    }
}
