using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

/// <summary>A line that the customer pays for, as a promotion sees it. Price is for one, before any offer.</summary>
internal sealed record OfferLine(Guid ProductId, decimal Quantity, UnitOfMeasure Unit, decimal Price);

/// <summary>A promotion that may apply to an order.</summary>
internal abstract record OfferCandidate(Promotion Promotion);

/// <param name="Terms">The promotion.</param>
/// <param name="TriggerIds">The products that count towards it.</param>
/// <param name="Reward">The reward product, or null when the rep may not see it now.</param>
/// <param name="MostFree">The most that it can give of a free reward.</param>
internal sealed record BuyXGetYCandidate(
    BuyXGetYPromotion Terms, IReadOnlySet<Guid> TriggerIds, RepProduct? Reward, decimal MostFree)
    : OfferCandidate(Terms);

internal sealed record BundleCandidate(BundlePromotion Terms) : OfferCandidate(Terms);

/// <param name="Terms">The promotion.</param>
/// <param name="ProductIds">The products that count towards it.</param>
internal sealed record MixAndMatchCandidate(MixAndMatchPromotion Terms, IReadOnlySet<Guid> ProductIds)
    : OfferCandidate(Terms);

internal sealed record SpendThresholdCandidate(SpendThresholdPromotion Terms) : OfferCandidate(Terms);

/// <summary>How much of a line a mix and match uses.</summary>
internal sealed record MatchedLine(Guid ProductId, decimal Quantity);

/// <summary>What a promotion does for an order.</summary>
/// <param name="Earned">
///     How much of the reward the order has earned, or how many sets of a bundle or a mix and match it has. It is 1 for
///     a spend threshold.
/// </param>
/// <param name="Quantity">
///     How much of that it gets: all of a free reward, and as much of any other as is on the order. The offer does not
///     apply while it is zero. A bundle and a mix and match apply to every set, and a spend threshold applies once.
/// </param>
/// <param name="Discount">What it takes off the order. Zero for a free reward, which has its own line.</param>
/// <param name="Worth">What the customer saves, for choosing between offers.</param>
/// <param name="ProductIds">
///     The products whose lines it uses, when it applies. Those take no other discount. Empty for a spend threshold.
/// </param>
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

    /// <summary>What a mix and match uses, dearest first. Empty for other promotions, whose terms say what they use.</summary>
    public IReadOnlyList<MatchedLine> Matched { get; init; } = [];
}

