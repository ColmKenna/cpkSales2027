using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>
///     How far an order has got. A rep submits a draft, and it is accepted at the order cut-off. The rep can still
///     change or cancel it while it is pending. After that nobody can. An order that loses all its lines at the cut-off
///     is cancelled then.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LocationOrderState>))]
internal enum LocationOrderState
{
    Draft = 1,
    Pending,
    Accepted,
    Cancelled,
    Held,
    Rejected
}

/// <summary>
///     An order that a rep takes for a location, during a <see cref="Call" /> or without one, or that the customer's own
///     buyer places online. The public
///     catalogue's <see cref="Orders.Order" /> is something else: a signed-in customer places it for themselves.
/// </summary>
internal sealed class LocationOrder
{
    public int Id { get; init; }

    /// <summary>
    ///     The customer's buyer who builds or placed the order online. Null for an order that a rep took. Every order has
    ///     either this or a <see cref="RepId" />.
    /// </summary>
    public int? CustomerContactId { get; init; }

    public Contact? CustomerContact { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;

    /// <summary>
    ///     The Master Location that ordered it for the location, which is one of its branches. Null when the location ordered
    ///     for itself.
    /// </summary>
    public int? OrderedById { get; init; }

    public Location? OrderedBy { get; init; }

    /// <summary>
    ///     The id that the <see cref="MultiBranchOrder" /> had that the order was split from, or null. That one is gone, so
    ///     this only tells which orders were made together.
    /// </summary>
    public int? SplitFromId { get; init; }

    /// <summary>The rep who took the order, whoever owns the location now. Null when a buyer orders online.</summary>
    public required string? RepId { get; init; }

    public Rep? Rep { get; init; }

    /// <summary>
    ///     Primary Rep of the order's <see cref="LocationId" /> at the exact moment of Acceptance. Stamped once on
    ///     acceptance so performance attribution never moves retrospectively when territories change later.
    /// </summary>
    public string? AttributedRepId { get; set; }

    public Rep? AttributedRep { get; init; }

    /// <summary>The call at the same location that the order was taken on, or null when there was none.</summary>
    public int? CallId { get; init; }

    public Call? Call { get; init; }
    public required LocationOrderState State { get; set; }

    /// <summary>
    ///     When the rep started the order. It is dated by this, even when they submit it on a later day. A buyer's order is
    ///     dated by when they place it.
    /// </summary>
    public required DateTimeOffset CapturedAtUtc { get; set; }

    /// <summary>
    ///     Chosen by whoever starts an order without a call, and unique for the rep, so that starting it again
    ///     finds this one. Null for an order taken on a call, which the call's own id protects.
    /// </summary>
    public Guid? SubmissionId { get; init; }

    /// <summary>
    ///     The <see cref="Tablet.RepSnapshot" /> that a rep's tablet priced the order from, or null when it was not taken on
    ///     one.
    /// </summary>
    public Guid? SnapshotId { get; init; }

    /// <summary>When the rep submitted the order, or null while it is a draft. One from a tablet is submitted when it arrives.</summary>
    public DateTimeOffset? SubmittedAtUtc { get; set; }

    /// <summary>
    ///     When the order was accepted, which is soon after its cut-off unless the application was stopped then. Null
    ///     until it is.
    /// </summary>
    public DateTimeOffset? AcceptedAtUtc { get; set; }

    /// <summary>
    ///     How much of the order has been sent. It follows from <see cref="Despatches" />, and is stored so that lists
    ///     of orders need not add them up.
    /// </summary>
    public DespatchProgress Despatched { get; set; }

    /// <summary>
    ///     Goes up with every change. Two requests that change the order at once cannot both save, so an order is
    ///     never submitted with a line that the rep did not review.
    /// </summary>
    public int Revision { get; set; }

    /// <summary>Whether the rep flagged this order for Head Office attention.</summary>
    public bool IsFlagged { get; set; }

    /// <summary>Optional note written by the rep when flagging this order for Head Office.</summary>
    public string? FlagNote { get; set; }

    /// <summary>When Head Office held this order before the cut-off, or null.</summary>
    public DateTimeOffset? HeldAtUtc { get; set; }

    /// <summary>Subject id of the Head Office user who held this order, or null.</summary>
    public string? HeldById { get; set; }

    /// <summary>Internal Head Office note explaining why the order is on hold. Never shown to reps or customers.</summary>
    public string? HoldNote { get; set; }

    /// <summary>When Head Office rejected this order, or null.</summary>
    public DateTimeOffset? RejectedAtUtc { get; set; }

    /// <summary>Subject id of the Head Office user who rejected this order, or null.</summary>
    public string? RejectedById { get; set; }

    /// <summary>Reason shown to Head Office, reps and customers when the order is rejected.</summary>
    public string? RejectionReason { get; set; }

    public ICollection<LocationOrderLine> Lines { get; init; } = [];

    /// <summary>Products that were on the order and that the rep took off again.</summary>
    public ICollection<RemovedOrderLine> RemovedLines { get; init; } = [];

    /// <summary>
    ///     The promotions that apply to a submitted order. A draft has none, because it always follows those that run now.
    /// </summary>
    public ICollection<LocationOrderOffer> Offers { get; init; } = [];

    /// <summary>What was taken off the order at its cut-off.</summary>
    public ICollection<NotSuppliedLine> NotSuppliedLines { get; init; } = [];

    /// <summary>What the rep ordered instead of another product.</summary>
    public ICollection<OrderReplacement> Replacements { get; init; } = [];

    /// <summary>What the warehouse has sent. Only an accepted order has any.</summary>
    public ICollection<Despatch> Despatches { get; init; } = [];
}

internal static class LocationOrderQueries
{
    /// <summary>
    ///     Finds the orders that a rep can change and submit while they are drafts: their location is open, and it is the
    ///     rep's, or it is still a branch of the Master Location that ordered it and that one is the rep's.
    /// </summary>
    /// <param name="assigned">The locations that are the rep's now, from <see cref="CoverageStore.AssignedTo" />.</param>
    public static IQueryable<LocationOrder> DraftableAt(this IQueryable<LocationOrder> orders, IQueryable<Location> assigned) =>
        orders.Where(order =>
            order.Location.PermanentClosures.All(closure => closure.ReopenedAtUtc != null) &&
            assigned.Any(l => l.Id == order.LocationId ||
                (l.Id == order.OrderedById && l.Id == order.Location.MasterLocationId)));
}

/// <summary>
///     One product on an order for a location. A product can have three lines: one that the customer pays for, one that
///     the rep gives free of charge, and one that promotions give.
/// </summary>
internal sealed class LocationOrderLine
{
    public int OrderId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    /// <summary>Whether the rep gives it free of charge. Its price is then zero.</summary>
    public bool IsFree { get; init; }

