using System.Globalization;

namespace Sales.Web.Services;

/// <param name="State">Draft, Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
public sealed record RecordedOrderDto(int Id, string State, string Despatched)
{
    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    public bool IsSubmitted => State != "Draft";

    /// <summary>The name of the Master Location that ordered it for this branch, or null when the location did.</summary>
    public string? OrderedBy { get; init; }

    /// <summary>
    ///     Whether the rep can change it as a draft wherever it is for, because they work at the Master Location that
    ///     ordered it.
    /// </summary>
    public bool CanDraftForChain { get; init; }

    /// <summary>What the rep who took the order can do with it, or null when they can only look at it.</summary>
    /// <param name="canDraft">Whether the location is the rep's now, and open. A draft elsewhere can only be deleted.</param>
    public string? DescribeAction(bool canDraft) => State switch
    {
        "Draft" => canDraft || CanDraftForChain ? "Continue" : "Delete",
        "Pending" => "Edit",
        _ => null
    };
}

/// <param name="CallId">Null for an order that was not taken on a call today.</param>
/// <param name="Channel">InPerson or Phone for a call, and null without one.</param>
public sealed record RecordedActivityDto(
    DateTimeOffset At,
    int LocationId,
    string Location,
    string Customer,
    string Town,
    int? CallId,
    string? Channel,
    bool IsFollowUp,
    RecordedOrderDto[] Orders)
{
    /// <summary>What the call is called on the page, or null when there was none.</summary>
    public string? CallText => DescribeCall(Channel, IsFollowUp);

    internal static string? DescribeCall(string? channel, bool isFollowUp = false) => (channel, isFollowUp) switch
    {
        (null, _) => null,
        ("InPerson", false) => "In-person Call",
        ("InPerson", true) => "Follow-up in-person Call",
        (_, false) => $"{channel} Call",
        _ => $"Follow-up {channel.ToLowerInvariant()} Call"
    };
}

/// <summary>A stop that the rep planned for today: a location, or a single one-off there.</summary>
/// <param name="Due">The visit due with the first deadline.</param>
/// <param name="CoverForRepName">Who has the visit and is off, when the rep covers it. Otherwise null.</param>
/// <param name="IsLeft">Whether the location is somebody else's now, and the visit was left with the rep to finish.</param>
/// <param name="MadeAt">When the visit was made, or null while it is still to be made.</param>
/// <param name="MadeBy">Who made it, or null when the rep did or nobody has.</param>
/// <param name="Activity">The rep's own call that completed it, with its orders. Otherwise null.</param>
/// <param name="Campaigns">The campaigns that the rep has still to visit for, first due date first.</param>
public sealed record TodaysVisitDto(
    int LocationId,
    string Location,
    string Customer,
    TownDto Town,
    VisitDueDto Due,
    string? CoverForRepName,
    bool IsLeft,
    DateTimeOffset? MadeAt,
    string? MadeBy,
    RecordedActivityDto? Activity,
    CampaignDto[] Campaigns)
{
    public VisitStop Stop => new(LocationId, Due.OneOff?.Id);

    /// <summary>What tells the stops at one location apart, such as "Murphy's (one-off visit)".</summary>
    public string Name => PlannedLocationDto.Describe(Location, Stop);

    /// <summary>Why the rep makes the visit when it is not simply their own, such as "Covering for Colm".</summary>
    public string? RoleText => CoverForRepName is not null ? RepCoverDto.Describe(CoverForRepName)
        : IsLeft ? RepHandoverDto.FinishVisit
        : Due.HandoverText;

    /// <summary>Such as "by Aoife at 10:05" or "on Fri 9 Oct 2026 at 10:05". Null while it is still to be made.</summary>
    public string? DescribeMade(DateOnly today) => MadeAt is not { } at ? null
        : (MadeBy is null ? "" : $"by {MadeBy} ") +
            (DateOnly.FromDateTime(at.DateTime) == today ? "" : $"on {VisitDueDto.Format(DateOnly.FromDateTime(at.DateTime))} ") +
            $"at {at.ToString("HH:mm", CultureInfo.InvariantCulture)}";
}

