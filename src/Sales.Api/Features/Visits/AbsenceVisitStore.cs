using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A visit due that a rep's absence affects.</summary>
/// <param name="EndsOn">Its deadline without the extension that was decided for this absence.</param>
/// <param name="WasScheduledOn">The day off that it was scheduled on, or null.</param>
/// <param name="ScheduledOn">The day that the rep has chosen since, or null while it needs one.</param>
/// <param name="CoverEndsOn">The last day on which the covering rep can make it, or null when nobody covers.</param>
/// <param name="SuggestedExtension">The deadline that it gets when nobody chooses another.</param>
/// <param name="NeedsDecision">
///     Whether nobody has decided, the absence has grown past the new deadline, or the covering rep is off themselves until
///     the cover ends.
/// </param>
/// <param name="Campaign">The campaign that it is for, or null.</param>
/// <param name="OneOff">What a manager asked for, when it is a single one-off. Otherwise null.</param>
internal sealed record AffectedVisit(
    int Id,
    LocationSummary Location,
    DateOnly StartsOn,
    DateOnly EndsOn,
    DateOnly? WasScheduledOn,
    DateOnly? ScheduledOn,
    AbsenceDecision? Decision,
    DateOnly? ExtendedTo,
    string? CoveringRepId,
    string? CoveringRepName,
    DateOnly? CoverEndsOn,
    DateOnly SuggestedExtension,
    bool NeedsDecision,
    CampaignSummary? Campaign,
    OneOffSummary? OneOff);

/// <summary>An absence with the visits that it affects, first deadline first.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
internal sealed record AbsenceDecisions(
    DateOnly Today, int Id, string RepId, string RepName, AbsentDays Days, IReadOnlyList<AffectedVisit> Visits);

/// <param name="ExtendTo">The new deadline, or null to give each visit the one that is suggested for it.</param>
/// <param name="CoveringRep">Who makes the visits, only for <see cref="AbsenceDecision.Cover" />.</param>
internal sealed record VisitDecision(AbsenceDecision Kind, DateOnly? ExtendTo = null, StaffMember? CoveringRep = null);

internal enum DecideVisitsStatus
{
    Decided,

    /// <summary>The absence was removed or has other days than the caller saw.</summary>
    AbsenceChanged,

    /// <summary>The visits can't get this decision. Nothing is saved.</summary>
    NotAllowed
}

/// <param name="Count">How many visits have the decision now.</param>
/// <param name="Skipped">How many of the chosen visits were left alone, because they don't need it any more.</param>
/// <param name="Problem">Why the decision is not allowed, when that is so.</param>
internal sealed record DecideVisitsResult(
    DecideVisitsStatus Status, int Count = 0, int Skipped = 0, string? Problem = null);

