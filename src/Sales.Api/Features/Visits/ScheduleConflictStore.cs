using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <param name="At">In the reps' local time.</param>
/// <param name="Day">The day that the visit got, when it got one.</param>
/// <param name="RepName">Who chose that day, or who has the visit now.</param>
internal sealed record ScheduleConflictEnding(DateTimeOffset At, ScheduleConflictEnd How, DateOnly? Day, string? RepName);

/// <param name="RepName">Who moved the visit.</param>
/// <param name="MovedAt">In the reps' local time.</param>
/// <param name="MakerName">Who makes the visit as the office has it, or null when nobody does.</param>
/// <param name="StartsOn">Null when there was no such visit any more.</param>
/// <param name="End">Null while it is open.</param>
internal sealed record ScheduleConflictSummary(
    int Id,
    int LocationId,
    string Location,
    string Town,
    string County,
    string RepName,
    DateTimeOffset MovedAt,
    DateOnly? From,
    DateOnly Day,
    ScheduleConflictReason Reason,
    string? MakerName,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    DateOnly? ScheduledOn,
    CampaignSummary? Campaign,
    OneOffSummary? OneOff,
    ScheduleConflictEnding? End);

/// <param name="HasArea">Whether the manager chose an area.</param>
/// <param name="Open">The earliest day that a rep chose first.</param>
/// <param name="Resolved">One page, latest first.</param>
internal sealed record ScheduleConflicts(
    bool HasArea,
    IReadOnlyList<ScheduleConflictSummary> Open,
    IReadOnlyList<ScheduleConflictSummary> Resolved,
    bool HasMoreResolved);

/// <summary>Reads the Schedule Conflicts, and finds out which of them are settled.</summary>
internal sealed class ScheduleConflictStore(OrderingDbContext db, ManagedAreaStore areas, TimeProvider timeProvider)
{
    /// <summary>How many settled ones a page has.</summary>
    public const int PageSize = 50;

    /// <summary>Lists them for a manager: those at locations in their area, or everywhere.</summary>
    /// <param name="page">Which page of the settled ones, from 1.</param>
    public async Task<ScheduleConflicts> ListAsync(
        string managerId, bool everywhere, int page, CancellationToken cancellationToken = default)
    {
        bool hasArea = await db.ManagedAreas.AnyAsync(area => area.ManagerId == managerId, cancellationToken);
        IQueryable<ScheduleConflict> conflicts = db.ScheduleConflicts.AsNoTracking();
        if (hasArea && !everywhere)
        {
            IQueryable<Location> own = areas.In(managerId, db.Locations);
            conflicts = conflicts.Where(conflict => own.Any(l => l.Id == conflict.Move.LocationId));
        }

        await SettleInScopeAsync(conflicts, cancellationToken);
        IReadOnlyList<ScheduleConflictSummary> resolved = await DescribeAsync(
            conflicts.Where(conflict => conflict.EndedAtUtc != null)
                .OrderByDescending(conflict => conflict.EndedAtUtc)
                .ThenByDescending(conflict => conflict.Id)
                .Skip((page - 1) * PageSize)
                .Take(PageSize + 1),
            cancellationToken);
        return new ScheduleConflicts(
            hasArea,
            await DescribeAsync(InOrder(conflicts), cancellationToken),
            [.. resolved.Take(PageSize)],
            resolved.Count > PageSize);
    }

