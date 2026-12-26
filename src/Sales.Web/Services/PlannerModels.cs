using System.Globalization;

namespace Sales.Web.Services;

/// <summary>A visit due with the day that the rep chose for it, or null while they have not.</summary>
/// <param name="State">Open, Done, Missed or Cancelled.</param>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
/// <param name="NeedsDay">Whether the rep still has to choose a day, or another one because that day has passed.</param>
/// <param name="Minutes">How long the rep expects it to take, or null for the location's Visit Duration.</param>
/// <param name="IsLeft">Whether the location is somebody else's now, and the visit was left with the rep to finish.</param>
/// <param name="InheritedFrom">Who had it before the location changed hands, while it is open. Otherwise null.</param>
/// <param name="ScheduledAtUtc">When it got its day, or null when that is not known.</param>
/// <param name="SequenceNumber">Where the rep put it in the sequence of its day, or null.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
public sealed record PlannedVisitDto(
    DateOnly StartsOn,
    DateOnly EndsOn,
    string State,
    bool IsOverdue,
    DateOnly? ScheduledOn,
    bool NeedsDay,
    int? Minutes = null,
    bool IsLeft = false,
    string? InheritedFrom = null,
    DateTimeOffset? ScheduledAtUtc = null,
    int? SequenceNumber = null,
    CampaignDto? Campaign = null)
{
    public bool IsDone => State == "Done";
}

/// <summary>How much fits in each of the rep's days.</summary>
/// <param name="TravelMinutes">The Travel Allowance, which counts once for each visit.</param>
public sealed record WorkingDayDto(int Minutes, int TravelMinutes);

/// <summary>What a day's visits take together, with travel.</summary>
/// <param name="WorkingDayMinutes">How long the rep works.</param>
/// <param name="WithoutDuration">How many of the visits count for their travel only, as nobody has said how long they take.</param>
public sealed record DayLoad(int Minutes, int WorkingDayMinutes, int WithoutDuration)
{
    public bool IsOver => Minutes > WorkingDayMinutes;

    /// <summary>Such as "8h 20m of 8h · Over by 20m" or "5h 15m of 8h".</summary>
    public string Text => $"{Format(Minutes)} of {Format(WorkingDayMinutes)}" +
        (IsOver ? $" · Over by {Format(Minutes - WorkingDayMinutes)}" : "");

    /// <summary>Such as "8h 20m", "8h" or "20m".</summary>
    public static string Format(int minutes) =>
        minutes < 60 ? $"{minutes}m"
        : minutes % 60 == 0 ? $"{minutes / 60}h"
        : $"{minutes / 60}h {minutes % 60}m";
}

/// <summary>What became of a visit that the rep scheduled.</summary>
/// <param name="DueBy">The deadline that the rep must confirm to be late for, or null when the day was saved.</param>
/// <param name="TownId">The location's town, when the day was saved.</param>
/// <param name="Campaigns">Those that the rep would be late for.</param>
/// <param name="OneOff">The single one-off that the rep would be late for, or null.</param>
public sealed record ScheduledVisitDto(
    string Location, DateOnly? DueBy, int? TownId = null, CampaignDto[]? Campaigns = null, OneOffDto? OneOff = null);

/// <summary>Another visit in a town where the rep has just moved one.</summary>
/// <param name="MissedDeadline">The deadline that the new day is after, or null.</param>
/// <param name="Problem">Why it can't move to the new day, or null when it can.</param>
/// <param name="LateFor">The campaigns whose deadline the new day is after.</param>
public sealed record TownMoveVisit(
    PlannedLocationDto Location, DateOnly? MissedDeadline, string? Problem, IReadOnlyList<CampaignDto> LateFor)
{
    public bool CanMove => Problem is null;
}

/// <summary>The offer to move the other visits in a town to the day that one of them has just moved to.</summary>
/// <param name="From">The day that they are still on.</param>
/// <param name="Visits">At least one of them can move.</param>
public sealed record TownMove(TownDto Town, DateOnly From, DateOnly To, IReadOnlyList<TownMoveVisit> Visits);

/// <summary>A rep's part at a location where they cover visits for the owner, who is off.</summary>
/// <param name="EndsOn">The last day on which the rep can work there.</param>
public sealed record RepCoverDto(string ForRepName, DateOnly EndsOn)
{
    /// <summary>Such as "Covering for Colm".</summary>
    public string Text => Describe(ForRepName);

