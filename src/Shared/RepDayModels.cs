using System.Globalization;

namespace Sales;

public sealed record TownDto(int Id, string Name, string County, string Region);

/// <param name="IsClosed">Whether it is closed for good, and not just for a while.</param>
public sealed record LocationDto(int Id, string Name, TownDto Town, bool IsClosed = false)
{
    /// <summary>Tells it from the customer's other locations, which often share its name.</summary>
    public string FullName => $"{Name}, {Town.Name}, {Town.County}{(IsClosed ? " (closed)" : "")}";
}

/// <summary>How much of an order the warehouse has sent, as the API names it.</summary>
internal static class DespatchProgressNames
{
    public const string Part = "Part";
    public const string All = "All";

    /// <summary>What an order's state is called on the page.</summary>
    public static string DescribeState(string state, string despatched) => despatched switch
    {
        Part => $"{state}, partly despatched",
        All => $"{state} (all despatched)",
        _ => state
    };

    /// <summary>What to add to an order in a list of one state, or null when nothing was sent.</summary>
    public static string? Describe(string despatched) => despatched switch
    {
        Part => "Partly despatched",
        All => "All despatched",
        _ => null
    };
}

/// <summary>A rep's part as a Specialist at a location.</summary>
/// <param name="Brands">The brands that the rep is there for. Those can be none.</param>
/// <param name="PrimaryRep">Who owns the location, or null when nobody does.</param>
/// <param name="IsPrimaryRep">Whether the rep owns it as well.</param>
public sealed record SpecialistRoleDto(RepBrandDto[] Brands, string? PrimaryRep, bool IsPrimaryRep)
{
    public string Text => Brands.Length == 0
        ? "You are a Specialist here"
        : $"You are a Specialist here for {string.Join(", ", Brands.Select(brand => brand.Name))}";

    /// <summary>Such as "Primary Rep: Aoife."</summary>
    public string OwnerText => IsPrimaryRep ? "You are also its Primary Rep." : $"Primary Rep: {PrimaryRep ?? "nobody yet"}.";
}

/// <summary>A rep's part at a location where they cover visits for the owner, who is off.</summary>
/// <param name="EndsOn">The last day on which the rep can work there.</param>
public sealed record RepCoverDto(string ForRepName, DateOnly EndsOn)
{
    /// <summary>Such as "Covering for Colm".</summary>
    public string Text => Describe(ForRepName);

    /// <summary>Such as "Covering for Colm until Fri 16 Oct 2026".</summary>
    public string FullText => $"{Text} until {VisitDueDto.Format(EndsOn)}";

    /// <summary>What that means for the rep.</summary>
    public const string Help = "Finish Draft Orders by then. The Location stays theirs.";

    public static string Describe(string forRepName) => $"Covering for {forRepName}";
}

/// <summary>A rep's part at a location that went to somebody else, where a visit was left with them to finish.</summary>
/// <param name="OwnerName">Who owns the location now, or null when nobody does.</param>
/// <param name="IsVisitOpen">Whether they have still to make the visit.</param>
public sealed record RepHandoverDto(string? OwnerName, bool IsVisitOpen)
{
    public const string FinishVisit = "Handover — finish visit";

    /// <summary>Such as "This Location is Aoife's now."</summary>
    public string OwnerText => DescribeOwner(OwnerName);

    /// <summary>What is left for the rep to do there.</summary>
    public string HelpText => IsVisitOpen ? "You can work here until you have made the visit." : "Finish Draft Orders today.";

    /// <summary>What to say first: what the rep has to do there, or that they did it.</summary>
    public string Text => IsVisitOpen ? FinishVisit : "You have made your last visit here";

    public static string DescribeOwner(string? ownerName) =>
        ownerName is null ? "This Location has no rep now." : $"This Location is {ownerName}'s now.";
}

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
    public VisitStopDto Stop => new(LocationId, Due.OneOff?.Id);

    /// <summary>What tells the stops at one location apart, such as "Murphy's (one-off visit)".</summary>
    public string Name => Stop.Describe(Location);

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
public sealed record TownStop<T>(TownDto Town, int FirstNumber, IReadOnlyList<T> Visits);

internal static class TownStops
{
    /// <summary>The towns as the rep drives through them. One that they come back to is there again.</summary>
    /// <param name="visits">The visits of a day, in the rep's sequence.</param>
    public static IEnumerable<TownStop<T>> Of<T>(T[] visits, Func<T, TownDto> townOf)
    {
        for (int first = 0, next; first < visits.Length; first = next)
        {
            TownDto town = townOf(visits[first]);
            next = first + 1;
            while (next < visits.Length && townOf(visits[next]).Id == town.Id)
                next++;
            yield return new TownStop<T>(town, first + 1, visits[first..next]);
        }
    }
}

/// <param name="Visits">The visits that are scheduled for the day, in the rep's sequence.</param>
/// <param name="Activities">What else the rep has recorded on the day, earliest first.</param>
public sealed record RepDayDto(DateOnly Date, TodaysVisitDto[] Visits, RecordedActivityDto[] Activities)
{
    public IEnumerable<TownStop<TodaysVisitDto>> Towns => TownStops.Of(Visits, visit => visit.Town);
}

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
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {VisitDueDto.Name(day)}" : "No day yet";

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
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {VisitDueDto.Name(day)}" : "No day yet";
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
    public string DayText => ScheduledOn is { } day ? $"Scheduled for {VisitDueDto.Name(day)}" : "No day yet";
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

/// <summary>A location's main contact.</summary>
/// <param name="IsActive">False when they need a replacement.</param>
public sealed record RepMainContactDto(string Name, bool IsActive)
{
    /// <summary>What a location shows while its main contact is inactive, to Head Office and to reps alike.</summary>
    public static string DescribeReplacementNeeded(string name) => $"{name} (inactive) — replacement needed";
}
