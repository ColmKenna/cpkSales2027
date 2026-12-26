namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the defaults of a Location Profile.</summary>
internal static class LocationProfileRules
{
    public const int MaxNameLength = 100;

    /// <summary>The longest time between visits, in weeks. A year covers every shop that is still visited.</summary>
    public const int MaxVisitEveryWeeks = 52;

    public const int MinVisitMinutes = 5;

    /// <summary>A whole Working Day of 8 hours.</summary>
    public const int MaxVisitMinutes = 480;

    public static bool IsVisitEveryWeeks(int weeks) => weeks is >= 1 and <= MaxVisitEveryWeeks;

    public static bool IsVisitMinutes(int minutes) => minutes is >= MinVisitMinutes and <= MaxVisitMinutes;

    /// <summary>Whether a count can be low at this level. It is whole for a product that is sold as Each.</summary>
    public static bool IsThreshold(decimal threshold, bool isWhole) =>
        threshold is > 0m and <= CallLimits.MaxOrderQuantity && Quantities.IsCount(threshold, isWhole);
}
