using System.ComponentModel;
using ModelContextProtocol.Server;
using SteamMcp.Library;
using SteamMcp.Steam;
using static SteamMcp.Mcp.LibraryTools;

namespace SteamMcp.Mcp;

[McpServerToolType]
internal sealed class SteamTools(SteamData data)
{
    [McpServerTool(
        Name = "get_game_details",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "Get Steam metadata for an AppID, including available release dates, developers, publishers, " +
        "platforms, and up to 100 related DLC AppIDs.")]
    public Task<GameDetails> GameDetailsAsync(
        [Description("Steam AppID.")] uint appId,
        CancellationToken cancellationToken) =>
        ToolResult(() => data.GetDetailsAsync(appId, cancellationToken));

    [McpServerTool(
        Name = "get_owned_dlcs",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "List known DLC AppIDs covered by this account's active non-borrowed licenses for a base game. " +
        "Results may be incomplete when Steam does not provide package metadata.")]
    public Task<OwnedDlcPage> OwnedDlcsAsync(
        [Description("Base game's Steam AppID.")] uint appId,
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => data.GetOwnedDlcsAsync(appId, offset, limit, cancellationToken));

    [McpServerTool(
        Name = "get_game_achievements",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("List Steam achievement definitions and the account's unlock status and dates where available.")]
    public Task<Page<Achievement>> AchievementsAsync(
        [Description("Steam AppID.")] uint appId,
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => data.GetAchievementsAsync(appId, offset, limit, cancellationToken));

    [McpServerTool(
        Name = "get_game_achievement_summary",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("Get this account's unlocked count, total achievements, and completion percentage for a Steam game.")]
    public Task<AchievementSummary> AchievementSummaryAsync(
        [Description("Steam AppID.")] uint appId,
        CancellationToken cancellationToken) =>
        ToolResult(() => data.GetAchievementSummaryAsync(appId, cancellationToken));

    [McpServerTool(
        Name = "get_game_stats",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "List the account's game-specific Steam stat IDs and encoded values. Values do not have a " +
        "general numeric interpretation without the game's schema.")]
    public Task<Page<GameStat>> GameStatsAsync(
        [Description("Steam AppID.")] uint appId,
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => data.GetStatsAsync(appId, offset, limit, cancellationToken));

    [McpServerTool(
        Name = "get_global_achievement_percentages",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("List global Steam completion percentages, with achievement names if Steam returns their definitions.")]
    public Task<Page<GlobalAchievement>> GlobalAchievementsAsync(
        [Description("Steam AppID.")] uint appId,
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => data.GetGlobalAchievementsAsync(appId, offset, limit, cancellationToken));

    [McpServerTool(
        Name = "get_player_profile",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("Get the signed-in Steam account's public display name, SteamID, and profile link.")]
    public Task<PlayerProfile> ProfileAsync(CancellationToken cancellationToken) =>
        ToolResult(() => data.GetProfileAsync(cancellationToken));

    [McpServerTool(
        Name = "get_friends",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description("List this Steam account's confirmed friends. Pending invites and hidden persona data are not included.")]
    public Task<Page<Friend>> FriendsAsync(
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => data.GetFriendsAsync(offset, limit, cancellationToken));

    [McpServerTool(
        Name = "get_friends_gameplay",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "Get available Steam activity for confirmed friends for one game. Missing friends or activity " +
        "may be private or unavailable.")]
    public Task<Page<FriendGameplay>> FriendsGameplayAsync(
        [Description("Steam AppID.")] uint appId,
        CancellationToken cancellationToken,
        [Description("Zero-based page offset.")] int offset = 0,
        [Description("Page size from 1 to 100.")] int limit = 25) =>
        ToolResult(() => data.GetFriendsGameplayAsync(appId, offset, limit, cancellationToken));

    [McpServerTool(
        Name = "get_currently_playing",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        UseStructuredContent = true)]
    [Description(
        "Get the signed-in account's currently playing Steam AppID, if Steam exposes presence. Does not " +
        "change presence.")]
    public Task<CurrentGame> CurrentlyPlayingAsync(CancellationToken cancellationToken) =>
        ToolResult(() => data.GetCurrentGameAsync(cancellationToken));
}
