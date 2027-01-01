using MultiTunnelDL.Core;

internal sealed class MiracastDiagnosticsWindow:Form
{
    private readonly Label summary=new(){Dock=DockStyle.Top,Height=105,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Windows Miracast and Wi-Fi status", "1425ee642166")};
    private readonly ListView rows=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Wi-Fi drivers and radio capability", "b1a5e51d5bb6")};
    private readonly Button refresh=MainWindow.Button(I18n.Get("Update status", "c761bfb1ec27"),true);
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;
    internal MiracastDiagnosticsWindow()
    {
        ServicesWindow.Style(this,I18n.Get("Miracast · Radio and Driver Status", "1bc1b9d093b4"),new Size(1000,520));MinimumSize=new Size(660,400);
        rows.Columns.Add("Adapter",260);rows.Columns.Add(I18n.Get("Connection", "036781f17340"),145);rows.Columns.Add("Funk (Software / Hardware)",220);
        rows.Columns.Add(I18n.Get("WLAN standards", "c2723abd27af"),210);rows.Columns.Add(I18n.Get("Driver status", "4b59433db12a"),125);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8)};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([refresh,close]);Controls.AddRange([rows,summary,actions]);CancelButton=close;
        refresh.Click+=async(_,_)=>await LoadStatus();
        Shown+=async(_,_)=>await LoadStatus();
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
    }
    private static string Radio(string value)=>value switch{"on"=>I18n.Get("On", "b9a637bc1f1f"),"off"=>I18n.Get("Off", "f0ce94502ed9"),"mixed"=>I18n.Get("Partially a", "b139581c35b6"),_=>"Unknown"};
    private async Task LoadStatus()
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;refresh.Enabled=false;summary.Text=I18n.Get("Windows radio status is read …", "a8cd853d9a81");
        try
        {
            var result=await Task.Run(Engine.MiracastReadiness,lifetime.Token);
            if(IsDisposed)return;
            string wifi=result.WifiSupport switch{"supported"=>I18n.Get("Windows announces Miracast support", "719b988151cf"),"not-optimized"=>I18n.Get("Windows announces limited Miracast support", "bac315635c13"),
                "unsupported"=>I18n.Get("Windows reports lack of Miracast support", "9f5060b73bb3"),"undetermined"=>I18n.Get("Windows has not yet been able to determine Miracast capability", "745a60801798"),
                _=>I18n.Get("Windows does not currently provide Miracast status", "869c5c6dc6a4")};
            string listening=result.Listening switch{"not-listening"=>I18n.Get("No Windows receiver active", "fd7d5e507337"),"listening"=>I18n.Get("Windows receivers visible", "fe95b0092cce"),
                "connection-pending"=>I18n.Get("Windows is waiting for connection", "4b81358859b7"),"connected"=>I18n.Get("Windows receiver connected", "b8a6fd46352b"),"disabled-by-policy"=>I18n.Get("Deactivated by Directive", "394685f47b8b"),
                "temporarily-disabled"=>I18n.Get("Temporarily deactivated", "cf163f44f276"),_=>I18n.Get("Receipt status unknown", "3f3a27daf4ad")};
            summary.Text=wifi+" · "+listening+(result.MiracastError==0?"":$" · 0x{result.MiracastError:X8}")+Environment.NewLine+
                (I18n.Get("Active Wi-Fi Direct interfaces:", "36d5a9ef63e2") + " ")+result.DirectInterfaces.Length+(" " + I18n.Get("· Wi-Fi drivers:", "9bc34557ab68") + " ")+result.Cards.Length+
                (result.WlanError==0?"":(" " + I18n.Get("· WLAN status", "8bfadf95fe53") + " ")+result.WlanError)+Environment.NewLine+
                I18n.Get("Group role and coupling can be selected in the Wi-Fi Direct dialog.", "6fe238ab482c")+(result.Issue==null?"":" "+result.Issue);
            rows.BeginUpdate();rows.Items.Clear();
            foreach(var card in result.Cards)
                rows.Items.Add(new ListViewItem([card.Name,card.State,Radio(card.SoftwareRadio)+" / "+Radio(card.HardwareRadio),
                    string.Join(", ",card.Phy),card.CapabilityError==0&&card.RadioError==0?card.InterfaceType:
                        "Code "+card.CapabilityError+" / "+card.RadioError]));
            foreach(var adapter in result.DirectInterfaces)
                rows.Items.Add(new ListViewItem([adapter.Name,"Direktadapter",adapter.Address,"",adapter.Type]));
            rows.EndUpdate();
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)summary.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)refresh.Enabled=true;}
    }
}
