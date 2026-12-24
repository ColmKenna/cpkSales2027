using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record BasePriceEntry(decimal Price, DateTimeOffset? EffectiveFromUtc);

/// <summary>A product with every base price it has had, newest first.</summary>
internal sealed record ProductRecord(
    CatalogItemSummary Item, int? CategoryId, int? RestrictionGroupId, IReadOnlyList<BasePriceEntry> Prices);

internal enum ChangeBasePriceStatus
{
    Changed,
    NotFound,
    CurrentPriceChanged
}

internal readonly record struct ChangeBasePriceResult(ChangeBasePriceStatus Status, CatalogItemSummary? Item = null);

internal enum SetRestrictionGroupStatus
{
    Set,
    ProductNotFound,
    GroupNotAvailable
}

/// <summary>Reads one product for Head Office, and changes its base price and its restriction group.</summary>
internal sealed class ProductStore(OrderingDbContext db, TimeProvider timeProvider)
{
    public async Task<ProductRecord?> FindAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new
            {
                Item = new CatalogItemSummary(item.Id, item.Sku, item.Name, item.UnitPrice),
                item.CategoryId,
                item.RestrictionGroupId
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (product is null)
            return null;

        // Read in full, not in pages: one product's price changes a few times a year.
        List<BasePriceEntry> prices = await db.BasePrices.AsNoTracking()
            .Where(price => price.CatalogItemId == productId)
            .OrderByDescending(price => price.Id)
            .Select(price => new BasePriceEntry(price.Price, price.EffectiveFromUtc))
            .ToListAsync(cancellationToken);

        return new ProductRecord(product.Item, product.CategoryId, product.RestrictionGroupId, prices);
    }

    /// <summary>
    ///     Gives a product a new base price from this moment and keeps the old one in its history. Orders hold
    ///     their own copy of the price, so the ones already placed do not change. Sending the current price
    ///     again succeeds and adds nothing to the history.
    /// </summary>
    /// <param name="replacesPrice">The price the caller saw. Nothing changes when it is no longer current.</param>
    public async Task<ChangeBasePriceResult> ChangeBasePriceAsync(
        Guid productId, decimal price, decimal replacesPrice, CancellationToken cancellationToken = default)
    {
        CatalogItem? item = await db.CatalogItems.SingleOrDefaultAsync(i => i.Id == productId, cancellationToken);
        if (item is null)
            return new ChangeBasePriceResult(ChangeBasePriceStatus.NotFound);

        var changed = new ChangeBasePriceResult(
            ChangeBasePriceStatus.Changed, new CatalogItemSummary(item.Id, item.Sku, item.Name, price));
        if (item.UnitPrice == price)
            return changed;
        if (item.UnitPrice != replacesPrice)
            return new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged);

        item.UnitPrice = price;
        item.BasePrices.Add(new BasePrice { Price = price, EffectiveFromUtc = timeProvider.GetUtcNow() });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return changed;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request changed the price after it was read above. Saving over it would leave a history
            // whose last entry is not the current price.
            db.ChangeTracker.Clear();
            return new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged);
        }
    }

    /// <summary>
    ///     Puts a product in an active restriction group, or in none when the id is null. A product whose group
    ///     has been archived can stay in it.
    /// </summary>
    public async Task<SetRestrictionGroupStatus> SetRestrictionGroupAsync(
        Guid productId, int? groupId, CancellationToken cancellationToken = default)
    {
        // One statement checks the group and saves, so a group archived a moment earlier takes no new product.
        int saved = await db.CatalogItems
            .Where(item => item.Id == productId)
            .Where(item => groupId == null || db.RestrictionGroups.Any(
                g => g.Id == groupId && (!g.IsArchived || item.RestrictionGroupId == g.Id)))
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, groupId), cancellationToken);
        if (saved > 0)
            return SetRestrictionGroupStatus.Set;

        return await db.CatalogItems.AnyAsync(item => item.Id == productId, cancellationToken)
            ? SetRestrictionGroupStatus.GroupNotAvailable
            : SetRestrictionGroupStatus.ProductNotFound;
    }
}
