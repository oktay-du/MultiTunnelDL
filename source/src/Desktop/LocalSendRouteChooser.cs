using MultiTunnelDL.Core;
using System.Net;

internal sealed class LocalSendRouteChooser:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {
        public override string ToString()=>Adapter.Name+" · "+Adapter.Address;
    }
    private sealed record RouteChoice(LocalSendRoute Route)
    {
        public override string ToString()=>Route.Adapter+" · "+Route.Receiver+" · Port "+Route.Port;
    }
    private readonly ListBox routes=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Confirmed LocalSend replacement paths", "02f60ba060c7")};
    private WindowsDirectLease? lease;

    private LocalSendRouteChooser(Engine engine,LocalSendRoute[] initial,int defaultPort,bool receive,bool canRetain,string service="LocalSend")
    {
        ServicesWindow.Style(this,service+(" " + I18n.Get("· Connection routes", "d7eba11cd783")),new Size(810,420));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(600,340);
        var adapters=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=310,AccessibleName=I18n.Get("Local adapter", "f4ff1fed1e05")};
        var peer=new TextBox{Width=185,PlaceholderText=receive?I18n.Get("Transmitter IP", "ba6eeb8e91b8"):I18n.Get("Recipient IP", "f5dfe7534c72"),AccessibleName=I18n.Get("Private counterpart", "65dc46a3f683")};
        var port=new NumericUpDown{Minimum=1,Maximum=65535,Value=defaultPort,Width=80,AccessibleName=I18n.Get("Port of this connecting path", "34a80750c905")};
        var status=new Label{AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("LocalSend route message", "87a5faf6cc4e")};
        var add=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var up=MainWindow.Button(I18n.Get("Up", "ed16527abbf5"));var down=MainWindow.Button(I18n.Get("Downwards", "54245735eed0"));
        var direct=MainWindow.Button(I18n.Get("Take over active Wi-Fi Direct connection", "71e6aeaae280"));
        var newDirect=MainWindow.Button(I18n.Get("New direct connection …", "cdeb99ab0cbd"));newDirect.Visible=canRetain;
        var ok=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);ok.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        AcceptButton=ok;CancelButton=cancel;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        top.Controls.AddRange([adapters,peer,port,add,direct,newDirect,status]);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        bottom.Controls.AddRange([remove,up,down,ok,cancel]);
        Controls.AddRange([routes,bottom,top]);
        foreach(var link in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(link));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        foreach(var route in initial.Take(3))routes.Items.Add(new RouteChoice(route));
        void Add(LocalSendRoute value)
        {
            if(routes.Items.Count>=3){status.Text=I18n.Get("Up to three replacement paths are possible.", "7ce95974f2d5");return;}
            if(routes.Items.Cast<RouteChoice>().Any(item=>item.Route.Adapter==value.Adapter&&item.Route.Port==value.Port&&
                (receive||item.Route.Receiver==value.Receiver)))
            {status.Text=I18n.Get("That is the way forward.", "d58cf94159bc");return;}
            routes.Items.Add(new RouteChoice(value));routes.SelectedIndex=routes.Items.Count-1;status.Text="";
        }
        add.Click+=(_,_)=>{
            if(adapters.SelectedItem is not AdapterChoice link||!IPAddress.TryParse(peer.Text.Trim(),out var address)||
                IPAddress.Parse(link.Adapter.Address).AddressFamily!=address.AddressFamily)
            {status.Text=I18n.Get("Select adapter and counterpart with the same IP version.", "69d540bd7cb4");return;}
            Add(new(link.Adapter.Address,address.ToString(),(int)port.Value,link.Adapter.Id));
        };
        direct.Click+=(_,_)=>{
            try
            {
                var active=engine.WindowsDirectCurrent();
                if(active.State!="connected"||active.Endpoints==null||active.Endpoints.Length==0)
                {status.Text=I18n.Get("No connected Wi-Fi Direct counterpart.", "2f95af77a6ff");return;}
                foreach(var endpoint in active.Endpoints)
                    if(adapters.Items.Cast<AdapterChoice>().Any(choice=>choice.Adapter.Id==endpoint.AdapterId&&
                        choice.Adapter.Address==endpoint.Adapter))
                        Add(new(endpoint.Adapter,endpoint.Peer,(int)port.Value,endpoint.AdapterId));
            }
            catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        };
        newDirect.Click+=(_,_)=>{
            if(routes.Items.Count>=3){status.Text=I18n.Get("First, remove a replacement path.", "05a772580463");return;}
            try
            {
                if(engine.WindowsDirectCurrent().State is "connected" or "connecting" or "pairing" or "awaiting-address" or "awaiting-pair-confirmation" or "listening")
                {status.Text=I18n.Get("A direct connection is already active, either take over or disconnect first.", "324e2e9b76f2");return;}
                var created=WifiDirectWindow.ConnectForTransfer(this,engine);
                if(created==null)return;
                lease?.Dispose();lease=created;
                foreach(var endpoint in created.Endpoints.Take(3-routes.Items.Count))
                    Add(new(endpoint.Adapter,endpoint.Peer,(int)port.Value,endpoint.AdapterId));
                adapters.Items.Clear();foreach(var link in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(link));
                if(adapters.Items.Count>0)adapters.SelectedIndex=0;
            }
            catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        };
        remove.Click+=(_,_)=>{if(routes.SelectedIndex>=0)routes.Items.RemoveAt(routes.SelectedIndex);};
        void Move(int delta)
        {
            int selected=routes.SelectedIndex,target=selected+delta;
            if(selected<0||target<0||target>=routes.Items.Count)return;
            var item=routes.Items[selected];routes.Items.RemoveAt(selected);routes.Items.Insert(target,item);routes.SelectedIndex=target;
        }
        up.Click+=(_,_)=>Move(-1);down.Click+=(_,_)=>Move(1);
    }
    internal static LocalSendRoute[]? Edit(IWin32Window owner,Engine engine,LocalSendRoute[] initial,int defaultPort,bool receive=false,
        Action<WindowsDirectLease>? retain=null)
    {
        using var dialog=new LocalSendRouteChooser(engine,initial,defaultPort,receive,retain!=null);
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return null;
        var result=dialog.routes.Items.Cast<RouteChoice>().Select(item=>item.Route).ToArray();
        if(retain!=null&&dialog.lease is {} lease&&result.Any(route=>lease.Includes(route.Adapter,route.Receiver,route.AdapterId)))
        {retain(lease);dialog.lease=null;}
        return result;
    }
    internal static SmbChannelRoute[]? EditSmb(IWin32Window owner,Engine engine,SmbProfileView profile)
    {
        return EditSmb(owner,engine,profile.ChannelRoutes??[],profile.Port);
    }
    internal static SmbChannelRoute[]? EditSmb(IWin32Window owner,Engine engine,SmbChannelRoute[] routes,int port,bool receive=false)
    {
        var initial=routes.Select(route=>new LocalSendRoute(route.Adapter,route.Peer,route.Port,route.AdapterId)).ToArray();
        using var dialog=new LocalSendRouteChooser(engine,initial,port,receive,false,"SMB3");
        return dialog.ShowDialog(owner)==DialogResult.OK?dialog.routes.Items.Cast<RouteChoice>().Select(item=>
            new SmbChannelRoute(item.Route.Adapter,item.Route.Receiver,item.Route.Port,item.Route.AdapterId)).ToArray():null;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){lease?.Dispose();lease=null;}
        base.Dispose(disposing);
    }
}