    /// <summary>Such as "Covering for Colm until Fri 16 Oct 2026".</summary>
    public string FullText => $"{Text} until {VisitDueDto.Format(EndsOn)}";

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

    public static string DescribeOwner(string? ownerName) =>
        ownerName is null ? "This Location has no rep now." : $"This Location is {ownerName}'s now.";
}

/// <summary>A visit of the rep's own that another rep makes, because the rep is off.</summary>
/// <param name="ScheduledOn">The day that they chose, or null while they have not.</param>
/// <param name="CoverEndsOn">The last day on which they can make it.</param>
public sealed record HandedOverVisitDto(
    int LocationId, string Location, string Town, string RepName, DateOnly? ScheduledOn, DateOnly CoverEndsOn)
{
    /// <summary>Such as "Aoife covers until Fri 16 Oct 2026 · Scheduled for Tuesday 13 October".</summary>
    public string Text => $"{RepName} covers until {VisitDueDto.Format(CoverEndsOn)} · " +
        (ScheduledOn is { } day ? $"Scheduled for {PlannerDto.Name(day)}" : "No day yet");
}

/// <summary>
///     A stop that the planner shows, with its visits, first deadline first: a location, or a single one-off there. A
///     location with one-offs comes several times.
/// </summary>
/// <param name="TownPosition">Where Head Office put the town on the map, or null.</param>
/// <param name="Position">The location's own position, or null while it has none.</param>
/// <param name="Closure">When it is closed for a while, now or later, or null.</param>
/// <param name="Minutes">What the manager expects for a single one-off, or the location's Visit Duration. Null when nobody has said.</param>
public sealed record PlannedLocationDto(
    LocationDto Location,
    string Customer,
    PositionDto? TownPosition,
    PositionDto? Position,
    ClosedDaysDto? Closure,
    int? Minutes,
    PlannedVisitDto[] Visits)
{
    /// <summary>Set when the rep covers the visits there for its owner. Null when it is their own.</summary>
    public RepCoverDto? Cover { get; init; }

    /// <summary>What a manager asked for, or null when these are the location's usual visits.</summary>
    public OneOffDto? OneOff { get; init; }

    public VisitStop Stop => new(Location.Id, OneOff?.Id);

    /// <summary>What tells the stops at one location apart, such as "Murphy's (one-off visit)".</summary>
    public string Name => Describe(Location.Name, Stop);

    internal static string Describe(string location, VisitStop stop) =>
        stop.OneOffId is null ? location : $"{location} (one-off visit)";

    /// <summary>How open visits came to the rep, or stayed with them, when the location changed hands. Usually nothing.</summary>
    public IEnumerable<string> HandoverTexts =>
    [
        .. Visits.Any(visit => visit is { IsLeft: true, State: "Open" })
            ? [RepHandoverDto.FinishVisit]
            : Array.Empty<string>(),
        .. Visits.Where(visit => !visit.IsLeft).Select(visit => visit.InheritedFrom).OfType<string>().Distinct()
            .Select(VisitDueDto.DescribeInherited)
    ];

    /// <summary>The campaigns that the rep has still to visit for, first deadline first.</summary>
    public IEnumerable<CampaignDto> Campaigns =>
        CampaignsOf(Visits);

    /// <summary>Those of them that the visit on a day is for.</summary>
    public IEnumerable<CampaignDto> CampaignsOn(DateOnly day) =>
        CampaignsOf(Visits.Where(visit => visit.ScheduledOn == day));

    private static IEnumerable<CampaignDto> CampaignsOf(IEnumerable<PlannedVisitDto> visits) =>
        visits.Where(visit => visit.State == "Open").Select(visit => visit.Campaign).OfType<CampaignDto>();

    /// <summary>The visits that need a day, first deadline first.</summary>
    public IEnumerable<PlannedVisitDto> Unscheduled => Visits.Where(visit => visit.NeedsDay);

    /// <summary>
    ///     The days of the week that it has a visit on, first day first, without those that passed in vain. One Call can
    ///     complete several visits.
    /// </summary>
    public IEnumerable<DateOnly> Days => Visits.Where(visit => !visit.NeedsDay)
        .Select(visit => visit.ScheduledOn).OfType<DateOnly>().Distinct().Order();

    /// <summary>The last day that passed without the visit that was scheduled on it, or null.</summary>
    public DateOnly? MissedDay => Unscheduled.Max(visit => visit.ScheduledOn);

    /// <summary>The day that a visit is moved from when the rep picks the location. Null when one needs a day.</summary>
    public DateOnly? DayToMove => Unscheduled.Any() ? null : Days.Where(CanMove).Cast<DateOnly?>().FirstOrDefault();

    /// <summary>Whether there is a visit that the rep can schedule or move.</summary>
    public bool CanSchedule => Unscheduled.Any() || DayToMove is not null;

    /// <summary>Whether a visit is still to be made on a day, so that the rep can choose another.</summary>
    public bool CanMove(DateOnly day) => Visits.Any(visit => visit.ScheduledOn == day && !visit.NeedsDay && visit.State == "Open");

    /// <summary>How long the rep expects the visit on a day to take, or null when it takes the usual time.</summary>
    public int? OwnMinutesOn(DateOnly day) => Longest(Visits.Where(visit => visit.ScheduledOn == day));

    /// <summary>How long the visit on a day takes, or null when nobody has said.</summary>
    public int? MinutesOn(DateOnly day) => OwnMinutesOn(day) ?? Minutes;

    /// <summary>How long the visit that needs a day takes, or null when nobody has said.</summary>
    public int? UnscheduledMinutes => Longest(Unscheduled) ?? Minutes;

    /// <summary>One Call can complete several visits, so together they take as long as the longest.</summary>
    private static int? Longest(IEnumerable<PlannedVisitDto> visits) => visits.Max(visit => visit.Minutes);

    /// <summary>Says why a visit can't be scheduled on a day, or null when it can.</summary>
    /// <param name="from">The day that it is moved from, or null when it needs a day.</param>
    /// <param name="isOff">Whether the rep is off for the whole day.</param>
    public string? FindProblem(DateOnly day, DateOnly today, DateOnly? from, bool isOff) =>
        Visits.Where(visit => from is null ? visit.NeedsDay : visit.ScheduledOn == from)
            .Select(visit => (DateOnly?)visit.StartsOn).Min() is { } startsOn
            ? VisitDayRules.FindProblem(day, today, startsOn, isOff, Closure?.StartsOn, Closure?.EndsOn, Cover?.EndsOn)
            : null;

    /// <summary>The first deadline that a visit misses when it moves to a day, or null when it is still in time.</summary>
    /// <param name="from">The day that it is moved from. One Call completes what needs a day as well.</param>
    public DateOnly? FindMissedDeadline(DateOnly day, DateOnly from) =>
        FindLate(day, from).Min(visit => (DateOnly?)visit.EndsOn);

    /// <summary>The visits whose deadline such a move misses.</summary>
    internal IEnumerable<PlannedVisitDto> FindLate(DateOnly day, DateOnly from) =>
        Visits.Where(visit => visit.State == "Open" && visit.StartsOn <= day && visit.EndsOn < day &&
            (visit.NeedsDay || visit.ScheduledOn == from));

    /// <summary>
    ///     The deadlines of the visits that need a day, such as "Overdue since Sun 1 Nov 2026 (3 visits)" and
    ///     "By Sun 29 Nov 2026". One Call completes all the overdue recurring ones, so they share a line. A campaign has its
    ///     own, such as "By Fri 30 Oct 2026 for Autumn range launch".
    /// </summary>
    public IEnumerable<string> DescribeDeadlines(DateOnly today)
    {
        PlannedVisitDto[] overdue = [.. Unscheduled.Where(visit => visit is { IsOverdue: true, Campaign: null })];
        if (overdue.Length > 0)
            yield return $"Overdue since {VisitDueDto.Format(overdue[0].EndsOn)}" +
                (overdue.Length > 1 ? $" ({overdue.Length} visits)" : "");
        foreach (PlannedVisitDto visit in Unscheduled.Except(overdue))
            yield return (visit.IsOverdue ? $"Overdue since {VisitDueDto.Format(visit.EndsOn)}"
                    : visit.StartsOn > today
                        ? $"From {VisitDueDto.Format(visit.StartsOn)} to {VisitDueDto.Format(visit.EndsOn)}"
                    : $"By {VisitDueDto.Format(visit.EndsOn)}") +
                (visit.Campaign is null ? "" : $" for {visit.Campaign.Name}");
    }

    /// <summary>What became of the visit on a day: "Visited", "Not visited", or null while it is still to come.</summary>
    public string? DescribeResult(DateOnly day, DateOnly today) =>
        Visits.Any(visit => visit.ScheduledOn == day && visit.IsDone) ? "Visited"
        : day < today ? "Not visited"
        : null;
}

