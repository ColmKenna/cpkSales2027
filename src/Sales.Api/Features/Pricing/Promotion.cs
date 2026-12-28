using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     An offer on the products of an order. Its terms never change, because submitted orders refer to them. It counts
///     for its audience from the start of its first day to the end of its last one, unless Head Office ends it early.
/// </summary>
internal abstract partial class Promotion
{
    public required string Name { get; init; }

    /// <summary>Unique among promotions that have not ended, so that a name can be used again.</summary>
    public required string NormalizedName { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    ///     When Head Office ended it, which can be before it started. Null does not mean that it runs, because
    ///     <see cref="EndsOn" /> can have passed. See <see cref="PromotionQueries.LiveFor" />.
    /// </summary>
    public DateTimeOffset? EndedAtUtc { get; init; }

    /// <summary>
    ///     The tiers whose customers it is for. It is for every customer when this and <see cref="Customers" /> are both
    ///     empty, and never has both.
    /// </summary>
    public ICollection<PromotionPriceTier> PriceTiers { get; set; } = [];

    /// <summary>The customers that it is for, with all of their locations.</summary>
    public ICollection<PromotionCustomer> Customers { get; set; } = [];
}

/// <summary>A tier whose customers a promotion is for. Customers that get or lose the tier later follow it.</summary>
internal sealed class PromotionPriceTier
{
    public int PromotionId { get; init; }
    public required int TierId { get; init; }
    public PriceTier Tier { get; init; } = null!;
}

/// <summary>A customer that a promotion is for.</summary>
internal sealed class PromotionCustomer
{
    public int PromotionId { get; init; }
    public required int CustomerId { get; init; }
    public Customer Customer { get; init; } = null!;
}

// What the rules in OfferRules.cs refer to in the database.

internal sealed partial class BuyXGetYPromotion
{
    public CatalogItem? TriggerProduct { get; init; }
    public ProductRange? TriggerRange { get; init; }
    public CatalogItem RewardProduct { get; init; } = null!;
}

internal sealed partial class BundleItem
{
    public int PromotionId { get; init; }
    public CatalogItem Product { get; init; } = null!;
}

internal sealed partial class MixAndMatchPromotion
{
    public ProductRange? Range { get; init; }
    public Category? Category { get; init; }
}

internal sealed partial class MixAndMatchProduct
{
    public int PromotionId { get; init; }
    public CatalogItem Product { get; init; } = null!;
}

/// <summary>What a promotion offers, for people to read.</summary>
[JsonDerivedType(typeof(BuyXGetYTerms), "BuyXGetY")]
[JsonDerivedType(typeof(BundleTerms), "Bundle")]
[JsonDerivedType(typeof(MixAndMatchTerms), "MixAndMatch")]
[JsonDerivedType(typeof(SpendThresholdTerms), "SpendThreshold")]
internal abstract record PromotionTerms(string Name)
{
    /// <summary>Describes a promotion that was loaded <see cref="PromotionQueries.WithNames">with names</see>.</summary>
    /// <param name="maySee">
    ///     Whether the reader may see a product, or null for one who sees all. It leaves products out of a mix and match,
    ///     which works without them. Other promotions must not be described to someone who may not see every product.
    /// </param>
    public static PromotionTerms Of(Promotion promotion, Func<Guid, bool>? maySee = null) => promotion switch
    {
        BuyXGetYPromotion offer => new BuyXGetYTerms(
            offer.Name,
            offer.TriggerProduct?.Name ?? offer.TriggerRange!.Name,
            offer.TriggerRangeId is not null,
            offer.TriggerQuantity,
            offer.TriggerUnit,
            offer.RewardProduct.Name,
            offer.RewardQuantity,
            offer.RewardUnit,
            offer.RewardPrice,
            offer.MaxRepeats),
        BundlePromotion bundle => new BundleTerms(
            bundle.Name,
            bundle.BundlePrice,
            [
                .. bundle.Items
                    .OrderBy(item => item.Product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Product.Sku, StringComparer.Ordinal)
                    .Select(item => new BundleItemTerms(item.Product.Name, item.Quantity, item.Unit))
            ]),
        MixAndMatchPromotion mix => new MixAndMatchTerms(
            mix.Name,
            mix.SetQuantity,
            mix.SetPrice,
            mix.Range?.Name ?? mix.Category?.Name,
            [
                .. mix.Products
                    .Where(product => maySee?.Invoke(product.ProductId) != false)
                    .OrderBy(product => product.Product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(product => product.Product.Sku, StringComparer.Ordinal)
                    .Select(product => product.Product.Name)
            ]),
        SpendThresholdPromotion spend => new SpendThresholdTerms(spend.Name, spend.MinimumSpend, spend.OrderDiscount),
        _ => throw new NotSupportedException($"{promotion.GetType().Name} has no terms.")
    };
}

/// <summary>TriggerName is a range's name when IsRange is true.</summary>
internal sealed record BuyXGetYTerms(
    string Name,
    string TriggerName,
    bool IsRange,
    decimal TriggerQuantity,
    UnitOfMeasure TriggerUnit,
    string RewardName,
    decimal RewardQuantity,
    UnitOfMeasure RewardUnit,
    decimal RewardPrice,
    int? MaxRepeats) : PromotionTerms(Name);

/// <summary>Price is for one set of the items.</summary>
internal sealed record BundleTerms(string Name, decimal Price, IReadOnlyList<BundleItemTerms> Items)
    : PromotionTerms(Name);

internal sealed record BundleItemTerms(string ProductName, decimal Quantity, UnitOfMeasure Unit);

/// <summary>
///     Price is for Quantity of them together. SourceName is the range or category to choose from, or null when it is
///     ProductNames.
/// </summary>
internal sealed record MixAndMatchTerms(
    string Name, int Quantity, decimal Price, string? SourceName, IReadOnlyList<string> ProductNames)
    : PromotionTerms(Name);

/// <summary>Discount comes off an order of MinimumSpend or more.</summary>
internal sealed record SpendThresholdTerms(string Name, decimal MinimumSpend, decimal Discount) : PromotionTerms(Name);
