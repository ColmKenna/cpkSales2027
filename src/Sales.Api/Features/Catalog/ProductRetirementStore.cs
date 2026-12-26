using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>What retiring a product would do.</summary>
/// <param name="Ranges">The names of the active ranges that it is in, and stays in.</param>
internal sealed record ProductRetirementPreview(UnavailableProduct Product, IReadOnlyList<string> Ranges);

internal enum RetireProductStatus
{
    Retired,
    NotFound,
    AlreadyRetired
}

/// <param name="Preview">Null unless the product can be retired.</param>
internal readonly record struct PreviewRetirementResult(
    RetireProductStatus Status, ProductRetirementPreview? Preview = null);

/// <summary>
///     Retires a product, which makes it unavailable whatever ranges it is in, and says first who that affects.
///     Marking it as something else with <see cref="ProductStore.MarkAsync" /> brings it back.
/// </summary>
internal sealed class ProductRetirementStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>Says what retiring a product would do. The status is Retired when it can be.</summary>
    public async Task<PreviewRetirementResult> PreviewAsync(
        Guid productId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<UnavailableProduct> impact = await db.ReadProductImpactAsync(
            NotRetired(productId), timeProvider.GetUtcNow(), cancellationToken);
        if (impact.Count == 0)
            return new PreviewRetirementResult(await ReadRefusalAsync(productId, cancellationToken));

        List<string> ranges = await db.ProductRanges
            .Where(range => !range.IsArchived && range.Products.Any(link => link.ProductId == productId))
            .OrderBy(range => range.NormalizedName)
            .Select(range => range.Name)
            .ToListAsync(cancellationToken);
        return new PreviewRetirementResult(
            RetireProductStatus.Retired, new ProductRetirementPreview(impact[0], ranges));
    }

    /// <summary>
    ///     Retires a product at once and ends its run-out. It stays in its ranges, and orders that have it keep it.
    /// </summary>
    public async Task<RetireProductStatus> RetireAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        int retired = await NotRetired(productId)
            .ExecuteUpdateAsync(
                item => item
                    .SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable)
                    .SetProperty(i => i.ExpectedBack, (DateOnly?)null)
                    .SetProperty(i => i.RunOutQuantity, (decimal?)null)
                    .SetProperty(i => i.RunOutSinceUtc, (DateTimeOffset?)null),
                cancellationToken);
        return retired > 0 ? RetireProductStatus.Retired : await ReadRefusalAsync(productId, cancellationToken);
    }

    /// <summary>The product, unless it is retired already. One that has left its ranges can still be retired.</summary>
    private IQueryable<CatalogItem> NotRetired(Guid productId) =>
        db.CatalogItems.Where(item => item.Id == productId && item.MarkedAs != ProductAvailability.Unavailable);

    private async Task<RetireProductStatus> ReadRefusalAsync(Guid productId, CancellationToken cancellationToken) =>
        await db.CatalogItems.AnyAsync(item => item.Id == productId, cancellationToken)
            ? RetireProductStatus.AlreadyRetired
            : RetireProductStatus.NotFound;
}
