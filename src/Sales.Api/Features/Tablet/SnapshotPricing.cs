using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>What a tablet needs, besides the products themselves, to work out prices and offers without a connection.</summary>
/// <param name="DiscountPercent">How many % the rep may take off a price.</param>
/// <param name="FreePerMonth">How much the rep may give free of charge in a month.</param>
/// <param name="FreeRemaining">How much of that is left in the month of the snapshot.</param>
/// <param name="PriceTiers">Those of the customers that the snapshot has locations of.</param>
/// <param name="Promotions">Those that can count for one of these customers while the snapshot is in use.</param>
internal sealed record SnapshotPricing(
    decimal DiscountPercent,
    int FreePerMonth,
    decimal FreeRemaining,
    IReadOnlyList<SnapshotPriceTier> PriceTiers,
    IReadOnlyList<SnapshotPromotion> Promotions);

/// <param name="PercentOff">What it takes off every product, or null for a price-list tier.</param>
/// <param name="Products">Its own terms for products that the rep may see.</param>
internal sealed record SnapshotPriceTier(
    int Id, string Name, decimal? PercentOff, IReadOnlyList<SnapshotTierProduct> Products);

/// <param name="Unit">What the terms were set for.</param>
internal sealed record SnapshotTierProduct(
    Guid ProductId, decimal? FixedPrice, decimal? PercentOff, UnitOfMeasure Unit);

/// <summary>A promotion whose terms the rep may see.</summary>
/// <param name="IsForEveryone">Whether it is for every customer. Otherwise it is for those in one of the other two lists.</param>
/// <param name="ProductIds">
///     The products that count towards a mix and match, or that earn the reward of a Buy X Get Y. Empty for the others.
/// </param>
/// <param name="RewardId">The reward product of a Buy X Get Y. Null for the others.</param>
/// <param name="BundleItems">What one set of a bundle needs. Empty for the others.</param>
internal sealed record SnapshotPromotion(
    int Id,
    PromotionTerms Terms,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    bool IsForEveryone,
    IReadOnlyList<int> PriceTierIds,
    IReadOnlyList<int> CustomerIds,
    IReadOnlyList<Guid> ProductIds,
    Guid? RewardId,
    IReadOnlyList<SnapshotBundleItem> BundleItems);

internal sealed record SnapshotBundleItem(Guid ProductId, decimal Quantity, UnitOfMeasure Unit);

/// <summary>Reads the part of a snapshot that is about prices.</summary>
internal sealed class SnapshotPricingStore(OrderingDbContext db, DraftOrderStore orders, BusinessCalendar calendar)
{
    /// <summary>
    ///     How many days after its own a snapshot can still be in use. The app closes a day 24 hours after the rep signed
    ///     in, and that can be after midnight.
    /// </summary>
    private const int DaysAfter = 1;

    /// <summary>Lists the tiers that each customer has.</summary>
    public async Task<ILookup<int, int>> ReadTiersOfAsync(int[] customerIds, CancellationToken cancellationToken) =>
        (await db.CustomerPriceTiers.AsNoTracking()
            .Where(link => customerIds.Contains(link.CustomerId))
            .OrderBy(link => link.TierId)
            .ToListAsync(cancellationToken))
        .ToLookup(link => link.CustomerId, link => link.TierId);

    /// <param name="customerIds">The customers that the snapshot has locations of.</param>
    /// <param name="tiersOf">The tiers that these have, from <see cref="ReadTiersOfAsync" />.</param>
    /// <param name="products">The products that the rep may see.</param>
    public async Task<SnapshotPricing> ReadAsync(
        string repId,
        int[] customerIds,
        ILookup<int, int> tiersOf,
        IReadOnlyList<CountableProduct> products,
        CancellationToken cancellationToken)
    {
        (Allowances allowances, decimal freeRemaining) = await orders.ReadAllowancesAsync(repId, cancellationToken);
        int[] tierIds = [.. tiersOf.SelectMany(tiers => tiers).Distinct()];
        return new SnapshotPricing(
            allowances.DiscountPercent,
            allowances.FreePerMonth,
            freeRemaining,
            await ReadPriceTiersAsync(tierIds, products, cancellationToken),
            await ReadPromotionsAsync(customerIds, tierIds, products, cancellationToken));
    }

    private async Task<IReadOnlyList<SnapshotPriceTier>> ReadPriceTiersAsync(
        int[] tierIds, IReadOnlyList<CountableProduct> products, CancellationToken cancellationToken)
    {
        HashSet<Guid> visible = [.. products.Select(product => product.Id)];
        ILookup<int, PriceTierProduct> own = (await db.PriceTierProducts.AsNoTracking()
                .Where(row => tierIds.Contains(row.TierId))
                .ToListAsync(cancellationToken))
            .Where(row => visible.Contains(row.ProductId))
            .ToLookup(row => row.TierId);
        List<PriceTier> tiers = await db.PriceTiers.AsNoTracking()
            .Where(tier => tierIds.Contains(tier.Id))
            .OrderBy(tier => tier.Id)
            .ToListAsync(cancellationToken);
        return tiers.ConvertAll(tier => new SnapshotPriceTier(
            tier.Id,
            tier.Name,
            tier.PercentOff,
            [
                .. own[tier.Id].Select(row =>
                    new SnapshotTierProduct(row.ProductId, row.FixedPrice, row.PercentOff, row.Unit))
            ]));
    }

