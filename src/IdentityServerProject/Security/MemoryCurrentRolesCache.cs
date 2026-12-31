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

    private readonly RevisionedMemoryCache<CurrentRolesSnapshot> _cache;
    private long _epoch;

    public MemoryCurrentRolesCache(
        IMemoryCache memoryCache,
        IOptions<IdentityServerCachingOptions> cachingOptions,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(memoryCache);
        ArgumentNullException.ThrowIfNull(cachingOptions);

        _cache = new RevisionedMemoryCache<CurrentRolesSnapshot>(
            memoryCache, timeProvider ?? TimeProvider.System, cachingOptions.Value.CurrentRolesExpirationSeconds);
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
        return await _cache.GetOrFetchAsync(
            CacheKey(epoch, userId), fetchAsync, _ => Volatile.Read(ref _epoch) == epoch, cancellationToken);
    }

    public void InvalidateUser(string userId)
    {
        if (!string.IsNullOrEmpty(userId))
            _cache.Evict(CacheKey(Volatile.Read(ref _epoch), userId));
    }

    public void InvalidateAll()
    {
        Interlocked.Increment(ref _epoch);
    }

    internal static string CacheKey(long epoch, string userId) => $"{CacheKeyPrefix}{epoch}:{userId}";
}
