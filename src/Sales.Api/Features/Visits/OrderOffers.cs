using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>A line that the customer pays for, as a promotion sees it. Price is for one, before any offer.</summary>
internal sealed record OfferLine(Guid ProductId, decimal Quantity, UnitOfMeasure Unit, decimal Price);

/// <summary>A promotion that may apply to an order.</summary>
/// <param name="TriggerIds">The products that count towards it.</param>
/// <param name="Reward">The reward product, or null when the rep may not see it now.</param>
/// <param name="MostFree">The most that it can give of a free reward.</param>
internal sealed record OfferCandidate(
    Promotion Promotion, IReadOnlySet<Guid> TriggerIds, RepProduct? Reward, decimal MostFree);

/// <summary>What a promotion does for an order.</summary>
/// <param name="Earned">How much of the reward the order has earned.</param>
/// <param name="Quantity">
///     How much of that it gets: all of a free reward, and as much of any other as is on the order. The offer does not
///     apply while it is zero.
/// </param>
/// <param name="Discount">What a reward at a lower price takes off the order. Zero for a free one, which has its own line.</param>
/// <param name="Worth">What the customer saves, for choosing between offers.</param>
/// <param name="ProductIds">The products whose lines it uses, when it applies. Those take no other discount.</param>
internal sealed record OrderOffer(
    OfferCandidate Candidate,
    decimal Earned,
    decimal Quantity,
    decimal Discount,
    decimal Worth,
    IReadOnlyList<Guid> ProductIds)
{
    public Promotion Promotion => Candidate.Promotion;
    public bool Applies => Quantity > 0m;
}

/// <summary>
///     Works out what Buy X Get Y promotions do for an order. What is bought counts towards one offer only, so offers are
///     never added together: the one that saves the customer most goes first, and the others use what it leaves.
/// </summary>
internal static class OrderOffers
{
    /// <summary>
    ///     Lists the offers that apply, most valuable first, and then those that are earned but whose reward is not on the
    ///     order yet.
    /// </summary>
    /// <param name="lines">One for each product. An offer uses the first ones first.</param>
    public static IReadOnlyList<OrderOffer> Find(
        IReadOnlyList<OfferLine> lines, IEnumerable<OfferCandidate> candidates)
    {
        List<OfferCandidate> waiting = [.. candidates.OrderBy(candidate => candidate.Promotion.Id)];
        Dictionary<Guid, decimal> left = lines.ToDictionary(line => line.ProductId, line => line.Quantity);
        List<OrderOffer> offers = [];
        while (true)
        {
            OrderOffer[] possible = [.. waiting.Select(candidate => WorkOut(candidate, lines, left)).OfType<OrderOffer>()];
            if (possible.Where(offer => offer.Applies).MaxBy(offer => offer.Worth) is not { } best)
                return [.. offers, .. possible];

            offers.Add(best with { ProductIds = Use(best, lines, left) });
            waiting.Remove(best.Candidate);
        }
    }

    /// <summary>Returns null when the order does not earn the reward, or already pays no more than it costs.</summary>
    private static OrderOffer? WorkOut(
        OfferCandidate candidate, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        Promotion terms = candidate.Promotion;
        decimal bought = Triggers(candidate, lines).Sum(line => left[line.ProductId]);
        decimal most = terms.MaxRepeats ?? decimal.MaxValue;
        if (terms.IsFree)
        {
            decimal times = Math.Min(
                Math.Min(most, Math.Floor(bought / terms.TriggerQuantity)),
                Math.Floor(candidate.MostFree / terms.RewardQuantity));
            decimal given = times * terms.RewardQuantity;
            return given > 0m
                ? new OrderOffer(
                    candidate, given, given, 0m, Quantities.Cost(given, candidate.Reward?.PriceAt(given) ?? 0m), [])
                : null;
        }

        OfferLine? reward = lines.FirstOrDefault(line =>
            line.ProductId == terms.RewardProductId && line.Unit == terms.RewardUnit);
        if (reward?.Price <= terms.RewardPrice)
            return null;

        // What gets the lower price cannot also count towards earning it.
        decimal onOrder = reward is null ? 0m : left[reward.ProductId];
        bool countsItself = reward is not null && Triggers(candidate, lines).Contains(reward);
        decimal applied = Math.Min(onOrder, countsItself ? SplitOff(bought) : EarnedBy(bought));
        decimal earned = EarnedBy(countsItself ? bought - applied : bought);
        decimal discount = reward is null
            ? 0m
            : Quantities.Cost(applied, reward.Price) - Quantities.Cost(applied, terms.RewardPrice);
        return earned > 0m ? new OrderOffer(candidate, earned, applied, discount, discount, []) : null;

        decimal EarnedBy(decimal quantity) =>
            Math.Min(most, Math.Floor(quantity / terms.TriggerQuantity)) * terms.RewardQuantity;

        // The most that can have the lower price when the rest must still earn it.
        decimal SplitOff(decimal quantity)
        {
            decimal set = terms.TriggerQuantity + terms.RewardQuantity;
            decimal full = Math.Min(most, Math.Floor(quantity / set));
            decimal part = full < most ? Math.Max(0m, quantity - full * set - terms.TriggerQuantity) : 0m;
            return full * terms.RewardQuantity + part;
        }
    }

    /// <summary>Takes what an offer uses out of what is left for others. Returns the products that it took from.</summary>
    private static IReadOnlyList<Guid> Use(
        OrderOffer offer, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        Promotion terms = offer.Promotion;
        HashSet<Guid> used = [];
        if (!terms.IsFree)
        {
            left[terms.RewardProductId] -= offer.Quantity;
            used.Add(terms.RewardProductId);
        }

        decimal needed = Math.Ceiling(offer.Quantity / terms.RewardQuantity) * terms.TriggerQuantity;
        foreach (OfferLine line in Triggers(offer.Candidate, lines))
        {
            decimal taken = Math.Min(needed, left[line.ProductId]);
            if (taken == 0m)
                continue;
            left[line.ProductId] -= taken;
            needed -= taken;
            used.Add(line.ProductId);
        }

        return [.. used];
    }

    private static IEnumerable<OfferLine> Triggers(OfferCandidate candidate, IReadOnlyList<OfferLine> lines) =>
        lines.Where(line =>
            line.Unit == candidate.Promotion.TriggerUnit && candidate.TriggerIds.Contains(line.ProductId));
}
