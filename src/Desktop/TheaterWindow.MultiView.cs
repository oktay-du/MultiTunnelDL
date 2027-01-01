using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private sealed record MultiViewChoice(TvStation Station)
    {
        public override string ToString()=>Station.Name+" · "+(Station.LocalTuner?I18n.Get("Home network", "85b16dd40cad"):Station.Country)+" · "+Station.Language;
    }
    private void OpenMultiView()
    {
        var available=stations.Where(station=>!station.Radio &&
            (station.LocalTuner || station.Network is "HTTP" or "HTTPS")).OrderByDescending(station=>station.Favorite)
            .ThenBy(station=>station.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        if(available.Length<2)throw new FormatException(I18n.Get("At least two active television stations are required.", "1cbf6e8c9c91"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Select two transmitters", "648ec4b01f27"),new Size(690,315));
        var grid=ServicesWindow.Grid(dialog,5);
        var first=Picker(I18n.Get("First transmitter", "dfa94b9f2df6"),420);
        var second=Picker(I18n.Get("Second transmitter", "e6ecfa1495d3"),420);
        foreach(var station in available)
        {
            var choice=new MultiViewChoice(station);
            first.Items.Add(choice);second.Items.Add(choice);
        }
        first.SelectedIndex=Math.Max(0,Array.FindIndex(available,station=>station.Id==(playingVersion?.Station.Id??Chosen?.Id)));
        second.SelectedIndex=first.SelectedIndex==0?1:0;
        var limit=Picker(I18n.Get("Maximum resolution per transmitter", "3f963758aea7"),260,(" " + I18n.Get("720p per transmitter", "65acb6c4c190")),I18n.Get("1080p per transmitter", "b57608125bea"),I18n.Get("576p per transmitter", "1e5d5b582e81"),I18n.Get("No additional limitation", "33cf869bb7b8"));
        limit.SelectedIndex=0;
        ServicesWindow.Row(grid,I18n.Get("First transmitter", "dfa94b9f2df6"),first,0);
        ServicesWindow.Row(grid,I18n.Get("Second transmitter", "e6ecfa1495d3"),second,1);
        ServicesWindow.Row(grid,I18n.Get("Dissolution", "fbe3690d7b90"),limit,2);
        ServicesWindow.Row(grid,"Ton",new Label{Text=I18n.Get("The first transmitter has sound. The second one starts mute.", "4c9e59b0a530"),
            Dock=DockStyle.Fill,UseMnemonic=false},3);
        var start=MainWindow.Button(I18n.Get("Both transmitters open", "67ca0d5f81d4"),true);
        start.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,start,4);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var left=((MultiViewChoice)first.SelectedItem!).Station;
        var right=((MultiViewChoice)second.SelectedItem!).Station;
        if(left.Id==right.Id)throw new FormatException(I18n.Get("Select two different transmitters.", "235e7a47723a"));
        if(left.LocalTuner && right.LocalTuner)
        {
            var a=TvLibrary.TunerEndpoint(left.SourceId,left.Id);
            var b=TvLibrary.TunerEndpoint(right.SourceId,right.Id);
            if(a.Device.Equals(b.Device) && TvLibrary.TunerCapacity(a.Device)<2)
                throw new FormatException(I18n.Get("Two reception paths on the same home tuner are not yet cleared for this view.", "451689abc3d5"));
        }
        string leftRoute=left.LocalTuner?TunerConfig.Route:Route();
        string rightRoute=right.LocalTuner?TunerConfig.Route:Route();
        TvVersion Version(TvStation station)=>Best([new(station,station.Now)],TvLibrary.Fiction(station.Now),playback:true)
            .FirstOrDefault()??throw new FormatException((I18n.Get("No appropriate language version for", "457c8f62db10") + " ")+station.Name+".");
        var aVersion=Version(left);var bVersion=Version(right);
        int height=limit.SelectedIndex switch{1=>1080,2=>576,3=>0,_=>720};
        StopLive();ClosePictureInPicture();
        using var view=new TheaterMultiViewWindow(left.Name,right.Name,
            (sink,token)=>engine.PlayBroadcast(left.SourceId,left.Id,leftRoute,sink,height,token,aVersion.BroadcastTrack,
                audioName:aVersion.BroadcastAudioName,requireAudioDescription:aVersion.BroadcastAudioDescription),
            (sink,token)=>engine.PlayBroadcast(right.SourceId,right.Id,rightRoute,sink,height,token,bVersion.BroadcastTrack,
                audioName:bVersion.BroadcastAudioName,requireAudioDescription:bVersion.BroadcastAudioDescription),aVersion,bVersion,policy);
        view.ShowDialog(this);
    }
}
