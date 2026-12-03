using Microsoft.Extensions.Logging.Abstractions;
using SteamKit2;
using SteamMcp.Steam;

namespace SteamMcp.Tests;

public sealed class SteamStateTests
{
    [Fact]
    public async Task CredentialsReplaceAtomicallyAndModesAreChecked()
    {
        using var temp = new TemporaryData();
        var store = new CredentialStore(temp.Options);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(CredentialState.Missing, (await store.ReadAsync(token)).State);

        await store.WriteAsync(new("example", "old"), token);
        await store.WriteAsync(new("example", "new"), token);
        Assert.Equal(new SteamCredentials("example", "new"), (await store.ReadAsync(token)).Credentials);
        Assert.Equal((UnixFileMode)0x1C0, File.GetUnixFileMode(temp.Options.DataDirectory));
        var file = Assert.Single(Directory.GetFiles(temp.Options.DataDirectory));
        Assert.Equal((UnixFileMode)0x180, File.GetUnixFileMode(file));

        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.OtherRead);
        Assert.Equal(CredentialState.Invalid, (await store.ReadAsync(token)).State);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await File.WriteAllTextAsync(file, "broken", token);
        Assert.Equal(CredentialState.Invalid, (await store.ReadAsync(token)).State);
        store.Delete();
        Assert.Equal(CredentialState.Missing, (await store.ReadAsync(token)).State);
    }

    [Fact]
    public async Task TransientFailureReconnectsAndRejectedTokenDoesNotRetry()
    {
        using var temp = new TemporaryData();
        var options = temp.Options;
        var store = new CredentialStore(options);
        var token = TestContext.Current.CancellationToken;
        await store.WriteAsync(new("example", "token"), token);
        var calls = 0;
        var first = new FakeLink(EResult.NoConnection);
        var second = new FakeLink(EResult.Expired);
        using var session = new SteamSession(store, () => Interlocked.Increment(ref calls) == 1 ? first : second,
            options, TimeProvider.System, NullLogger<SteamSession>.Instance);

        await session.StartAsync(token);
        await WaitForStateAsync(session, SteamState.Reconnecting, token);
        await WaitForStateAsync(session, SteamState.ReauthenticationRequired, token);
        Assert.Equal(2, calls);
        Assert.Contains("steam-mcp login", Assert.Throws<SteamUnavailableException>(() => session.RequireClient()).Message);
        await session.StopAsync(token);
        Assert.True(first.Disposed && second.Disposed);
    }

    [Fact]
    public async Task CredentialsCanBeRemovedWhileListening()
    {
        using var temp = new TemporaryData();
        var store = new CredentialStore(temp.Options);
        var token = TestContext.Current.CancellationToken;
        await store.WriteAsync(new("example", "token"), token);
        var link = new FakeLink(EResult.OK);
        using var session = new SteamSession(store, () => link, temp.Options, TimeProvider.System, NullLogger<SteamSession>.Instance);
        await session.StartAsync(token);
        await WaitForStateAsync(session, SteamState.Ready, token);
        store.Delete();
        await WaitForStateAsync(session, SteamState.MissingCredentials, token);
        Assert.True(link.Disposed);
        await session.StopAsync(token);
    }

    [Fact]
    public async Task CacheCoalescesAndDoesNotCacheFailuresOrCallerCancellation()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new ManualClock(LibraryTests.Now);
        var cache = new AsyncCache<int, int>(clock, 2);
        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<int> Load()
        {
            calls++;
            return pending.Task;
        }
        var ttl = TimeSpan.FromSeconds(10);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var abandoned = cache.GetAsync(1, ttl, Load, cancel.Token);
        var waiting = cache.GetAsync(1, ttl, Load, token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        pending.SetResult(7);
        Assert.Equal(7, await waiting);
        Assert.Equal(7, await cache.GetAsync(1, ttl, Load, token));
        Assert.Equal(1, calls);
        clock.Advance(ttl);

        await Assert.ThrowsAsync<IOException>(() => cache.GetAsync(1, ttl, () => throw new IOException(), token));
        Assert.Equal(9, await cache.GetAsync(1, ttl, () => Task.FromResult(9), token));
    }

    private static async Task WaitForStateAsync(SteamSession session, SteamState state, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (session.Status.State != state)
        {
            await Task.Delay(10, deadline.Token);
        }
    }

    private sealed class FakeLink(EResult result) : ISteamLink
    {
        public SteamClient Client { get; } = new();
        public IReadOnlySet<ulong>? Friends => null;
        public IReadOnlyList<SteamApps.LicenseListCallback.License>? Licenses => null;
        public bool Disposed { get; private set; }

        public Task ConnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<EResult> LogOnAsync(SteamCredentials credentials, CancellationToken cancellationToken) =>
            Task.FromResult(result);
        public async Task<EResult> WaitForDisconnectAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return EResult.NoConnection;
        }
        public void Dispose() => Disposed = true;
    }
}

internal sealed class TemporaryData : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("steam-mcp-tests-");
    public AppOptions Options => new() { DataDirectory = Path.Combine(_root.FullName, "state") };
    public void Dispose() => _root.Delete(recursive: true);
}
