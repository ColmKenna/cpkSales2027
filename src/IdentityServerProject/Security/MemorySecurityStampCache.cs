using IdentityServerProject.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned <see cref="IMemoryCache" />-backed security stamp cache and invalidator.
///     Caches non-empty security stamps for the short TTL configured in
///     <see cref="IdentityServerCachingOptions.SecurityStampExpirationSeconds" /> and supports
///     immediate post-commit eviction on admin writes.
/// </summary>
public sealed class MemorySecurityStampCache : ISecurityStampCache, ISecurityStampCacheInvalidator
{
    private const string CacheKeyPrefix = "SecurityStamp:";

    private readonly RevisionedMemoryCache<string> _cache;

    public MemorySecurityStampCache(
        IMemoryCache memoryCache,
        IOptions<IdentityServerCachingOptions> cachingOptions,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(memoryCache);
        ArgumentNullException.ThrowIfNull(cachingOptions);

        _cache = new RevisionedMemoryCache<string>(
            memoryCache, timeProvider ?? TimeProvider.System, cachingOptions.Value.SecurityStampExpirationSeconds);
    }

    public async ValueTask<string?> GetOrFetchAsync(
        string userId,
        Func<CancellationToken, Task<string?>> fetchAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetchAsync);

        if (string.IsNullOrEmpty(userId))
            return null;

        // Never cache missing/deleted users or null stamps as valid.
        return await _cache.GetOrFetchAsync(
            CacheKey(userId), fetchAsync, stamp => stamp.Length > 0, cancellationToken);
    }

    public Task InvalidateUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(userId))
            _cache.Evict(CacheKey(userId));
        return Task.CompletedTask;
    }

    internal static string CacheKey(string userId) => $"{CacheKeyPrefix}{userId}";
}
