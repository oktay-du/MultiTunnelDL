using MultiTunnelDL.Core;

internal sealed class ArchivePasswordsWindow : Form
{
    public ArchivePasswordsWindow(Engine engine, bool inline = false) :
        this(I18n.Get("Archive passwords", "0f0a83c8d79a"), engine.ArchivePasswords(), engine.SaveArchivePasswords, inline) { }

    internal ArchivePasswordsWindow(DownloadDraft draft) :
        this(I18n.Get("Archive passwords · selected file", "16b85522b16d"), draft.ArchivePasswords(), draft.SetArchivePasswords, inline: false) { }

    private ArchivePasswordsWindow(string title, string[] initial, Action<IEnumerable<string>> savePasswords, bool inline)
    {
        ServicesWindow.Style(this, title, new Size(620, 365));
        var pending = initial.ToList();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(14) };
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        if(!inline){FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new(410,315);}
        Controls.Add(root);
        var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = I18n.Get("Stored passwords, hidden", "5e6406eb13f7") };
        root.Controls.Add(list, 0, 0);
        var value = MainWindow.Editor("");
        value.UseSystemPasswordChar = true;
        value.PlaceholderText = I18n.Get("New archive password", "76b5c8f2faa6");
        root.Controls.Add(value, 0, 1);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        DesktopAccess.Status(status,"archivePasswordStatus",I18n.Get("Archive passwords", "0f0a83c8d79a"));
        root.Controls.Add(status, 0, 2);
        var toolbar = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));
        var remove = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        if (!inline) CancelButton = cancel;
        else cancel.Visible = false;
        toolbar.WrapContents=true;
        toolbar.Controls.AddRange([add, remove, save, cancel]);
        list.Name="archivePasswordList";
        DesktopAccess.Identify(value,"archivePasswordValue",I18n.Get("New archive password", "76b5c8f2faa6"));
        value.AccessibleDescription=I18n.Get("With input added to the list, save takes over the list.", "aaea5c51a1be");
        add.Name="archivePasswordAdd";
        remove.Name="archivePasswordRemove";
        save.Name="archivePasswordSave";
        cancel.Name="archivePasswordCancel";
        value.KeyDown+=(_,e)=>{
            if(e.KeyData!=Keys.Enter)return;
            e.SuppressKeyPress=true;
            add.PerformClick();
        };
        value.TextChanged+=(_,_)=>{
            save.Enabled=value.TextLength==0;
            if(!save.Enabled)status.Text=I18n.Get("First add or empty the input field.", "78c5df3be0db");
            else status.Text=$"{pending.Count} {I18n.Get("Entries in the list.", "5e28bb97dd3c")}";
        };
        root.Controls.Add(toolbar, 0, 3);
        DesktopAccess.Reflow(this,root,list,4,list,value,toolbar);
        if(!inline)Shown+=(_,_)=>value.Focus();
        add.Click += (_, _) =>
        {
            int existing=pending.IndexOf(value.Text);
            if(existing>=0)
            {
                value.Clear();
                RefreshEntries(existing);
                status.Text=$"{I18n.Get("Already entered", "c91ba8a875f8")} {existing+1} vorhanden.";
                value.Focus();
                return;
            }
            if (value.TextLength is < 1 or > 512 || value.Text.Any(char.IsControl) || pending.Count >= 30)
            {
                status.Text = I18n.Get("Up to 30 passwords with 1 to 512 characters each.", "88b08b68de3d");
                return;
            }
            pending.Add(value.Text);
            value.Clear();
            RefreshEntries(pending.Count - 1);
            status.Text=$"{I18n.Get("Entry", "99b9259f15b1")} {pending.Count} {I18n.Get("Save takes over the list.", "6fc3381a5d13")}";
            value.Focus();
        };
        remove.Click += (_, _) =>
        {
            int index = list.SelectedIndex;
            if (index < 0) return;
            pending.RemoveAt(index);
            RefreshEntries(Math.Min(index, pending.Count - 1));
            status.Text=$"{I18n.Get("Entry removed.", "131a8a78dc7c")} {pending.Count} {I18n.Get("Records. Save takes over the list.", "5d44a9bd1d64")}";
            if(pending.Count>0)list.Focus();else value.Focus();
        };
        list.SelectedIndexChanged += (_, _) => remove.Enabled = list.SelectedIndex >= 0;
        save.Click += (_, _) =>
        {
            try
            {
                savePasswords(pending);
                if (inline) status.Text = I18n.Get("Password list stored.", "f96443305d8f");
                else DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException
                or System.Security.Cryptography.CryptographicException or InvalidOperationException or ArgumentException)
            { status.Text = I18n.Get("Save failed. Check the input and write access to your profile.", "c3651aa33bc1"); }
        };
        RefreshEntries(-1);
        status.Text=$"{pending.Count} {I18n.Get("Entries. Adds input, save takes over the list.", "9e30a164a378")}";

        void RefreshEntries(int index)
        {
            list.Items.Clear();
            list.Items.AddRange(pending.Select((_, order) => $"{I18n.Get("Password", "a36c101570cc")} {order + 1}   ••••••••").ToArray());
            list.SelectedIndex = index;
            remove.Enabled = index >= 0;
        }
    }
}
