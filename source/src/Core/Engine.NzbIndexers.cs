namespace MultiTunnelDL.Core;

public sealed record NzbIndexerFailure(string Code, int? HttpStatus = null, int? NewznabCode = null,
    DateTimeOffset? RetryAt = null);

internal sealed class NzbIndexerException(NzbIndexerFailure failure, string message) : IOException(
    failure.RetryAt is { } retry ? $"{message} Next attempt to stop {retry.ToLocalTime():dd.MM.yyyy HH:mm:ss zzz}." : message)
{
    internal NzbIndexerFailure Failure { get; } = failure;
}

public sealed partial class Engine
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Service, SemaphoreSlim> indexerRequests = new();

    // Manual checks and searches on the same indexer share its server-specified deadline.
    // Other providers and NNTP traffic remain independent.
    private async Task<T> WithIndexerLimit<T>(Service service, Uri endpoint, Func<Task<T>> request, CancellationToken token)
    {
        if (service.Kind is not ("newznab" or "torznab" or PublicNzb.Kind)) return await request();
        Service binding;
        lock(gate)binding=service.Prowlarr!=null?state.Services.FirstOrDefault(raw=>raw.Prowlarr==service.Prowlarr)??service:service;
        var limit = indexerRequests.GetValue(binding, static _ => new SemaphoreSlim(1, 1));
        await limit.WaitAsync(token);
        try
        {
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(endpoint.GetLeftPart(UriPartial.Path))));
            lock (gate)
            {
                if (state.NzbIndexerWaits.TryGetValue(key, out var saved) && saved.RetryAt > DateTimeOffset.UtcNow)
                    throw new NzbIndexerException(saved, $"{I18n.Diagnostic("Waiting time of the indexer active (HTTP)", "09173c4b5afb")} {saved.HttpStatus}).");
                state.NzbIndexerWaits.Remove(key);
            }
            try { return await request(); }
            catch (NzbIndexerException error) when (error.Failure.RetryAt > DateTimeOffset.UtcNow)
            {
                lock (gate)
                {
                    foreach (var stale in state.NzbIndexerWaits.Where(pair => pair.Value.RetryAt <= DateTimeOffset.UtcNow)
                        .Select(pair => pair.Key).ToArray())
                        state.NzbIndexerWaits.Remove(stale);
                    if (!state.NzbIndexerWaits.TryGetValue(key, out var later) || later.RetryAt < error.Failure.RetryAt)
                    {
                        state.NzbIndexerWaits[key] = error.Failure;
                        Storage.Save(state);
                    }
                }
                throw;
            }
        }
        finally { limit.Release(); }
    }

    public ServiceView[] NzbIndexers() => ListServices().Where(service => service.Kind == "newznab").ToArray();

    public ServiceView SaveNzbIndexer(string? originalName, string name, string url, string apiKey)
    {
        name = name.Trim();
        apiKey = apiKey.Trim();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("Give the indexer a name.", "a0bd1359d32e"));
        var uri = Services.Url(url.Trim());
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            throw new FormatException(I18n.Diagnostic("Enter the API address without any credentials or parameters, and the API key has its own field.", "481de1404b6a"));

        lock (gate)
        {
            int index = originalName is null ? -1 : NzbIndexerIndex(originalName);
            if (state.Services.Where((_, position) => position != index).Any(service => service.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("This service name has already been assigned.", "85fe4dfd1c67"));

            var previous = index < 0 ? null : state.Services[index];
            if(previous?.Prowlarr!=null)
                throw new FormatException(I18n.Diagnostic("This indexer uses the stored Prowlarr service. change address and access there.", "f3475c3d7eb3"));
            if (apiKey.Length == 0 && previous is { Secret.Length: > 0 })
            {
                if (previous.Url != uri.AbsoluteUri)
                    throw new FormatException(I18n.Diagnostic("Enter the API key for the new address.", "cced07e6128e"));
                apiKey = previous.Secret;
            }
            var service = new Service(name, "newznab", uri.AbsoluteUri, apiKey, previous?.User ?? "");
            if (index < 0) state.Services.Add(service);
            else state.Services[index] = service;
            try { Storage.Save(state); }
            catch
            {
                if (previous is null) state.Services.RemoveAt(state.Services.Count - 1);
                else state.Services[index] = previous;
                throw;
            }
            return new(service.Name, service.Kind, service.Url, service.Secret.Length > 0);
        }
    }

    public async Task<object> CheckNzbIndexer(string name, CancellationToken token)
    {
        Service service;
        lock (gate) service = PublicNzb.Active(state).FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? ResolveProwlarrIndexer(state,state.Services[NzbIndexerIndex(name)])
            ?? throw new FormatException(I18n.Diagnostic("The associated Prowlarr service is not available.", "cd00666a0584"));
        var endpoint = Services.Url(service.Url);
        return await WithIndexerLimit(service, endpoint, () => ThroughService<object>(endpoint, async (http, route, ct) =>
        {
            RequireCurrentProwlarrIndexer(service);
            if (service.Kind == PublicNzb.Kind)
            {
                var hits = await PublicNzb.Search(service, http, "reftestnzb", ct);
                return new { service.Name, verified = true, route, hits = hits.Length };
            }
            await Services.CheckNewznab(service, http, endpoint, ct);
            return new { service.Name, verified = true, route };
        }, token), token);
    }

    public void RemoveNzbIndexer(string name)
    {
        lock (gate)
        {
            var index = NzbIndexerIndex(name);
            var service = state.Services[index];
            state.Services.RemoveAt(index);
            try { Storage.Save(state); }
            catch { state.Services.Insert(index, service); throw; }
        }
    }

    private int NzbIndexerIndex(string name)
    {
        var index = state.Services.FindIndex(service => service.Kind == "newznab" && service.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : throw new FormatException(I18n.Diagnostic("The NZB indexer is no longer stored.", "f0f78c8432cf"));
    }
}
