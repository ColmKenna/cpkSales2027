using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Pricing;

/// <summary>A live or scheduled promotion that beats a new one, with an order that shows it.</summary>
/// <param name="Order">
///     The smallest order that earns the new promotion and gets the other one instead. Empty for a spend threshold.
/// </param>
/// <param name="Spend">What that order comes to for a spend threshold, and otherwise null.</param>
/// <param name="Saving">What the other promotion takes off that order at base prices.</param>
/// <param name="AddedSaving">What the new one would take off it. It is never more than Saving.</param>
/// <param name="Others">How many other products earn the new promotion by themselves.</param>
/// <param name="OthersBeaten">For how many of those the other promotion wins too.</param>
internal sealed record PromotionOverlap(
    PromotionSummary Promotion,
    IReadOnlyList<OrderedProduct> Order,
    decimal? Spend,
    decimal Saving,
    decimal AddedSaving,
    int Others,
    int OthersBeaten);

internal sealed record OrderedProduct(string Name, decimal Quantity, UnitOfMeasure Unit);

/// <summary>
///     Finds the promotions that beat a new one. It lets <see cref="OrderOffers" /> choose between the two for the smallest
///     orders that earn the new one, so that it cannot say anything else than what orders do. A new promotion that can
///     never win against another one is always found. One that is found can still win on a larger order, when the other
///     has a limit or leaves enough over. Prices are base prices, because tiers differ by customer.
/// </summary>
internal sealed class PromotionOverlaps(OrderingDbContext db)
{
    private sealed record PricedProduct(Guid Id, string Name, decimal Price, ProductMeasure Measure, int? CategoryId);

    /// <param name="added">The new promotion, which is not saved, with its days and audience.</param>
    /// <returns>The promotions that beat it, the one that saves the most first.</returns>
    public async Task<IReadOnlyList<PromotionOverlap>> FindAsync(
        Promotion added, DateOnly today, CancellationToken cancellationToken = default)
    {
        List<Promotion> others = await MeetingWith(added, today).AsNoTracking().WithNames().WithAudience()
            .OrderBy(p => p.Id)
            .ToListAsync(cancellationToken);
        IEnumerable<PromotionOverlap> overlaps = added is SpendThresholdPromotion spend
            ? others.OfType<SpendThresholdPromotion>().Select(other => Compare(spend, other)).OfType<PromotionOverlap>()
            : await CompareOnProductsAsync(
                added, [.. others.Where(other => other is not SpendThresholdPromotion)], cancellationToken);
        return [.. overlaps.OrderByDescending(overlap => overlap.Saving)];
    }

    /// <summary>Finds the promotions that count on some day for some customer for whom the new one counts too.</summary>
    private IQueryable<Promotion> MeetingWith(Promotion added, DateOnly today)
    {
        IQueryable<Promotion> sameDays = db.Promotions.NotOver(today)
            .Where(p => (added.EndsOn == null || p.StartsOn <= added.EndsOn) &&
                (p.EndsOn == null || p.EndsOn >= added.StartsOn));
        int[] tierIds = [.. added.PriceTiers.Select(chosen => chosen.TierId)];
        int[] customerIds = [.. added.Customers.Select(chosen => chosen.CustomerId)];
        if (tierIds.Length == 0 && customerIds.Length == 0)
            return sameDays;

        // Two different tiers meet when a customer has both.
        IQueryable<int> reached = tierIds.Length > 0
            ? db.CustomerPriceTiers.Where(link => tierIds.Contains(link.TierId)).Select(link => link.CustomerId)
            : db.Customers.Where(customer => customerIds.Contains(customer.Id)).Select(customer => customer.Id);
        return sameDays.Where(p => (!p.PriceTiers.Any() && !p.Customers.Any()) ||
            p.PriceTiers.Any(chosen => tierIds.Contains(chosen.TierId)) ||
            p.Customers.Any(chosen => reached.Contains(chosen.CustomerId)) ||
            p.PriceTiers.Any(chosen => db.CustomerPriceTiers.Any(
                link => link.TierId == chosen.TierId && reached.Contains(link.CustomerId))));
    }