/// <summary>A town with its locations that have a visit that needs a day, first deadline first.</summary>
public sealed record PlannerTown(TownDto Town, IReadOnlyList<PlannedLocationDto> Locations);

/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="WeekStartsOn">The Monday of the week.</param>
/// <param name="WorkingDay">How much fits in each of the rep's days.</param>
/// <param name="Locations">Those with a visit in the week, or one that needs a day, in list order.</param>
public sealed record PlannerDto(
    DateOnly Today, DateOnly WeekStartsOn, WorkingDayDto WorkingDay, PlannedLocationDto[] Locations)
{
    /// <summary>When the rep is off in the week or the next one. They don't overlap.</summary>
    public AbsentDaysDto[] Absences { get; init; } = [];

    /// <summary>The rep's own visits that others still have to make while the rep is off.</summary>
    public HandedOverVisitDto[] HandedOver { get; init; } = [];

    public IEnumerable<DateOnly> Days => Enumerable.Range(0, 7).Select(WeekStartsOn.AddDays);

    /// <summary>Such as "Mon 28 Dec 2026 to Sun 3 Jan 2027".</summary>
    public string WeekText => $"{VisitDueDto.Format(WeekStartsOn)} to {VisitDueDto.Format(WeekStartsOn.AddDays(6))}";

    public bool IsThisWeek => Today >= WeekStartsOn && Today < WeekStartsOn.AddDays(7);

    /// <summary>The towns with the most urgent deadline first.</summary>
    public IReadOnlyList<PlannerTown> UnscheduledTowns { get; } =
    [
        .. Locations.Where(location => location.Unscheduled.Any())
            .OrderBy(location => location.Unscheduled.First().EndsOn)
            .GroupBy(location => location.Location.Town.Id)
            .Select(town => new PlannerTown(town.First().Location.Town, [.. town]))
    ];

    /// <summary>
    ///     The days that a visit can move to: those of the week and of the next one that have not passed.
    /// </summary>
    public IEnumerable<DateOnly> DaysToMoveTo =>
        Enumerable.Range(0, 14).Select(WeekStartsOn.AddDays).Where(day => day >= Today);

    /// <summary>The locations with a visit on a day, in the rep's sequence. See <see cref="VisitSequence" />.</summary>
    public IEnumerable<PlannedLocationDto> On(DateOnly day) =>
        VisitSequence.Arrange(
            Locations.Where(location => location.Visits.Any(visit => visit.ScheduledOn == day)),
            location =>
            {
                PlannedVisitDto[] visits = [.. location.Visits.Where(visit => visit.ScheduledOn == day)];
                return new VisitPlace(
                    visits.Min(visit => visit.SequenceNumber),
                    location.Location.Town.Id,
                    location.Location.Town.Name,
                    visits.Min(visit => visit.ScheduledAtUtc ?? DateTimeOffset.MinValue));
            });

    /// <summary>
    ///     Offers to move the visits that a town still has on a day to another day. Null when none of them can move.
    /// </summary>
    public TownMove? OfferTownMove(int townId, DateOnly from, DateOnly to)
    {
        TownMoveVisit[] visits =
        [
            .. On(from).Where(location => location.Location.Town.Id == townId && location.CanMove(from))
                .Select(location => new TownMoveVisit(
                    location,
                    location.FindMissedDeadline(to, from),
                    location.FindProblem(to, Today, from, IsOff(to)),
                    [.. location.FindLate(to, from).Select(visit => visit.Campaign).OfType<CampaignDto>()]))
        ];
        return visits.Any(visit => visit.CanMove) ? new TownMove(visits[0].Location.Location.Town, from, to, visits) : null;
    }

    /// <summary>Whether the rep is off for the whole day, so that nothing can be scheduled on it.</summary>
    public bool IsOff(DateOnly day) => AbsenceOn(day) is { MinutesOff: null };

    /// <summary>For how much of the day the rep is off, or null when they work all of it or are off for all of it.</summary>
    public int? MinutesOff(DateOnly day) => AbsenceOn(day)?.MinutesOff;

    /// <summary>
    ///     How full a day is, visits already made included. Null when it has none, and when nothing can be planned on it
    ///     because it has passed or the rep is off. Part of a day off makes the Working Day shorter.
    /// </summary>
    public DayLoad? LoadOn(DateOnly day)
    {
        int?[] visits = day < Today || IsOff(day) ? [] : [.. On(day).Select(location => location.MinutesOn(day))];
        return visits.Length == 0
            ? null
            : new DayLoad(
                WorkingDayRules.AddUp(visits, WorkingDay.TravelMinutes),
                WorkingDayRules.Shorten(WorkingDay.Minutes, MinutesOff(day)),
                visits.Count(minutes => minutes is null));
    }

    private AbsentDaysDto? AbsenceOn(DateOnly day) =>
        Absences.FirstOrDefault(absence => absence.StartsOn <= day && absence.EndsOn >= day);

    /// <summary>The letters that stand for a day. Tuesday and Thursday, and the weekend, need two to differ.</summary>
    public static string Mark(DateOnly day) => day.DayOfWeek switch
    {
        DayOfWeek.Monday => "M",
        DayOfWeek.Tuesday => "Tu",
        DayOfWeek.Wednesday => "W",
        DayOfWeek.Thursday => "Th",
        DayOfWeek.Friday => "F",
        DayOfWeek.Saturday => "Sa",
        _ => "Su"
    };

    /// <summary>The style that gives a day its colour, such as "day-monday".</summary>
    public static string Style(DateOnly day) => $"day-{day.DayOfWeek.ToString().ToLowerInvariant()}";

    /// <summary>Such as "Tuesday 22 December".</summary>
    public static string Name(DateOnly day) => day.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
}

