using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A product as a rep sees it. UnitPrice is what one costs now, without tax: the best price for the customer when it
///     was read for a location, and otherwise its base price. One that is unavailable, for good or temporarily, can
///     be counted but not ordered. RunOutRemaining is how much is left of one that Head Office put in run-out, in its unit.
///     ExpectedBack is around when a temporarily unavailable one should be back. It is null when that is not known or
///     has passed. IsRetired tells an unavailable one that Head Office retired from one that left its ranges or ran out.
///     IsRemovedAtCutOff says that the order cut-off would take it off a pending order now, which is so when Head Office
///     took it off sale, but not when it only ran out.
/// </summary>
internal sealed record RepProduct(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    ProductMeasure Measure,
    ProductAvailability Availability = ProductAvailability.Active,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null,
    bool IsRetired = false,
    bool IsRemovedAtCutOff = false)
{
    /// <summary>
    ///     The products that replace this one, without those that the rep may not see. Empty while this one is active.
    ///     One that is not active either has its own, so that the rep can follow a chain. A product is never listed
    ///     beneath itself.
    /// </summary>
    public IReadOnlyList<RepProduct> Replacements { get; init; } = [];

    /// <summary>
    ///     The quantity breaks that make it cheaper than UnitPrice here, smallest quantity first. Each has a lower price
    ///     than the ones before it.
    /// </summary>
    public IReadOnlyList<PriceStep> Breaks { get; init; } = [];

    /// <summary>Whether it is outside the ranges of the rep who sees it, which only labels it.</summary>
    public bool IsOutsideRanges { get; init; }

    /// <summary>What one costs before the customer's tiers and any quantity break.</summary>
    public decimal BasePrice { get; init; } = UnitPrice;

    /// <summary>
    ///     What each of the customer's tiers asks, lowest first, also when that is not below the base price. Empty when
    ///     the product was not read for a location.
    /// </summary>
    public IReadOnlyList<TierCandidate> TierPrices { get; init; } = [];

    /// <summary>
    ///     Every quantity break for the unit that it is sold by, smallest quantity first. Unlike <see cref="Breaks" />,
    ///     it has those that make it no cheaper.
    /// </summary>
    public IReadOnlyList<PriceStep> AllBreaks { get; init; } = [];

    /// <summary>What one costs on a line with this quantity: the lowest price that the quantity reaches.</summary>
    internal decimal PriceAt(decimal quantity) =>
        Breaks.LastOrDefault(step => step.FromQuantity <= quantity)?.Price ?? UnitPrice;

    internal bool IsOrderable =>
        Availability is not (ProductAvailability.Unavailable or ProductAvailability.TemporarilyUnavailable);
}
