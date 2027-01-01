using MultiTunnelDL.Core;

internal sealed class TextLabWindow:Form
{
    private readonly TextBox input=new(){Dock=DockStyle.Fill,Multiline=true,WordWrap=true,ScrollBars=ScrollBars.Vertical,
        TabIndex=1,MaxLength=LocalReading.Limit,PlaceholderText=I18n.Get("Insert text here or select a local accompanying file.", "5be3ebd8d51c")};
    private readonly TextBox query=new(){Dock=DockStyle.Fill,MaxLength=160,PlaceholderText=I18n.Get("Search word, question about the text or operating question", "6f65bf258056"),TabIndex=2};
    private readonly ListBox hits=new(){Dock=DockStyle.Fill,HorizontalScrollbar=true,IntegralHeight=false,TabIndex=4};
    private readonly Button find=new(){AutoSize=true,Text=I18n.Get("Text & search", "61dfd66f2828")};
    private readonly Button ask=new(){AutoSize=true,Text=I18n.Get("Ant&wort in the text", "f692702b5b92"),Name="notesAsk",
        AccessibleDescription=I18n.Get("Short question about the document. Shows up to three matching lines unchanged, for example, for questions about storage space.", "5a56d2562869")};
    private readonly Button summary=new(){AutoSize=true,Text=I18n.Get("&Short version", "02b1aa024828")};
    private readonly Button onnx=new(){AutoSize=true,Name="notesOnnx",Text=I18n.Get("Phi-3 · local", "cb3378127418"),Enabled=false,
        AccessibleDescription=I18n.Get("Local summary with Phi-3 and ONNX GenAI. Checks all package files before launch. No download.", "9a3cc4fe1d8c")};
    private readonly Button preferred=new(){Text=I18n.Get("Short version model", "752a58ebe962"),AutoSize=true,AccessibleDescription=I18n.Get("Uses the chosen local language model.", "75c20cf59e09")};
    private readonly Button respond=new(){Text=I18n.Get("Model questions", "958e1c23431a"),AutoSize=true,AccessibleDescription=I18n.Get("Answer the question in the text box locally. No action is performed.", "7c672fccce3f")};
    private readonly Button model=new(){AutoSize=true,Name="notesPhi",Text=I18n.Get("Windows AI", "0c6762cc613c"),Enabled=false,
        AccessibleDescription=I18n.Get("Check Windows permission and model, then summarize the current text locally.", "7e1084a6b34c")};
    private readonly Button actions=new(){AutoSize=true,Text=I18n.Get("&Propose actions", "7aaa39cfb1fa")};
    private readonly Button file=new(){AutoSize=true,Text=I18n.Get("Opening &Text files …", "3a0d833e1bc0")};
    private readonly Button jump=new(){AutoSize=true,Text=I18n.Get("Zur & Fundstelle", "26555dff78bc"),Enabled=false};
    private readonly Button cancel=new(){AutoSize=true,Text=I18n.Get("Cancel", "f7ff1178af20"),Enabled=false};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(715,0),UseMnemonic=false};
    private CancellationTokenSource? pending;
    private TextPassage[] locations=[];
    private ReadingCollection? collection;
    private string[] labels=[];
    private string Origin(TextPassage passage)
    {
        if(collection==null)return $"Line {passage.Line}";
        var local=collection.Resolve(passage);
        return $"{local.Document} · {labels[local.Document-1]} · line {local.Line}";
    }
    private void LoadSelection(string[] names,string[] documents)
    {
        var selection=new ReadingCollection(documents);
        input.Text=selection.Text;
        collection=selection.Count>1?selection:null;
        labels=names;
        input.ReadOnly=collection!=null;
        preferred.Enabled=respond.Enabled=collection==null && !AiPreferences.Load().LocalDisabled && !OfflineTestGuard.IsSealed;
        model.Enabled=WindowsSummary.Included && collection==null && !OfflineTestGuard.IsSealed;
        onnx.Enabled=OnnxSummary.Included && collection==null && !OfflineTestGuard.IsSealed;
        status.Text=collection==null?I18n.Get("File open in memory. Changes apply only to this text.", "1ea457a63ff1"):
            $"{collection.Count} {I18n.Get("Documents open. Hits show filename and line. Empty ends multiple view.", "7e3da13ee619")}";
    }
    internal TextLabWindow():this(null,null){}
    internal TextLabWindow(string? example,string? content)
    {
        IDisposable? surface=null;
        Shown+=(_,_)=>surface??=LocalAiBridge.OpenSurface();
        VisibleChanged+=(_,_)=>{if(!Visible)LocalAiBridge.ReleaseIdle();};
        Disposed+=(_,_)=>surface?.Dispose();
        ServicesWindow.Style(this,I18n.Get("Searching text and summarizing", "3e53e228e838"),new Size(790,650));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(420,340);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(14)};
        for(int i=0;i<7;i++)root.RowStyles.Add(i==1 || i==4?new RowStyle(SizeType.Percent,i==1?55:45):new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        FlowLayoutPanel Bar(int row){
            var bar=new FlowLayoutPanel{AutoSize=true,TabIndex=row,Dock=DockStyle.Fill};
            root.Controls.Add(bar,0,row);return bar;
        }
        DesktopAccess.Identify(input,"notesSource",I18n.Get("Original text", "1168506551b5"));
        DesktopAccess.Identify(query,"notesQuery",I18n.Get("Search word or action", "331df09b43a0"));
        DesktopAccess.Identify(hits,"notesResults",I18n.Get("References or actions", "c1ce32e8f6f1"));
        DesktopAccess.Identify(jump,"notesJump",I18n.Get("To the reference", "7018fad7064b"));
        file.Name="notesFile";find.Name="notesFind";summary.Name="notesSummary";actions.Name="notesSuggest";
        if(TextModels.Turkish(AiPreferences.Load().TextModel))
        {
            preferred.Text=I18n.Get("Summarizing Turkish", "63cdb098e00c");
            preferred.AccessibleDescription=I18n.Get("Create a Turkish short version with Bilge.", "0024460d9ec2");
            respond.Text=I18n.Get("Bilge asking", "621cf66c3db3");
            respond.AccessibleDescription=I18n.Get("Answer a question locally in Turkish.", "cce59b2970ad");
        }
        var top=Bar(0);
        var reset=new Button{AutoSize=true,Text=I18n.Get("Empty", "9de63c78485e"),Name="notesReset"};
        top.Controls.AddRange([file,reset,new Label{AutoSize=true,Text=I18n.Get("Only local · original file remains unchanged", "655f76519446"),Padding=new Padding(0,6,0,0)}]);
        root.Controls.Add(input,0,1);
        root.Controls.Add(query,0,2);
        var bar=Bar(3);
        bar.Controls.AddRange([find,ask,summary,preferred,respond,model,onnx,actions,cancel]);
        preferred.Click+=async (_,_)=>await Analyze("profile-summary");
        respond.Click+=async (_,_)=>await Analyze("profile-answer");
        root.Controls.Add(hits,0,4);
        DesktopAccess.Status(status,"notesStatus",I18n.Get("Result of text analysis", "5a745ab7d066"));
        root.Controls.Add(status,0,5);
        var end=Bar(6);
        var close=new Button{AutoSize=true,Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel};
        end.Controls.AddRange([jump,close]);
        CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(725,575),top,input,query,bar,hits,end);
        if(content!=null)input.Text=content;
        if(example!=null){
            if(example=="find")LoadSelection([I18n.Get("Instructions.txt", "54b41a9f7192"),I18n.Get("Checklist.md", "5699a8e27232")],[I18n.Get("Audio output and reproduction", "157d3ba7f9fb"),LocalReading.Example]);
            else input.Text=example=="actions"?"":LocalReading.Example;
            query.Text=example switch{"find"=>I18n.Get("Checksum", "86da55c6b6f8"),"ask"=>I18n.Get("How much storage space do I need?", "e334e4af7afb"),"actions"=>I18n.Get("How can I slow the pace?", "1911ab0bfee0"),_=>""};
        }
        bool allowed=!AiPreferences.Load().LocalDisabled;
        input.ReadOnly=!allowed || collection!=null;query.ReadOnly=!allowed;
        file.Enabled=summary.Enabled=find.Enabled=ask.Enabled=actions.Enabled=allowed;
        status.Text=!allowed?I18n.Get("Local AI is deactivated in the settings.", "7a6807b6c8da"):
            example=="actions"?I18n.Get("Enter a question. The proposals don't start an action.", "4b8d50642c41"):
            I18n.Get("The short version selects original lines. F6 alternates between text, search and result.", "a2eb7271c450");
        void Clear(){
            locations=[];hits.Items.Clear();jump.Enabled=false;
            if(pending==null && allowed)status.Text=I18n.Get("Text or search term changed.", "d2417bd8eb9e");
        }
        input.TextChanged+=(_,_)=>Clear();
        query.TextChanged+=(_,_)=>Clear();
        reset.Click+=(_,_)=>{
            pending?.Cancel();LocalAiBridge.ReleaseIdle();collection=null;labels=[];
            input.Clear();query.Clear();Clear();
            bool activeNow=pending==null && !AiPreferences.Load().LocalDisabled;
            input.ReadOnly=!activeNow;
            preferred.Enabled=respond.Enabled=activeNow && !OfflineTestGuard.IsSealed;
            model.Enabled=activeNow && WindowsSummary.Included && !OfflineTestGuard.IsSealed;
            onnx.Enabled=activeNow && OnnxSummary.Included && !OfflineTestGuard.IsSealed;
            input.Focus();
        };
        file.Click+=(_,_)=>{
            if(pending!=null)return;
            using var open=new OpenFileDialog{Multiselect=true,Title=I18n.Get("Select up to twelve local texts", "34f2ff11c0db"),Filter="Local text files|*.txt;*.md;*.srt;*.vtt;*.lrc;*.nfo"};
            if(open.ShowDialog(this)!=DialogResult.OK)return;
            try {
                var paths=open.FileNames;
                if(paths.Length>ReadingCollection.Maximum)throw new FormatException(I18n.Get("Select a maximum of twelve texts.", "79907faa9038"));
                var texts=paths.Select(LocalReading.ReadDocument).ToArray();
                LoadSelection(paths.Select(path=>Path.GetFileName(path)).ToArray(),texts);
                query.Focus();
            }
            catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
            {status.Text=e is FormatException?e.Message:I18n.Get("Local file not readable. Previous text is preserved.", "f5db7b8ca376");}
        };
        cancel.Click+=(_,_)=>pending?.Cancel();
        preferred.Enabled=respond.Enabled=allowed && collection==null && !OfflineTestGuard.IsSealed;
        model.Enabled=WindowsSummary.Included && allowed && collection==null && !OfflineTestGuard.IsSealed;
        onnx.Enabled=OnnxSummary.Included && allowed && collection==null && !OfflineTestGuard.IsSealed;
        if(!OnnxSummary.Included)onnx.Text=I18n.Get("ONNX GenAI · Package required", "a9218c954f40");
        onnx.AccessibleName=OnnxSummary.Included?I18n.Get("Phi-3 · local (ONNX GenAI)", "dc5d7d33546e"):onnx.Text;
        onnx.Click+=async (_,_)=>await Analyze("onnx");
        if(!WindowsSummary.Included)model.Visible=false;
        model.Click+=async (_,_)=>await Analyze("phi");
        ask.Click+=async (_,_)=>await Analyze("ask");
        summary.Click+=async (_,_)=>await Analyze("summary");
        find.Click+=async (_,_)=>await Analyze("find");
        actions.Click+=async (_,_)=>await Analyze("actions");
        query.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter){e.SuppressKeyPress=true;(string.IsNullOrWhiteSpace(input.Text)?actions:query.Text.TrimEnd().EndsWith('?')?ask:find).PerformClick();}};
        hits.SelectedIndexChanged+=(_,_)=>jump.Enabled=hits.SelectedIndex>=0 && hits.SelectedIndex<locations.Length;
        hits.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter && jump.Enabled){e.SuppressKeyPress=true;jump.PerformClick();}};
        hits.DoubleClick+=(_,_)=>jump.PerformClick();
        jump.Click+=(_,_)=>{
            int index=hits.SelectedIndex;
            if(index<0 || index>=locations.Length)return;
            var span=locations[index];
            input.Focus();input.Select(span.Offset,span.Length);input.ScrollToCaret();
        };
        FormClosing+=(_,_)=>pending?.Cancel();
        Shown+=async (_,_)=>{
            if(allowed && example!=null)await Analyze(example);
            if(!IsDisposed)(example==null && content==null?input:query).Focus();
        };
    }

    private async Task Analyze(string operation)
    {
        if(pending!=null)return;
        if(operation is not ("profile-summary" or "profile-answer"))LocalAiBridge.ReleaseIdle();
        using var cts=pending=new CancellationTokenSource();
        string text=input.Text,term=query.Text;
        input.ReadOnly=query.ReadOnly=true;
        find.Enabled=ask.Enabled=summary.Enabled=preferred.Enabled=respond.Enabled=model.Enabled=onnx.Enabled=actions.Enabled=file.Enabled=jump.Enabled=false;
        hits.Items.Clear();locations=[];cancel.Enabled=true;
        status.Text=I18n.Get("Text is evaluated locally …", "7c87d6f78f10");
        try{
            if(operation is "profile-summary" or "profile-answer"){
                if(collection!=null)throw new FormatException(I18n.Get("Select a single text file.", "c4d9ebbe62dd"));
                bool question=operation=="profile-answer";
                var request=question && !string.IsNullOrWhiteSpace(term)?term+"\n\n"+text:text;
                var response=await TextModels.Apply(request,question,cts.Token,new Progress<string>(line=>{
                    if(!IsDisposed && pending==cts && !cts.IsCancellationRequested)status.Text=line;
                }));
                cts.Token.ThrowIfCancellationRequested();
                if(IsDisposed)return;
                bool excerpt=response.Id=="source-extract";
                status.Text=excerpt?I18n.Get("Phi time limit reached. Excerpt from the original without AI.", "0a96a6520c60"):I18n.Get("Locally generated text. Compare the answer to the original.", "9b4d9d5728d3");
                using var reader=new ReadingWindow(response.Text){Text=excerpt?response.Model:response.Model+(" " + I18n.Get("· AI response", "88fd08bd8503"))};
                WindowsImageOptions.ShowChild(this,reader);
            }
            else if(operation is "phi" or "onnx"){
                if(collection!=null)throw new FormatException(I18n.Get("Open a single file for modeling.", "5ecb4ffc589c"));
                string name=operation=="onnx"?I18n.Get("Phi-3 · local", "cb3378127418"):"Windows-KI";
                if(operation=="onnx")status.Text=I18n.Get("Phi-3 is checked. The local summary may take a few minutes.", "ae35978fd01b");
                string result;
                if(operation=="phi"){
                    status.Text=I18n.Get("Windows permission and model are checked …", "dd58b47bc208");
                    int state=await WindowsSummary.CheckForUser(this,cts.Token, message => { if (!IsDisposed) status.Text=message; });
                    cts.Token.ThrowIfCancellationRequested();
                    if(IsDisposed)return;
                    if(WindowsSilica.AllowsLocalAlternative(state) && SignedPhi3.Installed && OnnxSummary.Included){
                        AiPreferences.RequireLocal();
                        if(MessageBox.Show(this,WindowsSilica.Describe(state)+("\n\n" + I18n.Get("Summarize this text once with the separate local Phi-3? All data remains on this PC.", "c43ff6bfcb9c")),
                            "Windows AI not available",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){
                            status.Text=I18n.Get("No model request started. The short version of original lines remains available.", "ebf0154d2396");
                            return;
                        }
                        cts.Token.ThrowIfCancellationRequested();
                        name=I18n.Get("Phi-3 · local", "cb3378127418");
                        status.Text=I18n.Get("Phi-3 is checked. The summary runs locally.", "e319c9af4118");
                        result=await Task.Run(()=>LocalSummary.Create(new OnnxSummary(),text,cts.Token),cts.Token);
                    }else{
                        if(state!=0)throw new FormatException(WindowsSilica.Describe(state)+(" " + I18n.Get("The short version of original lines remains available.", "64825592e5b9")));
                        status.Text=I18n.Get("Windows creates the local short version …", "ce0fe91eda5d");
                        result=await new WindowsSilica().Summarize(text,cts.Token)??throw new FormatException(I18n.Get("Windows did not return text.", "af4607980ceb"));
                    }
                }else result=await Task.Run(()=>LocalSummary.Create(new OnnxSummary(),text,cts.Token),cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if(IsDisposed)return;
                AiPreferences.RequireLocal();
                status.Text=I18n.Get("Check the model response with the original. It may contain errors.", "99bcef2d0e49");
                using var reader=new ReadingWindow(result){Text=name+(" " + I18n.Get("· Unchecked short version", "8eb7b1bc4013"))};
                WindowsImageOptions.ShowChild(this,reader);
            }
            else if(operation=="actions"){
                var suggestions=Engine.Suggest(term);
                hits.Items.AddRange(suggestions.Actions);
                status.Text=$"{suggestions.Actions.Length} {I18n.Get("The action can be opened with Ctrl+K in the main window.", "49804f4778f4")}";
            }
            else{
                var result=await Task.Run(()=>LocalReading.Analyze(new(operation,text,term),cts.Token),cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if(IsDisposed)return;
                AiPreferences.RequireLocal();
                locations=result.Matches;
                foreach(var match in locations){
                    string extract=text.Substring(match.Offset,Math.Min(240,match.Length))+(match.Length>240?" …":"");
                    hits.Items.Add($"{Origin(match)}  ·  {extract}");
                }
                status.Text=operation=="ask"?
                    locations.Length==0?I18n.Get("No matching line. Ask shorter or just use a search word.", "dc2e68c1d7b3"):
                        $"{locations.Length} von {result.Total} {I18n.Get("The original reference is checked with the input button.", "84371b14ca76")}":
                    operation=="summary"?$"{locations.Length} {I18n.Get("Original lines selected; the short version may omit any information.", "92a6d61a46bd")}":
                    $"{locations.Length} von {result.Total} {I18n.Get("Enter in the result marks the original line.", "87a826e36588")}";
            }
            if(hits.Items.Count>0)hits.SelectedIndex=0;
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Evaluation aborted.", "15c88ef1e3e3");}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception){
            if(!IsDisposed)status.Text=I18n.Get("Model runtime is not available. Please check the local model selection.", "bc21275997c1");
        }
        catch(Exception e) when(e is NotSupportedException or FormatException or ArgumentException){
            if(!IsDisposed)status.Text=e is FormatException or NotSupportedException?e.Message:I18n.Get("Invalid signs in the text.", "a234cd0fb456");
        }
        finally{
            pending=null;
            if(!IsDisposed){
                bool allowed=!AiPreferences.Load().LocalDisabled;
                cancel.Enabled=false;input.ReadOnly=!allowed || collection!=null;query.ReadOnly=!allowed;
                find.Enabled=ask.Enabled=summary.Enabled=actions.Enabled=file.Enabled=allowed;
                preferred.Enabled=respond.Enabled=allowed && collection==null && !OfflineTestGuard.IsSealed;
                model.Enabled=WindowsSummary.Included && allowed && collection==null && !OfflineTestGuard.IsSealed;
                onnx.Enabled=OnnxSummary.Included && allowed && collection==null && !OfflineTestGuard.IsSealed;
                if(!allowed){locations=[];hits.Items.Clear();jump.Enabled=false;}
            }
        }
    }
}
