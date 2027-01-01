using MultiTunnelDL.Core;

internal sealed record PrivateFolderTransferChoice(string LocalDirectory,string TargetName,long MaximumBytes,bool VerifyUpload);

internal static class PrivateFolderTransferDialog
{
    internal static PrivateFolderTransferChoice? Choose(Form owner,string protocol,bool upload,string remoteFolder,string remoteName,
        string initialDirectory,decimal maximum)
    {
        using var folder=new FolderBrowserDialog{Description=upload?I18n.Get("Selecting source folders", "08fa5e508d7b"):I18n.Get("Selecting higher-level receiving folders", "4821bcc3bcef"),
            SelectedPath=Directory.Exists(initialDirectory)?initialDirectory:""};
        if(folder.ShowDialog(owner)!=DialogResult.OK)return null;
        string local=folder.SelectedPath;
        string initial=upload?Path.GetFileName(Path.TrimEndingDirectorySeparator(local)):remoteName;
        using var form=new Form();ServicesWindow.Style(form,protocol+(upload?I18n.Get("-Send folders", "26e18ec48785"):I18n.Get("-Receive folders", "7b9510ecee50")),new Size(760,290));
        var name=new TextBox{Dock=DockStyle.Fill,Text=string.IsNullOrWhiteSpace(initial)?protocol:initial,AccessibleName=I18n.Get("New package folder", "40597eea95a0")};
        var limit=new NumericUpDown{Minimum=1,Maximum=1048576,Value=maximum,Width=120,AccessibleName=I18n.Get("Size limitation in MiB", "fb518e3be6c5")};
        var verify=new CheckBox{Text=I18n.Get("Check back files uploaded from server with SHA-256", "dfa33238b33a"),Checked=true,AutoSize=true,Visible=upload};
        var next=MainWindow.Button(I18n.Get("Check the folder …", "516f919ec295"),true);next.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=6,Padding=new Padding(10),AutoScroll=true};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Row(int index,string title,Control control)
        {grid.Controls.Add(new Label{Text=title,AutoSize=true,Anchor=AnchorStyles.Left},0,index);grid.Controls.Add(control,1,index);}
        Row(0,upload?I18n.Get("Source", "0378894a522e"):I18n.Get("Receiving folders", "9840d0dec9d2"),new Label{Text=local,AutoSize=true,UseMnemonic=false});
        Row(1,protocol+I18n.Get("- Folder", "381431809160"),new Label{Text=remoteFolder,AutoSize=true,UseMnemonic=false});
        Row(2,I18n.Get("New folder name", "cb417a4ee073"),name);Row(3,I18n.Get("Maximum MiB", "7b7bccf55b5f"),limit);Row(4,I18n.Get("File verification", "e28eaa62ed18"),verify);
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};bar.Controls.AddRange([next,cancel]);Row(5,"",bar);
        form.Controls.Add(grid);form.AcceptButton=next;form.CancelButton=cancel;
        return form.ShowDialog(owner)==DialogResult.OK?new(local,LocalSendProtocol.FileName(name.Text),(long)limit.Value*1048576,verify.Checked):null;
    }

    internal static bool Confirm(Form owner,string protocol,string profile,bool upload,string localTarget,string remotePath,long totalBytes,
        bool verifyUpload,IEnumerable<(string Name,bool Directory,long Bytes,string Version)> entries,string? notice=null,string? actionLabel=null,
        DateTimeOffset? deadline=null)
    {
        if(owner.IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return false;
        var rows=entries.ToArray();
        using var form=new Form();ServicesWindow.Style(form,protocol+I18n.Get("-Confirm folder transfer", "92fedc654c26"),new Size(900,530));
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(10)};
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        string description=(upload?I18n.Get("Source", "0378894a522e"):I18n.Get("Destination", "f487ce396018"))+": "+localTarget+"\r\n"+protocol+": "+remotePath+" · "+profile+
            "\r\n"+rows.Count(row=>!row.Directory)+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+totalBytes.ToString("N0")+" Bytes";
        if(!string.IsNullOrEmpty(notice))description+="\r\n"+notice;
        if(upload&&verifyUpload)description+=("\r\n" + I18n.Get("All uploaded files are read back and checked again.", "cb866cfc59d6"));
        var heading=new Label{Text=description,AutoSize=true,UseMnemonic=false};panel.Controls.Add(heading,0,0);
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=(I18n.Get("Tested", "a7c94d438b9a") + " ")+protocol+"-Ordnerdateien"};
        list.Columns.Add(I18n.Get("Relative path", "f5883704897b"),430);list.Columns.Add(I18n.Get("Type", "1b024183cb33"),90);list.Columns.Add("Bytes",120);list.Columns.Add(I18n.Get("Version/Change", "2ea323803777"),150);
        foreach(var row in rows)list.Items.Add(new ListViewItem([row.Name==""?I18n.Get("(Package folder)", "6529fdd32201"):row.Name,row.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),
            row.Directory?"":row.Bytes.ToString("N0"),row.Version]));
        panel.Controls.Add(list,0,1);
        var go=MainWindow.Button(actionLabel??(upload?I18n.Get("Send folders", "f14420393816"):I18n.Get("Download folders", "d61f31f73a62")),true);go.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};bar.Controls.AddRange([go,cancel]);panel.Controls.Add(bar,0,2);
        form.Controls.Add(panel);form.CancelButton=cancel;
        using var timer=new System.Windows.Forms.Timer{Interval=250};
        if(deadline is {} until)
        {
            void Tick()
            {
                double remaining=(until-DateTimeOffset.UtcNow).TotalSeconds;
                heading.Text=description+("\r\n" + I18n.Get("Time remaining:", "5fbad2c3c587") + " ")+Math.Max(0,(int)Math.Ceiling(remaining))+" s";
                if(remaining<=0){go.Enabled=false;form.DialogResult=DialogResult.Cancel;form.Close();}
            }
            timer.Tick+=(_,_)=>Tick();form.Shown+=(_,_)=>{Tick();if(go.Enabled)timer.Start();};
        }
        return form.ShowDialog(owner)==DialogResult.OK;
    }
    internal static bool ConfirmOffer(Form owner,string protocol,string directory,PrivateShareOffer offer)
    {
        if(offer.FolderFiles==null)return false;
        return Confirm(owner,protocol,I18n.Get("Own release", "dfcb04f7ddaf"),false,Path.Combine(directory,offer.File.Replace('/',Path.DirectorySeparatorChar)),
            offer.File,offer.Bytes,false,offer.FolderFiles.Select(item=>(item.Name,item.Directory,item.Bytes,item.Sha256??"")),
            I18n.Get("The confirmed folder is transferred together into the download history.", "8f3e47cec9c3"),I18n.Get("Accept folders", "69fc607b260e"),offer.Deadline);
    }

    internal static void Receipt(Form owner,string protocol,string state,string? target,string? issue,string? staging,
        IEnumerable<LocalSendFileResult> files)
    {
        using var detail=new Form();ServicesWindow.Style(detail,protocol+I18n.Get("-Proof", "370472e45411"),new Size(900,450));
        var content=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,
            AccessibleName=protocol+"-Dateibeleg",Text=state+"\r\n"+target+"\r\n"+issue+
            (staging!=null?("\r\n" + I18n.Get("Intermediate folders:", "7cf33c61c2ec") + " ")+staging:"")+"\r\n"+
            string.Join("\r\n",files.Select(file=>file.Name+" · "+file.SentBytes.ToString("N0")+"/"+file.Bytes.ToString("N0")+
                " Bytes · "+file.State+(file.Sha256!=null?" · SHA-256 "+file.Sha256:"")))};
        detail.Controls.Add(content);detail.ShowDialog(owner);
    }
}
