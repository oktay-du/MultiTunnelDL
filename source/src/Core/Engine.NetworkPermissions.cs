using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record NetworkPermissionChange(string Network, string Action, bool Allow);
public sealed record NetworkPermissions(string Revision, Dictionary<string,SlotCapability[]> Networks);
public sealed record NetworkPermissionUpdate(string Revision, NetworkPermissionChange[] Changes);

public sealed partial class Engine
{
    // A permission never configures a provider, opens a route, grants consent or starts a share.
    // Separate from Configure so an old settings window cannot undo a later restriction.
    private static string PermissionNetwork(string network) => network == "http" ? "https" : network;

    internal static bool NetworkPermits(Settings settings, string network, string action)
    {
        if (action == "revoke") return true;
        var locks = settings.DisabledNetworkActions;
        if (locks == null) return false;
        var prefix = PermissionNetwork(network)+"/";
        if (locks.Contains(prefix+action, StringComparer.Ordinal)) return false;
        if (action is "offer" or "export" && locks.Contains(prefix+"identity",StringComparer.Ordinal)) return false;
        if (network is "torrent" or "torrent-i2p" && action is "offer" or "fetch" && locks.Contains(prefix+"sources",StringComparer.Ordinal)) return false;
        return network!="torrent-i2p" || action!="offer" || !locks.Contains(prefix+"receive",StringComparer.Ordinal);
    }

    public bool AllowsNetworkAction(string network,string action)
    {
        lock (gate) return NetworkPermits(state.Settings,network,action);
    }

    private void RequireNetworkAction(string network, string action)
    {
        if (!AllowsNetworkAction(network,action))
            throw new IOException($"{I18n.Diagnostic("Network function blocked ·", "b32360e09108")} {PermissionNetwork(network)} / {action}{I18n.Diagnostic("Check under network functions.", "0a5b08cf93bd")}");
    }

    private static string PermissionRevision(Settings s)
    {
        var text=string.Join("\n",(s.DisabledNetworkActions??["invalid"]).Order(StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("network-actions-v1\n"+text)));
    }

    public static (string Id,string Title)[] NetworkTitles()=>[.. ContentNetworks];

    public NetworkPermissions NetworkActionSettings()
    {
        lock (gate) return new(PermissionRevision(state.Settings),SlotCapabilities());
    }

    public NetworkPermissions ChangeNetworkActions(NetworkPermissionUpdate request)
    {
        if (request?.Changes is not {Length:>0 and <=110})
            throw new FormatException(I18n.Diagnostic("Select at least one and a maximum of 110 changes.", "b270101ddf22"));
        lock (gate)
        {
            var before = NetworkActionSettings();
            if (before.Revision!=request.Revision) throw new IOException(I18n.Diagnostic("The network functions have been changed in the meantime.", "55ce8b55210d"));
            var s = state.Settings;
            var old = s.DisabledNetworkActions ?? throw new IOException(I18n.Diagnostic("Stored permissions unreadable.", "8e6926ad7605"));
            var changed = new HashSet<string>(old,StringComparer.Ordinal);
            var touched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var change in request.Changes)
            {
                if (change==null || string.IsNullOrWhiteSpace(change.Network) ||
                    !before.Networks.TryGetValue(change.Network,out var rules) ||
                    rules.FirstOrDefault(r=>r.Id==change.Action) is not { Editable:true })
                    throw new FormatException(I18n.Diagnostic("Unknown, unsupported or fixed network function.", "7bdf3bc5e529"));
                var name=change.Network+"/"+change.Action;
                if (!touched.Add(name)) throw new FormatException(I18n.Diagnostic("A network function was duplicated.", "f0fe2b245470"));
                if (change.Allow) changed.Remove(name);
                else changed.Add(name);
            }
            if (changed.SetEquals(old)) return before;

            // A new restriction governs new requests. Never claim to have revoked an active service.
            var after=s with { DisabledNetworkActions=changed.Order(StringComparer.Ordinal).ToArray() };
            var original=s with { };
            bool Block(string id,string action) => NetworkPermits(original,id,action) && !NetworkPermits(after,id,action);
            bool CloseService(string id) => Block(id,"offer") || Block(id,"receive");
            if (ed2kShareRun!=null && CloseService("ed2k") ||
                gnutellaSharing!=null && CloseService("gnutella") ||
                openNapServer!=null && CloseService("opennap") ||
                torrentSeeds.Values.Any(seed=>CloseService(seed.I2p==null?"torrent":"torrent-i2p")) ||
                legacyRooms.Any(r=>r.Value.Active && Block(r.Key==RoomNetwork.Ares?"ares":"winmx","chat")))
                throw new IOException(I18n.Diagnostic("End the affected reception, chat or seeding service before the change.", "0269b3383bf8"));
            foreach (var job in state.Jobs.Where(j=>running.ContainsKey(j.Id)))
            {
                string id=ContentNetwork(job.Kind,job.Url);
                if (Block(id,"fetch") || Block(id,"sources") || Block(id,"receive"))
                    throw new IOException(I18n.Diagnostic("Pause active transmissions in this network first.", "0e70f473ddc6"));
            }
            var oldPermits=state.SharePermits;
            var blocked=approvedShares.Values.Where(g=>Block(g.Origin.Target,"offer")).Select(g=>g.Origin.Id).ToHashSet();
            s.DisabledNetworkActions=after.DisabledNetworkActions;
            try
            {
                state.SharePermits=[..oldPermits.Where(g=>!Block(g.Origin.Target,"offer"))];
                Storage.Save(state);
            }
            catch
            {
                s.DisabledNetworkActions=old;
                state.SharePermits=oldPermits;
                throw;
            }
            foreach (var id in blocked) approvedShares.Remove(id);
            if (Block("ed2k","search")) CancelEd2kSearches();
            torrentPolicyCache=null;
            return NetworkActionSettings();
        }
    }
}
