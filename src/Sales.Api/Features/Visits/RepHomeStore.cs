using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>An order, its state now, and how much of it has been sent.</summary>
internal sealed record RecordedOrder(
    int Id, LocationOrderState State, DespatchProgress Despatched = DespatchProgress.None)
{
    /// <summary>The name of the Master Location that ordered it for this branch, or null when the location did.</summary>
    public string? OrderedBy { get; init; }

    /// <summary>
    ///     Whether the reader can change and submit it as a draft, although the location is not theirs, because they work
    ///     at the Master Location that ordered it. Only a location's page and its Master Location's say so.
    /// </summary>
    public bool CanDraftForChain { get; init; }
}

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

/// <summary>
///     A stop that the rep planned for today: a location, or a single one-off there. A location is one visit however many
///     visits due that is.
/// </summary>
/// <param name="Due">The one with the first deadline.</param>
/// <param name="CoverForRepName">Who has the visit and is off, when the rep covers it. Otherwise null.</param>
/// <param name="IsLeft">Whether the location is somebody else's now, and the visit was left with the rep to finish.</param>
/// <param name="MadeAt">When the visit was made, in the reps' local time, or null while it is still to be made.</param>
/// <param name="MadeBy">Who made it, or null when the rep did or nobody has.</param>
/// <param name="Activity">The rep's own call that completed it, with its orders. Otherwise null.</param>
/// <param name="Campaigns">The campaigns that the rep has still to visit for, first deadline first.</param>
internal sealed record TodaysVisit(
    int LocationId,
    string Location,
    string Customer,
    TownSummary Town,
    VisitDueSummary Due,
    string? CoverForRepName,
    bool IsLeft,
    DateTimeOffset? MadeAt,
    string? MadeBy,
    RecordedActivity? Activity,
    IReadOnlyList<CampaignSummary> Campaigns);

/// <param name="Visits">The visits that are scheduled for the day, in the rep's sequence.</param>
/// <param name="Activities">What else the rep has recorded on the day, earliest first.</param>
internal sealed record RepDay(
    DateOnly Date, IReadOnlyList<TodaysVisit> Visits, IReadOnlyList<RecordedActivity> Activities);

