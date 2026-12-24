namespace Sales.Api.Features.Catalog;

/// <summary>
///     A named group of products that are sold together, such as "Summer 2027". The specification calls it a Range.
///     A product can be in any number of them, or in none.
/// </summary>
internal sealed class ProductRange
{
    public int Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Unique among active ranges only, so that a name can be used again once its range is archived.</summary>
    public required string NormalizedName { get; init; }

    public bool IsArchived { get; init; }
    public ICollection<RangeProduct> Products { get; init; } = [];
}

internal sealed class RangeProduct
{
    public int RangeId { get; init; }
    public Guid ProductId { get; init; }
}
