using MultiTunnelDL.Core;

internal sealed class KdeRemoteInputWindow:Form
{
    private sealed record SpecialChoice(string Name,int Code)
    {public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly string session;
    private readonly Panel touchpad=new(){Dock=DockStyle.Fill,TabStop=true,AccessibleName=I18n.Get("Relative touchpad for the opposite station", "cca289e577cd"),
        AccessibleDescription=I18n.Get("Move when mouse pressed or touch contact. Clicks and arrows are available as separate buttons.", "ec54fea4a0e4")};
    private readonly TextBox text=new(){Dock=DockStyle.Fill,MaxLength=256,AccessibleName=I18n.Get("Text for the remote keyboard", "dd222f3660b9")};
    private readonly ComboBox special=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=140,AccessibleName=I18n.Get("Special button removed", "e078dcf2facb")};
    private readonly CheckBox ctrl=new(){Text=I18n.Get("Ctrl", "9bf0b3e38709"),AutoSize=true},shift=new(){Text=I18n.Get("Switching", "bf119f45cd7c"),AutoSize=true},
        alt=new(){Text=I18n.Get("Old", "c91da2e0203b"),AutoSize=true},super=new(){Text="Windows",AutoSize=true};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("State of remote input", "12d51988bceb")};
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=35};
    private Point? previous;
    private double x,y;
    private bool busy,held;
    internal KdeRemoteInputWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;ServicesWindow.Style(this,I18n.Get("KDE Connect · Remote control", "b5c39b20c423"),new Size(720,520));MinimumSize=new Size(520,360);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var peer=engine.KdeCurrent();
        layout.Controls.Add(new Label{Text=(I18n.Get("Opposite ·", "a4207227fa4c") + " ")+(peer.RemoteName??peer.Peer),AutoSize=true},0,0);
        touchpad.BackColor=SystemColors.ControlDarkDark;
        var hint=new Label{Text=I18n.Get("Move hands", "2858a68587d6"),ForeColor=SystemColors.ControlLightLight,AutoSize=true,Location=new Point(12,12)};
        touchpad.Controls.Add(hint);layout.Controls.Add(touchpad,0,1);
        var controls=Bar(Button(I18n.Get("Click", "d1b73103d579"),()=>Send("click")),Button(I18n.Get("Double-click", "4fe3118bfdec"),()=>Send("double-click")),
            Button(I18n.Get("Right-click", "d6d5bd054be7"),()=>Send("right-click")),Button("Mittelklick",()=>Send("middle-click")),
            Button(I18n.Get("Holding", "4f9123ba0433"),async()=>{if(!held&&!busy){held=true;await Send("hold");}}),
            Button(I18n.Get("Let go of", "4eec4ee89fb3"),async()=>{if(await Send("release"))held=false;}),
            Button("↑",()=>Send("move",0,-30)),Button("↓",()=>Send("move",0,30)),
            Button("←",()=>Send("move",-30,0)),Button("→",()=>Send("move",30,0)),
            Button(I18n.Get("Scroll high", "5da9bd4e8aa6"),()=>Send("scroll",0,-30)),Button(I18n.Get("Scroll down", "9823aea45693"),()=>Send("scroll",0,30)));
        layout.Controls.Add(controls,0,2);
        var keyboard=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=2};
        keyboard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));keyboard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keyboard.Controls.Add(text,0,0);keyboard.Controls.Add(Button(I18n.Get("Send text", "6268c226d4c3"),async()=>
        {if(text.TextLength>0&&await Send("text",value:text.Text))text.Clear();}),1,0);
        string[] names=[I18n.Get("Back-to-back", "42e2e324aba1"),"Tab","Zeilenvorschub",I18n.Get("Arrow left", "99f0f141cf73"),I18n.Get("Arrow high", "b1806ea9a955"),I18n.Get("Arrow right", "4916c4d2d386"),I18n.Get("Arrow down", "d4bfe3517865"),
            I18n.Get("Image high", "b79f6bf1759a"),I18n.Get("Image down", "fb03a6daf39c"),"Pos1",I18n.Get("End", "2ddcd606c872"),I18n.Get("Entry", "a5ce7b5d4230"),I18n.Get("Remove", "3828375a2d45"),"Esc",I18n.Get("Pressure", "d9afd08a61d8"),I18n.Get("Rollers", "74fa1b2d740d"),I18n.Get("Ctrl", "9bf0b3e38709"),I18n.Get("Old", "c91da2e0203b"),I18n.Get("Switching", "bf119f45cd7c"),"Windows",
            "F1","F2","F3","F4","F5","F6","F7","F8","F9","F10","F11","F12"];
        for(int i=0;i<names.Length;i++)special.Items.Add(new SpecialChoice(names[i],i+1));special.SelectedIndex=11;
        var keyBar=Bar(special,ctrl,shift,alt,super,Button(I18n.Get("Send the button", "2c01a75c0f27"),()=>Send("special-key",code:(special.SelectedItem as SpecialChoice)?.Code??12)));
        keyboard.Controls.Add(keyBar,0,1);keyboard.SetColumnSpan(keyBar,2);
        layout.Controls.Add(keyboard,0,3);layout.Controls.Add(status,0,4);Controls.Add(layout);
        touchpad.MouseDown+=(_,args)=>{if(args.Button==MouseButtons.Left){touchpad.Focus();touchpad.Capture=true;previous=args.Location;}};
        touchpad.MouseMove+=(_,args)=>
        {
            if(previous is not {} point)return;
            x=Math.Clamp(x+args.X-point.X,-2500,2500);y=Math.Clamp(y+args.Y-point.Y,-2500,2500);previous=args.Location;
        };
        touchpad.MouseUp+=(_,_)=>{previous=null;touchpad.Capture=false;};
        touchpad.MouseCaptureChanged+=(_,_)=>previous=null;
        touchpad.MouseWheel+=async(_,args)=>await Send("scroll",0,-args.Delta/4.0);
        timer.Tick+=async(_,_)=>await Tick();timer.Start();
        Deactivate+=async(_,_)=>{previous=null;x=y=0;if(held)await ReleasePointer();};
        FormClosing+=async(_,_)=>{if(held)await ReleasePointer();};
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private Button Button(string name,Func<Task> action)
    {var button=MainWindow.Button(name);button.Click+=async(_,_)=>await action();return button;}
    private bool Available()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return false;
        try
        {
            var view=engine.KdeCurrent();
            return view.Id==session&&view.State=="connected"&&view.Paired&&view.RemoteInput;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException){return false;}
    }
    private async Task Tick()
    {
        if(!Available()){Close();return;}
        if(!busy&&(x!=0||y!=0))
        {
            double dx=x,dy=y;x=y=0;await Send("move",dx,dy);
        }
        else if(!busy&&engine.KdeCurrent().RemoteKeyboardReady==false)status.Text=I18n.Get("The counterpart is not yet ready for keyboard input.", "89c592286010");
    }
    private async Task<bool> Send(string action,double dx=0,double dy=0,string? value=null,int code=0)
    {
        if(busy||!Available())return false;
        busy=true;
        try
        {
            bool key=action is "key" or "special-key";
            bool result=await engine.SendKdeRemoteInput(new(session,action,dx,dy,value,code,
                key&&ctrl.Checked,key&&shift.Checked,key&&alt.Checked,key&&super.Checked,true),lifetime.Token);
            if(!IsDisposed&&action is not ("move" or "scroll"))status.Text=I18n.Get("Entry sent.", "66615a90c3b4");
            return result;
        }
        catch(OperationCanceledException){return false;}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);return false;}
        finally{busy=false;}
    }
    private async Task ReleasePointer()
    {
        held=false;
        if(!Available())return;
        try{await engine.SendKdeRemoteInput(new(session,"release",Confirm:true),CancellationToken.None);}
        catch(Exception error)when(error is not OutOfMemoryException){}
    }
}
