using System.ComponentModel;
using System.Text.Json.Serialization;

namespace SteamMcp.Library;

[JsonConverter(typeof(JsonStringEnumConverter<GameSort>))]
public enum GameSort
{
    Name,
    MostPlayed,
    LastPlayed
}

public sealed record GameQuery
{
    [Description("Case-insensitive substring in the game name (up to 120 characters).")]
    public string? Name { get; init; }

    [Description("Minimum total minutes played, inclusive. Games with unavailable playtime are not matched.")]
    public int? MinimumMinutes { get; init; }

    [Description("Filter by known Steam Families loan status; omit to include all games.")]
    public bool? FamilyShared { get; init; }

    [Description("Sort by Name, MostPlayed or LastPlayed. Unknown values sort last.")]
    public GameSort? Sort { get; init; }

    [Description("Zero-based page offset.")]
    public int Offset { get; init; }

    [Description("Page size, from 1 to 100.")]
    public int Limit { get; init; } = 25;
}

public sealed record Game(
    uint AppId,
    string? Name,
    int? TotalMinutes,
    int? TwoWeekMinutes,
    int? WindowsMinutes,
    int? LinuxMinutes,
    int? MacMinutes,
    int? SteamDeckMinutes,
    int? OfflineMinutes,
    DateTimeOffset? LastPlayed,
    bool? FamilyShared);

public sealed record Page<T>(IReadOnlyList<T> Items, int TotalCount, int? NextOffset);

public sealed record LibrarySummary(
    int GameCount,
    int KnownPlaytimeGameCount,
    int PlayedGameCount,
    int RecentlyPlayedGameCount,
    int KnownFamilyStatusGameCount,
    int FamilySharedGameCount,
    long? TotalKnownMinutes,
    long? TwoWeekKnownMinutes);

internal interface ILibrarySnapshot
{
    Task<IReadOnlyList<Game>> GetGamesAsync(CancellationToken cancellationToken);
}

internal sealed class LibraryQueryException(string message) : Exception(message);

internal sealed class SteamLibrary(ILibrarySnapshot source, TimeProvider clock)
{
    public async Task<Page<Game>> BrowseAsync(
        GameQuery query,
        bool recent,
        CancellationToken cancellationToken)
    {
        ValidatePage(query.Offset, query.Limit);

        if (query.Name?.Length > 120 ||
            query.MinimumMinutes < 0 ||
            (query.Sort is { } sort && !Enum.IsDefined(sort)))
        {
            throw new LibraryQueryException(
                "Use a name of at most 120 characters, nonnegative minutes, and a valid sort order.");
        }

        var now = clock.GetUtcNow();
        var games = (await source.GetGamesAsync(cancellationToken)).AsEnumerable();

        if (recent)
        {
            games = games.Where(game => WasRecentlyPlayed(game, now));
        }

        if (!string.IsNullOrWhiteSpace(query.Name))
        {
            games = games.Where(game =>
                game.Name?.Contains(query.Name.Trim(), StringComparison.OrdinalIgnoreCase) == true);
        }

        if (query.MinimumMinutes is int minimum)
        {
            games = games.Where(game => game.TotalMinutes >= minimum);
        }

        if (query.FamilyShared is bool familyShared)
        {
            games = games.Where(game => game.FamilyShared == familyShared);
        }

        var sortOrder = query.Sort ?? (recent ? GameSort.LastPlayed : GameSort.Name);
        var sorted = sortOrder switch
        {
            GameSort.MostPlayed => games.OrderByDescending(game => game.TotalMinutes),
            GameSort.LastPlayed => games.OrderByDescending(game => game.LastPlayed),
            _ => games.OrderBy(game => game.Name is null)
                .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
        };

        return Paginate(sorted.ThenBy(game => game.AppId).ToArray(), query.Offset, query.Limit);
    }

    public async Task<Game> PlaytimeAsync(uint appId, CancellationToken cancellationToken)
    {
        ValidateAppId(appId);

        return (await source.GetGamesAsync(cancellationToken))
            .FirstOrDefault(game => game.AppId == appId)
            ?? throw new LibraryQueryException("Steam did not return this AppID in the account's library.");
    }

    public async Task<LibrarySummary> SummaryAsync(CancellationToken cancellationToken)
    {
        var games = await source.GetGamesAsync(cancellationToken);
        var now = clock.GetUtcNow();

        return new(
            games.Count,
            games.Count(game => game.TotalMinutes.HasValue),
            games.Count(game => game.TotalMinutes > 0),
            games.Count(game => WasRecentlyPlayed(game, now)),
            games.Count(game => game.FamilyShared.HasValue),
            games.Count(game => game.FamilyShared == true),
            games.Count == 0 ? 0 : SumKnown(games.Select(game => game.TotalMinutes)),
            games.Count == 0 ? 0 : SumKnown(games.Select(game => game.TwoWeekMinutes)));
    }

    private static long? SumKnown(IEnumerable<int?> values)
    {
        long? total = null;

        foreach (var value in values)
        {
            if (value.HasValue)
            {
                total = total.GetValueOrDefault() + value.Value;
            }
        }

        return total;
    }

    private static bool WasRecentlyPlayed(Game game, DateTimeOffset now) =>
        game.TwoWeekMinutes > 0 || (game.LastPlayed >= now.AddDays(-14) && game.LastPlayed <= now);

    internal static void ValidatePage(int offset, int limit)
    {
        if (offset < 0 || limit is < 1 or > 100)
        {
            throw new LibraryQueryException("Use a nonnegative offset and a limit between 1 and 100.");
        }
    }

    internal static void ValidateAppId(uint appId)
    {
        if (appId == 0)
        {
            throw new LibraryQueryException("Enter a nonzero Steam AppID.");
        }
    }

    internal static Page<T> Paginate<T>(IReadOnlyList<T> items, int offset, int limit)
    {
        var page = items.Skip(offset).Take(limit).ToArray();

        return new(page, items.Count, offset < items.Count - page.Length ? offset + page.Length : null);
    }
}
