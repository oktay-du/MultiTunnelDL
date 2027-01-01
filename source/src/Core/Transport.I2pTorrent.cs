namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    private I2pTorrentChannel? i2pTorrent;

    internal static Transport OpenI2pTorrent(I2pSettings settings) => new(Http(connect: (_, _) =>
        ValueTask.FromException<Stream>(new IOException(I18n.Diagnostic("This I2P torrent route opens only local SAM streams.", "1e59c08b90ee")))))
    {
        i2pTorrent = new(settings)
    };

    internal Task<I2pSamSession> I2pTorrentSession(CancellationToken token) =>
        (i2pTorrent ?? throw new IOException(I18n.Diagnostic("The route selected does not provide a local I2P torrent session.", "fd9f31f69ebd"))).Session(token);

    internal (string Version, string DhtState)? I2pTorrentSessionState => i2pTorrent?.ReadyState();
    internal bool I2pTorrentDhtEnabled => i2pTorrent?.DhtEnabled == true;
    internal bool I2pTorrentPeerExchange => i2pTorrent?.PeerExchange == true;

    private sealed class I2pTorrentChannel(I2pSettings settings) : IDisposable
    {
        private readonly object gate = new();
        private readonly SemaphoreSlim setup = new(1, 1);
        private readonly CancellationTokenSource stop = new();
        private I2pSamSession? open;
        private bool disposed;

        internal bool DhtEnabled => settings.DhtEnabled;
        internal bool PeerExchange => settings.PeerExchange;

        internal (string Version, string DhtState)? ReadyState()
        {
            lock (gate) return !disposed && open is { Ready: true } current ? (current.Version, current.DhtState) : null;
        }

        internal async Task<I2pSamSession> Session(CancellationToken token)
        {
            await setup.WaitAsync(token);
            try
            {
                CancellationTokenSource operation;
                lock (gate)
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    if (open is { Ready: true } current) return current;
                    open?.Dispose();
                    open = null;
                    operation = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
                }
                using (operation)
                {
                    var active = await I2pSamSession.Open(settings.SamPort, operation.Token,
                        settings.DhtEnabled ? settings.SamUdpPort : null, I2pDhtWire.Bootstrap(settings.DhtBootstrap));
                    lock (gate)
                    {
                        if (!disposed && !operation.IsCancellationRequested)
                            return open = active;
                    }
                    active.Dispose();
                    operation.Token.ThrowIfCancellationRequested();
                    throw new ObjectDisposedException(nameof(I2pTorrentChannel));
                }
            }
            finally { setup.Release(); }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                stop.Cancel();
                open?.Dispose();
                stop.Dispose();
            }
        }
    }
}
