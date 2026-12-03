using System.Globalization;
using SteamKit2;
using SteamKit2.Internal;
using SteamMcp.Library;

namespace SteamMcp.Steam;

public sealed record Achievement(
    uint Key,
    string? Name,
    string? Description,
    bool? Hidden,
    bool? Unlocked,
    DateTimeOffset? UnlockedAt,
    float? GlobalPercent);
public sealed record AchievementSummary(uint AppId, uint? Unlocked, uint? Total, float? Percent);
public sealed record GlobalAchievement(uint Key, string? Name, float? Percent);
public sealed record GameStat(uint Id, uint? EncodedValue);

internal sealed partial class SteamData
{
    private readonly AsyncCache<(SteamClient, uint), CPlayer_GetGameAchievements_Response>
        _definitions = new(clock, 128);

    private readonly AsyncCache<(SteamClient, uint), CPlayer_GetGlobalAchievementPercentages_Response>
        _globalAchievements = new(clock, 128);

    public async Task<Page<Achievement>> GetAchievementsAsync(
        uint appId,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);
        SteamLibrary.ValidatePage(offset, limit);

        var client = session.RequireClient();
        var player = PlayerService(client);

        var definitionsTask = GetDefinitionsAsync(client, appId, cancellationToken);
        var unlocksTask = OptionalAsync(async () => await ReadAsync(player.GetUserAchievements(new()
        {
            appid = appId,
            steamid = OwnId(client)
        }).ToTask(), cancellationToken));

        await Task.WhenAll(definitionsTask, unlocksTask);

        var definitions = await definitionsTask;
        var unlocks = await unlocksTask;

        var compatible = unlocks is not null &&
            (!definitions.ShouldSerializeschema_version() ||
                !unlocks.ShouldSerializeschema_version() ||
                definitions.schema_version == unlocks.schema_version) &&
            (!definitions.ShouldSerializeschema_hash() ||
                !unlocks.ShouldSerializeschema_hash() ||
                definitions.schema_hash == unlocks.schema_hash);

        var byKey = compatible
            ? unlocks!.achievements
                .Where(row => row.ShouldSerializeinternal_key())
                .DistinctBy(row => row.internal_key)
                .ToDictionary(row => row.internal_key)
            : [];

        var results = definitions.achievements
            .Where(row => row.ShouldSerializeinternal_key())
            .DistinctBy(row => row.internal_key)
            .Select(definition =>
            {
                var unlocked = byKey.GetValueOrDefault(definition.internal_key);

                return new Achievement(
                    definition.internal_key,
                    Text(definition.localized_name) ?? Text(definition.internal_name),
                    Text(definition.localized_desc),
                    definition.ShouldSerializehidden() ? definition.hidden : null,
                    unlocked?.ShouldSerializeunlocked() == true ? unlocked.unlocked : null,
                    unlocked?.unlocked == true ? SteamTime(unlocked.unlock_time) : null,
                    float.TryParse(definition.player_percent_unlocked, CultureInfo.InvariantCulture, out var percent)
                        ? Percent(percent) : null);
            })
            .OrderBy(achievement => achievement.Key)
            .ToArray();

        return SteamLibrary.Paginate(results, offset, limit);
    }

    public async Task<AchievementSummary> GetAchievementSummaryAsync(uint appId, CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);

        var client = session.RequireClient();
        var request = new CPlayer_GetAchievementsProgress_Request
        {
            steamid = OwnId(client),
            language = "english"
        };
        request.appids.Add(appId);

        var response = await ReadAsync(
            PlayerService(client).GetAchievementsProgress(request).ToTask(),
            cancellationToken);
        var progress = response.achievement_progress.FirstOrDefault(entry => entry.appid == appId);

        return new(
            appId,
            progress?.ShouldSerializeunlocked() == true ? progress.unlocked : null,
            progress?.ShouldSerializetotal() == true ? progress.total : null,
            progress?.ShouldSerializepercentage() == true ? Percent(progress.percentage) : null);
    }

    public async Task<Page<GlobalAchievement>> GetGlobalAchievementsAsync(
        uint appId,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);
        SteamLibrary.ValidatePage(offset, limit);

        var client = session.RequireClient();
        var globalTask = _globalAchievements.GetAsync(
            (client, appId),
            MetadataTtl,
            () => ReadAsync(
                PlayerService(client).GetGlobalAchievementPercentages(new() { appid = appId }).ToTask(),
                lifetime.ApplicationStopping),
            cancellationToken);
        var namesTask = OptionalAsync(async () => await GetDefinitionsAsync(client, appId, cancellationToken));

        await Task.WhenAll(globalTask, namesTask);

        var response = await globalTask;
        var names = (await namesTask)?.achievements
            .Where(row => row.ShouldSerializeinternal_key())
            .DistinctBy(row => row.internal_key)
            .ToDictionary(
                row => row.internal_key,
                row => Text(row.localized_name) ?? Text(row.internal_name));

        var results = response.achievements
            .Where(row => row.ShouldSerializeinternal_key())
            .DistinctBy(row => row.internal_key)
            .Select(row => new GlobalAchievement(
                row.internal_key,
                names?.GetValueOrDefault(row.internal_key),
                row.ShouldSerializeplayer_percent_unlocked() ? Percent(row.player_percent_unlocked) : null))
            .OrderBy(row => row.Key)
            .ToArray();

        return SteamLibrary.Paginate(results, offset, limit);
    }

    public async Task<Page<GameStat>> GetStatsAsync(
        uint appId,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);
        SteamLibrary.ValidatePage(offset, limit);

        var client = session.RequireClient();
        var response = await ReadAsync(PlayerService(client).GetUserStats(new()
        {
            appid = appId,
            steamid = OwnId(client)
        }).ToTask(), cancellationToken);

        var rows = response.stats
            .Where(row => row.ShouldSerializestat_id() && row.unlock_times.Count == 0)
            .Select(row => new GameStat(row.stat_id, row.ShouldSerializestat_value() ? row.stat_value : null))
            .OrderBy(row => row.Id)
            .ToArray();

        return SteamLibrary.Paginate(rows, offset, limit);
    }

    private Task<CPlayer_GetGameAchievements_Response> GetDefinitionsAsync(
        SteamClient client,
        uint appId,
        CancellationToken cancellationToken) =>
        _definitions.GetAsync(
            (client, appId),
            MetadataTtl,
            () => ReadAsync(
                PlayerService(client).GetGameAchievements(new() { appid = appId, language = "english" }).ToTask(),
                lifetime.ApplicationStopping),
            cancellationToken);

    private static float? Percent(float value) => value is >= 0 and <= 100 ? value : null;
}
