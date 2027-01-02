using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A line on an order. Product is null when the rep may no longer see it, and the line must then go before a
///     draft can be submitted. UnitPrice is the fixed price on a submitted order. On a draft it is today's for
///     the line's quantity, or null without a product. UsualQuantity is what the location usually orders, given only when this is a lot more.
///     Unit is what the quantity is in. NeedsNewQuantity says that how the product is sold has changed since, so that
///     the rep must enter the quantity again before a draft can be submitted. On a submitted order, the product's
///     measure is the one that the line's quantity follows, which keeps its unit. A product has another line for what
///     the rep gives of it free of charge, which costs nothing.
/// </summary>
internal sealed record DraftOrderLine(
    Guid ProductId,
    RepProduct? Product,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal? UnitPrice,
    decimal? UsualQuantity,
    bool NeedsNewQuantity)
{
    /// <summary>The lower price that the rep gave, or null. UnitPrice is this one, unless the line costs no more without it.</summary>
    public PriceOverride? Override { get; init; }

    /// <summary>What one costs without the override: fixed on a submitted order, and today's on a draft.</summary>
    public decimal? ResolvedPrice { get; init; }

    /// <summary>The lowest price that the rep's discount allowance reaches now. It is ResolvedPrice without an allowance.</summary>
    public decimal? FloorPrice { get; init; }

    /// <summary>
    ///     Says that the override on a draft is below FloorPrice, because prices, the quantity or the allowance changed. The
    ///     rep must change or remove it before the draft can be submitted.
    /// </summary>
    public bool NeedsNewPrice { get; init; }

    /// <summary>Whether the rep gives it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it is what offers give free. It follows from the other lines, so the rep cannot change it.</summary>
    public bool IsReward { get; init; }

    /// <summary>
    ///     Whether an offer uses the line, as what was bought or as the reward. It then has no price below ResolvedPrice: an
    ///     Override on a draft has no effect meanwhile, and the rep cannot give one.
    /// </summary>
    public bool IsInOffer { get; init; }

    /// <summary>
    ///     The offers that use the line. It can be empty while IsInOffer is true, on a submitted order whose offers cannot
    ///     be told from its lines any more, for example because a product has left the range that earned one.
    /// </summary>
    public IReadOnlyList<LineOffer> Offers { get; init; } = [];

    /// <summary>
    ///     The most that a free line can have now. It is no more than the line has when the product is not being
    ///     discontinued any more, or when the rep's allowance for this month is used up. Null on a line that is paid for.
    /// </summary>
    public decimal? MostFree { get; init; }
}

/// <summary>One of the order's offers that uses a line, and how much of the line it uses.</summary>
internal sealed record LineOffer(int PromotionId, decimal Quantity);

/// <summary>
///     A promotion on an order. Quantity is how much of the reward the order gets, and Earned how much it could have: a
///     reward that is not free counts only as far as it is on the order. For a bundle and a mix and match, both are the
///     number of sets, and for a spend threshold both are 1. Discount is what that takes off the total, which is zero for a free reward. Terms is null when the rep may not see one of the products.
/// </summary>
internal sealed record DraftOrderOffer(
    int PromotionId, PromotionTerms? Terms, decimal Earned, decimal Quantity, decimal Discount)
{
    /// <summary>
    ///     What the customer saves with it: Discount, or what a free reward costs today. Null when the rep may not see the
    ///     reward.
    /// </summary>
    public decimal? Saving { get; init; }
}

/// <summary>How much more of a product an order needs. Product is null when any product that counts will do.</summary>
internal sealed record MissingProduct(NamedProduct? Product, decimal Quantity, UnitOfMeasure Unit, bool IsOnOrder);

/// <summary>What a rep needs to recognise a product and to find it on the order pad.</summary>
internal sealed record NamedProduct(Guid Id, string Sku, string Name);

/// <summary>
///     A promotion that an order gets, or gets more of, with a little more on it. Missing is what to add, and empty for a
///     spend threshold, which needs MoreSpend instead. Gains is how much more of the reward the order would earn, or how
///     many more sets it would have. Saving is what the customer would save more than now. InsteadOf is what the order's
///     spend threshold takes off now, which the new one would replace, or zero. IsRepeat says that the order has earned
///     the promotion already, and would do so once more.
/// </summary>
internal sealed record DraftOfferWithinReach(
    int PromotionId,
    PromotionTerms Terms,
    IReadOnlyList<MissingProduct> Missing,
    decimal MoreSpend,
    decimal Gains,
    decimal Saving,
    decimal InsteadOf,
    bool IsRepeat);

/// <summary>A lower price that a rep gave a customer for one line, and why.</summary>
internal sealed record PriceOverride(decimal Price, string Reason);

/// <summary>
///     A product that was marked low. Unit is what the count is in. WasRemoved says that the rep took it off this
///     order. ReplacementIds are the products on it that the rep ordered instead.
/// </summary>
internal sealed record LowProduct(
    RepProduct Product, decimal? Count, UnitOfMeasure Unit, bool WasRemoved, IReadOnlyList<Guid> ReplacementIds);

/// <summary>
///     The low products of one call, or of a call and its follow-ups together. CalledAt is when the call was made, in
///     the reps' local time.
/// </summary>
internal sealed record LowProducts(DateTimeOffset CalledAt, bool HasFollowUps, IReadOnlyList<LowProduct> Items);

