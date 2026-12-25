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

    public static bool IsRepeatLimit(decimal repeats) =>
        repeats is >= 1m and <= MaxRepeats && decimal.IsInteger(repeats);
}
