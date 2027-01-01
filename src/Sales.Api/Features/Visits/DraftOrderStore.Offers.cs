using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    /// <summary>What an order's offers depend on of its own lines, which stays as it is when the order changes.</summary>
    /// <param name="Priced">Every line that the customer pays for and that has a price.</param>
    /// <param name="Lines">Those of them that can count towards promotions, from <see cref="OfferInput.LinesFor" />.</param>
    /// <param name="Units">The unit of every line, also of those that are free.</param>
    private sealed record OrderSnapshot(
        PricedLine[] Priced, OfferLine[] Lines, (Guid ProductId, UnitOfMeasure Unit)[] Units);

    /// <summary>
    ///     The promotions that an order's lines can count towards, with what it takes to work them out. One read can be for
    ///     several snapshots of an order, because a promotion does nothing for lines that do not count towards it.
    /// </summary>
    /// <param name="Uses">The promotions that use lines.</param>
    /// <param name="Rewards">The products that they give, as far as the rep may see them.</param>
    private sealed record PromotionData(
        IReadOnlyList<Promotion> Uses,
        ILookup<int, Guid> InRanges,
        ILookup<int, Guid> InCategories,
        IReadOnlyDictionary<Guid, RepProduct> Rewards,
        IReadOnlyList<SpendThresholdPromotion> Thresholds);

    /// <summary>
    ///     Works out the offers that a rep's draft with these lines would have, without storing anything. An order that is
    ///     taken on a call is stored only with the call, so until then nothing else knows its lines.
    /// </summary>
    /// <param name="lines">Without the same product twice.</param>
    /// <returns>Null when the rep cannot start a draft at the location.</returns>
    public async Task<UnsavedOrderOffers?> FindUnsavedOffersAsync(
        int locationId, string repId, IReadOnlyList<OrderEntry> lines, CancellationToken cancellationToken = default)
    {
        if (!await CanDraftAsync(locationId, repId, cancellationToken))
            return null;

        Guid[] productIds = [.. lines.Select(line => line.ProductId)];
        Dictionary<Guid, RepProduct> visible = (await products.ReadAtAsync(locationId, repId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = repId,
            State = LocationOrderState.Draft,
            CapturedAtUtc = timeProvider.GetUtcNow(),
            Lines =
            [
                .. lines.Select(line => new LocationOrderLine
                {
                    ProductId = line.ProductId, Quantity = line.Quantity, Unit = line.Unit
                })
            ]
        };
        DescribedOffers described = await EvaluateOrderOffersAsync(
            order, LocationOrderState.Draft, repId, canEdit: true, visible, branch: null, cancellationToken);
        return new UnsavedOrderOffers(
            described.Offers,
            described.WithinReach,
            [.. described.LineOffers.Select(used => new UnsavedLineOffers(used.Key, [.. used]))]);
    }

    /// <summary>
    ///     Finds the offers that a change took away. There are none when the customer saves as much as before, because a
    ///     better offer then took their place.
    /// </summary>
    /// <param name="isPending">
    ///     Whether the order is submitted. A draft still has an offer whose reward the rep only has to put back.
    /// </param>
    private static OrderOffer[] FindLost(
        IReadOnlyList<OrderOffer> before, IReadOnlyList<OrderOffer> after, bool isPending) =>
        after.Sum(offer => offer.Worth) >= before.Sum(offer => offer.Worth)
            ? []
            :
            [
                .. before.Where(offer => !after.Any(kept =>
                    kept.Promotion.Id == offer.Promotion.Id && (kept.Applies || !isPending)))
            ];

    /// <summary>
    ///     Works out the offers that an order earns now. A draft follows the promotions that count today for its customer. A submitted order also
    ///     keeps those that it has already, whatever happened to them since, and its lines count at their fixed prices.
    /// </summary>
    /// <param name="sold">The products on a draft that the rep may see. A submitted order does not need them.</param>
    private async Task<IReadOnlyList<OrderOffer>> FindOffersAsync(
        LocationOrder order, IReadOnlyDictionary<Guid, RepProduct> sold, CancellationToken cancellationToken) =>
        (await ReadOfferInputAsync(order, sold, cancellationToken)).FindOffers();

    /// <summary>
    ///     Finds the offers that a submitted order has, with what they use of its lines, which is not stored for every kind.
    ///     One that would not come out as it was fixed is left out.
    /// </summary>
    private static IEnumerable<OrderOffer> FindFixedOffers(LocationOrder order, OfferInput input)
    {
        Dictionary<int, LocationOrderOffer> stored = order.Offers.ToDictionary(offer => offer.PromotionId);
        return OrderOffers.Find(input.Lines, input.Candidates.Where(candidate => stored.ContainsKey(candidate.Promotion.Id)))
            .Where(offer => stored[offer.Promotion.Id] is var kept &&
                (kept.Quantity, kept.Discount) == (offer.Quantity, offer.Discount));
    }

    /// <summary>Reads what an order's offers depend on, as <see cref="FindOffersAsync" /> describes it.</summary>
    private async Task<OfferInput> ReadOfferInputAsync(
        LocationOrder order, IReadOnlyDictionary<Guid, RepProduct> sold, CancellationToken cancellationToken)
    {
        OrderSnapshot snapshot = TakeSnapshot(order, sold);
        return BuildOfferInput(order, snapshot, await ReadPromotionsAsync(order, [snapshot], cancellationToken));
    }

    private static OrderSnapshot TakeSnapshot(LocationOrder order, IReadOnlyDictionary<Guid, RepProduct> sold)
    {
        // The price that each line has before the rep lowers it. A draft has none for a product that is hidden or is sold
        // by another unit now.
        PricedLine[] priced =
        [
            .. order.Lines.Where(IsPaid)
                .Select(line => (Line: line, Price: line.PriceBeforeOverride ?? line.UnitPrice ??
                    (sold.GetValueOrDefault(line.ProductId) is { } product && product.Measure.Unit == line.Unit
                        ? product.PriceAt(line.Quantity)
                        : null)))
                .Where(line => line.Price is not null)
                .Select(line => new PricedLine(
                    line.Line.ProductId,
                    line.Line.Quantity,
                    line.Line.Unit,
                    line.Price!.Value,
                    line.Line.OverridePrice,
                    IsAgreed: line.Line.PriceBeforeOverride is not null))
        ];
        return new OrderSnapshot(
            priced, OfferInput.LinesFor(priced), [.. order.Lines.Select(line => (line.ProductId, line.Unit))]);
    }

    private static OfferInput BuildOfferInput(LocationOrder order, OrderSnapshot snapshot, PromotionData promotions) =>
        new(snapshot.Priced, snapshot.Lines,
            BuildCandidates(promotions, order.Offers, order.State == LocationOrderState.Pending ? snapshot.Units : []),
            promotions.Thresholds);

    private Task<List<SpendThresholdPromotion>> ReadThresholdsAsync(
        LocationOrder order, CancellationToken cancellationToken)
    {
        int[] keptIds = [.. order.Offers.Select(offer => offer.PromotionId)];
        IQueryable<int> live = db.LiveFor(order.LocationId, Today).Select(p => p.Id);
        return db.Promotions.AsNoTracking().OfType<SpendThresholdPromotion>()
            .Where(p => keptIds.Contains(p.Id) || live.Contains(p.Id))
            .ToListAsync(cancellationToken);
    }

    private static ILookup<int, Guid> EmptyProductLookup =>
        Array.Empty<(int, Guid)>().ToLookup(link => link.Item1, link => link.Item2);

    /// <summary>
    ///     Finds the offers that an order is close to. Every product that it asks for is one that the rep can order now.
    /// </summary>
    /// <param name="sold">The products on the order that the rep may see.</param>
    private async Task<IReadOnlyList<DraftOfferWithinReach>> FindWithinReachAsync(
        LocationOrder order, OfferInput input, OrderOffers.Matches matches,
        IReadOnlyDictionary<Guid, RepProduct> sold, BuyerBranch? branch, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, RepProduct> known = branch?.Catalogue ??
            await LoadKnownProductsAsync(order, input, sold, cancellationToken);
        IReadOnlyList<OfferWithinReach> close = OrderOffers.FindWithinReach(
            input.Lines, input.Candidates, (id, atLeast) => TryRaiseLine(order, input, known, id, atLeast), matches);
        IReadOnlySet<Guid> visible = branch?.Visible ?? await ReadVisibleAsync(
            order.RepId,
            close.Select(offer => offer.Candidate.Promotion).OfType<MixAndMatchPromotion>().SelectMany(mix => mix.NamedProductIds),
            cancellationToken);
        List<DraftOfferWithinReach> found =
            [.. close.Select(offer => ToWithinReachOffer(order, offer, known, visible))];
        if (input.FindSpendWithinReach(matches.Offers) is { } spend)
            found.Add(ToSpendWithinReachOffer(spend));
        return [.. found.OrderByDescending(offer => offer.Saving).Take(MaxWithinReach)];
    }

    private async Task<Dictionary<Guid, RepProduct>> LoadKnownProductsAsync(
        LocationOrder order, OfferInput input, IReadOnlyDictionary<Guid, RepProduct> sold, CancellationToken cancellationToken)
    {
        Dictionary<Guid, RepProduct> known = new(sold);

        // Only a bundle can need a product that is not on the order.
        Guid[] unread =
        [
            .. input.Candidates.OfType<BundleCandidate>().SelectMany(bundle => bundle.Terms.NamedProductIds)
                .Except(known.Keys)
        ];
        if (unread.Length > 0)
            foreach (RepProduct product in await products.ReadAtAsync(order.LocationId, order.RepId, unread, cancellationToken))
                known[product.Id] = product;
        return known;
    }

    // The line that a product would have if the rep ordered at least this much of it. Null when they cannot, or when
    // the line would not count, because its price is one that the rep agreed on a submitted order.
    private static OfferLine? TryRaiseLine(
        LocationOrder order, OfferInput input, IReadOnlyDictionary<Guid, RepProduct> known, Guid productId, decimal atLeast)
    {
        if (known.GetValueOrDefault(productId) is not { IsOrderable: true } product)
            return null;
        LocationOrderLine? line = FindLine(order, productId);
        if (!CanAddOrRaiseLine(order, input, line, productId, atLeast, product))
            return null;

        bool isPending = order.State == LocationOrderState.Pending;
        ProductMeasure measure = isPending && line is not null ? MeasureOf(line, product) : product.Measure;
        decimal quantity = measure.AtLeast(atLeast);

        // What a submitted order has already is not part of what is left.
        decimal taken = isPending && line is not null ? quantity - line.Quantity : quantity;
        return quantity > CallLimits.MaxOrderQuantity || taken > product.RunOutRemaining
            ? null
            : new OfferLine(productId, quantity, measure.Unit, line?.UnitPrice ?? product.PriceAt(quantity));
    }

    private static bool CanAddOrRaiseLine(
        LocationOrder order,
        OfferInput input,
        LocationOrderLine? line,
        Guid productId,
        decimal atLeast,
        RepProduct product) =>
        line is null
            ? CountLines(order) < CallLimits.MaxOrderLines &&
              (order.State != LocationOrderState.Pending ||
               !HasOtherUnit(order, new OrderEntry(productId, atLeast, product.Measure.Unit)))
            : input.Lines.Any(counted => counted.ProductId == productId);

    private static DraftOfferWithinReach ToWithinReachOffer(
        LocationOrder order, OfferWithinReach offer, IReadOnlyDictionary<Guid, RepProduct> known, IReadOnlySet<Guid> visible) =>
        new(
            offer.Candidate.Promotion.Id,
            PromotionTerms.Of(offer.Candidate.Promotion, visible.Contains),
            [
                .. offer.Missing.Select(missing => new MissingProduct(
                    missing.ProductId is { } id ? new NamedProduct(id, known[id].Sku, known[id].Name) : null,
                    missing.Quantity,
                    missing.Unit,
                    missing.ProductId is not { } product || FindLine(order, product) is not null))
            ],
            0m,
            offer.Gains,
            offer.Saving,
            0m,
            offer.IsRepeat);

    private static DraftOfferWithinReach ToSpendWithinReachOffer(SpendWithinReach spend) =>
        new(
            spend.Promotion.Id,
            PromotionTerms.Of(spend.Promotion),
            [],
            spend.MoreSpend,
            1m,
            spend.Promotion.OrderDiscount - spend.InsteadOf,
            spend.InsteadOf,
            false);

    /// <summary>Reads the promotions that the lines of any of an order's snapshots can count towards.</summary>
    private async Task<PromotionData> ReadPromotionsAsync(
        LocationOrder order, OrderSnapshot[] snapshots, CancellationToken cancellationToken)
    {
        Guid[] productIds = [.. snapshots.SelectMany(snapshot => snapshot.Lines).Select(line => line.ProductId).Distinct()];
        List<Promotion> promotions = productIds.Length == 0
            ? []
            : await QueryCandidatePromotionsAsync(db.LiveFor(order.LocationId, Today),
                [.. order.Offers.Select(offer => offer.PromotionId)], productIds, cancellationToken);
        var (inRanges, inCategories) = await ReadMembershipsAsync(promotions, productIds, cancellationToken);
        Dictionary<Guid, RepProduct> rewards = await ReadRewardProductsAsync(
            order, [.. promotions.OfType<BuyXGetYPromotion>()], cancellationToken);
        List<SpendThresholdPromotion> thresholds = snapshots.Any(snapshot => snapshot.Priced.Length > 0)
            ? await ReadThresholdsAsync(order, cancellationToken)
            : [];
        return new PromotionData(promotions, inRanges, inCategories, rewards, thresholds);
    }

    private static OfferCandidate[] BuildCandidates(
        PromotionData promotions, ICollection<LocationOrderOffer> stored, (Guid ProductId, UnitOfMeasure Unit)[] pendingUnits) =>
    [
        .. promotions.Uses.OfType<BuyXGetYPromotion>()
            .Select(p => BuildBuyXGetYCandidate(stored, pendingUnits, p, promotions)).OfType<BuyXGetYCandidate>(),
        .. promotions.Uses.OfType<BundlePromotion>().Select(bundle => new BundleCandidate(bundle)),
        .. promotions.Uses.OfType<MixAndMatchPromotion>()
            .Select(mix => new MixAndMatchCandidate(mix, BuildMixProducts(stored, mix, promotions)))
    ];

    private Task<List<Promotion>> QueryCandidatePromotionsAsync(
        IQueryable<Promotion> livePromotions, int[] keptIds, Guid[] productIds, CancellationToken cancellationToken)
    {
        IQueryable<int> live = livePromotions.Select(p => p.Id);
        return db.Promotions.AsNoTracking().WithNames()
            .Where(p => (keptIds.Contains(p.Id) || (live.Contains(p.Id) &&
                 (((BuyXGetYPromotion)p).TriggerRange == null || !((BuyXGetYPromotion)p).TriggerRange!.IsArchived) &&
                 (((MixAndMatchPromotion)p).Range == null || !((MixAndMatchPromotion)p).Range!.IsArchived))) &&
                (productIds.Contains(((BuyXGetYPromotion)p).TriggerProductId!.Value) ||
                 db.RangeProducts.Any(link => link.RangeId == ((BuyXGetYPromotion)p).TriggerRangeId &&
                     productIds.Contains(link.ProductId)) ||
                 (p is BundlePromotion && ((BundlePromotion)p).Items.Any(item => productIds.Contains(item.ProductId))) ||

                 // Which products a category has beneath it takes the whole tree, so that is worked out below.
                 (p is MixAndMatchPromotion && (keptIds.Contains(p.Id) || ((MixAndMatchPromotion)p).CategoryId != null ||
                     ((MixAndMatchPromotion)p).Products.Any(product => productIds.Contains(product.ProductId)) ||
                     db.RangeProducts.Any(link => link.RangeId == ((MixAndMatchPromotion)p).RangeId &&
                         productIds.Contains(link.ProductId))))))
            .ToListAsync(cancellationToken);
    }

    private async Task<(ILookup<int, Guid> InRanges, ILookup<int, Guid> InCategories)> ReadMembershipsAsync(
        IReadOnlyList<Promotion> promotions, Guid[] productIds, CancellationToken cancellationToken)
    {
        MixAndMatchPromotion[] mixes = [.. promotions.OfType<MixAndMatchPromotion>()];
        int?[] rangeIds =
        [
            .. promotions.OfType<BuyXGetYPromotion>().Select(p => p.TriggerRangeId)
                .Concat(mixes.Select(p => p.RangeId)).Where(id => id is not null).Distinct()
        ];
        ILookup<int, Guid> inRanges = rangeIds.Length == 0
            ? EmptyProductLookup
            : (await db.RangeProducts.AsNoTracking()
                .Where(link => rangeIds.Contains(link.RangeId) && productIds.Contains(link.ProductId))
                .ToListAsync(cancellationToken))
            .ToLookup(link => link.RangeId, link => link.ProductId);
        ILookup<int, Guid> inCategories = mixes.Any(mix => mix.CategoryId is not null)
            ? await ReadCategoriesAboveAsync(productIds, cancellationToken)
            : EmptyProductLookup;
        return (inRanges, inCategories);
    }

    private async Task<Dictionary<Guid, RepProduct>> ReadRewardProductsAsync(
        LocationOrder order, BuyXGetYPromotion[] rewarding, CancellationToken cancellationToken) =>
        rewarding.Length == 0
            ? []
            : (await products.ReadAtAsync(order.LocationId, order.RepId,
                [.. rewarding.Select(p => p.RewardProductId).Distinct()], cancellationToken))
                .ToDictionary(product => product.Id);

    // What an order has matched already still counts after it has left the range or the category.
    private static HashSet<Guid> BuildMixProducts(
        ICollection<LocationOrderOffer> stored, MixAndMatchPromotion mix, PromotionData promotions) =>
    [
        .. mix.RangeId is { } range ? promotions.InRanges[range]
            : mix.CategoryId is { } category ? promotions.InCategories[category]
            : mix.NamedProductIds,
        .. stored.Where(offer => offer.PromotionId == mix.Id)
            .SelectMany(offer => offer.Matches).Select(match => match.ProductId)
    ];

    // A new offer needs a reward that the rep can order. One that the order has already keeps its reward, which can
    // only go down once the product is off sale.
    private static BuyXGetYCandidate? BuildBuyXGetYCandidate(
        ICollection<LocationOrderOffer> stored, (Guid ProductId, UnitOfMeasure Unit)[] pendingUnits,
        BuyXGetYPromotion promotion, PromotionData promotions)
    {
        RepProduct? reward = promotions.Rewards.GetValueOrDefault(promotion.RewardProductId);
        bool isOnSale = reward is { IsOrderable: true } && reward.Measure.Unit == promotion.RewardUnit;
        LocationOrderOffer? kept = stored.SingleOrDefault(offer => offer.PromotionId == promotion.Id);
        if (!isOnSale && kept is null)
            return null;

        // A submitted order keeps one unit for a product, so that it can be despatched as a whole.
        if (promotion.IsFree && kept is null &&
            pendingUnits.Any(line => line.ProductId == promotion.RewardProductId && line.Unit != promotion.RewardUnit))
            return null;

        HashSet<Guid> triggers = promotion.TriggerProductId is { } bought
            ? [bought]
            : promotions.InRanges[promotion.TriggerRangeId!.Value].ToHashSet();
        return new BuyXGetYCandidate(promotion, triggers, reward, isOnSale ? CallLimits.MaxOrderQuantity : kept!.Quantity);
    }

    /// <summary>Finds the products that are in or beneath each category, among those given.</summary>
    private async Task<ILookup<int, Guid>> ReadCategoriesAboveAsync(
        Guid[] productIds, CancellationToken cancellationToken)
    {
        Dictionary<int, int?> parents = await db.Categories.AsNoTracking()
            .ToDictionaryAsync(category => category.Id, category => category.ParentId, cancellationToken);
        var items = await db.CatalogItems.AsNoTracking()
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new { item.Id, item.CategoryId })
            .ToListAsync(cancellationToken);
        return items
            .SelectMany(item => Above(item.CategoryId).Select(categoryId => (categoryId, item.Id)))
            .ToLookup(link => link.categoryId, link => link.Id);

        IEnumerable<int> Above(int? categoryId)
        {
            for (int? next = categoryId; next is { } id; next = parents.GetValueOrDefault(id))
                yield return id;
        }
    }

    private async Task<bool> IsInOfferAsync(
        LocationOrder order, LocationOrderLine line, CancellationToken cancellationToken)
    {
        Guid[] productIds = [.. order.Lines.Select(l => l.ProductId).Distinct()];
        Dictionary<Guid, RepProduct> sold = (await products.ReadAtAsync(
            order.LocationId, order.RepId, productIds, cancellationToken)).ToDictionary(product => product.Id);
        return (await FindOffersAsync(order, sold, cancellationToken))
            .Any(offer => offer.ProductIds.Contains(line.ProductId));
    }

    /// <summary>Stores the offers that apply on an order that is submitted, with their free rewards as lines.</summary>
    private static void FixOffers(LocationOrder order, IReadOnlyList<OrderOffer> offers)
    {
        OrderOffer[] applied = [.. offers.Where(offer => offer.Applies)];
        SyncStoredOffers(order, applied);
        SyncRewardLines(order, applied);

        HashSet<Guid> inOffer = [.. applied.SelectMany(offer => offer.ProductIds)];
        foreach (LocationOrderLine line in order.Lines.Where(IsPaid))
            line.IsInOffer = inOffer.Contains(line.ProductId);
    }

    private static void SyncStoredOffers(LocationOrder order, OrderOffer[] applied)
    {
        foreach (LocationOrderOffer gone in order.Offers
                     .Where(stored => applied.All(offer => offer.Promotion.Id != stored.PromotionId)).ToArray())
            order.Offers.Remove(gone);
        foreach (OrderOffer offer in applied)
        {
            LocationOrderOffer? stored = order.Offers.SingleOrDefault(o => o.PromotionId == offer.Promotion.Id);
            if (stored is not null)
                (stored.Quantity, stored.Discount) = (offer.Quantity, offer.Discount);
            else
                order.Offers.Add(stored = new LocationOrderOffer
                {
                    PromotionId = offer.Promotion.Id, Quantity = offer.Quantity, Discount = offer.Discount
                });
            FixMatches(stored, offer.Matched);
        }
    }

    private static void SyncRewardLines(LocationOrder order, OrderOffer[] applied)
    {
        LocationOrderLine[] rewards = [.. RewardLinesOf(applied)];
        foreach (LocationOrderLine gone in order.Lines
                     .Where(line => line.IsReward && rewards.All(reward => reward.ProductId != line.ProductId)).ToArray())
            order.Lines.Remove(gone);
        foreach (LocationOrderLine reward in rewards)
            if (order.Lines.SingleOrDefault(line => line.IsReward && line.ProductId == reward.ProductId) is { } line)
                line.Quantity = reward.Quantity;
            else
                order.Lines.Add(reward);
    }

    private static void FixMatches(LocationOrderOffer stored, IReadOnlyList<MatchedLine> matched)
    {
        foreach (OfferMatch gone in stored.Matches
                     .Where(match => matched.All(line => line.ProductId != match.ProductId)).ToArray())
            stored.Matches.Remove(gone);
        foreach (MatchedLine line in matched)
        {
            if (stored.Matches.SingleOrDefault(match => match.ProductId == line.ProductId) is { } match)
                match.Quantity = line.Quantity;
            else
                stored.Matches.Add(new OfferMatch { ProductId = line.ProductId, Quantity = line.Quantity });
        }
    }

    /// <summary>What offers give free, with one line for each product however many offers give it.</summary>
    private static IEnumerable<LocationOrderLine> RewardLinesOf(IEnumerable<OrderOffer> offers) =>
        FreeReward.Of(offers).Select(reward => new LocationOrderLine
        {
            ProductId = reward.ProductId,
            IsReward = true,
            Quantity = reward.Quantity,
            Unit = reward.Unit,
            UnitPrice = 0m
        });

    /// <summary>
    ///     Describes offers that were just worked out. The rep may see every product that those on a draft use. A submitted
    ///     order can have one that they may not.
    /// </summary>
    private async Task<IReadOnlyList<DraftOrderOffer>> DescribeOffersAsync(
        IReadOnlyList<OrderOffer> earned, string? repId, CancellationToken cancellationToken)
    {
        HashSet<Guid> visible = await ReadVisibleAsync(
            repId, earned.SelectMany(offer => offer.Promotion.NamedProductIds.Concat(offer.ProductIds)), cancellationToken);
        return DescribeOffers(earned, visible);
    }

    private static IReadOnlyList<DraftOrderOffer> DescribeOffers(
        IReadOnlyList<OrderOffer> earned, IReadOnlySet<Guid> visible) =>
    [
        .. earned.Select(offer => new DraftOrderOffer(
            offer.Promotion.Id,

            // Only a mix and match also names products that it can do without.
            (offer.Promotion is MixAndMatchPromotion ? offer.ProductIds : offer.Promotion.NamedProductIds).All(visible.Contains)
                ? PromotionTerms.Of(offer.Promotion, visible.Contains)
                : null,
            offer.Earned,
            offer.Quantity,
            offer.Discount)
        {
            Saving = offer.Worth
        })
    ];

    /// <summary>Finds the products that the rep may see, among those given.</summary>
    private async Task<HashSet<Guid>> ReadVisibleAsync(
        string? repId, IEnumerable<Guid> productIds, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. productIds.Distinct()];
        return ids.Length == 0
            ? []
            : await products.VisibleTo(repId).Where(item => ids.Contains(item.Id)).Select(item => item.Id)
                .ToHashSetAsync(cancellationToken);
    }

    /// <summary>Describes the offers that a submitted order has.</summary>
    /// <param name="sold">The products on the order that the rep may see.</param>
    private async Task<IReadOnlyList<DraftOrderOffer>> DescribeOffersAsync(
        LocationOrder order,
        string? repId,
        IReadOnlyDictionary<Guid, RepProduct> sold,
        CancellationToken cancellationToken)
    {
        List<LocationOrderOffer> offers = await SavedOffer.ReadAsync(db, order.Id, cancellationToken);
        HashSet<Guid> visible = await ReadVisibleAsync(repId, SavedOffer.ProductsOf(offers), cancellationToken);
        return offers.ConvertAll(offer => new DraftOrderOffer(
            offer.PromotionId,
            SavedOffer.From(offer, visible.Contains).Terms,
            offer.Quantity,
            offer.Quantity,
            offer.Discount)
        {
            Saving = offer.Promotion is not BuyXGetYPromotion { IsFree: true } free ? offer.Discount
                : sold.GetValueOrDefault(free.RewardProductId) is { } reward && reward.Measure.Unit == free.RewardUnit
                    ? Quantities.Cost(offer.Quantity, reward.PriceAt(offer.Quantity))
                    : null
        });
    }
}
