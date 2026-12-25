using System.Globalization;

namespace Sales.Web.Services;

/// <summary>A visit due with the day that the rep chose for it, or null while they have not.</summary>
/// <param name="State">Open, Done or Cancelled.</param>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
/// <param name="NeedsDay">Whether the rep still has to choose a day, or another one because that day has passed.</param>
public sealed record PlannedVisitDto(
    DateOnly StartsOn, DateOnly EndsOn, string State, bool IsOverdue, DateOnly? ScheduledOn, bool NeedsDay)
{
    public bool IsDone => State == "Done";
}

/// <summary>What became of a visit that the rep scheduled.</summary>
/// <param name="DueBy">The deadline that the rep must confirm to be late for, or null when the day was saved.</param>
public sealed record ScheduledVisitDto(string Location, DateOnly? DueBy);

/// <summary>A location that the planner shows, with its visits, first deadline first.</summary>
/// <param name="TownPosition">Where Head Office put the town on the map, or null.</param>
/// <param name="Position">The location's own position, or null while it has none.</param>
/// <param name="Closure">When it is closed for a while, now or later, or null.</param>
public sealed record PlannedLocationDto(
    LocationDto Location,
    string Customer,
    PositionDto? TownPosition,
    PositionDto? Position,
    ClosedDaysDto? Closure,
    PlannedVisitDto[] Visits)
{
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
    public bool CanMove(DateOnly day) => Visits.Any(visit => visit.ScheduledOn == day && !visit.NeedsDay && !visit.IsDone);

    /// <summary>Says why a visit can't be scheduled on a day, or null when it can.</summary>
    /// <param name="from">The day that it is moved from, or null when it needs a day.</param>
    public string? FindProblem(DateOnly day, DateOnly today, DateOnly? from) =>
        Visits.Where(visit => from is null ? visit.NeedsDay : visit.ScheduledOn == from)
            .Select(visit => (DateOnly?)visit.StartsOn).Min() is { } startsOn
            ? VisitDayRules.FindProblem(day, today, startsOn, Closure?.StartsOn, Closure?.EndsOn)
            : null;

    /// <summary>
    ///     The deadlines of the visits that need a day, such as "Overdue since Sun 1 Nov 2026 (3 visits)" and
    ///     "By Sun 29 Nov 2026". One Call completes all the overdue ones, so they share a line.
    /// </summary>
    public IEnumerable<string> DescribeDeadlines(DateOnly today)
    {
        PlannedVisitDto[] overdue = [.. Unscheduled.Where(visit => visit.IsOverdue)];
        if (overdue.Length > 0)
            yield return $"Overdue since {VisitDueDto.Format(overdue[0].EndsOn)}" +
                (overdue.Length > 1 ? $" ({overdue.Length} visits)" : "");
        foreach (PlannedVisitDto visit in Unscheduled.Where(visit => !visit.IsOverdue))
            yield return visit.StartsOn > today
                ? $"From {VisitDueDto.Format(visit.StartsOn)} to {VisitDueDto.Format(visit.EndsOn)}"
                : $"By {VisitDueDto.Format(visit.EndsOn)}";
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
/// <param name="Locations">Those with a visit in the week, or one that needs a day, in list order.</param>
public sealed record PlannerDto(DateOnly Today, DateOnly WeekStartsOn, PlannedLocationDto[] Locations)
{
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

    public IEnumerable<PlannedLocationDto> On(DateOnly day) =>
        Locations.Where(location => location.Visits.Any(visit => visit.ScheduledOn == day));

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
