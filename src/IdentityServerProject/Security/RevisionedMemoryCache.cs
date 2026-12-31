using Microsoft.Extensions.Caching.Memory;

namespace IdentityServerProject.Security;

/// <summary>
///     Keeps values that were read from a database for a short time, and never one that was read before an eviction
///     and arrived after it.
/// </summary>
internal sealed class RevisionedMemoryCache<T>(IMemoryCache memoryCache, TimeProvider timeProvider, int expirationSeconds)
    where T : class
{
    private readonly Lock _publicationLock = new();
    private long _revision;

    /// <summary>
    ///     Returns the value under a key, or fetches it. What <paramref name="mayKeep" /> refuses once it has been fetched
    ///     is returned but not kept, and neither is null. Nothing is kept when the expiration is not positive.
    /// </summary>
    public async ValueTask<T?> GetOrFetchAsync(
        string key,
        Func<CancellationToken, Task<T?>> fetchAsync,
        Func<T, bool> mayKeep,
        CancellationToken cancellationToken)
    {
        long revision = Volatile.Read(ref _revision);
        if (memoryCache.TryGetValue(key, out Entry? cached) && cached is not null &&
            cached.ExpiresAtUtc > timeProvider.GetUtcNow())
            return cached.Value;

        T? value = await fetchAsync(cancellationToken);

        // Serialize publication with eviction, never the fetch. An invalidation can cost an unrelated
        // in-flight miss one extra fetch, but leaves cached users alone and needs no per-user counters.
        lock (_publicationLock)
        {
            if (_revision != revision)
                return value;

            TimeSpan ttl = TimeSpan.FromSeconds(expirationSeconds);
            if (value is null || !mayKeep(value))
                memoryCache.Remove(key);
            else if (ttl > TimeSpan.Zero)
                memoryCache.Set(
                    key,
                    new Entry(value, timeProvider.GetUtcNow().Add(ttl)),
                    new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl });
        }

        return value;
    }

    /// <summary>Drops the value under a key, and whatever is being fetched now.</summary>
    public void Evict(string key)
    {
        lock (_publicationLock)
        {
            _revision++;
            memoryCache.Remove(key);
        }
    }

    private sealed record Entry(T Value, DateTimeOffset ExpiresAtUtc);
}
