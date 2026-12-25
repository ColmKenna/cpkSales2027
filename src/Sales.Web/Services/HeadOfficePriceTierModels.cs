using System.Globalization;

namespace Sales.Web.Services;

/// <summary>Agreed prices that can be given to many Customers.</summary>
/// <param name="PercentOff">What a percentage tier takes off the Base Price. Null for a price-list tier.</param>
/// <param name="ProductCount">How many products the tier has its own price for.</param>
/// <param name="DriftedCount">How many of its fixed prices have drifted, as <see cref="TierPriceDto.DriftText" /> says.</param>
public sealed record PriceTierDto(int Id, string Name, decimal? PercentOff, int ProductCount, int DriftedCount)
{
    public bool IsPriceList => PercentOff is null;

    public string KindText => PercentOff is { } percent ? TierTermsDto.DescribePercentOff(percent) : "Price list";
}

/// <summary>A tier's own terms for a product: a fixed price, a % off, or neither.</summary>
public sealed record TierTermsDto(decimal? FixedPrice, decimal? PercentOff)
{
    internal static TierTermsDto None { get; } = new(null, null);

    internal static string DescribePercentOff(decimal percent) =>
        percent == 0m ? "No discount" : $"{Units.Format(percent)}% off Base Price";
}

/// <summary>What a product costs in a tier.</summary>
/// <param name="OwnUnit">The unit that the tier's own terms were set for. Null when there are none.</param>
/// <param name="BasePriceWhenSet">What the Base Price was when a fixed price was set. Null without a fixed price.</param>
/// <param name="Price">For one of the product's current unit.</param>
public sealed record TierPriceDto(
    CatalogItemDto Product, TierTermsDto Own, string? OwnUnit, decimal? BasePriceWhenSet, decimal Price)
{
    public bool HasOwn => Own != TierTermsDto.None;

    /// <summary>
    ///     Whether the product is sold by another unit now, so that its fixed price does nothing until it is set again.
    /// </summary>
    public bool IsOutOfUse => Own.FixedPrice is not null && OwnUnit != Product.Measure.Unit;

    public string PriceText => Units.PriceText(Price, Product.Measure.Unit);

    /// <summary>The tier's own terms, such as "Fixed at €8.50". Null when it has none for the product.</summary>
    public string? OwnText =>
        Own.FixedPrice is { } price ? $"Fixed at {Units.RateText(price, OwnUnit!)}"
        : Own.PercentOff is { } percent ? TierTermsDto.DescribePercentOff(percent)
        : null;

    /// <summary>Why the fixed price has no effect, or null when it has one.</summary>
    public string? Problem =>
        IsOutOfUse ? "Not in use: the product's unit has changed, so set it again."
        : Own.FixedPrice >= Product.UnitPrice ? "Not below the Base Price, so it saves the Customer nothing."
        : null;

    /// <summary>
    ///     How the Base Price has changed since the fixed price was set, and what the fixed price is worth now. Null when
    ///     it has not changed, or when the fixed price is not in use.
    /// </summary>
    public string? DriftText =>
        Own.FixedPrice is { } price && !IsOutOfUse && BasePriceWhenSet is { } before && before != Product.UnitPrice
            ? $"Base Price changed from {before:C} to {Product.UnitPrice:C}. Now {DescribeAgainstBase(price)}."
            : null;

    private string DescribeAgainstBase(decimal price)
    {
        decimal percent = (Product.UnitPrice - price) / Product.UnitPrice * 100m;
        string size = Math.Abs(percent).ToString("0.##", CultureInfo.InvariantCulture);
        return percent switch
        {
            0m => "the same as the current Base Price",
            > 0m => $"{size}% off the current Base Price",
            _ => $"{size}% above the current Base Price"
        };
    }
}

/// <param name="Next">The SKU to continue after. Null on the last page.</param>
public sealed record PriceTierPricesDto(PriceTierDto Tier, TierPriceDto[] Prices, string? Next);

/// <param name="Terms">What the tier's terms for the product become.</param>
/// <param name="Unit">The unit that they are for.</param>
/// <param name="Replaces">The terms that the reader saw.</param>
public sealed record TierTermsChangeDto(Guid ProductId, TierTermsDto Terms, string Unit, TierTermsDto Replaces);

public sealed record PriceTierNameDto(string Name);
public sealed record PriceTierPercentOffDto(decimal PercentOff);
public sealed record SavedTierTermsDto(int Products);
