namespace MultiTunnelDL.Core;

public sealed record ProfileImportGrouping(string? Group, bool Individual, Dictionary<string, bool> FreeByFile);

public sealed partial class Engine
{
    public void SetProfileTier(string[] ids, bool free)
    {
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        lock (gate)
        {
            var changed = state.Profiles.Where(profile => selected.Contains(profile.Id))
                .Select(profile => (Profile: profile, profile.FreeTier, profile.QuotaReserve)).ToArray();
            foreach (var item in changed)
            {
                item.Profile.FreeTier = free;
            }
            try { Storage.Save(state); }
            catch
            {
                foreach (var item in changed)
                    (item.Profile.FreeTier, item.Profile.QuotaReserve) = (item.FreeTier, item.QuotaReserve);
                throw;
            }
        }
    }
}
