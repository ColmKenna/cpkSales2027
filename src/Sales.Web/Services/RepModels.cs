using System.Globalization;

namespace Sales.Web.Services;

/// <summary>A visit that the rep has just given another place in today's sequence.</summary>
/// <param name="Number">Its place, from 1.</param>
public sealed record SequencedVisitDto(string Location, int Number, int Count);

/// <summary>An order that lost products at its cut-off.</summary>
/// <param name="ToldAt">When the rep said that they told the customer, or null while they have not.</param>
public sealed record NotSuppliedOrderDto(
    RecordedOrderDto Order,
    int LocationId,
    string Location,
    string Customer,
    string Town,
    DateTimeOffset? ToldAt,
    NotSuppliedLineDto[] Lines);

/// <param name="Upcoming">The rep's visits that are overdue or due soon, first due date first.</param>
/// <param name="NotSupplied">
///     The orders that the rep has not told the customer about, and those that they told them about today.
/// </param>
/// <param name="Covering">The visits that the rep covers for others and has still to make, first due date first.</param>
/// <param name="Left">The visits that the rep has to finish at locations that went to others, first due date first.</param>
/// <param name="CycleDecisions">How many visits in the Cycle End Digest wait for a decision.</param>
public sealed record RepHomeDto(
    RepDayDto Today,
    UpcomingVisitDto[] Upcoming,
    NotSuppliedOrderDto[] NotSupplied,
    CoveredVisitDto[] Covering,
    LeftVisitDto[] Left,
    int CycleDecisions)
{
    /// <summary>How many orders the rep still has to tell the customer about, such as "1 Order to tell the customer about".</summary>
    public string NotSuppliedText => NotSupplied.Count(order => order.ToldAt is null) switch
    {
        0 => "No Orders left to tell customers about",
        1 => "1 Order to tell the customer about",
        var count => $"{count} Orders to tell customers about"
    };
}

public sealed record RepLocationMatchesDto(RepLocationMatchDto[] Items, int? Next);

/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
/// <param name="RangeReview">One of <see cref="RangeProposalStatuses" />, or null when the call proposed no Range changes.</param>
public sealed record LocationActivityDto(
    DateTimeOffset At, string? RepName, int? CallId, string? Channel, bool IsFollowUp, RecordedOrderDto[] Orders,
    string? RangeReview)
{
    /// <summary>What the call is called on the page, or null when there was none.</summary>
    public string? CallText => RecordedActivityDto.DescribeCall(Channel, IsFollowUp);

    /// <summary>Such as "Range Review: Partly Confirmed", or null when the call proposed no Range changes.</summary>
    public string? RangeReviewText =>
        RangeReview is null ? null : $"Range Review: {RangeProposalStatuses.Describe(RangeReview)}";
}

/// <summary>A position that a rep took with their device at a location, or that Head Office entered from a map.</summary>
/// <param name="AccuracyMetres">How far out the device said that it could be. Null when Head Office entered it.</param>
/// <param name="RepName">Who took it, or null when the signed-in rep or Head Office did.</param>
public sealed record RepPositionDto(
    int Id, double Latitude, double Longitude, double? AccuracyMetres, string? RepName, DateTimeOffset CapturedAt)
{
    public string PrecisionText => AccuracyMetres is null ? "Entered from a map" : "Confirmed on site";

    /// <summary>Such as "3 Dec 2026, 09:15 by you".</summary>
    public string TakenText =>
        $"{CapturedAt.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} by {RepName ?? (AccuracyMetres is null ? "Head Office" : "you")}";

    /// <summary>Such as "52.93290, -6.22440, to within about 12 m".</summary>
    public string PlaceText
    {
        get
        {
            var position = new PositionDto(Latitude, Longitude);
            return AccuracyMetres is { } metres
                ? string.Create(
                    CultureInfo.InvariantCulture, $"{position}, to within about {Math.Max(1, Math.Ceiling(metres)):0} m")
                : position.ToString();
        }
    }
}

