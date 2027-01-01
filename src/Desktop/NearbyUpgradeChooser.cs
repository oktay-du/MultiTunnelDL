using MultiTunnelDL.Core;
using System.Net;
using System.Net.Sockets;

internal sealed class NearbyUpgradeChooser:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {
        public override string ToString()=>Adapter.Name+" · "+Adapter.Address;
    }
    private sealed record RouteChoice(NearbyLanCandidate Candidate)
    {
        public override string ToString()=>Candidate.Adapter+" → "+Candidate.Peer;
    }
    private readonly ListBox routes=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Further released transport routes", "1d143d2aa71f")};
    private WindowsDirectLease? lease;
    private NearbyUpgradeChooser(Engine engine,NearbyLanCandidate[] initial,bool allowLinkLocal,bool ipv4Only,bool canRetain)
    {
        ServicesWindow.Style(this,I18n.Get("Other transport routes", "6bb42ff30bce"),new Size(740,420));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(580,340);
        var adapters=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=355,AccessibleName="Adapter"};
        var peer=new TextBox{Width=240,PlaceholderText=I18n.Get("IP address of the device", "67d061f366f3"),AccessibleName=I18n.Get("Peer", "6d1e0765218a")};
        var status=new Label{AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Route message", "dc68cddda438")};
        var add=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var up=MainWindow.Button(I18n.Get("Up", "ed16527abbf5"));var down=MainWindow.Button(I18n.Get("Downwards", "54245735eed0"));
        var direct=MainWindow.Button(I18n.Get("Use an active Wi-Fi Direct connection", "a897e3648e9b"));
        var newDirect=MainWindow.Button(I18n.Get("New direct connection …", "cdeb99ab0cbd"));newDirect.Visible=canRetain;
        var ok=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);ok.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        AcceptButton=ok;CancelButton=cancel;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        top.Controls.AddRange([adapters,peer,add,direct,newDirect,status]);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        bottom.Controls.AddRange([remove,up,down,ok,cancel]);
        Controls.AddRange([routes,bottom,top]);
        bool Eligible(LocalLinkAdapter link)=>IPAddress.TryParse(link.Address,out var address)&&
                (ipv4Only?address.AddressFamily==AddressFamily.InterNetwork&&address.GetAddressBytes()[0]!=169:
                    allowLinkLocal||link.WirelessDirect&&!link.NativeAwdl||
                    address.AddressFamily==AddressFamily.InterNetwork&&address.GetAddressBytes()[0]!=169);
        foreach(var link in Engine.DeviceLinkAdapters())
            if(Eligible(link))
                adapters.Items.Add(new AdapterChoice(link));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        foreach(var path in initial.Take(3))routes.Items.Add(new RouteChoice(path));
        void Add(NearbyLanCandidate value)
        {
            if(routes.Items.Count>=3){status.Text=I18n.Get("Up to three replacement paths are possible.", "7ce95974f2d5");return;}
            if(routes.Items.Cast<RouteChoice>().Any(item=>item.Candidate==value))
            {status.Text=I18n.Get("This path has already been chosen.", "3f4c192c0bdd");return;}
            routes.Items.Add(new RouteChoice(value));routes.SelectedIndex=routes.Items.Count-1;status.Text="";
        }
        add.Click+=(_,_)=>{
            if(adapters.SelectedItem is not AdapterChoice link || !IPAddress.TryParse(peer.Text.Trim(),out var address))
            {status.Text=I18n.Get("Specify the adapter and the counterpart.", "c4c3d8c1c954");return;}
            if(IPAddress.Parse(link.Adapter.Address).AddressFamily!=address.AddressFamily)
            {status.Text=I18n.Get("The IP version must fit the adapter.", "74a738223a23");return;}
            Add(new(link.Adapter.Address,address.ToString(),link.Adapter.Id));
        };
        direct.Click+=(_,_)=>{
            var active=engine.WindowsDirectCurrent();
            if(active.State!="connected" || active.Endpoints==null || active.Endpoints.Length==0)
            {status.Text=I18n.Get("There is no connected Wi-Fi Direct interface available at the moment.", "3b9051b4ca1b");return;}
            foreach(var endpoint in active.Endpoints)
                if(adapters.Items.Cast<AdapterChoice>().Any(choice=>choice.Adapter.Id==endpoint.AdapterId &&
                    choice.Adapter.Address==endpoint.Adapter))
                    Add(new(endpoint.Adapter,endpoint.Peer,endpoint.AdapterId));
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
                adapters.Items.Clear();
                foreach(var link in Engine.DeviceLinkAdapters().Where(Eligible))adapters.Items.Add(new AdapterChoice(link));
                if(adapters.Items.Count>0)adapters.SelectedIndex=0;
                foreach(var endpoint in created.Endpoints)
                    if(adapters.Items.Cast<AdapterChoice>().Any(choice=>choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter))
                        Add(new(endpoint.Adapter,endpoint.Peer,endpoint.AdapterId));
            }
            catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        };
        remove.Click+=(_,_)=>{
            if(routes.SelectedIndex>=0)routes.Items.RemoveAt(routes.SelectedIndex);
        };
        void Move(int delta)
        {
            int index=routes.SelectedIndex,target=index+delta;
            if(index<0 || target<0 || target>=routes.Items.Count)return;
            var item=routes.Items[index];routes.Items.RemoveAt(index);routes.Items.Insert(target,item);routes.SelectedIndex=target;
        }
        up.Click+=(_,_)=>Move(-1);down.Click+=(_,_)=>Move(1);
    }
    internal static NearbyLanCandidate[]? Edit(IWin32Window owner,Engine engine,NearbyLanCandidate[] initial,bool allowLinkLocal,bool ipv4Only=false,
        Action<WindowsDirectLease>? retain=null)
    {
        using var window=new NearbyUpgradeChooser(engine,initial,allowLinkLocal,ipv4Only,retain!=null);
        if(window.ShowDialog(owner)!=DialogResult.OK)return null;
        var result=window.routes.Items.Cast<RouteChoice>().Select(item=>item.Candidate).ToArray();
        if(retain!=null&&window.lease is {} lease&&result.Any(path=>lease.Includes(path.Adapter,path.Peer,path.AdapterId)))
        {retain(lease);window.lease=null;}
        return result;
    }
    internal static NearbyLanPath Path(string? adapter,string? peer,string? adapterId,NearbyLanCandidate[] alternatives)
    {
        if(!string.IsNullOrWhiteSpace(adapter)&&!string.IsNullOrWhiteSpace(peer))
            return new(adapter,peer,adapterId,alternatives);
        if(alternatives.Length==0)throw new FormatException(I18n.Get("Select a Wi-Fi or Wi-Fi Direct path.", "6c7077e1853b"));
        var primary=alternatives[0];return new(primary.Adapter,primary.Peer,primary.AdapterId,alternatives[1..]);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){lease?.Dispose();lease=null;}
        base.Dispose(disposing);
    }
    internal static string Describe(NearbyLanPathReview? review)
    {
        if(review==null)return "";
        return ("\n" + I18n.Get("Allow WLAN change (in this order):", "3c43f3bd4e8f") + "\n")+string.Join("\n",new[]{review}.Concat(review.Alternatives??[])
            .Select(route=>route.Name+" · "+route.Adapter+" → "+route.Peer));
    }
}
