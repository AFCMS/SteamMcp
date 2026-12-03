using SteamKit2;
using SteamKit2.Internal;
using SteamMcp.Library;

namespace SteamMcp.Steam;

internal sealed partial class SteamData(
    SteamSession session,
    AppOptions options,
    TimeProvider clock,
    IHostApplicationLifetime lifetime) : ILibrarySnapshot
{
    private readonly AsyncCache<SteamClient, IReadOnlyList<Game>> _library = new(clock, 4);

    public Task<IReadOnlyList<Game>> GetGamesAsync(CancellationToken cancellationToken)
    {
        var client = session.RequireClient();

        return _library.GetAsync(
            client,
            TimeSpan.FromSeconds(options.LibraryTtlSeconds),
            () => LoadGamesAsync(client),
            cancellationToken);
    }

    private async Task<IReadOnlyList<Game>> LoadGamesAsync(SteamClient client)
    {
        var request = new CPlayer_GetOwnedGames_Request
        {
            steamid = OwnId(client),
            include_appinfo = true,
            include_free_sub = true,
            include_played_free_games = true,
            include_family_licenses = true,
            skip_unvetted_apps = false
        };

        var response = await ReadAsync(
            PlayerService(client).GetOwnedGames(request).ToTask(),
            lifetime.ApplicationStopping);

        if (response.games.Count == 0 && (!response.ShouldSerializegame_count() || response.game_count != 0))
        {
            throw new SteamUnavailableException("Steam did not expose the library for the signed-in account.");
        }

        return response.games
            .Where(game => game.appid > 0)
            .DistinctBy(game => game.appid)
            .Select(MapGame)
            .ToArray();
    }

    internal static Game MapGame(CPlayer_GetOwnedGames_Response.Game game) => new(
        (uint)game.appid,
        game.ShouldSerializename() ? Text(game.name) : null,
        Minutes(game.ShouldSerializeplaytime_forever(), game.playtime_forever),
        Minutes(game.ShouldSerializeplaytime_2weeks(), game.playtime_2weeks),
        Minutes(game.ShouldSerializeplaytime_windows_forever(), game.playtime_windows_forever),
        Minutes(game.ShouldSerializeplaytime_linux_forever(), game.playtime_linux_forever),
        Minutes(game.ShouldSerializeplaytime_mac_forever(), game.playtime_mac_forever),
        Minutes(game.ShouldSerializeplaytime_deck_forever(), game.playtime_deck_forever),
        Minutes(game.ShouldSerializeplaytime_disconnected(), game.playtime_disconnected),
        SteamTime(game.rtime_last_played),
        game.ShouldSerializefamily_shared() ? game.family_shared : null);

    private static int? Minutes(bool present, int value) => present && value >= 0 ? value : null;

    private static DateTimeOffset? SteamTime(uint value) =>
        value == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(value);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static ulong OwnId(SteamClient client) => client.SteamID?.ConvertToUInt64()
        ?? throw new SteamUnavailableException("The Steam session disconnected. Retry shortly.");

    private static Player PlayerService(SteamClient client) =>
        client.GetHandler<SteamUnifiedMessages>()!.CreateService<Player>();

    private async Task<T> ReadAsync<T>(
        Task<SteamUnifiedMessages.ServiceMethodResponse<T>> request,
        CancellationToken cancellationToken)
        where T : global::ProtoBuf.IExtensible, new()
    {
        var response = await WaitAsync(request, cancellationToken);

        return response.Result == EResult.OK
            ? response.Body
            : throw new SteamUnavailableException($"Steam did not supply the requested data ({response.Result}).");
    }

    private async Task<T> WaitAsync<T>(Task<T> request, CancellationToken cancellationToken)
    {
        try
        {
            return await request.WaitAsync(options.RequestTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new SteamUnavailableException("Steam did not respond in time. Retry shortly.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SteamUnavailableException("The Steam request was interrupted. Retry shortly.");
        }
        catch (Exception error) when (error is IOException or AsyncJobFailedException or InvalidOperationException)
        {
            throw new SteamUnavailableException("The Steam request failed. Retry when the connection is ready.");
        }
    }
}
