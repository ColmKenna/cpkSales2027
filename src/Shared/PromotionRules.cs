namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for promotions.</summary>
internal static class PromotionRules
{
    public const int MaxNameLength = 100;

    /// <summary>The highest limit on how often an order can earn a reward. It catches typing mistakes.</summary>
    public const int MaxRepeats = 9_999;

    /// <summary>A bundle of one product would be a quantity break.</summary>
    public const int MinBundleProducts = 2;

    public const int MaxBundleProducts = 10;

    /// <summary>The fewest products to choose from in a mix and match that lists them.</summary>
    public const int MinMixProducts = 2;

    /// <summary>A longer list is easier to keep as a range.</summary>
    public const int MaxMixProducts = 20;

    /// <summary>Any one item for a price would be a price, not a mix.</summary>
    public const int MinMixQuantity = 2;

    /// <summary>It catches typing mistakes.</summary>
    public const int MaxMixQuantity = 999;

    public static bool IsMixQuantity(decimal quantity) =>
        quantity is >= MinMixQuantity and <= MaxMixQuantity && decimal.IsInteger(quantity);

    public static bool IsRepeatLimit(decimal repeats) =>
        repeats is >= 1m and <= MaxRepeats && decimal.IsInteger(repeats);
}
