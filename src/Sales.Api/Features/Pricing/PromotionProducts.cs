using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>Why no order can earn a promotion now.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PromotionObstacleReason>))]
internal enum PromotionObstacleReason
{
    /// <summary>It needs products that cannot be ordered now.</summary>
    ProductsUnavailable,

    /// <summary>It needs products that are sold by another unit than when it was created.</summary>
    UnitChanged,

    /// <summary>The range to buy from is archived.</summary>
    RangeArchived,

    /// <summary>Any of several products would do, but none of them can be ordered now.</summary>
    NothingAvailable
}

/// <param name="Products">The products that are the reason, by name. Empty when it is all of them, or the range.</param>
internal sealed record PromotionObstacle(PromotionObstacleReason Reason, IReadOnlyList<ObstacleProduct> Products);

internal sealed record ObstacleProduct(Guid Id, string Name);

/// <param name="Count">
///     How many products can count towards it, with the reward. Null for a promotion on whole orders.
/// </param>
/// <param name="Obstacle">Why no order can earn it now, or null.</param>
internal sealed record PromotionProductState(int? Count, PromotionObstacle? Obstacle);

/// <summary>
///     Works out for promotions how many products they are on, and whether an order can earn them with what can be ordered
///     now. It follows what <see cref="Visits.OrderOffers" /> counts. A product that some reps may not see can be ordered
///     by others, so it is no obstacle.
/// </summary>
internal sealed class PromotionProducts(OrderingDbContext db)
{
    // Orderable is never more than Count.
    private readonly record struct Members(int Count, int Orderable);

    /// <param name="promotions">Loaded <see cref="PromotionQueries.WithNames">with names</see>.</param>
    /// <returns>The state of each promotion, by id.</returns>
    public async Task<IReadOnlyDictionary<int, PromotionProductState>> ReadAsync(
        IReadOnlyCollection<Promotion> promotions, CancellationToken cancellationToken = default)
    {
        Guid[] namedIds = [.. promotions.SelectMany(p => p.NamedProductIds).Distinct()];
        HashSet<Guid> orderable = namedIds.Length == 0
            ? []
            : [.. await db.OrderableItems().Where(item => namedIds.Contains(item.Id)).Select(item => item.Id)
                .ToListAsync(cancellationToken)];

        BuyXGetYPromotion[] onRanges = [.. promotions.OfType<BuyXGetYPromotion>().Where(p => p.TriggerRangeId is not null)];
        MixAndMatchPromotion[] mixes = [.. promotions.OfType<MixAndMatchPromotion>()];
        Dictionary<int, Members> ranges = await ReadRangesAsync(
            [.. onRanges.Select(p => p.TriggerRangeId).Concat(mixes.Select(p => p.RangeId)).OfType<int>().Distinct()],
            cancellationToken);
        Dictionary<int, Members> categories = await ReadCategoriesAsync(
            [.. mixes.Select(p => p.CategoryId).OfType<int>().Distinct()], cancellationToken);

        HashSet<(int RangeId, Guid ProductId)> rewardsInRange = await ReadRewardsInRangeAsync(onRanges, cancellationToken);

        return promotions.ToDictionary(p => p.Id, p => p switch
        {
            BuyXGetYPromotion offer => DescribeOffer(offer),
            BundlePromotion bundle => new PromotionProductState(
                bundle.Items.Count, FindObstacle([.. bundle.Items.Select(item => (item.Product, item.Unit))])),
            MixAndMatchPromotion mix => DescribeMix(mix),
            SpendThresholdPromotion => new PromotionProductState(null, null),
            _ => throw new NotSupportedException($"{p.GetType().Name} says nothing about its products.")
        });

        PromotionProductState DescribeOffer(BuyXGetYPromotion offer)
        {
            (CatalogItem, UnitOfMeasure) reward = (offer.RewardProduct, offer.RewardUnit);
            if (offer.TriggerProduct is { } bought)
                return new PromotionProductState(
                    bought.Id == offer.RewardProductId ? 1 : 2,
                    FindObstacle([(bought, offer.TriggerUnit), reward]));

            Members members = ranges[offer.TriggerRangeId!.Value];

            // A reward from the range itself is not one more product, unless it is sold by measure and so doesn't count there.
            bool isCounted = offer.RewardProduct.Unit == UnitOfMeasure.Each &&
                rewardsInRange.Contains((offer.TriggerRangeId.Value, offer.RewardProductId));
            return new PromotionProductState(
                members.Count + (isCounted ? 0 : 1),
                offer.TriggerRange!.IsArchived ? new PromotionObstacle(PromotionObstacleReason.RangeArchived, [])
                : FindObstacle([reward]) ?? NothingAvailableIn(members));
        }

        PromotionProductState DescribeMix(MixAndMatchPromotion mix)
        {
            Members members = mix.RangeId is { } range ? ranges[range]
                : mix.CategoryId is { } category ? categories[category]
                : new Members(mix.Products.Count, mix.Products.Count(
                    listed => listed.Product.Unit == UnitOfMeasure.Each && orderable.Contains(listed.ProductId)));
            return new PromotionProductState(
                members.Count,
                mix.Range is { IsArchived: true } ? new PromotionObstacle(PromotionObstacleReason.RangeArchived, [])
                : NothingAvailableIn(members));
        }

        static PromotionObstacle? NothingAvailableIn(Members members) =>
            members.Orderable == 0 ? new PromotionObstacle(PromotionObstacleReason.NothingAvailable, []) : null;

        // Every one of these is needed, in the unit that the promotion has.
        PromotionObstacle? FindObstacle((CatalogItem Product, UnitOfMeasure Unit)[] needed) =>
            NameThose(PromotionObstacleReason.ProductsUnavailable, needed.Where(need => !orderable.Contains(need.Product.Id))) ??
            NameThose(PromotionObstacleReason.UnitChanged, needed.Where(need => need.Product.Unit != need.Unit));

        static PromotionObstacle? NameThose(
            PromotionObstacleReason reason, IEnumerable<(CatalogItem Product, UnitOfMeasure Unit)> found)
        {
            ObstacleProduct[] products =
            [
                .. found.Select(need => need.Product).DistinctBy(product => product.Id)
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
                    .Select(product => new ObstacleProduct(product.Id, product.Name))
            ];
            return products.Length == 0 ? null : new PromotionObstacle(reason, products);
        }
    }

