using MultiTunnelDL.Core;

internal sealed class LegacyDiscoveryWindow : Form
{
    private readonly Engine engine;
    private readonly string role;
    private readonly string? fileLink;
    private bool IsAres=>role==Engine.AresDhtRole;
    private AresDhtSources? matching;
    private readonly Button import=MainWindow.Button("DHTnodes.dat …");
    private readonly ComboBox seed = new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=285,AccessibleName=I18n.Get("Starting point", "4444b88c2885") };
    private readonly ComboBox port = new() { DropDownStyle=ComboBoxStyle.DropDownList,Width=78,AccessibleName="TCP-Port" };
    private readonly ListView nodes = new() { Dock=DockStyle.Fill, View=View.Details, FullRowSelect=true,
        MultiSelect=false,HideSelection=false,AccessibleName=I18n.Get("Reported nodes", "1cbd9f609538"), BackColor=DesktopAppearance.Current.Surface,
        ForeColor=DesktopAppearance.Current.Text };
    private readonly Button choose=MainWindow.Button("Quellenlisten …");
    private readonly Button forget=MainWindow.Button(I18n.Get("Remove specifications", "d0410b18102b"));
    private readonly Button query=MainWindow.Button(I18n.Get("Individually retrieve", "8b7192f7d048"),true);
    private readonly Button cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly Button use=MainWindow.Button(I18n.Get("Enter the WPN form", "281eceaad955"),true);
    private readonly Label status=MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);
    private CancellationTokenSource? running;
    internal string? Selection {get;private set;}

    internal LegacyDiscoveryWindow(Engine engine,string role)
        : this(engine,role,null) { }

    internal LegacyDiscoveryWindow(Engine engine,string role,string? fileLink)
    {
        this.engine=engine;
        this.fileLink=fileLink;
        this.role=role;
        if(IsAres)use.Text=fileLink==null?I18n.Get("Add contact to starting targets", "b09d90492daa"):I18n.Get("Add TCP source to link", "928d5e6707f2");
        if(fileLink!=null)query.Text=I18n.Get("SHA-1 requests", "6da392f2528d");
        ServicesWindow.Style(this,"MultiTunnelDL · "+role,new Size(920,555));
        MinimumSize=new Size(655,415);
        FormBorderStyle=FormBorderStyle.Sizable;
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new(14)};
        grid.ColumnStyles.Add(new(SizeType.Percent,100));
        for(var i=0;i<5;i++)grid.RowStyles.Add(i==2?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        var message=MainWindow.MakeLabel(fileLink!=null?
            I18n.Get("A query sends the SHA-1 of this file to exactly one selected UDP destination. Ares must be activated.", "eceee3c6bb97"):
            IsAres?I18n.Get("The call requests a UDP contact for more nodes, new contacts are saved only after you have selected them, and there is no automatic connection.", "0dbc0d2c4475"):
            I18n.Get("A peer cache provides possible primary nodes, only the selected destination is requested via the protected route, and the reported nodes remain unchecked.", "daec63c3f12f"),DesktopAppearance.Current.Text);
        message.AutoSize=status.AutoSize=true;
        grid.SizeChanged+=(_,_)=>message.MaximumSize=status.MaximumSize=new Size(Math.Max(400,grid.ClientSize.Width-40),0);
        var top=MainWindow.Toolbar();
        top.WrapContents=true;
        port.Items.AddRange(["7950","7951","7952"]);
        port.SelectedIndex=0;
        top.Controls.AddRange([seed,IsAres?import:port,choose,query,cancel]);
        var columns=fileLink!=null?new[]{(I18n.Get("File source · TCP", "0ef1a56e9712"),245),("Status",190),("Route",350)}:
            IsAres?new[]{(I18n.Get("Contact · UDP", "0e2326fe95ba"),245),("TCP-Port",95),(I18n.Get("Type", "1b024183cb33"),80),("Route",310)}:
            new[]{(I18n.Get("Primary node · TCP", "3c3e60b46970"),245),("UDP-Port",95),(I18n.Get("Age according to cache", "f4c3bb3a6b8b"),150),("Route",310)};
        foreach(var (name,width) in columns)
            nodes.Columns.Add(name,width);
        var bottom=MainWindow.Toolbar();
        bottom.WrapContents=true;
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult=DialogResult.Cancel;
        CancelButton=close;
        bottom.Controls.AddRange([use,forget,close]);
        grid.Controls.Add(message,0,0);grid.Controls.Add(top,0,1);grid.Controls.Add(nodes,0,2);
        grid.Controls.Add(status,0,3);grid.Controls.Add(bottom,0,4);
        Controls.Add(grid);
        seed.SelectedIndexChanged+=(_,_)=>ResetResults();
        port.SelectedIndexChanged+=(_,_)=>ResetResults();
        nodes.SelectedIndexChanged+=(_,_)=>Render();
        cancel.Click+=(_,_)=>running?.Cancel();
        FormClosing+=(_,_)=>running?.Cancel();
        query.Click+=async (_,_)=>await Fetch();
        choose.Click+=async (_,_)=>{
            var values=await LocalSourceLibraryWindow.ShowSources(this,engine,role);
            if(IsDisposed||values is not {Length:>0})return;
            Confirm(values);
        };
        import.Click+=async (_,_)=>{
            using var open=new OpenFileDialog{Title=I18n.Get("Ares-DHT contacts", "4dc30b2fe95f"),Filter="Ares DHT|DHTnodes.dat",CheckFileExists=true};
            if(open.ShowDialog(this)!=DialogResult.OK)return;
            using var operation=new CancellationTokenSource();
            running=operation;
            Render();
            try
            {
                var review=await Engine.ReviewLocalSourceFile(open.FileName,operation.Token);
                if(IsDisposed || operation.IsCancellationRequested)return;
                if(review.Format!="Ares · DHTnodes.dat")throw new FormatException(I18n.Get("Please select DHTnodes.dat from Ares.", "99412e3faf68"));
                if(LocalSourceReviewWindow.Choose(this,review,false) is {Length:>0} values)Confirm(values);
            }
            catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Canceled.", "f629eb18bf7f");}
            catch(Exception e)when(e is IOException or FormatException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            {if(!IsDisposed)status.Text=I18n.Display(e.Message);}
            finally{running=null;if(!IsDisposed)Render();}
        };
        forget.Click+=(_,_)=>{
            if(MessageBox.Show(this,"Remove the stored launch destinations of this type? The original lists remain available.",
                "Remove specifications",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.OK)
                Store([]);
        };
        use.Click+=(_,_)=>{
            if(running!=null||nodes.SelectedItems.Count!=1||nodes.SelectedItems[0].Tag is not string selected)return;
            try
            {
                if(IsAres&&fileLink==null)
                {
                    string message=engine.AddAresDhtContact(selected);
                    Reload();
                    status.Text=message;
                    return;
                }
                if(fileLink!=null && matching==null)return;
                Selection=fileLink==null?selected:Engine.WithAresDhtSource(fileLink,matching!,selected);
                DialogResult=DialogResult.OK;
            }
            catch(Exception e)when(e is IOException or FormatException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
            {status.Text=I18n.Display(e.Message);}
        };
        Reload();
    }

    private void Confirm(string[] values)
    {
        if(MessageBox.Show(this,$"{values.Length} {I18n.Get("Specifications for:", "41baeca411c7")} {role} {I18n.Get("Save and replace the previous list? The selection does not connect.", "83f1ae2c3e7e")}",
            "Startziele",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.OK)
            Store(values);
    }

    private void Store(string[] values)
    {
        try {engine.SaveDiscoverySeeds(role,values);Reload();}
        catch(Exception ex)when(ex is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {status.Text=I18n.Display(ex.Message);}
    }

    private void Reload()
    {
        seed.Items.Clear();
        seed.Items.AddRange(engine.DiscoverySeeds(role));
        if(seed.Items.Count>0)seed.SelectedIndex=0;
        ResetResults();
    }

    private void ResetResults()
    {
        Selection=null;
        matching=null;
        nodes.Items.Clear();
        status.Text=seed.Items.Count==0?I18n.Get("First, select at least one starting destination via source lists.", "1214cf1f28fe"):
            $"{seed.Items.Count} {I18n.Get("Starting targets saved. No retrieval for this selection yet.", "eb2f5e7feb87")}";
        Render();
    }

    private void Render()
    {
        bool idle=running==null;
        seed.Enabled=port.Enabled=choose.Enabled=import.Enabled=idle;
        forget.Enabled=idle && seed.Items.Count>0;
        cancel.Enabled=!idle;
        query.Enabled=idle && seed.SelectedItem is DiscoverySeed;
        use.Enabled=idle && nodes.SelectedItems.Count==1;
    }

    private async Task Fetch()
    {
        if(running!=null||seed.SelectedItem is not DiscoverySeed source)return;
        using var request=new CancellationTokenSource();
        running=request;
        ResetResults();
        status.Text=I18n.Get("Protected route and response of the chosen destination are checked …", "460e4dc2de78");
        try
        {
            if(fileLink!=null)
            {
                var answer=await engine.QueryAresDhtSources(source.Id,AresLink.Preview(fileLink).Sha1!,request.Token);
                if(IsDisposed)return;
                request.Token.ThrowIfCancellationRequested();
                matching=answer;
                foreach(string target in answer.Candidates)
                    nodes.Items.Add(new ListViewItem([target,"Unchecked",answer.Route]){Tag=target});
                status.Text=$"{nodes.Items.Count} {I18n.Get("Possible TCP sources ·", "1df958eb2a61")} {answer.Duplicates} {I18n.Get("doubled ·", "32ff0a1804ba")} {answer.Rejected} verworfen";
                return;
            }
            if(IsAres)
            {
                var answer=await engine.QueryAresDht(source.Id,request.Token);
                if(IsDisposed)return;
                request.Token.ThrowIfCancellationRequested();
                foreach(var contact in answer.Reply.Nodes)
                    nodes.Items.Add(new ListViewItem([contact.Udp,contact.TcpPort.ToString(),contact.Kind.ToString(),answer.Route]){Tag=contact.Udp});
                status.Text=$"{nodes.Items.Count} {I18n.Get("UDP contacts ·", "889adadda616")} {answer.Reply.Duplicates} {I18n.Get("doubled ·", "32ff0a1804ba")} {answer.Reply.Rejected} verworfen";
                return;
            }
            var result=await engine.QueryWinMxCache(source.Id,7950+port.SelectedIndex,request.Token);
            if(IsDisposed)return;
            request.Token.ThrowIfCancellationRequested();
            foreach(var entry in result.Reply.Nodes)
                nodes.Items.Add(new ListViewItem([entry.Primary,entry.UdpPort.ToString(),$"{entry.AgeSeconds} s",result.Route]){Tag=entry.Primary});
            status.Text=$"{nodes.Items.Count} {I18n.Get("Possible primary nodes ·", "cb5ae32400d3")} {result.Reply.Duplicates} {I18n.Get("doubled ·", "32ff0a1804ba")} {result.Reply.Unusable} verworfen";
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Canceled.", "f629eb18bf7f");}
        catch(Exception ex)when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or FormatException or
            ArgumentException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or HttpRequestException)
        {if(!IsDisposed)status.Text=I18n.Display(ex.Message);}
        finally{running=null;if(!IsDisposed)Render();}
    }
}

