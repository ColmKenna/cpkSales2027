using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

// The reps' tablet app compiles this file too, so that an order costs the same there as when the server checks it. It must
// not need the database.

/// <summary>What the price of a product, and what a promotion makes of it, depend on in a snapshot.</summary>
/// <param name="Breaks">Every quantity break for the unit, smallest quantity first.</param>
internal sealed record ProductFacts(
    Guid Id,
    decimal BasePrice,
    UnitOfMeasure Unit,
    decimal Minimum,
    decimal Step,
    ProductAvailability Availability,
    decimal? RunOutRemaining,
    PriceStep[] Breaks);

/// <param name="PercentOff">What it takes off every product, or null for a price-list tier.</param>
/// <param name="Products">Its own terms for some products.</param>
internal sealed record TierFacts(int Id, string Name, decimal? PercentOff, TierProductFacts[] Products);

/// <param name="Unit">What the terms were set for.</param>
internal sealed record TierProductFacts(Guid ProductId, decimal? FixedPrice, decimal? PercentOff, UnitOfMeasure Unit);

/// <summary>A promotion. Exactly one of the four shapes is set.</summary>
/// <param name="IsForEveryone">Whether it is for every customer. Otherwise it is for those in one of the next two lists.</param>
/// <param name="ProductIds">The products that count towards a mix and match, or that earn the reward of a Buy X Get Y.</param>
internal sealed record PromotionFacts(
    int Id,
    DateOnly StartsOn,
    DateOnly? EndsOn,
    bool IsForEveryone,
    int[] PriceTierIds,
    int[] CustomerIds,
    Guid[] ProductIds)
{
    public RewardFacts? Reward { get; init; }
    public BundleFacts? Bundle { get; init; }
    public MixFacts? Mix { get; init; }
    public SpendFacts? Spend { get; init; }

    /// <summary>Whether it counts for a customer on a day. It starts and ends with whole days.</summary>
    public bool CountsFor(int customerId, IReadOnlyCollection<int> tierIds, DateOnly day) =>
        StartsOn <= day && !(EndsOn < day) &&
        (IsForEveryone || CustomerIds.Contains(customerId) || PriceTierIds.Any(tierIds.Contains));
}

/// <param name="IsRange">Whether any product of a range earns it, instead of one product.</param>
internal sealed record RewardFacts(
    bool IsRange,
    decimal TriggerQuantity,
    UnitOfMeasure TriggerUnit,
    Guid ProductId,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal Price,
    int? MaxRepeats);

internal sealed record BundleFacts(decimal Price, BundleItemFacts[] Items);

internal sealed record BundleItemFacts(Guid ProductId, decimal Quantity, UnitOfMeasure Unit);

internal sealed record MixFacts(int Quantity, decimal Price);

internal sealed record SpendFacts(decimal MinimumSpend, decimal Discount);

/// <summary>What the customer buys of a product.</summary>
/// <param name="OverridePrice">The lower price that the rep gives, or null.</param>
internal sealed record BoughtLine(Guid ProductId, decimal Quantity, UnitOfMeasure Unit, decimal? OverridePrice);

/// <summary>Indexes snapshot rows with the same first match as Array.Find.</summary>
internal sealed class SnapshotIndex<TKey, TRow> where TKey : notnull where TRow : class
{
    private readonly Dictionary<TKey, TRow> _rows;

    public SnapshotIndex(TRow[] source, Func<TRow, TKey> key)
    {
        Source = source;
        _rows = new(source.Length);
        foreach (TRow row in source)
            _rows.TryAdd(key(row), row);
    }

    public TRow[] Source { get; }

    public TRow? Find(TKey key) => _rows.GetValueOrDefault(key);
}

