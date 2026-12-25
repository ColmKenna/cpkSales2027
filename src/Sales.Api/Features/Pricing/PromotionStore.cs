using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>A promotion that runs now.</summary>
internal sealed record RunningPromotion(int Id, PromotionTerms Terms);

/// <summary>
///     A Buy X Get Y promotion to create, already checked by <see cref="PromotionEndpoints" />. The units are those that
///     the caller saw. RewardPrice is zero for a free reward.
/// </summary>
internal sealed record NewPromotion(
    string Name,
    Guid? TriggerProductId,
    int? TriggerRangeId,
    decimal TriggerQuantity,
    UnitOfMeasure TriggerUnit,
    Guid RewardProductId,
    decimal RewardQuantity,
    UnitOfMeasure RewardUnit,
    decimal RewardPrice,
    int? MaxRepeats);

/// <summary>A product for a new bundle. The unit is the one that the caller saw.</summary>
internal sealed record NewBundleItem(Guid ProductId, decimal Quantity, UnitOfMeasure Unit);

internal enum AddPromotionStatus
{
    Added,

    /// <summary>One of the products does not exist, or the range does not or is archived.</summary>
    NotFound,

    /// <summary>A product is sold by another unit than the caller saw.</summary>
    UnitChanged,

    /// <summary>
    ///     Nobody could order the quantity of the reward or of a product in the bundle, because of its minimum or step.
    /// </summary>
    QuantityNotAllowed,

    /// <summary>The price of the reward or the bundle is not below what it costs at base prices.</summary>
    PriceNotLower,

    /// <summary>A promotion that runs now has the name.</summary>
    DuplicateName
}

internal readonly record struct AddPromotionResult(AddPromotionStatus Status, int? Id = null);

internal static class PromotionQueries
{
    /// <summary>Loads what <see cref="PromotionTerms.Of" /> needs.</summary>
    public static IQueryable<Promotion> WithNames(this IQueryable<Promotion> promotions) =>
        promotions
            .Include(p => ((BuyXGetYPromotion)p).TriggerProduct)
            .Include(p => ((BuyXGetYPromotion)p).TriggerRange)
            .Include(p => ((BuyXGetYPromotion)p).RewardProduct)
            .Include(p => ((BundlePromotion)p).Items).ThenInclude(item => item.Product);
}

