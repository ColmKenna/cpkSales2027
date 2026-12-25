namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the positions of towns and locations.</summary>
internal static class PositionRules
{
    /// <summary>A reading further than this from where the location should be needs the rep's confirmation.</summary>
    public const double MaxExpectedKm = 2;

    /// <summary>
    ///     A reading that can be out by more than this says nothing about whether the rep is within
    ///     <see cref="MaxExpectedKm" />, so it is refused.
    /// </summary>
    public const double MaxAccuracyMetres = MaxExpectedKm * 1000;

    /// <summary>Whether these are degrees of latitude and longitude.</summary>
    public static bool IsPosition(double latitude, double longitude) =>
        latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;

    /// <summary>Whether a reading is close enough to use.</summary>
    /// <param name="metres">How far out the device says that it can be.</param>
    public static bool IsAccurate(double metres) => metres is >= 0 and <= MaxAccuracyMetres;
}
