using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record RangeSummary(int Id, string Name, int ProductCount, bool IsArchived = false);

/// <param name="Available">How many of its products can be ordered now, through this range or in any other way.</param>
internal sealed record RangeAvailability(RangeSummary Range, int Available);

/// <param name="HasProduct">Whether the product asked about is in the range.</param>
internal sealed record ProductRangeChoice(int Id, string Name, bool HasProduct);

/// <summary>How many of the products were not in the range before.</summary>
internal sealed record AddedToRange(int Id, string Name, int Added);

/// <param name="WasRemoved">False when the product was not in the range.</param>
/// <param name="IsUnavailable">Whether the product cannot be ordered now, because it is in no active range or is retired.</param>
internal sealed record RemovedFromRange(int Id, string Name, bool WasRemoved, bool IsUnavailable);

internal enum ChangeRangeStatus
{
    Done,
    NotFound,
    DuplicateName,
    UnknownProduct,

    /// <summary>The product is in no other active range, and the caller has not accepted that it becomes unavailable.</summary>
    WouldBecomeUnavailable
}

internal readonly record struct CreateRangeResult(ChangeRangeStatus Status, RangeSummary? Range = null);

internal readonly record struct AddToRangeResult(ChangeRangeStatus Status, AddedToRange? Range = null);

internal readonly record struct RemoveFromRangeResult(ChangeRangeStatus Status, RemovedFromRange? Range = null);

/// <summary>
///     Lists, creates and copies ranges, and adds products to them or removes them. A name is unique, ignoring case, among active
///     ranges.
/// </summary>
internal sealed class ProductRangeStore(OrderingDbContext db)
{
    /// <summary>Selects what every list and page shows of a range.</summary>
    public static readonly Expression<Func<ProductRange, RangeSummary>> Summary =
        range => new RangeSummary(range.Id, range.Name, range.Products.Count, range.IsArchived);

