using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

// The part of each promotion that decides what it does for an order. The reps' tablet app compiles this file too, so it
// must not need the database. What else is stored about a promotion is in Promotion.cs.

internal abstract partial class Promotion
{
    public int Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Unique among promotions that have not ended, so that a name can be used again.</summary>
    public required string NormalizedName { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    ///     Puts promotions in the order in which they were created. The oldest goes first when several save the same. One
    ///     that is not saved yet has no id and comes last.
    /// </summary>
    internal uint Age => unchecked((uint)Id - 1);

    /// <summary>The first day on which it counts, in Ireland.</summary>
    public DateOnly StartsOn { get; set; }

    /// <summary>The last day on which it counts, or null when it runs until Head Office ends it.</summary>
    public DateOnly? EndsOn { get; set; }

    /// <summary>The products that it names. Whoever may not see one of them may not see its terms either.</summary>
    public abstract IEnumerable<Guid> NamedProductIds { get; }
}

/// <summary>
///     An order with enough of one product, or of the products in a range together, earns some of a reward product free or
///     at a lower price.
/// </summary>
internal sealed partial class BuyXGetYPromotion : Promotion
{
    /// <summary>The product to buy, or null when it is any product in the range of <see cref="TriggerRangeId" />.</summary>
    public Guid? TriggerProductId { get; init; }

    public int? TriggerRangeId { get; init; }
    public required decimal TriggerQuantity { get; init; }

    /// <summary>
    ///     What <see cref="TriggerQuantity" /> is in. A product that is sold by another unit does not count. For a range it
    ///     is always Each.
    /// </summary>
    public required UnitOfMeasure TriggerUnit { get; init; }

    public required Guid RewardProductId { get; init; }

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
internal sealed partial class BundlePromotion : Promotion
{
    /// <summary>What one set costs, without tax.</summary>
    public required decimal BundlePrice { get; init; }

    /// <summary>What is in one set: at least two products.</summary>
    public ICollection<BundleItem> Items { get; init; } = [];

    public override IEnumerable<Guid> NamedProductIds => Items.Select(item => item.ProductId);
}

/// <summary>A product in a <see cref="BundlePromotion" />.</summary>
internal sealed partial class BundleItem
{
    public required Guid ProductId { get; init; }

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
internal sealed partial class MixAndMatchPromotion : Promotion
{
    /// <summary>How many it takes to get <see cref="SetPrice" />. They can be the same product.</summary>
    public required int SetQuantity { get; init; }

    /// <summary>What that many cost together, without tax.</summary>
    public required decimal SetPrice { get; init; }

    /// <summary>The range to choose from, or null when it is a category or <see cref="Products" />.</summary>
    public int? RangeId { get; init; }

    /// <summary>The category to choose from, with everything beneath it.</summary>
    public int? CategoryId { get; init; }

    /// <summary>The products to choose from. Empty when it is a range or a category.</summary>
    public ICollection<MixAndMatchProduct> Products { get; init; } = [];

    public override IEnumerable<Guid> NamedProductIds => Products.Select(product => product.ProductId);
}

/// <summary>A product to choose in a <see cref="MixAndMatchPromotion" />.</summary>
internal sealed partial class MixAndMatchProduct
{
    public required Guid ProductId { get; init; }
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