    private async Task<IReadOnlyList<SnapshotPromotion>> ReadPromotionsAsync(
        int[] customerIds, int[] tierIds, IReadOnlyList<CountableProduct> products, CancellationToken cancellationToken)
    {
        List<Promotion> promotions = await LoadActivePromotionsAsync(
            customerIds, tierIds, calendar.Today, cancellationToken);
        ILookup<int, Guid> inRanges = await LoadRangeProductsAsync(promotions, cancellationToken);
        CategoryHierarchy? tree = promotions.Any(p => p is MixAndMatchPromotion { CategoryId: not null })
            ? await CategoryStore.LoadHierarchyAsync(db, cancellationToken)
            : null;
        var context = new PromotionMappingContext(
            customerIds, tierIds, products, [.. products.Select(product => product.Id)], inRanges, tree);
        return [.. promotions.Select(promotion => DescribePromotion(promotion, context)).OfType<SnapshotPromotion>()];
    }

    private Task<List<Promotion>> LoadActivePromotionsAsync(
        int[] customerIds, int[] tierIds, DateOnly today, CancellationToken cancellationToken)
    {
        DateOnly last = today.AddDays(DaysAfter);
        return db.Promotions.AsNoTracking()
            .NotOver(today)
            .Where(p => p.StartsOn <= last &&
                ((!p.PriceTiers.Any() && !p.Customers.Any()) ||
                 p.Customers.Any(chosen => customerIds.Contains(chosen.CustomerId)) ||
                 p.PriceTiers.Any(chosen => tierIds.Contains(chosen.TierId))) &&
                (((BuyXGetYPromotion)p).TriggerRange == null || !((BuyXGetYPromotion)p).TriggerRange!.IsArchived) &&
                (((MixAndMatchPromotion)p).Range == null || !((MixAndMatchPromotion)p).Range!.IsArchived))
            .WithNames()
            .Include(p => p.PriceTiers)
            .Include(p => p.Customers)
            .OrderBy(p => p.Id)
            .ToListAsync(cancellationToken);
    }

    private async Task<ILookup<int, Guid>> LoadRangeProductsAsync(
        List<Promotion> promotions, CancellationToken cancellationToken)
    {
        int?[] rangeIds =
        [
            .. promotions.Select(p => p switch
            {
                BuyXGetYPromotion offer => offer.TriggerRangeId,
                MixAndMatchPromotion mix => mix.RangeId,
                _ => null
            }).Where(id => id is not null).Distinct()
        ];
        return (await db.RangeProducts.AsNoTracking()
                .Where(link => rangeIds.Contains(link.RangeId))
                .ToListAsync(cancellationToken))
            .ToLookup(link => link.RangeId, link => link.ProductId);
    }

    // The rep must not learn the name of a product that they may not see, or of a range or category that has only
    // such products. A promotion on them does nothing for an order of theirs either.
    private static SnapshotPromotion? DescribePromotion(Promotion promotion, PromotionMappingContext context)
    {
        Guid[] productIds = [.. ReadCountingProducts(promotion, context).Where(context.Visible.Contains)];
        return !CanUsePromotion(promotion, productIds, context.Visible)
            ? null
            : new SnapshotPromotion(
                promotion.Id,
                PromotionTerms.Of(promotion, context.Visible.Contains),
                promotion.StartsOn,
                promotion.EndsOn,
                promotion.PriceTiers.Count == 0 && promotion.Customers.Count == 0,
                [.. promotion.PriceTiers.Select(chosen => chosen.TierId).Intersect(context.TierIds)],
                [.. promotion.Customers.Select(chosen => chosen.CustomerId).Intersect(context.CustomerIds)],
                productIds,
                (promotion as BuyXGetYPromotion)?.RewardProductId,
                [
                    .. ((promotion as BundlePromotion)?.Items ?? [])
                        .Select(item => new SnapshotBundleItem(item.ProductId, item.Quantity, item.Unit))
                ]);
    }

    private static IEnumerable<Guid> ReadCountingProducts(Promotion promotion, PromotionMappingContext context) =>
        promotion switch
        {
            BuyXGetYPromotion { TriggerRangeId: { } range } => context.InRanges[range],
            BuyXGetYPromotion { TriggerProductId: { } bought } => [bought],
            MixAndMatchPromotion { RangeId: { } range } => context.InRanges[range],
            MixAndMatchPromotion { CategoryId: { } category } =>
                ReadProductsBeneath(category, context.Tree!, context.Products),
            MixAndMatchPromotion mix => mix.NamedProductIds,
            _ => []
        };

    private static bool CanUsePromotion(Promotion promotion, Guid[] productIds, HashSet<Guid> visible) =>
        promotion switch
        {
            MixAndMatchPromotion => productIds.Length > 0,
            BuyXGetYPromotion => productIds.Length > 0 && promotion.NamedProductIds.All(visible.Contains),
            _ => promotion.NamedProductIds.All(visible.Contains)
        };

    private static IEnumerable<Guid> ReadProductsBeneath(
        int categoryId, CategoryHierarchy tree, IReadOnlyList<CountableProduct> products)
    {
        HashSet<int> beneath = [.. tree.WithDescendants(tree.Find(categoryId)!).Select(node => node.Id)];
        return products.Where(product => product.CategoryId is { } id && beneath.Contains(id))
            .Select(product => product.Id);
    }

    private sealed record PromotionMappingContext(
        int[] CustomerIds,
        int[] TierIds,
        IReadOnlyList<CountableProduct> Products,
        HashSet<Guid> Visible,
        ILookup<int, Guid> InRanges,
        CategoryHierarchy? Tree);
}