/// <summary>
///     What a rep needs to build an order, or to change one that is pending. Id is null when the order has not been
///     started. CanEdit is false for a draft at a location that is no longer the rep's or is closed for good, which they can only
///     delete. One that a Master Location ordered can be edited by a rep of that one too.
///     Low comes from the call that the order was taken on, or else from the location's latest call with the calls
///     that it is linked to, and is null when there is none. CutOffAt is when a pending order is accepted, or the
///     next cut-off for one that is not submitted, in the reps' local time. SpecialistBrands are those that the rep is a
///     specialist for at the location.
/// </summary>
internal sealed record DraftOrder(
    int? Id,
    LocationOrderState State,
    bool CanEdit,
    LocationSummary Location,
    IReadOnlyList<DraftOrderLine> Lines,
    LowProducts? Low,
    DateTimeOffset CutOffAt,
    IReadOnlyList<RepBrand> SpecialistBrands)
{
    /// <summary>Whether the location is a prospect's, which accepting the order makes a customer's.</summary>
    public bool IsProspect { get; init; }

    /// <summary>Whether the rep flagged this order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }

    /// <summary>Optional note written by the rep when flagging this order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>The Master Location that ordered it for this branch, or null when the location orders for itself.</summary>
    public OrderingMaster? OrderedBy { get; init; }

    /// <summary>How many % the rep may take off a price now. It is 0 when they cannot lower any.</summary>
    public decimal DiscountPercent { get; init; }

    /// <summary>How much the rep may give free of charge in a month. It is 0 when they cannot give any.</summary>
    public int FreePerMonth { get; init; }

    /// <summary>How much of <see cref="FreePerMonth" /> is left in this month, never below 0.</summary>
    public decimal FreeRemaining { get; init; }

    /// <summary>
    ///     The offers that the order earns now, or that were fixed when it was submitted or last changed after that.
    /// </summary>
    public IReadOnlyList<DraftOrderOffer> Offers { get; init; } = [];

    /// <summary>
    ///     The offers that the order is close to, those that save most first. There are none when the rep cannot change it.
    /// </summary>
    public IReadOnlyList<DraftOfferWithinReach> WithinReach { get; init; } = [];
}

/// <summary>The offers on an order that is not stored yet, as <see cref="DraftOrder" /> would have them.</summary>
/// <param name="Lines">The products that the offers use, with the offers that use each.</param>
internal sealed record UnsavedOrderOffers(
    IReadOnlyList<DraftOrderOffer> Offers,
    IReadOnlyList<DraftOfferWithinReach> WithinReach,
    IReadOnlyList<UnsavedLineOffers> Lines);

internal sealed record UnsavedLineOffers(Guid ProductId, IReadOnlyList<LineOffer> Offers);

/// <param name="CanOpen">Whether the rep may work there now, and so can go on to the orders for its other branches.</param>
internal sealed record OrderingMaster(int Id, string Name, string Town, bool CanOpen);

/// <summary>A line as the rep reviewed it, already checked by <see cref="DraftOrderEndpoints" />.</summary>
internal sealed record ReviewedLine(Guid ProductId, decimal Quantity, decimal UnitPrice);

/// <summary>How much of a product a location usually orders in a unit.</summary>
internal sealed record UsualQuantity(Guid ProductId, UnitOfMeasure Unit, decimal Quantity);

/// <summary>An offer that applied to the order when the rep reviewed it.</summary>
internal sealed record ReviewedOffer(int PromotionId, decimal Quantity, decimal Discount);

internal enum DraftOrderStatus
{
    Done,

    /// <summary>The rep has no such order at the location.</summary>
    NotFound,

    /// <summary>
    ///     The order is not in the state that the change is for, or it needs a location that is open and the
    ///     rep's, and this one is not now.
    /// </summary>
    Closed,

    /// <summary>
    ///     A product does not exist, or the rep may not see it now. Also when more is ordered of a product that is not
    ///     on sale now.
    /// </summary>
    ProductUnavailable,

    /// <summary>The order has as many products as it can hold.</summary>
    Full,

    /// <summary>The quantity does not follow the product's minimum and step.</summary>
    QuantityNotAllowed,

    /// <summary>The order's lines, prices or units are not the ones that the rep saw.</summary>
    Changed,

    /// <summary>A submitted order cannot be left without lines. The rep can cancel it instead.</summary>
    LastLine,

    /// <summary>The price that the rep entered is not below what the line costs without it.</summary>
    PriceNotLower,

    /// <summary>The price that the rep entered is lower than their discount allowance reaches.</summary>
    BelowFloor,

    /// <summary>An offer uses the line, and takes no other discount.</summary>
    InOffer,

    /// <summary>Only a product that is being discontinued can be given free of charge, and this one is not now.</summary>
    NotDiscontinuing,

    /// <summary>It is more than the rep may still give free of charge this month.</summary>
    OverFreeAllowance
}

internal readonly record struct SetLineRequest(
    int LocationId,
    OrderTaker Taker,
    int OrderId,
    OrderEntry Entry,
    LocationOrderState State = LocationOrderState.Draft,
    decimal? SeenPrice = null,
    Guid? Replaces = null);

internal readonly record struct PriceOverrideRequest(
    int LocationId,
    string RepId,
    int OrderId,
    Guid ProductId,
    decimal Price,
    string Reason,
    LocationOrderState State = LocationOrderState.Draft);

internal readonly record struct OrderFlagRequest(
    int LocationId,
    string RepId,
    int OrderId,
    bool IsFlagged,
    string? Note,
    LocationOrderState State = LocationOrderState.Draft);

internal readonly record struct DraftOrderResult(DraftOrderStatus Status, int? OrderId = null)
{
    /// <summary>
    ///     The offers that applied until the change took them away, as they were before it. Null when there are none. Only
    ///     a change to what the customer buys tells.
    /// </summary>
    public IReadOnlyList<DraftOrderOffer>? LostOffers { get; init; }
}