/// <summary>What a rep's device read, for a location of theirs.</summary>
/// <param name="IsConfirmed">Whether the rep has seen that it is far from where the location should be.</param>
public sealed record PositionReadingDto(
    double Latitude, double Longitude, double AccuracyMetres, bool IsConfirmed);

/// <param name="Town">The town that it was measured from, or null for the position that the location has now.</param>
public sealed record FarReadingDto(double DistanceKm, string? Town)
{
    /// <summary>Such as "about 3.4 km from Rathdrum".</summary>
    public string DistanceText
    {
        get
        {
            // Rounded up, because what is just over the limit must not read as being on it.
            string distance = DistanceKm < 10
                ? (Math.Ceiling(DistanceKm * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture)
                : DistanceKm.ToString("N0", CultureInfo.InvariantCulture);
            return $"about {distance} km from {Town ?? "the position saved for this Location"}";
        }
    }
}

/// <param name="Far">Why the rep must confirm the reading before it is saved, or null when it was saved.</param>
public sealed record CapturedPositionDto(FarReadingDto? Far);

public sealed record RevertedPositionDto(int Id);

public sealed record RepBrandDto(int Id, string Name);

/// <param name="Brands">The brands that the rep is there for. Those can be none.</param>
/// <param name="PrimaryRep">Who owns the location, or null when nobody does.</param>
/// <param name="IsPrimaryRep">Whether the rep owns it as well.</param>
public sealed record SpecialistRoleDto(RepBrandDto[] Brands, string? PrimaryRep, bool IsPrimaryRep)
{
    public string Text => Brands.Length == 0
        ? "You are a Specialist here"
        : $"You are a Specialist here for {string.Join(", ", Brands.Select(brand => brand.Name))}";
}

/// <summary>One of a location's contacts, and how far they are with ordering online.</summary>
/// <param name="Status">
///     None, AwaitingApproval, NotSent, Declined, Invited, Expired, RenewalRequested, Active or Suspended.
/// </param>
/// <param name="ExpiresOn">The last day of an invitation that was sent, or null when there is none.</param>
/// <param name="CanSetUp">Whether the rep can ask for the account now, for the first time or again.</param>
/// <param name="CanRenew">Whether the rep can send the new invitation that the contact asked for, from their home page.</param>
public sealed record ContactAccountDto(
    int Id, string Name, string Status, string? DeclineReason, DateOnly? ExpiresOn, bool CanSetUp, bool CanRenew)
{
    public bool IsDeclined => Status == "Declined";

    public string StatusText => Status switch
    {
        "None" => "Not set up",
        "AwaitingApproval" => "Awaiting approval",
        "NotSent" => "Set up by a manager, but the invitation is not sent yet",
        "Declined" => $"Declined — {DeclineReason}",
        "Invited" => "Invited, but not signed in yet",
        "Expired" => "Invitation expired",
        "RenewalRequested" => "Invitation expired, and they asked for a new one",
        "Active" => "Active",
        "Suspended" => "Suspended, because the contact is inactive",
        _ => Status
    };

    /// <summary>What to know about the invitation, or null when there is nothing to add.</summary>
    public string? InvitationText => Status switch
    {
        "Invited" => $"The invitation expires on {ExpiresText}.",
        "Expired" => $"It expired on {ExpiresText}. They can ask for a new one with the link in their email.",
        _ => null
    };

    private string? ExpiresText => ExpiresOn?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}

/// <param name="IsAssigned">False when the location was the rep's before but is not now.</param>
/// <param name="Specialist">Null unless the rep is a Specialist there.</param>
/// <param name="Cover">Null unless the rep covers a visit there.</param>
/// <param name="Handover">Null unless the location went to somebody else and a visit was left with the rep.</param>
/// <param name="Positions">
///     The location's position and then the one before it, as far as there are any. Empty for a former owner.
/// </param>
/// <param name="Closure">Its temporary closure. Null for a former owner.</param>
/// <param name="ClosedAt">Since when it is closed for good, or null while it is open.</param>
/// <param name="VisitsDue">The visits that it is waiting for now, first deadline first. Empty for a former owner.</param>
/// <param name="Chain">What belongs to a Master Location. Null for any other location and for a former owner.</param>
public sealed record RepLocationDto(
    LocationDto Location,
    string Customer,
    RepMainContactDto? MainContact,
    bool IsAssigned,
    SpecialistRoleDto? Specialist,
    RepCoverDto? Cover,
    RepHandoverDto? Handover,
    RepPositionDto[] Positions,
    ClosureStateDto? Closure,
    DateTimeOffset? ClosedAt,
    VisitDueDto[] VisitsDue,
    ChainDto? Chain,
    LocationActivityDto[] Recent)
{
    /// <summary>Whether it is no customer's yet. The first accepted order changes that.</summary>
    public bool IsProspect { get; init; }

    /// <summary>The prospect that the signed-in rep saved and that this is the Location of, or null.</summary>
    public int? ProspectId { get; init; }

    /// <summary>Its contacts and how far each is with ordering online. Empty for a former owner and for a prospect.</summary>
    public ContactAccountDto[] Contacts { get; init; } = [];

    /// <summary>Whether the rep can record new Calls and take new Orders there.</summary>
    public bool CanRecord => IsAssigned && !Location.IsClosed;

    /// <summary>
    ///     Its chain when the rep can order for the branches there. A chain without an open branch is ordered for like any
    ///     other Location.
    /// </summary>
    public ChainDto? OrderableChain => CanRecord && Chain is { Branches.Length: > 0 } ? Chain : null;

    /// <summary>Whether the rep took Orders for it at its Master Location.</summary>
    public bool HasChainOrders => Recent.Any(activity =>
        activity.RepName is null && Array.Exists(activity.Orders, order => order.OrderedBy is not null));
}

public sealed record RepProductMatchesDto(RepProductDto[] Items, string? Next)
{
    /// <summary>
    ///     What matches in each Agreed Range of a branch, the oldest first. A product is listed once, so what is here is
    ///     not in Items. Empty when it was not asked for, or when the location has none.
    /// </summary>
    public AgreedProductsDto[] Agreed { get; init; } = [];
}

/// <summary>One page of products that match a search in an Agreed Range, without those that an older one has.</summary>
public sealed record AgreedProductsDto(int RangeId, string Name, RepProductDto[] Items, string? Next);
public sealed record RepRangeDto(int Id, string Name);

/// <summary>Another call that a call is linked to.</summary>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
public sealed record LinkedCallDto(int Id, string Channel, DateTimeOffset At, string? RepName);

/// <param name="Original">The call that the follow-up adds to.</param>
/// <param name="NotChecked">What nobody has checked on that call or its follow-ups.</param>
public sealed record FollowUpStartDto(LinkedCallDto Original, SuggestedProductDto[] NotChecked);

/// <param name="Unit">What the quantity is in, as the rep saw it.</param>
public sealed record OrderEntryDto(Guid ProductId, decimal Quantity, string Unit);

/// <param name="ProductIds">Empty unless the note is linked to products.</param>
/// <param name="CategoryId">Null unless the note is linked to a category.</param>
public sealed record CompetitorNoteEntryDto(string? Text, CompetitorNoteLink Link, Guid[] ProductIds, int? CategoryId);

/// <param name="Channel">InPerson or Phone.</param>
/// <param name="Order">Saved as a draft Order on the Call, unless it is empty.</param>
/// <param name="FollowUpOf">The call that this one adds to, or null when it stands alone.</param>
/// <param name="OutcomeIds">The outcomes of campaigns, one for each campaign at most.</param>
/// <param name="OneOffVisitId">The single one-off visit that the call is for, or null for the location's usual visit.</param>
public sealed record SaveCallDto(
    Guid SubmissionId, string Channel, string? PitchNotes, StockEntryDto[] Stock, OrderEntryDto[] Order,
    CompetitorNoteEntryDto[] CompetitorNotes, int? FollowUpOf, ReplacedProductDto[] Replaced, int[] OutcomeIds,
    int? OneOffVisitId = null)
{
    /// <summary>What to ask Head Office to change about the chain's Ranges, each Range once.</summary>
    public RangeChangeDto[] RangeChanges { get; init; } = [];
}

/// <summary>Says that the rep orders one product instead of another.</summary>
public sealed record ReplacedProductDto(Guid ProductId, Guid ReplacementId);

public sealed record SavedCallDto(int Id, string Channel);

/// <param name="Number">Which of the notes on the call it is.</param>
public sealed record CompetitorNoteTextDto(int Number, string? Text);

/// <param name="Revision">The one that the rep was shown. The correction is refused if there is a later one.</param>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="Stock">What stays on the Call. A product that is left out is removed.</param>
/// <param name="CompetitorNotes">The notes that stay on the Call. One that is left out is removed.</param>
/// <param name="OutcomeIds">The outcome that each campaign on the Call has now. A campaign without one loses it.</param>
/// <param name="RangeIds">The Ranges whose proposed change stays. One that is left out is no longer proposed.</param>
public sealed record CorrectCallDto(
    int Revision, string Channel, string? PitchNotes, StockEntryDto[] Stock, CompetitorNoteTextDto[] CompetitorNotes,
    int[] OutcomeIds, int[] RangeIds);

/// <param name="Unit">What the count is in.</param>
/// <param name="WasRemoved">Whether the product was on this order and the rep took it off.</param>
/// <param name="ReplacementIds">The products on this order that the rep ordered instead.</param>
public sealed record LowProductDto(
    RepProductDto Product, decimal? Count, string Unit, bool WasRemoved, Guid[] ReplacementIds)
{
    public string StockText => SuggestedProductDto.DescribeStock(Count, Unit, isLow: true);
}

/// <param name="HasFollowUps">Whether it also has what follow-ups to the call found.</param>
public sealed record LowProductsDto(DateTimeOffset CalledAt, bool HasFollowUps, LowProductDto[] Items);

/// <param name="Id">Null when the order has not been started.</param>
/// <param name="State">Draft or Pending. Orders in other states cannot be opened here.</param>
/// <param name="CanEdit">False for a draft at a location that is no longer the rep's or is closed for good, which they can only delete.</param>
/// <param name="Low">What the order's call, or else the location's latest one with those it is linked to, marked low. Null without a call.</param>
/// <param name="SpecialistBrands">The brands that the rep is a Specialist for at the location.</param>
public sealed record DraftOrderDto(
    int? Id,
    string State,
    bool CanEdit,
    LocationDto Location,
    DraftOrderLineDto[] Lines,
    LowProductsDto? Low,
    DateTimeOffset CutOffAt,
    RepBrandDto[] SpecialistBrands)
{
    public bool IsPending => State == "Pending";

    /// <summary>Whether the Location is a prospect's, which accepting the Order makes a customer's.</summary>
    public bool IsProspect { get; init; }

    /// <summary>Whether the rep flagged this Order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }

    /// <summary>Optional note written by the rep when flagging this Order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>When Head Office rejected this Order, or null.</summary>
    public DateTimeOffset? RejectedAt { get; init; }

    /// <summary>Reason shown when Head Office rejects the Order. HoldNote is never sent to reps.</summary>
    public string? RejectionReason { get; init; }

    /// <summary>The Master Location that ordered it for this branch, or null when the location orders for itself.</summary>
    public OrderingMasterDto? OrderedBy { get; init; }

    /// <summary>How many % the rep may take off a price now. It is 0 when they cannot lower any.</summary>
    public decimal DiscountPercent { get; init; }

    /// <summary>How much the rep may give free of charge in a month. It is 0 when they cannot give any.</summary>
    public int FreePerMonth { get; init; }

    /// <summary>How much of <see cref="FreePerMonth" /> is left in this month.</summary>
    public decimal FreeRemaining { get; init; }

    /// <summary>The offers that apply or that the order has earned, which are fixed once it is submitted.</summary>
    public DraftOrderOfferDto[] Offers { get; init; } = [];

    /// <summary>The offers that the order is close to, those that save most first.</summary>
    public OfferWithinReachDto[] WithinReach { get; init; } = [];

    /// <summary>What the customer saves with all the offers that apply.</summary>
    public decimal OfferSavings => Offers.Sum(offer => offer.Saving ?? 0m);

    /// <summary>When the order stops being open to change, such as "24 Dec at 17:00".</summary>
    public string CutOffText => CutOffAt.ToString("d MMM 'at' HH:mm", CultureInfo.InvariantCulture);
}

/// <param name="CanOpen">Whether the rep may work there now.</param>
public sealed record OrderingMasterDto(int Id, string Name, string Town, bool CanOpen);

/// <summary>An order as a page showed it. The change is refused if the order has been submitted or closed since.</summary>
internal sealed record SeenOrder(int LocationId, int OrderId, bool IsPending)
{
    public string State => IsPending ? "Pending" : "Draft";
}

public sealed record ReviewedLineDto(Guid ProductId, decimal Quantity, decimal UnitPrice);
public sealed record ReviewedOfferDto(int PromotionId, decimal Quantity, decimal Discount);

/// <param name="LostOffers">The offers that the change took off the order, as they were before it.</param>
public sealed record ChangedOrderDto(int Id, DraftOrderOfferDto[]? LostOffers = null);

/// <param name="Product">Null when the signed-in rep may not see it.</param>
/// <param name="Unit">What the count is in.</param>
public sealed record SavedStockLineDto(
    Guid ProductId, SavedProductDto? Product, decimal? Count, string Unit, bool IsLow)
{
    public string StockText => SuggestedProductDto.DescribeStock(Count, Unit, IsLow);

    /// <summary>Whether it was saved as Not checked.</summary>
    public bool IsNotChecked => Count is null && !IsLow;
}

/// <param name="Number">Tells the notes of one call apart. It stays the same when another note is removed.</param>
/// <param name="Products">Has a null for each product that the signed-in rep may not see.</param>
/// <param name="CategoryPath">Null when the note is not linked to a category, or the rep may not see it.</param>
public sealed record SavedCompetitorNoteDto(
    int Number, string Text, CompetitorNoteLink Link, SavedProductDto?[] Products, string[]? CategoryPath);

/// <summary>What a rep recorded on a call about a campaign.</summary>
/// <param name="CompletedVisit">Whether the campaign's visit was made on this call. It stays made when the call is corrected.</param>
/// <param name="Choices">The campaign's Outcome List.</param>
public sealed record SavedOutcomeDto(CampaignDto Campaign, int OutcomeId, bool CompletedVisit, CampaignOutcomeDto[] Choices)
{
    public string? Name => Array.Find(Choices, choice => choice.Id == OutcomeId)?.Name;

