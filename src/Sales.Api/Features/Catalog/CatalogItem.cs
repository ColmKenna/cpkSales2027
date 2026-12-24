namespace Sales.Api.Features.Catalog;

internal sealed class CatalogItem
{
    public Guid Id { get; init; }
    public required string Sku { get; init; }
    public required string Name { get; init; }

    /// <summary>The current base price, which is also the last of <see cref="BasePrices" /> that has started.</summary>
    public decimal UnitPrice { get; set; }

    public ICollection<BasePrice> BasePrices { get; init; } = [];

    /// <summary>What the base price is for one of.</summary>
    public UnitOfMeasure Unit { get; init; }

    /// <summary>Null for an item that nobody has put in a category yet.</summary>
    public int? CategoryId { get; init; }

    public Category? Category { get; init; }

    /// <summary>Null for a product that anyone may see and order.</summary>
    public int? RestrictionGroupId { get; init; }

    public RestrictionGroup? RestrictionGroup { get; init; }

    /// <summary>Creates an item whose price history starts with the price it is added with.</summary>
    public static CatalogItem Create(
        Guid id,
        string sku,
        string name,
        decimal unitPrice,
        int? categoryId = null,
        DateTimeOffset? effectiveFromUtc = null) =>
        new()
        {
            Id = id,
            Sku = sku,
            Name = name,
            UnitPrice = unitPrice,
            BasePrices = [new BasePrice { Price = unitPrice, EffectiveFromUtc = effectiveFromUtc }],
            CategoryId = categoryId
        };
}
