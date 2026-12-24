using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record RangeSummary(int Id, string Name, int ProductCount);

/// <param name="HasProduct">Whether the product asked about is in the range.</param>
internal sealed record ProductRangeChoice(int Id, string Name, bool HasProduct);

/// <summary>How many of the products were not in the range before.</summary>
internal sealed record AddedToRange(int Id, string Name, int Added);

internal enum ChangeRangeStatus
{
    Done,
    NotFound,
    DuplicateName,
    UnknownProduct
}

internal readonly record struct CreateRangeResult(ChangeRangeStatus Status, RangeSummary? Range = null);

internal readonly record struct AddToRangeResult(ChangeRangeStatus Status, AddedToRange? Range = null);

/// <summary>
///     Lists, creates and copies ranges, and adds products to them. A name is unique, ignoring case, among active
///     ranges.
/// </summary>
internal sealed class ProductRangeStore(OrderingDbContext db)
{
    // Read in full, not in pages: a business has a few ranges for each season.
    public async Task<IReadOnlyList<RangeSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        await Summaries(db.ProductRanges.Where(range => !range.IsArchived).OrderBy(range => range.NormalizedName))
            .ToListAsync(cancellationToken);

    /// <summary>Lists every active range, and says which of them the product is in.</summary>
    public async Task<IReadOnlyList<ProductRangeChoice>> ListForProductAsync(
        Guid productId, CancellationToken cancellationToken = default) =>
        await db.ProductRanges
            .Where(range => !range.IsArchived)
            .OrderBy(range => range.NormalizedName)
            .Select(range => new ProductRangeChoice(
                range.Id, range.Name, range.Products.Any(link => link.ProductId == productId)))
            .ToListAsync(cancellationToken);

    /// <summary>Returns null when there is no active range with the id.</summary>
    public Task<RangeSummary?> FindAsync(int rangeId, CancellationToken cancellationToken = default) =>
        Summaries(db.ProductRanges.Where(range => range.Id == rangeId && !range.IsArchived))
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

    private async Task<bool> AllExistAsync(IReadOnlySet<Guid> productIds, CancellationToken cancellationToken) =>
        await db.CatalogItems.CountAsync(item => productIds.Contains(item.Id), cancellationToken) == productIds.Count;

    private static IQueryable<RangeSummary> Summaries(IQueryable<ProductRange> ranges) =>
        ranges.Select(range => new RangeSummary(range.Id, range.Name, range.Products.Count));
}
