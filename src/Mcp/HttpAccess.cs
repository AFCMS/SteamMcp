using System.Net;

namespace SteamMcp.Mcp;

internal sealed class HttpAccess
{
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost",
        "127.0.0.1",
        "::1"
    };

    private readonly HashSet<string> _origins = new(StringComparer.OrdinalIgnoreCase);

    public HttpAccess(AppOptions options)
    {
        if (!IPAddress.TryParse(options.Host, out var address) || options.Port is < 1 or > 65535)
        {
            throw new ConfigurationException("Use an IP address for the HTTP host and a port from 1 to 65535.");
        }

        var extras = Split(options.AllowedHosts);

        if (IPAddress.IsLoopback(address))
        {
            _hosts.Add(address.ToString());
        }

        if (!IPAddress.IsLoopback(address) && (!options.AllowNonLoopback || extras.Length == 0))
        {
            throw new ConfigurationException(
                "Non-loopback HTTP requires --allow-non-loopback and explicit AllowedHosts. " +
                "Use only a trusted Docker network or authenticated proxy.");
        }

        foreach (var host in extras)
        {
            var name = host.Trim('[', ']');

            if (Uri.CheckHostName(name) == UriHostNameType.Unknown || name.Contains('*'))
            {
                throw new ConfigurationException(
                    "AllowedHosts must list exact DNS names or IP addresses separated by semicolons.");
            }

            _hosts.Add(name);
        }

        foreach (var origin in Split(options.AllowedOrigins))
        {
            var normalized = NormalizeOrigin(origin);

            if (normalized is null)
            {
                throw new ConfigurationException(
                    "AllowedOrigins must contain exact HTTP or HTTPS origins separated by semicolons.");
            }

            _origins.Add(normalized);
        }

        Address = address;
    }

    public IPAddress Address { get; }

    public bool Allows(HttpRequest request)
    {
        if (!_hosts.Contains(request.Host.Host.Trim('[', ']')))
        {
            return false;
        }

        if (!request.Headers.TryGetValue("Origin", out var origins))
        {
            return true;
        }

        if (origins.Count != 1 || NormalizeOrigin(origins[0]) is not { } origin)
        {
            return false;
        }

        return _origins.Contains(origin) ||
            string.Equals(
                origin,
                NormalizeOrigin($"{request.Scheme}://{request.Host.Value}"),
                StringComparison.OrdinalIgnoreCase);
    }

    private static string[] Split(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? NormalizeOrigin(string? input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 ||
            input!.Any(char.IsWhiteSpace) ||
            input.Contains('\\') ||
            input.Contains(','))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }
}
