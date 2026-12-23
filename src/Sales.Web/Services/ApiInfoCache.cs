using Microsoft.Extensions.Caching.Memory;

namespace Sales.Web.Services;

/// <summary>
///     Keeps the Sales.Api description for a few minutes. Registered once for the whole site, so that
///     visitors who arrive while a request is running wait for that one instead of each sending their own.
/// </summary>
public sealed class ApiInfoCache(IMemoryCache cache)
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(5);

    private static readonly object CacheKey = new();
    private readonly Lock _lock = new();
    private Task<ApiInfoDto?>? _running;

    /// <summary>
    ///     Returns the kept description, or what the running or a new request brings back. A failed request
    ///     is not kept. Cancelling stops only this caller's wait.
    /// </summary>
    public Task<ApiInfoDto?> GetOrFetchAsync(Func<Task<ApiInfoDto?>> fetchAsync, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (cache.TryGetValue(CacheKey, out ApiInfoDto? cached) && cached is not null)
                return Task.FromResult<ApiInfoDto?>(cached);

            if (_running is not { IsCompleted: false })
                _running = FetchAndKeepAsync(fetchAsync);
            return _running.WaitAsync(cancellationToken);
        }
    }

    private async Task<ApiInfoDto?> FetchAndKeepAsync(Func<Task<ApiInfoDto?>> fetchAsync)
    {
        ApiInfoDto? info = await fetchAsync();
        if (info is not null)
            cache.Set(CacheKey, info, Duration);

        return info;
    }
}
