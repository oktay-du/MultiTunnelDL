using MultiTunnelDL.Core;

internal sealed class NzbFeedWindow : Form
{
    private readonly Engine engine;
    private readonly NzbFeedRecord? previous;
    private readonly TextBox name=new() {MaxLength=80};
    private readonly ComboBox source=new() {DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly TextBox url=new(){MaxLength=8192,UseSystemPasswordChar=true};
    private readonly TextBox include=new(){MaxLength=240};
    private readonly TextBox exclude=new(){MaxLength=240};
    private readonly NumericUpDown minutes=new(){Minimum=5,Maximum=1440};
    private readonly NumericUpDown priority=new(){Minimum=-3,Maximum=3};
    private readonly ComboBox category=new(){DropDownStyle=ComboBoxStyle.DropDown,MaxLength=64};
    private readonly CheckBox feedCategory=new(){AutoSize=true,Text=I18n.Get("Take category from the feed, if available", "7bea90ecb0c2")};
    private readonly CheckBox backlog=new(){AutoSize=true,Text=I18n.Get("Skip existing entries on first retrieval", "4b1dc6a668a9")};
    private readonly CheckBox paused=new(){AutoSize=true,Text=I18n.Get("New orders paused in a row", "30130ecef897")};
    private readonly CheckBox enabled=new(){AutoSize=true,Text=I18n.Get("Regularly retrieve and automatically line up new hits", "b0853884e42e")};
    private readonly Label notice=MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);

    internal NzbFeedWindow(Engine engine,NzbFeedRecord? previous)
    {
        this.engine=engine;
        this.previous=previous;
        ServicesWindow.Style(this,"MultiTunnelDL · NZB-Feed",new Size(815,655));
        MinimumSize=new Size(690,470);
        FormBorderStyle=FormBorderStyle.Sizable;
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,ColumnCount=2,RowCount=0,Padding=new(16)};
        body.ColumnStyles.Add(new(SizeType.Absolute,200));
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        void Row(string label,Control field)
        {
            int row=body.RowCount++;
            body.RowStyles.Add(new(SizeType.AutoSize));
            field.Margin=new(2,4,2,5);
            if(label=="")
            {
                body.Controls.Add(field,0,row);
                body.SetColumnSpan(field,2);
                return;
            }
            var caption=MainWindow.MakeLabel(label,DesktopAppearance.Current.Muted);
            caption.Anchor=AnchorStyles.Left;
            body.Controls.Add(caption,0,row);
            field.AccessibleName=label;
            if(field is not NumericUpDown)field.Dock=DockStyle.Fill;
            body.Controls.Add(field,1,row);
        }
        var template=MainWindow.Button(I18n.Get("Use NCBGet template", "5c527c386cb6"));
        var top=MainWindow.Toolbar();
        top.WrapContents=true;
        top.Controls.Add(template);
        top.Controls.Add(MainWindow.MakeLabel(I18n.Get("15 minutes · skip old stock · priority 0", "3ab0d1e5dd8d"),DesktopAppearance.Current.Muted));
        Row("",top);
        source.Items.Add(I18n.Get("Own RSS feed (HTTPS)", "dd03c3b649ac"));
        source.Items.AddRange(engine.NzbIndexers().Select(s=>s.Name).ToArray());
        var values=previous?.Settings??NzbFeedRules.Template();
        if(values.Indexer.Length!=0&&!source.Items.Contains(values.Indexer))source.Items.Add(values.Indexer);
        source.SelectedIndexChanged+=(_,_)=>url.Enabled=source.SelectedIndex==0;
        source.SelectedIndex=values.Indexer==""?0:source.Items.IndexOf(values.Indexer);
        name.Text=values.Name;
        url.Text=values.Url;
        include.Text=values.Include;
        exclude.Text=values.Exclude;
        category.Items.AddRange(ContentCategories.BuiltIn.ToArray());
        category.TextChanged+=(_,_)=>feedCategory.Enabled=category.Text.Trim().Length==0;
        Row("Name",name);
        Row(I18n.Get("Source", "0378894a522e"),source);
        Row(I18n.Get("RSS address", "638ba4f053d8"),url);
        Row(I18n.Get("All words", "750925d8b1e3"),include);
        Row(I18n.Get("None of the words", "8594c248282a"),exclude);
        Row(I18n.Get("Interval in minutes", "95a580e84dd2"),minutes);
        Row(I18n.Get("Priority (−3 to 3)", "30754bebaba5"),priority);
        Row(I18n.Get("Fixed category", "2d46a80b6d59"),category);
        Row("",feedCategory);
        Row("",backlog);
        Row("",paused);
        Row("",enabled);
        void Assign(NzbFeedOptions options)
        {
            minutes.Value=options.Minutes;
            priority.Value=options.Priority;
            category.Text=options.Category;
            feedCategory.Checked=options.CategoryFromFeed;
            backlog.Checked=options.SkipBacklog;
            paused.Checked=options.PauseNew;
            enabled.Checked=options.Enabled;
        }
        Assign(values);
        template.Click+=(_,_)=>Assign(NzbFeedRules.Template());
        var main=engine.UsenetStatus();
        var route=engine.Snapshot().Profiles.FirstOrDefault(p=>p.Id==main.RouteId);
        notice.Text=(I18n.Get("Only through the protected main server tunnel ·", "3d46bc39b556") + " ")+(route?.Name??I18n.Get("Not yet elected", "110c68e33b74"))+
            I18n.Get(". Only NZB links of the same website, without a fixed category and feed category, the NZB file decides; modified source or search words reset the hit list.", "550e000bcf16");
        notice.AutoSize=true;
        notice.MaximumSize=new Size(730,0);
        body.SizeChanged+=(_,_)=>notice.MaximumSize=new Size(Math.Max(480,body.ClientSize.Width-70),0);
        Row("",notice);
        var save=MainWindow.Button(I18n.Get("Store the rule", "65a1f361c4a6"),true);
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult=DialogResult.Cancel;
        CancelButton=cancel;
        var actions=MainWindow.Toolbar(FlowDirection.RightToLeft);
        actions.Controls.AddRange([save,cancel]);
        var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2};
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        panel.RowStyles.Add(new(SizeType.Percent,100));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        panel.Controls.Add(body,0,0);
        panel.Controls.Add(actions,0,1);
        Controls.Add(panel);
        save.Click+=(_,_)=>SaveRule();
    }

    private void SaveRule()
    {
        try
        {
            var options=new NzbFeedOptions(name.Text,source.SelectedIndex>0?source.Text:"",
                source.SelectedIndex==0?url.Text:"",include.Text,exclude.Text,(int)minutes.Value,
                backlog.Checked,paused.Checked,(int)priority.Value,category.Text,
                feedCategory.Enabled && feedCategory.Checked,enabled.Checked);
            if(options.Enabled)
            {
                var effect=options.PauseNew?I18n.Get("Single row paused", "2e8d3d167aa8"):I18n.Get("Start downloading automatically", "675e2ca7eb2d");
                var first=options.SkipBacklog?I18n.Get("At the first call, older hits are skipped.", "2285f95424b1"):I18n.Get("Existing hits are also included.", "053b89bcf768");
                if(MessageBox.Show(this,$"{effect} {I18n.Get("· up to 24 new NCBs per call.", "c30ea4e16d96")} {first}\n\nActivate the rule?",
                    "NZB-Feed",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            }
            engine.SaveNzbFeed(options,previous?.Status.Id);
            DialogResult=DialogResult.OK;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {MessageBox.Show(this,I18n.Display(error.Message),"NZB-Feed");}
    }
}
