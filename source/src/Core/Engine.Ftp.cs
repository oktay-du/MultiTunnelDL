namespace MultiTunnelDL.Core;

public sealed record FtpLogin(string Host, int Port, string Mode, string Route, string User, string Secret, string? CertificatePin = null);
public sealed record FtpDirectoryListing(string Host, int Port, string Protocol, RouteServiceChoice Route, FtpDirectoryFile[] Files);
public sealed record FtpLoginView(string Host, int Port, string Mode, string Route, string User, string? CertificatePin = null);

public sealed partial class Engine
{
    public RouteServiceChoice[] FtpDirectoryRoutes(string address)
    {
        var uri = Ftp.Parse(address, directory: true);
        var job = FtpDirectoryProbe(uri);
        lock (gate) return IntakeOptions(job, DownloadCandidates().OfType<Profile>().ToArray(), null)
            .Select(route => new RouteServiceChoice(route.Id, route.Name)).ToArray();
    }

    public async Task<FtpDirectoryFile[]> ListFtpDirectory(string address, string route, CancellationToken token) =>
        (await InspectFtpDirectory(address, route, token)).Files;

    public async Task<FtpDirectoryListing> InspectFtpDirectory(string address, string route, CancellationToken token)
    {
        var uri = Ftp.Parse(address, directory: true);
        var job = FtpDirectoryProbe(uri);
        Lease lease;
        string key;
        CancellationTokenSource timeout;
        RouteServiceChoice selected;
        lock (gate)
        {
            var available = DownloadCandidates().OfType<Profile>().ToArray();
            var choice = IntakeOptions(job, available, null).FirstOrDefault(candidate => candidate.Id == route)
                ?? throw new IOException(I18n.Diagnostic("The FTP route is no longer available.", "151adf8310c4"));
            selected = new(choice.Id, choice.Name);
            var profile = route == DirectRoute ? null : available.First(item => item.Id == route);
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
            timeout = profile is null ? CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token, directPermission.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        }
        try
        {
            using (timeout)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                var transport = await lease.Transport.WaitAsync(timeout.Token);
                var files = await Ftp.ListDirectory(transport, uri, timeout.Token, FtpCredentials(job.Url, route));
                return new(uri.IdnHost, Ftp.Port(uri), uri.Scheme, selected, files);
            }
        }
        finally { Return(key, lease); }
    }

    private static DownloadItem FtpDirectoryProbe(Uri uri) =>
        new("", uri.AbsoluteUri + "directory-probe", uri.IdnHost) { Kind = "ftp" };

    public FtpLoginView[] FtpLogins()
    {
        lock (gate) return state.FtpLogins.Select(ViewFtpLogin).ToArray();
    }

    public FtpLoginView SaveFtpLogin(string server, string route, string user, string password, string? certificatePin = null)
    {
        var uri = Ftp.Parse(server);
        if (uri.Scheme == "ftp" || uri.Fragment.Length != 0)
            throw new FormatException(I18n.Diagnostic("Access data requires an encrypted FTPS file address.", "0b0ddbe21e79"));
        if (user.Length is < 1 or > 250 || user.Any(char.IsControl) || password.Length > 8192 || password.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("FTPS users and password must be single-line.", "9c5d4ad8c756"));
        certificatePin = certificatePin?.Trim();
        if (!string.IsNullOrEmpty(certificatePin) && (certificatePin.Length != 64 || certificatePin.Any(character => !Uri.IsHexDigit(character))))
            throw new FormatException(I18n.Diagnostic("The TLS pin is the SHA-256 fingerprint as a 64-digit hex value.", "ed45397309fa"));
        var host = uri.IdnHost;
        var port = Ftp.Port(uri);
        var mode = FtpMode(uri);
        lock (gate)
        {
            if (!state.Profiles.Any(profile => profile.Id == route && profile.Type is not ("tor" or "socks4" or "socks4a")))
                throw new FormatException(I18n.Diagnostic("Select a saved FTPS-enabled VPN or proxy profile.", "6e8045bb8d2d"));
            var old = state.FtpLogins.Find(entry => SameFtpTarget(entry, host, port, mode, route));
            var secret = password.Length > 0 ? password : old?.Secret;
            if (secret is null) throw new FormatException(I18n.Diagnostic("A new FTPS access requires a password.", "363fbd612125"));
            var entry = new FtpLogin(host, port, mode, route, user, secret,
                string.IsNullOrEmpty(certificatePin) ? null : certificatePin.ToUpperInvariant());
            if (old is null && state.FtpLogins.Count >= 100) throw new FormatException(I18n.Diagnostic("A maximum of 100 FTPS accesses is possible.", "58c1e201eb35"));
            var next = state.FtpLogins.Where(item => !ReferenceEquals(item, old)).Append(entry).ToList();
            CommitFtpLogins(next);
            return ViewFtpLogin(entry);
        }
    }

    public void RemoveFtpLogin(FtpLoginView login)
    {
        lock (gate)
            CommitFtpLogins(state.FtpLogins.Where(entry => !SameFtpTarget(entry, login.Host, login.Port, login.Mode, login.Route)).ToList());
    }

    internal FtpLogin? FtpCredentials(string link, string route)
    {
        var uri = Ftp.Parse(link);
        if (uri.Scheme == "ftp" || route == DirectRoute) return null;
        lock (gate) return state.FtpLogins.Find(entry => SameFtpTarget(entry, uri.IdnHost, Ftp.Port(uri), FtpMode(uri), route));
    }

    private void CommitFtpLogins(List<FtpLogin> next)
    {
        var previous = state.FtpLogins;
        state.FtpLogins = next;
        try { Storage.Save(state); }
        catch { state.FtpLogins = previous; throw; }
    }

    private static string FtpMode(Uri uri) => uri.Scheme == "ftpsi" ? "implicit" : "explicit";
    private static bool SameFtpTarget(FtpLogin entry, string host, int port, string mode, string route) =>
        entry.Host == host && entry.Port == port && entry.Mode == mode && entry.Route == route;
    private static FtpLoginView ViewFtpLogin(FtpLogin entry) => new(entry.Host, entry.Port, entry.Mode, entry.Route, entry.User, entry.CertificatePin);
}
