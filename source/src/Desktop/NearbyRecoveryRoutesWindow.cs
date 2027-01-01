using MultiTunnelDL.Core;
using System.Net;
using System.Net.Sockets;

internal sealed class NearbyRecoveryRoutesWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record RouteChoice(NearbyRecoveryPath Path)
    {public override string ToString()=>Path.Adapter+" → "+Path.Peer+" · Port "+Path.Port;}
    private readonly ListBox routes=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Tested replacement paths in their order", "158f99eb8574")};
    private NearbyRecoveryRoutesWindow(Engine engine,NearbyRecoveryPath[] initial,bool ipv6,int defaultPort,int maximum)
    {
        ServicesWindow.Style(this,I18n.Get("Replacement paths for file continuation", "b39e168af9d7"),new Size(760,410));
        MinimumSize=new Size(600,310);FormBorderStyle=FormBorderStyle.Sizable;
        var adapter=new ComboBox{Width=320,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Local area network adapter", "01eca2480f5f")};
        var peer=new TextBox{Width=190,PlaceholderText="Gegenstellen-IP",AccessibleName=I18n.Get("IP of the counterpart", "a1d573527dbc")};
        var port=new NumericUpDown{Width=90,Minimum=1,Maximum=65535,Value=Math.Clamp(defaultPort,1,65535),AccessibleName=I18n.Get("TCP port of the replacement connection", "ad21feb91f45")};
        var message=new Label{AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Replacement route message", "36b6d9dce7e3")};
        var add=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));var direct=MainWindow.Button(I18n.Get("Active Wi-Fi Direct connection …", "0e1da3106e90"));
        var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));var up=MainWindow.Button(I18n.Get("Up", "ed16527abbf5"));var down=MainWindow.Button(I18n.Get("Downwards", "54245735eed0"));
        var accept=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);accept.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        top.Controls.AddRange([adapter,peer,port,add,direct,message]);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        bottom.Controls.AddRange([remove,up,down,accept,cancel]);Controls.AddRange([routes,bottom,top]);
        AcceptButton=accept;CancelButton=cancel;
        foreach(var item in Engine.DeviceLinkAdapters())
            if(ipv6 || IPAddress.TryParse(item.Address,out var address) && address.AddressFamily==AddressFamily.InterNetwork)
                adapter.Items.Add(new AdapterChoice(item));
        if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        foreach(var item in initial.Take(maximum))routes.Items.Add(new RouteChoice(item));
        void Add(NearbyRecoveryPath path)
        {
            if(routes.Items.Count>=maximum){message.Text=$"{I18n.Get("Up to", "d41d167760c8")} {maximum} {I18n.Get("Alternative routes are possible.", "6ff9f40b4aed")}";return;}
            if(routes.Items.Cast<RouteChoice>().Any(item=>item.Path==path)){message.Text=I18n.Get("This substitute path has already been selected.", "6bc8a95da17d");return;}
            routes.Items.Add(new RouteChoice(path));routes.SelectedIndex=routes.Items.Count-1;message.Text="";
        }
        add.Click+=(_,_)=>{
            if(adapter.SelectedItem is not AdapterChoice choice || !IPAddress.TryParse(peer.Text.Trim(),out var address) ||
                !IPAddress.TryParse(choice.Adapter.Address,out var local) || address.AddressFamily!=local.AddressFamily)
            {message.Text=I18n.Get("Specify the adapter and IP address of the same IP version.", "6fbd95569c13");return;}
            Add(new(choice.Adapter.Address,address.ToString(),(int)port.Value,choice.Adapter.Id));
        };
        direct.Click+=(_,_)=>{
            var current=engine.WindowsDirectCurrent();
            if(current.State!="connected" || current.Endpoints is not {Length:>0})
            {message.Text=I18n.Get("No active Wi-Fi Direct connection available.", "5b7d0af85902");return;}
            foreach(var endpoint in current.Endpoints)
                if(adapter.Items.Cast<AdapterChoice>().Any(item=>item.Adapter.Id==endpoint.AdapterId && item.Adapter.Address==endpoint.Adapter))
                    Add(new(endpoint.Adapter,endpoint.Peer,(int)port.Value,endpoint.AdapterId));
        };
        remove.Click+=(_,_)=>{if(routes.SelectedIndex>=0)routes.Items.RemoveAt(routes.SelectedIndex);};
        void Move(int delta)
        {
            int index=routes.SelectedIndex,next=index+delta;
            if(index<0 || next<0 || next>=routes.Items.Count)return;
            var item=routes.Items[index];routes.Items.RemoveAt(index);routes.Items.Insert(next,item);routes.SelectedIndex=next;
        }
        up.Click+=(_,_)=>Move(-1);down.Click+=(_,_)=>Move(1);
    }
    internal static NearbyRecoveryPath[]? Edit(IWin32Window owner,Engine engine,NearbyRecoveryPath[] initial,bool ipv6,int defaultPort,int maximum=3)
    {
        using var dialog=new NearbyRecoveryRoutesWindow(engine,initial,ipv6,defaultPort,maximum);
        return dialog.ShowDialog(owner)==DialogResult.OK?dialog.routes.Items.Cast<RouteChoice>().Select(item=>item.Path).ToArray():null;
    }
    internal static string Address(NearbyRecoveryPathView route)=>route.Transport+" · "+route.Adapter+" → "+route.Peer+" · Port "+route.Port;
    internal static string Describe(NearbyRecoveryPathView[]? routes)=>routes is {Length:>0}?
        ("\n\n" + I18n.Get("Released replacement routes:", "051b507e1f87") + "\n")+string.Join("\n",routes.Select(Address)):"";
}
