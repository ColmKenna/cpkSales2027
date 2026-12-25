namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned invalidator for evicting cached current-role snapshots immediately after an
///     EF Core write commits.
/// </summary>
public interface ICurrentRolesCacheInvalidator
{
    /// <summary>
    ///     Evicts the cached current-role snapshot for <paramref name="userId" />.
    /// </summary>
    void InvalidateUser(string userId);

    /// <summary>
    ///     Invalidates all cached current-role snapshots (for example, after a role is modified or deleted).
    /// </summary>
    void InvalidateAll();
}

/// <summary>
///     Default no-op invalidator used when <see cref="Data.ApplicationDbContext" /> is constructed
///     outside the host DI container (such as in design-time factories or standalone unit tests).
/// </summary>
public sealed class NoOpCurrentRolesCacheInvalidator : ICurrentRolesCacheInvalidator
{
    public static NoOpCurrentRolesCacheInvalidator Instance { get; } = new();

    private NoOpCurrentRolesCacheInvalidator()
    {
    }

    public void InvalidateUser(string userId)
    {
    }

    public void InvalidateAll()
    {
    }
}
