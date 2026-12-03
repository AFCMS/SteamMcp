using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using SteamMcp.Library;
using SteamMcp.Steam;

namespace SteamMcp.Mcp;

[McpServerToolType]
internal sealed class LibraryTools(SteamLibrary library)
{
    [McpServerTool(
        Name = "get_owned_games",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "List games available to the authenticated Steam library, including eligible Steam Families " +
        "loans. Playtime is in minutes; null means unavailable.")]
    public Task<Page<Game>> OwnedGamesAsync(
        CancellationToken cancellationToken,
        [Description("Optional name, playtime and family filters, sort order, and page bounds.")] GameQuery? query = null) =>
        ToolResult(() => library.BrowseAsync(query ?? new(), recent: false, cancellationToken));

    [McpServerTool(
        Name = "search_owned_games",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("Search the authenticated Steam library by game name to look up AppIDs.")]
    public Task<Page<Game>> SearchGamesAsync(
        [Description("A case-insensitive game-name substring.")] string name,
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => string.IsNullOrWhiteSpace(name)
            ? throw new LibraryQueryException("Enter a nonempty game name to search for.")
            : library.BrowseAsync(new() { Name = name, Offset = offset, Limit = limit }, recent: false, cancellationToken));

    [McpServerTool(
        Name = "get_game_playtime",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "Get total, recent, platform, and offline playtime for one library AppID. Platform and offline " +
        "values can overlap.")]
    public Task<Game> PlaytimeAsync(
        [Description("Steam AppID returned by the library search.")] uint appId,
        CancellationToken cancellationToken) =>
        ToolResult(() => library.PlaytimeAsync(appId, cancellationToken));

    [McpServerTool(
        Name = "get_recently_played_games",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("List games with recorded play in the last two weeks, most recently played first by default.")]
    public Task<Page<Game>> RecentlyPlayedAsync(
        CancellationToken cancellationToken,
        [Description("Optional filters, sort order, and page bounds.")] GameQuery? query = null) =>
        ToolResult(() => library.BrowseAsync(query ?? new(), recent: true, cancellationToken));

    [McpServerTool(
        Name = "get_library_summary",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("Summarize game counts and known total and recent minutes for the authenticated library.")]
    public Task<LibrarySummary> SummaryAsync(CancellationToken cancellationToken) =>
        ToolResult(() => library.SummaryAsync(cancellationToken));

    internal static async Task<T> ToolResult<T>(Func<Task<T>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception error) when (error is SteamUnavailableException or LibraryQueryException)
        {
            throw new McpException(error.Message);
        }
    }
}
