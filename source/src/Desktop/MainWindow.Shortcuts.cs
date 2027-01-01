internal sealed partial class MainWindow
{
    private bool HandleListShortcut(KeyEventArgs key)
    {
        if (!downloads.Visible && !routes.Visible)return false;
        var filter = routes.Visible ? tunnelFilter : taskSearch;
        var list = routes.Visible ? profiles : jobs;
        bool inFilter=filter.ContainsFocus;
        if(!inFilter && !list.ContainsFocus && KeyboardCommands.Editing(this))return false;
        string? action=KeyboardCommands.Resolve("lists",key.KeyData,inFilter);
        if(action=="filter")
        {
            filter.Select();
            filter.SelectAll();
            return true;
        }
        if(inFilter && key.KeyData==Keys.Escape)
        {
            if(filter.TextLength>0)filter.Clear();
            else list.Select();
            return true;
        }
        if(action is "previous-match" or "next-match")
        {
            if(!KeyboardCommands.Cycle(list,action=="previous-match"))Report(I18n.Get("No visible hits.", "9503dc1ad59d"));
            return true;
        }
        if(!list.Focused)return false;
        switch(action)
        {
            case "all":
                SelectListItems(list, true);
                return true;
            case "clear" when list.SelectedItems.Count > 0:
                SelectListItems(list, false);
                return true;
            case "refresh":
                RefreshView();
                return true;
            case "paste":
                if (list == profiles) ImportText();
                else AddLinks();
                return true;
            case "copy" when list == profiles:
                ExportProfile(saveToFile:false,native:false);
                return true;
            case "copy" when list == jobs:
                var ids = jobs.SelectedItems.Cast<ListViewItem>().Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
                var links = current?.Jobs.Where(job => ids.Contains(job.Id) && Uri.TryCreate(job.Url, UriKind.Absolute, out var link) &&
                    link.Scheme is "http" or "https" or "ftp" or "ftps" or "ftpes" or "ftpsi" or "magnet" or "ed2k").Select(job => job.Url).ToArray();
                if (links is { Length: > 0 }) Safe(() => Clipboard.SetText(string.Join(Environment.NewLine, links)));
                return true;
            case "inspect" when Selected(list) is string id:
                if (list == profiles) ShowRouteUsage(id);
                else if (id.StartsWith("app:", StringComparison.Ordinal)) AppAction(remove: false);
                else ShowTaskDetails(id);
                return true;
            case "rename" or "properties" when list == jobs &&
                Selected(jobs) is string jobId && !jobId.StartsWith("app:", StringComparison.Ordinal):
                using (var dialog = new TaskPropertiesWindow(engine, jobId))
                {
                    dialog.ShowDialog(this);
                    RefreshView();
                }
                return true;
            case "rename" when list == profiles && Selected(profiles) is string routeId:
                RenameTunnel(routeId);
                return true;
            case "properties" when list == profiles && Selected(profiles) is string routeId:
                ShowRouteUsage(routeId);
                return true;
            case "remove" when list.SelectedItems.Count > 0:
                ConfirmListRemoval(list);
                return true;
            case "menu" when list.ContextMenuStrip is { } menu:
                var item = list.FocusedItem ?? (list.SelectedItems.Count > 0 ? list.SelectedItems[0] : null);
                var point = item is { } selected ? new Point(Math.Max(8, selected.Bounds.Left + 8), selected.Bounds.Bottom)
                    : new Point(12, 25);
                menu.Show(list, point);
                return true;
            default:
                return false;
        }
    }

    private void RenameTunnel(string id) => Safe(() =>
    {
        if (current?.Profiles.FirstOrDefault(profile => profile.Id == id) is not { } profile) return;
        var name = Prompt(I18n.Get("Rename tunnel profile", "449c18cd8446"), I18n.Get("New name for the saved profile", "8b88517622bb"), profile.Name, false);
        if (name is null || name.Trim() == profile.Name) return;
        var renamed = engine.RenameProfile(id, name);
        RefreshView();
        Report($"{I18n.Get("Tunnel profile in ‘", "a0380ce8b02f")}{renamed.Name}{I18n.Get("‘Renamed.", "14e415d141e1")}");
    });

    private static void SelectListItems(ListView list, bool selected)
    {
        list.BeginUpdate();
        try
        {
            foreach (ListViewItem item in list.Items)
                item.Selected = selected;
        }
        finally { list.EndUpdate(); }
    }

    private static void SelectContextRow(ListView list, MouseEventArgs args)
    {
        if (args.Button != MouseButtons.Right || list.HitTest(args.Location).Item is not { } item) return;
        if (!item.Selected)
        {
            SelectListItems(list, false);
            item.Selected = true;
        }
        item.Focused = true;
    }

    private void ConfirmListRemoval(ListView list)
    {
        var ids = list.SelectedItems.Cast<ListViewItem>().Select(item => item.Name).Where(id => id.Length > 0).ToArray();
        if (ids.Length == 0) return;
        string kind = list == profiles ? "Tunnelprofile" : I18n.Get("List entries", "db94c5c229db");
        if (MessageBox.Show(this, $"{ids.Length} {I18n.Get("Selected", "4e68d3b149c5")} {kind} {I18n.Get("Remove?", "abca84ec5316")}", "Remove from list",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (list == jobs) { JobAction("remove"); return; }
        Safe(() =>
        {
            foreach (var id in ids) engine.ProfileAction(id, "remove");
            Report($"{ids.Length} {I18n.Get("Tunnel profiles removed.", "f1c607524366")}");
        });
    }
}
