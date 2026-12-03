using System.Collections.Frozen;
using SteamKit2;

namespace SteamMcp.Steam;

// One link owns one SteamKit callback stream. Unified-message jobs are completed by SteamKit
// when their packets arrive, independently of the consumer draining state callbacks.
internal interface ISteamLink : IDisposable
{
    SteamClient Client { get; }
    IReadOnlySet<ulong>? Friends { get; }
    IReadOnlyList<SteamApps.LicenseListCallback.License>? Licenses { get; }

    Task ConnectAsync(CancellationToken cancellationToken);
    Task<EResult> LogOnAsync(SteamCredentials credentials, CancellationToken cancellationToken);
    Task<EResult> WaitForDisconnectAsync(CancellationToken cancellationToken);
}

internal sealed class SteamLink(uint loginId) : ISteamLink
{
    private FrozenSet<ulong>? _friends;
    private IReadOnlyList<SteamApps.LicenseListCallback.License>? _licenses;

    public SteamClient Client { get; } = new();
    public IReadOnlySet<ulong>? Friends => Volatile.Read(ref _friends);
    public IReadOnlyList<SteamApps.LicenseListCallback.License>? Licenses => Volatile.Read(ref _licenses);

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        Client.Connect();

        while (true)
        {
            switch (await ReadCallbackAsync(cancellationToken))
            {
                case SteamClient.ConnectedCallback:
                    return;

                case SteamClient.DisconnectedCallback:
                    throw new SteamUnavailableException("Could not reach Steam.");
            }
        }
    }

    public async Task<EResult> LogOnAsync(SteamCredentials credentials, CancellationToken cancellationToken)
    {
        Client.GetHandler<SteamUser>()!.LogOn(new SteamUser.LogOnDetails
        {
            Username = credentials.AccountName,
            // Despite the property name, SteamKit's QR sample passes the refresh token here.
            AccessToken = credentials.RefreshToken,
            LoginID = loginId,
            ShouldRememberPassword = true,
            ClientOSType = EOSType.LinuxUnknown
        });

        while (true)
        {
            switch (await ReadCallbackAsync(cancellationToken))
            {
                case SteamUser.LoggedOnCallback callback:
                    return callback.Result;

                case SteamClient.DisconnectedCallback:
                    return EResult.NoConnection;
            }
        }
    }

    public async Task<EResult> WaitForDisconnectAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            switch (await ReadCallbackAsync(cancellationToken))
            {
                case SteamUser.LoggedOffCallback callback:
                    return callback.Result;

                case SteamClient.DisconnectedCallback:
                    return EResult.NoConnection;
            }
        }
    }

    private async Task<CallbackMsg> ReadCallbackAsync(CancellationToken cancellationToken)
    {
        var callback = await Client.WaitForCallbackAsync(cancellationToken);

        switch (callback)
        {
            case SteamApps.LicenseListCallback licenses:
                Volatile.Write(ref _licenses, licenses.Result == EResult.OK ? licenses.LicenseList : null);
                break;

            case SteamFriends.FriendsListCallback friends when !friends.Incremental || _friends is not null:
                var updated = friends.Incremental ? _friends!.ToHashSet() : [];

                foreach (var friend in friends.FriendList)
                {
                    if (friend.Relationship == EFriendRelationship.Friend && friend.SteamID.IsIndividualAccount)
                    {
                        updated.Add(friend.SteamID.ConvertToUInt64());
                    }
                    else
                    {
                        updated.Remove(friend.SteamID.ConvertToUInt64());
                    }
                }

                Volatile.Write(ref _friends, updated.ToFrozenSet());
                break;
        }

        return callback;
    }

    public void Dispose() => Client.Disconnect();

    public static uint NewLoginId() =>
        (uint)System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue);
}

internal sealed class SteamUnavailableException(string message) : Exception(message);
