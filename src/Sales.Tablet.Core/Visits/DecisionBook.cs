using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>What the signed-in rep decided with this tablet about visits that nobody made in time.</summary>
public sealed class DecisionBook(WorkFiles<CapturedDecision> files, TimeProvider timeProvider)
    : WorkBook<CapturedDecision>("Visit decision", files, timeProvider)
{
    /// <summary>
    ///     Saves whether a visit in the digest stays overdue or was missed. It takes the place of what the rep decided about
    ///     it before and that can't have been sent yet. Going back to what the server knows leaves nothing to send. Returns
    ///     whether it is on the tablet.
    /// </summary>
    /// <param name="reason">Why it was missed, or null. A visit that stays overdue has none.</param>
    public async Task<bool> SaveAsync(RepSnapshot snapshot, EndedVisitDto visit, bool isMissed, string? reason)
    {
        reason = isMissed && !string.IsNullOrWhiteSpace(reason) ? reason.Trim() : null;
        CapturedDecision[] replaced = [.. All.Where(earlier => earlier.VisitId == visit.Id && earlier.CanDelete)];
        CapturedDecision decision = new()
        {
            Id = Guid.NewGuid(),
            RepId = snapshot.RepId,
            SnapshotId = snapshot.Id,
            LocationId = visit.Location.Id,
            Location = visit.Location.Name,
            Place = $"{visit.Location.Town.Name}, {visit.Customer}",
            StartedAt = Now,
            VisitId = visit.Id,
            EndsOn = visit.EndsOn,
            CampaignId = visit.Campaign?.Id,
            OneOffId = visit.OneOff?.Id,
            IsMissed = isMissed,
            Reason = reason
        };
        if (snapshot.CycleEnd?.Find(visit.Id) is { } known && Apply(known, snapshot, replaced) is var before &&
            (before.Decision, before.Reason) != (decision.Decision, reason) &&
            !await FinishAsync(Begin(decision)))
        {
            // The digest asks about the visit as before, so this must not look as if it were kept.
            await DiscardAsync(decision);
            return false;
        }

        foreach (CapturedDecision earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>A visit of the snapshot's digest, with what the rep decided about it here since.</summary>
    /// <param name="except">What to leave out, or null.</param>
    internal EndedVisitDto Apply(EndedVisitDto visit, RepSnapshot snapshot, CapturedDecision[]? except = null) =>
        All.FirstOrDefault(decision => decision.VisitId == visit.Id && decision.CountsOver(snapshot) &&
            except?.Contains(decision) != true) is { } latest
            ? visit with { Decision = latest.Decision, Reason = latest.Reason }
            : visit;

    /// <summary>Whether the rep marked a visit as missed here, so that nobody has to make it any more.</summary>
    internal bool IsMissed(RepSnapshot snapshot, int visitId) =>
        All.FirstOrDefault(decision => decision.VisitId == visitId && decision.CountsOver(snapshot)) is { IsMissed: true };

    /// <summary>The same for a visit of a list that doesn't say which one it is.</summary>
    internal bool IsMissed(RepSnapshot snapshot, int locationId, VisitDueDto due) =>
        All.FirstOrDefault(decision => decision.CountsOver(snapshot) &&
            (decision.LocationId, decision.EndsOn, decision.CampaignId, decision.OneOffId) ==
            (locationId, due.EndsOn, due.Campaign?.Id, due.OneOff?.Id)) is { IsMissed: true };

    protected override DateTimeOffset SavedAtOf(CapturedDecision item, DateTimeOffset now) => now;
}
