using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal readonly record struct OpenNapEndpoint(string Host, int Port, IPAddress? Address)
{
    internal string Text => FormattableString.Invariant($"{Host}:{Port}");

    internal static bool TryParse(string value, int defaultPort, out OpenNapEndpoint endpoint)
    {
        endpoint = default;
        value = value.Trim();
        if (value.Length is < 1 or > 300 || value.Any(char.IsControl)) return false;
        int separator = value.IndexOf(':');
        var host = separator < 0 ? value : value[..separator];
        int port = defaultPort;
        if (separator >= 0 && !int.TryParse(value.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port))
            return false;
        if (port is < 1 or > ushort.MaxValue || host.Length == 0 || host.Any(char.IsWhiteSpace)) return false;
        if (IPAddress.TryParse(host, out var address))
        {
            if (address.AddressFamily != AddressFamily.InterNetwork || address.Equals(IPAddress.Any)) return false;
            endpoint = new(address.ToString(), port, address);
            return true;
        }
        if (Uri.CheckHostName(host) != UriHostNameType.Dns) return false;
        try { host = new IdnMapping().GetAscii(host.TrimEnd('.')).ToLowerInvariant(); }
        catch (ArgumentException) { return false; }
        if (host.Length > 253 || host.Split('.').Any(label => label.Length is < 1 or > 63 ||
            label[0] == '-' || label[^1] == '-' || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))) return false;
        endpoint = new(host, port, null);
        return true;
    }
}
