using MultiTunnelDL.Core;

internal sealed class AirPlaySapWindow:Form
{
    private readonly Engine engine;
    private readonly ServiceView service;
    private readonly TextBox path=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Path of the FairPlay transmitter component", "8ef88bd9b407")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Fair Play Facility", "453dce32a33f")};
    internal AirPlaySapWindow(Engine engine,ServiceView service)
    {
        this.engine=engine;this.service=service;
        ServicesWindow.Style(this,I18n.Get("AirPlay · Broadcaster Registration", "d1958d1dc7c8"),new Size(720,310));
        MinimumSize=new Size(540,270);
        var current=engine.PreviewAirPlaySap(new(service.Name));path.Text=current.Executable??"";
        var table=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=2,RowCount=5};
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,140));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        ServicesWindow.Row(table,I18n.Get("Recipient", "2f3ce594bc51"),new Label{Text=service.Name+" · "+service.Url,AutoSize=true,UseMnemonic=false},0);
        var browse=MainWindow.Button(I18n.Get("Search …", "738a8ca5ba3a"));
        browse.Click+=(_,_)=>{using var dialog=new OpenFileDialog
            {Filter="FairPlay components|MultiTunnelDL.FairPlay.exe;fpsap.exe",CheckFileExists=true};
            if(dialog.ShowDialog(this)==DialogResult.OK)path.Text=dialog.FileName;};
        var row=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true};
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(path,0,0);row.Controls.Add(browse,1,0);ServicesWindow.Row(table,I18n.Get("Component", "389e3324cc77"),row,1);
        var useBundled=MainWindow.Button(I18n.Get("Selecting the program component", "088bdf3b5cb1"));
        useBundled.Click+=(_,_)=>{
            string candidate=Path.Combine(AppContext.BaseDirectory,"Protocols","AirPlayBridge","MultiTunnelDL.FairPlay.exe");
            if(File.Exists(candidate)){path.Text=candidate;status.Text=I18n.Get("Component found.", "04433fd1fb13");}
            else status.Text=I18n.Get("The optional key component has not yet been set up.", "69fd58ebc8a6");
        };
        ServicesWindow.Row(table,I18n.Get("Establishment", "f7b06e72aabf"),useBundled,2);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);var disable=MainWindow.Button(I18n.Get("Deactivate", "7a86e994b5dd"));
        save.Click+=(_,_)=>Save(false);disable.Click+=(_,_)=>Save(true);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};buttons.Controls.AddRange([save,disable]);
        ServicesWindow.Row(table,I18n.Get("Sign-in", "32ddf6ae0bab"),buttons,3);
        table.Controls.Add(status,0,4);table.SetColumnSpan(status,2);
        status.Text=current.Enabled?I18n.Get("The transmitter log-on is set up and, when it is played back, the key negotiation is started with the selected device.", "e636106e3eb9"):
            I18n.Get("Optional for AirPlay devices with FairPlay transmitter login, the separate key component also allows direct mirroring.", "944a12862663");
        Controls.Add(table);
    }
    private void Save(bool disable)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            if(!disable&&string.IsNullOrWhiteSpace(path.Text))throw new FormatException(I18n.Get("Select an existing local component.", "a3c9a7597bb3"));
            var request=new AirPlaySapRequest(service.Name,disable?null:path.Text,disable);
            var review=engine.PreviewAirPlaySap(request);
            string prompt=disable?(I18n.Get("The FairPlay Transmitter Registration for", "81ac13314888") + " ")+service.Name+(" " + I18n.Get("Deactivated?", "1457bba0c303")):
                (I18n.Get("The local transmitter component for", "da16ac7eaf11") + " ")+service.Name+(" " + I18n.Get("Used?", "3eaf1d9e418a") + "\n\n")+review.Executable+"\nSHA-256 "+review.Sha256;
            if(MessageBox.Show(this,prompt,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.ConfigureAirPlaySap(request with{Revision=review.Revision,Confirm=true});
            DialogResult=DialogResult.OK;Close();
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException)
        {status.Text=I18n.Display(error.Message);}
    }
}
