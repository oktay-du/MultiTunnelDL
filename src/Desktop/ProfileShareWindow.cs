using MultiTunnelDL.Core;
using QRCoder;

internal sealed class ProfileShareWindow : Form
{
    private readonly TextBox password = MainWindow.Editor("");
    private readonly TextBox confirm = MainWindow.Editor("");
    private readonly PictureBox picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label result = new() { AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, MaximumSize = new(270, 0) };
    private string? encrypted;

    public ProfileShareWindow(Engine engine, string id) : this(engine, [id]) { }

    public ProfileShareWindow(Engine engine, string[] ids, string? groupName = null)
    {
        var export = engine.ExportProfiles(ids, groupName);
        ServicesWindow.Style(this, I18n.Get("Sharing tunnel profiles", "4abe9f12a14a"), new Size(830, 465));
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(16), ColumnCount = 2, RowCount = 5 };
        root.ColumnStyles.Add(new(SizeType.Percent, 56));
        root.ColumnStyles.Add(new(SizeType.Percent, 44));
        root.RowStyles.Add(new(SizeType.Absolute, 34));
        root.RowStyles.Add(new(SizeType.Absolute, 66));
        root.RowStyles.Add(new(SizeType.Absolute, 66));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 84));
        var name = MainWindow.MakeLabel(export.Name, ForeColor);
        name.AutoEllipsis = true;
        name.MaximumSize = new(650, 32);
        root.Controls.Add(name, 0, 0);
        root.SetColumnSpan(name, 2);
        foreach (var entry in new[] { password, confirm })
        {
            entry.UseSystemPasswordChar = true;
            entry.MaxLength = 512;
        }
        root.Controls.Add(Field(I18n.Get("Opening password", "9c7431bd3d0f"), password), 0, 1);
        root.Controls.Add(Field(I18n.Get("Repeat the password", "9288852600c0"), confirm), 0, 2);
        root.Controls.Add(picture, 1, 1);
        root.SetRowSpan(picture, 3);
        var instructions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var protect = new CheckBox { Text = I18n.Get("Encrypt with Open Password", "b5490936d20d"), Checked = true, AutoSize = true };
        protect.CheckedChanged += (_, _) => { password.Enabled = confirm.Enabled = protect.Checked; };
        instructions.Controls.Add(protect);
        instructions.Controls.Add(Note(I18n.Get("The release contains the access data of the selected profiles.", "414ee4a66d02")));
        instructions.Controls.Add(result);
        root.Controls.Add(instructions, 0, 3);
        var actions = MainWindow.Toolbar();
        actions.WrapContents = true;
        var make = MainWindow.Button(I18n.Get("Create a release", "f039050571e8"), true);
        var copy = MainWindow.Button(I18n.Get("Copy text", "572cb2041d35"));
        var save = MainWindow.Button(I18n.Get("Store file …", "4d985209be67"));
        var saveQr = MainWindow.Button(I18n.Get("QR as PNG …", "ccb1253a88a6"));
        var print = MainWindow.Button(I18n.Get("QR Printing …", "3dd0285f28bf"));
        var email = MainWindow.Button(I18n.Get("Draft e-mail …", "bc0d60abfe54"));
        copy.Enabled = save.Enabled = saveQr.Enabled = print.Enabled = email.Enabled = false;
        actions.Controls.AddRange([make, copy, save, saveQr, print, email]);
        root.Controls.Add(actions, 0, 4);
        root.SetColumnSpan(actions, 2);
        Controls.Add(root);
        make.Click += (_, _) => Safe(() =>
        {
            encrypted = null;
            copy.Enabled = save.Enabled = saveQr.Enabled = print.Enabled = email.Enabled = false;
            ClearPicture();
            if (protect.Checked && password.Text != confirm.Text) throw new FormatException(I18n.Get("The two passwords do not match.", "882cf5fbabc7"));
            if (!protect.Checked && MessageBox.Show(this, "Prepare access data for release without password protection?",
                "Share", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            encrypted = protect.Checked ? engine.ProtectExport(export, password.Text) : export.Text;
            password.Clear();
            confirm.Clear();
            if (encrypted.Length <= 1250)
            {
                using var data = QRCodeGenerator.GenerateQrCode(encrypted, QRCodeGenerator.ECCLevel.M);
                using var png = new PngByteQRCode(data);
                using var stream = new MemoryStream(png.GetGraphic(6));
                using var bitmap = Image.FromStream(stream);
                picture.Image = new Bitmap(bitmap);
            }
            result.Text = picture.Image is null ? I18n.Get("Profile is too large for a single QR code. Use text or file.", "6c32e8bec06a") :
                $"{I18n.Get("QR code ready ·", "511f11b851dc")} {encrypted.Length:N0} {I18n.Get("Characteristics", "e6a8d073a526")}";
            copy.Enabled = save.Enabled = true;
            saveQr.Enabled = print.Enabled = picture.Image is not null;
            email.Enabled = protect.Checked && encrypted.Length <= 1150;
        });
        copy.Click += (_, _) => Safe(() => { if (encrypted is not null) Clipboard.SetText(encrypted); });
        email.Click += (_, _) => Safe(() =>
        {
            if (encrypted is null || !encrypted.StartsWith("MTDL1:", StringComparison.Ordinal)) return;
            var body = Uri.EscapeDataString("Protected MultiTunnelDL release:\r\n\r\n" + encrypted);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                I18n.Get("mailto:?subject=MultiTunnelDL release&body=", "5761222a5e5b") + body) { UseShellExecute = true });
        });
        save.Click += (_, _) => Safe(() =>
        {
            if (encrypted is null) return;
            var extension = encrypted.StartsWith("MTDL1:", StringComparison.Ordinal) ? ".mtprofile" : export.Extension;
            using var dialog = new SaveFileDialog { FileName = "Tunnelprofile" + extension, DefaultExt = extension.TrimStart('.'),
                Filter = $"Tunnel profile|*{extension}" };
            if (dialog.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dialog.FileName, encrypted);
        });
        saveQr.Click += (_, _) => Safe(() =>
        {
            if (picture.Image is not { } image) return;
            using var dialog = new SaveFileDialog { FileName = "Tunnelprofile.png", DefaultExt = "png", Filter = "PNG|*.png" };
            if (dialog.ShowDialog(this) == DialogResult.OK) image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
        });
        print.Click += (_, _) => Safe(() =>
        {
            if (picture.Image is not { } image) return;
            using var document = new System.Drawing.Printing.PrintDocument { DocumentName = "MultiTunnelDL QR" };
            document.PrintPage += (_, page) =>
            {
                var size = Math.Min(260, Math.Min(page.MarginBounds.Width, page.MarginBounds.Height));
                page.Graphics?.DrawImage(image, new Rectangle(page.MarginBounds.Location, new Size(size, size)));
            };
            using var dialog = new PrintDialog { Document = document, UseEXDialog = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) document.Print();
        });
        FormClosed += (_, _) => ClearPicture();
    }

    private void ClearPicture()
    {
        var old = picture.Image;
        picture.Image = null;
        old?.Dispose();
    }
    private static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new(360, 0) };
    private static Control Field(string text, TextBox box)
    {
        box.Dock = DockStyle.Top;
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new(0, 2, 12, 8) };
        panel.Controls.Add(box);
        panel.Controls.Add(new Label { Dock = DockStyle.Top, Text = text, Height = 25 });
        return panel;
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) { result.Text = I18n.Display(error.Message); }
    }
}
