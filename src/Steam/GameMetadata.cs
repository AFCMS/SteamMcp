using SteamKit2;
using SteamKit2.Internal;
using SteamMcp.Library;

namespace SteamMcp.Steam;

public sealed record GameDetails(
    uint AppId,
    string? Name,
    string? Type,
    DateTimeOffset? SteamReleaseDate,
    DateTimeOffset? OriginalReleaseDate,
    IReadOnlyList<string>? Developers,
    IReadOnlyList<string>? Publishers,
    bool? Windows,
    bool? Linux,
    bool? MacOS,
    string? SteamDeckCompatibility,
    uint? ParentAppId,
    IReadOnlyList<uint>? KnownDlcAppIds,
    int? KnownDlcCount);

public sealed record OwnedDlcPage(Page<uint> OwnedAppIds, int KnownRelatedCount, bool LicenseDataComplete);

internal sealed partial class SteamData
{
    private sealed record Product(StoreItem? StoreItem, KeyValue? Pics, uint[]? Dlc);
    private sealed record Entitlements(HashSet<uint> Apps, bool Complete);

    private readonly AsyncCache<(SteamClient, uint), Product> _products = new(clock, 256);
    private readonly AsyncCache<
        (SteamClient, IReadOnlyList<SteamApps.LicenseListCallback.License>),
        Entitlements> _entitlements = new(clock, 4);

    private TimeSpan MetadataTtl => TimeSpan.FromSeconds(options.MetadataTtlSeconds);

    public async Task<GameDetails> GetDetailsAsync(uint appId, CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);

        var product = await GetProductAsync(session.RequireClient(), appId, cancellationToken);
        var item = product.StoreItem;
        var platforms = item?.platforms;
        var common = product.Pics?["common"];

