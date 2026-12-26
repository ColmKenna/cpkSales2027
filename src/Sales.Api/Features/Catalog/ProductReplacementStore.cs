using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal enum LinkReplacementStatus
{
    Linked,
    NotFound,
    SameProduct,

    /// <summary>The replacement is replaced by the product already, and they cannot replace each other.</summary>
    LinkedTheOtherWay
}

/// <summary>Links products to the ones that replace them. One link shows at both of its ends.</summary>
internal sealed class ProductReplacementStore(OrderingDbContext db)
{
    /// <summary>Reads both ends: the products that replace this one, and those that it replaces.</summary>
    public async Task<ProductReplacements> FindAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        ILookup<Guid, LinkedProduct> replacedBy = await db.ReadReplacementsAsync(
            [productId], db.CatalogItems, cancellationToken);
        IQueryable<CatalogItem> listed = db.ListedItems();
        List<LinkedProduct> replaces = await db.CatalogItems
            .Where(item => db.ProductReplacements.Any(
                link => link.ReplacementId == productId && link.ProductId == item.Id))
            .OrderBy(item => item.Name)
            .ThenBy(item => item.Sku)
            .Select(item => new LinkedProduct(
                item.Id,
                item.Sku,
                item.Name,
                listed.Any(other => other.Id == item.Id) ? item.MarkedAs : ProductAvailability.Unavailable))
            .ToListAsync(cancellationToken);
        return new ProductReplacements([.. replacedBy[productId]], replaces);
    }

    /// <summary>Links a product to one that replaces it. Repeating it changes nothing.</summary>
    public Task<LinkReplacementStatus> LinkAsync(
        Guid productId, Guid replacementId, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                if (await db.CatalogItems.CountAsync(
                        item => item.Id == productId || item.Id == replacementId, cancellation) !=
                    (productId == replacementId ? 1 : 2))
                    return LinkReplacementStatus.NotFound;
                if (productId == replacementId)
                    return LinkReplacementStatus.SameProduct;
                if (await Link(replacementId, productId).AnyAsync(cancellation))
                    return LinkReplacementStatus.LinkedTheOtherWay;

                if (!await Link(productId, replacementId).AnyAsync(cancellation))
                {
                    db.ProductReplacements.Add(
                        new ProductReplacement { ProductId = productId, ReplacementId = replacementId });
                    await db.SaveChangesAsync(cancellation);
                }

                return LinkReplacementStatus.Linked;
            },
            cancellationToken);

    /// <summary>Removes a link. Returns false when there was none.</summary>
    public async Task<bool> UnlinkAsync(
        Guid productId, Guid replacementId, CancellationToken cancellationToken = default) =>
        await Link(productId, replacementId).ExecuteDeleteAsync(cancellationToken) > 0;

    private IQueryable<ProductReplacement> Link(Guid productId, Guid replacementId) =>
        db.ProductReplacements.Where(link => link.ProductId == productId && link.ReplacementId == replacementId);
}
