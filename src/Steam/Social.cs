using System.Globalization;
using SteamKit2;
using SteamKit2.Internal;
using SteamMcp.Library;

namespace SteamMcp.Steam;

public sealed record PlayerProfile(string SteamId, string? DisplayName, string ProfileUrl);
public sealed record Friend(string SteamId, string? DisplayName);
public sealed record CurrentGame(string Status, uint? AppId, string? Name);
public sealed record FriendGameplay(
    string SteamId,
    string? DisplayName,
    IReadOnlyList<string> Activity,
    uint? TwoWeekMinutes,
    uint? TotalMinutes);

internal sealed partial class SteamData
{
    public async Task<PlayerProfile> GetProfileAsync(CancellationToken cancellationToken)
    {
        var client = session.RequireClient();
        var id = OwnId(client);
        var account = await ReadProfileAsync(client, id, cancellationToken);
        var steamId = SteamIdText(id);

        return new(
            steamId,
            Text(account.public_data.persona_name),
            $"https://steamcommunity.com/profiles/{steamId}");
    }

    public async Task<CurrentGame> GetCurrentGameAsync(CancellationToken cancellationToken)
    {
        var client = session.RequireClient();
        var account = await ReadProfileAsync(client, OwnId(client), cancellationToken);

        if (account.private_data is not { game_is_private: false } activity || !activity.ShouldSerializegame_id())
        {
            return new("unavailable", null, null);
        }

        if (activity.game_id == 0)
        {
            return new("not_playing", null, null);
        }

        var game = new GameID(activity.game_id);
        return game.IsSteamApp && game.AppID != 0
            ? new("playing_steam_app", game.AppID, Text(activity.game_extra_info))
            : new("playing_other", null, null);
    }

    public Task<Page<Friend>> GetFriendsAsync(int offset, int limit, CancellationToken cancellationToken)
    {
        SteamLibrary.ValidatePage(offset, limit);
        cancellationToken.ThrowIfCancellationRequested();

        var link = session.RequireLink();
        var ids = RequireFriends(link);
        var friends = link.Client.GetHandler<SteamFriends>()!;

        var profiles = ids.Order()
            .Select(id => new Friend(SteamIdText(id), Text(friends.GetFriendPersonaName(id))))
            .ToArray();

        return Task.FromResult(SteamLibrary.Paginate(profiles, offset, limit));
    }

    public async Task<Page<FriendGameplay>> GetFriendsGameplayAsync(
        uint appId,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);
        SteamLibrary.ValidatePage(offset, limit);

        var link = session.RequireLink();
        RequireFriends(link);

        var response = await ReadAsync(PlayerService(link.Client).GetFriendsGameplayInfo(new()
        {
            appid = appId,
            include_family_licenses = true
        }).ToTask(), cancellationToken);

        var ids = RequireFriends(link);
        var friends = link.Client.GetHandler<SteamFriends>()!;

        var groups = response.in_game.Select(row => (row, category: "playing"))
            .Concat(response.played_recently.Select(row => (row, category: "recently_played")))
            .Concat(response.played_ever.Select(row => (row, category: "previously_played")))
            .Concat(response.owns.Select(row => (row, category: "owns_or_has_family_access")));

        var profiles = groups
            .Where(entry => ids.Contains(entry.row.steamid))
            .GroupBy(entry => entry.row.steamid)
            .Select(entries => new FriendGameplay(
                SteamIdText(entries.Key),
                Text(friends.GetFriendPersonaName(entries.Key)),
                entries.Select(entry => entry.category).Distinct().ToArray(),
                entries.Select(entry => entry.row)
                    .Where(row => row.ShouldSerializeminutes_played())
                    .Select(row => (uint?)row.minutes_played)
                    .Max(),
                entries.Select(entry => entry.row)
                    .Where(row => row.ShouldSerializeminutes_played_forever())
                    .Select(row => (uint?)row.minutes_played_forever)
                    .Max()))
            .OrderBy(profile => profile.SteamId, StringComparer.Ordinal)
            .ToArray();

        return SteamLibrary.Paginate(profiles, offset, limit);
    }

    private async Task<CPlayer_GetPlayerLinkDetails_Response.PlayerLinkDetails> ReadProfileAsync(
        SteamClient client,
        ulong id,
        CancellationToken cancellationToken)
    {
        var request = new CPlayer_GetPlayerLinkDetails_Request();
        request.steamids.Add(id);

        var response = await ReadAsync(
            PlayerService(client).GetPlayerLinkDetails(request).ToTask(),
            cancellationToken);

        return response.accounts.FirstOrDefault(entry => entry.public_data?.steamid == id)
            ?? throw new SteamUnavailableException("Steam did not expose the requested profile or presence.");
    }

    private static IReadOnlySet<ulong> RequireFriends(ISteamLink link) =>
        link.Friends ?? throw new SteamUnavailableException("Steam has not supplied the friends list. Retry shortly.");

    private static string SteamIdText(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