/// <summary>Visits in the same town that the rep makes one after the other.</summary>
/// <param name="FirstNumber">The place of the first one in the day, from 1.</param>
public sealed record TownStop(TownDto Town, int FirstNumber, IReadOnlyList<TodaysVisitDto> Visits);

/// <param name="Visits">The visits that are scheduled for the day, in the rep's sequence.</param>
/// <param name="Activities">What else the rep has recorded on the day, earliest first.</param>
public sealed record RepDayDto(DateOnly Date, TodaysVisitDto[] Visits, RecordedActivityDto[] Activities)
{
    /// <summary>The towns as the rep drives through them. One that they come back to is there again.</summary>
    public IEnumerable<TownStop> Towns
    {
        get
        {
            for (int first = 0, next; first < Visits.Length; first = next)
            {
                TownDto town = Visits[first].Town;
                next = first + 1;
                while (next < Visits.Length && Visits[next].Town.Id == town.Id)
                    next++;
                yield return new TownStop(town, first + 1, Visits[first..next]);
            }
        }
    }
}

/// <summary>A visit that the rep has just given another place in today's sequence.</summary>
/// <param name="Number">Its place, from 1.</param>
public sealed record SequencedVisitDto(string Location, int Number, int Count);

/// <summary>
///     A visit of the rep's that is overdue or due soon, or that a manager asked for: a location's recurring visits
///     together, one of a campaign or a single one-off.
/// </summary>
/// <param name="Due">The one with the first deadline.</param>
/// <param name="ScheduledOn">The day that the rep chose, or null while they need one.</param>
public sealed record UpcomingVisitDto(
    int LocationId,
    string Location,
    string Customer,
    string Town,
    VisitDueDto Due,
    DateOnly? ScheduledOn)
{
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {PlannerDto.Name(day)}" : "No day yet";

    /// <summary>When it is due. A one-off that is not overdue has its whole Due Window, because that can begin later.</summary>
    public string DueText => Due is { OneOff: not null, IsOverdue: false } ? Due.PeriodText : Due.DeadlineText;

    /// <summary>What the list that it belongs to is called.</summary>
    public string DescribeUrgency(DateOnly today) => Due.IsOverdue ? "Overdue"
        : IsForLater(today) ? "One-off visits for later"
        : $"Due within {VisitPlanRules.DueSoonDays} days";

    /// <summary>Whether it can't be made yet or is not due soon. Only single one-offs are listed that early.</summary>
    public bool IsForLater(DateOnly today) =>
        Due.StartsOn > today || Due.EndsOn > today.AddDays(VisitPlanRules.DueSoonDays);
}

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

/// <summary>A visit that the rep covers for its owner, who is off.</summary>
/// <param name="ScheduledOn">The day that the rep chose, or null while they need one.</param>
/// <param name="CoverEndsOn">The last day on which the rep can work at the location.</param>
public sealed record CoveredVisitDto(
    int LocationId,
    string Location,
    string Customer,
    string Town,
    string ForRepName,
    VisitDueDto Due,
    DateOnly? ScheduledOn,
    DateOnly CoverEndsOn)
{
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {PlannerDto.Name(day)}" : "No day yet";
}

/// <summary>A visit that the rep has to finish at a location that went to somebody else.</summary>
/// <param name="OwnerName">Who owns the location now, or null when nobody does.</param>
/// <param name="ScheduledOn">The day that the rep chose, or null while they need one.</param>
public sealed record LeftVisitDto(
    int LocationId,
    string Location,
    string Customer,
    string Town,
    string? OwnerName,
    VisitDueDto Due,
    DateOnly? ScheduledOn)
{
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {PlannerDto.Name(day)}" : "No day yet";
}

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

