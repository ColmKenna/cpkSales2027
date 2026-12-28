using System.Globalization;

namespace Sales;

/// <summary>How a Schedule Conflict was settled.</summary>
/// <param name="At">In the reps' local time.</param>
/// <param name="How">
///     DayChosen, DayRemoved, GivenAway, WindowMoved, Made, Missed, Cancelled, DayFree, MovedAgain, VisitPlanned or DayPassed.
/// </param>
/// <param name="Day">The day that the visit got, when it got one.</param>
/// <param name="RepName">Who chose that day, or who has the visit now. Null when nobody does or it doesn't matter.</param>
public sealed record ScheduleConflictEndDto(DateTimeOffset At, string How, DateOnly? Day, string? RepName)
{
    public string Text => How switch
    {
        "DayChosen" => $"{RepName ?? "The rep"} put the visit on {VisitDueDto.Format(Day!.Value)}.",
        "DayRemoved" => "The visit was taken off its day.",
        "GivenAway" => RepName is null ? "The visit has no rep now." : $"The visit went to {RepName}.",
        "WindowMoved" => "The visit's dates changed again.",
        "Made" => "The visit was made.",
        "Missed" => "The visit was marked as missed.",
        "Cancelled" => "The visit was cancelled.",
        "DayFree" => "The day that the rep chose is free again.",
        "MovedAgain" => "The rep moved the visit again without a connection.",
        "VisitPlanned" => "Another visit was planned or made there.",
        _ => "The day that the rep chose has passed."
    };
}

/// <summary>
///     A move that a rep made on the tablet without a connection, and that a change at the office overtook. The office's
///     version counts until either side changes the visit again, which settles it.
/// </summary>
/// <param name="RepName">Who moved the visit.</param>
/// <param name="MovedAt">When they did, in the reps' local time.</param>
/// <param name="From">The day that the visit was on, or null when it had none.</param>
/// <param name="Day">The day that the rep chose.</param>
/// <param name="Reason">Covered, Reassigned, Cancelled, WindowMoved, DayOff or Closed.</param>
/// <param name="MakerName">Who makes the visit instead when it was given to somebody, or null when nobody does.</param>
/// <param name="StartsOn">The visit's first day as the office has it, or null when there is no such visit any more.</param>
/// <param name="ScheduledOn">The day that counts meanwhile, or null while the visit has none.</param>
/// <param name="End">Null while it is open.</param>
public sealed record ScheduleConflictDto(
    int Id,
    int LocationId,
    string Location,
    string Town,
    string County,
    string RepName,
    DateTimeOffset MovedAt,
    DateOnly? From,
    DateOnly Day,
    string Reason,
    string? MakerName,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    DateOnly? ScheduledOn,
    CampaignDto? Campaign,
    OneOffDto? OneOff,
    ScheduleConflictEndDto? End)
{
    /// <summary>What tells the stops at one location apart, such as "Murphy's (one-off visit)".</summary>
    public string Name => new VisitStopDto(LocationId, OneOff?.Id).Describe(Location);

    /// <summary>Such as "from Tue 6 Oct 2026 to Thu 8 Oct 2026".</summary>
    public string MoveText => (From is { } from ? $"from {VisitDueDto.Format(from)} " : "") + $"to {VisitDueDto.Format(Day)}";

    /// <summary>When the rep moved it, such as "28 Dec 2026, 10:05".</summary>
    public string MovedAtText => MovedAt.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>What the office changed, such as "Aoife covers this visit."</summary>
    public string ReasonText => Reason switch
    {
        "Covered" => $"{MakerName ?? "Another rep"} covers this visit.",
        "Reassigned" => MakerName is null ? "The visit has no rep now." : $"The visit is {MakerName}'s now.",
        "WindowMoved" => StartsOn is { } starts && EndsOn is { } ends
            ? $"The visit is now due from {VisitDueDto.Format(starts)} to {VisitDueDto.Format(ends)}."
            : "The Location's visit plan changed, and no visit is due on that day.",
        _ => Describe(Reason)
    };

    /// <summary>What counts until somebody changes the visit again. Null for a visit that nobody makes any more.</summary>
    public string? MeanwhileText => Reason == "Cancelled" || StartsOn is null ? null
        : ScheduledOn is { } day ? $"Meanwhile it is on {VisitDueDto.Format(day)}."
        : "Meanwhile it has no day.";

    /// <summary>What the office changed, for a reader who only knows the reason.</summary>
    public static string Describe(string reason) => reason switch
    {
        "Covered" => "A manager gave this visit to another rep to cover.",
        "Reassigned" => "The visit went to another rep.",
        "Cancelled" => "The visit was cancelled.",
        "WindowMoved" => "The visit's dates changed, and the day no longer fits them.",
        "DayOff" => "The rep is off on that day.",
        _ => "The Location is temporarily closed on that day."
    };
}

/// <summary>What the manager's page about Schedule Conflicts has.</summary>
/// <param name="HasArea">Whether the manager chose an area, so that it can be limited to that.</param>
/// <param name="Open">First day first.</param>
/// <param name="Resolved">One page of those that were settled, latest first.</param>
public sealed record ScheduleConflictListDto(
    bool HasArea, ScheduleConflictDto[] Open, ScheduleConflictDto[] Resolved, bool HasMoreResolved);
