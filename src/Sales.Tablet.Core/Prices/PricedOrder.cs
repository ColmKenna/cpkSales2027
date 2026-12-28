namespace Sales.Tablet.Core.Prices;

/// <summary>What the rep enters for a product. A product can have two: what the customer buys, and what the rep gives free.</summary>
/// <param name="Unit">What the quantity is in.</param>
public sealed record EnteredLine(Guid ProductId, decimal Quantity, string Unit)
{
    /// <summary>The lower price that the rep gives, or null.</summary>
    public PriceOverrideDto? Override { get; init; }

    /// <summary>Whether the rep gives it free of charge.</summary>
    public bool IsFree { get; init; }
}

/// <summary>What an Order would cost, as the website works it out for a Draft.</summary>
/// <param name="Lines">What the rep entered and what offers give free, by product name.</param>
/// <param name="Offers">The offers that apply or that the Order has earned.</param>
/// <param name="WithinReach">The offers that the Order is close to, those that save most first.</param>
/// <param name="FreeRemaining">How much more the rep may give free of charge this month. Below zero when it is too much.</param>
public sealed record PricedOrder(
    DraftOrderLineDto[] Lines, DraftOrderOfferDto[] Offers, OfferWithinReachDto[] WithinReach, decimal FreeRemaining)
{
    public decimal Total => Lines.Sum(line => line.Total ?? 0m) - Offers.Sum(offer => offer.Discount);

    /// <summary>What the customer saves with all the offers that apply.</summary>
    public decimal OfferSavings => Offers.Sum(offer => offer.Saving ?? 0m);

    /// <summary>
    ///     Whether something has to change before this can be an Order: a product is gone or sold differently, a Price
    ///     Override is below the rep's allowance, or more is given free than they may.
    /// </summary>
    public bool IsBlocked => FreeRemaining < 0m ||
        Array.Exists(Lines, line => line.Product is null || line.NeedsNewQuantity || line.NeedsNewPrice);

    /// <summary>Finds what the customer buys of a product, or what the rep gives of it.</summary>
    public DraftOrderLineDto? FindLine(Guid productId, bool isFree = false) =>
        Array.Find(Lines, line => line.ProductId == productId && !line.IsReward && line.IsFree == isFree);

    /// <summary>
    ///     Says which offers a change took off the Order. There are none when the customer saves as much as before,
    ///     because a better offer then took their place, or when an offer only waits for its reward.
    /// </summary>
    public string[] DescribeLost(PricedOrder before) => OfferSavings >= before.OfferSavings
        ? []
        :
        [
            .. before.Offers
                .Where(offer => offer.Quantity > 0m && !Array.Exists(Offers, kept => kept.PromotionId == offer.PromotionId))
                .Select(offer => offer.LostText)
        ];
}
