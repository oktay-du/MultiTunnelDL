using MultiTunnelDL.Core;

internal sealed class TextModelsWindow : Form
{
    readonly Engine engine;
    readonly ModelEdition[] models=[..GgufModels.Editions(),..GgufModels.SearchEditions()];
    TextModelOption[]? searchModels;
    readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=false,
        ShowItemToolTips=true,AccessibleName=I18n.Get("Text models and availability", "a12033a4761f")};
    readonly ComboBox route=new(){DisplayMember=nameof(RouteServiceChoice.Name),DropDownStyle=ComboBoxStyle.DropDownList,Width=265,
        AccessibleName=I18n.Get("Protected tunnel for model download", "f1db0d28e894")};
    readonly Label status=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(880,0)};
    readonly Label info=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(880,0)};
    readonly Label vision=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(880,0)};
    readonly Button check=MainWindow.Button(I18n.Get("&Examine models", "ed670edc5752"));
    readonly Button setup=MainWindow.Button(I18n.Get("&Downloading …", "cf2c557a0520"));
    readonly Button choose=MainWindow.Button(I18n.Get("&Use", "9c8e7fa532eb"),true);
    readonly Button stop=MainWindow.Button(I18n.Get("& Cancellation", "ca474d6105ee"));
    readonly Button answer=MainWindow.Button(I18n.Get("Editing &Text …", "c5c3e06edb96"));
    readonly Button images=MainWindow.Button(I18n.Get("&Image and OCR …", "2bb346acdebf"));
    readonly ProgressBar bar=new(){Dock=DockStyle.Fill,Maximum=1000,Height=8,AccessibleName=I18n.Get("Progress of the institution", "36cb469881aa")};
    CancellationTokenSource? current;
    TextModelReport? report;

    internal TextModelsWindow(Engine engine,bool searchOnly=false)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Local AI · Model selection", "c70213f1d7cd"),new Size(990,665));
        FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;MinimumSize=new Size(620,455);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,AutoScroll=true,Padding=new(14),RowCount=8};
        for(int row=0;row<8;row++)root.RowStyles.Add(new(row==1?SizeType.Percent:SizeType.AutoSize,100));
        root.Controls.Add(new Label{Text=I18n.Get("Local language models and search models for Ctrl+K", "f6b3a74197ea"),AutoSize=true,Font=new Font(Font,FontStyle.Bold)},0,0);
        list.Columns.Add(I18n.Get("Model", "ff461e69984d"),340);list.Columns.Add(I18n.Get("Selection", "e8b7adc30ad3"),115);list.Columns.Add(I18n.Get("Availability and source", "6a7227a12076"),540);
        list.BackColor=BackColor;list.ForeColor=ForeColor;
        root.Controls.Add(list,0,1);
        root.Controls.Add(info,0,2);
        var actions=MainWindow.Toolbar();
        actions.Controls.AddRange([choose,check,route,setup,stop]);
        root.Controls.Add(actions,0,3);root.Controls.Add(bar,0,4);
        DesktopAccess.Status(status,"textModelStatus",I18n.Get("Model status", "3c32403db803"));
        root.Controls.Add(status,0,5);
        root.Controls.Add(vision,0,6);
        var footer=MainWindow.Toolbar();
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        footer.Controls.AddRange([answer,images,close]);root.Controls.Add(footer,0,7);
        MainWindow.FitActions(root,actions,footer);
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        root.ClientSizeChanged+=(_,_)=>{
            foreach(var line in new[]{info,status,vision})line.MaximumSize=new Size(Math.Max(230,root.ClientSize.Width-60),0);
        };
        Controls.Add(root);CancelButton=close;
        foreach(var p in engine.ModelRoutes())route.Items.Add(p);
        list.SelectedIndexChanged+=(_,_)=>UpdateButtons();
        list.DoubleClick+=(_,_)=>{if(choose.Enabled)choose.PerformClick();};
        check.Click+=async (_,_)=>await Run(Probe);
        choose.Click+=(_,_)=>SelectModel();
        setup.Click+=async (_,_)=>await Run(Install);
        images.Click+=async(_,_)=>{using var dialog=new VisionWindow();await SettingsNavigator.Edit(this,dialog);};
        answer.Click+=async(_,_)=>{using var dialog=new TextLabWindow();await SettingsNavigator.Edit(this,dialog);};
        stop.Click+=(_,_)=>current?.Cancel();
        FormClosing+=(_,_)=>current?.Cancel();
        status.Text=I18n.Get("With \"Check Models\" you read the model name of Windows and check local files, nothing is downloaded.", "bd3bfc21108f");
        vision.Text=I18n.Get("Image and OCR · Windows-OCR, image description with Qwen3-VL and Windows VSR in video preview.", "f434fc1692eb");
        RefreshRows(searchOnly?GgufModels.BilgeEmbedding:AiPreferences.Load().TextModel);
    }

    TextModelOption? Selected=>list.SelectedItems.Count>0?list.SelectedItems[0].Tag as TextModelOption:null;
    void RefreshRows(string id)
    {
        var pref=AiPreferences.Load().TextModel;
        ListViewItem? requested=null;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            void Add(TextModelOption model)
            {
                var row=new ListViewItem(new[]{model.Label,model.Id==pref?I18n.Get("Selected", "569bbd50b0bf"):"",model.Detail})
                    {Tag=model,ToolTipText=model.Detail};
                if(!model.Available)row.ForeColor=DesktopAppearance.Current.Muted;
                list.Items.Add(row);
                if(model.Id==id)requested=row;
            }
            Add(new("auto",TextModels.Label("auto"),true,JarvisText.Trusted?
                I18n.Get("AI Suite · Model choice per task · Port 8091", "6c094e36d679"):I18n.Get("AI Suite · Local release pending", "a6fb47c3fee2"),true));
            if(report!=null)foreach(var model in report.Models)Add(model);
            else
            {
                foreach(string system in new[]{LocalAiBridge.Phi,LocalAiBridge.Aion,LocalAiBridge.Mini,"aion","phi-silica",TextModels.Phi3})
                    Add(new(system,TextModels.Label(system),false,I18n.Get("Not yet tested", "c40a76b329df"),false));
                foreach(var model in models.Where(m=>!m.Embedding))Add(new(model.Id,model.Name,false,model.Size+" · "+model.Publisher+(" " + I18n.Get("· Not yet tested", "e75b370bae15")),true));
            }
            if(searchModels!=null)foreach(var m in searchModels)Add(m);
            else foreach(var m in models.Where(m=>m.Embedding))
                Add(new(m.Id,m.Name,false,m.Size+" · Suchmodell · "+(GgufModels.Present(m)?I18n.Get("Existing file, pending verification", "61f9657411d1"):I18n.Get("Download available", "32e0cdeaa73b")),false));
        }
        finally{list.EndUpdate();}
        requested??=list.Items[0];
        requested.Selected=true;requested.Focused=true;
        if(list.IsHandleCreated)requested.EnsureVisible();
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var row=Selected;
        var edition=models.FirstOrDefault(m=>m.Id==row?.Id);
        bool idle=current==null && !LocalSessionGuard.Covered;
        bool windows=row?.Id is "aion" or "phi-silica" or "windows";
        bool available=report?.WindowsState is 10 or 53 || report?.Permission=="UserPromptRequired";
        setup.Text=windows?I18n.Get("Setting up Windows …", "e7fd5bf0441d"):I18n.Get("Download …", "76937330d357");
        setup.Enabled=idle && (windows?available:edition!=null && row?.Available!=true);
        route.Enabled=idle && edition!=null;
        choose.Enabled=idle && row?.Available==true && edition?.Embedding!=true;
        choose.Text=edition?.Embedding==true?I18n.Get("For Ctrl+K", "02eea1fe91a6"):I18n.Get("&Use", "9c8e7fa532eb");
        check.Enabled=answer.Enabled=images.Enabled=idle;stop.Enabled=current!=null;
        list.Enabled=idle;
        if(edition!=null)
        {
            if(edition.LocalConversion)setup.Text=GgufModels.Present(edition)?I18n.Get("Checking the equipment", "6a43b045a4ee"):I18n.Get("Loading and converting …", "9f7e470084dd");
            info.Text=GgufModels.Configuration(edition.Id)+"\n"+edition.Repository+" · "+edition.Size+" · "+
                (edition.Embedding?(I18n.Get("Ctrl+K → By Meaning. Selected by search language.", "37d301b014b7") + " ")+(edition.Id==GgufModels.BilgeEmbedding?TextModels.BilgeNotice:""):
                edition.LocalConversion?(I18n.Get("Turkish · abliterated · 18.07 GB Download → 5.53 GB locally ·", "0cb0d8813d83") + " ")+TextModels.BilgeNotice:
                edition.Turkish?(I18n.Get("The Turkish model.", "932277fef568") + " ")+TextModels.BilgeNotice:
                edition.Id.StartsWith("sauerkraut-",StringComparison.Ordinal)?$"Hermes ClimateStorm · {edition.Bytes/1e9:N2} GB · One variant is sufficient per model. i1 uses weighted quantization.":
                edition.Modified?I18n.Get("Changed community model. Answers can be unreliable.", "2abad1d24270"):
                edition.Bytes>8L*1024*1024*1024?I18n.Get("High storage requirement. Can occupy additional memory.", "89d34e12837b"):I18n.Get("Local text model.", "77d8ac5c8de0"));
            return;
        }
        info.Text=row?.Id is LocalAiBridge.Phi or LocalAiBridge.Aion or LocalAiBridge.Mini?
            I18n.Get("Check local questions and shortcuts · Model, select use, then edit text. The first answer may take some time.", "afd949632007") :
            windows?I18n.Get("Windows decides on the system model. For the separate helper above, select “Phi Silica · RTX”.", "fdbe068cd82d") :
            row?.Id==TextModels.Phi3?I18n.Get("Local supplementary package for summaries.", "bbd643b01345") :
            I18n.Get("Jarvis chooses the model to match the task, and the change requires a connection and sharing.", "0372f78a6f3d");
    }

    void SelectModel()
    {
        if(Selected is not {Available:true} model || models.Any(m=>m.Id==model.Id && m.Embedding) || !LocalSessionGuard.SettingsAvailable || LocalUsers.Locked)return;
        try
        {
            AiPreferences.RequireLocal();
            (AiPreferences.Load() with { TextModel=model.Id }).Save();
            RefreshRows(model.Id);status.Text=model.Label+(" " + I18n.Get("is used for new text requests.", "00ac3eb1081f"));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException)
        {status.Text=I18n.Get("The selection could not be saved.", "1b8e571350d3");}
    }

    async Task Run(Func<CancellationToken,Task> action)
    {
        if(current!=null || !LocalSessionGuard.SettingsAvailable)return;
        using var cts=current=new CancellationTokenSource();
        try
        {
            UpdateButtons();
            AiPreferences.RequireLocal();
            await action(cts.Token);
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Complete downloads can continue.", "6a774fe63186");}
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(!IsDisposed)status.Text=ex is FormatException or NotSupportedException ? ex.Message :
                I18n.Get("Process failed. Check disk space, tunnel and package. An incomplete model will not start.", "fc9cf0baacfc");
        }
        finally{current=null;if(!IsDisposed){bar.Value=0;UpdateButtons();}}
    }

    async Task Probe(CancellationToken token)
    {
        var id=Selected?.Id??"auto";
        status.Text=I18n.Get("Check Windows model, runtime and checksums …", "2930616737a7");
        var result=await TextModels.Discover(token);
        var embeddings=await GgufModels.DescribeSearch(token);
        var ocr=await Task.Run(()=>
        {
            try{return string.Join(", ",LocalVision.InstalledLanguages().Take(8));}
            catch(Exception e) when(e is not OutOfMemoryException){return "";}
        },token);
        if(IsDisposed || token.IsCancellationRequested)return;
        report=result;searchModels=embeddings;RefreshRows(id);
        status.Text=$"{result.Models.Count(m=>m.Available)} {I18n.Get("Select text models ·", "71d0ab07d529")} {embeddings.Count(m=>m.Available)} {I18n.Get("Search models ready ·", "3163a930e643")} {WindowsSilica.PermissionDescription(result.Permission)}{I18n.Get("The file checker does not measure a computing speed.", "eaabba6aed98")}";
        vision.Text="Windows-OCR · "+(ocr.Length>0?ocr:I18n.Get("No language recognized", "62c06eb671a5"))+("   " + I18n.Get("· Image description with Qwen3-VL · Windows VSR in video preview", "48b01f907a7f"));
    }

    async Task Install(CancellationToken token)
    {
        string? id=Selected?.Id;
        if(id is "aion" or "windows" or "phi-silica")
        {
            int code=await WindowsSummary.CheckForUser(this,token,msg=>{if(!IsDisposed)status.Text=msg;});
            if(IsDisposed)return;
            if(code!=0){status.Text=WindowsSilica.Describe(code);return;}
        }
        else
        {
            if(models.FirstOrDefault(m=>m.Id==id) is not { } model)return;
            if(route.SelectedItem is not RouteServiceChoice profile)throw new FormatException(I18n.Get("Select a protected tunnel for download.", "b84c8ccec670"));
            string notice=(model.Turkish || model.Id==GgufModels.BilgeEmbedding)?$"Independent Turkish model edition of {model.Publisher}. "+TextModels.BilgeNotice+"\n\n":"";
            if(AiPreferences.Load().UseUnsloth && !model.Embedding && model.Parts.Length==1)
                notice+=(I18n.Get("The tested model becomes available via an NTFS hardlink in Unsloth Desktop, both apps accessing the same file.", "61f4a1eb8781") + "\n\n");
            if(MessageBox.Show(this,notice+$"Download {model.Name} from {model.Repository} via {profile.Name}?\n\n{GgufModels.SetupDetails(model)}\n\n{GgufModels.Configuration(model.Id)}\nThe model runs locally. Your current model stays active until you select “Use”.",
                "Setting up the model",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            var progress=new Progress<ModelProgress>(p=>
            {
                if(IsDisposed || current?.Token!=token)return;
                bar.Value=(int)Math.Clamp(p.Bytes*1000/p.Total,0L,1000L);
                status.Text=p.Total<1048576?p.Phase:$"{p.Phase} · {p.Bytes/1048576:N0} von {p.Total/1048576:N0} MiB";
            });
            try{await engine.InstallConfirmedModel(model.Id,profile.Id,progress,token);}
            catch(ModelAccessRequired access)
            {
                token.ThrowIfCancellationRequested();
                if(IsDisposed || LocalSessionGuard.Covered || !LocalSessionGuard.SettingsAvailable)throw new OperationCanceledException();
                using var accessDialog=new ModelAccessDialog(access.Repository);
                WindowsImageOptions.ShowChild(this,accessDialog);
                if(accessDialog.DialogResult!=DialogResult.OK || LocalSessionGuard.Covered ||
                    !LocalSessionGuard.SettingsAvailable)throw new OperationCanceledException();
                try{await engine.InstallConfirmedModel(model.Id,profile.Id,progress,token,accessDialog.TakeToken());}
                catch(ModelAccessRequired){throw new FormatException(I18n.Get("Request denied. Sharing, checking read tokens and selected Hugging Face account.", "d29b32cfa323"));}
            }
        }
        if(!IsDisposed)await Probe(token);
    }
}
