using SteamKit2;

namespace SteamMcp.Steam;

internal enum SteamState
{
    MissingCredentials,
    InvalidCredentials,
    Connecting,
    Connected,
    Ready,
    Reconnecting,
    ReauthenticationRequired
}

internal sealed record SteamStatus(SteamState State, ISteamLink? Link = null)
{
    public SteamClient? Client => Link?.Client;
}

internal sealed class SteamSession(
    CredentialStore store,
    Func<ISteamLink> makeLink,
    AppOptions options,
    TimeProvider clock,
    ILogger<SteamSession> logger) : BackgroundService
{
    private SteamStatus _status = new(SteamState.Connecting);
    private static readonly TimeSpan CredentialCheckInterval = TimeSpan.FromSeconds(2);

    public SteamStatus Status => Volatile.Read(ref _status);

    public SteamClient RequireClient() => RequireLink().Client;

    public ISteamLink RequireLink()
    {
        var status = Status;

        return status is { Link: not null, Client: { IsConnected: true, SteamID: not null } }
            ? status.Link
            : throw new SteamUnavailableException(status.State switch
            {
                SteamState.MissingCredentials =>
                    "Steam login is missing. Run steam-mcp login using the server's data directory.",
                SteamState.InvalidCredentials =>
                    "Steam credentials are unreadable. Check data directory mode 0700 and file mode 0600, " +
                    "then run steam-mcp login.",
                SteamState.ReauthenticationRequired =>
                    "Steam rejected the saved login. Run steam-mcp login to authenticate again.",
                _ => "The Steam connection is not ready. Retry shortly."
            });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SteamCredentials? previous = null;
        SteamCredentials? rejected = null;
        var failures = 0;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var saved = await store.ReadAsync(stoppingToken);

                if (saved.Credentials != previous)
                {
                    failures = 0;
                }

                previous = saved.Credentials;

                if (saved.Credentials is null || saved.Credentials == rejected)
                {
                    SetStatus(saved.State switch
                    {
                        CredentialState.Missing => SteamState.MissingCredentials,
                        CredentialState.Invalid => SteamState.InvalidCredentials,
                        _ => SteamState.ReauthenticationRequired
                    });
                    await Task.Delay(CredentialCheckInterval, clock, stoppingToken);
                    continue;
                }

                var result = EResult.NoConnection;

                try
                {
                    using var link = makeLink();
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    attempt.CancelAfter(options.RequestTimeout);

                    SetStatus(SteamState.Connecting);
                    await link.ConnectAsync(attempt.Token);
                    SetStatus(SteamState.Connected);
                    result = await link.LogOnAsync(saved.Credentials, attempt.Token);

                    if (result == EResult.OK)
                    {
                        SetStatus(SteamState.Ready, link);
                        failures = 0;
                        result = await WatchAsync(link, saved.Credentials, stoppingToken);
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    // Do not log exceptions from SteamKit or credential operations.
                    logger.LogDebug("Steam connection attempt ended ({FailureType}).", error.GetType().Name);
                    result = EResult.NoConnection;
                }

                if (IsRejected(result))
                {
                    rejected = saved.Credentials;
                    SetStatus(SteamState.ReauthenticationRequired);
                }
                else if (result != EResult.OK)
                {
                    SetStatus(SteamState.Reconnecting);
                    await Task.Delay(Backoff(failures++, Random.Shared.NextDouble()), clock, stoppingToken);
                }
                else
                {
                    SetStatus(SteamState.Connecting);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            SetStatus(SteamState.Connecting);
        }
    }

    private async Task<EResult> WatchAsync(
        ISteamLink link,
        SteamCredentials credentials,
        CancellationToken stoppingToken)
    {
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var disconnected = link.WaitForDisconnectAsync(watch.Token);

        try
        {
            while (!disconnected.IsCompleted)
            {
                var check = Task.Delay(CredentialCheckInterval, clock, watch.Token);

                if (await Task.WhenAny(disconnected, check) == disconnected)
                {
                    break;
                }

                await check;

                if ((await store.ReadAsync(watch.Token)).Credentials != credentials)
                {
                    return EResult.OK;
                }
            }

            return await disconnected;
        }
        finally
        {
            await watch.CancelAsync();

            try
            {
                await disconnected;
            }
            catch (OperationCanceledException) when (watch.IsCancellationRequested)
            {
            }
        }
    }

    private void SetStatus(SteamState state, ISteamLink? link = null) =>
        Volatile.Write(ref _status, new(state, link));

    internal static bool IsRejected(EResult result) =>
        result is EResult.AccessDenied or EResult.InvalidPassword or EResult.Expired or EResult.Revoked
            or EResult.AccountLogonDenied or EResult.InvalidLoginAuthCode or EResult.AccountDisabled;

    internal static TimeSpan Backoff(int failures, double jitter) =>
        TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Min(failures, 6))) * (0.5 + jitter * 0.5));
}
