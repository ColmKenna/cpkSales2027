namespace Sales.Api.Features.Catalog;

/// <summary>A price that an item has, or had, before tax. Prices are only ever added, so they form a history.</summary>
internal sealed class BasePrice
{
    public int Id { get; init; }
    public Guid CatalogItemId { get; init; }
    public decimal Price { get; init; }

    /// <summary>Null when unknown: sample items, and prices from before the history was kept.</summary>
    public DateTimeOffset? EffectiveFromUtc { get; init; }
}
