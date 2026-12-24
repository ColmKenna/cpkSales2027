using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>What Head Office has recorded about a product besides how it is sold. Every part is optional.</summary>
internal sealed record ProductClassification(
    int? ProfileId,
    IReadOnlyList<int> AttributeIds,
    int? PrimaryBrandId,
    IReadOnlyList<int> AlternativeBrandIds,
    int? SupplierId);

internal enum SetClassificationStatus
{
    Set,
    ProductNotFound,
    EntryNotFound
}

/// <summary>Reads and replaces a product's profile, attributes, brands and supplier.</summary>
internal sealed class ProductClassificationStore(OrderingDbContext db)
{
    public Task<ProductClassification?> FindAsync(Guid productId, CancellationToken cancellationToken = default) =>
        db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new ProductClassification(
                item.ProfileId,
                db.ProductAttributeLinks.Where(link => link.ProductId == item.Id)
                    .OrderBy(link => link.AttributeId).Select(link => link.AttributeId).ToList(),
                item.PrimaryBrandId,
                db.AlternativeBrands.Where(link => link.ProductId == item.Id)
                    .OrderBy(link => link.BrandId).Select(link => link.BrandId).ToList(),
                item.SupplierId))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    ///     Replaces all of it at once, so that brands saved by two people at the same moment are one person's choice
    ///     and never a mixture. The brands must satisfy <see cref="BrandRules" />, and no id may be repeated.
    /// </summary>
    public Task<SetClassificationStatus> SetAsync(
        Guid productId, ProductClassification classification, CancellationToken cancellationToken = default)
    {
        // A connection that retries does not allow a transaction outside its own strategy.
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            async cancellation =>
            {
                // An earlier attempt may have left its rows behind.
                db.ChangeTracker.Clear();
                await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellation);
                SetClassificationStatus status = await ReplaceAsync(productId, classification, cancellation);
                if (status == SetClassificationStatus.Set)
                    await transaction.CommitAsync(cancellation);
                return status;
            },
            cancellationToken);
    }

    private async Task<SetClassificationStatus> ReplaceAsync(
        Guid productId, ProductClassification classification, CancellationToken cancellationToken)
    {
        if (!await EntriesExistAsync(classification, cancellationToken))
            return await db.CatalogItems.AnyAsync(item => item.Id == productId, cancellationToken)
                ? SetClassificationStatus.EntryNotFound
                : SetClassificationStatus.ProductNotFound;

        // Updating the product first makes another request for it wait until this one has finished.
        int saved = await db.CatalogItems
            .Where(item => item.Id == productId)
            .ExecuteUpdateAsync(
                item => item
                    .SetProperty(i => i.ProfileId, classification.ProfileId)
                    .SetProperty(i => i.PrimaryBrandId, classification.PrimaryBrandId)
                    .SetProperty(i => i.SupplierId, classification.SupplierId),
                cancellationToken);
        if (saved == 0)
            return SetClassificationStatus.ProductNotFound;

        await db.ProductAttributeLinks.Where(link => link.ProductId == productId).ExecuteDeleteAsync(cancellationToken);
        await db.AlternativeBrands.Where(link => link.ProductId == productId).ExecuteDeleteAsync(cancellationToken);
        db.AddRange(classification.AttributeIds.Select(
            id => new ProductAttributeLink { ProductId = productId, AttributeId = id }));
        db.AddRange(classification.AlternativeBrandIds.Select(
            id => new AlternativeBrand { ProductId = productId, BrandId = id }));
        await db.SaveChangesAsync(cancellationToken);
        return SetClassificationStatus.Set;
    }

    private async Task<bool> EntriesExistAsync(
        ProductClassification classification, CancellationToken cancellationToken)
    {
        return await ContainsAllAsync(db.ProductProfiles, [classification.ProfileId]) &&
               await ContainsAllAsync(db.ProductAttributes, [.. classification.AttributeIds]) &&
               await ContainsAllAsync(
                   db.Brands, [classification.PrimaryBrandId, .. classification.AlternativeBrandIds]) &&
               await ContainsAllAsync(db.Suppliers, [classification.SupplierId]);

        // Compared here and not in the query, so that the size of a request does not matter to the database.
        async Task<bool> ContainsAllAsync(IQueryable<ProductListEntry> list, int?[] ids)
        {
            int[] chosen = [.. ids.OfType<int>()];
            return chosen.Length == 0 ||
                   !chosen.Except(await list.Select(entry => entry.Id).ToListAsync(cancellationToken)).Any();
        }
    }
}
