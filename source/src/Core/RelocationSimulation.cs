namespace MultiTunnelDL.Core;

public sealed record RollbackSimulation(string Scenario, string Label, int Staged, string[] RestoredReferences,
    string[] RevertedCopies, string[] PreservedTargets, bool ReferencesRestored)
{
    public bool NeedsReview => !ReferencesRestored || PreservedTargets.Length != 0;
}

// A logical copy has an ownership receipt distinct from its contents. No filesystem or
// engine state enters the simulation. Only names relative to the package leave it.
internal static class RelocationSimulation
{
    private sealed record Copy(Guid Receipt, string Sha256);
    private sealed record Step(string Name, Copy Created);

    internal static RollbackSimulation[] Run(ContentIdentity package, CancellationToken token)
    {
        int n = package.Files.Length;
        if (!package.Package || n is < 1 or > 200) throw new FormatException(I18n.Diagnostic("Invalid packet simulation.", "1332e68b93f8"));
        int partial = (n + 1) / 2;
        return [
            Simulate(package, "cancel", "Aborted during the copying phase", partial, 0, token),
            Simulate(package, "changed", "Target content changed after copying", n, 0, token),
            Simulate(package, "replaced", "Replaced the destination with a foreign, byte-like file", n, 0, token),
            Simulate(package, "switch-failed", "Saving the references failed", n, partial, token),
            Simulate(package, "reference-conflict", "A reference has been changed in the meantime", n, partial, token)
        ];
    }

    private static RollbackSimulation Simulate(ContentIdentity package, string scenario, string label,
        int staged, int switched, CancellationToken token)
    {
        var journal = new List<Step>(staged);
        var targets = new Dictionary<string, Copy>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in package.Files.Take(staged))
        {
            token.ThrowIfCancellationRequested();
            var copy = new Copy(Guid.NewGuid(), file.Sha256);
            targets.Add(file.Name, copy);
            journal.Add(new(file.Name, copy));
        }
        Step first = journal[0];
        if (scenario == "changed")
            targets[first.Name] = first.Created with { Sha256 = first.Created.Sha256 + "-changed" };
        if (scenario == "replaced")
            targets[first.Name] = first.Created with { Receipt = Guid.NewGuid() };
        // A reference can only be switched after a complete, verified copy set.
        if (switched != 0 && (journal.Count != package.Files.Length || journal.Any(x => targets[x.Name] != x.Created)))
            throw new InvalidOperationException(I18n.Diagnostic("Unchecked copies shall not carry references.", "bd5820fb4915"));
        foreach (var entry in journal.Take(switched)) references.Add(entry.Name, entry.Created.Receipt);
        if (scenario == "reference-conflict") references[first.Name] = Guid.NewGuid();

        // Missing entries in references denote the original location. Restore references
        // before considering any copy. An ambiguous target stays available for review.
        var restored = new List<string>();
        var reverted = new List<string>();
        journal.Reverse();
        foreach (var entry in journal)
        {
            token.ThrowIfCancellationRequested();
            if (references.GetValueOrDefault(entry.Name) != entry.Created.Receipt) continue;
            references.Remove(entry.Name);
            restored.Add(entry.Name);
        }
        foreach (var entry in journal)
        {
            token.ThrowIfCancellationRequested();
            if (references.ContainsKey(entry.Name) || targets[entry.Name] != entry.Created) continue;
            targets.Remove(entry.Name);
            reverted.Add(entry.Name);
        }
        return new(scenario, label, staged, restored.ToArray(), reverted.ToArray(),
            targets.Keys.Order(StringComparer.Ordinal).ToArray(), references.Count == 0);
    }
}