/// <summary>
///     Creates, lists and ends promotions. Both changes count at once for drafts. A submitted order keeps what it has.
/// </summary>
internal sealed class PromotionStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>Lists the promotions that run now, by name.</summary>
    public async Task<IReadOnlyList<RunningPromotion>> ListAsync(CancellationToken cancellationToken = default) =>
    [
        .. (await db.Promotions.AsNoTracking().WithNames()
                .Where(p => p.EndedAtUtc == null)
                .OrderBy(p => p.NormalizedName)
                .ToListAsync(cancellationToken))
            .Select(p => new RunningPromotion(p.Id, PromotionTerms.Of(p)))
    ];

    public async Task<AddPromotionResult> AddAsync(NewPromotion added, CancellationToken cancellationToken = default)
    {
        Guid[] productIds = [added.RewardProductId, .. added.TriggerProductId is { } id ? [id] : Array.Empty<Guid>()];
        Dictionary<Guid, SoldProduct> products = await ReadProductsAsync(productIds, cancellationToken);
        if (productIds.Any(productId => !products.ContainsKey(productId)) ||
            (added.TriggerRangeId is { } rangeId &&
             !await db.ProductRanges.AnyAsync(r => r.Id == rangeId && !r.IsArchived, cancellationToken)))
            return new AddPromotionResult(AddPromotionStatus.NotFound);

        SoldProduct reward = products[added.RewardProductId];
        if (reward.Measure.Unit != added.RewardUnit ||
            (added.TriggerProductId is { } triggerId && products[triggerId].Measure.Unit != added.TriggerUnit))
            return new AddPromotionResult(AddPromotionStatus.UnitChanged);
        if (!reward.Measure.Allows(added.RewardQuantity))
            return new AddPromotionResult(AddPromotionStatus.QuantityNotAllowed);
        if (added.RewardPrice >= reward.UnitPrice)
            return new AddPromotionResult(AddPromotionStatus.PriceNotLower);

        return await InsertAsync(new BuyXGetYPromotion
        {
            Name = added.Name,
            NormalizedName = NameRules.Normalize(added.Name),
            TriggerProductId = added.TriggerProductId,
            TriggerRangeId = added.TriggerRangeId,
            TriggerQuantity = added.TriggerQuantity,
            TriggerUnit = added.TriggerUnit,
            RewardProductId = added.RewardProductId,
            RewardQuantity = added.RewardQuantity,
            RewardUnit = added.RewardUnit,
            RewardPrice = added.RewardPrice,
            MaxRepeats = added.MaxRepeats,
            CreatedAtUtc = timeProvider.GetUtcNow()
        }, cancellationToken);
    }

    /// <summary>Creates a bundle of different products, already checked by <see cref="PromotionEndpoints" />.</summary>
    /// <param name="price">What one set costs, without tax.</param>
    public async Task<AddPromotionResult> AddBundleAsync(
        string name, decimal price, IReadOnlyCollection<NewBundleItem> items, CancellationToken cancellationToken = default)
    {
        Dictionary<Guid, SoldProduct> products =
            await ReadProductsAsync([.. items.Select(item => item.ProductId)], cancellationToken);
        if (products.Count != items.Count)
            return new AddPromotionResult(AddPromotionStatus.NotFound);
        if (items.Any(item => products[item.ProductId].Measure.Unit != item.Unit))
            return new AddPromotionResult(AddPromotionStatus.UnitChanged);
        if (items.Any(item => !products[item.ProductId].Measure.Allows(item.Quantity)))
            return new AddPromotionResult(AddPromotionStatus.QuantityNotAllowed);
        if (price >= items.Sum(item => Quantities.Cost(item.Quantity, products[item.ProductId].UnitPrice)))
            return new AddPromotionResult(AddPromotionStatus.PriceNotLower);

        return await InsertAsync(new BundlePromotion
        {
            Name = name,
            NormalizedName = NameRules.Normalize(name),
            BundlePrice = price,
            Items =
            [
                .. items.Select(item => new BundleItem
                {
                    ProductId = item.ProductId, Quantity = item.Quantity, Unit = item.Unit
                })
            ],
            CreatedAtUtc = timeProvider.GetUtcNow()
        }, cancellationToken);
    }

    private sealed record SoldProduct(Guid Id, decimal UnitPrice, ProductMeasure Measure);

    private Task<Dictionary<Guid, SoldProduct>> ReadProductsAsync(Guid[] productIds, CancellationToken cancellationToken) =>
        db.CatalogItems.AsNoTracking()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new SoldProduct(
                item.Id, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToDictionaryAsync(item => item.Id, cancellationToken);

    /// <summary>Adds a promotion unless one that runs now has its name.</summary>
    private async Task<AddPromotionResult> InsertAsync(Promotion promotion, CancellationToken cancellationToken)
    {
        IQueryable<Promotion> same =
            db.Promotions.Where(p => p.NormalizedName == promotion.NormalizedName && p.EndedAtUtc == null);
        if (await same.AnyAsync(cancellationToken))
            return new AddPromotionResult(AddPromotionStatus.DuplicateName);

        return await db.TryInsertAsync(promotion, () => same.AnyAsync(cancellationToken), cancellationToken)
            ? new AddPromotionResult(AddPromotionStatus.Added, promotion.Id)
            : new AddPromotionResult(AddPromotionStatus.DuplicateName);
    }

    /// <summary>Ends a promotion now. Doing it again keeps the first time. Returns false when there is none.</summary>
    public async Task<bool> EndAsync(int promotionId, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        return await db.Promotions.Where(p => p.Id == promotionId && p.EndedAtUtc == null)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.EndedAtUtc, now), cancellationToken) > 0 ||
            await db.Promotions.AnyAsync(p => p.Id == promotionId, cancellationToken);
    }
}
