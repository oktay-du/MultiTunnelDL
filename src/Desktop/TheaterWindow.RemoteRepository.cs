using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private void OpenRemoteRepository()
    {
        string path=Route();
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Kodi and Free TV sources", "5f2293779caa"),new Size(990,590));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;dialog.MinimumSize=new Size(660,380);
        var top=Bar();var bottom=Bar(DockStyle.Bottom);
        var origin=Picker(I18n.Get("Sources of origin", "c45c7a1124fe"),155,"Kodi","Free TV");origin.SelectedIndex=0;
        var address=SearchBox(I18n.Get("Repository, ZIP, channel list or EPG address", "0fbf3efca639"),520);
        var list=Table(I18n.Get("Repository files found", "63dd33658a0c"),("Name",300),("Art",105),(I18n.Get("Public address", "8c2aa260bd06"),470));
        var feedback=new Label{Dock=DockStyle.Bottom,Height=46,UseMnemonic=false,
            Text=I18n.Get("The overview is loaded via the selected tunnel, after which a file is opened for preview.", "939a63c466a7")};
        var browse=MainWindow.Button(I18n.Get("Loading overview", "601ffdc970c4"),true);
        var open=MainWindow.Button(I18n.Get("Open / Check import …", "735251e4bbb8"));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        top.Controls.AddRange([origin,address,browse]);bottom.Controls.AddRange([open,close]);
        dialog.Controls.AddRange([list,feedback,bottom,top]);
        dialog.CancelButton=close;
        TvRepositoryPage? page=null;
        bool busy=false;
        string? loadedAddress=null;
        using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        dialog.FormClosing+=(_,_)=>work.Cancel();
        TvRepositoryEntry? Selected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as TvRepositoryEntry:null;
        void Buttons()
        {
            if(dialog.IsDisposed)return;
            address.Enabled=origin.Enabled=browse.Enabled=!busy;
            open.Enabled=!busy && page!=null && Selected()!=null;
        }
        async Task Run(Func<CancellationToken,Task> action)
        {
            if(busy || work.IsCancellationRequested)return;
            busy=true;Buttons();
            try{await action(work.Token);}
            catch(OperationCanceledException) when(work.IsCancellationRequested){}
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                if(!dialog.IsDisposed)feedback.Text=error is IOException or FormatException && !error.Message.Contains("://")?
                    error.Message:I18n.Get("The source could not be processed.", "a42add0fc85a");
            }
            finally{busy=false;Buttons();}
        }
        async Task Load(CancellationToken token)
        {
            page=null;list.Items.Clear();feedback.Text=I18n.Get("Source overview is loaded …", "87626464f826");
            var result=await engine.BrowseTvRepository(new(address.Text.Trim(),path,origin.Text),token);
            if(token.IsCancellationRequested || dialog.IsDisposed)return;
            page=result;loadedAddress=address.Text;
            foreach(var entry in result.Entries)
                list.Items.Add(new ListViewItem(new[]{entry.Name,entry.Kind,entry.Address}){Tag=entry});
            if(list.Items.Count>0)list.Items[0].Selected=true;
            feedback.Text=$"{result.Entries.Length} {I18n.Get("Files ·", "ecc4b8a1c48d")} {result.Origin}{I18n.Get("Select an entry to open.", "51be00be50d0")}";
        }
        async Task Open(CancellationToken token)
        {
            if(page==null || Selected() is not {} entry)return;
            if(entry.Kind=="Repository")
            {
                address.Text=entry.Address;
                await Load(token);return;
            }
            feedback.Text=I18n.Get("File is loaded and checked as a source list …", "928dd5ae7a34");
            var remote=await engine.PreviewTvRepositoryImport(new(page.Revision,entry.Id),token);
            if(token.IsCancellationRequested || dialog.IsDisposed)return;
            if(remote.Review.Sources.Length==0){feedback.Text=I18n.Get("The file does not contain supported channel or program guide lists.", "d95914ecd14f");return;}
            var selected=SelectRemoteSources(remote.Review,dialog);
            if(selected.Length==0 || token.IsCancellationRequested){feedback.Text=I18n.Get("Takeover terminated.", "1637abe0ca71");return;}
            feedback.Text=I18n.Get("Selected sources are stored …", "b8c6634e8a9e");
            var result=await engine.ApplyTvRepositoryImport(new(remote.Id,remote.Review.Revision,selected,true),token);
            if(token.IsCancellationRequested || dialog.IsDisposed)return;
            Added(result.SourceIds);
            feedback.Text=$"{result.Lists} Listen · {result.Guides} {I18n.Get("Programme Guide ·", "cc86485a8807")} {result.Channels} {I18n.Get("Transmitter ·", "fbfcb5cb6787")} {result.Ignored} {I18n.Get("skipped.", "dc1cf7c9b805")}";
        }
        browse.Click+=async (_,_)=>await Run(Load);
        open.Click+=async (_,_)=>await Run(Open);
        list.ItemActivate+=async (_,_)=>await Run(Open);
        list.SelectedIndexChanged+=(_,_)=>Buttons();
        address.TextChanged+=(_,_)=>{
            if(address.Text==loadedAddress)return;
            page=null;list.Items.Clear();Buttons();
        };
        origin.SelectedIndexChanged+=(_,_)=>{page=null;list.Items.Clear();Buttons();};
        Buttons();
        dialog.ShowDialog(this);
    }

    private string[] SelectRemoteSources(TvImportReview preview,Form owner)
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Checking found sources", "5eb292e4dacb"),new Size(825,510));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=Table(I18n.Get("Sources of the loaded file", "15336c3b9004"),("Name",310),(I18n.Get("Origin", "514fce97d257"),100),("Art",90),(I18n.Get("Channel", "c299f9b85cb2"),85),(I18n.Get("Consignments", "d3b1699ac49b"),110));
        list.CheckBoxes=true;
        foreach(var source in preview.Sources)
            list.Items.Add(new ListViewItem(new[]{source.Name,source.Origin,source.Kind,source.Channels.ToString("N0"),
                source.Programmes.ToString("N0")}){Checked=true,Tag=source.Id});
        var label=new Label{Dock=DockStyle.Top,Height=42,UseMnemonic=false,
            Text=$"{preview.Sources.Length} {I18n.Get("Sources. Only the hooked lists are taken over.", "fd2410e33a48")}"};
        var controls=Bar(DockStyle.Bottom);
        ActionButton(controls,I18n.Get("All", "3801a35c5182"),()=>{foreach(ListViewItem row in list.Items)row.Checked=true;});
        ActionButton(controls,I18n.Get("None", "8a572015c49b"),()=>{foreach(ListViewItem row in list.Items)row.Checked=false;});
        var save=ActionButton(controls,I18n.Get("Apply", "936378b371b9"),()=>dialog.DialogResult=DialogResult.OK,true);
        var cancel=ActionButton(controls,I18n.Get("Cancel", "f7ff1178af20"),()=>dialog.DialogResult=DialogResult.Cancel);
        dialog.AcceptButton=save;dialog.CancelButton=cancel;
        dialog.Controls.AddRange([list,label,controls]);
        return dialog.ShowDialog(owner)==DialogResult.OK?list.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!).ToArray():[];
    }
}
