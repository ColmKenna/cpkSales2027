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

/// <summary>How much of a line an offer uses.</summary>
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
/// <param name="Used">
///     What it uses of each line, as what was bought or as the reward, when it applies. Those lines take no other
///     discount. Empty for a spend threshold.
/// </param>
internal sealed record OrderOffer(
    OfferCandidate Candidate,
    decimal Earned,
    decimal Quantity,
    decimal Discount,
    decimal Worth,
    IReadOnlyList<MatchedLine> Used)
{
    public Promotion Promotion => Candidate.Promotion;
    public bool Applies => Quantity > 0m;

    /// <summary>The products of <see cref="Used" />.</summary>
    public IEnumerable<Guid> ProductIds => Used.Select(line => line.ProductId);

    /// <summary>What a mix and match uses, dearest first. Empty for other promotions, whose terms say what they use.</summary>
    public IReadOnlyList<MatchedLine> Matched { get; init; } = [];
}

/// <summary>How much more of a product an order needs. ProductId is null when it can be any product that counts.</summary>
internal sealed record MissingQuantity(Guid? ProductId, decimal Quantity, UnitOfMeasure Unit);

/// <summary>An offer that an order would have, or have more of, with a little more on it.</summary>
/// <param name="Missing">What to add for it.</param>
/// <param name="Gains">How much more of the reward the order would earn, or how many more sets it would have.</param>
/// <param name="Saving">What the customer would save more than now, with the whole reward on the order.</param>
/// <param name="IsRepeat">Whether the order has earned the offer already, and would do so once more.</param>
internal sealed record OfferWithinReach(
    OfferCandidate Candidate, IReadOnlyList<MissingQuantity> Missing, decimal Gains, decimal Saving, bool IsRepeat);

