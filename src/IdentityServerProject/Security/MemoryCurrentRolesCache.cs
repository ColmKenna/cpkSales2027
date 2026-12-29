using IdentityServerProject.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned <see cref="IMemoryCache" />-backed current-roles cache and invalidator.
///     Caches non-null <see cref="CurrentRolesSnapshot" /> entries for the short TTL configured in
///     <see cref="IdentityServerCachingOptions.CurrentRolesExpirationSeconds" /> and supports
///     immediate post-commit per-user and full-epoch eviction.
/// </summary>
public sealed class MemoryCurrentRolesCache : ICurrentRolesCache, ICurrentRolesCacheInvalidator
{
    private const string CacheKeyPrefix = "CurrentRoles:";

    private readonly IMemoryCache _memoryCache;
    private readonly IdentityServerCachingOptions _cachingOptions;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _publicationLock = new();
    private long _epoch;
    private long _revision;

    public MemoryCurrentRolesCache(
        IMemoryCache memoryCache,
        IOptions<IdentityServerCachingOptions> cachingOptions,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(memoryCache);
        ArgumentNullException.ThrowIfNull(cachingOptions);

        _memoryCache = memoryCache;
        _cachingOptions = cachingOptions.Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async ValueTask<CurrentRolesSnapshot?> GetOrFetchAsync(
        string userId,
        Func<CancellationToken, Task<CurrentRolesSnapshot?>> fetchAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetchAsync);

        if (string.IsNullOrEmpty(userId))
            return null;

        long revision = Volatile.Read(ref _revision);
        long epoch = Volatile.Read(ref _epoch);
        string key = CacheKey(epoch, userId);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (_memoryCache.TryGetValue(key, out CachedCurrentRoles? cached)
            && cached is not null
            && cached.ExpiresAtUtc > now)
        {
            return cached.Snapshot;
        }

        CurrentRolesSnapshot? snapshot = await fetchAsync(cancellationToken);

        // Serialize publication with eviction, never the fetch. An invalidation can cost an unrelated
        // in-flight miss one extra fetch, but leaves cached users alone and needs no per-user counters.
        lock (_publicationLock)
        {
            if (_revision != revision || _epoch != epoch)
                return snapshot;

            if (snapshot is null)
                _memoryCache.Remove(key);
            else if (_cachingOptions.CurrentRolesExpirationSeconds > 0)
            {
                TimeSpan ttl = TimeSpan.FromSeconds(_cachingOptions.CurrentRolesExpirationSeconds);
                _memoryCache.Set(
                    key,
                    new CachedCurrentRoles(snapshot, _timeProvider.GetUtcNow().Add(ttl)),
                    new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl });
            }
        }

        return snapshot;
    }

    public void InvalidateUser(string userId)
    {
        if (string.IsNullOrEmpty(userId))
            return;

        lock (_publicationLock)
        {
            _revision++;
            _memoryCache.Remove(CacheKey(Volatile.Read(ref _epoch), userId));
        }
    }

    public void InvalidateAll()
    {
        Interlocked.Increment(ref _epoch);
    }

    internal static string CacheKey(long epoch, string userId) => $"{CacheKeyPrefix}{epoch}:{userId}";

    private sealed record CachedCurrentRoles(CurrentRolesSnapshot Snapshot, DateTimeOffset ExpiresAtUtc);
}