    /// <summary>
    ///     Whether it is the free reward of one or more of the order's <see cref="LocationOrder.Offers" />. Its price is
    ///     then zero, and it does not count towards what the rep may give. Only a submitted order stores it.
    /// </summary>
    public bool IsReward { get; init; }

    /// <summary>
    ///     Whether an offer on a submitted order uses the line, as what was bought or as the reward. The rep cannot lower
    ///     its price then.
    /// </summary>
    public bool IsInOffer { get; set; }

    /// <summary>
    ///     The day in Ireland on which the rep last gave more on a free line. The whole line counts towards what they may
    ///     give in that month. Null on a line that the customer pays for.
    /// </summary>
    public DateOnly? GivenOn { get; set; }

    public required decimal Quantity { get; set; }

    /// <summary>
    ///     What the quantity is in: the product's unit when the rep entered it. Submitting the order needs it to be
    ///     the product's unit still, and fixes it.
    /// </summary>
    public UnitOfMeasure Unit { get; set; }

    /// <summary>
    ///     The price of one unit, without tax, fixed when the order was submitted or when the line was added to it after
    ///     that. Null on a draft, which always shows today's price.
    /// </summary>
    public decimal? UnitPrice { get; set; }

    /// <summary>
    ///     A lower price that the rep gave the customer, for one of <see cref="Unit" />, or null. A draft uses it only
    ///     while it is below today's price. On a submitted order it is <see cref="UnitPrice" />.
    /// </summary>
    public decimal? OverridePrice { get; set; }