    private static PromotionOverlap? Compare(
        SpendThresholdPromotion added, SpendThresholdPromotion other) =>
        OrderOffers.FindSpendThreshold(added.MinimumSpend, added.MinimumSpend, [other, added]) is { } best &&
        best.Promotion == other
            ? new PromotionOverlap(
                PromotionSummary.Of(other), [], added.MinimumSpend, best.Worth, added.OrderDiscount, 0, 0)
            : null;

    private async Task<IReadOnlyList<PromotionOverlap>> CompareOnProductsAsync(
        Promotion added, Promotion[] others, CancellationToken cancellationToken)
    {
        // Orders ignore a promotion on an archived range too.
        others = [.. others.Where(other =>
            other is not (BuyXGetYPromotion { TriggerRange.IsArchived: true } or MixAndMatchPromotion { Range.IsArchived: true }))];
        if (others.Length == 0)
            return [];

        Promotion[] all = [added, .. others];
        int[] rangeIds = [.. all.Select(RangeOf).OfType<int>().Distinct()];
        ILookup<int, Guid> inRanges = (await db.RangeProducts.AsNoTracking()
                .Where(link => rangeIds.Contains(link.RangeId))
                .Select(link => new { link.RangeId, link.ProductId })
                .ToListAsync(cancellationToken))
            .ToLookup(link => link.RangeId, link => link.ProductId);
        Dictionary<int, HashSet<int>> categories = await ReadCategoriesAsync(
            [.. all.OfType<MixAndMatchPromotion>().Select(mix => mix.CategoryId).OfType<int>().Distinct()], cancellationToken);

        // The products that earn the new promotion, and every reward.
        Guid[] rewardIds = [.. all.OfType<BuyXGetYPromotion>().Select(p => p.RewardProductId).Distinct()];
        int? addedRange = RangeOf(added);
        int?[] addedCategories = added is MixAndMatchPromotion { CategoryId: { } addedCategory }
            ? [.. categories[addedCategory].Select(id => (int?)id)]
            : [];
        Guid[] namedIds = [.. added.NamedProductIds];
        Dictionary<Guid, PricedProduct> products = await db.CatalogItems.AsNoTracking()
            .Where(item => rewardIds.Contains(item.Id) || namedIds.Contains(item.Id) ||
                addedCategories.Contains(item.CategoryId) ||
                db.RangeProducts.Any(link => link.RangeId == addedRange && link.ProductId == item.Id))
            .Select(item => new PricedProduct(
                item.Id,
                item.Name,
                item.UnitPrice,
                new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep),
                item.CategoryId))
            .ToDictionaryAsync(product => product.Id, cancellationToken);
        HashSet<Guid> onSale = [.. await db.OrderableItems()
            .Where(item => rewardIds.Contains(item.Id)).Select(item => item.Id).ToListAsync(cancellationToken)];

        OfferCandidate addedCandidate = Describe(added);
        List<(OfferLine[] Lines, OrderOffer Offer)> trials = [];
        foreach (OfferLine[] lines in SmallestOrders(addedCandidate, products))
            if (OrderOffers.Find(lines, [addedCandidate]) is [{ Applies: true } offer])
                trials.Add((lines, offer));

        List<PromotionOverlap> overlaps = [];
        foreach (Promotion other in others)
        {
            // No order gets a reward that cannot be ordered now.
            if (other is BuyXGetYPromotion offer && (!onSale.Contains(offer.RewardProductId) ||
                    products[offer.RewardProductId].Measure.Unit != offer.RewardUnit))
                continue;

            if (FindBeaten(other, Describe(other), addedCandidate, trials, products) is { } overlap)
                overlaps.Add(overlap);
        }

        return overlaps;

        OfferCandidate Describe(Promotion promotion) => promotion switch
        {
            BuyXGetYPromotion offer => new BuyXGetYCandidate(
                offer,
                offer.TriggerProductId is { } bought ? new HashSet<Guid> { bought } : inRanges[offer.TriggerRangeId!.Value].ToHashSet(),
                Reward(products[offer.RewardProductId]),
                CallLimits.MaxOrderQuantity),
            BundlePromotion bundle => new BundleCandidate(bundle),
            MixAndMatchPromotion mix => new MixAndMatchCandidate(mix, mix switch
            {
                { RangeId: { } range } => inRanges[range].ToHashSet(),
                { CategoryId: { } category } =>
                [
                    .. products.Values
                        .Where(product => product.CategoryId is { } own && categories[category].Contains(own))
                        .Select(product => product.Id)
                ],
                _ => mix.NamedProductIds.ToHashSet()
            }),
            _ => throw new NotSupportedException($"{promotion.GetType().Name} does not use products.")
        };

