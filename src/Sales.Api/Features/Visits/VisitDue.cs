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
    Cancelled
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

    /// <summary>The last day on which the visit is on time.</summary>
    public required DateOnly EndsOn { get; set; }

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
    ///     The visits that a location was still waiting for on a day, overdue ones included. A visit on that day
    ///     completes them all.
    /// </summary>
    public static IQueryable<VisitDue> OpenVisitDues(this OrderingDbContext db, int locationId, DateOnly day) =>
        db.VisitDues.Where(
            due => due.LocationId == locationId && due.State == VisitDueState.Open && due.StartsOn <= day);
}