/// <summary>A spend threshold that an order nearly comes to.</summary>
/// <param name="MoreSpend">What is still missing.</param>
/// <param name="InsteadOf">What the threshold that the order has now takes off, or zero without one.</param>
internal sealed record SpendWithinReach(SpendThresholdPromotion Promotion, decimal MoreSpend, decimal InsteadOf);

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
        IReadOnlyList<OfferLine> lines, IEnumerable<OfferCandidate> candidates) => Share(lines, candidates).Offers;

    internal sealed record Matches(IReadOnlyList<OrderOffer> Offers, IReadOnlyDictionary<Guid, decimal> Left);

    /// <summary>Finds the offers, and how much of each line they leave.</summary>
    internal static Matches Share(
        IReadOnlyList<OfferLine> lines, IEnumerable<OfferCandidate> candidates)
    {
        List<OfferCandidate> waiting = [.. candidates.OrderBy(candidate => candidate.Promotion.Age)];
        Dictionary<Guid, decimal> left = lines.ToDictionary(line => line.ProductId, line => line.Quantity);
        List<OrderOffer> offers = [];
        while (true)
        {
            OrderOffer[] possible = [.. waiting.Select(candidate => WorkOut(candidate, lines, left)).OfType<OrderOffer>()];
            if (possible.Where(offer => offer.Applies).MaxBy(offer => offer.Worth) is not { } best)
                return new Matches([.. offers, .. possible], left);

            offers.Add(best with { Used = Use(best, lines, left) });
            waiting.Remove(best.Candidate);
        }
    }

    /// <summary>
    ///     Lists the offers that the order has at least half of the products for, and those that it has already and could
    ///     have once more. Each one is tried out, so it is listed only when the customer would save more than now. The one
    ///     that saves most comes first.
    /// </summary>
    /// <param name="lines">One for each product, as for <see cref="Find" />.</param>
    /// <param name="order">
    ///     Returns the line that a product would have with at least a quantity, or null when that cannot be ordered.
    /// </param>
    public static IReadOnlyList<OfferWithinReach> FindWithinReach(
        IReadOnlyList<OfferLine> lines,
        IReadOnlyList<OfferCandidate> candidates,
        Func<Guid, decimal, OfferLine?> order) =>
        FindWithinReach(lines, candidates, order, Share(lines, candidates));

    internal static IReadOnlyList<OfferWithinReach> FindWithinReach(
        IReadOnlyList<OfferLine> lines, IReadOnlyList<OfferCandidate> candidates,
        Func<Guid, decimal, OfferLine?> order, Matches matches)
    {
        var (offers, left) = matches;
        decimal value = offers.Sum(ValueOf);
        return
        [
            .. candidates.Select(TryOut).OfType<OfferWithinReach>()
                .OrderByDescending(offer => offer.Saving)
                .ThenBy(offer => offer.Candidate.Promotion.Age)
        ];

        OfferWithinReach? TryOut(OfferCandidate candidate)
        {
            foreach (OfferLine[] raised in WaysToReach(candidate, lines, left, order))
            {
                OfferLine[] tried =
                [
                    .. lines.Select(line => Array.Find(raised, other => other.ProductId == line.ProductId) ?? line),
                    .. raised.Where(line => lines.All(other => other.ProductId != line.ProductId))
                ];
                IReadOnlyList<OrderOffer> then = Find(tried, candidates);
                decimal gains = EarnedOf(then) - EarnedOf(offers), saving = then.Sum(ValueOf) - value;
                if (gains <= 0m || saving <= 0m)
                    continue;

                bool isAnyProduct = candidate is MixAndMatchCandidate or BuyXGetYCandidate { Terms.TriggerRangeId: not null };
                return new OfferWithinReach(
                    candidate,
                    [
                        .. raised.Select(line => new MissingQuantity(
                            isAnyProduct ? null : line.ProductId,
                            line.Quantity - (lines.FirstOrDefault(other => other.ProductId == line.ProductId)?.Quantity ?? 0m),
                            line.Unit))
                    ],
                    gains,
                    saving,
                    EarnedOf(offers) > 0m);
            }

            return null;

            decimal EarnedOf(IReadOnlyList<OrderOffer> found) =>
                found.FirstOrDefault(offer => offer.Promotion.Id == candidate.Promotion.Id)?.Earned ?? 0m;
        }

        // A reward at a lower price that is not on the order yet counts as well, because the rep only has to add it.
        static decimal ValueOf(OrderOffer offer) => offer.Worth +
            (offer.Candidate is BuyXGetYCandidate { Terms: { IsFree: false } terms, Reward: { } reward }
                ? Math.Max(0m, (offer.Earned - offer.Quantity) * (reward.UnitPrice - terms.RewardPrice))
                : 0m);
    }

    /// <summary>
    ///     Finds the nearest spend threshold that takes more off than the order's own one, provided that the order comes to
    ///     at least half of it. Returns null when there is none.
    /// </summary>
    /// <param name="spend">What the order comes to, as for <see cref="FindSpendThreshold" />.</param>
    public static SpendWithinReach? FindSpendWithinReach(
        decimal spend, IReadOnlyCollection<SpendThresholdPromotion> promotions)
    {
        decimal now = promotions.Where(promotion => promotion.MinimumSpend <= spend)
            .Select(promotion => promotion.OrderDiscount).DefaultIfEmpty().Max();
        return promotions
            .Where(promotion => promotion.MinimumSpend > spend && promotion.OrderDiscount > now &&
                IsHalfWay(spend, promotion.MinimumSpend))
            .OrderBy(promotion => promotion.MinimumSpend)
            .ThenByDescending(promotion => promotion.OrderDiscount)
            .ThenBy(promotion => promotion.Age)
            .Select(promotion => new SpendWithinReach(promotion, promotion.MinimumSpend - spend, now))
            .FirstOrDefault();
    }

    // The same distance as for a quantity break, so that no prompt asks for more than double.
    private static bool IsHalfWay(decimal has, decimal needs) => has >= needs / 2m;

    /// <summary>
    ///     Lists what could be put on an order to get an offer once more, as the lines that it would then have. There are
    ///     none when less than half is there. Of an offer on any of several products, each one on the order is a way, and
    ///     the one that needs least comes first.
    /// </summary>
    private static IEnumerable<OfferLine[]> WaysToReach(
        OfferCandidate candidate,
        IReadOnlyList<OfferLine> lines,
        IReadOnlyDictionary<Guid, decimal> left,
        Func<Guid, decimal, OfferLine?> order)
    {
        switch (candidate)
        {
            case BuyXGetYCandidate { Reward.IsOrderable: true } reward:
                OfferLine[] triggers = [.. Triggers(reward, lines)];
                return RaiseOne(
                    triggers, triggers.Sum(line => left[line.ProductId]) % reward.Terms.TriggerQuantity, reward.Terms.TriggerQuantity);

            // More than a whole set can be left when its products cost too little to save anything.
            case MixAndMatchCandidate mix:
                OfferLine[] eligible = [.. Eligible(mix, lines)];
                return eligible.Sum(line => left[line.ProductId]) is var there && there < mix.Terms.SetQuantity
                    ? RaiseOne(eligible, there, mix.Terms.SetQuantity)
                    : [];
            case BundleCandidate { Terms.Items: var items }:
                if (!IsHalfWay(items.Sum(item => Math.Min(1m, LeftOf(item.ProductId) / item.Quantity)), items.Count))
                    return [];
                OfferLine?[] raised =
                [
                    .. items.Where(item => LeftOf(item.ProductId) < item.Quantity)
                        .Select(item => order(item.ProductId, OnOrder(item.ProductId) + item.Quantity - LeftOf(item.ProductId)) is { } line &&
                            line.Unit == item.Unit ? line : null)
                ];
                return raised.Length == 0 || raised.Contains(null) ? [] : [[.. raised.OfType<OfferLine>()]];
            default:
                return [];
        }

        decimal LeftOf(Guid productId) => left.GetValueOrDefault(productId);

        decimal OnOrder(Guid productId) => lines.FirstOrDefault(line => line.ProductId == productId)?.Quantity ?? 0m;

        IEnumerable<OfferLine[]> RaiseOne(OfferLine[] counted, decimal has, decimal needs) => !IsHalfWay(has, needs)
            ? []
            : counted
                .Select(line => (Now: line, Then: order(line.ProductId, line.Quantity + needs - has)))
                .Where(line => line.Then?.Unit == line.Now.Unit)
                .OrderBy(line => line.Then!.Quantity - line.Now.Quantity)
                .ThenByDescending(line => line.Then!.Price)
                .Select(line => new[] { line.Then! });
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
            .. Eligible(candidate, lines).OrderByDescending(line => line.Price)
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

    /// <summary>Takes what an offer uses out of what is left for others, and returns it.</summary>
    private static IReadOnlyList<MatchedLine> Use(
        OrderOffer offer, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        switch (offer.Candidate)
        {
            case BuyXGetYCandidate reward:
                return UseReward(reward, offer.Quantity, lines, left);
            case BundleCandidate { Terms.Items: var items }:
                MatchedLine[] sets =
                    [.. items.Select(item => new MatchedLine(item.ProductId, offer.Quantity * item.Quantity))];
                foreach (MatchedLine line in sets)
                    left[line.ProductId] -= line.Quantity;
                return sets;
            case MixAndMatchCandidate:
                foreach (MatchedLine line in offer.Matched)
                    left[line.ProductId] -= line.Quantity;
                return offer.Matched;
            default:
                throw NotSupported(offer.Candidate);
        }
    }

    private static IReadOnlyList<MatchedLine> UseReward(
        BuyXGetYCandidate candidate, decimal quantity, IReadOnlyList<OfferLine> lines, Dictionary<Guid, decimal> left)
    {
        BuyXGetYPromotion terms = candidate.Terms;
        List<MatchedLine> used = [];
        if (!terms.IsFree)
        {
            left[terms.RewardProductId] -= quantity;
            used.Add(new MatchedLine(terms.RewardProductId, quantity));
        }

        decimal needed = Math.Ceiling(quantity / terms.RewardQuantity) * terms.TriggerQuantity;
        foreach (OfferLine line in Triggers(candidate, lines))
        {
            decimal taken = Math.Min(needed, left[line.ProductId]);
            if (taken == 0m)
                continue;
            left[line.ProductId] -= taken;
            needed -= taken;
            used.Add(new MatchedLine(line.ProductId, taken));
        }

        // A product can earn its own reward, and is then in both parts.
        return
        [
            .. used.GroupBy(line => line.ProductId, line => line.Quantity)
                .Select(line => new MatchedLine(line.Key, line.Sum()))
        ];
    }

    private static IEnumerable<OfferLine> Triggers(BuyXGetYCandidate candidate, IReadOnlyList<OfferLine> lines) =>
        lines.Where(line =>
            line.Unit == candidate.Terms.TriggerUnit && candidate.TriggerIds.Contains(line.ProductId));

    private static IEnumerable<OfferLine> Eligible(MixAndMatchCandidate candidate, IReadOnlyList<OfferLine> lines) =>
        lines.Where(line => line.Unit == UnitOfMeasure.Each && candidate.ProductIds.Contains(line.ProductId));

    private static NotSupportedException NotSupported(OfferCandidate candidate) =>
        new($"{candidate.GetType().Name} cannot be worked out.");
}
