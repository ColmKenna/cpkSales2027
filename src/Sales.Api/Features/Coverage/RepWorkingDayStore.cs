using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>How much fits in a rep's day.</summary>
/// <param name="Minutes">How long they work on a day.</param>
/// <param name="TravelMinutes">The Travel Allowance, which counts once for each visit.</param>
internal sealed record WorkingDay(int Minutes, int TravelMinutes)
{
    /// <summary>What applies to a rep until a manager sets something else.</summary>
    public static readonly WorkingDay Usual = new(WorkingDayRules.UsualMinutes, WorkingDayRules.UsualTravelMinutes);
}

/// <summary>Reads and sets each rep's Working Day and Travel Allowance. A change applies to all of their days.</summary>
internal sealed class RepWorkingDayStore(OrderingDbContext db, RepStore reps)
{
    /// <summary>Returns the Working Day of every rep for whom a manager has set one, by rep id.</summary>
    public Task<IReadOnlyDictionary<string, WorkingDay>> ListAsync(CancellationToken cancellationToken = default) =>
        ReadDaysAsync(db.Reps, cancellationToken);

    public Task<IReadOnlyDictionary<string, WorkingDay>> ListForAsync(
        string[] repIds, CancellationToken cancellationToken) =>
        ReadDaysAsync(db.Reps.Where(rep => repIds.Contains(rep.Id)), cancellationToken);

    private static async Task<IReadOnlyDictionary<string, WorkingDay>> ReadDaysAsync(
        IQueryable<Rep> reps, CancellationToken cancellationToken) =>
        await reps.AsNoTracking()
            .Where(rep => rep.WorkingDayMinutes != null && rep.TravelMinutes != null)
            .Select(rep => new { rep.Id, rep.WorkingDayMinutes, rep.TravelMinutes })
            .ToDictionaryAsync(
                rep => rep.Id,
                rep => new WorkingDay(rep.WorkingDayMinutes!.Value, rep.TravelMinutes!.Value),
                StringComparer.Ordinal,
                cancellationToken);

    /// <summary>Returns what applies to a rep.</summary>
    public async Task<WorkingDay> ReadAsync(string repId, CancellationToken cancellationToken = default) =>
        await db.Reps.AsNoTracking()
            .Where(rep => rep.Id == repId && rep.WorkingDayMinutes != null && rep.TravelMinutes != null)
            .Select(rep => new WorkingDay(rep.WorkingDayMinutes!.Value, rep.TravelMinutes!.Value))
            .SingleOrDefaultAsync(cancellationToken) ?? WorkingDay.Usual;

    /// <param name="workingDay">Already checked by <see cref="RepWorkingDayEndpoints" />.</param>
    public async Task SetAsync(StaffMember rep, WorkingDay workingDay, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        await db.Reps.Where(r => r.Id == rep.Id)
            .ExecuteUpdateAsync(
                r => r
                    .SetProperty(x => x.WorkingDayMinutes, workingDay.Minutes)
                    .SetProperty(x => x.TravelMinutes, workingDay.TravelMinutes),
                cancellationToken);
    }
}
