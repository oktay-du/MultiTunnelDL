using MultiTunnelDL.Core;

internal sealed class BiglyBtChatWindow : Form
{
    private readonly CancellationTokenSource closing = new();

    internal BiglyBtChatWindow()
    {
        ServicesWindow.Style(this, "BiglyBT-Chat", new Size(690, 290));
        var layout = ServicesWindow.Grid(this, 6);
        var input = MainWindow.Editor("");
        input.MaxLength = 8192;
        input.PlaceholderText = I18n.Get("Insert chat link or enter channel names", "13df99f361bd");
        input.AccessibleName = I18n.Get("BiglyBT chat link or channel", "3148407098b3");
        var network = new ComboBox { AccessibleName = I18n.Get("Network for an input channel", "66584ab2813b"), DropDownStyle = ComboBoxStyle.DropDownList };
        network.Items.AddRange([I18n.Get("Public", "1dba46bd33a4"), "I2P"]);
        network.SelectedIndex = 0;
        var port = new NumericUpDown { Minimum = 1024, Maximum = 65535, Value = BiglyBtChat.DefaultPort, Width = 100,
            AccessibleName = I18n.Get("Local port of the current BiglyBT instance", "6f1baa98dd4f") };
        var description = MainWindow.MakeLabel(I18n.Get("Opens the channel in the running BiglyBT instance.", "b25c519eace5"), DesktopAppearance.Current.Muted);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        var tools = MainWindow.Toolbar();
        var show = MainWindow.Button(I18n.Get("Checking the channel", "7e73b5485222"));
        var copy = MainWindow.Button(I18n.Get("Copying chat link", "9ef421ee85b7"));
        var open = MainWindow.Button(I18n.Get("Opening in BiglyBT", "8580d62244ad"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.Enabled = false;
        CancellationTokenSource? pending = null;
        tools.Controls.AddRange([show, copy, open, cancel]);
        cancel.Click += (_, _) => pending?.Cancel();
        ServicesWindow.Row(layout, I18n.Get("Chatlink or channel", "e80cd8615ea1"), input, 0);
        ServicesWindow.Row(layout, I18n.Get("Network at channel name", "1586a2846cbe"), network, 1);
        ServicesWindow.Row(layout, "BiglyBT-Port", port, 2);
        layout.Controls.Add(description, 1, 3);
        layout.Controls.Add(tools, 1, 4);
        layout.Controls.Add(status, 1, 5);
        input.TextChanged += (_, _) =>
        {
            network.Enabled = pending is null && !LooksLikeLink();
            if (pending is null) status.Text = "";
        };
        network.SelectedIndexChanged += (_, _) => { if (pending is null) status.Text = ""; };
        port.ValueChanged += (_, _) => { if (pending is null) status.Text = ""; };
        show.Click += (_, _) => Describe(link =>
        {
            var preview = BiglyBtChat.Preview(link, (int)port.Value);
            status.Text = $"{preview.Network} · {preview.Channel} · Port {preview.LocalPort}";
        });
        copy.Click += (_, _) => Describe(link =>
        {
            try { Clipboard.SetText(link.ChatUri); status.Text = I18n.Get("Chatlink copied.", "b4c51d5af613"); }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = I18n.Get("The intermediate storage is currently occupied.", "121a293ddca4"); }
        });
        open.Click += async (_, _) =>
        {
            BiglyBtChatLink? selection = null;
            Describe(link => selection = link);
            if (selection is not { } target) return;
            var preview = BiglyBtChat.Preview(target, (int)port.Value);
            if (target.Network == "Public" && MessageBox.Show(this,
                "The channel is public. The running BiglyBT instance uses its own network connection.",
                "Opening BiglyBT public channel", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            pending = operation;
            input.Enabled = network.Enabled = port.Enabled = show.Enabled = copy.Enabled = open.Enabled = false;
            cancel.Enabled = true;
            status.Text = $"{I18n.Get("Transfer to the local BiglyBT port", "7d241def11ff")} {preview.LocalPort} {I18n.Get("is running …", "9fe8e2250e66")}";
            try
            {
                var response = await BiglyBtChat.Open(preview.ChatUri, preview.LocalPort, operation.Token, preview.Revision);
                if (!IsDisposed) status.Text = response.Detail;
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            { if (!IsDisposed) status.Text = I18n.Get("Aborted before the transfer.", "1c31754fd147"); }
            catch (Exception error) when (error is IOException or FormatException or System.Net.Sockets.SocketException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                pending = null;
                if (!IsDisposed)
                {
                    input.Enabled = port.Enabled = show.Enabled = copy.Enabled = open.Enabled = true;
                    network.Enabled = !LooksLikeLink();
                    cancel.Enabled = false;
                }
            }
        };
        FormClosing += (_, _) => closing.Cancel();

        bool LooksLikeLink() => input.Text.TrimStart().StartsWith("chat:", StringComparison.OrdinalIgnoreCase) ||
            input.Text.TrimStart().StartsWith("azplug:", StringComparison.OrdinalIgnoreCase);

        void Describe(Action<BiglyBtChatLink> action)
        {
            try { action(LooksLikeLink() ? BiglyBtChat.Parse(input.Text) : BiglyBtChat.Create(network.SelectedIndex == 1 ? "i2p" : "public", input.Text)); }
            catch (FormatException error) { status.Text = I18n.Display(error.Message); }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) closing.Dispose();
        base.Dispose(disposing);
    }
}
