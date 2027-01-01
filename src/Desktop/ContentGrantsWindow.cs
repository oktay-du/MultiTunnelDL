using MultiTunnelDL.Core;

internal sealed class ContentGrantsWindow : Form
{
    private readonly Engine engine;
    private readonly ContentView? file;
    private readonly ListView grants=new(){View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,
        HideSelection=false,MultiSelect=false,AccessibleName=I18n.Get("Single releases and files entered", "55c4b5b049d9"),
        BackColor=DesktopAppearance.Current.Surface,ForeColor=DesktopAppearance.Current.Text};
    private readonly Button run=MainWindow.Button(I18n.Get("Now, I'll do it", "119b406f6aee"));
    private readonly Button revoke=MainWindow.Button(I18n.Get("Revocation", "d1a9bdb8adc5"));
    private readonly Button reload=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
    private readonly Button approve=MainWindow.Button(I18n.Get("Once allowing …", "e17804a50f4b"),true);
    private readonly Label status=MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);
    private readonly CancellationTokenSource close=new();
    private bool busy;
    private ContentGrant? Current=>grants.SelectedItems.Count==1?grants.SelectedItems[0].Tag as ContentGrant:null;

    internal ContentGrantsWindow(Engine engine,ContentView? file=null)
    {
        this.engine=engine;
        this.file=file;
        ServicesWindow.Style(this,I18n.Get("MultiTunnelDL · Manage releases", "5ffff8da2e8b"),new Size(965,530));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new(710,440);
        var panel=new TableLayoutPanel{ColumnCount=1,RowCount=5,Dock=DockStyle.Fill,Padding=new(14)};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<5;i++)panel.RowStyles.Add(i==2?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        var help=MainWindow.MakeLabel(file==null?
            I18n.Get("Here are the releases added via \"All Networks\". Revocations only remove the entries created by this release. Data already transferred cannot be retrieved.", "16f19ad23eb2"):
            $"„{file.Name}“ · {file.Identity.Files.Length} {I18n.Get("Files. One permission is 15 minutes for an appeal", "27bbea4d8531")}{(LocalUsers.PasswordProfile?(" " + I18n.Get("Inside the desktop", "21f40fef5136")):(" " + I18n.Get("via desktop, CLI or AI", "a5f73e6220e4")))}{I18n.Get("After execution, the entry shall remain valid until revocation.", "296b2999a7ae")}",
            DesktopAppearance.Current.Text);
        status.UseMnemonic=help.UseMnemonic=false;
        status.AutoSize=help.AutoSize=true;
        panel.SizeChanged+=(_,_)=>help.MaximumSize=status.MaximumSize=new Size(Math.Max(500,panel.ClientSize.Width-45),0);
        panel.Controls.Add(help,0,0);
        var bar=MainWindow.Toolbar();
        bar.WrapContents=true;
        var targets=new ComboBox{Width=190,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Release target", "72ea48ac39c7"),DisplayMember=nameof(ContentSlot.Name)};
        var carry=new CheckBox{Text=LocalUsers.PasswordProfile?I18n.Get("Also after restart", "4633d634f86d"):I18n.Get("Also after restart and for local API", "bfe494b14483"),AutoSize=true};
        if(file is {Protection:"local"})
        {
            targets.Items.AddRange(file.Slots.Where(x=>x.Action=="share").ToArray());
            targets.SelectedIndexChanged+=(_,_)=>{
                carry.Checked=false;
                carry.Enabled=targets.SelectedItem is ContentSlot{Id:"ed2k" or "gnutella"};
            };
            if(targets.Items.Count>0)targets.SelectedIndex=0;
            bar.Controls.AddRange([targets,carry,approve]);
        }
        approve.Enabled=targets.SelectedIndex>=0;
        panel.Controls.Add(bar,0,1);
        foreach(var (caption,width) in new[]{(I18n.Get("Destination", "f487ce396018"),106),(I18n.Get("Contract", "60c8820ffaf3"),126),(I18n.Get("Files", "09cce161bf4c"),65),(I18n.Get("Condition", "630d1a734a83"),167),(I18n.Get("Valid until", "ad350696ac38"),120),(I18n.Get("ID", "f1f479e20fad"),300)})
            grants.Columns.Add(caption,width);
        panel.Controls.Add(grants,0,2);
        panel.Controls.Add(status,0,3);
        var bottom=MainWindow.Toolbar();
        bottom.WrapContents=true;
        var done=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        done.DialogResult=DialogResult.Cancel;
        CancelButton=done;
        bottom.Controls.AddRange([reload,run,revoke,done]);
        panel.Controls.Add(bottom,0,4);
        Controls.Add(panel);
        approve.Click+=(_,_)=>{
            if(file==null||targets.SelectedItem is not ContentSlot slot)return;
            string effect=slot.Id=="opennap"?I18n.Get("OpenNap offers the files immediately after execution.", "4671e581265e"):
                I18n.Get("The files are entered into the share list when executed and an ongoing service can offer or stop them.", "c0d830d8a66c");
            string details=string.Join("\n",file.Identity.Files.Take(8).Select(f=>f.Name));
            if(file.Identity.Files.Length>8)details+=$"\n... and {file.Identity.Files.Length-8} {I18n.Get("other from this order.", "2d1c03a3140a")}";
            if(!Confirm($"{slot.Name} · {file.Name}\n{details}\n\n{effect}\n"+
                (carry.Checked?I18n.Get("The consent remains stored until the expiration over a restart.", "5547b5b0a009"):I18n.Get("The consent is valid only at this meeting.", "af460e3490c8"))+
                ("\n\n" + I18n.Get("Only with the right of transfer confirm. This order once allow?", "a59bf046622a"))))return;
            try
            {
                var grant=ReleasePrompt.TryNow(this,revision=>engine.ApproveContentTarget(file.JobId,file.Identity.Key,slot.Id,carry.Checked,revision));
                carry.Checked=false;
                RefreshList(grant.Id);
                status.Text=I18n.Get("Once allowed. No file offered yet.", "61542f694114");
            }
            catch(Exception ex){status.Text=I18n.Display(ex.Message);}
        };
        reload.Click+=(_,_)=>RefreshList(Current?.Id);
        revoke.Click+=(_,_)=>{
            if(Current is not {} grant||!Confirm($"{I18n.Get("Release for", "864299c064b6")} {grant.Target} mit {grant.Files} {I18n.Get("File(s) revoked? The files remain.", "5410226e6d43")}"))return;
            try
            {
                int count=engine.RevokeContentGrant(grant.Id);
                RefreshList();
                status.Text=count==0?I18n.Get("There is no longer any active release.", "2324c0771542"):I18n.Get("Withdrawal completed. Other releases remain in place.", "4b143d71ede1");
            }
            catch(Exception ex){status.Text=I18n.Display(ex.Message);}
        };
        run.Click+=async (_,_)=>{
            if(Current is not {Phase:"approved"} grant || busy || !Confirm($"{grant.Target} · {grant.Files} {I18n.Get("Release file(s) after re-checking?", "905d27508268")}"))return;
            busy=true;
            Render();
            status.Text=I18n.Get("Files are read again …", "9df3d2bc4b45");
            try
            {
                var result=await engine.RunContentGrant(grant.Id,close.Token);
                if(!IsDisposed)status.Text=result.Detail;
            }
            catch(Exception ex){if(!IsDisposed)status.Text=I18n.Display(ex.Message);}
            finally{busy=false;if(!IsDisposed)RefreshList(grant.Id);}
        };
        grants.SelectedIndexChanged+=(_,_)=>Render();
        FormClosing+=(_,_)=>close.Cancel();
        FormClosed+=(_,_)=>close.Dispose();
        RefreshList();
    }

    private bool Confirm(string text)=>MessageBox.Show(this,text,"Confirming the release of the product",MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;

    private void RefreshList(string? selected=null)
    {
        grants.Items.Clear();
        foreach(var grant in engine.ContentGrants(file?.JobId))
        {
            var phase=grant.Phase switch {
                "approved"=>grant.Handoff?I18n.Get("Allowed · Transferable", "97fc6c3f88a9"):I18n.Get("Allowed · Session", "dc81acb2108b"),
                "checking"=>I18n.Get("Test runs", "5daf14ea9873"),"listed"=>I18n.Get("Registered", "bbe341a89c34"),"offered"=>I18n.Get("Offered", "e8c763d0f9f6"),_=>grant.Phase };
            var item=new ListViewItem([grant.Target,grant.JobId,grant.Files.ToString(),phase,
                grant.Expires?.LocalDateTime.ToString("HH:mm:ss")??I18n.Get("Revocation", "1deba7687df7"),grant.Id]){Tag=grant};
            grants.Items.Add(item);
            if(grant.Id==selected)item.Selected=true;
        }
        if(grants.Items.Count==0)status.Text=I18n.Get("You manage previous and manually created network shares in the respective service.", "076b59fb7b26");
        Render();
    }

    private void Render()
    {
        run.Enabled=!busy && Current is {Phase:"approved"};
        revoke.Enabled=Current!=null;
        reload.Enabled=!busy;
    }
}