        static RepProduct Reward(PricedProduct product) =>
            new(product.Id, string.Empty, product.Name, product.Price, product.Measure);
    }

    /// <summary>Lets the two compete for each of the orders. Returns null when the other one never wins.</summary>
    /// <param name="trials">The orders, with what each gets of the new promotion alone.</param>
    private static PromotionOverlap? FindBeaten(
        Promotion other,
        OfferCandidate candidate,
        OfferCandidate added,
        List<(OfferLine[] Lines, OrderOffer Offer)> trials,
        Dictionary<Guid, PricedProduct> products)
    {
        List<(OfferLine[] Lines, decimal Saving, decimal AddedSaving)> beaten = [];
        foreach ((OfferLine[] lines, OrderOffer alone) in trials)
        {
            OrderOffer[] applied = [.. OrderOffers.Find(lines, [candidate, added]).Where(found => found.Applies)];
            if (applied is [{ } winner] && winner.Promotion == other)
                beaten.Add((lines, winner.Worth, alone.Worth));
        }

        if (beaten.Count == 0)
            return null;

        // The clearest example is the one with the largest difference.
        (OfferLine[] example, decimal saving, decimal addedSaving) = beaten
            .OrderByDescending(trial => trial.Saving - trial.AddedSaving)
            .ThenBy(trial => products[trial.Lines[0].ProductId].Name, StringComparer.OrdinalIgnoreCase)
            .First();
        return new PromotionOverlap(
            PromotionSummary.Of(other),
            [.. example.Select(line => new OrderedProduct(products[line.ProductId].Name, line.Quantity, line.Unit))],
            null,
            saving,
            addedSaving,
            trials.Count - 1,
            beaten.Count - 1);
    }

    private static int? RangeOf(Promotion promotion) => promotion switch
    {
        BuyXGetYPromotion offer => offer.TriggerRangeId,
        MixAndMatchPromotion mix => mix.RangeId,
        _ => null
    };

    /// <summary>Reads which categories are in or beneath each of these.</summary>
    private async Task<Dictionary<int, HashSet<int>>> ReadCategoriesAsync(int[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
            return [];

        CategoryTree tree = await new CategoryStore(db).LoadTreeAsync(cancellationToken);
        return ids.ToDictionary(id => id, id => tree.WithDescendants(tree.Find(id)!).Select(node => node.Id).ToHashSet());
    }

    /// <summary>
    ///     Lists the smallest orders that earn a promotion: the whole set of a bundle, or enough of each product by itself.
    /// </summary>
    private static IEnumerable<OfferLine[]> SmallestOrders(
        OfferCandidate candidate, IReadOnlyDictionary<Guid, PricedProduct> products)
    {
        IEnumerable<OfferLine[]> orders = candidate switch
        {
            BundleCandidate { Terms.Items: var items } =>
                [[.. items.Select(item => Line(item.ProductId, item.Quantity))]],
            MixAndMatchCandidate { Terms: var mix, ProductIds: var ids } =>
                ids.Select(id => new[] { Line(id, mix.SetQuantity) }),
            BuyXGetYCandidate { Terms: var offer, TriggerIds: var ids } => ids.Select(id =>
                offer.IsFree ? [Line(id, offer.TriggerQuantity)]
                : id == offer.RewardProductId ? [Line(id, offer.TriggerQuantity + offer.RewardQuantity)]
                : new[] { Line(id, offer.TriggerQuantity), Line(offer.RewardProductId, offer.RewardQuantity) }),
            _ => throw new NotSupportedException($"{candidate.GetType().Name} does not use products.")
        };
        return orders.Where(lines => Array.TrueForAll(lines, line => line.Quantity <= CallLimits.MaxOrderQuantity));

        OfferLine Line(Guid id, decimal quantity) =>
            new(id, products[id].Measure.AtLeast(quantity), products[id].Measure.Unit, products[id].Price);
    }
}
