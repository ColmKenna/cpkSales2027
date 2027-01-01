using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     Says that a rep downloaded their day to a tablet, and when. What they record offline names the snapshot that they
///     had, so that it can be checked against how things were then. The server keeps locations, pricing facts and
///     the range changes that the rep could propose.
/// </summary>
internal sealed class RepSnapshot
{
    public required Guid Id { get; init; }
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;

    /// <summary>A moment before anything in it was read, so nothing in it is older.</summary>
    public required DateTimeOffset TakenAtUtc { get; init; }

    /// <summary>The locations in it: those where the rep could work then.</summary>
    public required int[] LocationIds { get; init; }

    /// <summary>
    ///     Pricing and range review facts, as <see cref="SnapshotFacts.Pack" /> makes them. Null for one taken before
    ///     the tablet could take orders.
    /// </summary>
    public byte[]? Prices { get; init; }
}

/// <summary>What a tablet needs to show a rep's day without a connection.</summary>
/// <param name="TakenAt">In the reps' local time.</param>
/// <param name="Upcoming">See <see cref="RepHomeStore.ReadUpcomingAsync" />.</param>
/// <param name="Locations">Every location where the rep can work, in the order in which they are listed.</param>
/// <param name="Products">Every product that the rep may see, by name.</param>
/// <param name="Categories">See <see cref="RepProductStore.ReadCategoriesAsync" />.</param>
/// <param name="Ranges">See <see cref="RepProductStore.ReadRangesAsync" />.</param>
/// <param name="LowStockLevels">The levels of locations with the same profiles, once for all of those.</param>
/// <param name="Pricing">What prices and offers follow from, besides the products and locations.</param>
/// <param name="Replacements">The products that replace those that are not active. The rep may see both.</param>
/// <param name="Leads">The rep's active, stale and scheduled leads, newest first.</param>
/// <param name="Towns">Every active town, by name, because a rep can visit a business anywhere.</param>
/// <param name="Planner">This week and the next.</param>
/// <param name="LateFrom">See <see cref="SyncReminderOptions.LateFrom" />.</param>
internal sealed record SnapshotContent(
    Guid Id,
    DateTimeOffset TakenAt,
    string RepId,
    string RepName,
    RepDay Today,
    IReadOnlyList<UpcomingVisit> Upcoming,
    IReadOnlyList<CoveredVisit> Covering,
    IReadOnlyList<LeftVisit> Left,
    IReadOnlyList<SnapshotLocation> Locations,
    IReadOnlyList<CountableProduct> Products,
    IReadOnlyList<CategoryMatch> Categories,
    IReadOnlyList<RepRange> Ranges,
    IReadOnlyList<IReadOnlyList<LowStockLevel>> LowStockLevels,
    SnapshotPricing Pricing,
    IReadOnlyList<ReplacedProduct> Replacements,
    IReadOnlyList<OpenLead> Leads,
    IReadOnlyList<TownSummary> Towns,
    RepPlanner Planner,
    TimeOnly LateFrom)
{
    /// <summary>The ranges that <see cref="SnapshotLocation.AgreedRangeIds" /> name, once for all branches.</summary>
    public IReadOnlyList<SnapshotRange> AgreedRanges { get; init; } = [];

    /// <summary>The brands that <see cref="SnapshotLocation.SpecialistBrandIds" /> name, once for all locations.</summary>
    public IReadOnlyList<RepBrand> SpecialistBrands { get; init; } = [];

    /// <summary>The rep's orders that are not submitted yet. Their locations need not be among the others.</summary>
    public IReadOnlyList<WaitingDraft> Drafts { get; init; } = [];

    /// <summary>The rep's latest dead and converted leads.</summary>
    public SettledLeads SettledLeads { get; init; } = new([], false);

    /// <summary>The prospects that the rep can go on with, newest first.</summary>
    public IReadOnlyList<OpenProspect> Prospects { get; init; } = [];

    /// <summary>The rep's latest prospects that they can't go on with.</summary>
    public SettledProspects SettledProspects { get; init; } = new([], false);

    /// <summary>Those that a prospect can have. See <see cref="ProspectStore.ReadLocationTypesAsync" />.</summary>
    public IReadOnlyList<TypeChoice> LocationTypes { get; init; } = [];

    /// <summary>See <see cref="NotSuppliedStore.ReadAsync" />. Their locations need not be among the others.</summary>
    public IReadOnlyList<NotSuppliedOrder> NotSupplied { get; init; } = [];

    /// <summary>See <see cref="CycleEndStore.ReadAsync" />. Its visits need not be at the other locations either.</summary>
    public CycleEndDigest? CycleEnd { get; init; }
}

