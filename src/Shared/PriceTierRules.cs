namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for Price Tiers.</summary>
internal static class PriceTierRules
{
    public const int MaxNameLength = 100;

    /// <summary>How many products' prices one page shows, which is also the most that are saved at once.</summary>
    public const int MaxProductsAtOnce = 50;

    /// <summary>Whether a tier can take this % off every product.</summary>
    public static bool IsDefaultPercentOff(decimal percent) => percent > 0m && IsPercentOff(percent);

    /// <summary>
    ///     Whether a tier can take this % off one product. 0 leaves the product out of the tier's discount. 100 is not
    ///     allowed, because giving a product away is not a price.
    /// </summary>
    public static bool IsPercentOff(decimal percent) =>
        percent is >= 0m and < 100m && decimal.Round(percent, 2) == percent;
}
