using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Directory;

/// <summary>
///     The count at or below which one location is low on a product. It beats whatever the location's profiles ask for.
///     A location that follows its profiles has none.
/// </summary>
internal sealed class LocationThreshold
{
    public required int LocationId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public decimal Threshold { get; set; }

    /// <inheritdoc cref="LocationProfileThreshold.Unit" />
    public UnitOfMeasure Unit { get; set; }
}

/// <summary>What Head Office set for a location itself, in the unit that the product had then.</summary>
internal sealed record OwnThreshold(decimal Threshold, UnitOfMeasure Unit);
