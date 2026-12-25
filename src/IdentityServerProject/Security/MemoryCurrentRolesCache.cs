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
    private long _epoch;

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

        if (snapshot is null)
        {
            // Never cache missing/deleted users so newly created accounts do not receive stale 403s.
            _memoryCache.Remove(key);
            return null;
        }

        TimeSpan ttl = TimeSpan.FromSeconds(_cachingOptions.CurrentRolesExpirationSeconds);
        if (ttl > TimeSpan.Zero && Volatile.Read(ref _epoch) == epoch)
        {
            DateTimeOffset expiresAtUtc = _timeProvider.GetUtcNow().Add(ttl);
            _memoryCache.Set(
                key,
                new CachedCurrentRoles(snapshot, expiresAtUtc),
                new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl });
        }

        return snapshot;
    }

    public void InvalidateUser(string userId)
    {
        if (string.IsNullOrEmpty(userId))
            return;

        long epoch = Volatile.Read(ref _epoch);
        _memoryCache.Remove(CacheKey(epoch, userId));
    }

    public void InvalidateAll()
    {
        Interlocked.Increment(ref _epoch);
    }

    internal static string CacheKey(long epoch, string userId) => $"{CacheKeyPrefix}{epoch}:{userId}";

    private sealed record CachedCurrentRoles(CurrentRolesSnapshot Snapshot, DateTimeOffset ExpiresAtUtc);
}