/// <param name="VisitsDue">The visits that it is waiting for now, first deadline first.</param>
/// <param name="Campaigns">See <see cref="CallStore.ReadCampaignsAsync" />.</param>
/// <param name="OneOffs">See <see cref="CallStore.ReadOneOffsAsync" />.</param>
/// <param name="LastCheckedAt">See <see cref="SuggestedStock" />.</param>
/// <param name="Suggested">What a stock check starts from, by product name.</param>
/// <param name="LowStock">Which of the snapshot's low-stock levels it has, or null for none.</param>
/// <param name="RecentCalls">The latest calls there, whoever recorded them, latest first.</param>
/// <param name="CustomerId">Whom it belongs to, which decides its promotions.</param>
/// <param name="PriceTierIds">The tiers of that customer.</param>
/// <param name="RecentOrders">The latest submitted orders for it, whoever took them, latest first.</param>
/// <param name="Usual">See <see cref="DraftOrderStore.ReadUsualQuantitiesAsync" />.</param>
/// <param name="Position">Where it is, or null when nobody has said.</param>
/// <param name="TownPosition">Where a device should be when it is in the town, or null while Head Office has not said.</param>
/// <param name="Chain">What a multi-branch order there needs. Null unless it is a Master Location.</param>
internal sealed record SnapshotLocation(
    RepLocationMatch Match,
    TownSummary Town,
    RepMainContact? MainContact,
    IReadOnlyList<VisitDueSummary> VisitsDue,
    IReadOnlyList<CallCampaign> Campaigns,
    IReadOnlyList<CallOneOff> OneOffs,
    DateTimeOffset? LastCheckedAt,
    IReadOnlyList<SuggestedProduct> Suggested,
    int? LowStock,
    IReadOnlyList<SnapshotCall> RecentCalls,
    int CustomerId,
    IReadOnlyList<int> PriceTierIds,
    IReadOnlyList<SnapshotOrder> RecentOrders,
    IReadOnlyList<UsualQuantity> Usual,
    RepPosition? Position,
    GeoPosition? TownPosition,
    SnapshotChain? Chain)
{
    /// <summary>See <see cref="RepLocation.Address" />.</summary>
    public string? Address { get; init; }

    /// <summary>Its temporary closure that has not ended, which can be still to come, or null.</summary>
    public ClosedDays? Closure { get; init; }

    /// <summary>
    ///     What the chain of a branch agreed to stock, oldest first, without archived ranges. A Master Location has them in
    ///     its Chain.
    /// </summary>
    public IReadOnlyList<int> AgreedRangeIds { get; init; } = [];

    /// <summary>The brands that the rep is a specialist for there and has products of, by name.</summary>
    public IReadOnlyList<int> SpecialistBrandIds { get; init; } = [];

    /// <summary>
    ///     The submission id of the rep's prospect that it is or was, so that their tablet finds it for what they recorded
    ///     at the prospect before. Null for any other location.
    /// </summary>
    public Guid? ProspectId { get; init; }

    /// <summary>See <see cref="ContactAccounts.ReadContactAccountsByLocationAsync" />.</summary>
    public IReadOnlyList<ContactAccount> Contacts { get; init; } = [];

    /// <summary>The one before Position, which the rep can go back to, or none.</summary>
    public IReadOnlyList<RepPosition> EarlierPositions { get; init; } = [];

    /// <summary>Set when the rep is a specialist there, also when they own it.</summary>
    public SpecialistRole? Specialist { get; init; }

    /// <summary>Set when the rep covers a visit there.</summary>
    public RepCover? Cover { get; init; }

    /// <summary>Set when it went to somebody else and a visit was left with the rep.</summary>
    public RepHandover? Handover { get; init; }

    /// <summary>Since when it is closed for good, in the reps' local time, or null while it is open.</summary>
    public DateTimeOffset? ClosedAt { get; init; }
}

/// <summary>The branches of a Master Location, and what they agreed to stock.</summary>
/// <param name="Branches">Those that are not closed for good, in the order in which they are listed.</param>
/// <param name="ClosedBranches">How many are left out of Branches.</param>
/// <param name="AgreedRanges">Oldest first, without archived ones.</param>
/// <param name="IsOrderStarted">Whether the rep has a multi-branch order there on the website.</param>
internal sealed record SnapshotChain(
    IReadOnlyList<ChainBranch> Branches,
    int ClosedBranches,
    IReadOnlyList<SnapshotRange> AgreedRanges,
    bool IsOrderStarted)
{
    /// <summary>The ranges the rep can review on a call, including changes awaiting Head Office.</summary>
    public IReadOnlyList<ReviewedRange> ReviewedRanges { get; init; } = [];

    /// <summary>AgreedRanges and the archived ones, with when each was agreed. See <see cref="Chain.AgreedRanges" />.</summary>
    public IReadOnlyList<ChainRange> AllAgreedRanges { get; init; } = [];

    /// <summary>See <see cref="Chain.Proposals" />.</summary>
    public IReadOnlyList<OpenRangeProposal> Proposals { get; init; } = [];

    /// <summary>See <see cref="Chain.Orders" />.</summary>
    public IReadOnlyList<ChainOrder> Orders { get; init; } = [];
}

