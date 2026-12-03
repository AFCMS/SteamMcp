using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("linux")]

namespace SteamMcp;

internal sealed record AppOptions
{
    public const string EnvironmentPrefix = "STEAM_MCP_";

    public string DataDirectory { get; init; } = DefaultDataDirectory();

    public string Transport { get; init; } = "stdio";
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 8080;
    public bool AllowNonLoopback { get; init; }
    public string AllowedHosts { get; init; } = "";
    public string AllowedOrigins { get; init; } = "";

    public int RequestTimeoutSeconds { get; init; } = 15;
    public int LibraryTtlSeconds { get; init; } = 60;
    public int MetadataTtlSeconds { get; init; } = 900;

    public TimeSpan RequestTimeout => TimeSpan.FromSeconds(RequestTimeoutSeconds);

    public static AppOptions Read(IConfiguration configuration)
    {
        var options = configuration.Get<AppOptions>() ?? new();

        if (!Path.IsPathFullyQualified(options.DataDirectory) ||
            options.RequestTimeoutSeconds is < 1 or > 120 ||
            options.LibraryTtlSeconds is < 1 or > 3600 ||
            options.MetadataTtlSeconds is < 1 or > 86400)
        {
            throw new ConfigurationException(
                "Use an absolute data directory, a request timeout of 1–120 seconds, and valid cache TTLs.");
        }

        return options;
    }

    private static string DefaultDataDirectory()
    {
        var stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");

        return Path.Combine(
            Path.IsPathFullyQualified(stateHome ?? "")
                ? stateHome!
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"),
            "steam-mcp");
    }
}

internal sealed class ConfigurationException(string message) : Exception(message);
