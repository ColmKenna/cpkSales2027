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
    public UnitOfMeasure Unit { get; set; }

    /// <summary>The least that can be ordered, in the unit. It is 1 for Each.</summary>
    public decimal MinimumQuantity { get; set; } = 1m;

    /// <summary>How much each step above the minimum adds, in the unit. It is 1 for Each.</summary>
    public decimal QuantityStep { get; set; } = 1m;

    /// <summary>Null for an item that nobody has put in a category yet.</summary>
    public int? CategoryId { get; init; }

    public Category? Category { get; init; }

    /// <summary>Null for a product that anyone may see and order.</summary>
    public int? RestrictionGroupId { get; init; }

    public RestrictionGroup? RestrictionGroup { get; init; }

    /// <summary>
    ///     Whether the product was ever taken out of a range. It tells one that has left its last range, which cannot
    ///     be ordered, from one that was never in any, which can.
    /// </summary>
    public bool HasLeftRange { get; init; }

    /// <summary>
    ///     What Head Office has marked the product as: Active, Discontinuing, RunOut or TemporarilyUnavailable, or
    ///     Unavailable once it is retired. A product that is not listed is Unavailable whatever this says, so read it
    ///     together with <see cref="ProductAvailabilityQueries.ListedItems" />.
    /// </summary>
    public ProductAvailability MarkedAs { get; init; }

    /// <summary>How much there was to sell when run-out began, in the product's unit. Null unless it is in run-out.</summary>
    public decimal? RunOutQuantity { get; init; }

    /// <summary>When run-out began. Null unless the product is in run-out.</summary>
    public DateTimeOffset? RunOutSinceUtc { get; init; }

    /// <summary>
    ///     The day in Ireland around which a temporarily unavailable product should be back, if Head Office knows it.
    ///     Null for any other product. Nothing changes by itself on that day.
    /// </summary>
    public DateOnly? ExpectedBack { get; init; }

    public int? ProfileId { get; init; }
    public ProductProfile? Profile { get; init; }

    public int? SupplierId { get; init; }
    public Supplier? Supplier { get; init; }

    /// <summary>Never null while the product has alternative brands.</summary>
    public int? PrimaryBrandId { get; init; }

    public Brand? PrimaryBrand { get; init; }

    /// <summary>Whether Head Office wants orders containing this product flagged on Order Detail.</summary>
    public bool IsWatched { get; set; }

    /// <summary>Optional note shown to Head Office beside the Watched annotation. Null when not watched.</summary>
    public string? WatchedNote { get; set; }

    /// <summary>Creates an item whose price history starts with the price it is added with.</summary>
    public static CatalogItem Create(
        Guid id,
        string sku,
        string name,
        decimal unitPrice,
        int? categoryId = null,
        DateTimeOffset? effectiveFromUtc = null,
        ProductMeasure? measure = null)
    {
        measure ??= ProductMeasure.Each;
        return new CatalogItem
        {
            Id = id,
            Sku = sku,
            Name = name,
            UnitPrice = unitPrice,
            BasePrices = [new BasePrice { Price = unitPrice, Unit = measure.Unit, EffectiveFromUtc = effectiveFromUtc }],
            CategoryId = categoryId,
            Unit = measure.Unit,
            MinimumQuantity = measure.Minimum,
            QuantityStep = measure.Step
        };
    }
}