    /// <summary>Finds the rewards that are in the range to buy from.</summary>
    private async Task<HashSet<(int RangeId, Guid ProductId)>> ReadRewardsInRangeAsync(
        BuyXGetYPromotion[] onRanges, CancellationToken cancellationToken)
    {
        if (onRanges.Length == 0)
            return [];

        int[] rangeIds = [.. onRanges.Select(p => p.TriggerRangeId!.Value).Distinct()];
        Guid[] rewardIds = [.. onRanges.Select(p => p.RewardProductId).Distinct()];
        var links = await db.RangeProducts.AsNoTracking()
            .Where(link => rangeIds.Contains(link.RangeId) && rewardIds.Contains(link.ProductId))
            .Select(link => new { link.RangeId, link.ProductId })
            .ToListAsync(cancellationToken);
        return [.. links.Select(link => (link.RangeId, link.ProductId))];
    }

    /// <summary>Counts the products in each range that are sold as Each. Others don't count towards a promotion on it.</summary>
    private async Task<Dictionary<int, Members>> ReadRangesAsync(int[] rangeIds, CancellationToken cancellationToken)
    {
        if (rangeIds.Length == 0)
            return [];

        IQueryable<CatalogItem> sold = db.CatalogItems.Where(item => item.Unit == UnitOfMeasure.Each);
        IQueryable<CatalogItem> orderable = db.OrderableItems().Where(item => item.Unit == UnitOfMeasure.Each);
        return await db.ProductRanges.AsNoTracking()
            .Where(range => rangeIds.Contains(range.Id))
            .Select(range => new
            {
                range.Id,
                Count = range.Products.Count(link => sold.Any(item => item.Id == link.ProductId)),
                Orderable = range.Products.Count(link => orderable.Any(item => item.Id == link.ProductId))
            })
            .ToDictionaryAsync(range => range.Id, range => new Members(range.Count, range.Orderable), cancellationToken);
    }

    /// <summary>Counts the products in and beneath each category that are sold as Each.</summary>
    private async Task<Dictionary<int, Members>> ReadCategoriesAsync(int[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
            return [];

        CategoryTree tree = await new CategoryStore(db).LoadTreeAsync(cancellationToken);
        Dictionary<int, int[]> beneath = ids.ToDictionary(
            id => id, id => tree.WithDescendants(tree.Find(id)!).Select(node => node.Id).ToArray());
        int?[] all = [.. beneath.Values.SelectMany(own => own).Distinct().Select(id => (int?)id)];
        Dictionary<int, int> count = await CountAsync(db.CatalogItems);
        Dictionary<int, int> orderable = await CountAsync(db.OrderableItems());
        return beneath.ToDictionary(own => own.Key, own => new Members(
            own.Value.Sum(id => count.GetValueOrDefault(id)), own.Value.Sum(id => orderable.GetValueOrDefault(id))));

        Task<Dictionary<int, int>> CountAsync(IQueryable<CatalogItem> items) => items
            .Where(item => item.Unit == UnitOfMeasure.Each && all.Contains(item.CategoryId))
            .GroupBy(item => item.CategoryId!.Value)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);
    }
}