/// <param name="ProductIds">Its products that are among the snapshot's.</param>
internal sealed record SnapshotRange(int Id, string Name, IReadOnlyList<Guid> ProductIds);

/// <param name="At">In the reps' local time.</param>
/// <param name="RepName">Who recorded it, or null when the reader did.</param>
/// <param name="Stock">A product that the reader may not see is not among the snapshot's.</param>
/// <param name="CompetitorNotes">Their text. Apps from before Notes show only this.</param>
internal sealed record SnapshotCall(
    int Id,
    CallChannel Channel,
    DateTimeOffset At,
    string? RepName,
    bool IsFollowUp,
    string? PitchNotes,
    IReadOnlyList<StockEntry> Stock,
    IReadOnlyList<string> CompetitorNotes)
{
    /// <summary>The one-off visit that the call was for, or null.</summary>
    public OneOffSummary? OneOff { get; init; }

    /// <summary>What the rep recorded about campaigns.</summary>
    public IReadOnlyList<SnapshotOutcome> Outcomes { get; init; } = [];

    /// <summary>What became of the range changes that it proposed, or null when there were none.</summary>
    public SavedRangeReview? RangeReview { get; init; }

    /// <summary>The competitor notes, with what each is linked to.</summary>
    public IReadOnlyList<SavedCompetitorNote> Notes { get; init; } = [];

    /// <summary>What a follow-up to it adds to: the call itself, or the first one when it is a follow-up.</summary>
    public FollowedUpCall? FollowUp { get; init; }
}

/// <summary>What a rep recorded on a call about a campaign.</summary>
/// <param name="CompletedVisit">Whether the campaign's visit was made on this call.</param>
internal sealed record SnapshotOutcome(string Campaign, string Outcome, bool CompletedVisit);

/// <param name="At">When it was taken, in the reps' local time.</param>
/// <param name="TakenBy">Who took it, or null when the reader did.</param>
/// <param name="Total">Without tax, after its offers.</param>
internal sealed record SnapshotOrder(
    int Id,
    LocationOrderState State,
    DateTimeOffset At,
    string? TakenBy,
    decimal Total,
    IReadOnlyList<SnapshotOrderLine> Lines)
{
    public DespatchProgress Despatched { get; init; }

    /// <summary>The Master Location that ordered it for this branch, or null when the location did.</summary>
    public string? OrderedBy { get; init; }

    /// <summary>The call that it was taken on, or null.</summary>
    public LinkedCall? Call { get; init; }

    public DateTimeOffset? SubmittedAt { get; init; }

    /// <summary>When it is accepted, or null unless it is pending.</summary>
    public DateTimeOffset? CutOffAt { get; init; }

    public DateTimeOffset? AcceptedAt { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }

    /// <summary>See <see cref="SavedOrderRecord.RejectionReason" />.</summary>
    public string? RejectionReason { get; init; }

    public bool IsFlagged { get; init; }
    public string? FlagNote { get; init; }

    /// <summary>What its offers take off together. Apps from before Offers show only this.</summary>
    public decimal OfferDiscount { get; init; }

    public IReadOnlyList<SavedOffer> Offers { get; init; } = [];

    /// <summary>What was taken off at its cut-off. The snapshot names the products, so they have no name here.</summary>
    public IReadOnlyList<RepNotSuppliedLine> NotSupplied { get; init; } = [];

    /// <summary>Whether the customer knows what is in NotSupplied, or null when that is nothing.</summary>
    public SnapshotTelling? Telling { get; init; }
}

/// <summary>What became of telling a customer what was taken off an order. The times are in the reps' local time.</summary>
/// <param name="RemovedAt">When it was taken off.</param>
/// <param name="ToldAt">See <see cref="SavedNotSupplied" />.</param>
/// <param name="SettledAt">The same.</param>
/// <param name="IsReadersToTell">See <see cref="SavedOrderRecord.IsReadersToTell" />.</param>
/// <param name="IsOnline">Whether the customer placed the order themselves.</param>
internal sealed record SnapshotTelling(
    DateTimeOffset RemovedAt, DateTimeOffset? ToldAt, DateTimeOffset? SettledAt, bool IsReadersToTell, bool IsOnline);

/// <summary>A product that the reader may not see is not among the snapshot's.</summary>
/// <param name="IsFree">Whether the rep or an offer gave it free of charge.</param>
internal sealed record SnapshotOrderLine(
    Guid ProductId, decimal Quantity, UnitOfMeasure Unit, decimal UnitPrice, bool IsFree)
{
    /// <summary>Whether it is the free reward of an offer. IsFree is then true too.</summary>
    public bool IsReward { get; init; }

    /// <summary>Null when the rep did not lower the price.</summary>
    public SavedOverride? Override { get; init; }

    /// <summary>What was sent of it, earliest first.</summary>
    public IReadOnlyList<LineDespatch> Despatches { get; init; } = [];
}
