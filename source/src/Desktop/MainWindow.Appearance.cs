using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private AccentButton IconAction(string label, string glyph)
    {
        var button = Button(label);
        Decorate(button, glyph);
        button.IconOnly = true;
        button.AutoSize = false;
        button.Size = new(43, 40);
        return button;
    }

    private void Decorate(Button button, string glyph)
    {
        if (button is not AccentButton action) return;
        action.Glyph = glyph;
        action.AccessibleName = button.Text;
        actionTips.SetToolTip(action, button.Text);
    }

    // Several palette roles share one system colour in high contrast. Remember the
    // original roles so toggling contrast off restores distinct surfaces and ink.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control,PalettePair> originalColors=new();
    sealed record PalettePair(Color Background,Color Foreground,DesktopAppearance Theme);
    private void SetAppearance(DesktopAppearance appearance) => Safe(() =>
    {
        var previous = DesktopAppearance.Current;
        if (previous == appearance) return;
        if(!previous.Contrast && appearance.Contrast)Snapshot(this);
        DesktopAppearance.Save(appearance);
        controller?.Update();
        updateNavigation?.Invoke();
        Recolor(this);
        dhtNodes.LinkColor = Muted;
        dhtNodes.ActiveLinkColor = Accent;
        DesktopAppearance.ApplyCaption(this);
        Invalidate(invalidateChildren: true);

        void Snapshot(Control control)
        {
            originalColors.AddOrUpdate(control,new PalettePair(control.BackColor,control.ForeColor,previous));
            foreach(Control child in control.Controls)Snapshot(child);
        }
        void Recolor(Control control)
        {
            PalettePair? saved=null;
            if(previous.Contrast && !appearance.Contrast && originalColors.TryGetValue(control,out saved))
                originalColors.Remove(control);
            if (control is not Label { BackColor.IsEmpty: true })
            {
                var previousBackground = control.BackColor;
                var next = saved==null?Map(previousBackground):Map(saved.Background,saved.Theme);
                if (previousBackground != next) control.BackColor = next;
            }
            var previousForeground = control.ForeColor;
            var foreground = saved==null?Map(previousForeground):Map(saved.Foreground,saved.Theme);
            if (previousForeground != foreground) control.ForeColor = foreground;
            if (control is AccentButton button) button.FlatAppearance.BorderColor = button.Primary ? Accent : Border;
            if (control is ListView list)
            {
                foreach (ListViewItem item in list.Items)
                {
                    item.BackColor = Map(item.BackColor);
                    item.ForeColor = Map(item.ForeColor);
                    foreach (ListViewItem.ListViewSubItem subItem in item.SubItems)
                    {
                        subItem.BackColor = Map(subItem.BackColor);
                        subItem.ForeColor = Map(subItem.ForeColor);
                    }
                }
            }
            foreach (Control child in control.Controls) Recolor(child);
        }

        Color Map(Color value,DesktopAppearance? palette=null)
        {
            palette??=previous;
            if (value == palette.Canvas) return appearance.Canvas;
            if (value == palette.Surface) return appearance.Surface;
            if (value == palette.Raised) return appearance.Raised;
            if (value == palette.Accent) return appearance.Accent;
            if (value == palette.Selected) return appearance.Selected;
            if (value == palette.Text) return appearance.Text;
            if (value == palette.Muted) return appearance.Muted;
            if (value == palette.Border) return appearance.Border;
            if (value == palette.Error) return appearance.Error;
            if (value == palette.Warning) return appearance.Warning;
            return value;
        }
    });

    private void ShowAppearanceDialog()=>SettingsSection(I18n.Get("Appearance", "1da7a3b4eea2"));

    private NotifyIcon? downloadNotifications;
    private NotifyIcon? programmeNotifications;
    private string? notificationJob;

    private long? noticeCursor;
    internal void HideDownloadNotices()
    {
        downloadNotifications?.Dispose();
        downloadNotifications=null;
        programmeNotifications?.Dispose();
        programmeNotifications=null;
    }

    private void ShowDueProgrammeReminders()
    {
        if(IsDisposed || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        TvReminder[] due;
        try{due=TvLibrary.TakeDueReminders(DateTimeOffset.UtcNow);}
        catch(Exception e) when(e is FormatException or IOException or UnauthorizedAccessException or
            System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException){return;}
        if(due.Length==0)return;
        if(programmeNotifications==null)
        {
            programmeNotifications=new NotifyIcon{Text=I18n.Get("MultiTunnelDL · Program", "f3313f7b8172"),Icon=SystemIcons.Application,Visible=true};
            programmeNotifications.BalloonTipClicked+=(_,_)=>OpenProgrammeReminders();
            programmeNotifications.DoubleClick+=(_,_)=>OpenProgrammeReminders();
        }
        // The desktop notification never includes a private programme title.
        programmeNotifications.ShowBalloonTip(8000,I18n.Get("MultiTunnelDL · Program Reminder", "14207af0cef9"),
            due.Length==1?I18n.Get("A pre-registered program will start soon or is already running.", "a7643729414d"):$"{due.Length} {I18n.Get("Pre-registered shipments will start soon or are already running.", "6e8696a81d93")}",
            ToolTipIcon.Info);
    }

    private void OpenProgrammeReminders()
    {
        if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        Safe(()=>{
            if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
            using var theater=new TheaterWindow(engine,remindersOnOpen:true);
            theater.ShowDialog(this);
        });
    }

    private void NotifyCompletedDownloads(EngineView? old, EngineView current)
    {
        var preferences=DesktopAppearance.Current;
        long latest=engine.TaskEvents(long.MaxValue,1).Latest;
        if(LocalSessionGuard.Covered){noticeCursor=latest;return;}
        if(!preferences.DownloadNotifications || old==null || !noticeCursor.HasValue)
        {
            noticeCursor=latest;
            if(!preferences.DownloadNotifications)
            {
                downloadNotifications?.Dispose();
                downloadNotifications=null;
            }
            return;
        }
        if(noticeCursor==latest)return;
        var batch=engine.PendingNotices(noticeCursor.Value,DateTimeOffset.Now);
        noticeCursor=batch.Cursor;
        var groups=batch.Groups.Where(g=>g.Kind switch
        {
            "finished"=>preferences.NotifyFinished, "failed"=>preferences.NotifyFailed,
            "conflict"=>preferences.NotifyConflict, _=>true
        }).ToArray();
        if(groups.Length==0)return;
        if(downloadNotifications==null)
        {
            downloadNotifications=new NotifyIcon { Text="MultiTunnelDL", Icon=SystemIcons.Application, Visible=true };
            downloadNotifications.BalloonTipClicked+=(_,_)=>OpenNoticeCenter();
            downloadNotifications.DoubleClick+=(_,_)=>OpenNoticeCenter();
        }
        string detail=string.Join(" · ",groups.Select(g=>$"{g.Count} × {Engine.NoticeLabel(g.Kind)}"));
        if(groups is [{TaskId: {} id}] && preferences.NotifyFileNames &&
            current.Jobs.FirstOrDefault(j=>j.Id==id) is {} job &&
            !string.Equals(Engine.TaskCategory(job), "Eroticism / Pornography (18+)",StringComparison.OrdinalIgnoreCase))
            detail=Path.GetFileName(job.File)+" · "+detail;
        if(detail.Length>240)detail=detail[..237]+"…";
        downloadNotifications.ShowBalloonTip(3800,I18n.Get("MultiTunnelDL · Events", "c728f033938b"),detail,
            groups.Any(g=>g.Kind is "failed" or "conflict" or "vpn-lost" or "missing-source" or "archive-error")?ToolTipIcon.Warning:ToolTipIcon.Info);
    }

    private void OpenNoticeCenter()
    {
        if(IsDisposed || !Enabled || LocalSessionGuard.Covered)return;
        Safe(()=>{
            if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
            SettingsSection(I18n.Get("Notifications", "f7205df4f1e2"));
        });
    }

    private void ShowNotificationDownload()
    {
        if (IsDisposed) return;
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (notificationJob is { } completed && current?.Jobs.Any(job => job.Id == completed && DownloadDisplayStatus(job) == "Finished") == true)
        {
            publishingNav?.PerformClick();
            RefreshLibraryViewOptions(null);
            if (libraryView.SelectedItem is LibraryView all) ApplyLibraryView(all);
            if (publishingRows?.Items[completed] is { } publication)
            {
                SelectListItems(publishingRows, false);
                publication.Selected = publication.Focused = true;
                publication.EnsureVisible();
                publishingRows.Focus();
            }
            Activate();
            return;
        }
        ShowPage(false);
        taskFilter = 0;
        taskSearch.Clear();
        RefreshView();
        if (notificationJob is { } id && jobs.Items[id] is { } row)
        {
            SelectListItems(jobs, false);
            row.Selected = row.Focused = true;
            row.EnsureVisible();
            jobs.Focus();
        }
        Activate();
    }
}

