using MultiTunnelDL.Core;

internal sealed class Ed2kFileWindow : Form
{
    internal Ed2kFileWindow()
    {
        ServicesWindow.Style(this, "MultiTunnelDL · eD2k-Dateilink", new Size(700, 340));
        var grid = ServicesWindow.Grid(this, 7);
        var file = MainWindow.Editor("");
        file.AccessibleName = I18n.Get("Local file", "1f4c4343d60b");
        var input = MainWindow.Editor("");
        input.PlaceholderText = I18n.Get("Optionally insert an eD2k file link for comparison", "84183df45ae4");
        var output = MainWindow.Editor("", multiline: true);
        output.ReadOnly = true;
        output.AccessibleName = I18n.Get("Created eD2k file link", "0801e100ca2a");
        var choose = MainWindow.Button(I18n.Get("Select the file …", "de42adcfe907"));
        var calculate = MainWindow.Button(I18n.Get("Calculate the checksum", "acc1272172c9"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel calculation", "b4c1b411ad49"));
        var copy = MainWindow.Button(I18n.Get("Copy link", "6a752b442eff"));
        var status = MainWindow.MakeLabel(I18n.Get("Calculates the eD2k hash of a local file.", "dbda054064b4"), DesktopAppearance.Current.Muted);
        status.MaximumSize = new Size(630, 0);
        var actions = MainWindow.Toolbar();
        actions.Controls.AddRange([calculate, cancel, copy]);
        grid.Controls.Add(choose, 1, 0);
        ServicesWindow.Row(grid, "Dateipfad", file, 1);
        ServicesWindow.Row(grid, "Vergleichslink", input, 2);
        grid.RowStyles[3] = new(SizeType.Absolute, 70);
        ServicesWindow.Row(grid, I18n.Get("Calculated link", "03ce322a4a3b"), output, 3);
        grid.Controls.Add(status, 0, 4);
        grid.SetColumnSpan(status, 2);
        grid.Controls.Add(actions, 0, 5);
        grid.SetColumnSpan(actions, 2);
        cancel.Enabled = copy.Enabled = false;
        CancellationTokenSource? operation = null;
        FormClosing += (_, _) => operation?.Cancel();
        choose.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) file.Text = dialog.FileName;
        };
        cancel.Click += (_, _) => operation?.Cancel();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(output.Text); }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = I18n.Get("The intermediate storage is currently occupied.", "121a293ddca4"); }
        };
        calculate.Click += async (_, _) =>
        {
            operation = new CancellationTokenSource();
            calculate.Enabled = choose.Enabled = copy.Enabled = file.Enabled = input.Enabled = false;
            cancel.Enabled = true;
            output.Clear();
            status.Text = I18n.Get("The file is checked …", "2f6638bbac62");
            try
            {
                var result = await Ed2kFile.Read(file.Text.Trim(), input.Text, operation.Token);
                if (IsDisposed) return;
                output.Text = result.Link;
                copy.Enabled = true;
                status.Text = result.Matches switch
                {
                    true => I18n.Get("File size and eD2k hash match.", "2bc90ec268d9"),
                    false => I18n.Get("File size or eD2k hash does not match the comparison link.", "d8aec4a84b27"),
                    _ => $"{result.Size:N0} {I18n.Get("Bytes · eD2k link created.", "909d00ed8641")}"
                };
            }
            catch (OperationCanceledException) { if (!IsDisposed) status.Text = I18n.Get("Calculation aborted.", "40793ca2c0fd"); }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                operation.Dispose();
                operation = null;
                if (!IsDisposed)
                {
                    calculate.Enabled = choose.Enabled = file.Enabled = input.Enabled = true;
                    cancel.Enabled = false;
                }
            }
        };
    }
}
