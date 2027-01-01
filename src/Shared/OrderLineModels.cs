namespace Sales;

/// <param name="Product">
///     Null when the signed-in rep may no longer see it. On a submitted order, its measure keeps the unit of the line.
/// </param>
/// <param name="Unit">What the quantity is in.</param>
/// <param name="UnitPrice">Fixed on a submitted order. Today's for the quantity on a draft, or null there without a product.</param>
/// <param name="UsualQuantity">What the location usually orders, given only when this is a lot more.</param>
/// <param name="NeedsNewQuantity">Whether how the product is sold changed, so that a draft cannot be submitted as it is.</param>
public sealed record DraftOrderLineDto(
    Guid ProductId,
    RepProductDto? Product,
    decimal Quantity,
    string Unit,
    decimal? UnitPrice,
    decimal? UsualQuantity,
    bool NeedsNewQuantity)
{
    /// <summary>
    ///     The lower price that the rep gave, or null. The line has it, unless it costs no more without it.
    /// </summary>
    public PriceOverrideDto? Override { get; init; }

    /// <summary>What one costs without the override: fixed on a submitted order, and today's on a draft.</summary>
    public decimal? ResolvedPrice { get; init; }

    /// <summary>The lowest price that the rep's discount allowance reaches now.</summary>
    public decimal? FloorPrice { get; init; }

    /// <summary>Whether the override is below the floor by now, so that a draft cannot be submitted as it is.</summary>
    public bool NeedsNewPrice { get; init; }

    /// <summary>
    ///     Whether the rep gives it free of charge. The product can have another line, which the customer pays for.
    /// </summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it is what offers give free. The rep cannot change it.</summary>
    public bool IsReward { get; init; }

    /// <summary>Whether an offer uses the line, so that it takes no other discount and an override has no effect.</summary>
    public bool IsInOffer { get; init; }

    /// <summary>The offers that use the line. Can be empty on a submitted order even if IsInOffer is true.</summary>
    public LineOfferDto[] Offers { get; init; } = [];

    /// <summary>The override that the line has the price of, unless it costs no more without it.</summary>
    internal PriceOverrideDto? ActiveOverride => IsInOffer ? null : Override;

    /// <summary>The most that a free line can have now. Null on a line that is paid for.</summary>
    public decimal? MostFree { get; init; }

    /// <summary>Whether the rep's allowance leaves room for a lower price.</summary>
    public bool CanLowerPrice => FloorPrice < ResolvedPrice;

    /// <summary>
    ///     Whether the rep can open the override. A line in another unit than the product has now needs a new quantity
    ///     first.
    /// </summary>
    public bool CanOverride =>
        Product is not null && Product.Measure.Unit == Unit && (CanLowerPrice || Override is not null);

    /// <summary>Says why the rep cannot give a price, or returns null when they can.</summary>
    internal string? FindPriceProblem(decimal? price)
    {
        if (IsInOffer)
            return InOfferText;
        if (price is not { } entered || !CatalogLimits.IsPrice(entered))
            return "Enter a price above zero, such as 9.25, with at most two decimal places.";
        if (entered >= ResolvedPrice)
            return $"Enter less than {ResolvedPrice:C}, which is the price without a Price Override. It can only lower the price.";
        return entered < FloorPrice
            ? $"Enter {FloorPrice:C} or more. Your discount allowance doesn't go lower."
            : null;
    }

    /// <summary>Says why the price cannot go down, in words that the rep can also use with the customer.</summary>
    internal const string InOfferText =
        "This product is part of an offer on this Order, and an offer can't be combined with another discount.";

    public string QuantityText => Units.Describe(Quantity, Unit);

    /// <summary>
    ///     What the line costs, or null when nobody can tell: the rep may not see the product, or today's price is for
    ///     another unit than the quantity.
    /// </summary>
    public decimal? Total => UnitPrice is { } price && (Product is null || Product.Measure.Unit == Unit)
        ? Quantities.Cost(Quantity, price)
        : null;
}

/// <summary>One of the order's offers that uses a line, and how much of the line it uses.</summary>
public sealed record LineOfferDto(int PromotionId, decimal Quantity);

/// <summary>Says that an offer uses a line.</summary>
/// <param name="Text">Such as "Offer: Summer, on 10 of 12".</param>
/// <param name="Terms">What the offer is, or null when the page cannot tell.</param>
public sealed record LineOfferNote(string Text, PromotionTermsDto? Terms)
{
    private const string Unnamed = "Part of an offer on this Order";

    /// <summary>Says which offers use a line, and how much of it when that is not everything.</summary>
    /// <param name="offers">The order's offers.</param>
    internal static LineOfferNote[] ListFor(DraftOrderLineDto line, DraftOrderOfferDto[] offers) =>
        line is { IsInOffer: true, Offers.Length: 0 }
            ? [new LineOfferNote(Unnamed, null)]
            : ListFor(line.Offers, line.Quantity, line.Unit, offers);