// WinForms still uses the drop-down handle after Closed, while finishing the
// item click. Release a single-use menu on the next turn of the UI thread.
internal sealed class OneShotMenu : ContextMenuStrip
{
    protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
    {
        base.OnClosed(e);
        if (IsHandleCreated && !Disposing && !IsDisposed)
            BeginInvoke((Action)Dispose);
    }
}

internal sealed class AppearanceMenuRenderer() : ToolStripProfessionalRenderer(new AppearanceMenuColors())
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        if(e.ToolStrip is StatusStrip or ToolStripDropDown){
            e.Graphics.Clear(DesktopAppearance.Current.Surface);
            return;
        }
        base.OnRenderToolStripBackground(e);
    }
    protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e)
    {
        var theme=DesktopAppearance.Current;
        using var fill=new SolidBrush(e.Item.Selected||e.Item.Pressed?theme.Selected:theme.Surface);
        e.Graphics.FillRectangle(fill,new Rectangle(Point.Empty,e.Item.Size));
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e){
        e.ArrowColor=DesktopAppearance.Current.Accent;
        base.OnRenderArrow(e);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
        var t=DesktopAppearance.Current;
        using var brush=new SolidBrush(e.Item.Selected?t.Selected:t.Surface);
        e.Graphics.FillRectangle(brush,new Rectangle(Point.Empty,e.Item.Size));
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var style = DesktopAppearance.Current;
        e.TextColor = !e.Item.Enabled ? style.Muted : e.Item.Selected ? style.Accent : style.Text;
        base.OnRenderItemText(e);
    }

    private sealed class AppearanceMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => DesktopAppearance.Current.Surface;
        public override Color ImageMarginGradientBegin => DesktopAppearance.Current.Surface;
        public override Color ImageMarginGradientMiddle => DesktopAppearance.Current.Surface;
        public override Color ImageMarginGradientEnd => DesktopAppearance.Current.Surface;
        public override Color MenuItemSelected => DesktopAppearance.Current.Selected;
        public override Color MenuItemBorder => DesktopAppearance.Current.Border;
        public override Color MenuBorder => DesktopAppearance.Current.Border;
        public override Color SeparatorDark => DesktopAppearance.Current.Border;
        public override Color SeparatorLight => DesktopAppearance.Current.Surface;
    }
}