    /// <summary>Lists the open ones about a rep's own moves, the earliest day first.</summary>
    public async Task<IReadOnlyList<ScheduleConflictSummary>> ListOpenAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<ScheduleConflict> conflicts = db.ScheduleConflicts.AsNoTracking()
            .Where(conflict => conflict.Move.RepId == repId);
        await SettleInScopeAsync(conflicts, cancellationToken);
        return await DescribeAsync(InOrder(conflicts), cancellationToken);
    }

    /// <summary>
    ///     The background poll checks every open conflict, including those nobody has listed.
    /// </summary>
    public Task SettleAsync(CancellationToken cancellationToken = default) =>
        SettleInScopeAsync(db.ScheduleConflicts.AsNoTracking(), cancellationToken);

    private async Task SettleInScopeAsync(IQueryable<ScheduleConflict> conflicts, CancellationToken cancellationToken)
    {
        DateOnly today = BusinessCalendar.DayOf(timeProvider.GetUtcNow());
        var open = await conflicts
            .Where(conflict => conflict.EndedAtUtc == null)
            .Select(conflict => new
            {
                conflict.Id,
                conflict.Reason,
                conflict.State,
                conflict.StartsOn,
                conflict.EndsOn,
                conflict.ScheduledOn,
                conflict.MakerId,
                Day = conflict.Move.Day!.Value,
                Now = conflict.Visit == null
                    ? null
                    : new
                    {
                        conflict.Visit.Id,
                        conflict.Visit.State,
                        conflict.Visit.StartsOn,
                        conflict.Visit.EndsOn,
                        conflict.Visit.ScheduledOn
                    },
                IsOff = conflict.Reason == ScheduleConflictReason.DayOff &&
                    db.PlannedAbsences.Any(absence => absence.RepId == conflict.Move.RepId &&
                        absence.MinutesOff == null && absence.StartsOn <= conflict.Move.Day &&
                        absence.EndsOn >= conflict.Move.Day),
                IsClosed = conflict.Reason == ScheduleConflictReason.Closed &&
                    db.TemporaryClosures.Any(closure => closure.LocationId == conflict.Move.LocationId &&
                        closure.StartsOn <= conflict.Move.Day && closure.EndsOn >= conflict.Move.Day),

                // Of a visit that is gone, nothing changes any more, so what is planned there instead counts.
                IsPlanned = conflict.State != VisitDueState.Open &&
                    (db.VisitDues.Any(due => due.LocationId == conflict.Move.LocationId &&
                        due.ScheduledOn != null && due.ScheduledAtUtc > conflict.RaisedAtUtc) ||
                    db.VisitRequests.Any(request => request.Visit.LocationId == conflict.Move.LocationId &&
                        request.CreatedAtUtc > conflict.RaisedAtUtc) ||
                    db.Calls.Any(call => call.LocationId == conflict.Move.LocationId &&
                        call.Channel == CallChannel.InPerson && call.CapturedAtUtc > conflict.RaisedAtUtc))
            })
            .ToListAsync(cancellationToken);
        if (open.Count == 0)
            return;

        int[] visitIds = [.. open.Where(conflict =>
                conflict.State == VisitDueState.Open && conflict.Now is { State: VisitDueState.Open })
            .Select(conflict => conflict.Now!.Id).Distinct()];
        IReadOnlyDictionary<int, string?> makers = visitIds.Length == 0
            ? new Dictionary<int, string?>()
            : await db.ReadMakersAsync(visitIds, today, cancellationToken);
        Dictionary<(ScheduleConflictEnd How, DateOnly? Day, string? MakerId), List<int>> endings = [];
        foreach (var conflict in open)
        {
            string? maker = conflict.Now is { } visit ? makers.GetValueOrDefault(visit.Id) : null;
            (ScheduleConflictEnd How, DateOnly? Day, string? MakerId)? end =
                conflict is not { State: VisitDueState.Open, Now: { } now }
                    ? conflict.State == VisitDueState.Open ? (ScheduleConflictEnd.WindowMoved, null, null)
                    : conflict.IsPlanned ? (ScheduleConflictEnd.VisitPlanned, null, null)
                    : conflict.Day < today ? (ScheduleConflictEnd.DayPassed, null, null)
                    : null
                : now.State != VisitDueState.Open
                    ? (now.State switch
                    {
                        VisitDueState.Done => ScheduleConflictEnd.Made,
                        VisitDueState.Missed => ScheduleConflictEnd.Missed,
                        _ => ScheduleConflictEnd.Cancelled
                    }, null, null)
                : now.ScheduledOn is { } day && day != conflict.ScheduledOn ? (ScheduleConflictEnd.DayChosen, day, maker)
                : maker != conflict.MakerId ? (ScheduleConflictEnd.GivenAway, null, maker)
                : (now.StartsOn, now.EndsOn) != (conflict.StartsOn, conflict.EndsOn)
                    ? (ScheduleConflictEnd.WindowMoved, null, null)
                : now.ScheduledOn != conflict.ScheduledOn ? (ScheduleConflictEnd.DayRemoved, null, null)
                : (conflict.Reason == ScheduleConflictReason.DayOff && !conflict.IsOff) ||
                (conflict.Reason == ScheduleConflictReason.Closed && !conflict.IsClosed)
                    ? (ScheduleConflictEnd.DayFree, null, null)
                : null;
            if (end is not { } outcome)
                continue;
            if (!endings.TryGetValue(outcome, out List<int>? ids))
                endings[outcome] = ids = [];
            ids.Add(conflict.Id);
        }

        foreach (var (outcome, ids) in endings)
            await EndAsync([.. ids], outcome.How, outcome.Day, outcome.MakerId, cancellationToken);
    }

    /// <summary>Settles the open conflicts about visits because the rep has just moved those again.</summary>
    public async Task EndEarlierAsync(int[] visitIds, CancellationToken cancellationToken)
    {
        int[] ids = await db.ScheduleConflicts
            .Where(conflict => conflict.EndedAtUtc == null && conflict.VisitDueId != null &&
                visitIds.Contains(conflict.VisitDueId.Value))
            .Select(conflict => conflict.Id)
            .ToArrayAsync(cancellationToken);
        await EndAsync(ids, ScheduleConflictEnd.MovedAgain, null, null, cancellationToken);
    }

    private Task<int> EndAsync(
        int[] ids, ScheduleConflictEnd how, DateOnly? day, string? makerId, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        return ids.Length == 0
            ? Task.FromResult(0)
            : db.ScheduleConflicts.Where(conflict => ids.Contains(conflict.Id) && conflict.EndedAtUtc == null)
                .ExecuteUpdateAsync(
                    conflict => conflict.SetProperty(c => c.End, how)
                        .SetProperty(c => c.EndedAtUtc, now)
                        .SetProperty(c => c.EndedDay, day)
                        .SetProperty(c => c.EndedMakerId, makerId),
                    cancellationToken);
    }

    private static IQueryable<ScheduleConflict> InOrder(IQueryable<ScheduleConflict> conflicts) =>
        conflicts.Where(conflict => conflict.EndedAtUtc == null)
            .OrderBy(conflict => conflict.Move.Day)
            .ThenBy(conflict => conflict.Id);

    private async Task<IReadOnlyList<ScheduleConflictSummary>> DescribeAsync(
        IQueryable<ScheduleConflict> conflicts, CancellationToken cancellationToken)
    {
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        var rows = await conflicts
            .Select(conflict => new
            {
                conflict.Id,
                conflict.Move.LocationId,
                Location = conflict.Move.Location.Name,
                Town = conflict.Move.Location.Town.Name,
                County = conflict.Move.Location.Town.County.Name,
                RepName = conflict.Move.Rep.Name,
                conflict.Move.CapturedAtUtc,
                conflict.Move.From,
                Day = conflict.Move.Day!.Value,
                conflict.Reason,
                MakerName = conflict.Maker!.Name,
                conflict.StartsOn,
                conflict.EndsOn,
                conflict.ScheduledOn,
                Campaign = campaigns.FirstOrDefault(campaign => campaign.Id == conflict.Visit!.CampaignId),
                OneOff = oneOffs.FirstOrDefault(oneOff => oneOff.Id == conflict.VisitDueId),
                conflict.End,
                conflict.EndedAtUtc,
                conflict.EndedDay,
                EndedMakerName = conflict.EndedMaker!.Name
            })
            .ToListAsync(cancellationToken);
        return rows.ConvertAll(row => new ScheduleConflictSummary(
            row.Id,
            row.LocationId,
            row.Location,
            row.Town,
            row.County,
            row.RepName,
            BusinessCalendar.ToLocal(row.CapturedAtUtc),
            row.From,
            row.Day,
            row.Reason,
            row.MakerName,
            row.StartsOn,
            row.EndsOn,
            row.ScheduledOn,
            row.Campaign,
            row.OneOff,
            row is { End: { } end, EndedAtUtc: { } endedAt }
                ? new ScheduleConflictEnding(BusinessCalendar.ToLocal(endedAt), end, row.EndedDay, row.EndedMakerName)
                : null));
    }
}

internal static class VisitMakers
{
    /// <summary>
    ///     Reads who has to make each of some visits, or null for those that nobody has to. It agrees with
    ///     <see cref="VisitCovers.VisitsOf" />.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, string?>> ReadMakersAsync(
        this OrderingDbContext db, int[] visitIds, DateOnly today, CancellationToken cancellationToken)
    {
        IQueryable<VisitCover> covers = db.CoversThatCount(today);
        IQueryable<LocationOwner> owners = db.OwnersNow();
        return await db.VisitDues.AsNoTracking()
            .Where(due => visitIds.Contains(due.Id))
            .Select(due => new
            {
                due.Id,
                CoveredBy = covers.Where(cover => cover.VisitDueId == due.Id).Select(cover => cover.RepId)
                    .FirstOrDefault(),
                HeldBy = due.LeftWithId ?? due.RoutedToId,
                OwnerId = owners.Where(owner => owner.Location.Id == due.LocationId).Select(owner => owner.RepId)
                    .FirstOrDefault()
            })
            .ToDictionaryAsync(due => due.Id, due => due.CoveredBy ?? due.HeldBy ?? due.OwnerId, cancellationToken);
    }
}