/// <summary>
///     Works out what promotions do for an order. What is bought counts towards one offer only, so offers are
///     never added together: the one that saves the customer most goes first, and the others use what it leaves. A spend
///     threshold uses nothing that is bought, so it comes on top of them.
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
        List<OfferCandidate> waiting = [.. candidates.OrderBy(candidate => candidate.Promotion.Age)];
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

    /// <summary>
    ///     Finds the spend threshold that takes the most off an order, or null when it reaches none.
    /// </summary>
    /// <param name="spend">What the order comes to after its other offers, before the rep lowers any price.</param>
    /// <param name="payable">What the customer would pay without the threshold. No more than that comes off.</param>
    public static OrderOffer? FindSpendThreshold(
        decimal spend, decimal payable, IEnumerable<SpendThresholdPromotion> promotions)
    {
        if (promotions.Where(promotion => promotion.MinimumSpend <= spend)
                .OrderBy(promotion => promotion.Age)
                .MaxBy(promotion => promotion.OrderDiscount) is not { } best)
            return null;

        decimal discount = Math.Min(best.OrderDiscount, payable);
        return discount > 0m
            ? new OrderOffer(new SpendThresholdCandidate(best), 1m, 1m, discount, discount, [])
            : null;
    }

    /// <summary>Returns null when the order does not earn the offer, or already pays no more than it costs.</summary>
    private static OrderOffer? WorkOut(
        OfferCandidate candidate, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left) => candidate switch
        {
            BuyXGetYCandidate reward => WorkOutReward(reward, lines, left),
            BundleCandidate bundle => WorkOutBundle(bundle, lines, left),
            MixAndMatchCandidate mix => WorkOutMixAndMatch(mix, lines, left),
            _ => throw NotSupported(candidate)
        };

    private static OrderOffer? WorkOutBundle(
        BundleCandidate candidate, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        BundlePromotion terms = candidate.Terms;
        decimal sets = decimal.MaxValue;
        List<(decimal Quantity, decimal Price)> items = [];
        foreach (BundleItem item in terms.Items)
        {
            if (lines.FirstOrDefault(line => line.ProductId == item.ProductId && line.Unit == item.Unit) is not { } line)
                return null;
            sets = Math.Min(sets, Math.Floor(left[item.ProductId] / item.Quantity));
            items.Add((item.Quantity, line.Price));
        }

        decimal saved = sets == 0m
            ? 0m
            : items.Sum(item => Quantities.Cost(sets * item.Quantity, item.Price)) - sets * terms.BundlePrice;
        return saved > 0m ? new OrderOffer(candidate, sets, sets, saved, saved, []) : null;
    }

    private static OrderOffer? WorkOutMixAndMatch(
        MixAndMatchCandidate candidate, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        MixAndMatchPromotion terms = candidate.Terms;
        OfferLine[] dearestFirst =
        [
            .. lines
                .Where(line => line.Unit == UnitOfMeasure.Each && candidate.ProductIds.Contains(line.ProductId))
                .OrderByDescending(line => line.Price)
        ];

        // Each set costs no more than the one before it, so none after the first that saves nothing can save anything.
        // A line can hold thousands, so the sets that lie within one line are counted together.
        decimal sets = 0m, saved = 0m, room = terms.SetQuantity, setCost = 0m;
        Dictionary<Guid, decimal> matched = [], filling = [];
        foreach (OfferLine line in dearestFirst)
        {
            decimal available = left[line.ProductId];
            while (available > 0m)
            {
                decimal times = room == terms.SetQuantity ? Math.Max(1m, Math.Floor(available / room)) : 1m;
                decimal taken = Math.Min(available, times * room);
                filling[line.ProductId] = filling.GetValueOrDefault(line.ProductId) + taken;
                setCost += taken * line.Price;
                available -= taken;
                if (taken < times * room)
                {
                    room -= taken;
                    break;
                }

                decimal saving = setCost - times * terms.SetPrice;
                if (saving <= 0m)
                    return Offer();
                (sets, saved) = (sets + times, saved + saving);
                foreach ((Guid productId, decimal quantity) in filling)
                    matched[productId] = matched.GetValueOrDefault(productId) + quantity;
                filling.Clear();
                (room, setCost) = (terms.SetQuantity, 0m);
            }
        }

        return Offer();

        OrderOffer? Offer() => sets == 0m
            ? null
            : new OrderOffer(candidate, sets, sets, saved, saved, [])
            {
                Matched =
                [
                    .. dearestFirst.Where(line => matched.ContainsKey(line.ProductId))
                        .Select(line => new MatchedLine(line.ProductId, matched[line.ProductId]))
                ]
            };
    }

    private static OrderOffer? WorkOutReward(
        BuyXGetYCandidate candidate, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        BuyXGetYPromotion terms = candidate.Terms;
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
        switch (offer.Candidate)
        {
            case BuyXGetYCandidate reward:
                return UseReward(reward, offer.Quantity, lines, left);
            case BundleCandidate { Terms.Items: var items }:
                foreach (BundleItem item in items)
                    left[item.ProductId] -= offer.Quantity * item.Quantity;
                return [.. items.Select(item => item.ProductId)];
            case MixAndMatchCandidate:
                foreach (MatchedLine line in offer.Matched)
                    left[line.ProductId] -= line.Quantity;
                return [.. offer.Matched.Select(line => line.ProductId)];
            default:
                throw NotSupported(offer.Candidate);
        }
    }

    private static IReadOnlyList<Guid> UseReward(
        BuyXGetYCandidate candidate, decimal quantity, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        BuyXGetYPromotion terms = candidate.Terms;
        HashSet<Guid> used = [];
        if (!terms.IsFree)
        {
            left[terms.RewardProductId] -= quantity;
            used.Add(terms.RewardProductId);
        }

        decimal needed = Math.Ceiling(quantity / terms.RewardQuantity) * terms.TriggerQuantity;
        foreach (OfferLine line in Triggers(candidate, lines))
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

    private static IEnumerable<OfferLine> Triggers(BuyXGetYCandidate candidate, IReadOnlyList<OfferLine> lines) =>
        lines.Where(line =>
            line.Unit == candidate.Terms.TriggerUnit && candidate.TriggerIds.Contains(line.ProductId));

    private static NotSupportedException NotSupported(OfferCandidate candidate) =>
        new($"{candidate.GetType().Name} cannot be worked out.");
}
