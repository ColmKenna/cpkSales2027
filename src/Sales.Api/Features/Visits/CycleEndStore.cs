using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>What a rep wants to happen to a visit that nobody made in time.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CycleEndDecision>))]
internal enum CycleEndDecision
{
    /// <summary>The visit stays overdue, and the rep still means to make it.</summary>
    KeepOverdue = 1,

    /// <summary>Nobody will make the visit any more.</summary>
    Missed
}

/// <summary>A visit that nobody made by its last day.</summary>
/// <param name="ScheduledOn">The day that the rep plans to make it on, or null when they have none.</param>
/// <param name="CoveringFor">The location's owner, when the rep covers the visit for them.</param>
/// <param name="IsLeft">Whether the location is somebody else's now, and the visit was left with the rep to finish.</param>
/// <param name="Decision">Null while the rep has not decided.</param>
/// <param name="Reason">Why it was missed, when the rep said so.</param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
internal sealed record EndedVisit(
    int Id,
    LocationSummary Location,
    string Customer,
    DateOnly EndsOn,
    DateOnly? ScheduledOn,
    string? CoveringFor,
    bool IsLeft,
    CycleEndDecision? Decision,
    string? Reason,
    CampaignSummary? Campaign,
    OneOffSummary? OneOff);

/// <summary>The rep's Cycle End Digest, first deadline first.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
/// <param name="Day">The Sunday that it is for.</param>
/// <param name="Waiting">The visits that the rep has not decided about, those of earlier digests included.</param>
/// <param name="Decided">
///     The visits that they keep overdue, and those that they marked as missed since the digest came out. They can still
///     decide otherwise about these.
/// </param>
internal sealed record CycleEndDigest(
    DateOnly Today, DateOnly Day, IReadOnlyList<EndedVisit> Waiting, IReadOnlyList<EndedVisit> Decided);

internal sealed record VisitSettlement(int VisitId, CycleEndDecision Decision, string? Reason = null)
{
    /// <summary>The same without spaces around the reason. Only a missed visit has one.</summary>
    public VisitSettlement Cleaned => this with
    {
        Reason = Decision == CycleEndDecision.Missed && !string.IsNullOrWhiteSpace(Reason) ? Reason.Trim() : null
    };
}

/// <param name="Count">How many visits have the decision now.</param>
/// <param name="Skipped">How many were left alone, because they were made, extended or given to another rep since.</param>
internal sealed record SettledVisits(int Count, int Skipped);