    /// <summary>Says it for a line that is not on a stored order.</summary>
    /// <param name="uses">What the offers use of the line.</param>
    internal static LineOfferNote[] ListFor(
        LineOfferDto[] uses, decimal quantity, string unit, DraftOrderOfferDto[] offers) =>
        Array.ConvertAll(uses, used =>
        {
            PromotionTermsDto? terms = Array.Find(offers, offer => offer.PromotionId == used.PromotionId)?.Terms;
            string text = terms is null ? Unnamed : $"Offer: {terms.Name}";
            return new LineOfferNote(
                used.Quantity < quantity
                    ? $"{text}, on {Units.Format(used.Quantity)} of {Units.Describe(quantity, unit)}"
                    : text,
                terms);
        });
}

/// <summary>A lower price that a rep gave a customer for one line, and why.</summary>
public sealed record PriceOverrideDto(decimal Price, string Reason);

/// <summary>A promotion on an order that the rep is building.</summary>
/// <param name="Earned">
///     How much of the reward the order could have. One that is not free must be put on the order. Every other offer has all of it.
/// </param>
public sealed record DraftOrderOfferDto(
    int PromotionId, PromotionTermsDto? Terms, decimal Earned, decimal Quantity, decimal Discount)
    : OrderOfferDto(Terms, Quantity, Discount)
{
    /// <summary>
    ///     What the customer saves with it: Discount, or what a free reward costs today. Null when the rep may not see the
    ///     reward.
    /// </summary>
    public decimal? Saving { get; init; }

    /// <summary>What a free reward saves the customer, such as "worth €16.00". Null for other offers.</summary>
    public string? WorthText => Discount == 0m && Saving > 0m ? $"worth {Saving:C}" : null;

    /// <summary>
    ///     What to say when a change took it off the order, such as "Summer no longer applies. The Order had 2 Aftersun free."
    /// </summary>
    public string LostText => Terms switch
    {
        null => "An offer no longer applies.",
        SpendThresholdTermsDto => $"{Name} no longer applies. The Order had {Discount:C} off.",
        _ => $"{Name} no longer applies. The Order had {GetsText}."
    };

    /// <summary>Such as "Add up to 2 more Aftersun at €5.00 each". Null when the order has everything that it earned.</summary>
    public string? MoreText => Terms is BuyXGetYTermsDto terms && Earned > Quantity
        ? $"Add up to {Units.Describe(Earned - Quantity, terms.RewardUnit)}{(Quantity > 0m ? " more" : null)} {terms.RewardName} at {Units.RateText(terms.RewardPrice, terms.RewardUnit)}"
        : null;
}

/// <summary>How much more of a product an offer needs.</summary>
/// <param name="Product">Null when any product that counts towards the offer will do.</param>
public sealed record MissingProductDto(NamedProductDto? Product, decimal Quantity, string Unit, bool IsOnOrder);

public sealed record NamedProductDto(Guid Id, string Sku, string Name);

/// <summary>A promotion that an order gets, or gets more of, with a little more on it.</summary>
/// <param name="Missing">What to add. Empty for a Spend Threshold.</param>
/// <param name="MoreSpend">How much more the order must come to. Only a Spend Threshold needs it.</param>
/// <param name="Gains">How much more of the reward the order would earn, or how many more sets it would have.</param>
/// <param name="Saving">What the customer would save more than now.</param>
/// <param name="InsteadOf">What the Spend Threshold that this one would replace takes off, or zero.</param>
/// <param name="IsRepeat">Whether the order has earned the promotion already, and would do so once more.</param>
public sealed record OfferWithinReachDto(
    int PromotionId,
    PromotionTermsDto Terms,
    MissingProductDto[] Missing,
    decimal MoreSpend,
    decimal Gains,
    decimal Saving,
    decimal InsteadOf,
    bool IsRepeat)
{
    /// <summary>
    ///     Such as "Add €40.00 more for €25.00 off", "Add 2 more SPF30 to get 2 Aftersun free, worth €16.00" or "Add 1 more
    ///     from Suncare to get 3 for €25.00".
    /// </summary>
    public string Text => Terms switch
    {
        SpendThresholdTermsDto spend =>
            $"Add {MoreSpend:C} more for {spend.Discount:C} off{(InsteadOf > 0m ? $" instead of {InsteadOf:C}" : null)}",

        // What a mix saves depends on which product the rep adds.
        MixAndMatchTermsDto mix => $"Add {MissingText(mix.ChoiceText)} to get {GetsText}",
        BuyXGetYTermsDto { IsFree: true } offer =>
            $"Add {MissingText(offer.TriggerName)} to get {GetsText}, worth {Saving:C}",
        BuyXGetYTermsDto offer =>
            $"Add {MissingText(offer.TriggerName)} to get {GetsText}, saving {Saving:C}",
        _ => $"Add {MissingText(null)} to get {GetsText}, saving {Saving:C}"
    };

    private string GetsText => $"{(IsRepeat ? "another " : null)}{Terms.DescribeGets(Gains)}";

    private string MissingText(string? source) => string.Join(" + ", Missing.Select(product =>
        $"{Units.Describe(product.Quantity, product.Unit)}{(product.IsOnOrder ? " more" : null)} {product.Product?.Name ?? $"from {source}"}"));
}
