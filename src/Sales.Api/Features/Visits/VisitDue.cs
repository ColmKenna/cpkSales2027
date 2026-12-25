using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

[JsonConverter(typeof(JsonStringEnumConverter<VisitDueState>))]
internal enum VisitDueState
{
    /// <summary>Nobody has visited yet. It is overdue when its last day has passed.</summary>
    Open = 1,

    /// <summary>A rep visited.</summary>
    Done,

    /// <summary>The location was closed for good before anyone visited.</summary>
    Cancelled,

    /// <summary>The rep said that nobody will make it any more. See <see cref="CycleEndStore" />.</summary>
    Missed
}

/// <summary>
///     A visit that a location should get in one of its Cycle Periods. <see cref="VisitDueStore" /> makes them from the
///     location's Visit Frequency and Cycle Start, some weeks ahead.
/// </summary>
internal sealed class VisitDue
{
    public int Id { get; init; }
    public required int LocationId { get; init; }

    /// <summary>The first day in Ireland of the Cycle Period. A location has one visit due for each.</summary>
    public required DateOnly StartsOn { get; init; }

    /// <summary>The last day on which the visit is on time. It can be extended past the end of the Cycle Period.</summary>
    public required DateOnly EndsOn { get; set; }

    /// <summary>
    ///     The last day of the Cycle Period, when a manager gave the visit a later deadline because the rep was off.
    ///     Null when <see cref="EndsOn" /> is that day.
    /// </summary>
    public DateOnly? ExtendedFrom { get; private set; }

    /// <summary>The last day of the Cycle Period, however late the visit may be.</summary>
    public DateOnly PeriodEndsOn => ExtendedFrom ?? EndsOn;

    public required VisitDueState State { get; set; }

    /// <summary>
    ///     The day in Ireland on which the rep plans to visit, which can be after <see cref="EndsOn" />. Null while they
    ///     have not chosen one.
    /// </summary>
    public DateOnly? ScheduledOn { get; set; }

    /// <summary>
    ///     How long the rep expects this visit to take, or null for the location's Visit Duration. It stays when the visit
    ///     gets another day.
    /// </summary>
    public int? Minutes { get; set; }

    /// <summary>The visit that completed it, or null when it is not done.</summary>
    public int? CallId { get; set; }

    /// <summary>The rep who last said, after its last day, whether it stays overdue or was missed.</summary>
    public string? SettledById { get; set; }

    public DateTimeOffset? SettledAtUtc { get; set; }

    /// <summary>
    ///     The deadline that had passed when the rep kept the visit overdue. It differs from <see cref="EndsOn" /> once
    ///     that moves, so that the rep is asked again. Null when they have not kept it.
    /// </summary>
    public DateOnly? KeptDueBy { get; set; }

    /// <summary>Why it was missed, or null when the rep gave no reason.</summary>
    public string? MissedReason { get; set; }

    /// <param name="extendedTo">A later deadline than the end of the period. An earlier one, or null, changes nothing.</param>
    public void SetDeadline(DateOnly periodEndsOn, DateOnly? extendedTo)
    {
        bool isExtended = extendedTo > periodEndsOn;
        EndsOn = isExtended ? extendedTo!.Value : periodEndsOn;
        ExtendedFrom = isExtended ? periodEndsOn : null;
    }

    /// <summary>
    ///     Whether the rep still has to choose a day. They have to choose another when the day passed without a visit.
    /// </summary>
    public bool NeedsDay(DateOnly today) =>
        State == VisitDueState.Open && (ScheduledOn is null || ScheduledOn < today);
}

/// <summary>A visit due as staff see it.</summary>
/// <param name="IsOverdue">Whether it is still open after its last day.</param>
internal sealed record VisitDueSummary(DateOnly StartsOn, DateOnly EndsOn, VisitDueState State, bool IsOverdue);

internal static class VisitDueQueries
{
    /// <summary>
    ///     The visits that a location was still waiting for on a day, overdue ones included.
    /// </summary>
    public static IQueryable<VisitDue> OpenVisitDues(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.VisitDues.Where(
            due => due.LocationId == locationId && due.State == VisitDueState.Open && due.StartsOn <= day);

    /// <summary>
    ///     The visits that a visit to a location on a day completes: those that were open, and one that was marked as
    ///     missed too early, because its last day had not passed.
    /// </summary>
    public static IQueryable<VisitDue> VisitDuesMadeOn(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.VisitDues.Where(due => due.LocationId == locationId && due.StartsOn <= day &&
            (due.State == VisitDueState.Open || (due.State == VisitDueState.Missed && due.EndsOn >= day)));
}
