using MultiTunnelDL.Core;

internal sealed class OwnToneWindow:Form
{
    private readonly Engine engine;
    private readonly string name;
    private readonly string? route;
    private readonly CancellationTokenSource lifetime=new();
    private readonly TextBox search=new(){Width=255,PlaceholderText=I18n.Get("Title, artist, album …", "ac2218fc043f"),AccessibleName=I18n.Get("OwnTone search", "4f2fe877a521")};
    private readonly ComboBox category=new(){Width=130,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Medienart"};
    private readonly ListView queue=List(I18n.Get("OwnTone queue", "986405f7f015")),library=List(I18n.Get("OwnTone Library", "8a61be6ee2ed")),outputs=List(I18n.Get("OwnTone output equipment", "b678624ce054"));
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=32,AutoEllipsis=true,UseMnemonic=false,AccessibleName="OwnTone-Status"};
    private readonly Label player=new(){Dock=DockStyle.Top,Height=34,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Playback status", "2516bd0c092c")};
    private readonly NumericUpDown volume=new(){Minimum=0,Maximum=100,Width=68,AccessibleName=I18n.Get("Total volume", "6797bd8b200e")};
    private readonly NumericUpDown seek=new(){Minimum=0,Maximum=604800,Width=85,AccessibleName=I18n.Get("Playback position in seconds", "bad049f3cae3")};
    private readonly NumericUpDown speakerVolume=new(){Minimum=0,Maximum=100,Width=68,AccessibleName=I18n.Get("Loudspeaker volume", "85677daae76b")};
    private readonly NumericUpDown speakerOffset=new(){Minimum=-2000,Maximum=2000,Width=80,AccessibleName=I18n.Get("Speaker delay in milliseconds", "886a3df6b3bb")};
    private readonly NumericUpDown queuePosition=new(){Minimum=1,Maximum=1,Width=80,AccessibleName=I18n.Get("New queue position", "1b2441a70576")};
    private readonly ComboBox format=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=100,AccessibleName="Audioausgabeformat"};
    private readonly Button previousPage=MainWindow.Button(I18n.Get("Previous page", "6e8604c3ddf0")),nextPage=MainWindow.Button(I18n.Get("Next page", "85cd976e06fc"));
    private readonly List<Control> controls=[];
    private OwnToneView? view;
    private bool busy;
    private static readonly string?[] Kinds=[null,"music","podcast","audiobook","musicvideo","movie","tvshow"];

