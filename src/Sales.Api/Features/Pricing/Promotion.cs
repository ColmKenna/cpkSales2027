using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     An offer on the products of an order. Its terms never change, because submitted orders refer to them. It counts
///     for its audience from the start of its first day to the end of its last one, unless Head Office ends it early.
/// </summary>
internal abstract class Promotion
{
    public int Id { get; init; }

    /// <summary>
    ///     Puts promotions in the order in which they were created. The oldest goes first when several save the same. One
    ///     that is not saved yet has no id and comes last.
    /// </summary>
    internal uint Age => unchecked((uint)Id - 1);

    public required string Name { get; init; }

    /// <summary>Unique among promotions that have not ended, so that a name can be used again.</summary>
    public required string NormalizedName { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>The first day on which it counts, in Ireland.</summary>
    public DateOnly StartsOn { get; set; }

    /// <summary>The last day on which it counts, or null when it runs until Head Office ends it.</summary>
    public DateOnly? EndsOn { get; set; }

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

    /// <summary>The products that it names. Whoever may not see one of them may not see its terms either.</summary>
    public abstract IEnumerable<Guid> NamedProductIds { get; }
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

/// <summary>
///     Any products of a set that cost less when an order has enough of them together. The dearest ones go first, and an
///     order with several times enough gets the price for each time that it saves something. It counts only products that
///     are sold as Each.
/// </summary>
internal sealed class MixAndMatchPromotion : Promotion
{
    /// <summary>How many it takes to get <see cref="SetPrice" />. They can be the same product.</summary>
    public required int SetQuantity { get; init; }

    /// <summary>What that many cost together, without tax.</summary>
    public required decimal SetPrice { get; init; }

    /// <summary>The range to choose from, or null when it is a category or <see cref="Products" />.</summary>
    public int? RangeId { get; init; }

    public ProductRange? Range { get; init; }

    /// <summary>The category to choose from, with everything beneath it.</summary>
    public int? CategoryId { get; init; }

    public Category? Category { get; init; }

    /// <summary>The products to choose from. Empty when it is a range or a category.</summary>
    public ICollection<MixAndMatchProduct> Products { get; init; } = [];

    public override IEnumerable<Guid> NamedProductIds => Products.Select(product => product.ProductId);
}

/// <summary>A product to choose in a <see cref="MixAndMatchPromotion" />.</summary>
internal sealed class MixAndMatchProduct
{
    public int PromotionId { get; init; }
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
}

/// <summary>
///     Takes an amount off an order that comes to enough. It uses none of the order's lines, so it goes together with other
///     offers and with prices that the rep lowers. An order gets one of these promotions at most, once.
/// </summary>
internal sealed class SpendThresholdPromotion : Promotion
{
    /// <summary>
    ///     What the order must come to, without tax. It counts what other offers take off, but not what the rep does.
    /// </summary>
    public required decimal MinimumSpend { get; init; }

    /// <summary>What it takes off the order, without tax. It is always less than <see cref="MinimumSpend" />.</summary>
    public required decimal OrderDiscount { get; init; }

    public override IEnumerable<Guid> NamedProductIds => [];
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