/// <summary>Works out what products cost a customer on a day, and which offers they earn, from a snapshot alone.</summary>
/// <param name="find">Finds a product, or returns null when the rep may not see it.</param>
/// <param name="tiers">Those of the customer.</param>
/// <param name="promotions">Those that count for the customer on the day.</param>
internal sealed class SnapshotPrices(
    Func<Guid, ProductFacts?> find, TierFacts[] tiers, PromotionFacts[] promotions)
{
    private readonly Dictionary<Guid, RepProduct?> _products = [];

    private (TierFacts Tier, SnapshotIndex<Guid, TierProductFacts> Overrides)[] IndexedTiers =>
        field ??= [.. tiers.Select(tier => (tier, new SnapshotIndex<Guid, TierProductFacts>(
            tier.Products, row => row.ProductId)))];

    /// <summary>
    ///     How much the rep may give free of charge in the month of a day. The allowance starts afresh with each month, also
    ///     after a snapshot.
    /// </summary>
    /// <param name="takenAt">When the snapshot was taken, in the reps' local time.</param>
    /// <param name="remaining">What was left of the allowance then.</param>
    public static decimal FreeOn(DateOnly day, DateTimeOffset takenAt, decimal remaining, int perMonth) =>
        day.Year > takenAt.Year || (day.Year == takenAt.Year && day.Month > takenAt.Month) ? perMonth : remaining;

    /// <summary>Returns a product at the customer's prices, without its code and name.</summary>
    public RepProduct? Find(Guid productId)
    {
        if (!_products.TryGetValue(productId, out RepProduct? product))
            _products[productId] = product = find(productId) is { } facts ? Price(facts) : null;
        return product;
    }

    /// <summary>
    ///     Gathers what the offers of an order depend on. A line does not count while its product is hidden or sold by
    ///     another unit.
    /// </summary>
    public OfferInput ReadOfferInput(IEnumerable<BoughtLine> bought)
    {
        PricedLine[] priced =
        [
            .. bought.Select(line => (Line: line, Product: Find(line.ProductId)))
                .Where(line => line.Product?.Measure.Unit == line.Line.Unit)
                .Select(line => new PricedLine(
                    line.Line.ProductId,
                    line.Line.Quantity,
                    line.Line.Unit,
                    line.Product!.PriceAt(line.Line.Quantity),
                    line.Line.OverridePrice))
        ];
        OfferLine[] lines = OfferInput.LinesFor(priced);
        return new OfferInput(
            priced,
            lines,
            lines.Length == 0 ? [] : [.. promotions.Select(ToCandidate).OfType<OfferCandidate>()],
            priced.Length == 0
                ? []
                :
                [
                    .. promotions.Where(promotion => promotion.Spend is not null).Select(promotion =>
                        new SpendThresholdPromotion
                        {
                            Id = promotion.Id,
                            Name = string.Empty,
                            NormalizedName = string.Empty,
                            CreatedAtUtc = default,
                            MinimumSpend = promotion.Spend!.MinimumSpend,
                            OrderDiscount = promotion.Spend.Discount
                        })
                ]);
    }

    // The rules don't look at a promotion's name or age, so those stay empty.
    private OfferCandidate? ToCandidate(PromotionFacts promotion)
    {
        if (promotion.Bundle is { } bundle)
            return new BundleCandidate(new BundlePromotion
            {
                Id = promotion.Id,
                Name = string.Empty,
                NormalizedName = string.Empty,
                CreatedAtUtc = default,
                BundlePrice = bundle.Price,
                Items =
                [
                    .. bundle.Items.Select(item => new BundleItem
                    {
                        ProductId = item.ProductId, Quantity = item.Quantity, Unit = item.Unit
                    })
                ]
            });
        if (promotion.Mix is { } mix)
            return new MixAndMatchCandidate(
                new MixAndMatchPromotion
                {
                    Id = promotion.Id,
                    Name = string.Empty,
                    NormalizedName = string.Empty,
                    CreatedAtUtc = default,
                    SetQuantity = mix.Quantity,
                    SetPrice = mix.Price
                },
                promotion.ProductIds.ToHashSet());

        // The rep must be able to order the reward.
        if (promotion.Reward is not { } reward || Find(reward.ProductId) is not { IsOrderable: true } product ||
            product.Measure.Unit != reward.Unit)
            return null;
        return new BuyXGetYCandidate(
            new BuyXGetYPromotion
            {
                Id = promotion.Id,
                Name = string.Empty,
                NormalizedName = string.Empty,
                CreatedAtUtc = default,
                TriggerProductId = reward.IsRange ? null : promotion.ProductIds[0],

                // A snapshot has the products of the range instead of its id, which only has to be there.
                TriggerRangeId = reward.IsRange ? 0 : null,
                TriggerQuantity = reward.TriggerQuantity,
                TriggerUnit = reward.TriggerUnit,
                RewardProductId = reward.ProductId,
                RewardQuantity = reward.Quantity,
                RewardUnit = reward.Unit,
                RewardPrice = reward.Price,
                MaxRepeats = reward.MaxRepeats
            },
            promotion.ProductIds.ToHashSet(),
            product,
            CallLimits.MaxOrderQuantity);
    }

    private RepProduct Price(ProductFacts product)
    {
        CustomerPrice price = CustomerPrice.Choose(product.BasePrice, IndexedTiers.Select(indexed =>
        {
            TierFacts tier = indexed.Tier;
            TierProductFacts? own = indexed.Overrides.Find(product.Id);
            return new TierCandidate(tier.Name, TierPricing.Resolve(
                product.BasePrice,
                product.Unit,
                tier.PercentOff,
                own is null ? TierTerms.None : new TierTerms(own.FixedPrice, own.PercentOff),
                own?.Unit));
        }));
        return new RepProduct(
            product.Id,
            string.Empty,
            string.Empty,
            price.Price,
            new ProductMeasure(product.Unit, product.Minimum, product.Step),
            product.Availability,
            product.RunOutRemaining)
        {
            BasePrice = product.BasePrice,
            TierPrices = price.Candidates,
            AllBreaks = product.Breaks,
            Breaks = PriceStep.Below(price.Price, product.Breaks)
        };
    }
}
