using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>A location with the visits that it should get.</summary>
/// <param name="Today">The day in Ireland that this was read on.</param>
internal sealed record VisitPlanDetails(
    CustomerSummary Customer, LocationSummary Location, DateOnly Today, LocationVisits Visits);

internal enum SetVisitPlanStatus
{
    Saved,
    LocationNotFound,

    /// <summary>The Cycle Start can't be saved. See <see cref="VisitPlanRules" />.</summary>
    CycleStartNotAllowed,

    /// <summary>The location no longer has the plan that this one was to replace.</summary>
    PlanChanged
}

/// <param name="Problem">Why the Cycle Start can't be saved, when that is so.</param>
internal readonly record struct SetVisitPlanResult(SetVisitPlanStatus Status, string? Problem = null);

/// <summary>Reads and sets a location's own Visit Frequency, Visit Duration and Cycle Start, for Sales Managers.</summary>
internal sealed class VisitPlanStore(
    OrderingDbContext db, LocationSetupStore setups, VisitDueStore visitDues, TimeProvider timeProvider)
{
    private readonly BusinessCalendar _calendar = new(timeProvider);

    /// <summary>Returns null when there is no such location.</summary>
    public async Task<VisitPlanDetails?> FindAsync(int locationId, CancellationToken cancellationToken = default)
    {
        var found = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new
            {
                Customer = new CustomerSummary(l.CustomerId, l.Customer.Name),
                Location = new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    l.PermanentClosures.Any(c => c.ReopenedAtUtc == null))
            })
            .SingleOrDefaultAsync(cancellationToken);
        return found is null
            ? null
            : new VisitPlanDetails(
                found.Customer,
                found.Location,
                _calendar.Today,
                await setups.ReadVisitsAsync(locationId, cancellationToken));
    }

    /// <summary>
    ///     Replaces all of it at once, where a null leaves that part to the location's profiles. Nothing is saved
    ///     unless the location still has the plan that the caller saw, so nobody's change is undone unseen. Saving what
    ///     is there already always works. The visits that are due follow the new plan at once.
    /// </summary>
    public Task<SetVisitPlanResult> SetAsync(
        int locationId,
        VisitPlan plan,
        VisitPlan replaces,
        string userId,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (!await db.Locations.AnyAsync(l => l.Id == locationId, cancellation))
                return new SetVisitPlanResult(SetVisitPlanStatus.LocationNotFound);

            LocationVisitPlan? row = await db.LocationVisitPlans
                .SingleOrDefaultAsync(p => p.LocationId == locationId, cancellation);
            VisitPlan saved = row is null ? VisitPlan.None : new VisitPlan(row.EveryWeeks, row.Minutes, row.CycleStart);
            if (plan == saved)
                return new SetVisitPlanResult(SetVisitPlanStatus.Saved);
            if (saved != replaces)
                return new SetVisitPlanResult(SetVisitPlanStatus.PlanChanged);
            if (VisitPlanRules.FindCycleStartProblem(
                    plan.CycleStart, plan.EveryWeeks, _calendar.Today, saved.CycleStart) is { } problem)
                return new SetVisitPlanResult(SetVisitPlanStatus.CycleStartNotAllowed, problem);

            if (plan == VisitPlan.None)
            {
                db.LocationVisitPlans.Remove(row!);
            }
            else
            {
                DateTimeOffset now = timeProvider.GetUtcNow();
                if (row is null)
                {
                    row = new LocationVisitPlan { LocationId = locationId, ChangedById = userId, ChangedAtUtc = now };
                    db.LocationVisitPlans.Add(row);
                }

                (row.EveryWeeks, row.Minutes, row.CycleStart) = (plan.EveryWeeks, plan.Minutes, plan.CycleStart);
                (row.ChangedById, row.ChangedAtUtc) = (userId, now);
            }

            await db.SaveChangesAsync(cancellation);
            await visitDues.UpdateAsync(locationId, cancellation);
            return new SetVisitPlanResult(SetVisitPlanStatus.Saved);
        }, cancellationToken);
}
