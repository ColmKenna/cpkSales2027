using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>A tier's own terms for one product, of which at most one is set. With neither, the tier has none.</summary>
internal sealed record TierTerms(decimal? FixedPrice, decimal? PercentOff)
{
    public static TierTerms None { get; } = new(null, null);
}

/// <summary>Works out what a product costs in a tier. It does not compare that with any other price.</summary>
internal static class TierPricing
{
    /// <param name="tierPercentOff">What the tier takes off every product, or null for a price-list tier.</param>
    /// <param name="own">The tier's own terms for the product.</param>
    /// <param name="ownUnit">The unit that those terms were set for.</param>
    public static decimal Resolve(
        decimal basePrice, UnitOfMeasure unit, decimal? tierPercentOff, TierTerms own, UnitOfMeasure? ownUnit) =>
        own.FixedPrice is { } fixedPrice && ownUnit == unit
            ? fixedPrice
            : TakeOff(basePrice, own.PercentOff ?? tierPercentOff ?? 0m);

    /// <summary>A price is in whole cents, and is never free however small it is.</summary>
    private static decimal TakeOff(decimal basePrice, decimal percent) => Math.Max(
        0.01m, decimal.Round(basePrice * (100m - percent) / 100m, 2, MidpointRounding.AwayFromZero));
}