/// <summary>
///     Finds the visits that an absence affects, and keeps what a manager decides about them. An absence affects an open
///     visit of the rep's that has no day when it was scheduled on a day off, or when its deadline falls while they are
///     off. Those that the rep has scheduled again need no decision, and neither do those that another rep covers because
///     of another absence.
/// </summary>
internal sealed class AbsenceVisitStore(
    OrderingDbContext db, RepStore reps, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Returns null when there is no such absence for whole days. Part of a day off affects no visits.</summary>
    public async Task<AbsenceDecisions?> FindAsync(int absenceId, CancellationToken cancellationToken = default)
    {
        var absence = await db.PlannedAbsences.AsNoTracking()
            .Where(a => a.Id == absenceId && a.MinutesOff == null)
            .Select(a => new { a.RepId, RepName = a.Rep.Name, a.StartsOn, a.EndsOn })
            .SingleOrDefaultAsync(cancellationToken);
        return absence is null
            ? null
            : new AbsenceDecisions(
                _calendar.Today,
                absenceId,
                absence.RepId,
                absence.RepName,
                new AbsentDays(absence.StartsOn, absence.EndsOn, null),
                await ListAsync(absenceId, absence.RepId, absence.StartsOn, absence.EndsOn, cancellationToken));
    }

    /// <summary>Lists the visits that whole days off affect, first deadline first.</summary>
    public async Task<IReadOnlyList<AffectedVisit>> ListAsync(
        int absenceId, string repId, DateOnly startsOn, DateOnly endsOn, CancellationToken cancellationToken = default)
    {
        DateOnly today = _calendar.Today;
        var held = db.VisitsHeldBy(repId).Select(due => new HeldVisit
        {
            Due = due, AbsenceId = absenceId, RepId = repId, RepName = null, StartsOn = startsOn, EndsOn = endsOn
        });
        var rows = await ReadAffectedAsync(held, today, cancellationToken);
        return rows.ConvertAll(row => row.Visit);
    }

    /// <summary>A decision belongs to the rep who holds the visit, even when somebody else covers it.</summary>
    public async Task<IReadOnlyList<UndecidedVisit>> ListUndecidedAsync(
        IQueryable<PlannedAbsence> absences, IQueryable<VisitDue> dues, CancellationToken cancellationToken)
    {
        DateOnly today = _calendar.Today;
        var held =
            from due in dues
            where due.ScheduledOn == null || due.ScheduledOn < today
            join owner in db.OwnersNow() on due.LocationId equals owner.Location.Id
            join absence in absences on (due.RoutedToId ?? due.LeftWithId ?? owner.RepId) equals absence.RepId
            select new HeldVisit
            {
                Due = due, AbsenceId = absence.Id, RepId = absence.RepId, RepName = absence.Rep.Name,
                StartsOn = absence.StartsOn, EndsOn = absence.EndsOn
            };
        var rows = await ReadAffectedAsync(held, today, cancellationToken);
        return [.. rows.Where(row => row.Visit.NeedsDecision)
            .Select(row => new UndecidedVisit(row.AbsenceId, row.RepId, row.Visit))];
    }

    private sealed class HeldVisit
    {
        public required VisitDue Due { get; init; }
        public required int AbsenceId { get; init; }
        public required string RepId { get; init; }
        public required string? RepName { get; init; }
        public required DateOnly StartsOn { get; init; }
        public required DateOnly EndsOn { get; init; }
    }

    private async Task<List<(int AbsenceId, string RepId, AffectedVisit Visit)>> ReadAffectedAsync(
        IQueryable<HeldVisit> held, DateOnly today, CancellationToken cancellationToken)
    {
        IQueryable<VisitCover> covers = db.CoversNow(today);
        IQueryable<CampaignSummary> campaigns = db.CampaignSummaries();
        IQueryable<OneOffSummary> oneOffs = db.OneOffSummaries();
        var rows = await (
                from absence in held
                let due = absence.Due
                where due.State == VisitDueState.Open &&
                    !covers.Any(cover => cover.VisitDueId == due.Id && cover.AbsenceId != absence.AbsenceId)
                join own in db.AbsenceVisits
                    on new { absence.AbsenceId, VisitDueId = due.Id } equals new { own.AbsenceId, own.VisitDueId } into decided
                from visit in decided.DefaultIfEmpty()
                // Allow at most the following weekend in SQL. LastDeadline below decides the exact cutoff.
                where visit.Decision != null ||
                    ((due.ScheduledOn == null || due.ScheduledOn < today) &&
                        (visit != null || (due.EndsOn >= absence.StartsOn && due.EndsOn <= absence.EndsOn.AddDays(2))))
                join location in db.Locations on due.LocationId equals location.Id
                orderby absence.StartsOn, absence.RepName, absence.AbsenceId,
                    due.ExtendedFrom ?? due.EndsOn, location.Name, due.Id
                select new
                {
                    absence.AbsenceId, absence.RepId, absence.StartsOn, absence.EndsOn,
                    Recorded = visit != null, Deadline = due.EndsOn,
                    Visit = new Candidate(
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
                        due.StartsOn,
                        due.ExtendedFrom ?? due.EndsOn,
                        db.AbsenceVisits
                            .Where(other => other.VisitDueId == due.Id && other.AbsenceId != absence.AbsenceId)
                            .Max(other => other.ExtendedTo),
                        visit == null ? null : visit.WasScheduledOn,
                        due.ScheduledOn,
                        visit == null ? null : visit.Decision,
                        visit == null ? null : visit.ExtendedTo,
                        visit == null ? null : visit.CoveringRepId,
                        visit == null ? null : visit.CoveringRep!.Name,
                        campaigns.FirstOrDefault(campaign => campaign.Id == due.CampaignId),
                        oneOffs.FirstOrDefault(oneOff => oneOff.Id == due.Id))
                })
            .ToListAsync(cancellationToken);

        rows.RemoveAll(row => !row.Recorded && row.Deadline > AbsenceRules.LastDeadline(row.EndsOn));
        ILookup<string, (DateOnly, DateOnly)> daysOff = await ReadDaysOffAsync(
            [.. rows.Select(row => row.Visit.CoveringRepId).OfType<string>().Distinct()], cancellationToken);
        return rows.ConvertAll(row => (row.AbsenceId, row.RepId,
            Describe(row.Visit, row.StartsOn, row.EndsOn, today, daysOff)));
    }

    private sealed record Candidate(
        int Id, LocationSummary Location, DateOnly StartsOn, DateOnly PeriodEndsOn, DateOnly? OtherExtension,
        DateOnly? WasScheduledOn, DateOnly? ScheduledOn, AbsenceDecision? Decision, DateOnly? ExtendedTo,
        string? CoveringRepId, string? CoveringRepName, CampaignSummary? Campaign, OneOffSummary? OneOff);

    private static AffectedVisit Describe(
        Candidate row, DateOnly startsOn, DateOnly endsOn, DateOnly today, ILookup<string, (DateOnly, DateOnly)> daysOff)
    {
        DateOnly deadline = row.OtherExtension > row.PeriodEndsOn ? row.OtherExtension.Value : row.PeriodEndsOn;
        DateOnly? day = row.ScheduledOn >= today ? row.ScheduledOn : null;
        DateOnly? coverEndsOn =
            row.Decision == AbsenceDecision.Cover ? AbsenceRules.LastCoverDay(deadline, endsOn) : null;

        // Once a cover has ended, the visit is overdue and the rep's own again, which is not about the absence.
        bool canCover = !(coverEndsOn >= today) || AbsenceRules.FindCoverProblem(
            row.StartsOn, deadline, endsOn, today, daysOff[row.CoveringRepId!]) is null;
        return new AffectedVisit(
            row.Id,
            row.Location,
            row.StartsOn,
            deadline,
            row.WasScheduledOn,
            day,
            row.Decision,
            row.ExtendedTo,
            row.CoveringRepId,
            row.CoveringRepName,
            coverEndsOn,
            AbsenceRules.SuggestExtension(deadline, startsOn, endsOn, today),
            day is null && (row.Decision is null || row.ExtendedTo <= endsOn || !canCover),
            row.Campaign,
            row.OneOff);
    }

    /// <summary>
    ///     Decides about visits that an absence affects, all or none of them. Another decision replaces an earlier one,
    ///     and takes back the deadline that it extended. A visit that another rep makes from now on loses its day, because
    ///     they choose their own. Doing it again is safe.
    /// </summary>
    /// <param name="seen">The days off that the caller saw, which the decision was based on.</param>
    /// <param name="visitIds">The visits that the caller chose. Those that are not affected any more are skipped.</param>
    /// <param name="onlyUndecided">Whether to skip those that have a decision by now.</param>
    /// <param name="userId">The manager who decides.</param>
    public async Task<DecideVisitsResult> DecideAsync(
        int absenceId,
        AbsentDays seen,
        IReadOnlyCollection<int> visitIds,
        VisitDecision decision,
        bool onlyUndecided,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (decision is { Kind: AbsenceDecision.Cover, CoveringRep: { } coveringRep })
            await reps.SaveAsync(coveringRep, cancellationToken);
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await FindAsync(absenceId, cancellation) is not { } absence || absence.Days != seen)
                return new DecideVisitsResult(DecideVisitsStatus.AbsenceChanged);

            HashSet<int> chosenIds = [.. visitIds];
            AffectedVisit[] chosen =
            [
                .. absence.Visits.Where(visit =>
                    chosenIds.Contains(visit.Id) && (!onlyUndecided || visit.NeedsDecision))
            ];
            if (await FindDecisionProblemAsync(absence, seen, chosen, decision, cancellation) is { } problem)
                return new DecideVisitsResult(DecideVisitsStatus.NotAllowed, Problem: problem);

            await SaveDecisionAsync(absenceId, chosen, decision, userId, cancellation);
            return new DecideVisitsResult(
                DecideVisitsStatus.Decided, chosen.Length, chosenIds.Count - chosen.Length);
        }, cancellationToken);
    }

    private async Task<string?> FindDecisionProblemAsync(
        AbsenceDecisions absence,
        AbsentDays seen,
        AffectedVisit[] chosen,
        VisitDecision decision,
        CancellationToken cancellation)
    {
        if (decision.Kind == AbsenceDecision.Cover &&
            (decision.CoveringRep is null || decision.CoveringRep.Id == absence.RepId))
            return "Choose another rep to cover the visit.";

        if (decision is { Kind: AbsenceDecision.Extend, ExtendTo: { } newDeadline })
            return chosen.Select(visit => AbsenceRules.FindExtensionProblem(
                    newDeadline, visit.EndsOn, seen.EndsOn, _calendar.Today))
                .FirstOrDefault(problem => problem is not null);

        if (decision is { Kind: AbsenceDecision.Cover, CoveringRep.Id: { } coveringRepId } && chosen.Length > 0)
        {
            (DateOnly, DateOnly)[] daysOff =
                [.. (await ReadDaysOffAsync([coveringRepId], cancellation))[coveringRepId]];
            return chosen.Select(visit => AbsenceRules.FindCoverProblem(
                    visit.StartsOn, visit.EndsOn, seen.EndsOn, _calendar.Today, daysOff))
                .FirstOrDefault(found => found is not null);
        }

        return null;
    }

    private async Task SaveDecisionAsync(
        int absenceId, AffectedVisit[] chosen, VisitDecision decision, string userId, CancellationToken cancellation)
    {
        Dictionary<int, AbsenceVisit> saved = await db.AbsenceVisits
            .Where(visit => visit.AbsenceId == absenceId)
            .ToDictionaryAsync(visit => visit.VisitDueId, cancellation);
        int[] chosenVisitIds = [.. chosen.Select(visit => visit.Id)];

        await EndSupersededCoversAsync(absenceId, chosenVisitIds, cancellation);
        List<int> handedOver = RecordDecisions(absenceId, chosen, decision, saved, userId);

        await db.SaveChangesAsync(cancellation);
        await ClearDaysAsync(handedOver, cancellation);
        await UpdateDeadlinesAsync(chosenVisitIds, cancellation);
    }

    private async Task EndSupersededCoversAsync(
        int absenceId, int[] chosenVisitIds, CancellationToken cancellation)
    {
        // A cover because of an earlier absence is over, and must not come back when the deadline moves.
        foreach (AbsenceVisit ended in await db.AbsenceVisits
                     .Where(visit => visit.AbsenceId != absenceId && chosenVisitIds.Contains(visit.VisitDueId) &&
                         visit.Decision == AbsenceDecision.Cover)
                     .ToListAsync(cancellation))
            (ended.Decision, ended.CoveringRepId) = (AbsenceDecision.Keep, null);
    }

    private List<int> RecordDecisions(
        int absenceId,
        AffectedVisit[] chosen,
        VisitDecision decision,
        Dictionary<int, AbsenceVisit> saved,
        string userId)
    {
        List<int> handedOver = [];
        foreach (AffectedVisit visit in chosen)
        {
            string? newRepId = decision.Kind == AbsenceDecision.Cover ? decision.CoveringRep!.Id : null;
            if (newRepId != (visit.CoverEndsOn >= _calendar.Today ? visit.CoveringRepId : null))
                handedOver.Add(visit.Id);
            if (!saved.TryGetValue(visit.Id, out AbsenceVisit? row))
                db.AbsenceVisits.Add(row = new AbsenceVisit { AbsenceId = absenceId, VisitDueId = visit.Id });
            row.Decision = decision.Kind;
            row.ExtendedTo = decision.Kind == AbsenceDecision.Extend
                ? decision.ExtendTo ?? visit.SuggestedExtension
                : null;
            row.CoveringRepId = newRepId;
            (row.DecidedById, row.DecidedAtUtc) = (userId, timeProvider.GetUtcNow());
        }

        return handedOver;
    }

    /// <summary>Takes visits off their day, because it was chosen by a rep who doesn't make them any more.</summary>
    public async Task ClearDaysAsync(IReadOnlyCollection<int> visitIds, CancellationToken cancellationToken)
    {
        foreach (VisitDue due in await db.VisitDues.Where(due => visitIds.Contains(due.Id)).ToListAsync(cancellationToken))
            (due.ScheduledOn, due.Minutes) = (null, null);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Reads when reps are off for whole days, now or later, by rep.</summary>
    public async Task<ILookup<string, (DateOnly StartsOn, DateOnly EndsOn)>> ReadDaysOffAsync(
        IReadOnlyCollection<string> repIds, CancellationToken cancellationToken)
    {
        DateOnly today = _calendar.Today;

        // The weekend after an absence counts, so one that has just ended can matter.
        DateOnly earliest = today.AddDays(-2);
        return (repIds.Count == 0
                ? []
                : await db.PlannedAbsences.AsNoTracking()
                    .Where(a => repIds.Contains(a.RepId) && a.MinutesOff == null && a.EndsOn >= earliest)
                    .OrderBy(a => a.StartsOn)
                    .Select(a => new { a.RepId, a.StartsOn, a.EndsOn })
                    .ToListAsync(cancellationToken))
            .ToLookup(a => a.RepId, a => (a.StartsOn, a.EndsOn));
    }

    /// <summary>
    ///     Gives visits the latest deadline that the decisions about them say, or the end of their Cycle Period when none
    ///     extends it. The caller has saved the decisions, in its serializable transaction.
    /// </summary>
    public async Task UpdateDeadlinesAsync(int[] visitIds, CancellationToken cancellationToken)
    {
        if (visitIds.Length == 0)
            return;

        var visits = await db.VisitDues.Where(due => visitIds.Contains(due.Id))
            .Select(due => new
            {
                Due = due,
                ExtendedTo = db.AbsenceVisits.Where(visit => visit.VisitDueId == due.Id).Max(visit => visit.ExtendedTo)
            })
            .ToListAsync(cancellationToken);
        foreach (var visit in visits)
            visit.Due.SetDeadline(visit.Due.PeriodEndsOn, visit.ExtendedTo);
        await db.SaveChangesAsync(cancellationToken);
    }
}
