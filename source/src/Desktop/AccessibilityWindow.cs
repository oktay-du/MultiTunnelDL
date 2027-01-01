internal sealed class AccessibilityWindow : Form
{
    private static readonly int[] sizes=[100,125,150,200];
    private readonly ComboBox text=Choice("uiScale",I18n.Get("Text size in dialogues", "3666e8350e52"));
    private readonly ComboBox captions=Choice("subtitleScale",I18n.Get("Size of text tracks in the player", "ca1b87373646"));
    private readonly CheckBox contrast=new(){AutoSize=true,Text=I18n.Get("High contrast", "925d7dad2119")};
    private readonly CheckBox focus=new(){AutoSize=true,Text=I18n.Get("Highlighting Keyboard Focus Clearly", "568d24b52b02")};
    private readonly CheckBox motion=new(){AutoSize=true,Text=I18n.Get("Reducing movement", "0a9e37ab8f9d")};
    private readonly CheckBox touch=new(){AutoSize=true,Text=I18n.Get("Larger buttons for touch and pen", "59c32c149bec")};
    private readonly CheckBox controller=new(){AutoSize=true,Text=I18n.Get("Use controller for operation (XInput)", "047bf3340fac")};
    private readonly Label sample=new(){Dock=DockStyle.Fill,Text=I18n.Get("Subtitles and lyrics", "7141ea0a0695"),TextAlign=ContentAlignment.MiddleCenter};
    private Font? preview;
    private static ComboBox Choice(string id,string title)
    {
        var box=new ComboBox{Width=145,Name=id,AccessibleName=title,DropDownStyle=ComboBoxStyle.DropDownList};
        box.Items.AddRange(sizes.Select(v=>(object)(v+" %")).ToArray());
        return box;
    }

    internal AccessibilityWindow(Action<DesktopAppearance>? apply=null)
    {
        ServicesWindow.Style(this,I18n.Get("Accessibility", "4e0b1087084f"),new Size(680,640));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(450,360);
        var current=DesktopAppearance.Current;
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=1,RowCount=11};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<11;i++)root.RowStyles.Add(i==7?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.AutoSize));
        Controls.Add(root);
        void AddField(ComboBox field,int row)
        {
            var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=row};
            bar.Controls.AddRange([new Label{Text=field.AccessibleName,AutoSize=true,Padding=new Padding(0,6,8,0)},field]);
            root.Controls.Add(bar,0,row);
        }
        AddField(text,0);AddField(captions,1);
        text.SelectedIndex=Array.IndexOf(sizes,current.TextPercent);
        captions.SelectedIndex=Array.IndexOf(sizes,current.CaptionPercent);
        contrast.Checked=current.StrongContrast;
        focus.Checked=current.StrongFocus;
        motion.Checked=current.ReduceMotion;
        touch.Checked=current.TouchTargets;
        controller.Checked=current.Controller;
        controller.AccessibleDescription=I18n.Get("To the left and right, switch focus, move up and down the selection. A presses, B goes back, X marks. Y opens the action search.", "439ee1a5bead");

        int index=2;
        foreach(var option in new[]{contrast,focus,motion,touch,controller})
        {
            option.TabIndex=index;
            root.Controls.Add(option,0,index++);
        }
        root.Controls.Add(sample,0,7);
        var detail=new Label{AutoSize=true,MaximumSize=new Size(610,0),
            Text=I18n.Get("Text size and touch apply in the customized dialogs. The main navigation has larger buttons in touch mode. The captions can be displayed via the menu icon. Less movement stops the waveform when playing. Controllers help in the active app window. Change focus left and right. A selects, B goes back, X is marked and Y opens the action search.", "9fa001453ace")};
        root.Controls.Add(detail,0,8);
        root.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(610,0),Text=I18n.Get("F6 changes the range, Switch+F6 goes back. Ctrl+K looks for actions. Ctrl+Shift+K opens the accessibility settings. Ctrl+Shift+I holds the message. Read aloud ... allows you to listen to the selection with a local voice.", "e4d42386d568")},0,9);
        var actions=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,TabIndex=7};
        var save=new Button{AutoSize=true,Text=I18n.Get("Save", "f6b2ff39f540"),DialogResult=DialogResult.OK};
        var cancel=new Button{AutoSize=true,Text=I18n.Get("Cancel", "f7ff1178af20"),DialogResult=DialogResult.Cancel};
        var reset=new Button{AutoSize=true,Text=I18n.Get("Standard values", "e08b720282f7")};
        contrast.Name="accessContrast";focus.Name="accessFocus";motion.Name="accessMotion";
        touch.Name="accessTouch";controller.Name="accessController";
        reset.Name="accessReset";cancel.Name="accessCancel";
        save.Name="applyAccess";
        var check=new Button{Name="accessCheck",AutoSize=true,Text=I18n.Get("Check inputs …", "b06e60cad62d")};
        check.Click+=(_,_)=>{
            using var dialog=new InputCheckWindow();
            WindowsImageOptions.ShowChild(this,dialog);
        };
        actions.Controls.AddRange([save,cancel,reset,check]);
        root.Controls.Add(actions,0,10);
        AcceptButton=save;CancelButton=cancel;
        reset.Click+=(_,_)=>{text.SelectedIndex=0;captions.SelectedIndex=1;contrast.Checked=focus.Checked=motion.Checked=touch.Checked=controller.Checked=false;};
        captions.SelectedIndexChanged+=(_,_)=>Example();
        contrast.CheckedChanged+=(_,_)=>Example();
        if(apply!=null){
            save.Visible=cancel.Visible=false;
            AcceptButton=null;CancelButton=null;
            foreach(var option in new[]{contrast,focus,motion,touch,controller})option.CheckedChanged+=(_,_)=>apply(Result);
            contrast.CheckedChanged+=(_,_)=>Example();
            text.SelectedIndexChanged+=(_,_)=>apply(Result);
            captions.SelectedIndexChanged+=(_,_)=>apply(Result);
        }
        Example();
        DesktopAccess.Dialog(this,root,new Size(660,640),text,captions,contrast,actions);
    }

    private void Example()
    {
        var previous=preview;
        preview=new Font(Font.FontFamily,10*sizes[captions.SelectedIndex]/100f,FontStyle.Bold);
        sample.Font=preview;
        sample.BackColor=contrast.Checked || SystemInformation.HighContrast?SystemColors.Window:Color.Black;
        sample.ForeColor=contrast.Checked || SystemInformation.HighContrast?SystemColors.WindowText:Color.White;
        previous?.Dispose();
    }

    internal DesktopAppearance Result=>DesktopAppearance.Current with{
        DialogScale=sizes[text.SelectedIndex],SubtitleScale=sizes[captions.SelectedIndex],
        StrongContrast=contrast.Checked,StrongFocus=focus.Checked,ReduceMotion=motion.Checked,TouchTargets=touch.Checked,Controller=controller.Checked
    };
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if(disposing){preview?.Dispose();preview=null;}
    }
}

internal sealed partial class MainWindow
{
    private void OpenAccessibility()
    {
        SettingsSection(I18n.Get("Accessibility", "4e0b1087084f"));
    }
}
