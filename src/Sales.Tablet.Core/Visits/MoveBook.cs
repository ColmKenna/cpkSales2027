using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Visits;

/// <summary>The visits that the signed-in rep moved with this tablet.</summary>
public sealed class MoveBook(
    WorkFiles<CapturedMove> files,
    ClosureBook closures,
    DurationBook durations,
    DecisionBook decisions,
    CallBook calls,
    TimeProvider timeProvider)
    : WorkBook<CapturedMove>("Visit move", files, timeProvider)
{
    /// <summary>
    ///     Puts a stop's visit on another day, as the website does: everything there that needs a day and has begun by then
    ///     goes with it. It takes the place of earlier moves of the same visits that can't have been sent yet. Moving a visit
    ///     back to where it was leaves nothing to send. Returns whether it is on the tablet.
    /// </summary>
    /// <param name="from">The day that it is on now, or null when it needs one.</param>
    /// <param name="day">The day to visit on, or null to only take it off its day.</param>
    public async Task<bool> MoveAsync(
        RepSnapshot snapshot, DateOnly today, SnapshotLocation location, VisitStopDto stop, DateOnly? from, DateOnly? day)
    {
        MovedVisit[] visits =
        [
            .. (Plan(snapshot, today).Locations.FirstOrDefault(planned => planned.Stop == stop)?.Visits ?? [])
                .Where(visit => visit.State == "Open" &&
                    ((from is not null && visit.ScheduledOn == from) || (visit.NeedsDay && visit.StartsOn <= day)))
                .Select(visit => new MovedVisit(visit.Id, visit.StartsOn, visit.EndsOn))
        ];
        if (visits.Length == 0)
            return true;

        CapturedMove[] replaced =
        [
            .. All.Where(move => move.CanDelete && move.Stop == stop &&
                move.Visits.All(old => visits.Any(visit => visit.Id == old.Id)))
        ];
        PlannedVisitDto[] before =
        [
            .. Plan(snapshot, today, replaced).Locations.First(planned => planned.Stop == stop).Visits
                .Where(visit => visits.Any(moved => moved.Id == visit.Id))
        ];
        bool isBack = before.All(visit =>
            (visit.ScheduledOn is { } on && on >= today ? on : null) == (visit.StartsOn <= day ? day : null));
        if (!isBack)
        {
            CapturedMove moved = Begin(new CapturedMove
            {
                Id = Guid.NewGuid(),
                RepId = snapshot.RepId,
                SnapshotId = snapshot.Id,
                LocationId = stop.LocationId,
                Location = location.Match.Name,
                Place = LocationWork.PlaceOf(location),
                StartedAt = Now,
                OneOffId = stop.OneOffId,
                From = before.Max(visit => visit.ScheduledOn),
                Day = day,
                Visits = visits
            });
            if (!await FinishAsync(moved))
            {
                // There is nothing on the page to change and save again, so it must not look as if it were kept.
                await DiscardAsync(moved);
                return false;
            }
        }

        foreach (CapturedMove earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>
    ///     The snapshot's planner as it is today, with what the rep moved here since, when they closed Locations, how long
    ///     they said that visits take, which they marked as missed and which they made.
    /// </summary>
    /// <param name="except">Moves and Calls to leave out, or null.</param>
    /// <param name="sequence">The sequence that the rep chose here for a day, or null.</param>
    internal PlannerDto Plan(
        RepSnapshot snapshot, DateOnly today, CapturedWork[]? except = null, CapturedSequence? sequence = null)
    {
        Dictionary<int, (DateOnly? Day, DateTimeOffset At)> moved = [];
        foreach (CapturedMove move in All.Where(move => move.CountsOver(snapshot) && except?.Contains(move) != true)
                     .OrderBy(move => move.SavedAt))
        foreach (MovedVisit visit in move.Visits)
            moved[visit.Id] = (visit.StartsOn <= move.Day ? move.Day : null, move.SavedAt!.Value);

        CapturedCall[] made = [.. calls.FindVisits(snapshot).Where(call => except?.Contains(call) != true)];
        PlannerDto planner = snapshot.Planner;
        return new PlannerDto(
            today,
            planner.WeekStartsOn,
            planner.WorkingDay,
            [
                .. planner.Locations.Select(stop => stop with
                {
                    Closure = closures.Find(snapshot, today, stop.Location.Id, stop.Closure),
                    Visits = [.. stop.Visits.Select(visit => Place(stop.Stop, Update(stop, visit)))]
                })
            ])
        {
            Absences = planner.Absences, HandedOver = planner.HandedOver, Conflicts = planner.Conflicts
        };

        PlannedVisitDto Update(PlannedLocationDto stop, PlannedVisitDto visit)
        {
            if (visit.State != "Open")
                return visit;
            if (decisions.IsMissed(snapshot, visit.Id))
                return visit with
                {
                    State = "Missed", NeedsDay = false, ScheduledOn = visit.ScheduledOn < today ? visit.ScheduledOn : null
                };

            DateTimeOffset? movedAt = null;
            if (moved.TryGetValue(visit.Id, out (DateOnly? Day, DateTimeOffset At) move))
            {
                visit = visit with { ScheduledOn = move.Day, ScheduledAtUtc = move.At, SequenceNumber = null };
                movedAt = move.At;
            }

            // Nobody can visit on a day that is closed now, so it needs another.
            if (visit.ScheduledOn is { } on && on >= today && closures.HasClosed(snapshot, stop.Location.Id, on, movedAt))
                visit = visit with { ScheduledOn = null, SequenceNumber = null };
            bool isMade = Array.Exists(
                made, call => call.Completes(stop.Location.Id, visit.StartsOn, visit.Campaign, stop.OneOff));
            return visit with
            {
                State = isMade ? "Done" : visit.State,
                IsOverdue = !isMade && visit.EndsOn < today,
                NeedsDay = !isMade && (visit.ScheduledOn is not { } day || day < today),
                Minutes = durations.Find(snapshot, visit)
            };
        }

        // A visit that got the day after the rep chose the sequence joins the end of its town.
        PlannedVisitDto Place(VisitStopDto stop, PlannedVisitDto visit) =>
            sequence is null || visit.ScheduledOn != sequence.Day
                ? visit
                : visit with
                {
                    SequenceNumber = moved.TryGetValue(visit.Id, out (DateOnly? Day, DateTimeOffset At) move) &&
                        move.At > sequence.SavedAt
                            ? null
                            : sequence.FindPlace(stop)
                };
    }

    protected override DateTimeOffset SavedAtOf(CapturedMove item, DateTimeOffset now) => now;
}
