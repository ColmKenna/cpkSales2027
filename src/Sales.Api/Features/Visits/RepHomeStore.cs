using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>An order, its state now, and how much of it has been sent.</summary>
internal sealed record RecordedOrder(
    int Id, LocationOrderState State, DespatchProgress Despatched = DespatchProgress.None);

/// <summary>
///     A call with the orders taken on it, or one order that was not taken on a call today, which has no
///     CallId or Channel. IsFollowUp says whether the call adds to an earlier one. At is in the reps' local time.
/// </summary>
internal sealed record RecordedActivity(
    DateTimeOffset At,
    int LocationId,
    string Location,
    string Customer,
    string Town,
    int? CallId,
    CallChannel? Channel,
    bool IsFollowUp,
    IReadOnlyList<RecordedOrder> Orders);

/// <summary>What a rep has recorded on a day, earliest first.</summary>
internal sealed record RepDay(DateOnly Date, IReadOnlyList<RecordedActivity> Activities);

/// <summary>A visit that the rep covers and has still to make.</summary>
/// <param name="ForRepName">The owner, who is off.</param>
/// <param name="ScheduledOn">The day that the rep chose, or null while they need one.</param>
/// <param name="CoverEndsOn">The last day on which the rep can work at the location.</param>
internal sealed record CoveredVisit(
    int LocationId,
    string Location,
    string Customer,
    string Town,
    string ForRepName,
    VisitDueSummary Due,
    DateOnly? ScheduledOn,
    DateOnly CoverEndsOn);

/// <summary>A visit that the rep has to finish at a location that went to somebody else.</summary>
/// <param name="OwnerName">Who owns the location now, or null when nobody does.</param>
/// <param name="ScheduledOn">The day that the rep chose, or null while they need one.</param>
internal sealed record LeftVisit(
    int LocationId,
    string Location,
    string Customer,
    string Town,
    string? OwnerName,
    VisitDueSummary Due,
    DateOnly? ScheduledOn);

/// <summary>Reads what a rep's Home page shows.</summary>
internal sealed class RepHomeStore(OrderingDbContext db, BusinessCalendar calendar)
{
    /// <summary>
    ///     Reads the calls and orders that the rep captured today. They count by who captured them, so they
    ///     stay in the rep's record when their location is assigned to someone else.
    /// </summary>
    public async Task<RepDay> ReadTodayAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        DateTimeOffset start = BusinessCalendar.StartOf(today);
        DateTimeOffset end = BusinessCalendar.StartOf(today.AddDays(1));

        var calls = await db.Calls.AsNoTracking()
            .Where(call => call.RepId == repId && call.CapturedAtUtc >= start && call.CapturedAtUtc < end)
            .Select(call => new
            {
                call.Id,
                call.CapturedAtUtc,
                call.Channel,
                IsFollowUp = call.FollowUpOfId != null,
                call.LocationId,
                Location = call.Location.Name,
                Customer = call.Location.Customer.Name,
                Town = call.Location.Town.Name
            })
            .ToListAsync(cancellationToken);
        var orders = await db.LocationOrders.AsNoTracking()
            .Where(order => order.RepId == repId && order.CapturedAtUtc >= start && order.CapturedAtUtc < end)
            .OrderBy(order => order.CapturedAtUtc)
            .ThenBy(order => order.Id)
            .Select(order => new
            {
                order.Id,
                order.CapturedAtUtc,
                order.CallId,
                order.State,
                order.Despatched,
                order.LocationId,
                Location = order.Location.Name,
                Customer = order.Location.Customer.Name,
                Town = order.Location.Town.Name
            })
            .ToListAsync(cancellationToken);

        HashSet<int> callIds = [.. calls.Select(call => call.Id)];
        ILookup<int?, RecordedOrder> ordersByCall = orders
            .ToLookup(order => order.CallId, order => new RecordedOrder(order.Id, order.State, order.Despatched));
        IEnumerable<RecordedActivity> onCalls = calls
            .OrderBy(call => call.Id)
            .Select(call => new RecordedActivity(
                BusinessCalendar.ToLocal(call.CapturedAtUtc),
                call.LocationId,
                call.Location,
                call.Customer,
                call.Town,
                call.Id,
                call.Channel,
                call.IsFollowUp,
                [.. ordersByCall[call.Id]]));
        IEnumerable<RecordedActivity> onTheirOwn = orders
            .Where(order => order.CallId is not { } callId || !callIds.Contains(callId))
            .Select(order => new RecordedActivity(
                BusinessCalendar.ToLocal(order.CapturedAtUtc),
                order.LocationId,
                order.Location,
                order.Customer,
                order.Town,
                null,
                null,
                false,
                [new RecordedOrder(order.Id, order.State, order.Despatched)]));

        return new RepDay(today, [.. onCalls.Concat(onTheirOwn).OrderBy(activity => activity.At)]);
    }

    /// <summary>Lists the visits that the rep covers for others and has still to make, first deadline first.</summary>
    public async Task<IReadOnlyList<CoveredVisit>> ReadCoveringAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        return await (
                from cover in db.CoversNow(today)
                where cover.RepId == repId && cover.IsOpen
                join due in db.VisitDues on cover.VisitDueId equals due.Id
                join location in db.Locations on cover.LocationId equals location.Id
                orderby due.EndsOn, location.Name, due.Id
                select new CoveredVisit(
                    location.Id,
                    location.Name,
                    location.Customer.Name,
                    location.Town.Name,
                    cover.AbsentRepName,
                    new VisitDueSummary(due.StartsOn, due.EndsOn, due.State, due.EndsOn < today, null, null),
                    due.ScheduledOn >= today ? due.ScheduledOn : null,
                    cover.EndsOn))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Lists the visits that were left with the rep and that they have still to make, first deadline first. One that
    ///     somebody covers for them is left out.
    /// </summary>
    public async Task<IReadOnlyList<LeftVisit>> ReadLeftAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        IQueryable<LocationOwner> owners = db.OwnersNow();
        return await (
                from due in db.VisitsOf(repId, today)
                where due.LeftWithId == repId && due.State == VisitDueState.Open
                join location in db.Locations on due.LocationId equals location.Id
                orderby due.EndsOn, location.Name, due.Id
                select new LeftVisit(
                    location.Id,
                    location.Name,
                    location.Customer.Name,
                    location.Town.Name,
                    db.Reps
                        .Where(rep => owners.Any(owner => owner.Location.Id == location.Id && owner.RepId == rep.Id))
                        .Select(rep => rep.Name)
                        .FirstOrDefault(),
                    new VisitDueSummary(due.StartsOn, due.EndsOn, due.State, due.EndsOn < today, null, null),
                    due.ScheduledOn >= today ? due.ScheduledOn : null))
            .ToListAsync(cancellationToken);
    }
}