    /// <summary>Why the rep lowered the price. Null without an <see cref="OverridePrice" />.</summary>
    public string? OverrideReason { get; set; }

    /// <summary>
    ///     The fixed price that a submitted line has again when the rep takes the <see cref="OverridePrice" /> away. Null
    ///     without one, and on a draft.
    /// </summary>
    public decimal? PriceBeforeOverride { get; set; }

    /// <summary>
    ///     How much of the quantity was ordered before the product's latest run-out began, and so does not come out of
    ///     what was left then. Zero on a line that was submitted later.
    /// </summary>
    public decimal QuantityBeforeRunOut { get; init; }
}

/// <summary>
///     A promotion that applies to a submitted order. A free reward is on the order as a line. A reward at a lower price
///     and the products of a bundle or a mix and match stay on the lines that the customer pays for, whose own prices do
///     not change. A spend threshold is about the whole order, and changes no line either.
/// </summary>
internal sealed class LocationOrderOffer
{
    public int OrderId { get; init; }
    public required int PromotionId { get; init; }
    public Promotion Promotion { get; init; } = null!;

    /// <summary>
    ///     How much of the reward the order gets, in the promotion's unit, or how many sets. It is 1 for a spend threshold.
    /// </summary>
    public required decimal Quantity { get; set; }

    /// <summary>What the offer takes off the order's total. Zero for a free reward.</summary>
    public required decimal Discount { get; set; }

    /// <summary>
    ///     What a mix and match uses. It is stored because which products those are depends on the whole order. Empty for
    ///     other promotions. The cut-off leaves it as it was.
    /// </summary>
    public ICollection<OfferMatch> Matches { get; init; } = [];
}

/// <summary>How much of a line that the customer pays for a <see cref="LocationOrderOffer" /> uses.</summary>
internal sealed class OfferMatch
{
    public int OrderId { get; init; }
    public int PromotionId { get; init; }
    public required Guid ProductId { get; init; }
    public required decimal Quantity { get; set; }
}

/// <summary>A product that a rep took off an order, so that the Low tab can say so.</summary>
internal sealed class RemovedOrderLine
{
    public int OrderId { get; init; }
    public required Guid ProductId { get; init; }
}

/// <summary>Why a line was taken off an order. The numbers are stored, so they must not change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NotSuppliedReason>))]
internal enum NotSuppliedReason
{
    /// <summary>The product was in no active range any more.</summary>
    NoActiveRange = 1,

    /// <summary>Head Office had retired the product, whatever ranges it was in.</summary>
    Retired,

    /// <summary>It was the free reward of an offer, and nothing else on the order could be supplied.</summary>
    OnlyRewardLeft
}

/// <summary>
///     A line that was taken off a pending order at its cut-off, because the product was unavailable by then. It keeps
///     what the line had, so that the rep can tell the customer.
/// </summary>
internal sealed class NotSuppliedLine
{
    public int OrderId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    /// <summary>Whether the rep gave it free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it was the free reward of an offer.</summary>
    public bool IsReward { get; init; }

    public required decimal Quantity { get; init; }
    public required UnitOfMeasure Unit { get; init; }

    /// <summary>The price of one unit, without tax, that the order had fixed.</summary>
    public required decimal UnitPrice { get; init; }

    public required NotSuppliedReason Reason { get; init; }
    public required DateTimeOffset RemovedAtUtc { get; init; }

    /// <summary>
    ///     When the rep said that they told the customer, or null. A later call at the location settles the line too,
    ///     without setting this.
    /// </summary>
    public DateTimeOffset? ToldAtUtc { get; set; }
}

/// <summary>
///     Says that a rep ordered one product instead of another, so that the Low tab can say so. The replacement is on
///     the order. The original is there too when it was added before.
/// </summary>
internal sealed class OrderReplacement
{
    public int OrderId { get; init; }

    /// <summary>The original product.</summary>
    public required Guid ProductId { get; init; }

    public required Guid ReplacementId { get; init; }
}
