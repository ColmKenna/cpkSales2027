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
                new PricedLocation(location.Match.Id, location.CustomerId, [.. location.PriceTierIds]))
        ])
    {
        RangeChanges = content.Locations.Where(location => location.Chain is not null)
            .ToDictionary(location => location.Match.Id, location => location.Chain!.ReviewedRanges
                .Select(range => range.AllowedChange())
                .OfType<RangeChange>()
                .ToArray())
    };

    /// <summary>Works out what things cost at a location on a day, or returns null when the snapshot does not have it.</summary>
    public SnapshotPrices? PricesAt(int locationId, DateOnly day)
    {
        if (Array.Find(Locations, l => l.Id == locationId) is not { } location)
            return null;

        Dictionary<Guid, ProductFacts> products = Products.ToDictionary(product => product.Id);
        return new SnapshotPrices(
            products.GetValueOrDefault,
            [.. Tiers.Where(tier => location.TierIds.Contains(tier.Id))],
            [.. Promotions.Where(promotion => promotion.CountsFor(location.CustomerId, location.TierIds, day))]);
    }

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
        return JsonSerializer.Deserialize<SnapshotFacts>(brotli)!;
    }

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
internal sealed record PricedLocation(int Id, int CustomerId, int[] TierIds);
