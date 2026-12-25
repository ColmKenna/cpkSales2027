using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>Reads and sets how far each rep may lower prices. A change applies to the rep's next request.</summary>
internal sealed class DiscountAllowanceStore(OrderingDbContext db, RepStore reps)
{
    /// <summary>Returns the % of every rep who has one, by rep id. The others cannot lower prices.</summary>
    public async Task<IReadOnlyDictionary<string, decimal>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Reps.AsNoTracking()
            .Where(rep => rep.DiscountPercent != 0m)
            .ToDictionaryAsync(rep => rep.Id, rep => rep.DiscountPercent, StringComparer.Ordinal, cancellationToken);

    /// <param name="percent">Already checked with <see cref="PriceTierRules.IsPercentOff" />.</param>
    public async Task SetAsync(StaffMember rep, decimal percent, CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);
        await db.Reps.Where(r => r.Id == rep.Id)
            .ExecuteUpdateAsync(r => r.SetProperty(x => x.DiscountPercent, percent), cancellationToken);
    }
}
