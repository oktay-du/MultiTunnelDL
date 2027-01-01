using MultiTunnelDL.Core;

internal sealed class TorrentSeedingWindow : Form
{
    internal TorrentSeedingWindow(Engine engine, string id)
    {
        bool overlay = engine.ListTasks().Any(task => task.Id == id && task.Protocol == "torrent-i2p");
        ServicesWindow.Style(this, overlay ? "MultiTunnelDL · I2P-Seeding" : "MultiTunnelDL · Torrent-Seeding",
            overlay ? new Size(650, 300) : new Size(560, 260));
        var grid = ServicesWindow.Grid(this, overlay ? 7 : 6);
        var current = engine.TorrentSeeding(id);
        var minutes = new NumericUpDown { Minimum = 0, Maximum = 1440, Value = current.Minutes };
        var upload = new NumericUpDown { Minimum = 1, Maximum = 100000, Value = current.UploadKiB };
        var ratio = new NumericUpDown { Minimum = 0, Maximum = 10000, Value = current.RatioPercent };
        var state = MainWindow.MakeLabel("", Color.Silver);
        ServicesWindow.Row(grid, I18n.Get("Duration · 0 = from", "f487022e8edd"), minutes, 0);
        ServicesWindow.Row(grid, "Uploadlimit · KiB/s", upload, 1);
        ServicesWindow.Row(grid, I18n.Get("Upload target · % · 0 = unlimited", "efcb361bd6f9"), ratio, 2);
        ServicesWindow.Row(grid, "Status", state, 3);
        var discovery = MainWindow.MakeLabel("", Color.Silver);
        if (overlay) ServicesWindow.Row(grid, I18n.Get("I2P source reporting", "c66aab4bfabb"), discovery, 4);
        var stop = MainWindow.Button(I18n.Get("Turn off seeding", "a1793c429628"));
        if (overlay)
        {
            var buttons = MainWindow.Toolbar();
            var history = MainWindow.Button(I18n.Get("History …", "5fb2f7b7bbf3"));
            history.Click += (_, _) =>
            {
                using var window = new I2pSeedHistoryWindow(engine, id);
                window.ShowDialog(this);
            };
            buttons.Controls.AddRange([stop, history]);
            ServicesWindow.Row(grid, "", buttons, 5);
        }
        else ServicesWindow.Row(grid, "", stop, 4);
        var save = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
        ServicesWindow.Actions(this, grid, save, overlay ? 6 : 5);
        var timer = new System.Windows.Forms.Timer { Interval = 750 };
        timer.Tick += (_, _) => RefreshStatus();
        timer.Start();
        FormClosed += (_, _) => timer.Dispose();
        var closing=new CancellationTokenSource();
        FormClosed+=(_,_)=>{closing.Cancel();closing.Dispose();};
        save.Click += async (_, _) => await Apply((int)minutes.Value);
        stop.Click += async (_, _) => await Apply(0);
        RefreshStatus();

        async Task Apply(int duration)
        {
            int limit=(int)upload.Value,goal=(int)ratio.Value;
            stop.Enabled=save.Enabled=false;
            var token=closing.Token;
            try
            {
                await ReleasePrompt.Try(this,revision=>engine.ConfigureReviewedSeed(id,duration,limit,goal,revision,token));
                if(!IsDisposed){minutes.Value=duration;RefreshStatus();}
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){}
            catch(Exception error){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Error);}
            finally{if(!IsDisposed)stop.Enabled=save.Enabled=true;}
        }

        void RefreshStatus()
        {
            var latest = engine.TorrentSeeding(id);
            state.Text = latest.Detail + (latest.IncomingPort is int port ? $" · Port {port}" : "") +
                (latest.Uploaded > 0 ? $" · {latest.Uploaded / 1024d:0.#} KiB sent" : "");
            if (!overlay) return;
            discovery.Text = latest.Running
                ? string.Join(" · ", new[] { latest.I2pTrackerStatus, latest.I2pDht?.Detail,
                    latest.I2pPeerExchange is { } pex ? $"PEX · {pex.NegotiatedPeers} Peers · {pex.SentLists} sent to you · {pex.ReceivedLists} empfangen" : null }.OfType<string>())
                : latest.I2pLastRun is { } last
                    ? $"Last run {last.FinishedAt.ToLocalTime():g} · {last.Detail} · {last.ConfirmedHandshakes} Handshakes · {last.Uploaded / 1024d:0.#} KiB" +
                        (last.ListeningSince is { } start ? $" · Reception from {start.ToLocalTime():T}" : "") +
                        (last.Dht is { } publication ? $" · {publication.Detail}" : "") +
                        (last.Trackers.Count(tracker => tracker.StopCode is not null) is > 0 and var stops
                            ? $" · {last.Trackers.Count(tracker => tracker.StopCode == "confirmed")}/{stops} Certified deregistration" : "") +
                        (latest.I2pLastRunSaved == false ? (" " + I18n.Get("· Evidence in the ongoing process", "2c7a6058ea48")) : "")
                    : "";
        }
    }
}