/// <summary>
///     Asks a rep each Sunday what should happen to the visits whose last day has come without a Call. A visit stays in
///     the digest, week after week, until the rep decides. Nothing else marks a visit as missed.
/// </summary>
internal sealed class CycleEndStore(OrderingDbContext db, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    public async Task<CycleEndDigest> ReadAsync(string repId, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        IQueryable<VisitDue> waiting = Waiting(repId, today), decided = Decided(repId, today);
        IQueryable<VisitCover> covers = db.CoversNow(today).Where(cover => cover.RepId == repId);
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        var visits = await (
                from due in db.VisitDues.AsNoTracking()
                let isWaiting = waiting.Any(visit => visit.Id == due.Id)
                where isWaiting || decided.Any(visit => visit.Id == due.Id)
                join location in db.Locations on due.LocationId equals location.Id
                orderby due.EndsOn, location.Name, due.Id
                select new EndedVisit(
                    due.Id,
                    new LocationSummary(
                        location.Id,
                        location.Name,
                        new TownSummary(
                            location.TownId,
                            location.Town.Name,
                            location.Town.County.Name,
                            location.Town.County.Region.Name),
                        false),
                    location.Customer.Name,
                    due.EndsOn,
                    due.State == VisitDueState.Open && due.ScheduledOn >= today ? due.ScheduledOn : null,
                    covers.Where(cover => cover.VisitDueId == due.Id).Select(cover => cover.AbsentRepName).FirstOrDefault(),
                    due.LeftWithId == repId,
                    isWaiting ? null
                    : due.State == VisitDueState.Missed ? CycleEndDecision.Missed
                    : CycleEndDecision.KeepOverdue,
                    due.MissedReason,
                    campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                    oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id)))
            .ToListAsync(cancellationToken);
        return new CycleEndDigest(
            today,
            CycleEndRules.DigestDay(today),
            visits.FindAll(visit => visit.Decision is null),
            visits.FindAll(visit => visit.Decision is not null));
    }

    /// <summary>Counts the visits that the rep has not decided about.</summary>
    public Task<int> CountWaitingAsync(string repId, CancellationToken cancellationToken = default) =>
        Waiting(repId, _calendar.Today).CountAsync(cancellationToken);

    /// <summary>
    ///     Saves what a rep decides about visits in their digest. Those that are not in it any more are skipped. Doing it
    ///     again is safe.
    /// </summary>
    /// <param name="settlements">At most one for each visit.</param>
    /// <param name="onlyWaiting">Whether to skip the visits that have a decision by now.</param>
    public Task<SettledVisits> SettleAsync(
        string repId,
        IReadOnlyCollection<VisitSettlement> settlements,
        bool onlyWaiting,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Dictionary<int, VisitSettlement> chosen = settlements.ToDictionary(settlement => settlement.VisitId);

            // Two queries, because the visits of a rep are not tracked.
            DateOnly today = _calendar.Today;
            HashSet<int> ids = [.. await Waiting(repId, today).Select(due => due.Id).ToListAsync(cancellation)];
            if (!onlyWaiting)
                ids.UnionWith(await Decided(repId, today).Select(due => due.Id).ToListAsync(cancellation));
            ids.IntersectWith(chosen.Keys);

            foreach (VisitDue due in await db.VisitDues.Where(due => ids.Contains(due.Id)).ToListAsync(cancellation))
                Settle(due, chosen[due.Id], repId, timeProvider.GetUtcNow(), today);

            await db.SaveChangesAsync(cancellation);
            return new SettledVisits(ids.Count, chosen.Count - ids.Count);
        }, cancellationToken);

    /// <summary>
    ///     Saves what a rep decided about a visit on a tablet, as of when they did. It changes nothing when the visit is not
    ///     in the digest of that day any more, or when the rep decided otherwise on the website after that.
    /// </summary>
    /// <returns>What was not so any more. Usually nothing.</returns>
    public Task<CaptureChange[]> SaveCapturedAsync(
        string repId,
        VisitSettlement settlement,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync<CaptureChange[]>(async cancellation =>
        {
            DateOnly capturedOn = BusinessCalendar.DayOf(capturedAt);
            bool isInDigest =
                await Waiting(repId, capturedOn).AnyAsync(due => due.Id == settlement.VisitId, cancellation) ||
                await Decided(repId, capturedOn).AnyAsync(due => due.Id == settlement.VisitId, cancellation);
            if (!isInDigest)
                return [CaptureChange.VisitSettled];

            VisitDue visit = await db.VisitDues.SingleAsync(due => due.Id == settlement.VisitId, cancellation);
            if (visit.SettledAtUtc > capturedAt)
                return (visit.State == VisitDueState.Missed) == (settlement.Decision == CycleEndDecision.Missed)
                    ? []
                    : [CaptureChange.VisitSettled];

            Settle(visit, settlement, repId, capturedAt, _calendar.Today);
            await db.SaveChangesAsync(cancellation);
            return [];
        }, cancellationToken);

    private static void Settle(
        VisitDue due, VisitSettlement settlement, string repId, DateTimeOffset at, DateOnly today)
    {
        (due.SettledById, due.SettledAtUtc) = (repId, at);
        if (settlement.Decision == CycleEndDecision.Missed)
        {
            (due.State, due.KeptDueBy, due.MissedReason) = (VisitDueState.Missed, null, settlement.Reason);

            // A day that has passed stays, as the planner shows that nobody visited on it.
            if (due.ScheduledOn >= today)
                (due.ScheduledOn, due.Minutes) = (null, null);
        }
        else
        {
            (due.State, due.KeptDueBy, due.MissedReason) = (VisitDueState.Open, due.EndsOn, null);
        }
    }

    /// <summary>
    ///     The open visits of a rep that they have to decide about. They have to decide again when the visit was kept
    ///     before it got a later deadline, or when another rep kept it.
    /// </summary>
    /// <param name="on">The day on which the rep looks at the digest.</param>
    private IQueryable<VisitDue> Waiting(string repId, DateOnly on)
    {
        DateOnly digestDay = CycleEndRules.DigestDay(on);
        return db.VisitsOf(repId, _calendar.Today).Where(due =>
            due.State == VisitDueState.Open && due.EndsOn <= digestDay &&
            (due.KeptDueBy == null || due.KeptDueBy != due.EndsOn || due.SettledById != repId));
    }

    /// <summary>
    ///     The visits that a rep decided about and can still decide otherwise about. A visit that was missed is final once
    ///     the next digest is out, the location is closed for good or somebody made it after all, which for a recurring one
    ///     is any visit but one for a one-off.
    /// </summary>
    /// <param name="on">The day on which the rep looks at the digest.</param>
    private IQueryable<VisitDue> Decided(string repId, DateOnly on)
    {
        DateOnly digestDay = CycleEndRules.DigestDay(on);
        DateTimeOffset digestStart = BusinessCalendar.StartOf(digestDay);
        return db.VisitsOf(repId, _calendar.Today).Where(due =>
            due.SettledById == repId && due.EndsOn <= digestDay &&
            ((due.State == VisitDueState.Open && due.KeptDueBy == due.EndsOn) ||
                (due.State == VisitDueState.Missed && due.SettledAtUtc >= digestStart &&
                    !db.PermanentClosures.Any(c => c.LocationId == due.LocationId && c.ReopenedAtUtc == null) &&
                    (due.IsOneOff || !db.Calls.Any(call =>
                        call.LocationId == due.LocationId && call.Channel == CallChannel.InPerson &&
                        call.OneOffVisitId == null && call.CapturedAtUtc >= due.SettledAtUtc)))));
    }
}
