namespace Sales.Api.Features.Catalog;

/// <summary>
///     A price that an item has, had or will have, before tax. A price that has started is never changed or removed,
///     so they form a history.
/// </summary>
internal sealed class BasePrice
{
    public int Id { get; init; }
    public Guid CatalogItemId { get; init; }
    public decimal Price { get; init; }

    /// <summary>
    ///     What the price is for one of. A scheduled price gets the unit that the item has when the price starts.
    /// </summary>
    public UnitOfMeasure Unit { get; init; }

    /// <summary>Null when unknown: sample items, and prices from before the history was kept.</summary>
    public DateTimeOffset? EffectiveFromUtc { get; init; }

    /// <summary>True until the price has started and is the item's current price. It can be cancelled until then.</summary>
    public bool IsScheduled { get; init; }
}
