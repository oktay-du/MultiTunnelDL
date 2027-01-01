using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

public static partial class Profiles
{
    private const string PsiphonPublicList = "https://s3.amazonaws.com/psiphon/web/mjr4-p23r-puwl/server_list_compressed";
    private const string PsiphonPublicListKey = "MIICIDANBgkqhkiG9w0BAQEFAAOCAg0AMIICCAKCAgEAt7Ls+/39r+T6zNW7GiVpJfzq/xvL9SBH5rIFnk0RXYEYavax3WS6HOD35eTAqn8AniOwiH+DOkvgSKF2caqk/y1dfq47Pdymtwzp9ikpB1C5OfAysXzBiwVJlCdajBKvBZDerV1cMvRzCKvKwRmvDmHgphQQ7WfXIGbRbmmk6opMBh3roE42KcotLFtqp0RRwLtcBRNtCdsrVsjiI1Lqz/lH+T61sGjSjQ3CHMuZYSQJZo/KrvzgQXpkaCTdbObxHqb6/+i1qaVOfEsvjoiyzTxJADvSytVtcTjijhPEV6XskJVHE1Zgl+7rATr/pDQkw6DPCNBS1+Y6fy7GstZALQXwEDN/qhQI9kWkHijT8ns+i1vGg00Mk/6J75arLhqcodWsdeG/M/moWgqQAnlZAGVtJI1OgeF5fsPpXu4kctOfuZlGjVZXQNW34aOzm8r8S0eVZitPlbhcPiR4gT/aSMz/wd8lZlzZYsje/Jr8u/YtlwjjreZrGRmG8KMOzukV3lLmMppXFMvl4bxv6YFEmIuTsOhbLTwFgh7KYNjodLj/LsqRVfwz31PgWQFTEPICV7GCvgVlPRxnofqKSjgTWI4mxDhBpVcATvaoBl1L/6WLbFvBsoAUBItWwctO2xalKxF5szhGm8lccoc5MZr8kfE0uxMgsxz4er68iCID+rsCAQM=";

    internal static JsonObject PublicPsiphonProfile(string country)
    {
        country = country.Trim().ToUpperInvariant();
        if (country != "AUTO" && (country.Length != 2 || !country.All(char.IsAsciiLetterUpper)))
            throw new FormatException(I18n.Diagnostic("Use Auto or a two-letter country code for Psiphon.", "e4ce895532a7"));
        var config = new JsonObject
        {
            ["PropagationChannelId"] = "FFFFFFFFFFFFFFFF", ["SponsorId"] = "FFFFFFFFFFFFFFFF",
            ["RemoteServerListUrl"] = PsiphonPublicList, ["RemoteServerListSignaturePublicKey"] = PsiphonPublicListKey
        };
        if (country != "AUTO") config["EgressRegion"] = country;
        return new JsonObject { ["type"] = "psiphon", ["tag"] = country == "AUTO" ? "Psiphon · Auto" : $"Psiphon · {country}",
            ["config"] = config };
    }

    private static Profile PsiphonProfile(JsonObject entry, string name)
    {
        if (entry["config"] is not JsonObject input)
            throw new FormatException(I18n.Diagnostic("Psiphon requires a JSON configuration of the provider.", "49c1946f5352"));
        var config = new JsonObject();
        foreach (var key in new[] { "PropagationChannelId", "SponsorId", "ClientPlatform", "ClientVersion", "EgressRegion",
            "TargetServerEntry", "RemoteServerListURL", "RemoteServerListURLs", "RemoteServerListSignaturePublicKey" })
        {
            var field = input.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (field.Value is JsonNode value) config[key] = value.DeepClone();
        }
        foreach (var key in new[] { "PropagationChannelId", "SponsorId" })
            if (config[key] is not JsonValue value || !value.TryGetValue<string>(out var code) ||
                code.Length != 16 || !code.All(char.IsAsciiHexDigit))
                throw new FormatException($"{I18n.Diagnostic("Psiphon expects a valid", "c0662367d13d")} {key}.");
        if (config["TargetServerEntry"] is not JsonValue target || !target.TryGetValue<string>(out var server) ||
            string.IsNullOrWhiteSpace(server))
        {
            if ((config["RemoteServerListURLs"] is not JsonArray { Count: > 0 } &&
                config["RemoteServerListURL"]?.GetValue<string>() is not { Length: > 0 }) ||
                config["RemoteServerListSignaturePublicKey"]?.GetValue<string>() is not { Length: > 0 })
                throw new FormatException(I18n.Diagnostic("Psiphon requires a server entry or a signed server list.", "96c3f981357e"));
        }
        var protectedEntry = new JsonObject { ["type"] = "psiphon", ["tag"] = "tunnel", ["config"] = config };
        return Make(entry["tag"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(name),
            "upstream/psiphon", protectedEntry.ToJsonString());
    }
}
