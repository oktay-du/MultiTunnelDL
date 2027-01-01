using MultiTunnelDL.Core;

internal sealed class TheaterAutomationWindow : Form
{
    private readonly Engine engine;
    private readonly ServiceView service;
    private readonly string? route;
    private readonly CancellationTokenSource lifetime=new();
    private readonly ListView rows=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,
        MultiSelect=false,HideSelection=false,AccessibleName=I18n.Get("Entries of the Media Management Service", "e5d0d1141963")};
    private readonly ComboBox section=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=210,AccessibleName="Datenbereich"};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=45,UseMnemonic=false};
    private readonly Button reload=MainWindow.Button("Laden",true),previous=MainWindow.Button(I18n.Get("Back", "548611ce58f7")),
        next=MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b")),search=MainWindow.Button(I18n.Get("Start searching in service …", "0b94ee50310a"));
    private ArrPage? page;
    private int pageNumber=1;
    private bool busy;

    internal TheaterAutomationWindow(Engine engine,ServiceView service,string? route)
    {
        this.engine=engine;this.service=service;this.route=route;
        ServicesWindow.Style(this,service.Name+(" " + I18n.Get("· Library and queue", "cb8a40e29ff8")),new Size(870,530));
        MinimumSize=new Size(620,350);FormBorderStyle=FormBorderStyle.Sizable;Padding=new Padding(12);
        section.Items.AddRange([I18n.Get("Library", "70862cdee3da"),I18n.Get("Queue", "f0e0c64b1eaa"),I18n.Get("History", "5fd70311d1c0")]);section.SelectedIndex=0;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
        top.Controls.AddRange([section,reload,previous,next,search]);
        rows.Columns.Add(I18n.Get("Title", "abcafc82daaf"),340);rows.Columns.Add("Status",160);rows.Columns.Add("Details",250);
        rows.Columns.Add(I18n.Get("Supervised", "66dec4480f3d"),90);
        Controls.AddRange([rows,status,top]);
        reload.Click+=async (_,_)=>await LoadPage(pageNumber);
        previous.Click+=async (_,_)=>await LoadPage(pageNumber-1);
        next.Click+=async (_,_)=>await LoadPage(page?.NextPage??pageNumber);
        search.Click+=async (_,_)=>await Search();
        section.SelectedIndexChanged+=(_,_)=>{
            page=null;pageNumber=1;rows.Items.Clear();status.Text=I18n.Get("Select “Loads” for call-up.", "e3ff8c521c72");UpdateButtons();
        };
        rows.SelectedIndexChanged+=(_,_)=>UpdateButtons();
        FormClosing+=(_,_)=>lifetime.Cancel();
        FormClosed+=(_,_)=>lifetime.Dispose();
        status.Text=I18n.Get("Connect to the service only with “Shop”.", "70e0e7ba9e42");
        UpdateButtons();
    }
    private ArrEntry? Selected=>rows.SelectedItems.Count==1?rows.SelectedItems[0].Tag as ArrEntry:null;
    private void UpdateButtons()
    {
        if(IsDisposed)return;
        reload.Enabled=section.Enabled=!busy;
        previous.Enabled=!busy && pageNumber>1;
        next.Enabled=!busy && page?.NextPage!=null;
        search.Enabled=!busy && page?.Section=="library" && Selected?.CanSearch==true;
        search.Visible=section.SelectedIndex==0;
    }
    private async Task Operation(Func<CancellationToken,Task> work)
    {
        if(busy || lifetime.IsCancellationRequested)return;
        busy=true;UpdateButtons();
        var token=lifetime.Token;
        try{await work(token);}
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception failure) when(failure is not OutOfMemoryException)
        {
            if(!IsDisposed)status.Text=failure is FormatException or IOException?failure.Message:I18n.Get("The service did not complete the process.", "eeaf9ee62cee");
        }
        finally{busy=false;if(!IsDisposed)UpdateButtons();}
    }
    private Task LoadPage(int number)=>Operation(async token=>{
        if(number<1)return;
        string kind=section.SelectedIndex switch{1=>"queue",2=>"history",_=>"library"};
        status.Text=I18n.Get("The service is loaded …", "07b2411945d9");
        var received=await engine.BrowseAutomation(new(service.Name,kind,route,number),token);
        if(token.IsCancellationRequested || IsDisposed)return;
        page=received;pageNumber=number;
        rows.BeginUpdate();
        try
        {
            rows.Items.Clear();
            foreach(var entry in received.Items)
                rows.Items.Add(new ListViewItem(new[]{entry.Title,entry.Status,entry.Detail,
                    entry.Monitored switch{true=>I18n.Get("Yes", "cde9e58a9a4e"),false=>I18n.Get("No", "90ebc1bde6f3"),_=>"–"}}){Tag=entry});
            if(rows.Items.Count>0)rows.Items[0].Selected=true;
        }
        finally{rows.EndUpdate();}
        status.Text=$"{received.Items.Length} {I18n.Get("Entries · Page", "5dfffe9996a7")} {number} · {received.Connection}";
    });
    private Task Search()=>Operation(async token=>{
        if(page is not {} current || Selected is not {} item)return;
        var request=new ArrSearchRequest(service.Name,current.Revision,item.Id,route);
        var review=engine.PreviewAutomationSearch(request);
        if(MessageBox.Show(this,$"Search for “{review.Title}” on {review.Service}?\r\n\r\nThis service may start downloads. Connection: {review.Connection}.",
            "Confirm search",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        page=null;
        var receipt=await engine.StartAutomationSearch(request with{Revision=review.Revision,Confirm=true},token);
        if(!IsDisposed && !token.IsCancellationRequested)
            status.Text=$"Suchauftrag {receipt.Id??""} an {receipt.Service} {I18n.Get("Presented status:", "1d1467102262")} {receipt.Status}{I18n.Get("Reload for further actions.", "b7b4d6f6755c")}";
    });
}
