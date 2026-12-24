namespace Sales.Api.Features.Catalog;

internal sealed class CatalogItem
{
    public Guid Id { get; init; }
    public required string Sku { get; init; }
    public required string Name { get; init; }
    public decimal UnitPrice { get; init; }

    /// <summary>Null for an item that nobody has put in a category yet.</summary>
    public int? CategoryId { get; init; }

    public Category? Category { get; init; }
}
