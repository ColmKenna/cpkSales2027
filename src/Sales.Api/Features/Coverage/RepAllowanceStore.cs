using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>What a rep may do for a customer without asking anyone. Both are 0 until a manager sets them.</summary>
/// <param name="DiscountPercent">How many % they may take off a price.</param>
/// <param name="FreePerMonth">How much they may give free of charge in a calendar month.</param>
internal readonly record struct Allowances(decimal DiscountPercent, int FreePerMonth);

/// <summary>Reads and sets what each rep may do by themselves. A change applies to the rep's next request.</summary>
internal sealed class RepAllowanceStore(OrderingDbContext db, RepStore reps)
{
    /// <summary>Returns the allowances of every rep who has any, by rep id.</summary>
    public async Task<IReadOnlyDictionary<string, Allowances>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Reps.AsNoTracking()
            .Where(rep => rep.DiscountPercent != 0m || rep.FreePerMonth != 0)
            .ToDictionaryAsync(
                rep => rep.Id,
                rep => new Allowances(rep.DiscountPercent, rep.FreePerMonth),
                StringComparer.Ordinal,
                cancellationToken);

    /// <param name="allowances">Already checked by <see cref="RepAllowanceEndpoints" />.</param>
    public async Task SetAsync(StaffMember rep, Allowances allowances, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        await db.Reps.Where(r => r.Id == rep.Id)
            .ExecuteUpdateAsync(
                r => r
                    .SetProperty(x => x.DiscountPercent, allowances.DiscountPercent)
                    .SetProperty(x => x.FreePerMonth, allowances.FreePerMonth),
                cancellationToken);
    }
}
