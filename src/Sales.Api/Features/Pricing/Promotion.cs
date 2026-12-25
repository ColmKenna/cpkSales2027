using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     A Buy X Get Y promotion: an order with enough of one product, or of the products in a range together, earns some
///     of a reward product free or at a lower price. Its terms never change, because submitted orders refer to them. It
///     counts for every customer from when it is created until Head Office ends it.
/// </summary>
internal sealed class Promotion
{
    public int Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Unique among promotions that have not ended, so that a name can be used again.</summary>
    public required string NormalizedName { get; init; }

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

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>When Head Office ended it, or null while it runs.</summary>
    public DateTimeOffset? EndedAtUtc { get; init; }

    public bool IsFree => RewardPrice == 0m;
}

/// <summary>What a promotion offers, for people to read. TriggerName is a range's name when IsRange is true.</summary>
internal sealed record PromotionTerms(
    string Name,
    string TriggerName,
    bool IsRange,
    decimal TriggerQuantity,
    UnitOfMeasure TriggerUnit,
    string RewardName,
    decimal RewardQuantity,
    UnitOfMeasure RewardUnit,
    decimal RewardPrice,
    int? MaxRepeats)
{
    /// <summary>Describes a promotion that was loaded <see cref="PromotionQueries.WithNames">with names</see>.</summary>
    public static PromotionTerms Of(Promotion promotion) => new(
        promotion.Name,
        promotion.TriggerProduct?.Name ?? promotion.TriggerRange!.Name,
        promotion.TriggerRangeId is not null,
        promotion.TriggerQuantity,
        promotion.TriggerUnit,
        promotion.RewardProduct.Name,
        promotion.RewardQuantity,
        promotion.RewardUnit,
        promotion.RewardPrice,
        promotion.MaxRepeats);
}
