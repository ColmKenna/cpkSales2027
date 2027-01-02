using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>A visit as the rep saw it on the tablet when they moved it.</summary>
/// <param name="EndsOn">Its deadline then.</param>
internal sealed record SeenVisit(int Id, DateOnly StartsOn, DateOnly EndsOn);

/// <param name="OneOffId">The single one-off that was moved, or null for the location's other visits.</param>
/// <param name="From">The day that the visits were on, or null when they had none.</param>
/// <param name="Day">The day that the rep chose, or null when they only took the visits off their day.</param>
/// <param name="Visits">
///     Those that the move is about. One that has not begun by the day only comes off the day that it was on.
/// </param>
internal sealed record CapturedMove(
    Guid SubmissionId,
    OfflineCapture Captured,
    int? OneOffId,
    DateOnly? From,
    DateOnly? Day,
    IReadOnlyList<SeenVisit> Visits);

/// <summary>What the server says about a move, once it is saved.</summary>
/// <param name="Conflicts">Why some of the visits stay as the office has them. Usually nothing.</param>
internal sealed record SavedMove(
    int Id, IReadOnlyList<CaptureChange> Changes, IReadOnlyList<ScheduleConflictReason> Conflicts);

internal enum CapturedMoveStatus
{
    Saved,

    /// <summary>The snapshot is not the rep's, or did not have the location.</summary>
    NotInSnapshot,

    /// <summary>The tablet could not offer this day: it had passed, or was over a year away.</summary>
    NotAllowed,

    /// <summary>The submission id was used already, for another move.</summary>
    SavedDifferently
}

internal readonly record struct CapturedMoveResult(CapturedMoveStatus Status, SavedMove? Saved = null);

