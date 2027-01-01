using System.Net;

namespace MultiTunnelDL.Core;

public sealed record PeerIngressCheck(string Status, string? Address, int? Port, bool Confirmed);

public sealed partial class Engine
{
    public async Task<PeerIngressCheck> CheckIncomingPeer(string id, string? observer, CancellationToken token)
    {
        if (observer == id)
        {
            throw new FormatException(I18n.Diagnostic("Select a second connection for the cross-rehearsal.", "4ca41cb9a544"));
        }
        var (key, lease) = BorrowAssignedRoute(id);
        try
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(25L));
            Transport route = await lease.Transport.WaitAsync(deadline.Token);
            if (!IPAddress.TryParse(await ReadIntakeExit(route, deadline.Token), out var exit) || !IsPublicTrackerAddress(exit))
            {
                return new PeerIngressCheck("Public exit of the route could not be confirmed.", null, null, Confirmed: false);
            }
            PeerIngressCheck result;
            await using (var binding = await route.BindTorrentPeer(exit, deadline.Token))
            {
                if (binding is null)
                {
                    result = new PeerIngressCheck("The selected route does not provide a SOCKS5 BIND path.", null, null, Confirmed: false);
                }
                else
                {
                    IPEndPoint address = binding.PublicEndPoint;
                    if (observer == null)
                    {
                        result = new PeerIngressCheck("The proxy reports a public port, and a second route can check the entrance.", address.Address.ToString(), address.Port, Confirmed: false);
                    }
                    else
                    {
                        var (otherKey, otherLease) = BorrowAssignedRoute(observer);
                        try
                        {
                            Transport other = await otherLease.Transport.WaitAsync(deadline.Token);
                            if (!IPAddress.TryParse(await ReadIntakeExit(other, deadline.Token), out var address2) || !IsPublicTrackerAddress(address2) || address2.Equals(exit))
                            {
                                result = new PeerIngressCheck("The counter-test requires a different public starting IP.", address.Address.ToString(), address.Port, Confirmed: false);
                            }
                            else
                            {
                                await Torrent.ProveIncomingPeer(binding.Accept, other, address, deadline.Token);
                                result = new PeerIngressCheck("Incoming BitTorrent peer confirmed via a second public IP (handshake and verified data block).", address.Address.ToString(), address.Port, Confirmed: true);
                            }
                        }
                        finally
                        {
                            Return(otherKey, otherLease);
                        }
                    }
                }
            }
            return result;
        }
        finally
        {
            Return(key, lease);
        }
    }
}
