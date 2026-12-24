namespace IdentityServerProject.Configuration;

/// <summary>
///     Lets the members of one role read who is in another, through <c>/api/role-members</c>. Each entry of
///     the <c>RoleDirectories</c> section allows one such pair. Without entries, nobody can read any role.
/// </summary>
public sealed class RoleDirectoryOptions
{
    public const string SectionName = "RoleDirectories";

    /// <summary>The role whose members can be read.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>The role that a caller must hold to read them.</summary>
    public string ReadableBy { get; set; } = string.Empty;
}