/// <summary>
///     Saves the visits that reps moved on a tablet. A move that arrives is never refused because something changed since:
///     the visit gets the day, or a change at the office counts instead and a <see cref="ScheduleConflict" /> says so.
///     Suggested Days are only advice, so they are not looked at.
/// </summary>
internal sealed class CapturedMoveStore(
    OrderingDbContext db, ScheduleConflictStore conflicts, TimeProvider timeProvider)
{
    /// <summary>Saves a move. Sending the same one again answers the same, and moves nothing.</summary>
    public async Task<CapturedMoveResult> SaveAsync(
        int locationId, string repId, CapturedMove move, CancellationToken cancellationToken = default)
    {
        if (await db.FindCapturedAtAsync(
                repId, move.Captured, locationId, timeProvider.GetUtcNow(), cancellationToken) is not { } capturedAt)
            return new CapturedMoveResult(CapturedMoveStatus.NotInSnapshot);

        DateOnly capturedOn = BusinessCalendar.DayOf(capturedAt);
        if (move.Day < capturedOn || move.Day > capturedOn.AddYears(1))
            return new CapturedMoveResult(CapturedMoveStatus.NotAllowed);

        // Of two that arrive at once, the second waits and then finds the first.
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            VisitMove? saved = await db.VisitMoves.AsNoTracking().Include(row => row.Conflicts)
                .SingleOrDefaultAsync(row => row.RepId == repId && row.SubmissionId == move.SubmissionId, cancellation);
            if (saved is null)
                saved = await ApplyAsync(locationId, repId, move, capturedAt, cancellation);
            else if ((saved.LocationId, saved.OneOffId, saved.From, saved.Day) !=
                     (locationId, move.OneOffId, move.From, move.Day))
                return new CapturedMoveResult(CapturedMoveStatus.SavedDifferently);

            return new CapturedMoveResult(
                CapturedMoveStatus.Saved,
                new SavedMove(
                    saved.Id, saved.Changes, [.. saved.Conflicts.Select(conflict => conflict.Reason).Distinct()]));
        }, cancellationToken);
    }

    private async Task<VisitMove> ApplyAsync(
        int locationId, string repId, CapturedMove move, DateTimeOffset capturedAt, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateOnly today = BusinessCalendar.DayOf(now);
        var row = new VisitMove
        {
            RepId = repId,
            SubmissionId = move.SubmissionId,
            SnapshotId = move.Captured.SnapshotId,
            LocationId = locationId,
            OneOffId = move.OneOffId,
            From = move.From,
            Day = move.Day,
            CapturedAtUtc = capturedAt
        };

        MoveContext context = await LoadMoveContextAsync(locationId, repId, move, today, cancellationToken);
        var state = new MoveApplyState(row, context, move, repId, capturedAt, now, [], []);
        foreach (SeenVisit seen in move.Visits)
            ApplySeenVisit(state, seen);

        row.Changes = [.. state.Changes];
        await conflicts.EndEarlierAsync(
            [.. row.Conflicts.Select(conflict => conflict.VisitDueId).OfType<int>()], cancellationToken);
        db.VisitMoves.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return row;
    }

    private async Task<MoveContext> LoadMoveContextAsync(
        int locationId, string repId, CapturedMove move, DateOnly today, CancellationToken cancellationToken)
    {
        // The visits that a changed plan put in place of those that the rep saw can take the day over.
        int[] seenIds = [.. move.Visits.Select(visit => visit.Id)];
        List<VisitDue> visits = await db.VisitDues
            .Where(due => due.LocationId == locationId &&
                (seenIds.Contains(due.Id) || (!due.IsOneOff && due.State == VisitDueState.Open)))
            .ToListAsync(cancellationToken);
        int[] visitIds = [.. visits.Select(due => due.Id)];
        IReadOnlyDictionary<int, string?> makers = await db.ReadMakersAsync(visitIds, today, cancellationToken);
        Dictionary<int, VisitCover> covers = await db.CoversThatCount(today)
            .Where(cover => visitIds.Contains(cover.VisitDueId))
            .ToDictionaryAsync(cover => cover.VisitDueId, cancellationToken);
        bool isOff = await db.PlannedAbsences.AnyAsync(
            absence => absence.RepId == repId && absence.MinutesOff == null && absence.StartsOn <= move.Day &&
                absence.EndsOn >= move.Day,
            cancellationToken);
        bool isClosed = await db.TemporaryClosures.AnyAsync(
            closure => closure.LocationId == locationId && closure.StartsOn <= move.Day && closure.EndsOn >= move.Day,
            cancellationToken);
        return new MoveContext(visits, seenIds, makers, covers, isOff, isClosed);
    }

    private static VisitDue? ResolveDueVisit(MoveContext context, CapturedMove move, SeenVisit seen, DateOnly? day) =>
        context.Visits.Find(visit => visit.Id == seen.Id) ??
        (move.OneOffId is null
            ? context.Visits.Find(visit => visit.CampaignId == null && !context.SeenIds.Contains(visit.Id) &&
                visit.StartsOn <= day && visit.EndsOn >= day)
            : null);

    private static void ApplySeenVisit(MoveApplyState state, SeenVisit seen)
    {
        DateOnly? day = seen.StartsOn <= state.Move.Day ? state.Move.Day : null;
        VisitDue? due = ResolveDueVisit(state.Context, state.Move, seen, day);
        if (due is not null && !state.Done.Add(due.Id))
            return;

        if (due?.State is VisitDueState.Done or VisitDueState.Missed)
            state.Changes.Add(CaptureChange.VisitSettled);
        else if (FindConflictReason(state, due, seen, day) is { } reason)
            // A rep who only takes a visit off its day wants nothing that the office's version doesn't have.
            RaiseConflict(state, due, day, reason);
        else if (due is null || due.ScheduledOn == day)
            return;
        else if (due.ScheduledAtUtc > state.CapturedAt)
            state.Changes.Add(CaptureChange.VisitMovedLater);
        else if (day is not null && state.Context.IsOff)
            RaiseConflict(state, due, day, ScheduleConflictReason.DayOff);
        else if (day is not null && state.Context.IsClosed)
            RaiseConflict(state, due, day, ScheduleConflictReason.Closed);
        else
            (due.ScheduledOn, due.ScheduledAtUtc, due.SequenceNumber, due.SequencedAtUtc) =
                (day, state.CapturedAt, null, null);
    }

    // Why the visit can't get the day, whichever day that is on the office's side.
    private static ScheduleConflictReason? FindConflictReason(
        MoveApplyState state, VisitDue? due, SeenVisit seen, DateOnly? day) =>
        due is null ? ScheduleConflictReason.WindowMoved
        : due.State == VisitDueState.Cancelled ? ScheduleConflictReason.Cancelled
        : state.Context.Makers[due.Id] != state.RepId
            ? state.Context.Covers.ContainsKey(due.Id)
                ? ScheduleConflictReason.Covered
                : ScheduleConflictReason.Reassigned
        : due.ScheduledAtUtc > state.CapturedAt ? null
        : day < due.StartsOn || (day > due.EndsOn && day <= seen.EndsOn) ||
        (state.Context.Covers.TryGetValue(due.Id, out VisitCover? cover) && day > cover.EndsOn)
            ? ScheduleConflictReason.WindowMoved
        : null;

    private static void RaiseConflict(
        MoveApplyState state, VisitDue? due, DateOnly? day, ScheduleConflictReason reason)
    {
        if (day is null)
            return;

        state.Row.Conflicts.Add(new ScheduleConflict
        {
            VisitDueId = due?.Id,
            Reason = reason,
            RaisedAtUtc = state.Now,
            State = due?.State,
            StartsOn = due?.StartsOn,
            EndsOn = due?.EndsOn,
            ScheduledOn = due?.ScheduledOn,
            MakerId = due is null ? null : state.Context.Makers[due.Id]
        });
    }

    private sealed record MoveContext(
        List<VisitDue> Visits,
        int[] SeenIds,
        IReadOnlyDictionary<int, string?> Makers,
        Dictionary<int, VisitCover> Covers,
        bool IsOff,
        bool IsClosed);

    private sealed record MoveApplyState(
        VisitMove Row,
        MoveContext Context,
        CapturedMove Move,
        string RepId,
        DateTimeOffset CapturedAt,
        DateTimeOffset Now,
        HashSet<CaptureChange> Changes,
        HashSet<int> Done);
}
