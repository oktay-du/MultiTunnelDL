using MultiTunnelDL.Core;

internal sealed class ActionSearchWindow : Form
{
    private readonly TextBox search=new(){Dock=DockStyle.Fill,MaxLength=160,AccessibleName=I18n.Get("Search for action", "d7a402d7da6d"),TabIndex=0,
        PlaceholderText=I18n.Get("Search for action, file type or service", "358bcfa1b367")};
    private readonly ListBox entries=new(){Dock=DockStyle.Fill,TabIndex=1,AccessibleName=I18n.Get("Available actions", "9cf21538abd3"),
        HorizontalScrollbar=true,IntegralHeight=false};
    private readonly Label overview=new(){AutoSize=true,UseMnemonic=false,AccessibleName="Auftragsstatus"};
    private readonly Label help=new(){AutoSize=true,UseMnemonic=false};
    private readonly Button open=new(){Text=I18n.Get("Open", "bc385a30b537"),AutoSize=true,TabIndex=2,AccessibleName=I18n.Get("Open selected action", "225bf3573b8a")};
    private readonly Button steps=new(){Name="actionSteps",Text=I18n.Get("&Reading steps", "0b45f550d452"),AutoSize=true,TabIndex=2,
        AccessibleName=I18n.Get("Reading Steps", "3923510e7911"),AccessibleDescription=I18n.Get("Read instructions without performing the action.", "142b36cb7a1d")};
    private readonly Engine engine;
    public string? Choice{get;private set;}

