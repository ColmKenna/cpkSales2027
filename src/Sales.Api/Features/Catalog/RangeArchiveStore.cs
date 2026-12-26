using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>What happens to a range's products when it is archived. Retired ones are not counted.</summary>
/// <param name="Unavailable">How many are in no other active range, so that they can no longer be ordered.</param>
/// <param name="StayOnSale">How many are also in another active range.</param>
internal sealed record RangeArchiveImpact(int Unavailable, int StayOnSale);

/// <summary>What archiving a range would do.</summary>
/// <param name="OpenOrders">How many draft and pending orders have a product that becomes unavailable.</param>
/// <param name="Products">
///     The products that become unavailable, starting with those that the most locations stock. A very long list is cut.
/// </param>
internal sealed record RangeArchivePreview(
    RangeSummary Range, RangeArchiveImpact Impact, int OpenOrders, IReadOnlyList<UnavailableProduct> Products);

internal enum ArchiveRangeStatus
{
    Archived,
    NotFound,
    AlreadyArchived,

    /// <summary>Archiving the range would not affect as many products as the caller expects.</summary>
    ImpactChanged
}

internal readonly record struct PreviewRangeArchiveResult(
    ArchiveRangeStatus Status, RangeArchivePreview? Preview = null);

/// <param name="Range">The range as it is now. Null unless it was archived.</param>
internal readonly record struct ArchiveRangeResult(ArchiveRangeStatus Status, RangeSummary? Range = null);

/// <param name="WasArchived">False when the range was active already, so that nothing changed.</param>
/// <param name="BackOnSale">How many of its products were in no active range before, and can be ordered again.</param>
internal sealed record UnarchivedRange(int Id, string Name, bool WasArchived, int BackOnSale);

internal enum UnarchiveRangeStatus
{
    Active,
    NotFound,

    /// <summary>Another active range has taken the name since.</summary>
    DuplicateName
}

/// <param name="Range">Null unless the range is active now.</param>
internal readonly record struct UnarchiveRangeResult(UnarchiveRangeStatus Status, UnarchivedRange? Range = null);

/// <summary>Archives ranges, says first what that would take off sale, and makes them active again.</summary>
internal sealed class RangeArchiveStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>Says what archiving an active range would do. The status is Archived when it can be.</summary>
    public async Task<PreviewRangeArchiveResult> PreviewAsync(int rangeId, CancellationToken cancellationToken = default)
    {
        RangeSummary? range = await db.ProductRanges
            .Where(r => r.Id == rangeId)
            .Select(ProductRangeStore.Summary)
            .SingleOrDefaultAsync(cancellationToken);
        if (range is null)
            return new PreviewRangeArchiveResult(ArchiveRangeStatus.NotFound);
        if (range.IsArchived)
            return new PreviewRangeArchiveResult(ArchiveRangeStatus.AlreadyArchived);

        IQueryable<CatalogItem> leaving = OnlyIn(rangeId);
        return new PreviewRangeArchiveResult(
            ArchiveRangeStatus.Archived,
            new RangeArchivePreview(
                range,
                await ReadImpactAsync(rangeId, cancellationToken),
                await db.OpenOrders().CountAsync(
                    order => order.Lines.Any(line => leaving.Any(item => item.Id == line.ProductId)), cancellationToken),
                await db.ReadProductImpactAsync(leaving, timeProvider.GetUtcNow(), cancellationToken)));
    }

    /// <summary>
    ///     Archives a range, which takes the products that are in no other active range off sale. Changes nothing when
    ///     that would not affect as many products as expected. Orders that have the products keep them.
    /// </summary>
    public Task<ArchiveRangeResult> ArchiveAsync(
        int rangeId, RangeArchiveImpact expected, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                IQueryable<ProductRange> stored = db.ProductRanges.Where(r => r.Id == rangeId);
                RangeSummary? range = await stored.Select(ProductRangeStore.Summary).SingleOrDefaultAsync(cancellation);
                if (range is null)
                    return new ArchiveRangeResult(ArchiveRangeStatus.NotFound);
                if (range.IsArchived)
                    return new ArchiveRangeResult(ArchiveRangeStatus.AlreadyArchived);
                if (await ReadImpactAsync(rangeId, cancellation) != expected)
                    return new ArchiveRangeResult(ArchiveRangeStatus.ImpactChanged);

                await stored.ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, true), cancellation);
                return new ArchiveRangeResult(ArchiveRangeStatus.Archived, range with { IsArchived = true });
            },
            cancellationToken);

    /// <summary>
    ///     Makes a range active again with the products it was archived with, which puts them back on sale. Repeating it
    ///     changes nothing. Refuses when another active range has the name.
    /// </summary>
    public Task<UnarchiveRangeResult> UnarchiveAsync(int rangeId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                IQueryable<ProductRange> stored = db.ProductRanges.Where(r => r.Id == rangeId);
                ProductRange? range = await stored.AsNoTracking().SingleOrDefaultAsync(cancellation);
                if (range is null)
                    return new UnarchiveRangeResult(UnarchiveRangeStatus.NotFound);
                if (!range.IsArchived)
                    return new UnarchiveRangeResult(
                        UnarchiveRangeStatus.Active, new UnarchivedRange(range.Id, range.Name, false, 0));
                if (await db.ProductRanges.AnyAsync(
                        other => other.NormalizedName == range.NormalizedName && !other.IsArchived, cancellation))
                    return new UnarchiveRangeResult(UnarchiveRangeStatus.DuplicateName);

                // Counted once the range is active, because a product in run-out can have sold out meanwhile.
                await stored.ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, false), cancellation);
                IQueryable<CatalogItem> orderable = db.OrderableItems();
                int backOnSale = await OnlyIn(rangeId)
                    .CountAsync(item => orderable.Any(other => other.Id == item.Id), cancellation);
                return new UnarchiveRangeResult(
                    UnarchiveRangeStatus.Active, new UnarchivedRange(range.Id, range.Name, true, backOnSale));
            },
            cancellationToken);

    /// <summary>The products of a range that are in no other active range, without those that are retired.</summary>
    private IQueryable<CatalogItem> OnlyIn(int rangeId) =>
        db.CatalogItems.Where(item => item.MarkedAs != ProductAvailability.Unavailable &&
            db.RangeProducts.Any(link => link.RangeId == rangeId && link.ProductId == item.Id) &&
            !db.ProductRanges.Any(other => other.Id != rangeId && !other.IsArchived &&
                other.Products.Any(link => link.ProductId == item.Id)));

    private async Task<RangeArchiveImpact> ReadImpactAsync(int rangeId, CancellationToken cancellationToken)
    {
        // A retired product is unavailable already, whichever ranges it is in.
        int all = await db.CatalogItems.CountAsync(
            item => item.MarkedAs != ProductAvailability.Unavailable &&
                db.RangeProducts.Any(link => link.RangeId == rangeId && link.ProductId == item.Id),
            cancellationToken);
        int unavailable = await OnlyIn(rangeId).CountAsync(cancellationToken);
        return new RangeArchiveImpact(unavailable, all - unavailable);
    }
}