    public string EffectText =>
        CompletedVisit ? "This Call completed the visit." : "This Call did not complete the visit.";
}

/// <param name="Revision">Goes up with every correction.</param>
/// <param name="IsAssigned">Whether the location is the signed-in rep's now.</param>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
/// <param name="Original">The call that a follow-up adds to. Null when it is not a follow-up, or the rep may not see it.</param>
/// <param name="FollowUps">The calls that add to this one, earliest first.</param>
public sealed record SavedCallRecordDto(
    int Id,
    int Revision,
    LocationDto Location,
    bool IsAssigned,
    string Channel,
    DateTimeOffset At,
    string? RepName,
    string? PitchNotes,
    SavedStockLineDto[] Stock,
    SavedCompetitorNoteDto[] CompetitorNotes,
    SavedOutcomeDto[] Outcomes,
    RecordedOrderDto[] Orders,
    bool IsFollowUp,
    LinkedCallDto? Original,
    LinkedCallDto[] FollowUps)
{
    /// <summary>The single one-off visit that the call was for, or null.</summary>
    public OneOffDto? OneOff { get; init; }

    /// <summary>Null when the call proposed no Range changes.</summary>
    public SavedRangeReviewDto? RangeReview { get; init; }

    public string CallText => RecordedActivityDto.DescribeCall(Channel, IsFollowUp)!;

    /// <summary>Whether the rep can record a follow-up, or continue a draft from this Call.</summary>
    public bool CanRecord => IsAssigned && !Location.IsClosed;

    /// <summary>Only the rep who recorded a Call can correct it.</summary>
    public bool CanEdit => RepName is null;

    public string StockHeading => Channel == "Phone" ? "Stock mentioned" : "Stock Check";
}

/// <param name="Channel">InPerson or Phone.</param>
public sealed record OrderCallDto(int Id, string Channel)
{
    public string CallText => RecordedActivityDto.DescribeCall(Channel)!;
}

/// <summary>What was taken off an order at its cut-off.</summary>
/// <param name="ToldAt">When the rep who took the order said that they told the customer, or null.</param>
/// <param name="SettledAt">When the first call at the location after the cut-off was, which settles it too, or null.</param>
public sealed record SavedNotSuppliedDto(DateTimeOffset? ToldAt, DateTimeOffset? SettledAt, NotSuppliedLineDto[] Lines);

/// <param name="State">Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="CutOffAt">When a pending order is accepted. Null for any other.</param>
/// <param name="RepName">Who took it, or null when the signed-in rep did.</param>
/// <param name="OrderedBy">The Master Location that ordered it for this branch, or null when the location did.</param>
/// <param name="Call">Null when the order was taken without a call.</param>
/// <param name="NotSupplied">Null when the order lost nothing at its cut-off.</param>
public sealed record SavedOrderRecordDto(
    int Id,
    LocationDto Location,
    string State,
    string Despatched,
    DateTimeOffset TakenAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    string? RepName,
    string? OrderedBy,
    OrderCallDto? Call,
    SavedNotSuppliedDto? NotSupplied,
    SavedOrderLineDto[] Lines,
    OrderOfferDto[] Offers)
{
    /// <summary>Whether the Location is a prospect's, which accepting an Order makes a customer's.</summary>
    public bool IsProspect { get; init; }

    /// <summary>Whether the rep flagged this Order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }

    /// <summary>Optional note written by the rep when flagging this Order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>When Head Office rejected this Order, or null.</summary>
    public DateTimeOffset? RejectedAt { get; init; }

    /// <summary>Reason shown when Head Office rejects the Order. HoldNote is never sent to reps.</summary>
    public string? RejectionReason { get; init; }

    /// <summary>Whether the customer placed it online. RepName is then the buyer.</summary>
    public bool IsOnline { get; init; }

    /// <summary>Whether it is for the signed-in rep to tell the customer what was not supplied.</summary>
    public bool IsReadersToTell { get; init; }

    /// <summary>Only the rep who took the order can change it, until it is accepted.</summary>
    public bool CanEdit => RepName is null && State == "Pending";

    /// <summary>
    ///     Only the rep who took the order, or who has the location when it was placed online, says whether they told the
    ///     customer, until a call settles it.
    /// </summary>
    public bool CanTell => IsReadersToTell && NotSupplied is { SettledAt: null };

    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    /// <summary>What the state means for the location.</summary>
    public string? StateText => (State, Despatched) switch
    {
        ("Pending", _) => "Submitted, and waiting for the order cut-off.",
        ("Held", _) => "On hold — we'll be in touch",
        ("Rejected", _) => "Rejected by Head Office. Nothing on this Order will be supplied.",
        (_, DespatchProgressNames.Part) => "The warehouse has sent some of this Order. The rest is outstanding.",
        (_, DespatchProgressNames.All) => "The warehouse has sent everything on this Order.",
        ("Accepted", _) => "Accepted at the order cut-off. It can no longer be changed.",
        ("Cancelled", _) when NotSupplied is not null =>
            "Cancelled at the order cut-off, because every product on it was Unavailable by then. Nothing on it will be supplied.",
        ("Cancelled", _) => "Nothing on this Order will be supplied.",
        _ => null
    };

    public decimal Total => Lines.Sum(line => line.Total) - Offers.Sum(offer => offer.Discount);
}