/// <summary>
///     A visit of the rep's that is overdue or due soon, or that a manager asked for: a location's recurring visits
///     together, one of a campaign or a single one-off.
/// </summary>
/// <param name="Due">The one with the first deadline. One Call completes all the recurring ones.</param>
/// <param name="ScheduledOn">The day that the rep chose, or null while they need one.</param>
internal sealed record UpcomingVisit(
    int LocationId,
    string Location,
    string Customer,
    string Town,
    VisitDueSummary Due,
    DateOnly? ScheduledOn);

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
    ///     Reads the visits that the rep planned for today, and the calls and orders that they captured today. Those count
    ///     by who captured them, so they stay in the rep's record when their location is assigned to someone else. A call
    ///     that completed one of the visits is listed with it, and not among the others.
    /// </summary>
    public async Task<RepDay> ReadTodayAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        IQueryable<VisitCover> covers = db.CoversNow(today).Where(cover => cover.RepId == repId);
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        var visits = await (
                from due in db.VisitsToday(repId, today)
                join location in db.Locations on due.LocationId equals location.Id
                orderby location.Name, location.Id, due.EndsOn
                select new
                {
                    due.LocationId,
                    Location = location.Name,
                    Customer = location.Customer.Name,
                    Town = new TownSummary(
                        location.TownId,
                        location.Town.Name,
                        location.Town.County.Name,
                        location.Town.County.Region.Name),
                    Due = new VisitDueSummary(
                        due.StartsOn,
                        due.EndsOn,
                        due.State,
                        due.State == VisitDueState.Open && due.EndsOn < today,
                        null,
                        due.State == VisitDueState.Open ? due.InheritedFrom!.Name : null,
                        null,
                        campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                        oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id)),
                    CoverForRepName = covers.Where(cover => cover.VisitDueId == due.Id)
                        .Select(cover => cover.AbsentRepName).FirstOrDefault(),
                    IsLeft = due.LeftWithId == repId,
                    due.ScheduledAtUtc,
                    due.SequenceNumber,
                    due.CallId,
                    Made = db.Calls.Where(call => call.Id == due.CallId)
                        .Select(call => new { call.CapturedAtUtc, call.RepId, RepName = call.Rep.Name }).FirstOrDefault()
                })
            .ToListAsync(cancellationToken);

        // Another call is needed while any of a stop's visits is open.
        var shown = VisitSequence.Arrange(
                visits.GroupBy(visit => new VisitStop(visit.LocationId, visit.Due.OneOff?.Id)),
                location => new VisitPlace(
                    location.Min(visit => visit.SequenceNumber),
                    location.First().Town.Id,
                    location.First().Town.Name,
                    location.Min(visit => visit.ScheduledAtUtc ?? DateTimeOffset.MinValue)))
            .ConvertAll(location =>
                location.FirstOrDefault(visit => visit.Due.State == VisitDueState.Open) ?? location.First());
        int?[] madeOn = [.. shown.Select(visit => visit.CallId).Where(callId => callId is not null)];

        ILookup<bool, RecordedActivity> activities = (await ReadActivitiesAsync(repId, today, madeOn, cancellationToken))
            .ToLookup(activity => activity.CallId is { } callId && madeOn.Contains(callId));
        return new RepDay(
            today,
            [
                .. shown.Select(visit => new TodaysVisit(
                    visit.LocationId,
                    visit.Location,
                    visit.Customer,
                    visit.Town,
                    visit.Due,
                    visit.CoverForRepName,
                    visit.IsLeft,
                    visit.Made is { } made ? BusinessCalendar.ToLocal(made.CapturedAtUtc) : null,
                    visit.Made?.RepId == repId ? null : visit.Made?.RepName,
                    activities[true].FirstOrDefault(activity => activity.CallId == visit.CallId),
                    [
                        .. visits.Where(other =>
                                other.LocationId == visit.LocationId && other.Due.OneOff?.Id == visit.Due.OneOff?.Id &&
                                other.Due.State == VisitDueState.Open)
                            .Select(other => other.Due.Campaign).OfType<CampaignSummary>()
                    ]))
            ],
            [.. activities[false].OrderBy(activity => activity.At)]);
    }

    /// <summary>
    ///     Reads what the rep captured on a day, and the calls that completed visits, whenever they were. An order that was
    ///     taken on one of the calls is listed with it, and any other by itself.
    /// </summary>
    /// <param name="madeOn">The calls that completed visits.</param>
    private async Task<IEnumerable<RecordedActivity>> ReadActivitiesAsync(
        string repId, DateOnly day, int?[] madeOn, CancellationToken cancellationToken)
    {
        DateTimeOffset start = BusinessCalendar.StartOf(day);
        DateTimeOffset end = BusinessCalendar.StartOf(day.AddDays(1));
        var calls = await db.Calls.AsNoTracking()
            .Where(call => call.RepId == repId &&
                ((call.CapturedAtUtc >= start && call.CapturedAtUtc < end) || madeOn.Contains(call.Id)))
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
            .Where(order => order.RepId == repId &&
                ((order.CapturedAtUtc >= start && order.CapturedAtUtc < end) || madeOn.Contains(order.CallId)))
            .OrderBy(order => order.CapturedAtUtc)
            .ThenBy(order => order.Id)
            .Select(order => new
            {
                order.Id,
                order.CapturedAtUtc,
                order.CallId,
                order.State,
                order.Despatched,
                OrderedBy = order.OrderedBy!.Name,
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
                [new RecordedOrder(order.Id, order.State, order.Despatched) { OrderedBy = order.OrderedBy }]));
        return onCalls.Concat(onTheirOwn);
    }

    /// <summary>
    ///     Lists the rep's visits that are overdue, or due soon and can be made already, first deadline first. Single
    ///     one-offs are listed as soon as a manager asks for them, however late their Due Window is. Those that they cover or that were left with them have lists of their own, and those that they make today are in
    ///     <see cref="ReadTodayAsync" />. Recurring visits at one location are one line, and each campaign and single
    ///     one-off has its own.
    /// </summary>
    public async Task<IReadOnlyList<UpcomingVisit>> ReadUpcomingAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today, last = today.AddDays(VisitPlanRules.DueSoonDays);
        IQueryable<VisitDue> visits = db.VisitsOf(repId, today);
        IQueryable<VisitCover> covers = db.CoversNow(today).Where(cover => cover.RepId == repId);
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        List<UpcomingVisit> upcoming = await (
                from due in visits
                where due.State == VisitDueState.Open &&
                    ((due.StartsOn <= today && due.EndsOn <= last) || (due.IsOneOff && due.CampaignId == null)) &&
                    due.LeftWithId == null && !covers.Any(cover => cover.VisitDueId == due.Id) &&
                    !visits.Any(planned => planned.LocationId == due.LocationId &&
                        (planned.Id == due.Id ||
                            (!due.IsOneOff && (!planned.IsOneOff || planned.CampaignId != null))) &&
                        planned.State == VisitDueState.Open && planned.ScheduledOn == today)
                join location in db.Locations on due.LocationId equals location.Id
                orderby due.EndsOn, location.Name, due.Id
                select new UpcomingVisit(
                    location.Id,
                    location.Name,
                    location.Customer.Name,
                    location.Town.Name,
                    new VisitDueSummary(
                        due.StartsOn, due.EndsOn, due.State, due.EndsOn < today, null, due.InheritedFrom!.Name, null,
                        campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                        oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id)),
                    due.ScheduledOn >= today ? due.ScheduledOn : null))
            .ToListAsync(cancellationToken);
        return
        [
            .. upcoming.GroupBy(visit => (visit.LocationId, CampaignId: visit.Due.Campaign?.Id, OneOffId: visit.Due.OneOff?.Id))
                .Select(visits => visits.First() with { ScheduledOn = visits.Min(visit => visit.ScheduledOn) })
        ];
    }

    /// <summary>
    ///     Lists the visits that the rep covers for others and has still to make, first deadline first. Those that are
    ///     planned for today are in <see cref="ReadTodayAsync" />.
    /// </summary>
    public async Task<IReadOnlyList<CoveredVisit>> ReadCoveringAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return await (
                from cover in db.CoversNow(today)
                where cover.RepId == repId && cover.IsOpen
                join due in db.VisitDues on cover.VisitDueId equals due.Id
                where due.ScheduledOn != today
                join location in db.Locations on cover.LocationId equals location.Id
                orderby due.EndsOn, location.Name, due.Id
                select new CoveredVisit(
                    location.Id,
                    location.Name,
                    location.Customer.Name,
                    location.Town.Name,
                    cover.AbsentRepName,
                    new VisitDueSummary(
                        due.StartsOn, due.EndsOn, due.State, due.EndsOn < today, null, null, null,
                        campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                        oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id)),
                    due.ScheduledOn >= today ? due.ScheduledOn : null,
                    cover.EndsOn))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Lists the visits that were left with the rep and that they have still to make, first deadline first. One that
    ///     somebody covers for them is left out, and one that is planned for today is in <see cref="ReadTodayAsync" />.
    /// </summary>
    public async Task<IReadOnlyList<LeftVisit>> ReadLeftAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        IQueryable<LocationOwner> owners = db.OwnersNow();
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        return await (
                from due in db.VisitsOf(repId, today)
                where due.LeftWithId == repId && due.State == VisitDueState.Open && due.ScheduledOn != today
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
                    new VisitDueSummary(
                        due.StartsOn, due.EndsOn, due.State, due.EndsOn < today, null, null, null,
                        campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                        oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id)),
                    due.ScheduledOn >= today ? due.ScheduledOn : null))
            .ToListAsync(cancellationToken);
    }
}
