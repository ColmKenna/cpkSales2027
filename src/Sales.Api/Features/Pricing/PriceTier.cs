using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     Prices that are agreed once and can be given to many customers. A percentage tier takes a % off every product's
///     base price, except where it has another price for a product. A price-list tier has fixed prices for the products
///     that it names, and leaves every other product at its base price.
/// </summary>
internal sealed class PriceTier
{
    public int Id { get; init; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }

    /// <summary>What a percentage tier takes off the base price. Null for a price-list tier, which it stays.</summary>
    public decimal? PercentOff { get; set; }
}

/// <summary>A tier's own price for one product: either a fixed price or, on a percentage tier, another % off.</summary>
internal sealed class PriceTierProduct
{
    public required int TierId { get; init; }
    public PriceTier Tier { get; init; } = null!;
    public required Guid ProductId { get; init; }
    public CatalogItem Product { get; init; } = null!;
    public decimal? FixedPrice { get; set; }
    public decimal? PercentOff { get; set; }

    /// <summary>
    ///     What the product's base price was when the fixed price was set. The fixed price has drifted while the base price
    ///     is another one. Null without a fixed price, because a % off follows the base price.
    /// </summary>
    public decimal? BasePriceWhenSet { get; set; }

    /// <summary>
    ///     The unit that the price was set for. A fixed price does not apply while the product is sold by another one,
    ///     because a price for one piece says nothing about a kilogram. A % off applies to any unit.
    /// </summary>
    public UnitOfMeasure Unit { get; set; }
}
