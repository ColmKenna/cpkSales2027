namespace Sales.Tablet.Core.Prices;

/// <summary>What prices and offers follow from, besides the products and locations of the snapshot.</summary>
/// <param name="DiscountPercent">How many % the rep may take off a price.</param>
/// <param name="FreePerMonth">How much the rep may give free of charge in a month.</param>
/// <param name="FreeRemaining">How much of that was left in the month of the snapshot.</param>
/// <param name="Promotions">Those that can count for a location in the snapshot, also ones that start the day after it.</param>
public sealed record SnapshotPricing(
    decimal DiscountPercent,
    int FreePerMonth,
    decimal FreeRemaining,
    SnapshotPriceTier[] PriceTiers,
    SnapshotPromotion[] Promotions);

/// <param name="PercentOff">What it takes off every product, or null when it only has prices of its own.</param>
/// <param name="Products">Its own terms for some products.</param>
public sealed record SnapshotPriceTier(int Id, string Name, decimal? PercentOff, SnapshotTierProduct[] Products);

/// <summary>A tier's own terms for a product: a fixed price or another % off.</summary>
/// <param name="Unit">What the terms were set for.</param>
public sealed record SnapshotTierProduct(Guid ProductId, decimal? FixedPrice, decimal? PercentOff, string Unit);

/// <param name="EndsOn">The last day on which it counts, or null when it has none.</param>
/// <param name="IsForEveryone">Whether it is for every customer. Otherwise it is for those in one of the next two lists.</param>
/// <param name="ProductIds">The products that count towards a Mix and Match, or that earn a Buy X Get Y's reward.</param>
/// <param name="RewardId">The reward product of a Buy X Get Y. Null for the others.</param>
/// <param name="BundleItems">What one set of a Bundle needs. Empty for the others.</param>
public sealed record SnapshotPromotion(
    int Id,
    PromotionTermsDto Terms,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    bool IsForEveryone,
    int[] PriceTierIds,
    int[] CustomerIds,
    Guid[] ProductIds,
    Guid? RewardId,
    SnapshotBundleItem[] BundleItems)
{
    /// <summary>Whether it counts for a customer on a day. It starts and ends with whole days.</summary>
    internal bool CountsFor(int customerId, int[] priceTierIds, DateOnly day) =>
        StartsOn <= day && !(EndsOn < day) &&
        (IsForEveryone || CustomerIds.Contains(customerId) || PriceTierIds.Intersect(priceTierIds).Any());
}

public sealed record SnapshotBundleItem(Guid ProductId, decimal Quantity, string Unit);
