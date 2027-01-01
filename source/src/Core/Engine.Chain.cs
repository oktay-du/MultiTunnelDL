using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public string[] ChainOptions()
    {
        lock (gate) return state.Profiles.Where(Transport.ChainStage).Select(profile => profile.Id).ToArray();
    }

    public ProfileView AddChain(string mainId, string? entryId, string? exitId, bool enabled = true)
    {
        if (string.IsNullOrWhiteSpace(mainId) || mainId == "none") throw new FormatException(I18n.Diagnostic("Choose a main profile.", "0ab7e172837e"));
        return AddOrderedChain(new[] { entryId, mainId, exitId }.Where(id => !string.IsNullOrWhiteSpace(id) && id != "none").Select(id => id!).ToArray(), enabled);
    }

    private ProfileView AddOrderedChain(string[] ids, bool enabled = true)
    {
        lock (gate)
        {
            var stages = ids.Select(id => state.Profiles.Find(profile => profile.Id == id) ??
                    throw new FormatException(I18n.Diagnostic("A selected stage is no longer present.", "9fcf518f1eeb"))).ToArray();
            Transport.ValidateChain(stages);
            foreach (var stage in stages)
            {
                var reason = Reason(stage);
                if (reason is not null) throw new IOException($"{stage.Name} · {reason}");
            }
            string name = string.Join(" → ", stages.Select(stage => stage.Name));
            var existing = state.Profiles.Find(profile => profile.Type == Transport.ChainProfileType && profile.Name == name &&
                Transport.ReadChain(profile).Select(stage => (stage.Id, stage.Data)).SequenceEqual(stages.Select(stage => (stage.Id, stage.Data))));
            if (existing is not null)
                return new(existing.Id, existing.Name, existing.Type, existing.Enabled, existing.Latency,
                    existing.Health, existing.ExitAddress, existing.BytesPerSecond);
            string id = Guid.NewGuid().ToString("N");
            var chain = new Profile(id, name, Transport.ChainProfileType, JsonSerializer.Serialize(stages.Select(stage =>
                new Profile(stage.Id, stage.Name, stage.Type, stage.Data) { Country = stage.Country }).ToArray(), Storage.Json))
                { Enabled = enabled };
            state.Profiles.Add(chain);
            Storage.Save(state);
            return new ProfileView(id, name, chain.Type, chain.Enabled, null, chain.Health, null, null);
        }
    }
}
