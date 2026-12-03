namespace SteamMcp.Steam;

// Failures are not cached. Individual callers can cancel without cancelling a shared fetch.
internal sealed class AsyncCache<TKey, TValue>(TimeProvider clock, int capacity) where TKey : notnull
{
    private sealed record Entry(Task<TValue> Task)
    {
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private readonly Dictionary<TKey, Entry> _entries = [];

    public Task<TValue> GetAsync(
        TKey key,
        TimeSpan ttl,
        Func<Task<TValue>> load,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_entries)
        {
            var now = clock.GetUtcNow();

            if (_entries.TryGetValue(key, out var existing) &&
                (!existing.Task.IsCompleted || existing.ExpiresAt > now))
            {
                return existing.Task.WaitAsync(cancellationToken);
            }

            _entries.Remove(key);
            if (_entries.Count >= capacity)
            {
                var eviction = _entries
                    .Where(pair => pair.Value.Task.IsCompleted)
                    .OrderBy(pair => pair.Value.ExpiresAt)
                    .FirstOrDefault();

                if (eviction.Value is null)
                {
                    throw new SteamUnavailableException("The Steam cache is busy. Retry shortly.");
                }

                _entries.Remove(eviction.Key);
            }

            var completion = new TaskCompletionSource<TValue>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entry = new Entry(completion.Task);
            _entries.Add(key, entry);
            _ = LoadAsync(key, entry, completion, ttl, load);

            return completion.Task.WaitAsync(cancellationToken);
        }
    }

    private async Task LoadAsync(
        TKey key,
        Entry entry,
        TaskCompletionSource<TValue> completion,
        TimeSpan ttl,
        Func<Task<TValue>> load)
    {
        try
        {
            var value = await load();

            lock (_entries)
            {
                entry.ExpiresAt = clock.GetUtcNow() + ttl;
                completion.SetResult(value);
            }
        }
        catch (Exception error)
        {
            lock (_entries)
            {
                _entries.Remove(key);
                completion.SetException(error);
                // The caller might have cancelled while the loader was still running.
                _ = completion.Task.Exception;
            }
        }
    }
}