    internal OwnToneWindow(Engine engine,ServiceView service,string? route)
    {
        this.engine=engine;name=service.Name;this.route=route;
        ServicesWindow.Style(this,"OwnTone · "+name,new Size(1110,690));
        MinimumSize=new Size(680,465);FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;
        category.Items.AddRange([I18n.Get("All media", "e55dff81771e"),I18n.Get("Music", "8ff931605795"),"Podcasts",I18n.Get("Audiobooks", "379552c9aedf"),I18n.Get("Music videos", "b24cf7906dc2"),I18n.Get("Movies", "59c2d9e82046"),I18n.Get("Series", "ff515b37a67f")]);
        category.SelectedIndex=0;
        var top=Bar(DockStyle.Top);
        top.Controls.AddRange([search,category,Action(I18n.Get("Search", "dd097e77dd73"),()=>LoadPage(0),true),Action(I18n.Get("Reloading", "55786148a69b"),()=>LoadPage(view?.Offset??0))]);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("OwnTone Areas", "dd8938b8f3f3")};
        var libPage=new TabPage(I18n.Get("Library", "70862cdee3da"));var queuePage=new TabPage(I18n.Get("Queue", "f0e0c64b1eaa"));var outputPage=new TabPage(I18n.Get("Loudspeakers", "8cb91241fee3"));
        tabs.TabPages.AddRange([libPage,queuePage,outputPage]);
        Columns(library,(I18n.Get("Title", "abcafc82daaf"),390),("Art",105),("Interpret",210),("Album",210),(I18n.Get("Duration", "668cbe316167"),85));
        Columns(queue,("Position",75),(I18n.Get("Title", "abcafc82daaf"),390),("Interpret",210),("Album",210),(I18n.Get("Duration", "668cbe316167"),85));
        Columns(outputs,(I18n.Get("Loudspeakers", "8cb91241fee3"),275),(I18n.Get("Type", "1b024183cb33"),136),(I18n.Get("Volume", "3d1236b60cb9"),100),(I18n.Get("Delay", "e6432ea98b35"),110),("Format",120),(I18n.Get("Coupling", "ad531354d43b"),160));
        outputs.CheckBoxes=true;outputs.MultiSelect=false;queue.MultiSelect=false;
        var libBar=Bar(DockStyle.Bottom);
        previousPage.Click+=async (_,_)=>await Run(()=>LoadPage(Math.Max(0,(view?.Offset??0)-50)));
        nextPage.Click+=async (_,_)=>await Run(()=>LoadPage(view?.NextOffset??0));
        controls.AddRange([previousPage,nextPage]);
        libBar.Controls.AddRange([previousPage,nextPage,Action(I18n.Get("Single row", "2aa15464e69e"),()=>LibraryAction("queue-append")),
            Action(I18n.Get("Running and playing", "4d587ccf1afa"),()=>LibraryAction("queue-play")),
            Action(I18n.Get("Replace and play queues", "da49da676314"),()=>LibraryAction("queue-replace"))]);
        libPage.Controls.AddRange([library,libBar]);
        var queueBar=Bar(DockStyle.Bottom);
        queueBar.Controls.AddRange([queuePosition,Action(I18n.Get("Moving", "22f50c5a8ee4"),()=>QueueAction("queue-move")),
            Action(I18n.Get("Remove from queue", "a7ac3ac18b94"),()=>QueueAction("queue-remove")),Action(I18n.Get("Empty queue", "616fd00161aa"),()=>Send("queue-clear",confirm:I18n.Get("Emptying the entire OwnTone queue?", "e28fb5c5ba2d")))]);
        queuePage.Controls.AddRange([queue,queueBar]);
        var outputBar=Bar(DockStyle.Bottom);
        outputBar.Controls.AddRange([Action(I18n.Get("Take over active outputs", "4d7fd9f23b6f"),SetOutputs),speakerVolume,
            Action(I18n.Get("Setting the volume", "10080eb2e891"),()=>OutputAction("output-volume",(int)speakerVolume.Value)),speakerOffset,
            Action(I18n.Get("Setting a delay", "f8237e3bb856"),()=>OutputAction("output-offset",(int)speakerOffset.Value)),format,
            Action(I18n.Get("Setting format", "a9681bfdc0d4"),()=>OutputAction("output-format",choice:format.SelectedItem as string)),
            Action(I18n.Get("Enter the PIN", "7649860280e4"),PairOutput)]);
        outputPage.Controls.AddRange([outputs,outputBar]);
        outputs.SelectedIndexChanged+=(_,_)=>ShowOutput();
        var playback=Bar(DockStyle.Bottom);
        playback.Controls.AddRange([Action(I18n.Get("Back", "548611ce58f7"),()=>Send("previous")),Action("Play",()=>Send("play")),
            Action("Pause",()=>Send("pause")),Action(I18n.Get("Stop", "268829685bf7"),()=>Send("stop")),Action(I18n.Get("Next", "1e14bdf34c3b"),()=>Send("next")),
            seek,Action(I18n.Get("Setting the position", "2f181074221c"),()=>Send("seek",value:checked((int)seek.Value*1000))),volume,
            Action(I18n.Get("Volume", "3d1236b60cb9"),()=>Send("master-volume",value:(int)volume.Value)),
            Action(I18n.Get("Random", "2aaf3b70b742"),()=>Send("shuffle",enabled:!(view?.Player.Shuffle??false))),
            Action(I18n.Get("Retry", "e0ef009b5456"),()=>Send("repeat",choice:view?.Player.Repeat switch{"all"=>"single","single"=>"off",_=>"all"})),
            Action(I18n.Get("Consumption", "a939efb8a36c"),()=>Send("consume",enabled:!(view?.Player.Consume??false),
                confirm:view?.Player.Consume==false?I18n.Get("Automatically remove played titles from the OwnTone queue?", "3a45e98a6f71"):null),
            help:I18n.Get("Played titles are removed from the queue when the consumption function is activated.", "799e137fa399"))]);
        Controls.AddRange([tabs,status,playback,player,top]);
        search.KeyDown+=async (_,args)=>{if(args.KeyCode==Keys.Enter){args.SuppressKeyPress=true;await Run(()=>LoadPage(0));}};
        FormClosing+=(_,_)=>lifetime.Cancel();
        FormClosed+=(_,_)=>lifetime.Dispose();
        status.Text=I18n.Get("Open OwnTone connection with “Reload”.", "56b41e10234f");previousPage.Enabled=nextPage.Enabled=false;
    }
    private static ListView List(string title)=>new(){Dock=DockStyle.Fill,FullRowSelect=true,View=View.Details,AccessibleName=title,MultiSelect=true};
    private static void Columns(ListView list,params (string Label,int Width)[] fields)
    {foreach(var field in fields)list.Columns.Add(field.Label,field.Width);}
    private static FlowLayoutPanel Bar(DockStyle dock)=>new(){Dock=dock,AutoSize=true,Padding=new Padding(5),WrapContents=true};
    private Button Action(string title,Func<Task> execute,bool primary=false,string? help=null)
    {
        var button=MainWindow.Button(title,primary);
        if(help!=null)button.AccessibleDescription=help;
        button.Click+=async (_,_)=>await Run(execute);
        controls.Add(button);return button;
    }
    private async Task Run(Func<Task> action)
    {
        if(busy || LocalSessionGuard.Covered || IsDisposed)return;
        busy=true;
        foreach(var control in controls)control.Enabled=false;
        try{await action();}
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("The process is terminated.", "5b1c073d8742");}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)status.Text=error is FormatException or IOException && !error.Message.Contains("://")?error.Message:"OwnTone could not perform the action.";}
        finally
        {
            busy=false;
            if(!IsDisposed)
            {
                foreach(var control in controls)control.Enabled=true;
                previousPage.Enabled=(view?.Offset??0)>0;nextPage.Enabled=view?.NextOffset!=null;
            }
        }
    }
    private async Task LoadPage(int offset)
    {
        status.Text=I18n.Get("Load OwnTone …", "e2b111e322d9");
        var loaded=await engine.BrowseOwnTone(new(name,route,search.Text,Kinds[Math.Max(0,category.SelectedIndex)],offset),lifetime.Token);
        if(IsDisposed || LocalSessionGuard.Covered)return;
        Render(loaded);status.Text=loaded.Library.Length+(" " + I18n.Get("Library records ·", "c4c74223da4d") + " ")+loaded.QueueCount+(" " + I18n.Get("Title in the queue", "897acc70bf8e"));
    }
    private void Render(OwnToneView loaded)
    {
        view=loaded;
        library.BeginUpdate();queue.BeginUpdate();outputs.BeginUpdate();
        try
        {
            library.Items.Clear();queue.Items.Clear();outputs.Items.Clear();
            foreach(var item in loaded.Library)
                library.Items.Add(new ListViewItem([item.Title,item.Kind switch{"track"=>I18n.Get("Title", "abcafc82daaf"),"artist"=>"Interpret","album"=>"Album","playlist"=>I18n.Get("List of lists", "7343841e724e"),_=>item.Kind},
                    item.Artist??"",item.Album??"",Duration(item.DurationMs)]){Tag=item});
            foreach(var item in loaded.Queue)
                queue.Items.Add(new ListViewItem([(item.Position+1).ToString(),item.Title,item.Artist??"",item.Album??"",Duration(item.DurationMs)]){Tag=item});
            foreach(var item in loaded.Outputs)
                outputs.Items.Add(new ListViewItem([item.Name,item.Kind,item.Volume+" %",item.OffsetMs+" ms",item.Format??"",
                    item.NeedsAuthKey||item.RequiresAuth?I18n.Get("PIN is required", "84118367a74a"):item.HasPassword?I18n.Get("Password", "a36c101570cc"): "Ready"]){Tag=item,Checked=item.Selected});
        }
        finally{library.EndUpdate();queue.EndUpdate();outputs.EndUpdate();}
        var tracked=loaded.Queue.FirstOrDefault(item=>item.Id==loaded.Player.Item);
        player.Text=(loaded.Player.State switch{"play"=>I18n.Get("Playback", "033e8fc05dca"),"pause"=>"Pause",_=>I18n.Get("Stop", "268829685bf7")})+
            (tracked==null?"":" · "+tracked.Title+" · "+Duration(loaded.Player.ProgressMs)+" / "+Duration(loaded.Player.LengthMs))+
            (" " + I18n.Get("· Random", "113df0f1943e") + " ")+(loaded.Player.Shuffle?"an":"aus")+(" " + I18n.Get("· Repeat", "96f145e57419") + " ")+loaded.Player.Repeat+
            (" " + I18n.Get("· Consumption", "742da676225c") + " ")+(loaded.Player.Consume?"an":"aus");
        volume.Value=loaded.Player.Volume;seek.Value=Math.Clamp(loaded.Player.ProgressMs/1000,0,604800);
        queuePosition.Maximum=Math.Max(1,loaded.QueueCount);ShowOutput();
    }
    private static string Duration(long ms)=>ms<=0?"":TimeSpan.FromMilliseconds(ms).ToString(ms>=3600000?@"h\:mm\:ss":@"m\:ss");
    private OwnToneOutput? Output=>outputs.SelectedItems.Count==1?outputs.SelectedItems[0].Tag as OwnToneOutput:null;
    private void ShowOutput()
    {
        format.Items.Clear();
        if(Output is not {} output)return;
        speakerVolume.Value=output.Volume;speakerOffset.Value=output.OffsetMs;
        format.Items.AddRange(output.Formats.Cast<object>().ToArray());
        if(format.Items.Count>0)format.SelectedIndex=Math.Max(0,Array.IndexOf(output.Formats,output.Format));
    }
    private Task LibraryAction(string command)
    {
        var ids=library.SelectedItems.Cast<ListViewItem>().Select(row=>row.Tag as OwnToneTrack).OfType<OwnToneTrack>().Select(row=>row.Uri).ToArray();
        if(ids.Length==0)throw new FormatException(I18n.Get("Select library records.", "35f9813e42ad"));
        return Send(command,ids,confirm:command=="queue-replace"?I18n.Get("Replace the existing queue with this selection?", "bfce0c2cdd5a"):null);
    }
    private Task QueueAction(string command)
    {
        if(queue.SelectedItems.Count!=1 || queue.SelectedItems[0].Tag is not OwnToneQueueItem item)
            throw new FormatException(I18n.Get("Select a queue entry.", "ec486801080f"));
        return Send(command,[item.Id],value:command=="queue-move"?(int)queuePosition.Value-1:null);
    }
    private Task SetOutputs()=>Send("outputs-set",
        outputs.CheckedItems.Cast<ListViewItem>().Select(row=>row.Tag as OwnToneOutput).OfType<OwnToneOutput>().Select(item=>item.Id).ToArray(),
        confirm:I18n.Get("Set the marked speakers as active common output?", "3e66af5aef34"));
    private Task OutputAction(string action,int? value=null,string? choice=null)
    {
        if(Output is not {} output)throw new FormatException(I18n.Get("Select a speaker.", "d85aff963d2f"));
        return Send(action,[output.Id],value,choice:choice);
    }
    private async Task PairOutput()
    {
        if(Output is not { } output || !output.RequiresAuth && !output.NeedsAuthKey)throw new FormatException(I18n.Get("Select a speaker with PIN request.", "c539c27c3ec4"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,(I18n.Get("Device PIN ·", "00eda9d55d02") + " ")+output.Name,new Size(410,170));
        var pin=new TextBox{Dock=DockStyle.Top,MaxLength=10,UseSystemPasswordChar=true,AccessibleName=I18n.Get("Device PIN", "6f48ddd8bb25")};
        var submit=MainWindow.Button(I18n.Get("Confirmation", "15b63b4de303"),true);submit.Dock=DockStyle.Bottom;submit.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([pin,submit]);dialog.AcceptButton=submit;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string value=pin.Text;pin.Clear();
        await Send("output-pin",[output.Id],pin:value);
    }
    private async Task Send(string action,string[]? ids=null,int? value=null,bool? enabled=null,string? choice=null,string? confirm=null,string? pin=null)
    {
        if(view==null)throw new FormatException(I18n.Get("Load OwnTone first.", "6c3b45f60537"));
        if(confirm!=null && MessageBox.Show(this,confirm,"OwnTone",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        status.Text=I18n.Get("OwnTone action is carried out …", "2e0f1a7bf742");
        var receipt=await engine.ControlOwnTone(new(name,view.Revision,action,route,ids,value,enabled,choice,true),pin,lifetime.Token);
        if(IsDisposed || LocalSessionGuard.Covered)return;
        if(receipt.View!=null)Render(receipt.View);else view=null;
        status.Text=receipt.Issue??I18n.Get("OwnTone action is executed.", "11cc454a852d");
    }
}
