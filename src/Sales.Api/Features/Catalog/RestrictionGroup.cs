namespace Sales.Api.Features.Catalog;

/// <summary>
///     A named restriction, such as "Pharmacy-only medicines", that a product can be in. An archived group
///     keeps its products but takes no new ones.
/// </summary>
internal sealed class RestrictionGroup
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
    public bool IsArchived { get; init; }
}