/// <summary>
///     Places positions on a plain map without streets, which nothing outside the application has to draw. The map is as
///     large as its positions need, and 4 wide to 3 high, as its style is.
/// </summary>
public sealed class PlannerMap
{
    private const double Ratio = 4.0 / 3;
    private const double KmPerDegree = 111.2;

    /// <summary>The least that the map shows, so that one shop is not blown up to fill it.</summary>
    private const double MinWidthKm = 2;

    /// <summary>Keeps the outermost pins away from the edge.</summary>
    private const double Margin = 1.25;

    private readonly double _kmPerDegreeEast;
    private readonly double _centreX;
    private readonly double _centreY;
    private readonly double _widthKm;

    /// <param name="positions">At least one.</param>
    public PlannerMap(IReadOnlyCollection<PositionDto> positions)
    {
        double latitude = (positions.Min(p => p.Latitude) + positions.Max(p => p.Latitude)) / 2;
        _kmPerDegreeEast = KmPerDegree * Math.Cos(latitude * Math.PI / 180);
        double west = positions.Min(p => p.Longitude) * _kmPerDegreeEast;
        double east = positions.Max(p => p.Longitude) * _kmPerDegreeEast;
        double height = (positions.Max(p => p.Latitude) - positions.Min(p => p.Latitude)) * KmPerDegree;
        _centreX = (west + east) / 2;
        _centreY = latitude * KmPerDegree;
        _widthKm = Math.Max(Math.Max(east - west, height * Ratio), MinWidthKm) * Margin;

        // The longest of 0.5, 1, 2, 5, 10 and so on that takes up to a quarter of the width.
        double unit = Math.Pow(10, Math.Floor(Math.Log10(_widthKm / 4)));
        ScaleKm = new[] { 5, 2, 1 }.Select(step => step * unit).First(km => km <= _widthKm / 4);
    }

    /// <summary>How long the scale bar is on the ground.</summary>
    public double ScaleKm { get; }

    public string ScaleText => ScaleKm < 1
        ? string.Create(CultureInfo.InvariantCulture, $"{ScaleKm * 1000:0} m")
        : string.Create(CultureInfo.InvariantCulture, $"{ScaleKm:0} km");

    public string ScaleStyle => $"width: {Percent(ScaleKm / _widthKm)}";

    /// <summary>Where a position goes, such as "left: 50.00%; top: 12.50%".</summary>
    public string Place(PositionDto position) =>
        $"left: {Percent(0.5 + (position.Longitude * _kmPerDegreeEast - _centreX) / _widthKm)}; " +
        $"top: {Percent(0.5 - (position.Latitude * KmPerDegree - _centreY) / (_widthKm / Ratio))}";

    private static string Percent(double share) =>
        string.Create(CultureInfo.InvariantCulture, $"{share * 100:F2}%");
}