        return new(
            appId,
            Text(item?.name) ?? Text(common?["name"].Value),
            item?.ShouldSerializetype() == true ? item.type.ToString() : Text(common?["type"].Value),
            SteamTime(item?.release?.steam_release_date ?? 0),
            SteamTime(item?.release?.original_release_date ?? 0),
            Names(item?.basic_info?.developers.Select(developer => developer.name)),
            Names(item?.basic_info?.publishers.Select(publisher => publisher.name)),
            platforms?.ShouldSerializewindows() == true ? platforms.windows : null,
            platforms?.ShouldSerializesteamos_linux() == true ? platforms.steamos_linux : null,
            platforms?.ShouldSerializemac() == true ? platforms.mac : null,
            platforms?.ShouldSerializesteam_deck_compat_category() == true
                ? platforms.steam_deck_compat_category.ToString()
                : null,
            item?.related_items is { parent_appid: > 0 } related
                ? related.parent_appid
                : Positive(product.Pics?["common"]["parent"].AsUnsignedInteger()),
            product.Dlc?.Take(100).ToArray(),
            product.Dlc?.Length);
    }

    public async Task<OwnedDlcPage> GetOwnedDlcsAsync(
        uint appId,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        SteamLibrary.ValidateAppId(appId);
        SteamLibrary.ValidatePage(offset, limit);

        var link = session.RequireLink();
        var product = await GetProductAsync(link.Client, appId, cancellationToken);
        var related = product.Dlc
            ?? throw new SteamUnavailableException("Steam did not expose a DLC list for this AppID.");

        if (related.Length == 0)
        {
            return new(new([], 0, null), 0, true);
        }

        var licenses = link.Licenses
            ?? throw new SteamUnavailableException("Steam has not supplied the account's license list. Retry shortly.");

        var owned = await _entitlements.GetAsync(
            (link.Client, licenses),
            MetadataTtl,
            () => LoadEntitlementsAsync(link.Client, licenses),
            cancellationToken);

        var matches = related.Where(owned.Apps.Contains).ToArray();
        return new(SteamLibrary.Paginate(matches, offset, limit), related.Length, owned.Complete);
    }

    private Task<Product> GetProductAsync(SteamClient client, uint appId, CancellationToken cancellationToken) =>
        _products.GetAsync(
            (client, appId),
            MetadataTtl,
            () => LoadProductAsync(client, appId),
            cancellationToken);

    private async Task<Product> LoadProductAsync(SteamClient client, uint appId)
    {
        var cancellationToken = lifetime.ApplicationStopping;
        var store = client.GetHandler<SteamUnifiedMessages>()!.CreateService<StoreBrowse>();
        var request = new CStoreBrowse_GetItems_Request
        {
            context = new() { language = "english" },
            data_request = new()
            {
                include_basic_info = true,
                include_release = true,
                include_platforms = true
            }
        };
        request.ids.Add(new() { appid = appId });

        var storeTask = OptionalAsync(async () =>
            (await ReadAsync(store.GetItems(request).ToTask(), cancellationToken)).store_items
                .FirstOrDefault(item => item.appid == appId && item.success == (uint)EResult.OK));
        var picsTask = OptionalAsync(() => ReadPicsAsync(client, appId, cancellationToken));

        await Task.WhenAll(storeTask, picsTask);

        var item = await storeTask;
        var pics = await picsTask;
        if (item is null && pics is null)
        {
            throw new SteamUnavailableException("Steam did not return metadata for this AppID.");
        }

        var dlc = pics?["extended"]["listofdlc"].Value;
        return new(
            item,
            pics,
            dlc?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(ParseAppId)
                .Where(id => id != 0)
                .Distinct()
                .Order()
                .ToArray());
    }

    private async Task<KeyValue?> ReadPicsAsync(SteamClient client, uint appId, CancellationToken cancellationToken)
    {
        var apps = client.GetHandler<SteamApps>()!;
        var tokens = await WaitAsync(
            apps.PICSGetAccessTokens(appId, package: null).ToTask(),
            cancellationToken);

        var request = new SteamApps.PICSRequest(appId, tokens.AppTokens.GetValueOrDefault(appId));
        var response = await WaitAsync(
            apps.PICSGetProductInfo(app: request, package: null).ToTask(),
            cancellationToken);

        return response.Results?.SelectMany(part => part.Apps.Values)
            .FirstOrDefault(app => app.ID == appId && app.KeyValues.Children.Count != 0)?.KeyValues;
    }

    private async Task<Entitlements> LoadEntitlementsAsync(
        SteamClient client,
        IReadOnlyList<SteamApps.LicenseListCallback.License> licenses)
    {
        const ELicenseFlags excluded =
            ELicenseFlags.Borrowed |
            ELicenseFlags.NonPermanent |
            ELicenseFlags.Expired |
            ELicenseFlags.CancelledByAdmin |
            ELicenseFlags.CancelledByUser |
            ELicenseFlags.CancelledByPartner |
            ELicenseFlags.Pending |
            ELicenseFlags.NotActivated |
            ELicenseFlags.CancelledByFriendlyFraudLock |
            ELicenseFlags.RegionRestrictionExpired;

        var accountId = client.SteamID?.AccountID ?? 0;
        var packages = licenses
            .Where(license =>
                license.PackageID != 0 &&
                (license.LicenseFlags & excluded) == 0 &&
                (license.OwnerAccountID == 0 || license.OwnerAccountID == accountId))
            .DistinctBy(license => license.PackageID)
            .ToArray();

        var appIds = new HashSet<uint>();
        var resolved = new HashSet<uint>();
        var apps = client.GetHandler<SteamApps>()!;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(options.RequestTimeout);

        try
        {
            foreach (var chunk in packages.Chunk(128))
            {
                var requests = chunk.Select(package =>
                    new SteamApps.PICSRequest(package.PackageID, package.AccessToken));
                var response = await WaitAsync(apps.PICSGetProductInfo([], requests).ToTask(), deadline.Token);

                foreach (var package in response.Results?.SelectMany(part => part.Packages.Values) ?? [])
                {
                    if (package.MissingToken || package.KeyValues.Children.Count == 0)
                    {
                        continue;
                    }

                    resolved.Add(package.ID);
                    foreach (var child in package.KeyValues["appids"].Children)
                    {
                        if (ParseAppId(child.Value) is > 0 and var appId)
                        {
                            appIds.Add(appId);
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            if (resolved.Count == 0)
            {
                throw new SteamUnavailableException("Steam did not supply package metadata in time.");
            }
        }

        return new(appIds, resolved.Count == packages.Length);
    }

    private static async Task<T?> OptionalAsync<T>(Func<Task<T?>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (SteamUnavailableException)
        {
            return null;
        }
    }

    private static uint ParseAppId(string? value) => uint.TryParse(value, out var id) ? id : 0;
    private static uint? Positive(uint? value) => value is > 0 ? value : null;
    private static string[]? Names(IEnumerable<string>? names) =>
        names?.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().Take(100).ToArray();
}
