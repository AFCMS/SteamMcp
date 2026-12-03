using SteamKit2.Internal;
using SteamMcp.Library;
using SteamMcp.Steam;

namespace SteamMcp.Tests;

public sealed class LibraryTests
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    internal static readonly Game[] Games =
    [
        new(1, "Portal", 50, null, null, 50, null, 30, 20, Now.AddDays(-15), false),
        new(2, "Portal 2", 150, 15, null, 150, null, null, null, null, true),
        new(3, "Half-Life", 0, 0, null, 0, null, null, null, Now.AddDays(-7), false),
        new(4, null, null, null, null, null, null, null, null, null, null)
    ];

    [Fact]
    public async Task FiltersAndPaginatesInStableOrder()
    {
        var library = new SteamLibrary(new Snapshot(Games), new ManualClock(Now));
        var token = TestContext.Current.CancellationToken;
        var query = new GameQuery
        {
            Name = " PORTAL ",
            Sort = GameSort.MostPlayed,
            Limit = 1
        };

        var first = await library.BrowseAsync(query, false, token);
        var second = await library.BrowseAsync(query with { Offset = first.NextOffset!.Value }, false, token);

        Assert.Equal(2, first.TotalCount);
        Assert.Equal(2u, Assert.Single(first.Items).AppId);
        Assert.Equal(1u, Assert.Single(second.Items).AppId);
        Assert.Null(second.NextOffset);
    }

    [Fact]
    public async Task KnownZeroIsNotUnknownAndPlatformMinutesAreNotAddedIntoTotal()
    {
        var library = new SteamLibrary(new Snapshot(Games), new ManualClock(Now));
        var token = TestContext.Current.CancellationToken;

        var known = await library.BrowseAsync(new() { MinimumMinutes = 0 }, false, token);
        var recent = await library.BrowseAsync(new() { MinimumMinutes = 0 }, true, token);
        var summary = await library.SummaryAsync(token);

        Assert.Equal(3, known.TotalCount);
        Assert.Equal([3u, 2u], recent.Items.Select(game => game.AppId));
        Assert.Equal(new LibrarySummary(4, 3, 2, 2, 3, 1, 200, 15), summary);
        Assert.Null((await library.PlaytimeAsync(4, token)).TotalMinutes);
    }

    [Fact]
    public async Task EmptyLibraryHasKnownZeroTotal()
    {
        var library = new SteamLibrary(new Snapshot([]), new ManualClock(Now));
        var summary = await library.SummaryAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, summary.GameCount);
        Assert.Equal(0, summary.TotalKnownMinutes);
    }

    [Theory]
    [InlineData(-1, 25)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public async Task InvalidPageRejectedBeforeReadingSteam(int offset, int limit)
    {
        var library = new SteamLibrary(new Snapshot(null), new ManualClock(Now));
        await Assert.ThrowsAsync<LibraryQueryException>(() => library.BrowseAsync(
            new() { Offset = offset, Limit = limit }, false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MapsOptionalProtobufValues()
    {
        var game = SteamData.MapGame(new CPlayer_GetOwnedGames_Response.Game
        {
            appid = 394360,
            playtime_forever = 0,
            playtime_deck_forever = 12,
            family_shared = false
        });

        Assert.Equal(0, game.TotalMinutes);
        Assert.Equal(12, game.SteamDeckMinutes);
        Assert.False(game.FamilyShared);
        Assert.Null(game.TwoWeekMinutes);
        Assert.Null(game.LastPlayed);
        Assert.Null(game.Name);
    }

    internal sealed class Snapshot(IReadOnlyList<Game>? games) : ILibrarySnapshot
    {
        public Task<IReadOnlyList<Game>> GetGamesAsync(CancellationToken cancellationToken) =>
            Task.FromResult(games ?? throw new InvalidOperationException("Steam should not have been called."));
    }
}

internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}
