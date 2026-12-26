namespace Sales;

/// <summary>
///     The rules that Sales.Api and Sales.Web share for a product's code, name and price, and
///     for the names of restriction groups, brands, suppliers, profiles, attributes and ranges.
/// </summary>
internal static class CatalogLimits
{
    public const int MaxSkuLength = 32;
    public const int MaxNameLength = 120;
    public const int MaxRestrictionGroupNameLength = 100;

    /// <summary>For the name of a brand, supplier, profile or attribute.</summary>
    public const int MaxListEntryNameLength = 100;

    public const int MaxRangeNameLength = 100;

    public const int MaxWatchedNoteLength = 200;

    /// <summary>
    ///     How many products can be put in a range at once, which is also the most that a product search lists. A range
    ///     itself can hold more.
    /// </summary>
    public const int MaxRangeSelection = 500;

    public const decimal MaxUnitPrice = 1_000_000m;

    /// <summary>Whether a price is above zero, within the limit and in whole cents.</summary>
    public static bool IsPrice(decimal value) =>
        value is > 0m and <= MaxUnitPrice && decimal.Round(value, 2) == value;
}
