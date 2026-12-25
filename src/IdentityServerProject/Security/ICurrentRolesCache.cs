namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned cache for user account status and role memberships read by <c>GET /api/me/roles</c>.
/// </summary>
public interface ICurrentRolesCache
{
    /// <summary>
    ///     Returns the cached role snapshot for <paramref name="userId" /> when present and unexpired,
    ///     or invokes <paramref name="fetchAsync" /> to load it from the backing store and caches
    ///     non-null results for the configured TTL.
    /// </summary>
    ValueTask<CurrentRolesSnapshot?> GetOrFetchAsync(
        string userId,
        Func<CancellationToken, Task<CurrentRolesSnapshot?>> fetchAsync,
        CancellationToken cancellationToken = default);
}
