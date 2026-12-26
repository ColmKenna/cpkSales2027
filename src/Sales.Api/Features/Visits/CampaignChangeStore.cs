using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Visits;

internal enum ExtendCampaignStatus
{
    /// <summary>The open visits have the new deadline.</summary>
    Extended,
    NotFound,

    /// <summary>The campaign has another deadline than the manager saw, or no open visits any more. Nothing is saved.</summary>
    CampaignChanged,

    /// <summary>The visits can't get this deadline. See <see cref="CampaignRules.FindExtensionProblem" />.</summary>
    NotAllowed
}

/// <param name="Count">How many visits are open, and so have the new deadline or a later one of their own.</param>
/// <param name="Problem">Why the deadline is not allowed, when that is so.</param>
internal sealed record ExtendCampaignResult(ExtendCampaignStatus Status, int Count = 0, string? Problem = null);

/// <param name="Count">How many of the visits are cancelled by a manager now.</param>
/// <param name="Skipped">How many were left alone, because they were made, missed or cancelled in another way.</param>
internal sealed record CancelledVisits(int Count, int Skipped);

/// <summary>Changes the visits of a campaign that nobody has made yet. The reps see that at once.</summary>
internal sealed class CampaignChangeStore(OrderingDbContext db, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>
    ///     Gives every open visit of a campaign a later deadline. The days that the reps chose stay, and so does a deadline
    ///     that is later still because a rep is off. Doing it again is safe.
    /// </summary>
    /// <param name="seen">The deadline that the manager saw.</param>
    public Task<ExtendCampaignResult> ExtendAsync(
        int campaignId, DateOnly seen, DateOnly endsOn, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await db.VisitCampaigns.SingleOrDefaultAsync(c => c.Id == campaignId, cancellation) is not { } campaign)
                return new ExtendCampaignResult(ExtendCampaignStatus.NotFound);

            DateOnly today = _calendar.Today;
            List<VisitDue> open = await db.VisitDues
                .Where(due => due.CampaignId == campaignId && due.State == VisitDueState.Open)
                .ToListAsync(cancellation);
            if (campaign.EndsOn == endsOn && seen < endsOn)
                return new ExtendCampaignResult(ExtendCampaignStatus.Extended, open.Count);
            if (campaign.EndsOn != seen || open.Count == 0)
                return new ExtendCampaignResult(ExtendCampaignStatus.CampaignChanged);
            if (CampaignRules.FindExtensionProblem(endsOn, seen, today) is { } problem)
                return new ExtendCampaignResult(ExtendCampaignStatus.NotAllowed, Problem: problem);

            // What was decided because of an absence must not come back or read as if it still counted: a cover that has
            // ended, whose visit is the rep's own again, and an extension that is not later than the new deadline. When the
            // rep is still off on that day, the manager has to decide again.
            HashSet<(int, int)> covers =
            [
                .. (await db.CoversNow(today)
                        .Where(cover => db.VisitDues.Any(due => due.Id == cover.VisitDueId && due.CampaignId == campaignId))
                        .Select(cover => new { cover.AbsenceId, cover.VisitDueId })
                        .ToListAsync(cancellation))
                    .Select(cover => (cover.AbsenceId, cover.VisitDueId))
            ];
            foreach (AbsenceVisit settled in (await db.AbsenceVisits
                         .Include(visit => visit.Absence)
                         .Where(visit => db.VisitDues.Any(due =>
                                 due.Id == visit.VisitDueId && due.CampaignId == campaignId &&
                                 due.State == VisitDueState.Open) &&
                             (visit.ExtendedTo <= endsOn || visit.Decision == AbsenceDecision.Cover))
                         .ToListAsync(cancellation))
                     .Where(visit => !covers.Contains((visit.AbsenceId, visit.VisitDueId))))
                (settled.Decision, settled.ExtendedTo, settled.CoveringRepId) =
                    (AbsenceRules.LastDeadline(settled.Absence.EndsOn) < endsOn ? AbsenceDecision.Keep : null, null, null);

            campaign.EndsOn = endsOn;
            foreach (VisitDue due in open)
                due.SetDeadline(endsOn, due.ExtendedFrom is null ? null : due.EndsOn);
            await db.SaveChangesAsync(cancellation);
            return new ExtendCampaignResult(ExtendCampaignStatus.Extended, open.Count);
        }, cancellationToken);

    /// <summary>
    ///     Cancels visits of a campaign that are still open, overdue ones included. Who only came to the location for that
    ///     visit can't open it any more. Doing it again is safe.
    /// </summary>
    /// <param name="visitIds">Those that are not the campaign's are skipped.</param>
    /// <returns>Null when there is no such campaign.</returns>
    public Task<CancelledVisits?> CancelAsync(
        int campaignId,
        IReadOnlyCollection<int> visitIds,
        string managerId,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (!await db.VisitCampaigns.AnyAsync(campaign => campaign.Id == campaignId, cancellation))
                return null;

            int[] ids = [.. visitIds.Distinct()];
            List<VisitDue> visits = await db.VisitDues
                .Where(due => due.CampaignId == campaignId && ids.Contains(due.Id) &&
                    (due.State == VisitDueState.Open || due.CancelledById != null))
                .ToListAsync(cancellation);
            foreach (VisitDue due in visits.Where(due => due.State == VisitDueState.Open))
                (due.State, due.CancelledById, due.CancelledAtUtc) =
                    (VisitDueState.Cancelled, managerId, timeProvider.GetUtcNow());
            await db.SaveChangesAsync(cancellation);
            return new CancelledVisits(visits.Count, ids.Length - visits.Count);
        }, cancellationToken);
}
