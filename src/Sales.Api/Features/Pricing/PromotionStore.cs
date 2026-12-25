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

internal enum AddPromotionStatus
{
    Added,

    /// <summary>One of the products does not exist, or the range does not or is archived.</summary>
    NotFound,

    /// <summary>A product is sold by another unit than the caller saw.</summary>
    UnitChanged,

    /// <summary>Nobody could order the reward's quantity, because of the product's minimum or step.</summary>
    RewardQuantityNotAllowed,

    /// <summary>The reward's price is not below its base price.</summary>
    RewardPriceNotLower,

    /// <summary>A promotion that runs now has the name.</summary>
    DuplicateName
}

internal readonly record struct AddPromotionResult(AddPromotionStatus Status, int? Id = null);

internal static class PromotionQueries
{
    /// <summary>Loads what <see cref="PromotionTerms.Of" /> needs.</summary>
    public static IQueryable<Promotion> WithNames(this IQueryable<Promotion> promotions) =>
        promotions.Include(p => p.TriggerProduct).Include(p => p.TriggerRange).Include(p => p.RewardProduct);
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
        var products = await db.CatalogItems.AsNoTracking()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new
            {
                item.Id, item.UnitPrice, Measure = new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)
            })
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        if (productIds.Any(productId => !products.ContainsKey(productId)) ||
            (added.TriggerRangeId is { } rangeId &&
             !await db.ProductRanges.AnyAsync(r => r.Id == rangeId && !r.IsArchived, cancellationToken)))
            return new AddPromotionResult(AddPromotionStatus.NotFound);

        var reward = products[added.RewardProductId];
        if (reward.Measure.Unit != added.RewardUnit ||
            (added.TriggerProductId is { } triggerId && products[triggerId].Measure.Unit != added.TriggerUnit))
            return new AddPromotionResult(AddPromotionStatus.UnitChanged);
        if (!reward.Measure.Allows(added.RewardQuantity))
            return new AddPromotionResult(AddPromotionStatus.RewardQuantityNotAllowed);
        if (added.RewardPrice >= reward.UnitPrice)
            return new AddPromotionResult(AddPromotionStatus.RewardPriceNotLower);

        string normalizedName = NameRules.Normalize(added.Name);
        IQueryable<Promotion> same = db.Promotions.Where(p => p.NormalizedName == normalizedName && p.EndedAtUtc == null);
        if (await same.AnyAsync(cancellationToken))
            return new AddPromotionResult(AddPromotionStatus.DuplicateName);

        var promotion = new Promotion
        {
            Name = added.Name,
            NormalizedName = normalizedName,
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
        };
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
