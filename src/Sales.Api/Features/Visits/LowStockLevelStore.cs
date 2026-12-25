using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The count at or below which a location is low on a product, in the product's unit.</summary>
internal sealed record LowStockLevel(Guid ProductId, decimal Level, UnitOfMeasure Unit);

/// <summary>Reads what a rep's count is compared with. Whether a product is low stays the rep's own judgement.</summary>
internal sealed class LowStockLevelStore(LocationSetupStore setups, CoverageStore coverage, RepProductStore products)
{
    /// <summary>
    ///     Leaves out products that have no level at the location and those that the rep may not see. Returns null
    ///     when the rep has never owned the location. One who has can still correct a call there.
    /// </summary>
    public async Task<IReadOnlyList<LowStockLevel>?> ReadAsync(
        int locationId, string repId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        if (await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) == RepOwnership.Never)
            return null;

        List<Guid> visible = await products.VisibleTo(repId)
            .Where(item => productIds.Contains(item.Id))
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        return
        [
            .. (await setups.ReadThresholdsAsync(locationId, visible, cancellationToken))
                .Select(applied => new LowStockLevel(applied.ProductId, applied.Threshold.Value, applied.Unit))
        ];
    }
}