/// <param name="IsClosed">Whether it is closed for good.</param>
/// <param name="IsSpecialist">Whether the rep is only a Specialist there, and not its Primary Rep.</param>
/// <param name="CoveringFor">The Primary Rep that the rep covers a visit for, or null.</param>
/// <param name="IsFinishing">Whether it is somebody else's now, and the rep still finishes a visit there.</param>
public sealed record RepLocationMatchDto(
    int Id, string Name, string Customer, string Town, bool IsClosed, bool IsSpecialist, string? CoveringFor,
    bool IsFinishing)
{
    /// <summary>Whether it is no customer's yet.</summary>
    public bool IsProspect { get; init; }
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

/// <param name="IsActive">False when they need a replacement.</param>
public sealed record RepMainContactDto(string Name, bool IsActive);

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

/// <summary>The price of one unit on a line with at least this quantity.</summary>
public sealed record PriceStepDto(decimal FromQuantity, decimal Price);

/// <param name="UnitPrice">What one costs now at the location that it was read for, without tax.</param>
/// <param name="Availability">
///     Active, Discontinuing or RunOut, or TemporarilyUnavailable or Unavailable for a product that can be counted but
///     not ordered.
/// </param>
/// <param name="RunOutRemaining">How much is left of a product that Head Office put in run-out, when that is known.</param>
/// <param name="ExpectedBack">Around when a product that is temporarily unavailable should be back, when that is known.</param>
/// <param name="IsRetired">Whether Head Office retired the product, so that it is unavailable whatever its Ranges are.</param>
/// <param name="IsRemovedAtCutOff">
///     Whether the order cut-off would take the product off a pending order now. One that only ran out stays on.
/// </param>
public sealed record RepProductDto(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    MeasureDto Measure,
    string Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null,
    bool IsRetired = false,
    bool IsRemovedAtCutOff = false)
{
    /// <summary>
    ///     The quantity breaks that make it cheaper than <see cref="UnitPrice" /> here, smallest quantity first. Each has
    ///     a lower price than the ones before it.
    /// </summary>
    public PriceStepDto[] Breaks { get; init; } = [];

    /// <summary>What the quantity breaks are, such as "10+ at €2.00, 30+ at €1.75".</summary>
    public string BreaksText =>
        string.Join(", ", Breaks.Select(step => Units.BreakText(step.FromQuantity, step.Price, Measure.Unit)));

    /// <summary>What one costs before the Customer's Price Tiers and any quantity break.</summary>
    public decimal BasePrice { get; init; }

    /// <summary>What each of the Customer's Price Tiers asks, lowest first, also when that is not below the Base Price.</summary>
    public TierCandidateDto[] TierPrices { get; init; } = [];

    /// <summary>
    ///     Every quantity break that is in use, smallest quantity first. Unlike <see cref="Breaks" />, it has those that
    ///     make the product no cheaper.
    /// </summary>
    public PriceStepDto[] AllBreaks { get; init; } = [];

    /// <summary>The product with a rep's lower price for one, and only the quantity breaks that beat that.</summary>
    public RepProductDto WithOverride(decimal price) => price < UnitPrice
        ? this with { UnitPrice = price, Breaks = [.. Breaks.Where(step => step.Price < price)] }
        : this;

    /// <summary>
    ///     The products that replace it, without those that the rep may not see. Empty while it is Active. One that is
    ///     not Active either has its own.
    /// </summary>
    public RepProductDto[] Replacements { get; init; } = [];

    /// <summary>The names of the products that replace it, without those that are Unavailable.</summary>
    internal string[] ReplacedBy =>
    [
        .. Replacements.Where(product => product.Availability != AvailabilityNames.Unavailable)
            .Select(product => product.Name)
    ];

    /// <summary>Finds a product that replaces this one, or that replaces one that does.</summary>
    internal RepProductDto? FindReplacement(Guid id) =>
        Array.Find(Replacements, product => product.Id == id) ??
        Replacements.Select(product => product.FindReplacement(id)).FirstOrDefault(product => product is not null);

    /// <summary>Why a product cannot be ordered, to follow <see cref="AvailabilityText" /> or other words.</summary>
    public string UnavailableReason =>
        IsComingBack ? char.ToLowerInvariant(BackInStock[0]) + BackInStock[1..]
        : IsRetired ? "retired"
        : RunOutRemaining <= 0m ? "none left to order, and no restock"
        : "no longer in an active Range";

    /// <summary><see cref="UnavailableReason" />, and what replaces the product.</summary>
    public string UnavailableExplanation => UnavailableReason + AvailabilityNames.ReplacedBySentence(ReplacedBy);

    /// <summary>What to say on its own about a product that cannot be ordered.</summary>
    public string UnavailableNotice => IsComingBack
        ? BackInStock + AvailabilityNames.ReplacedBySentence(ReplacedBy)
        : $"{AvailabilityText}: {UnavailableExplanation}";

    public string AvailabilityText => AvailabilityNames.Text(Availability);

    public bool IsDiscontinuing => Availability == AvailabilityNames.Discontinuing;

    public bool IsOrderable => !IsComingBack && Availability != AvailabilityNames.Unavailable;

    private bool IsComingBack => Availability == AvailabilityNames.TemporarilyUnavailable;

    private string BackInStock => AvailabilityNames.BackInStock(ExpectedBack);

    /// <summary>What the rep should tell the customer about a product that can be ordered, or null.</summary>
    public string? Notice => AvailabilityNames.Notice(Availability, RunOutRemaining, Measure.Unit, ReplacedBy);
}

public sealed record RepProductMatchesDto(RepProductDto[] Items, bool HasMore)
{
    /// <summary>
    ///     What matches in each Agreed Range of a branch, the oldest first. A product is listed once, so what is here is
    ///     not in Items. Empty when it was not asked for, or when the location has none.
    /// </summary>
    public AgreedProductsDto[] Agreed { get; init; } = [];
}

/// <summary>The first products that match a search in an Agreed Range, without those that an older one has.</summary>
public sealed record AgreedProductsDto(int RangeId, string Name, RepProductDto[] Items, bool HasMore);
public sealed record RepCategoryDto(int Id, string[] Path);
public sealed record RepRangeDto(int Id, string Name);

/// <param name="LastCount">Null when the last Stock Check did not have the product, or nobody counted it.</param>
/// <param name="LastUnit">What the last count is in.</param>
public sealed record SuggestedProductDto(
    Guid Id,
    string Sku,
    string Name,
    bool WasOnLastCheck,
    decimal? LastCount,
    string LastUnit,
    bool WasLow,
    bool IsOnRecentOrder)
{
    /// <summary>Why the product is on the list.</summary>
    public string SourceText => string.Join(", ", new[]
    {
        WasOnLastCheck ? $"Last Stock Check: {DescribeStock(LastCount, LastUnit, WasLow)}" : null,
        IsOnRecentOrder ? "Recent Order" : null
    }.OfType<string>());

    /// <summary>What a Stock Check says about a product.</summary>
    internal static string DescribeStock(decimal? count, string unit, bool isLow) => (count, isLow) switch
    {
        (null, false) => "Not checked",
        (null, true) => "Low, not counted",
        _ => $"{Units.Describe(count.Value, unit)}{(isLow ? ", Low" : null)}"
    };
}

/// <param name="LastCheckedAt">Null when the location has never had a Stock Check.</param>
public sealed record SuggestedStockDto(DateTimeOffset? LastCheckedAt, SuggestedProductDto[] Items);

/// <param name="Level">The count at or below which the location is low on the product.</param>
/// <param name="Unit">What the level is in.</param>
public sealed record LowStockLevelDto(Guid ProductId, decimal Level, string Unit);

/// <summary>Another call that a call is linked to.</summary>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
public sealed record LinkedCallDto(int Id, string Channel, DateTimeOffset At, string? RepName);

/// <param name="Original">The call that the follow-up adds to.</param>
/// <param name="NotChecked">What nobody has checked on that call or its follow-ups.</param>
public sealed record FollowUpStartDto(LinkedCallDto Original, SuggestedProductDto[] NotChecked);

/// <param name="Unit">What the count is in, as the rep saw it.</param>
public sealed record StockEntryDto(Guid ProductId, decimal? Count, bool IsLow, string Unit);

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

/// <summary>A lower price that a rep gave a customer for one line, and why.</summary>
public sealed record PriceOverrideDto(decimal Price, string Reason);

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
