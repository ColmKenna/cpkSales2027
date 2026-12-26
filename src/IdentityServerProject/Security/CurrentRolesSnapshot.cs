namespace IdentityServerProject.Security;

/// <summary>
///     Immutable snapshot of a user's account status and role memberships cached for
///     <c>GET /api/me/roles</c>. Lockout expiry is evaluated against <see cref="LockoutEnd" />
///     on every read using <see cref="TimeProvider" />.
/// </summary>
public sealed record CurrentRolesSnapshot(
    string Id,
    string? FullName,
    string? Email,
    bool EmailConfirmed,
    DateTimeOffset? LockoutEnd,
    IReadOnlyList<string?> Roles);
