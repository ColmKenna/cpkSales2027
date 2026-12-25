using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     An offer on the products of an order. Its terms never change, because submitted orders refer to them. It counts for
///     every customer from when it is created until Head Office ends it.
/// </summary>
internal abstract class Promotion
{
    public int Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Unique among promotions that have not ended, so that a name can be used again.</summary>
    public required string NormalizedName { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>When Head Office ended it, or null while it runs.</summary>
    public DateTimeOffset? EndedAtUtc { get; init; }

    /// <summary>The products that it names. Whoever may not see one of them may not see its terms either.</summary>
    public abstract IEnumerable<Guid> NamedProductIds { get; }
}

/// <summary>
///     An order with enough of one product, or of the products in a range together, earns some of a reward product free or
///     at a lower price.
/// </summary>
internal sealed class BuyXGetYPromotion : Promotion
{
    /// <summary>The product to buy, or null when it is any product in <see cref="TriggerRange" />.</summary>
    public Guid? TriggerProductId { get; init; }

    public CatalogItem? TriggerProduct { get; init; }
    public int? TriggerRangeId { get; init; }
    public ProductRange? TriggerRange { get; init; }
    public required decimal TriggerQuantity { get; init; }

    /// <summary>
    ///     What <see cref="TriggerQuantity" /> is in. A product that is sold by another unit does not count. For a range it
    ///     is always Each.
    /// </summary>
    public required UnitOfMeasure TriggerUnit { get; init; }

    public required Guid RewardProductId { get; init; }
    public CatalogItem RewardProduct { get; init; } = null!;

    /// <summary>How much of the reward product each <see cref="TriggerQuantity" /> earns.</summary>
    public required decimal RewardQuantity { get; init; }

    /// <summary>The unit that the reward is in. It is not given while the product is sold by another one.</summary>
    public required UnitOfMeasure RewardUnit { get; init; }

    /// <summary>What one of the reward costs, without tax. Zero when it is free.</summary>
    public required decimal RewardPrice { get; init; }

    /// <summary>How often one order can earn the reward, or null without a limit.</summary>
    public int? MaxRepeats { get; init; }

    public bool IsFree => RewardPrice == 0m;

    public override IEnumerable<Guid> NamedProductIds =>
        TriggerProductId is { } bought ? [bought, RewardProductId] : [RewardProductId];
}

/// <summary>
///     A fixed set of products that costs less when an order has all of them. An order with several full sets gets the
///     price for each one.
/// </summary>
internal sealed class BundlePromotion : Promotion
{
    /// <summary>What one set costs, without tax.</summary>
    public required decimal BundlePrice { get; init; }

    /// <summary>What is in one set: at least two products.</summary>
    public ICollection<BundleItem> Items { get; init; } = [];

    public override IEnumerable<Guid> NamedProductIds => Items.Select(item => item.ProductId);
}

/// <summary>A product in a <see cref="BundlePromotion" />.</summary>
internal sealed class BundleItem
{
    public int PromotionId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;

    /// <summary>How much of it one set needs.</summary>
    public required decimal Quantity { get; init; }

    /// <summary>What <see cref="Quantity" /> is in. The product does not count while it is sold by another unit.</summary>
    public required UnitOfMeasure Unit { get; init; }
}

/// <summary>What a promotion offers, for people to read.</summary>
[JsonDerivedType(typeof(BuyXGetYTerms), "BuyXGetY")]
[JsonDerivedType(typeof(BundleTerms), "Bundle")]
internal abstract record PromotionTerms(string Name)
{
    /// <summary>Describes a promotion that was loaded <see cref="PromotionQueries.WithNames">with names</see>.</summary>
    public static PromotionTerms Of(Promotion promotion) => promotion switch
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
