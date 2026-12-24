namespace Sales;

/// <summary>
///     The rules that Sales.Api and Sales.Web share for a product's code, name and price, and
///     for the names of restriction groups, brands, suppliers, profiles and attributes.
/// </summary>
internal static class CatalogLimits
{
    public const int MaxSkuLength = 32;
    public const int MaxNameLength = 120;
    public const int MaxRestrictionGroupNameLength = 100;

    /// <summary>For the name of a brand, supplier, profile or attribute.</summary>
    public const int MaxListEntryNameLength = 100;

    public const decimal MaxUnitPrice = 1_000_000m;

    /// <summary>Whether a price is above zero, within the limit and in whole cents.</summary>
    public static bool IsPrice(decimal value) =>
        value is > 0m and <= MaxUnitPrice && decimal.Round(value, 2) == value;
}
