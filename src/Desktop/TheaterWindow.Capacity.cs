using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private void EditReceptionCapacity()=>_ = Configure(EditReceptionCapacityAsync);
    private async Task EditReceptionCapacityAsync()
    {
        var source=CurrentSource()??throw new FormatException(I18n.Get("Select a TV or radio list.", "eac8ada33a87"));
        if(source.Kind=="EPG")throw new FormatException(I18n.Get("Select a sender list.", "1e75f36f9784"));
        string[] devices=TvLibrary.TunerDevices(source.Id);
        bool tuner=devices.Length>0;
        using var form=new Form();
        ServicesWindow.Style(form,(I18n.Get("Capacity of the receiving capacity ·", "3a8add14cba2") + " ")+source.Name,new Size(660,295));
        var grid=ServicesWindow.Grid(form,5);
        var device=Picker(I18n.Get("Home tuner", "3089b354e94b"),370,devices);
        var provider=new TextBox{Width=370,AccessibleName=I18n.Get("Common provider group", "e78aada3c4e0"),MaxLength=80};
        var capacity=new NumericUpDown{Minimum=tuner?1:0,Maximum=32,Width=130,AccessibleName=I18n.Get("Simultaneous reception places", "c19338a12467")};
        var hint=new Label{Dock=DockStyle.Fill,AutoSize=false,UseMnemonic=false,AccessibleName=I18n.Get("Reception capacity note", "19c742920314"),
            Text=tuner?I18n.Get("Simultaneous reception locations of this apparatus.", "8f36c69a63df"):
                I18n.Get("0 means unlimited. Same group name bundles several lists of the same provider.", "a3e9141401db")};
        grid.RowStyles[3].Height=65;
        ServicesWindow.Row(grid,tuner?I18n.Get("Device", "b32db78620d9"):"Anbietergruppe",tuner?device:provider,0);
        ServicesWindow.Row(grid,I18n.Get("Reception places", "8035dd16eff3"),capacity,1);
        ServicesWindow.Row(grid,I18n.Get("Source", "0378894a522e"),new Label{Text=source.Name,AutoEllipsis=true,Dock=DockStyle.Fill,UseMnemonic=false},2);
        grid.Controls.Add(hint,0,3);grid.SetColumnSpan(hint,2);
        BroadcastCapacityChange Current(bool edit)=>tuner?
            new(Tuner:device.SelectedItem as string,Capacity:edit?(int)capacity.Value:null):
            new(Source:source.Id,Provider:edit?provider.Text:null,Capacity:edit?(int)capacity.Value:null);
        void Load()
        {
            var view=TvLibrary.ReviewCapacity(Current(false));
            capacity.Value=Math.Clamp(view.Capacity,(int)capacity.Minimum,(int)capacity.Maximum);
            if(!tuner)provider.Text=view.Provider??source.Publisher;
        }
        device.SelectedIndexChanged+=(_,_)=>{try{Load();}catch(Exception error){Problem(error);}};
        Load();
        var actions=Bar();
        var save=ActionButton(actions,I18n.Get("Apply", "936378b371b9"),()=>
        {
            var request=Current(true);
            var review=TvLibrary.ReviewCapacity(request);
            string grouping=review.Tuner!=null?I18n.Get("This device", "6b77f48d1013"):review.RequestedCapacity==0?I18n.Get("This channel list", "3e9a34b5f093"):
                "Anbietergruppe „"+review.RequestedProvider+"“";
            if(MessageBox.Show(form,$"{I18n.Get("reception capacity for:", "051d1749f0aa")} {grouping} auf "+
                (review.RequestedCapacity==0?"unbegrenzt":review.RequestedCapacity+" gleichzeitig")+
                $" {I18n.Get("Setting?", "5919a478462d")} {review.AffectedSources.Length} {I18n.Get("Scheduled recordings are re-matched during the next test.", "2d53e10042e3")}",
                "Store capacity",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.ChangeBroadcastCapacity(request with{Revision=review.Revision,Confirm=true});
            form.DialogResult=DialogResult.OK;
        },true);
        form.AcceptButton=save;form.CancelButton=ActionButton(actions,I18n.Get("Cancel", "f7ff1178af20"),()=>form.Close());
        grid.Controls.Add(actions,0,4);grid.SetColumnSpan(actions,2);
        if(await SettingsNavigator.Edit(this,form,I18n.Get("Public sources", "04f814d84fad"))==DialogResult.OK)Tell(I18n.Get("reception capacity.", "5386d953060d"));
    }
}
