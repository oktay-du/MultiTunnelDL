using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private Control UpdateSettings()
    {
        var panel=new TableLayoutPanel{ColumnCount=1,AutoSize=true,Padding=new Padding(12,4,12,18)};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        Label Line(string text,Color color,int gap=6){
            var label=MakeLabel(text,color);
            label.AutoSize=false;label.Dock=DockStyle.Top;label.Margin=new Padding(4,gap,4,5);label.UseMnemonic=false;
            void Measure()=>label.Height=12+TextRenderer.MeasureText(label.Text,label.Font,
                new Size(Math.Max(160,panel.ClientSize.Width-64),int.MaxValue),TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
            label.TextChanged+=(_,_)=>Measure();label.FontChanged+=(_,_)=>Measure();
            panel.SizeChanged+=(_,_)=>Measure();panel.Controls.Add(label);Measure();return label;
        }
        var current=AppUpdate.Status();
        Line("MultiTunnelDL  ·  "+DesktopPlatform.Label,Accent).Font=new Font("Segoe UI",15,FontStyle.Bold);
        Line((I18n.Get("Installed", "ec9a9b00098e") + "   ")+current.Installed,TextColor);
        if (DesktopPlatform.Wine)
        {
            Line(I18n.Get("To update on Linux, extract the new Linux package into a separate folder. Your profile stays in your user directory.", "4690718b9894"),TextColor,14);
            return panel;
        }
        Line((I18n.Get("Source", "0378894a522e") + "   ")+I18n.Display(current.Source),Muted);
        Line(I18n.Get("Check for stable releases on demand. Your settings and personal files are kept.", "99d06ab46896"),Muted,14);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Margin=new Padding(0,15,0,6)};
        var check=Button(I18n.Get("Check for updates", "a171d662d1c6"),true);
        var install=Button(I18n.Get("Install update", "d9b4137f33d3"));
        var cancel=Button(I18n.Get("Cancel", "f7ff1178af20"));
        check.Name="updateCheck";install.Name="updateInstall";
        install.Enabled=false;cancel.Visible=false;
        actions.Controls.AddRange([check,install,cancel]);panel.Controls.Add(actions);
        var progress=new ProgressBar{Dock=DockStyle.Top,Height=5,Visible=false,Style=ProgressBarStyle.Marquee};
        panel.Controls.Add(progress);
        var status=Line(I18n.Display(current.Message),TextColor);
        DesktopAccess.Status(status,"updateStatus","Update");
        var explanation=Line(I18n.Get("MultiTunnelDL verifies the file size, checksum and signature before starting the updater.", "200369669eb2"),Muted);
        UpdateResult? offer=null;
        CancellationTokenSource? pending=null;
        panel.Disposed+=(_,_)=>pending?.Cancel();
        panel.VisibleChanged+=(_,_)=>{if(!panel.Visible)pending?.Cancel();};
        async Task Run(bool apply){
            if(pending!=null || !LocalSessionGuard.SettingsAvailable)return;
            var selected=apply?offer:null;
            if(apply && selected==null)return;
            using var cts=new CancellationTokenSource();
            offer=null;
            pending=cts;
            check.Enabled=install.Enabled=false;
            cancel.Visible=progress.Visible=true;
            status.Text=apply?I18n.Get("Checking the release, download and signature …", "7380fd4c842e"):I18n.Get("Search for updates …", "cbc51449e956");
            try{
                var result=await Task.Run(()=>AppUpdate.Run(cts.Token,selected?.Target,selected?.review_id,apply));
                if(panel.IsDisposed)return;
                offer=result.State=="available"?result:null;
                status.ForeColor=result.State is "verification_error" or "launch_failed"?DesktopAppearance.Current.Error:TextColor;
                status.Text=I18n.Display(result.Message);
                explanation.Text=offer==null?I18n.Get("You can check again at any time.", "bfef6630d5f3"):
                    $"{I18n.Get("With “Install Update” you confirm the download of", "f1d5e0ec22d1")} {result.Target} ({result.Size/1048576.0:N1} {I18n.Get("MiB. Save open changes. After the updater is launched, MultiTunnelDL closes.", "bbb9f89b0de9")}";
                if(result.State=="handoff"){Close();return;}
            }catch(Exception e) when(e is not OutOfMemoryException){
                if(!panel.IsDisposed)status.Text=I18n.Get("Examination failed. Please try again.", "db41e405796a");
            }finally{
                pending=null;
                if(!panel.IsDisposed){
                    cancel.Visible=progress.Visible=false;
                    check.Enabled=true;install.Enabled=offer!=null;
                }
            }
        }
        check.Click+=async(_,_)=>await Run(false);
        install.Click+=async(_,_)=>await Run(true);
        cancel.Click+=(_,_)=>pending?.Cancel();
        return panel;
    }
    private Control InterfaceSettings()
    {
        var panel=new FlowLayoutPanel{AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Padding=new Padding(14)};
        AddHeading(panel,I18n.Get("CLI and MCP", "c7331530c1d2"));
        panel.Controls.Add(MakeLabel(I18n.Get("Search commands or check a permission.", "82368de8c7e2"),Muted));
        var query=new TextBox{Width=300,PlaceholderText=I18n.Get("Search for a command", "0eecceccbd2e"),AccessibleName=I18n.Get("Search for a command", "0eecceccbd2e")};
        var list=new ListBox{Height=205,Width=380,HorizontalScrollbar=true,AccessibleName=I18n.Get("CLI Examples", "645a8c32408e")};
        var examples=System.Text.Json.JsonSerializer.SerializeToElement(Commands.Schema,Storage.Json)
            .EnumerateObject().Where(x=>x.Value.ValueKind==System.Text.Json.JsonValueKind.Array)
            .SelectMany(x=>x.Value.EnumerateArray()).Where(x=>x.ValueKind==System.Text.Json.JsonValueKind.Object && x.TryGetProperty("usage",out _))
            .Select(x=>x.GetProperty("usage").GetString()??"").Order().ToList();
        void Filter(){
            list.BeginUpdate();list.Items.Clear();
            foreach(var usage in examples.Where(s=>s.Contains(query.Text,StringComparison.OrdinalIgnoreCase)))list.Items.Add(usage);
            list.EndUpdate();
        }
        query.TextChanged+=(_,_)=>Filter();Filter();
        var detail=MakeLabel("multitunneldl-cli.exe capabilities",TextColor);detail.MaximumSize=new Size(380,0);
        list.SelectedIndexChanged+=(_,_)=>detail.Text="multitunneldl-cli.exe "+list.SelectedItem;
        var permissions=Button(I18n.Get("Permissions", "036b749f6118"));
        permissions.Click+=(_,_)=>SettingsSection(I18n.Get("Permissions", "036b749f6118"));
        panel.Controls.AddRange([query,list,detail,MakeLabel(I18n.Get("MCP on standard input and output", "6c7747f62ca6"),Muted),
            MakeLabel("multitunneldl-cli.exe mcp",TextColor),permissions]);
        return panel;
    }
}
