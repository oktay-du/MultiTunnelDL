using MultiTunnelDL.Core;

internal static class WindowsDeviceList
{
    internal static ListView Create(string name,bool wifi=false)
    {
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=name};
        list.Columns.Add(I18n.Get("Device", "b32db78620d9"),220);list.Columns.Add(I18n.Get("Connection", "036781f17340"),145);list.Columns.Add(I18n.Get("Condition", "630d1a734a83"),125);
        if(wifi)list.Columns.Add("Wi-Fi Display",200);
            list.Columns.Add("Signal",75);return list;
    }
    internal static void Fill(ListView list,WindowsNearbyDevice[] devices,bool wifi=false)
    {
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach(var device in devices)
            {
                var columns=new List<string>{device.Name,device.Protocols.Length==0?(wifi?"Wi-Fi Direct":"Windows"):string.Join(", ",device.Protocols),
                    device.Connected?I18n.Get("Related", "0338189c985e"):device.Present?device.Paired?I18n.Get("Coupled · visible", "db5d0c0effec"):I18n.Get("Visible", "e0c0bc8e5179"):device.Paired?I18n.Get("Coupled", "7a2daeb8ef2c"):I18n.Get("Currently inactive", "8040f1800bad")};
                if(wifi)columns.Add(device.Display is {} display?$"{display.Role} · {(display.Available?"bereit":"belegt")} · {display.Port}":"");
                columns.Add(device.Signal is int signal?signal+" dBm":"–");list.Items.Add(new ListViewItem(columns.ToArray()){Tag=device});
            }
        }
        finally{list.EndUpdate();}
    }
    internal static WindowsNearbyDevice? Selected(ListView list)=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as WindowsNearbyDevice:null;
    internal static async Task<string?> PickBluetooth(Engine engine,Form owner,CancellationToken token)
    {
        if(MessageBox.Show(owner,"Eight seconds to search for Bluetooth Classic devices?","Bluetooth",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return null;
        var devices=await engine.DiscoverWindowsDevices(new("bluetooth",Confirm:true),token);
        if(owner.IsDisposed || LocalSessionGuard.Covered || LocalUsers.Locked)return null;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Selecting Bluetooth Device", "c9b7af59c234"),new Size(745,435));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Bluetooth Classic devices", "8d7d94ec7001")};
        list.Columns.Add(I18n.Get("Device", "b32db78620d9"),265);list.Columns.Add(I18n.Get("Bluetooth address", "a77fb62442d9"),175);list.Columns.Add("Status",170);
        foreach(var device in devices.Where(item=>item.BluetoothAddress!=null))
            list.Items.Add(new ListViewItem([device.Name,device.BluetoothAddress!,device.Connected?I18n.Get("Related", "0338189c985e"):
                device.Paired?I18n.Get("Coupled", "7a2daeb8ef2c"):device.Present?I18n.Get("Visible", "e0c0bc8e5179"):I18n.Get("Saved", "5e2338e21142")]){Tag=device});
        var apply=MainWindow.Button(I18n.Get("Select", "0bf1eddb22bf"),true);apply.Dock=DockStyle.Bottom;apply.Enabled=false;apply.DialogResult=DialogResult.OK;
        list.SelectedIndexChanged+=(_,_)=>apply.Enabled=list.SelectedItems.Count==1;
        dialog.Controls.AddRange([list,apply]);dialog.AcceptButton=apply;
        return dialog.ShowDialog(owner)==DialogResult.OK?Selected(list)?.BluetoothAddress:null;
    }
}
