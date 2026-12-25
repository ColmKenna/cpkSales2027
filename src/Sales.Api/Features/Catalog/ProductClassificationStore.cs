using System.Data.Common;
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

    /// <summary>An entry is not in its list, or is archived and not one that the product already has.</summary>
    EntryNotAvailable
}

/// <summary>Reads and replaces a product's profile, attributes, brands and supplier.</summary>
internal sealed class ProductClassificationStore(OrderingDbContext db)
{
    internal const int AvailabilityBatchSize = 500;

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
    ///     The product can keep archived entries that it has, but takes no new ones.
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
                try
                {
                    return await ReplaceInTransactionAsync(productId, classification, cancellation);
                }
                catch (Exception exception) when (exception is DbException or DbUpdateException)
                {
                    // The foreign keys refuse an entry that is deleted after it was checked.
                    db.ChangeTracker.Clear();
                    if (await FindAsync(productId, cancellation) is { } own &&
                        !await AreAvailableAsync(classification, own, cancellation))
                        return SetClassificationStatus.EntryNotAvailable;
                    throw;
                }
            },
            cancellationToken);
    }

    private async Task<SetClassificationStatus> ReplaceInTransactionAsync(
        Guid productId, ProductClassification classification, CancellationToken cancellationToken)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        SetClassificationStatus status = await ReplaceAsync(productId, classification, cancellationToken);
        if (status == SetClassificationStatus.Set)
            await transaction.CommitAsync(cancellationToken);
        return status;
    }

    private async Task<SetClassificationStatus> ReplaceAsync(
        Guid productId, ProductClassification classification, CancellationToken cancellationToken)
    {
        // Changes nothing, but makes another request for the product wait until this one has finished, so that
        // what the product has is still true when it is saved below.
        int locked = await db.CatalogItems
            .Where(item => item.Id == productId)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.ProfileId, i => i.ProfileId), cancellationToken);
        if (locked == 0 || await FindAsync(productId, cancellationToken) is not { } own)
            return SetClassificationStatus.ProductNotFound;
        if (!await AreAvailableAsync(classification, own, cancellationToken))
            return SetClassificationStatus.EntryNotAvailable;

        await db.CatalogItems
            .Where(item => item.Id == productId)
            .ExecuteUpdateAsync(
                item => item
                    .SetProperty(i => i.ProfileId, classification.ProfileId)
                    .SetProperty(i => i.PrimaryBrandId, classification.PrimaryBrandId)
                    .SetProperty(i => i.SupplierId, classification.SupplierId),
                cancellationToken);

        await db.ProductAttributeLinks.Where(link => link.ProductId == productId).ExecuteDeleteAsync(cancellationToken);
        await db.AlternativeBrands.Where(link => link.ProductId == productId).ExecuteDeleteAsync(cancellationToken);
        db.AddRange(classification.AttributeIds.Select(
            id => new ProductAttributeLink { ProductId = productId, AttributeId = id }));
        db.AddRange(classification.AlternativeBrandIds.Select(
            id => new AlternativeBrand { ProductId = productId, BrandId = id }));
        await db.SaveChangesAsync(cancellationToken);
        return SetClassificationStatus.Set;
    }

    private async Task<bool> AreAvailableAsync(
        ProductClassification classification, ProductClassification own, CancellationToken cancellationToken)
    {
        return await ContainsAllAsync(db.ProductProfiles, [classification.ProfileId], [own.ProfileId]) &&
               await ContainsAllAsync(
                   db.ProductAttributes, [.. classification.AttributeIds], [.. own.AttributeIds]) &&
               await ContainsAllAsync(
                   db.Brands,
                   [classification.PrimaryBrandId, .. classification.AlternativeBrandIds],
                   [own.PrimaryBrandId, .. own.AlternativeBrandIds]) &&
               await ContainsAllAsync(db.Suppliers, [classification.SupplierId], [own.SupplierId]);

        // Only newly requested ids need checking: foreign keys with DeleteBehavior.Restrict keep owned entries valid,
        // and fixed-size batches stay within database parameter limits.
        async Task<bool> ContainsAllAsync(IQueryable<ProductListEntry> list, int?[] ids, int?[] ownIds)
        {
            HashSet<int> owned = [.. ownIds.OfType<int>()];
            int[] requested = [.. ids.OfType<int>().Where(id => !owned.Contains(id)).Distinct()];
            if (requested.Length == 0)
                return true;

            foreach (int[] batch in requested.Chunk(AvailabilityBatchSize))
            {
                int available = await list
                    .Where(entry => batch.Contains(entry.Id) && !entry.IsArchived)
                    .CountAsync(cancellationToken);
                if (available < batch.Length)
                    return false;
            }

            return true;
        }
    }
}
