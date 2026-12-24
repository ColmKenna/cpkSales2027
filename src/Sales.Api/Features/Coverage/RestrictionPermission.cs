using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     Lets a rep see and sell the products in a restriction group. It counts only while it is active and the
///     group is not archived. Without a row, the rep has no permission.
/// </summary>
internal sealed class RestrictionPermission
{
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public int RestrictionGroupId { get; init; }
    public RestrictionGroup RestrictionGroup { get; init; } = null!;

    /// <summary>
    ///     False once the group has been archived and un-archived, until a manager grants the permission again.
    /// </summary>
    public bool IsActive { get; init; } = true;
}