    /// <summary>Lists either the active ranges or the archived ones by name, with how many of their products can be ordered.</summary>
    // Read in full, not in pages: a business has a few ranges for each season.
    public async Task<IReadOnlyList<RangeAvailability>> ListAsync(
        bool archived = false, CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> orderable = db.OrderableItems();

        // Archived ranges can share a name, so the newest of them comes first.
        return await db.ProductRanges
            .Where(range => range.IsArchived == archived)
            .OrderBy(range => range.NormalizedName)
            .ThenByDescending(range => range.Id)
            .Select(range => new RangeAvailability(
                new RangeSummary(range.Id, range.Name, range.Products.Count, range.IsArchived),
                range.Products.Count(link => orderable.Any(item => item.Id == link.ProductId))))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Lists every active range, and says which of them the product is in.</summary>
    public async Task<IReadOnlyList<ProductRangeChoice>> ListForProductAsync(
        Guid productId, CancellationToken cancellationToken = default) =>
        await db.ProductRanges
            .Where(range => !range.IsArchived)
            .OrderBy(range => range.NormalizedName)
            .Select(range => new ProductRangeChoice(
                range.Id, range.Name, range.Products.Any(link => link.ProductId == productId)))
            .ToListAsync(cancellationToken);

    /// <summary>Finds a range, active or archived. Returns null when there is none with the id.</summary>
    public Task<RangeSummary?> FindAsync(int rangeId, CancellationToken cancellationToken = default) =>
        db.ProductRanges.Where(range => range.Id == rangeId).Select(Summary)
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Creates an active range together with its products, or nothing at all.</summary>
    public async Task<CreateRangeResult> CreateAsync(
        string name, IReadOnlySet<Guid> productIds, CancellationToken cancellationToken = default)
    {
        if (!await AllExistAsync(productIds, cancellationToken))
            return new CreateRangeResult(ChangeRangeStatus.UnknownProduct);

        return await InsertAsync(name, productIds, cancellationToken);
    }

    /// <summary>
    ///     Creates an active range with the products that another one has now. The other one may be archived, and is
    ///     not changed. The two are not linked, so a later change to either leaves the other as it is.
    /// </summary>
    public async Task<CreateRangeResult> CopyAsync(
        int sourceId, string name, CancellationToken cancellationToken = default)
    {
        List<Guid>? productIds = await db.ProductRanges.AsNoTracking()
            .Where(range => range.Id == sourceId)
            .Select(range => range.Products.Select(link => link.ProductId).ToList())
            .SingleOrDefaultAsync(cancellationToken);
        return productIds is null
            ? new CreateRangeResult(ChangeRangeStatus.NotFound)
            : await InsertAsync(name, productIds, cancellationToken);
    }

    private async Task<CreateRangeResult> InsertAsync(
        string name, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        var range = new ProductRange
        {
            Name = name,
            NormalizedName = NameRules.Normalize(name),
            Products = [.. productIds.Select(id => new RangeProduct { ProductId = id })]
        };
        bool added = await db.TryInsertAsync(
            range,
            () => db.ProductRanges.AnyAsync(
                other => other.NormalizedName == range.NormalizedName && !other.IsArchived, cancellationToken),
            cancellationToken);
        return added
            ? new CreateRangeResult(ChangeRangeStatus.Done, new RangeSummary(range.Id, range.Name, productIds.Count))
            : new CreateRangeResult(ChangeRangeStatus.DuplicateName);
    }

    /// <summary>Adds products to an active range. Those that are in it already stay as they are.</summary>
    public Task<AddToRangeResult> AddProductsAsync(
        int rangeId, IReadOnlySet<Guid> productIds, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                ProductRange? range = await db.ProductRanges.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.Id == rangeId && !r.IsArchived, cancellation);
                if (range is null)
                    return new AddToRangeResult(ChangeRangeStatus.NotFound);
                if (!await AllExistAsync(productIds, cancellation))
                    return new AddToRangeResult(ChangeRangeStatus.UnknownProduct);

                List<Guid> present = await db.RangeProducts
                    .Where(link => link.RangeId == rangeId && productIds.Contains(link.ProductId))
                    .Select(link => link.ProductId)
                    .ToListAsync(cancellation);
                RangeProduct[] added =
                [
                    .. productIds.Except(present).Select(id => new RangeProduct { RangeId = rangeId, ProductId = id })
                ];
                db.RangeProducts.AddRange(added);
                await db.SaveChangesAsync(cancellation);
                return new AddToRangeResult(
                    ChangeRangeStatus.Done, new AddedToRange(range.Id, range.Name, added.Length));
            },
            cancellationToken);

    /// <summary>
    ///     Takes a product out of an active range. A product that is then in no active range can no longer be ordered,
    ///     so nothing changes unless the caller allows that. Orders that have the product keep it.
    /// </summary>
    /// <param name="allowUnavailable">Whether the product may become unavailable.</param>
    public Task<RemoveFromRangeResult> RemoveProductAsync(
        int rangeId, Guid productId, bool allowUnavailable, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                ProductRange? range = await db.ProductRanges.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.Id == rangeId && !r.IsArchived, cancellation);
                if (range is null)
                    return new RemoveFromRangeResult(ChangeRangeStatus.NotFound);

                IQueryable<RangeProduct> link = db.RangeProducts
                    .Where(l => l.RangeId == rangeId && l.ProductId == productId);
                if (!await link.AnyAsync(cancellation))
                    return new RemoveFromRangeResult(
                        ChangeRangeStatus.Done, new RemovedFromRange(range.Id, range.Name, false, false));

                bool isLast = !await db.ProductRanges.AnyAsync(
                    other => other.Id != rangeId && !other.IsArchived &&
                        other.Products.Any(l => l.ProductId == productId), cancellation);
                bool isRetired = await db.CatalogItems.AnyAsync(
                    item => item.Id == productId && item.MarkedAs == ProductAvailability.Unavailable, cancellation);
                if (isLast && !isRetired && !allowUnavailable)
                    return new RemoveFromRangeResult(ChangeRangeStatus.WouldBecomeUnavailable);

                await link.ExecuteDeleteAsync(cancellation);
                await db.CatalogItems.Where(item => item.Id == productId)
                    .ExecuteUpdateAsync(item => item.SetProperty(i => i.HasLeftRange, true), cancellation);
                return new RemoveFromRangeResult(
                    ChangeRangeStatus.Done, new RemovedFromRange(range.Id, range.Name, true, isLast || isRetired));
            },
            cancellationToken);

    private async Task<bool> AllExistAsync(IReadOnlySet<Guid> productIds, CancellationToken cancellationToken) =>
        await db.CatalogItems.CountAsync(item => productIds.Contains(item.Id), cancellationToken) == productIds.Count;
}
