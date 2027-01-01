using System.Collections.Frozen;
using System.IO.Compression;
using System.Text.Json;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     What the prices in a snapshot follow from. It is kept, so that an order that a rep agreed offline can be checked
///     against the prices and offers that their tablet had, whatever has changed since.
/// </summary>
/// <param name="FreeRemaining">How much the rep could still give free of charge in the month of the snapshot.</param>
internal sealed record SnapshotFacts(
    decimal DiscountPercent,
    int FreePerMonth,
    decimal FreeRemaining,
    ProductFacts[] Products,
    TierFacts[] Tiers,
    PromotionFacts[] Promotions,
    PricedLocation[] Locations)
{
    // Packing a new snapshot needs neither index. Unpack builds both before publishing the facts.
    private readonly Lazy<FrozenDictionary<Guid, ProductFacts>> _products =
        new(() => Products.ToFrozenDictionary(product => product.Id));
    private readonly Lazy<FrozenDictionary<int, PricedLocation>> _locations =
        new(() => Locations.ToFrozenDictionary(location => location.Id));

    /// <summary>Allowed changes by Master Location. Older snapshots allowed no proposals.</summary>
    public Dictionary<int, RangeChange[]> RangeChanges { get; init; } = [];

    public static SnapshotFacts Of(SnapshotContent content) => new(
        content.Pricing.DiscountPercent,
        content.Pricing.FreePerMonth,
        content.Pricing.FreeRemaining,
        [
            .. content.Products.Select(product => new ProductFacts(
                product.Id,
                product.BasePrice,
                product.Unit,
                product.Minimum,
                product.Step,
                product.Availability,
                product.RunOutRemaining,
                [.. product.Breaks]))
        ],
        [
            .. content.Pricing.PriceTiers.Select(tier => new TierFacts(tier.Id, tier.Name, tier.PercentOff,
            [
                .. tier.Products.Select(own =>
                    new TierProductFacts(own.ProductId, own.FixedPrice, own.PercentOff, own.Unit))
            ]))
        ],
        [.. content.Pricing.Promotions.Select(Describe)],
        [
            .. content.Locations.Select(location =>
                new PricedLocation(location.Match.Id, location.CustomerId, [.. location.PriceTierIds])
                {
                    ProspectId = location.ProspectId
                })
        ])
    {
        RangeChanges = content.Locations.Where(location => location.Chain is not null)
            .ToDictionary(location => location.Match.Id, location => location.Chain!.ReviewedRanges
                .Select(range => range.AllowedChange())
                .OfType<RangeChange>()
                .ToArray())
    };

    /// <summary>Works out what things cost at a location on a day, or returns null when the snapshot does not have it.</summary>
    public SnapshotPrices? PricesAt(int locationId, DateOnly day) =>
        _locations.Value.TryGetValue(locationId, out PricedLocation? location) ? PricesFor(location, day) : null;

    /// <summary>
    ///     Works out what things cost at a prospect of the rep on a day. One that the snapshot has no location for was no
    ///     customer's, so it has no tiers and only the promotions for everyone.
    /// </summary>
    /// <param name="submissionId">See <see cref="Prospecting.Prospect.SubmissionId" />.</param>
    public SnapshotPrices PricesAtProspect(Guid submissionId, DateOnly day) => PricesFor(
        Array.Find(Locations, location => location.ProspectId == submissionId) ?? new PricedLocation(0, 0, []), day);

    private SnapshotPrices PricesFor(PricedLocation location, DateOnly day) => new(
        _products.Value.GetValueOrDefault,
        [.. Tiers.Where(tier => location.TierIds.Contains(tier.Id))],
        [.. Promotions.Where(promotion => promotion.CountsFor(location.CustomerId, location.TierIds, day))]);

    /// <summary>Makes it small enough to keep one for every sync of every rep.</summary>
    public byte[] Pack()
    {
        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Optimal))
            JsonSerializer.Serialize(brotli, this);
        return packed.ToArray();
    }

    public static SnapshotFacts Unpack(byte[] packed)
    {
        using var brotli = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        SnapshotFacts facts = JsonSerializer.Deserialize<SnapshotFacts>(brotli)!;
        _ = facts._products.Value;
        _ = facts._locations.Value;
        return facts;
    }

    // Approximate retained bytes including lookup tables, nested arrays and their elements.
    internal long EstimateBytes() =>
        512L + Products.Sum(p => 256L + 64L * p.Breaks.Length) +
        Locations.Sum(l => 128L + 4L * l.TierIds.Length) +
        Tiers.Sum(t => 128L + 2L * t.Name.Length + 96L * t.Products.Length) +
        Promotions.Sum(p => 384L + 4L * (p.PriceTierIds.Length + p.CustomerIds.Length) +
            16L * p.ProductIds.Length + 64L * (p.Bundle?.Items.Length ?? 0)) +
        RangeChanges.Values.Sum(changes => 96L + 8L * changes.Length);

    private static PromotionFacts Describe(SnapshotPromotion promotion)
    {
        var facts = new PromotionFacts(
            promotion.Id,
            promotion.StartsOn,
            promotion.EndsOn,
            promotion.IsForEveryone,
            [.. promotion.PriceTierIds],
            [.. promotion.CustomerIds],
            [.. promotion.ProductIds]);
        return promotion.Terms switch
        {
            BuyXGetYTerms terms => facts with
            {
                Reward = new RewardFacts(
                    terms.IsRange,
                    terms.TriggerQuantity,
                    terms.TriggerUnit,
                    promotion.RewardId!.Value,
                    terms.RewardQuantity,
                    terms.RewardUnit,
                    terms.RewardPrice,
                    terms.MaxRepeats)
            },
            BundleTerms terms => facts with
            {
                Bundle = new BundleFacts(
                    terms.Price,
                    [
                        .. promotion.BundleItems.Select(item =>
                            new BundleItemFacts(item.ProductId, item.Quantity, item.Unit))
                    ])
            },
            MixAndMatchTerms terms => facts with { Mix = new MixFacts(terms.Quantity, terms.Price) },
            SpendThresholdTerms terms => facts with { Spend = new SpendFacts(terms.MinimumSpend, terms.Discount) },
            _ => throw new NotSupportedException($"{promotion.Terms.GetType().Name} can't be kept.")
        };
    }
}

/// <summary>What the prices at a location depend on.</summary>
internal sealed record PricedLocation(int Id, int CustomerId, int[] TierIds)
{
    /// <summary>See <see cref="SnapshotLocation.ProspectId" />. Older snapshots have none.</summary>
    public Guid? ProspectId { get; init; }
}