    internal ActionSearchWindow(Engine engine)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Search for actions · Ctrg+K", "27e34bd3b5a9"),new Size(800,555));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(455,330);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=5,AutoScroll=true};
        for(int i=0;i<5;i++)grid.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(grid);
        grid.Controls.Add(search,0,0);grid.Controls.Add(overview,0,1);grid.Controls.Add(entries,0,2);grid.Controls.Add(help,0,3);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=2};
        var cancel=new Button{Text=I18n.Get("Close", "b808f6e97075"),AutoSize=true,TabIndex=3,DialogResult=DialogResult.Cancel};
        var suggest=new Button{Text=I18n.Get("&proposals", "194600ed9776"),AutoSize=true,TabIndex=1,AccessibleDescription=I18n.Get("Find similar actions to the task you entered. No execution.", "57d09198c525")};
        open.Name="actionOpen";
        DesktopAccess.Identify(suggest,"actionSuggest",I18n.Get("Proposals", "4238ec18355e"));
        suggest.Enabled=!AiPreferences.Load().LocalDisabled;
        if(!suggest.Enabled)suggest.Text=I18n.Get("Proposals from", "fd8c84ae76b0");
        suggest.Click+=(_,_)=>{
            try{if(!string.IsNullOrWhiteSpace(search.Text))Filter(true);entries.Focus();}
            catch(FormatException e){Filter();overview.Text=I18n.Display(e.Message);}
        };
        open.TabIndex=3;
        cancel.TabIndex=4;
        steps.Click+=(_,_)=>{
            if(entries.SelectedItem is not DesktopAction item)return;
            var guide=item.Label+Environment.NewLine+Environment.NewLine+
                string.Join(Environment.NewLine+Environment.NewLine,item.Steps.Select((s,i)=>(i+1)+". "+s));
            using var dialog=new ReadingWindow(guide){Text=I18n.Get("Reading Steps", "3923510e7911")};
            WindowsImageOptions.ShowChild(this,dialog);
            if(!IsDisposed && steps.Enabled)steps.Focus();
        };
        var match=new Button{Text=I18n.Get("Finding with &KI", "a3ca3117833c"),AutoSize=true,TabIndex=2,
            AccessibleDescription=I18n.Get("The local model only suggests an existing action, and opening requires confirmation.", "60d8a0269db8"),
            Enabled=!OfflineTestGuard.IsSealed && !AiPreferences.Load().LocalDisabled};
        var semantic=new Button{Text=I18n.Get("After & Meaning", "d78630564844"),AutoSize=true,Enabled=match.Enabled,
            AccessibleName=I18n.Get("Searching for Actions by Meaning", "750f57d910cf"),AccessibleDescription=I18n.Get("Search locally in the action descriptions. Don't do any action.", "f493289e7fff")};
        var language=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=165,AccessibleName=I18n.Get("Language for the search for meaning", "b6a0c489e4e0")};
        language.Items.AddRange([I18n.Get("Language automatically", "e42f7569942d"),I18n.Get("Türkçe · Bilge", "68f42b294fda"),I18n.Get("in German · Qwen", "29a9b7c72a20"),"English · Qwen"]);
        language.SelectedIndex=0;
        var models=new Button{Text=I18n.Get("Search and models …", "c017b7dd37e3"),AutoSize=true,Enabled=match.Enabled && LocalSessionGuard.SettingsAvailable};
        models.Click+=(_,_)=>{
            if(!LocalSessionGuard.SettingsAvailable || LocalSessionGuard.Covered)return;
            using var window=new TextModelsWindow(engine,true);
            WindowsImageOptions.ShowChild(this,window);
        };
        CancellationTokenSource? choosing=null;
        FormClosing+=(_,_)=>choosing?.Cancel();
        match.Click+=async (_,_)=>await Find(false);
        semantic.Click+=async (_,_)=>await Find(true);
        async Task Find(bool rank)
        {
            if(choosing!=null){choosing.Cancel();return;}
            if(string.IsNullOrWhiteSpace(search.Text)){search.Focus();return;}
            using var cts=choosing=new CancellationTokenSource();
            try{
                search.ReadOnly=true;
                language.Enabled=models.Enabled=entries.Enabled=open.Enabled=steps.Enabled=suggest.Enabled=false;
                semantic.Enabled=rank;
                match.Enabled=!rank;
                var actions=engine.ActionList().Actions.Take(90).ToArray();
                string lang=language.SelectedIndex switch{1=>"tr",2=>"de",3=>"en",_=>"auto"};
                string query=search.Text.Trim();
                var selectedLanguage=GgufModels.SearchLanguage(query,lang);
                bool installed=GgufModels.SearchEditions().Any(m=>m.Id==(selectedLanguage=="tr"?GgufModels.BilgeEmbedding:GgufModels.QwenEmbedding) && GgufModels.Present(m));
                if(rank || installed)
                {
                    if(rank)semantic.Text=I18n.Get("Cancel search", "0db3789f745e");
                    else match.Text=I18n.Get("Cutting off AI", "fc5b2c03172c");
                    overview.Text=I18n.Get("Local search compares the meaning …", "fec723958980");
                    ActionRanking? ranked=null;
                    try{ranked=await GgufModels.RankActions(query,lang,cts.Token);}
                    catch(Exception ex) when(!rank && ex is IOException or FormatException or NotSupportedException)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        AiPreferences.RequireLocal();
                    }
                    cts.Token.ThrowIfCancellationRequested();
                    if(IsDisposed || Disposing || LocalSessionGuard.Covered)return;
                    if(ranked!=null)
                    {
                        var valid=engine.ActionList().Actions;
                        actions=ranked.Actions.Where(a=>valid.Any(x=>x.Id==a.Id)).Take(rank?10:8).ToArray();
                        if(rank)
                        {
                            entries.Items.Clear();
                            entries.Items.AddRange(actions);
                            if(actions.Length>0)entries.SelectedIndex=0;
                            overview.Text=ranked.Model+" · "+ranked.Language.ToUpperInvariant()+(" " + I18n.Get("· Sorted by similarity. Enter opens the selection.", "1b54707801c5"));
                            return;
                        }
                    }
                }
                var table=string.Join("\n",actions.Select((entry,i)=>$"{i+1} {entry.Label}"));
                string task=TextModels.Turkish(AiPreferences.Load().TextModel)?
                    "Almanca listedeki isteğe en uygun eylemi seç. Yalnızca eylemin numarasını yaz. Uygun eylem yoksa 0 yaz.\n"+table+"\nİstek: "+search.Text.Trim():
                    (I18n.Get("Select exactly one action to match, and answer only with your number, 0 if none fits.", "6051d3a58315") + "\n")+table+("\n" + I18n.Get("Task:", "9938af658d72") + " ")+search.Text.Trim();
                match.Text=I18n.Get("Cutting off AI", "fc5b2c03172c");
                overview.Text=I18n.Get("Local model is looking for the right action …", "fb4c20dc34a5");
                var reply=await TextModels.Apply(task,true,cts.Token,new Progress<string>(line=>{
                    if(!IsDisposed && choosing==cts && !cts.IsCancellationRequested)overview.Text=line;
                }));
                cts.Token.ThrowIfCancellationRequested();
                if(IsDisposed || LocalSessionGuard.Covered)return;
                if(!int.TryParse(reply.Text.Trim(),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out int number) || number<1 || number>actions.Length){
                    Filter(true);
                    overview.Text=I18n.Get("No clear model proposal. Similar actions are displayed.", "2e3632d7d3f1");
                    return;
                }
                var choice=actions[number-1];
                var allowed=engine.ActionList().Actions.FirstOrDefault(item=>item.Id==choice.Id);
                if(allowed==null){Filter();return;}
                entries.Items.Clear();
                entries.Items.Add(allowed);
                entries.SelectedIndex=0;
                overview.Text=$"{I18n.Get("Proposal of", "e4b7ceab7cca")} {reply.Model} {I18n.Get("· Open with the Confirm Enter key.", "be0b99ee86b7")}";
                help.Text=allowed.Label+(" " + I18n.Get("· Nothing has been done so far.", "94719344695e"));
            }
            catch(OperationCanceledException){if(!IsDisposed)Filter();}
            catch(Exception ex) when(ex is not OutOfMemoryException){
                if(!IsDisposed){
                    Filter();
                    overview.Text=ex is FormatException or GpuJobException ? ex.Message :
                        I18n.Get("Proposals are not available at the moment, and the normal search remains available.", "69ab7c89ac21");
                }
            }
            finally{
                choosing=null;
                if(!IsDisposed && !Disposing){
                    search.ReadOnly=false;entries.Enabled=true;
                    suggest.Enabled=!AiPreferences.Load().LocalDisabled;
                    language.Enabled=true;
                    semantic.Enabled=match.Enabled=suggest.Enabled && !OfflineTestGuard.IsSealed;
                    models.Enabled=match.Enabled && LocalSessionGuard.SettingsAvailable;
                    semantic.Text=I18n.Get("After & Meaning", "d78630564844");
                    open.Enabled=steps.Enabled=entries.Items.Count>0;
                    match.Text=I18n.Get("Finding with &KI", "a3ca3117833c");entries.Focus();
                }
            }
        }
        buttons.Controls.AddRange([language,semantic,models,suggest,match,steps,open,cancel]);grid.Controls.Add(buttons,0,4);
        AcceptButton=open;CancelButton=cancel;
        open.Click+=(_,_)=>{
            if(entries.SelectedItem is not DesktopAction action)return;
            Choice=action.Id;DialogResult=DialogResult.OK;
        };
        entries.DoubleClick+=(_,_)=>open.PerformClick();
        search.TextChanged+=(_,_)=>Filter();
        search.KeyDown+=(_,e)=>{
            if(e.KeyCode!=Keys.Up&&e.KeyCode!=Keys.Down)return;
            if(entries.Items.Count>0)entries.SelectedIndex=Math.Clamp(entries.SelectedIndex+(e.KeyCode==Keys.Up?-1:1),0,entries.Items.Count-1);
            e.SuppressKeyPress=true;
        };
        entries.SelectedIndexChanged+=(_,_)=>{
            if(entries.SelectedItem is DesktopAction item)help.Text=item.Label+(" " + I18n.Get("· Alt+S shows the steps, input opens the action", "8af36d5e6f18"));
        };
        DesktopAccess.Reflow(this,grid,entries,7,search,entries,buttons);
        DesktopAccess.Identify(search,"actionSearch",I18n.Get("Search for action", "d7a402d7da6d"));
        DesktopAccess.Identify(entries,"actionResults",I18n.Get("Available actions", "9cf21538abd3"));
        DesktopAccess.Status(overview,"actionOverview",I18n.Get("Search result and order status", "9bab33d7e8cc"));
        Shown+=(_,_)=>search.Focus();
        Filter();
    }

    private void Filter(bool similar=false)
    {
        string? id=(entries.SelectedItem as DesktopAction)?.Id;
        var state=engine.ActionList(similar?null:search.Text);
        if(similar){state=state with{Actions=Engine.Suggest(search.Text).Actions};id=null;}
        entries.BeginUpdate();
        try
        {
            entries.Items.Clear();
            entries.Items.AddRange(state.Actions);
            open.Enabled=steps.Enabled=state.Actions.Length>0;
            if(open.Enabled)entries.SelectedIndex=Math.Max(0,Array.FindIndex(state.Actions,x=>x.Id==id));
            else help.Text=I18n.Get("No action found. Enter another keyword.", "47ef6f65b310");
        }
        finally{entries.EndUpdate();}
        overview.Text=(similar?(I18n.Get("Local proposals ·", "d85af25313c3") + " "):"")+$"{entries.Items.Count} {I18n.Get("Actions ·", "5e78f74de726")} {state.Running} {I18n.Get("active ·", "510534f13396")} {state.Waiting} {I18n.Get("Waiting ·", "3ac95315b742")} {state.Finished} finished · " +
            $"{state.Failed} {I18n.Get("Error ·", "a4be468bbc5b")} {state.Conflicts} {I18n.Get("Conflicts", "0f0b5fe494b5")}"+(state.Explanation is {} note?Environment.NewLine+note:"");
        entries.AccessibleDescription=overview.Text;
    }
}
