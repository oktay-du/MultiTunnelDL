using MultiTunnelDL.Core;

internal sealed partial class AppleUsbWindow
{
    private async Task ReadArchives()
    {
        if(Selected() is not {} device||!Confirm(I18n.Get("Retrieve the app archives offered by the selected Apple device?", "35cd42d181f0")))return;
        var result=await engine.AppleUsbArchives(Request(device),lifetime.Token);
        if(IsDisposed)return;
        archives.BeginUpdate();archives.Items.Clear();
        foreach(var archive in result.Archives)
            archives.Items.Add(new ListViewItem([archive.Name,archive.Identifier,archive.Version,
                archive.File?.Bytes is long bytes?TheaterMediaOptionsWindow.Bytes(bytes):I18n.Get("Not provided", "5223977404e6")]){Tag=archive});
        archives.EndUpdate();status.Text=result.Archives.Length+(" " + I18n.Get("App Archive(s).", "fa3cac08cdd6"));
    }
    private async Task ManageApp(string action)
    {
        if(Selected() is not {} device)return;
        bool installed=action is "archive" or "uninstall";
        string? id=installed?SelectedApp()?.Identifier:SelectedArchive()?.Identifier;
        if(id==null)return;
        string type="all";
        if(action=="archive")
        {
            using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select archive type", "7bde4e28d7c0"),new Size(440,170));
            var options=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("App data to be archived", "1f6cbadc03d6")};
            options.Items.AddRange([I18n.Get("App and Documents", "a0aa7aa9fef7"),I18n.Get("App only", "278d66be1baa"),I18n.Get("Documents only", "7779b55be640")]);options.SelectedIndex=0;
            var ok=MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b"),true);ok.DialogResult=DialogResult.OK;ok.Dock=DockStyle.Bottom;
            dialog.Controls.AddRange([options,ok]);dialog.AcceptButton=ok;
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            type=options.SelectedIndex switch{1=>"application",2=>"documents",_=>"all"};
        }
        else if(action=="restore")
            type=archiveType.SelectedIndex==1?"documents":"all";
        var request=new AppleUsbAppActionRequest(device.Serial,action,id,PairPath,type,replaceApp.Checked,true);
        var review=await engine.PreviewAppleAppAction(request,lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        string target=review.Installed?.Name??review.Archive?.Name??review.Identifier;
        string message=action switch
        {
            "archive"=>I18n.Get("Create an app archive on the device? The app should remain installed (legacy archive function).", "cb38d7d79a32"),
            "uninstall"=>I18n.Get("Remove this app from the connected Apple device? Your local app data can be deleted.", "250b17759758"),
            "restore"=>I18n.Get("Recover this app archive? Existing app documents can be replaced.", "a45c851edd9e"),
            _=>I18n.Get("Permanently remove this archive on the Apple device?", "f6f53e26e6df")
        };
        if(!Confirm(message+"\n\n"+target+"\n"+review.Identifier+"\n"+review.Serial))return;
        var transfer=engine.StartAppleAppAction(request with{Revision=review.Revision});
        managedOperation=transfer.Id;RefreshTransfer();
    }
    private Task ExportArchive()
    {
        if(Selected() is not {} device||SelectedArchive()?.File is not {Kind:"file",Bytes:>=0} file)return Task.CompletedTask;
        using var directory=new FolderBrowserDialog{Description=I18n.Get("Local destination for the Apple app archive", "4891358616c3")};
        if(directory.ShowDialog(this)!=DialogResult.OK||!Confirm(I18n.Get("Download the selected app archive as a ZIP file?", "abb413d1713c")))return Task.CompletedTask;
        engine.StartAppleUsbDownload(new(device.Serial,file,directory.SelectedPath,1099511627776L,PairPath,true));
        RefreshTransfer();return Task.CompletedTask;
    }
}
